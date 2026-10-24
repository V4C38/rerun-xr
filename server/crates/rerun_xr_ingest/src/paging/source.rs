use super::{
    budget::{PageBudget, PageCharge, PageTicket},
    footer,
    index::{IndexWriter, TimeIndex, TimeKey, file_hash},
    sort::RowRecord,
};
use anyhow::{Context, Result, ensure};
use re_byte_size::SizeBytes as _;
use re_chunk::{Chunk, ChunkId};
use re_chunk_store::LazyStore;
use re_log_encoding::rrd::{Decodable as _, RrdChunkProvider};
use re_log_types::StoreId;
use serde::Serialize;
use std::{
    collections::BTreeMap,
    fs::{File, OpenOptions},
    io::{Read, Seek, SeekFrom},
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};
#[derive(Debug, Clone)]
pub struct PagingLimits {
    pub chunk_bytes: u64,
    pub decoded_manifest_bytes: u64,
    pub index_disk_bytes: u64,
    pub sort_bytes: usize,
    pub time_cache_bytes: u64,
}
impl Default for PagingLimits {
    fn default() -> Self {
        Self {
            chunk_bytes: 256 * 1024 * 1024,
            decoded_manifest_bytes: 16 * 1024 * 1024,
            index_disk_bytes: 1024 * 1024 * 1024,
            sort_bytes: 8 * 1024 * 1024,
            time_cache_bytes: 64 * 1024 * 1024,
        }
    }
}
impl PagingLimits {
    pub fn validate(&self, budget: &PageBudget) -> Result<()> {
        ensure!(
            self.chunk_bytes > 0
                && self.chunk_bytes <= 512 * 1024 * 1024
                && self.decoded_manifest_bytes > 0
                && self.index_disk_bytes >= 4096
                && (4096..=64 * 1024 * 1024).contains(&self.sort_bytes)
                && self.time_cache_bytes > 0
                && self.time_cache_bytes <= budget.limit(),
            "Invalid finite-source paging limits"
        );
        Ok(())
    }
}
#[derive(Debug, Clone, Serialize, Default)]
pub struct PagingProgress {
    pub phase: &'static str,
    pub indexed_chunks: u64,
    pub total_chunks: u64,
    pub cache_reused: bool,
    pub resident_bytes: u64,
    pub peak_bytes: u64,
    pub reason: Option<String>,
}
pub struct HeldChunk {
    pub chunk: Arc<Chunk>,
    pub bytes: u64,
    pub(crate) _charge: Arc<PageCharge>,
}
pub struct PagedStore {
    pub id: StoreId,
    pub lazy: Arc<LazyStore>,
}
#[derive(Clone, Debug, PartialEq, Eq)]
struct SourceStamp {
    bytes: u64,
    modified: Option<std::time::SystemTime>,
    #[cfg(unix)]
    device: u64,
    #[cfg(unix)]
    inode: u64,
}
impl SourceStamp {
    fn read(path: &Path) -> Result<Self> {
        let metadata = std::fs::metadata(path)?;
        ensure!(metadata.is_file(), "Replay source is not a regular file");
        Ok(Self {
            bytes: metadata.len(),
            modified: metadata.modified().ok(),
            #[cfg(unix)]
            device: {
                use std::os::unix::fs::MetadataExt;
                metadata.dev()
            },
            #[cfg(unix)]
            inode: {
                use std::os::unix::fs::MetadataExt;
                metadata.ino()
            },
        })
    }
}
pub struct PagedSource {
    stamp: SourceStamp,
    pub(crate) metadata: super::metadata::SourceMetadata,
    pub(crate) blueprint_chunks: BTreeMap<String, Vec<Arc<HeldChunk>>>,
    pub(crate) blueprints: Mutex<crate::blueprint::BlueprintRegistry>,
    pub path: PathBuf,
    pub source_sha256: String,
    pub stores: BTreeMap<String, PagedStore>,
    pub index: Arc<TimeIndex>,
    pub(crate) uniform: Arc<super::uniform_index::UniformIndex>,
    pub(crate) videos: Arc<super::video_index::VideoIndex>,
    pub budget: Arc<PageBudget>,
    pub limits: PagingLimits,
    pub progress: Arc<Mutex<PagingProgress>>,
    #[cfg(feature = "ros")]
    pub(crate) asset_caches: BTreeMap<String, crate::assets::AssetCache>,
    pub(crate) density_caches: BTreeMap<String, crate::density::DensityCache>,
    pub(crate) tensor_ranges: BTreeMap<String, crate::tensors::RangeCache>,
    _footer: Vec<Arc<PageCharge>>,
}
struct StagingDirectory(PathBuf);
impl Drop for StagingDirectory {
    fn drop(&mut self) {
        if self.0.exists() {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
}
fn progress(
    state: &Arc<Mutex<PagingProgress>>,
    update: impl FnOnce(&mut PagingProgress),
) -> Result<()> {
    update(
        &mut *state
            .lock()
            .map_err(|_| anyhow::anyhow!("Paging progress poisoned"))?,
    );
    Ok(())
}
/// Validate a serialized chunk's declared allocation before asking the pinned
/// LazyStore provider to materialize it. The provider remains the actual decoder.
async fn load_admitted(
    path: &Path,
    store: &PagedStore,
    id: ChunkId,
    budget: &Arc<PageBudget>,
    limits: &PagingLimits,
    ticket: &PageTicket,
) -> Result<HeldChunk> {
    ticket.check()?;
    let manifest = store.lazy.provider().manifest();
    let row = manifest
        .chunk_row(id)
        .context("Paged chunk is absent from source manifest")?;
    let encoded = manifest.col_chunk_byte_size()[row];
    let offset = manifest.col_chunk_byte_offset()[row];
    ensure!(
        encoded > 0 && encoded <= limits.chunk_bytes,
        "RRD chunk exceeds bounded encoded admission: declared={encoded} limit={}",
        limits.chunk_bytes
    );
    let wire_charge = budget.reserve(
        encoded
            .checked_mul(4)
            .and_then(|v| v.checked_add(65536))
            .context("Chunk transport admission overflow")?,
    )?;
    let mut reader = File::open(path)?;
    ensure!(
        offset
            .checked_add(encoded)
            .is_some_and(|end| end <= reader.metadata().map(|m| m.len()).unwrap_or(0)),
        "Chunk span lies outside RRD source"
    );
    reader.seek(SeekFrom::Start(offset))?;
    let mut bytes = vec![0; usize::try_from(encoded)?];
    reader.read_exact(&mut bytes)?;
    let transport = re_protos::log_msg::v1alpha1::ArrowMsg::from_rrd_bytes(&bytes)?;
    let decoded = match re_protos::common::v1alpha1::Compression::try_from(transport.compression)? {
        re_protos::common::v1alpha1::Compression::Lz4 => transport.uncompressed_size,
        _ => transport.payload.len() as u64,
    };
    ensure!(
        decoded > 0 && decoded <= limits.chunk_bytes,
        "RRD chunk exceeds bounded decoded admission: declared={decoded} limit={}; configure --replay-chunk-mib (maximum512) with sufficient shared replay memory, or use --eager-file compatibility",
        limits.chunk_bytes
    );
    let mut charge = budget.reserve(
        decoded
            .checked_mul(4)
            .and_then(|v| v.checked_add(65536))
            .context("Decoded chunk admission overflow")?,
    )?;
    drop(transport);
    drop(bytes);
    drop(wire_charge);
    ticket.check()?;
    let mut chunks = store.lazy.load_chunks(&[id]).await?;
    ticket.check()?;
    ensure!(
        chunks.len() == 1,
        "Chunk provider returned unexpected count"
    );
    let chunk = chunks.pop().expect("one chunk");
    ensure!(
        chunk.id() == id,
        "Chunk provider returned incorrect source identity"
    );
    let size = chunk.total_size_bytes();
    ensure!(
        size <= charge.bytes(),
        "Migrated chunk exceeds admitted allocation"
    );
    Arc::get_mut(&mut charge)
        .expect("unpublished charge")
        .shrink_to(size)?;
    Ok(HeldChunk {
        chunk,
        bytes: size,
        _charge: charge,
    })
}
impl PagedSource {
    #[cfg(feature = "ros")]
    pub fn asset_cache_stats(&self) -> crate::assets::AssetCacheStats {
        self.asset_caches
            .values()
            .map(crate::assets::AssetCache::stats)
            .fold(Default::default(), |mut sum, next| {
                sum.entries += next.entries;
                sum.bytes += next.bytes;
                sum.loads += next.loads;
                sum
            })
    }
    #[cfg(feature = "ros")]
    pub(crate) fn clear_asset_caches(&self) -> bool {
        let before = self.budget.used();
        for cache in self.asset_caches.values() {
            cache.clear();
        }
        self.budget.used() < before
    }

    /// `None` preserves the eager compatibility path for a valid footerless RRD.
    /// `cache_root` must be an absolute external-SSD path supplied by the launcher.
    pub async fn open(
        path: &Path,
        cache_root: &Path,
        budget: Arc<PageBudget>,
        limits: PagingLimits,
        ticket: &PageTicket,
        status: Arc<Mutex<PagingProgress>>,
    ) -> Result<Option<Arc<Self>>> {
        limits.validate(&budget)?;
        ensure!(
            cache_root.is_absolute(),
            "Paging cache must use an explicit absolute external path"
        );
        ticket.check()?;
        progress(&status, |p| p.phase = "manifest")?;
        let stamp = SourceStamp::read(path)?;
        let Some(mut admitted) =
            footer::read(path, &budget, ticket, limits.decoded_manifest_bytes)?
        else {
            return Ok(None);
        };
        let mut stores = BTreeMap::new();
        for (id, raw) in admitted.footer.manifests {
            let provider = Arc::new(RrdChunkProvider::from_reader(
                File::open(path)?,
                path.display().to_string(),
                Arc::new(raw),
            )?);
            let lazy = Arc::new(LazyStore::new(provider));
            stores.insert(id.to_string(), PagedStore { id, lazy });
        }
        let metadata = super::metadata::read(path, &budget, ticket)?;
        let mut active = BTreeMap::new();
        let mut defaults = BTreeMap::new();
        for message in &metadata.messages {
            if let re_log_msg::LogMsg::BlueprintActivationCommand(command) = message {
                let app = command.blueprint_id.application_id().to_string();
                if command.make_active {
                    active.insert(app.clone(), command.blueprint_id.clone());
                }
                if command.make_default {
                    defaults.insert(app, command.blueprint_id.clone());
                }
            }
        }
        let mut candidates = BTreeMap::<String, Vec<StoreId>>::new();
        for store in stores.values().filter(|store| !store.id.is_recording()) {
            candidates
                .entry(store.id.application_id().to_string())
                .or_default()
                .push(store.id.clone());
        }
        let mut blueprint_chunks = BTreeMap::new();
        let mut blueprint_bytes = 0u64;
        for (app, ids) in &candidates {
            let selected = active
                .get(app)
                .or_else(|| defaults.get(app))
                .or_else(|| (ids.len() == 1).then(|| &ids[0]));
            let Some(selected) = selected else {
                continue;
            };
            let Some(store) = stores.get(&selected.to_string()) else {
                continue;
            };
            let mut held = Vec::new();
            for &id in store.lazy.provider().manifest().col_chunk_ids() {
                let chunk =
                    Arc::new(load_admitted(path, store, id, &budget, &limits, ticket).await?);
                blueprint_bytes = blueprint_bytes
                    .checked_add(chunk.bytes)
                    .filter(|&bytes| bytes <= 128 * 1024 * 1024)
                    .context(
                        "Recorded blueprint dependency pages exceed128MiB metadata allowance",
                    )?;
                held.push(chunk);
            }
            blueprint_chunks.insert(selected.to_string(), held);
        }
        // Parsed immutable blueprint models/ID registries are shared by snapshots;
        // default reader admits at most8 applications with8MiB source stores.
        if !candidates.is_empty() {
            admitted
                .charges
                .push(budget.reserve((candidates.len().min(8) as u64) * 128 * 1024 * 1024)?);
        }
        let mut density_caches = BTreeMap::new();
        let mut density_slots = 0u64;
        for (id, store) in &stores {
            let timelines = store
                .lazy
                .timeline_ranges()
                .values()
                .flat_map(|ranges| ranges.keys().copied())
                .collect::<std::collections::BTreeSet<_>>();
            density_slots = density_slots
                .checked_add(timelines.len() as u64)
                .context("Density source-cache count overflow")?;
            density_caches.insert(id.clone(), Default::default());
        }
        admitted.charges.push(
            budget.reserve(
                density_slots
                    .checked_mul(
                        (crate::density::MAX_BINS
                            * std::mem::size_of::<crate::density::DensityBin>()
                            + 1024) as u64,
                    )
                    .context("Density source-cache byte overflow")?,
            )?,
        );
        let mut tensor_ranges = BTreeMap::new();
        for (id, store) in &stores {
            let schema = store.lazy.schema();
            let tensor = re_sdk_types::archetypes::Tensor::descriptor_data().component;
            let max_path = store
                .lazy
                .provider()
                .manifest()
                .col_chunk_entity_path_iter()
                .filter(|path| {
                    schema
                        .all_components_for_entity(path)
                        .is_some_and(|components| components.contains(&tensor))
                })
                .map(|path| path.to_string().len())
                .max();
            if let Some(length) = max_path {
                let bytes = (length as u64)
                    .checked_mul(2)
                    .and_then(|bytes| bytes.checked_add(1024))
                    .and_then(|bytes| bytes.checked_mul(256))
                    .context("Tensor range cache admission overflow")?;
                admitted.charges.push(budget.reserve(bytes)?);
            }
            tensor_ranges.insert(id.clone(), Default::default());
        }
        let total = stores
            .values()
            .map(|store| store.lazy.num_chunks() as u64)
            .sum();
        progress(&status, |p| {
            p.phase = "source_checksum";
            p.total_chunks = total
        })?;
        let source_bytes = std::fs::metadata(path)?.len();
        let source_sha256 = file_hash(path, ticket, &budget)?;
        std::fs::create_dir_all(cache_root)?;
        // OS advisory ownership releases automatically on process exit. A second
        // source/server waits cooperatively instead of deleting an active build.
        let cache_key = format!(
            "{}-{}-v{}",
            source_sha256,
            super::index::PINNED_SDK,
            super::index::INDEX_VERSION
        );
        let index_lock = OpenOptions::new()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(cache_root.join(format!("{}.lock", cache_key)))?;
        loop {
            ticket.check()?;
            match index_lock.try_lock() {
                Ok(()) => break,
                Err(std::fs::TryLockError::WouldBlock) => {
                    progress(&status, |p| p.phase = "waiting_for_source_index")?;
                    tokio::time::sleep(std::time::Duration::from_millis(20)).await;
                }
                Err(error) => return Err(error.into()),
            }
        }
        let root = cache_root.join(&cache_key);
        let existing = TimeIndex::open(
            &root,
            &source_sha256,
            source_bytes,
            limits.index_disk_bytes,
            budget.clone(),
            ticket,
        );
        let index = match existing {
            Ok(Some(index)) => {
                progress(&status, |p| p.cache_reused = true)?;
                index
            }
            cached => {
                if let Err(error) = cached {
                    progress(&status, |p| {
                        p.reason = Some(format!("Rebuilding invalid compact source index: {error}"))
                    })?;
                }
                progress(&status, |p| p.phase = "indexing_source_times")?;
                std::fs::create_dir_all(cache_root)?;
                let staging =
                    cache_root.join(format!(".{}-{}-building", cache_key, std::process::id()));
                if staging.exists() {
                    std::fs::remove_dir_all(&staging)?;
                }
                let _cleanup = StagingDirectory(staging.clone());
                let mut writer =
                    IndexWriter::new(&staging, budget.clone(), limits.index_disk_bytes)?;
                let mut video_writer = super::video_index::VideoIndexBuilder::new(
                    &staging.join("video-index"),
                    budget.clone(),
                    limits.index_disk_bytes,
                )?;
                for store in stores.values() {
                    let manifest = store.lazy.provider().manifest();
                    let mut ids = manifest.col_chunk_ids().to_vec();
                    ids.sort_by_key(|id| {
                        manifest
                            .chunk_row(*id)
                            .map(|row| manifest.col_chunk_byte_offset()[row])
                    });
                    for id in ids {
                        ticket.check()?;
                        let held = load_admitted(path, store, id, &budget, &limits, ticket).await?;
                        let chunk = &held.chunk;
                        video_writer.consume(&store.id.to_string(), chunk, ticket)?;
                        if !chunk.is_static() {
                            for timeline in chunk.timelines().keys() {
                                let rows = TimeKey::rows(&store.id.to_string(), timeline.as_str());
                                writer.append_rows(
                                    &rows,
                                    chunk
                                        .iter_indices(timeline)
                                        .map(|(time, row_id)| RowRecord {
                                            time: time.as_i64(),
                                            row_id: row_id.as_u128(),
                                        }),
                                    ticket,
                                )?;
                                writer.append_times(
                                    &TimeKey::timeline(&store.id.to_string(), timeline.as_str()),
                                    chunk.iter_indices(timeline).map(|(time, _)| time.as_i64()),
                                    ticket,
                                )?;
                                let components = chunk
                                    .component_descriptors()
                                    .map(|d| d.component)
                                    .collect::<std::collections::BTreeSet<_>>();
                                for component in components {
                                    let key = TimeKey {
                                        store: store.id.to_string(),
                                        entity: chunk.entity_path().to_string(),
                                        timeline: timeline.to_string(),
                                        component: component.to_string(),
                                    };
                                    writer.append_times(
                                        &key,
                                        chunk
                                            .iter_component_indices(*timeline, component)
                                            .map(|(time, _)| time.as_i64()),
                                        ticket,
                                    )?;
                                    let nonempty = TimeKey {
                                        component: format!("{}#nonempty", component),
                                        ..key.clone()
                                    };
                                    writer.append_times(
                                        &nonempty,
                                        chunk
                                            .iter_component_indices(*timeline, component)
                                            .zip(chunk.iter_component_offsets(component))
                                            .filter(|(_, span)| !span.is_empty())
                                            .map(|((time, _), _)| time.as_i64()),
                                        ticket,
                                    )?;
                                }
                            }
                        }
                        drop(held);
                        progress(&status, |p| {
                            p.indexed_chunks += 1;
                            p.resident_bytes = budget.used();
                            p.peak_bytes = budget.peak();
                        })?;
                    }
                }
                progress(&status, |p| p.phase = "sorting_source_times")?;
                let videos = video_writer.finish(
                    source_sha256.clone(),
                    source_bytes,
                    limits.sort_bytes,
                    ticket,
                )?;
                let built = writer.finish(
                    source_sha256.clone(),
                    source_bytes,
                    limits.sort_bytes,
                    ticket,
                )?;
                ensure!(
                    built
                        .disk_bytes
                        .checked_add(videos.disk_bytes)
                        .is_some_and(|bytes| bytes <= limits.index_disk_bytes),
                    "Combined source time/video index exceeds external disk allowance"
                );
                drop(videos);
                drop(built);
                ensure!(
                    std::fs::metadata(path)?.len() == source_bytes
                        && file_hash(path, ticket, &budget)? == source_sha256,
                    "RRD source changed while building its exact replay index"
                );
                ticket.check()?;
                if root.exists() {
                    let invalid =
                        cache_root.join(format!(".{}-{}-previous", cache_key, std::process::id()));
                    if invalid.exists() {
                        std::fs::remove_dir_all(&invalid)?;
                    }
                    std::fs::rename(&root, &invalid)?;
                    std::fs::rename(&staging, &root)?;
                    std::fs::remove_dir_all(invalid)?;
                } else {
                    std::fs::rename(&staging, &root)?;
                }
                TimeIndex::open(
                    &root,
                    &source_sha256,
                    source_bytes,
                    limits.index_disk_bytes,
                    budget.clone(),
                    ticket,
                )?
                .context("Completed compact source index is missing")?
            }
        };
        let video_root = root.join("video-index");
        let videos = match super::video_index::VideoIndex::open(
            &video_root,
            &source_sha256,
            source_bytes,
            limits.index_disk_bytes,
            budget.clone(),
            ticket,
        ) {
            Ok(Some(index)) => index,
            cached => {
                if let Err(error) = cached {
                    progress(&status, |p| {
                        p.reason = Some(format!("Rebuilding invalid compact video index: {error}"))
                    })?;
                }
                progress(&status, |p| p.phase = "indexing_video_packets")?;
                let temporary = root.join(format!("video-index-{}-building", std::process::id()));
                if temporary.exists() {
                    std::fs::remove_dir_all(&temporary)?;
                }
                let _cleanup = StagingDirectory(temporary.clone());
                let mut writer = super::video_index::VideoIndexBuilder::new(
                    &temporary,
                    budget.clone(),
                    limits.index_disk_bytes,
                )?;
                for store in stores.values() {
                    let schema = store.lazy.schema();
                    let manifest = store.lazy.provider().manifest();
                    for (entity_path, id) in manifest
                        .col_chunk_entity_path_iter()
                        .zip(manifest.col_chunk_ids())
                    {
                        let relevant = schema.all_components_for_entity(&entity_path).is_some_and(
                            |components| {
                                components.iter().any(|&component| {
                                    schema
                                        .entity_component_descriptor(&entity_path, component)
                                        .and_then(|d| d.archetype)
                                        .is_some_and(|a| {
                                            matches!(
                                                a.as_str(),
                                                "rerun.archetypes.VideoStream"
                                                    | "rerun.archetypes.VideoFrameReference"
                                                    | "rerun.archetypes.Clear"
                                            )
                                        })
                                })
                            },
                        );
                        if relevant {
                            ticket.check()?;
                            let held =
                                load_admitted(path, store, *id, &budget, &limits, ticket).await?;
                            writer.consume(&store.id.to_string(), &held.chunk, ticket)?;
                        }
                    }
                }
                let built = writer.finish(
                    source_sha256.clone(),
                    source_bytes,
                    limits.sort_bytes,
                    ticket,
                )?;
                ensure!(
                    index
                        .disk_bytes
                        .checked_add(built.disk_bytes)
                        .is_some_and(|bytes| bytes <= limits.index_disk_bytes),
                    "Combined source time/video index exceeds external disk allowance"
                );
                drop(built);
                ticket.check()?;
                if video_root.exists() {
                    std::fs::remove_dir_all(&video_root)?;
                }
                std::fs::rename(&temporary, &video_root)?;
                super::video_index::VideoIndex::open(
                    &video_root,
                    &source_sha256,
                    source_bytes,
                    limits.index_disk_bytes,
                    budget.clone(),
                    ticket,
                )?
                .context("Completed compact video index is missing")?
            }
        };
        ensure!(
            index
                .disk_bytes
                .checked_add(videos.disk_bytes)
                .is_some_and(|bytes| bytes <= limits.index_disk_bytes),
            "Combined source time/video index exceeds external disk allowance"
        );
        ensure!(
            SourceStamp::read(path)? == stamp,
            "Finite RRD source changed while preparing replay; reopen the source"
        );
        index.configure_cache(limits.time_cache_bytes)?;
        progress(&status, |p| {
            p.phase = "ready";
            p.resident_bytes = budget.used();
            p.peak_bytes = budget.peak();
        })?;
        #[cfg(feature = "ros")]
        let asset_caches = stores
            .keys()
            .map(|id| (id.clone(), crate::assets::AssetCache::paged(budget.clone())))
            .collect();
        let source = Arc::new(Self {
            stamp,
            metadata,
            blueprint_chunks,
            blueprints: Mutex::new(Default::default()),
            path: path.into(),
            source_sha256,
            stores,
            index,
            uniform: Arc::new(Default::default()),
            videos,
            budget,
            limits,
            progress: status,
            #[cfg(feature = "ros")]
            asset_caches,
            density_caches,
            tensor_ranges,
            _footer: admitted.charges,
        });
        source.metadata()?;
        progress(&source.progress, |p| p.phase = "indexing_uniform_lattices")?;
        super::uniform_index::build(&source, ticket, &root.join("uniform-lattices-v1.json"))
            .await?;
        progress(&source.progress, |p| {
            p.phase = "ready";
            p.resident_bytes = source.budget.used();
            p.peak_bytes = source.budget.peak();
        })?;
        Ok(Some(source))
    }
    /// Finite recordings are immutable. Reject replacement/append/rewrite before
    /// serving any cache hit rather than combining two source generations.
    pub fn validate_source(&self) -> Result<()> {
        ensure!(
            SourceStamp::read(&self.path)? == self.stamp,
            "Finite RRD source changed during replay; reopen the source"
        );
        Ok(())
    }
    pub async fn load_chunk(
        &self,
        store: &str,
        id: ChunkId,
        ticket: &PageTicket,
    ) -> Result<Arc<HeldChunk>> {
        self.validate_source()?;
        let store = self.stores.get(store).context("Unknown paged recording")?;
        let held = load_admitted(&self.path, store, id, &self.budget, &self.limits, ticket).await?;
        self.validate_source()?;
        Ok(Arc::new(held))
    }
}
