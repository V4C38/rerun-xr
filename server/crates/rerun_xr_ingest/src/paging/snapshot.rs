//! Query snapshots own their exact source chunk leases. Cache eviction cannot
//! uncharge or mutate a snapshot that is still extracting an older generation.
use super::{
    budget::{PageCharge, PageTicket},
    context::{SourceIndexScope, with_index},
    plan::CompiledPage,
    source::{HeldChunk, PagedSource},
};
use crate::{Recording, StoreHub};
use anyhow::{Context, Result, ensure};
use re_chunk::ChunkId;
use re_entity_db::EntityDb;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};

pub const QUERY_HEADROOM: u64 = 1024 * 1024;

impl PagedSource {
    pub fn with_metadata<T>(
        &self,
        hub: &mut StoreHub,
        ticket: &PageTicket,
        operation: impl FnOnce(&mut StoreHub) -> Result<T>,
    ) -> Result<T> {
        {
            let result = with_index(
                SourceIndexScope {
                    index: self.index.clone(),
                    stores: Arc::new(self.stores.keys().cloned().collect()),
                    ticket: ticket.clone(),
                    uniform: self.uniform.clone(),
                    video: self.videos.clone(),
                },
                || operation(hub),
            );
            *self
                .blueprints
                .lock()
                .map_err(|_| anyhow::anyhow!("Source blueprint cache poisoned"))? =
                hub.blueprints.borrow().clone();
            result
        }
    }
    /// Complete virtual metadata remains independent of any resident page set.
    pub fn metadata(&self) -> Result<StoreHub> {
        let mut hub = StoreHub::default();
        *hub.blueprints.borrow_mut() = self
            .blueprints
            .lock()
            .unwrap_or_else(|error| error.into_inner())
            .clone();
        for store in self.stores.values() {
            // Preserve original chunk IDs/ranges and leases. Compaction of a
            // sparse resident subset widens latest-at search spans beyond the
            // virtual planner and allocates uncharged replacement chunks.
            let mut db = EntityDb::with_store_config(
                store.id.clone(),
                true,
                re_chunk_store::ChunkStoreConfig::COMPACTION_DISABLED,
            );
            db.add_rrd_manifest_message(store.lazy.provider().manifest().clone());
            db.mark_rrd_manifest_complete();
            // Pinned EntityDb does not populate its logged-entity path/hash
            // catalogs from manifest events. Register those source identities
            // through the public empty-chunk API: ChunkStore rejects empty
            // chunks, so this adds neither physical pages nor invented rows.
            // The schema and all source timestamps still come from the manifest.
            let paths = store
                .lazy
                .provider()
                .manifest()
                .col_chunk_entity_path_iter()
                .collect::<BTreeSet<_>>();
            for path in paths {
                db.add_chunk(&Arc::new(re_chunk::Chunk::empty(ChunkId::new(), path)))?;
            }
            let mut rec = Recording::from_db(db);
            #[cfg(feature = "ros")]
            {
                rec.asset_cache = self.asset_caches[&store.id.to_string()].clone();
            }
            rec.density_cache = self.density_caches[&store.id.to_string()].clone();
            rec.tensor_ranges = self.tensor_ranges[&store.id.to_string()].clone();
            hub.recordings.insert(store.id.clone(), rec);
        }
        for message in &self.metadata.messages {
            hub.ingest(message)?;
        }
        for (store, chunks) in &self.blueprint_chunks {
            let recording = hub
                .recordings
                .get_mut(&self.stores[store].id)
                .context("Unknown blueprint source")?;
            for held in chunks {
                let events = recording.db.add_chunk(&held.chunk)?;
                recording.transforms.process_store_events(events.iter());
            }
        }
        Ok(hub)
    }
}
struct Entry {
    held: Arc<HeldChunk>,
    touch: u64,
}
pub struct PageCache {
    source: Arc<PagedSource>,
    entries: BTreeMap<(String, ChunkId), Entry>,
    clock: u64,
    limit: u64,
}
pub struct QuerySnapshot {
    pub hub: StoreHub,
    pub visible_paths: BTreeSet<String>,
    source: Arc<PagedSource>,
    _chunks: Vec<Arc<HeldChunk>>,
    ticket: PageTicket,
}
impl QuerySnapshot {
    /// After the server validates publication, the committed snapshot follows
    /// the finite source lifetime instead of a superseded extraction request.
    /// This permits valid old-stream ACKs while its replacement is preparing.
    pub fn renew_lease(&mut self, ticket: PageTicket) -> Result<()> {
        ticket.check()?;
        self.source.validate_source()?;
        self.ticket = ticket;
        Ok(())
    }
    pub fn run<T>(&mut self, operation: impl FnOnce(&mut StoreHub) -> Result<T>) -> Result<T> {
        let scope = SourceIndexScope {
            index: self.source.index.clone(),
            stores: Arc::new(self.source.stores.keys().cloned().collect()),
            ticket: self.ticket.clone(),
            uniform: self.source.uniform.clone(),
            video: self.source.videos.clone(),
        };
        self.source.validate_source()?;
        let result = with_index(scope, || operation(&mut self.hub))?;
        *self
            .source
            .blueprints
            .lock()
            .map_err(|_| anyhow::anyhow!("Source blueprint cache poisoned"))? =
            self.hub.blueprints.borrow().clone();
        self.ticket.check()?;
        self.source.validate_source()?;
        Ok(result)
    }
    pub fn page_loan(&self) -> Arc<dyn Send + Sync> {
        Arc::new(self._chunks.clone())
    }
    /// Decoder work retains only its actual source/asset pages, not unrelated
    /// visible point maps or image panels in the same authoritative snapshot.
    pub fn page_loan_for(&self, paths: &[&str]) -> (u64, Arc<dyn Send + Sync>) {
        let chunks = self
            ._chunks
            .iter()
            .filter(|held| {
                paths
                    .iter()
                    .any(|path| held.chunk.entity_path().to_string() == *path)
            })
            .cloned()
            .collect::<Vec<_>>();
        (chunks.iter().map(|held| held.bytes).sum(), Arc::new(chunks))
    }

    pub fn resident_chunk_bytes(&self) -> u64 {
        self._chunks.iter().map(|held| held.bytes).sum()
    }
}
impl PageCache {
    pub fn new(source: Arc<PagedSource>, limit: u64) -> Result<Self> {
        ensure!(
            limit > 0 && limit <= source.budget.limit(),
            "Invalid page cache allowance"
        );
        Ok(Self {
            source,
            entries: BTreeMap::new(),
            clock: 0,
            limit,
        })
    }
    pub fn resident_bytes(&self) -> u64 {
        self.entries.values().map(|entry| entry.held.bytes).sum()
    }
    /// Conversion shares the process budget with cached history. Trim only
    /// unloaned LRU pages before reserving its arena; active snapshots and
    /// decoder loans remain pinned even when this admission must fail.
    pub fn reserve_working(&mut self, bytes: u64, ticket: &PageTicket) -> Result<Arc<PageCharge>> {
        let admission = bytes
            .checked_add(QUERY_HEADROOM)
            .context("Working arena headroom overflow")?;
        loop {
            ticket.check()?;
            match self.source.budget.reserve(admission) {
                Ok(mut charge) => {
                    // Trim optional history while leaving room for bounded index
                    // and control queries that run alongside this conversion.
                    Arc::get_mut(&mut charge)
                        .context("Unpublished working lease shared")?
                        .shrink_to(bytes)?;
                    return Ok(charge);
                }
                Err(error) => {
                    let victim = self
                        .entries
                        .iter()
                        .filter(|(_, entry)| Arc::strong_count(&entry.held) == 1)
                        .min_by_key(|(_, entry)| entry.touch)
                        .map(|(key, _)| key.clone());
                    let Some(victim) = victim else {
                        #[cfg(feature = "ros")]
                        if self.source.clear_asset_caches() {
                            continue;
                        }
                        return Err(error);
                    };
                    self.entries.remove(&victim);
                }
            }
        }
    }
    fn evict(&mut self, protected: &BTreeSet<(String, ChunkId)>, needed: u64) -> Result<()> {
        while self
            .resident_bytes()
            .checked_add(needed)
            .is_none_or(|sum| sum > self.limit)
        {
            let victim = self
                .entries
                .iter()
                .filter(|(key, entry)| {
                    !protected.contains(*key) && Arc::strong_count(&entry.held) == 1
                })
                .min_by_key(|(_, entry)| entry.touch)
                .map(|(key, _)| key.clone());
            let Some(victim) = victim else {
                anyhow::bail!(
                    "Complete visible page set exceeds cache allowance or outstanding query loans"
                )
            };
            self.entries.remove(&victim);
        }
        Ok(())
    }
    pub async fn prepare(
        &mut self,
        plan: &CompiledPage,
        ticket: &PageTicket,
    ) -> Result<QuerySnapshot> {
        ticket.check()?;
        self.source.validate_source()?;
        let required: BTreeSet<_> = plan
            .chunks
            .iter()
            .flat_map(|(store, ids)| ids.iter().map(move |id| (store.clone(), *id)))
            .collect();
        ensure!(required.len() <= 65536, "Unbounded selected source chunks");
        // Reserve each decoder's transient allocation through the process budget.
        // Cache trimming precedes I/O; a pinned older query remains charged.
        for key in &required {
            if self.entries.contains_key(key) {
                continue;
            }
            let store = self
                .source
                .stores
                .get(&key.0)
                .context("Unknown compiled source")?;
            let manifest = store.lazy.provider().manifest();
            let row = manifest
                .chunk_row(key.1)
                .context("Unknown compiled chunk")?;
            let estimate = manifest.col_chunk_byte_size()[row]
                .max(manifest.col_chunk_byte_size_uncompressed()[row]);
            self.evict(&required, estimate)?;
            #[cfg(feature = "ros")]
            if self
                .source
                .budget
                .used()
                .checked_add(estimate)
                .is_none_or(|sum| sum > self.source.budget.limit())
            {
                self.source.clear_asset_caches();
            }
            let held = self.source.load_chunk(&key.0, key.1, ticket).await?;
            self.evict(&required, held.bytes)?;
            self.clock = self.clock.wrapping_add(1);
            self.entries.insert(
                key.clone(),
                Entry {
                    held,
                    touch: self.clock,
                },
            );
        }
        ticket.check()?;
        let mut hub = self.source.metadata()?;
        let mut chunks = Vec::with_capacity(required.len());
        for key in &required {
            self.clock = self.clock.wrapping_add(1);
            let entry = self
                .entries
                .get_mut(key)
                .context("Required source page disappeared")?;
            entry.touch = self.clock;
            let rec = hub
                .recordings
                .get_mut(&self.source.stores[&key.0].id)
                .context("Snapshot store disappeared")?;
            let events = rec.db.add_chunk(&entry.held.chunk)?;
            rec.transforms.process_store_events(events.iter());
            chunks.push(entry.held.clone());
        }
        ticket.check()?;
        self.source.validate_source()?;
        Ok(QuerySnapshot {
            hub,
            visible_paths: plan.visible_paths.clone(),
            source: self.source.clone(),
            _chunks: chunks,
            ticket: ticket.clone(),
        })
    }
}
