//! Source-wide uniform-Boxes lattice generations, independent of resident pages.
//! The earliest qualifying multi-cell center update defines each exact
//! size/orientation/lattice phase. Future updates may therefore define the
//! authoritative anchor for an earlier single-cell row, matching eager replay.
use super::{
    budget::{PageCharge, PageTicket},
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::PagedSource,
};
use crate::grids::uniform::{Lattice, candidate, cell, compatible};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_sdk_types::archetypes::Boxes3D;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::{Arc, Mutex},
};
const MAX_SEEDS: usize = 65536;
const MAX_BYTES: u64 = 16 * 1024 * 1024;
#[derive(Default)]
pub(crate) struct UniformIndex {
    state: Mutex<State>,
}
#[derive(Default)]
struct State {
    entries: BTreeMap<(String, String, String), Vec<Lattice>>,
    charges: Vec<Arc<PageCharge>>,
    bytes: u64,
    seeds: usize,
}
impl UniformIndex {
    #[cfg(all(test, feature = "ros"))]
    pub(crate) fn seed_count(&self, store: &str, timeline: &str) -> usize {
        self.state
            .lock()
            .unwrap()
            .entries
            .iter()
            .filter(|((s, t, _), _)| s == store && t == timeline)
            .map(|(_, v)| v.len())
            .sum()
    }
    pub(crate) fn find(
        &self,
        store: &str,
        timeline: &str,
        path: &str,
        current: &Lattice,
        center: [f32; 3],
    ) -> Result<Option<Lattice>> {
        let state = self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Uniform lattice index poisoned"))?;
        Ok(state
            .entries
            .get(&(store.to_owned(), timeline.to_owned(), path.to_owned()))
            .and_then(|entries| {
                entries
                    .iter()
                    .find(|seed| compatible(seed, current) && cell(seed, center).is_some())
            })
            .cloned())
    }
    fn insert(
        &self,
        key: (String, String, String),
        seed: Lattice,
        center: [f32; 3],
        source: &PagedSource,
    ) -> Result<()> {
        let mut state = self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Uniform lattice index poisoned"))?;
        if state.entries.get(&key).is_some_and(|entries| {
            entries
                .iter()
                .any(|old| compatible(old, &seed) && cell(old, center).is_some())
        }) {
            return Ok(());
        }
        // Includes tree, strings, vector capacity, charge handles and allocator
        // overhead. Admission precedes allocation/publication of each seed.
        let bytes = 1024u64
            .checked_add((key.0.len() + key.1.len() + key.2.len()) as u64 * 2)
            .context("Uniform seed byte overflow")?;
        ensure!(
            state.seeds < MAX_SEEDS
                && state
                    .bytes
                    .checked_add(bytes)
                    .is_some_and(|bytes| bytes <= MAX_BYTES),
            "Recorded uniform lattice metadata exceeds bounded seed allowance"
        );
        let charge = source.budget.reserve(bytes)?;
        state.entries.entry(key).or_default().push(seed);
        state.charges.push(charge);
        state.seeds += 1;
        state.bytes += bytes;
        Ok(())
    }
}
pub(crate) async fn build(
    source: &Arc<PagedSource>,
    ticket: &PageTicket,
    cache: &std::path::Path,
) -> Result<()> {
    if load(source, ticket, cache)? {
        return Ok(());
    }

    let metadata = source.metadata()?;
    let mut pages = PageCache::new(source.clone(), source.budget.limit().min(256 * 1024 * 1024))?;
    for (store_id, recording) in &metadata.recordings {
        if !store_id.is_recording() {
            continue;
        }
        let store = store_id.to_string();
        let timelines = recording.db.timelines();
        let schema = {
            let engine = recording.db.storage_engine();
            engine.store().schema().clone()
        };
        for path in recording.db.sorted_entity_paths() {
            let component = Boxes3D::descriptor_centers().component;
            if !schema
                .all_components_for_entity(path)
                .is_some_and(|components| components.contains(&component))
            {
                continue;
            }
            for name in timelines.keys() {
                ticket.check()?;
                let key = super::index::TimeKey {
                    store: store.clone(),
                    timeline: name.to_string(),
                    entity: path.to_string(),
                    component: component.to_string(),
                };
                let times = source.index.times(&key, ticket)?;
                // Static center rows are absent from temporal indices, but the
                // eager first-anchor scan includes them before all temporal rows.
                let static_time = {
                    let engine = recording.db.storage_engine();
                    engine
                        .store()
                        .entity_has_static_component(path, component)
                        .then_some(i64::MIN)
                };
                for time in static_time
                    .into_iter()
                    .chain(times.iter().flat_map(|times| times.iter().copied()))
                {
                    ticket.check()?;
                    let plan = PagePlan {
                        store: store.clone(),
                        timeline: name.to_string(),
                        cursor: time,
                        entities: vec![PageEntity {
                            path: path.to_string(),
                            spatial: false,
                            range: None,
                            sample_times: vec![],
                        }],
                        origins: BTreeSet::new(),
                        class_caps: vec![30],
                    }
                    .compile(source, &metadata, ticket)?;
                    let snapshot = pages.prepare(&plan, ticket).await?;
                    let recording = snapshot
                        .hub
                        .recordings
                        .get(store_id)
                        .context("Uniform seed snapshot lost source")?;
                    if let Some((seed, centers)) =
                        candidate(&recording.db, &LatestAtQuery::new(*name, time), path)?
                        && centers.len() > 1
                    {
                        source.uniform.insert(
                            (store.clone(), name.to_string(), path.to_string()),
                            seed,
                            centers[0].0.0,
                            source,
                        )?;
                    }
                }
            }
        }
    }
    save(source, ticket, cache)?;
    Ok(())
}

#[derive(serde::Serialize, serde::Deserialize)]
struct SeedRecord {
    store: String,
    timeline: String,
    path: String,
    size: [f64; 3],
    rotation: [f64; 4],
    anchor: [f64; 3],
}
#[derive(serde::Serialize, serde::Deserialize)]
struct Envelope {
    source: String,
    sdk: String,
    checksum: String,
    seeds: Vec<SeedRecord>,
}
fn checksum(seeds: &[SeedRecord]) -> Result<String> {
    use sha2::{Digest as _, Sha256};
    Ok(format!("{:x}", Sha256::digest(serde_json::to_vec(seeds)?)))
}
fn load(source: &PagedSource, ticket: &PageTicket, path: &std::path::Path) -> Result<bool> {
    let file = match std::fs::File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(false),
        Err(error) => return Err(error.into()),
    };
    let bytes = file.metadata()?.len();
    if bytes > MAX_BYTES {
        return Ok(false);
    }
    ensure!(
        source
            .index
            .disk_bytes
            .checked_add(bytes)
            .is_some_and(|total| total <= source.limits.index_disk_bytes),
        "Combined source index exceeds external disk allowance"
    );
    let _scratch = source.budget.reserve(
        bytes
            .checked_mul(8)
            .and_then(|v| v.checked_add(65536))
            .context("Uniform seed parse admission overflow")?,
    )?;
    let envelope: Envelope = match serde_json::from_reader(file) {
        Ok(value) => value,
        Err(_) => return Ok(false),
    };
    if envelope.source != source.source_sha256
        || envelope.sdk != super::index::PINNED_SDK
        || envelope.seeds.len() > MAX_SEEDS
        || checksum(&envelope.seeds)? != envelope.checksum
    {
        return Ok(false);
    }
    // Validate the complete cache before publishing any rows. A corrupt suffix
    // cannot leave a partial catalog that would redefine the earliest anchor.
    for row in &envelope.seeds {
        if [&row.store, &row.timeline, &row.path]
            .iter()
            .any(|value| value.len() > 4096)
            || !source.stores.contains_key(&row.store)
            || row.size.iter().any(|v| !v.is_finite() || *v <= 0.)
            || row.anchor.iter().any(|v| !v.is_finite())
            || row.rotation.iter().any(|v| !v.is_finite())
            || (glam::DQuat::from_array(row.rotation).length_squared() - 1.).abs() > 1e-8
        {
            return Ok(false);
        }
    }
    for row in envelope.seeds {
        ticket.check()?;
        let lattice = Lattice {
            size: glam::DVec3::from_array(row.size),
            rotation: glam::DQuat::from_array(row.rotation),
            anchor: glam::DVec3::from_array(row.anchor),
        };
        // Anchor's first cell center is reconstructible without retaining any
        // historical geometry buffer or relying on f32 rounding for the key.
        let mut state = source
            .uniform
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Uniform lattice index poisoned"))?;
        let bytes = 1024 + (row.store.len() + row.timeline.len() + row.path.len()) as u64 * 2;
        ensure!(
            state.seeds < MAX_SEEDS
                && state
                    .bytes
                    .checked_add(bytes)
                    .is_some_and(|n| n <= MAX_BYTES),
            "Cached uniform seed allowance exceeded"
        );
        let charge = source.budget.reserve(bytes)?;
        state
            .entries
            .entry((row.store, row.timeline, row.path))
            .or_default()
            .push(lattice);
        state.charges.push(charge);
        state.seeds += 1;
        state.bytes += bytes;
    }
    Ok(true)
}
fn save(source: &PagedSource, ticket: &PageTicket, path: &std::path::Path) -> Result<()> {
    ticket.check()?;
    let state = source
        .uniform
        .state
        .lock()
        .map_err(|_| anyhow::anyhow!("Uniform lattice index poisoned"))?;
    let _scratch = source.budget.reserve(
        state
            .bytes
            .checked_mul(4)
            .and_then(|n| n.checked_add(65536))
            .context("Uniform seed serialization admission overflow")?,
    )?;
    let seeds = state
        .entries
        .iter()
        .flat_map(|((store, timeline, path), rows)| {
            rows.iter().map(move |row| SeedRecord {
                store: store.clone(),
                timeline: timeline.clone(),
                path: path.clone(),
                size: row.size.to_array(),
                rotation: row.rotation.to_array(),
                anchor: row.anchor.to_array(),
            })
        })
        .collect::<Vec<_>>();
    let envelope = Envelope {
        source: source.source_sha256.clone(),
        sdk: super::index::PINNED_SDK.into(),
        checksum: checksum(&seeds)?,
        seeds,
    };
    let bytes = serde_json::to_vec(&envelope)?;
    ensure!(
        bytes.len() as u64 <= MAX_BYTES,
        "Uniform seed serialized cache exceeds disk allowance"
    );
    ensure!(
        source
            .index
            .disk_bytes
            .checked_add(bytes.len() as u64)
            .is_some_and(|total| total <= source.limits.index_disk_bytes),
        "Combined source index exceeds external disk allowance"
    );
    let temporary = tempfile::NamedTempFile::new_in(
        path.parent().context("Uniform seed cache has no parent")?,
    )?;
    std::fs::write(temporary.path(), bytes)?;
    ticket.check()?;
    temporary.persist(path).map_err(|error| error.error)?;
    Ok(())
}
