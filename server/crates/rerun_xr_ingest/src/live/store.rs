//! Actual StoreHub event, retention and ChunkId admission. No wall/source clock conflation.
use super::{
    dedup::ReconnectWindow,
    dirty::{DirtySnapshot, DirtyTracker},
    memory::{LiveMemory, MemoryReport},
};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk::ChunkId;
use re_log_msg::LogMsg;
use re_log_types::StoreId;
use re_sdk::SizeBytes;
use std::collections::HashMap;

#[derive(Clone, Debug)]
pub struct LiveOptions {
    pub memory_limit: u64,
    pub max_message_bytes: u64,
    pub max_stores: usize,
    pub dedup_chunks: usize,
    pub dirty_paths: usize,
    /// Account upstream's fixed 128MiB quota, one staging message, decoder and application caches.
    pub external_bytes: u64,
}
impl Default for LiveOptions {
    fn default() -> Self {
        Self {
            memory_limit: 2 * 1024 * 1024 * 1024,
            max_message_bytes: 32 * 1024 * 1024,
            max_stores: 8,
            dedup_chunks: 65536,
            dirty_paths: 8192,
            external_bytes: 512 * 1024 * 1024,
        }
    }
}
impl LiveOptions {
    pub fn fixed_external_floor(&self) -> Result<u64> {
        let decoder = self
            .max_message_bytes
            .checked_mul(3)
            .context("Live decoder reservation overflow")?;
        let bookkeeping = (self.dedup_chunks as u64)
            .checked_mul(64)
            .and_then(|n| n.checked_add((self.dirty_paths as u64) * 64))
            .and_then(|n| n.checked_mul(self.max_stores as u64))
            .context("Live bookkeeping reservation overflow")?;
        (160 * 1024 * 1024u64)
            .checked_add(decoder)
            .and_then(|n| n.checked_add(bookkeeping))
            .and_then(|n| n.checked_add(self.max_stores as u64 * 16 * 1024 * 1024))
            .context("Live external reservation overflow")
    }
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.max_message_bytes > 0 && self.max_message_bytes <= self.memory_limit,
            "Invalid live message bounds"
        );
        ensure!(
            (1..=64).contains(&self.max_stores),
            "Invalid live recording bound"
        );
        ensure!(
            (1..=1_000_000).contains(&self.dedup_chunks),
            "Invalid live ChunkId bound"
        );
        ensure!(
            (1..=65536).contains(&self.dirty_paths),
            "Invalid live dirty bound"
        );
        ensure!(
            self.external_bytes >= self.fixed_external_floor()?,
            "Live external reservation omits quota/decoder/bookkeeping floor"
        );
        ensure!(
            self.external_bytes
                .checked_add(self.max_message_bytes)
                .is_some_and(|n| n < self.memory_limit),
            "Live external/queue working set leaves no ingestion memory"
        );
        Ok(())
    }
}
pub struct LiveRecording {
    pub dirty: DirtyTracker,
    pub entity_ids: super::entities::LiveEntityIds,
    pub ids: ReconnectWindow<ChunkId>,
    pub memory: LiveMemory,
    pub messages: u64,
    pub duplicates: u64,
}
pub struct LiveRetention {
    pub options: LiveOptions,
    pub stores: HashMap<StoreId, LiveRecording>,
    pub(super) application_bytes: HashMap<u64, u64>,
    pub(super) base_external_bytes: u64,
}
#[derive(Clone, Debug)]
pub struct LiveTimeline {
    pub name: String,
    pub time_type: re_log_types::TimeType,
    pub range: [i64; 2],
}
#[derive(Clone, Debug)]
pub struct RecordingUpdate {
    pub store_id: StoreId,
    pub timelines: Vec<LiveTimeline>,
    pub dirty: DirtySnapshot,
    pub memory: MemoryReport,
    pub messages: u64,
    pub duplicate_chunks: u64,
    pub resync_required: bool,
}
#[derive(Clone, Debug)]
pub struct LiveIngest {
    pub store_id: StoreId,
    pub duplicate: bool,
    pub revision: u64,
    pub chunk_id: Option<ChunkId>,
}
impl LiveRetention {
    pub fn new(options: LiveOptions) -> Result<Self> {
        options.validate()?;
        Ok(Self {
            base_external_bytes: options.external_bytes,
            application_bytes: HashMap::new(),
            options,
            stores: HashMap::new(),
        })
    }
    pub fn begin_reconnect(&self) -> Result<()> {
        for state in self.stores.values() {
            state.ids.begin_full_replay().map_err(anyhow::Error::msg)?;
        }
        Ok(())
    }
    pub fn acknowledge(&mut self, store: &StoreId, revision: u64) -> bool {
        self.stores
            .get_mut(store)
            .is_some_and(|s| s.dirty.acknowledge(revision))
    }
    pub fn snapshots(&self, hub: &StoreHub) -> Vec<RecordingUpdate> {
        let external_bytes = self
            .options
            .external_bytes
            .saturating_add(hub.live_residency_cache_bytes());
        let mut result: Vec<_> = self
            .stores
            .iter()
            .filter_map(|(id, state)| {
                let recording = hub.recordings.get(id)?;
                Some(RecordingUpdate {
                    store_id: id.clone(),
                    timelines: recording
                        .db
                        .timelines()
                        .into_iter()
                        .filter_map(|(name, timeline)| {
                            recording
                                .db
                                .time_range_for(&name)
                                .map(|range| LiveTimeline {
                                    name: name.to_string(),
                                    time_type: timeline.typ(),
                                    range: [range.min().as_i64(), range.max().as_i64()],
                                })
                        })
                        .collect(),
                    dirty: state.dirty.snapshot(),
                    memory: state.memory.report(&recording.db, external_bytes),
                    messages: state.messages,
                    duplicate_chunks: state.duplicates,
                    resync_required: state.ids.requires_resync(),
                })
            })
            .collect();
        result.sort_by_key(|u| u.store_id.to_string());
        result
    }
    fn ensure_state(&mut self, store: &StoreId) -> Result<()> {
        if !self.stores.contains_key(store) {
            ensure!(
                self.stores.len() < self.options.max_stores,
                "Live source recording count exceeds bound"
            );
            self.stores.insert(
                store.clone(),
                LiveRecording {
                    dirty: DirtyTracker::new(store.clone(), self.options.dirty_paths)
                        .map_err(anyhow::Error::msg)?,
                    entity_ids: super::entities::LiveEntityIds::new(65536, 4 * 1024 * 1024)?,
                    ids: ReconnectWindow::new(self.options.dedup_chunks)
                        .map_err(anyhow::Error::msg)?,
                    memory: LiveMemory::new(
                        self.options.memory_limit,
                        self.options.max_message_bytes,
                    )?,
                    messages: 0,
                    duplicates: 0,
                },
            );
        }
        Ok(())
    }
    /// GC all existing recordings before admission: a quiet old recording cannot monopolize memory.
    pub(super) fn reserve_global(&mut self, hub: &mut StoreHub, incoming: u64) -> Result<()> {
        let base_reserved = self
            .options
            .external_bytes
            .checked_add(incoming)
            .context("Live global reservation overflow")?;
        let cache_bytes = hub.live_residency_cache_bytes();
        let total_chunks = hub
            .recordings
            .values()
            .try_fold(0u64, |n, r| {
                n.checked_add(
                    r.db.storage_engine()
                        .store()
                        .stats()
                        .total()
                        .total_size_bytes,
                )
            })
            .context("Live chunk accounting overflow")?;
        if total_chunks
            .checked_add(base_reserved)
            .and_then(|n| n.checked_add(cache_bytes))
            .is_some_and(|n| n <= self.options.memory_limit)
        {
            return Ok(());
        }
        // CPU model/demux/density caches are reconstructible. Evict these before recorded history.
        hub.clear_live_caches();
        let reserved = base_reserved;
        for _ in 0..2 {
            let total = hub
                .recordings
                .values()
                .try_fold(0u64, |n, r| {
                    n.checked_add(
                        r.db.storage_engine()
                            .store()
                            .stats()
                            .total()
                            .total_size_bytes,
                    )
                })
                .context("Live chunk accounting overflow")?;
            if total
                .checked_add(reserved)
                .is_some_and(|n| n <= self.options.memory_limit)
            {
                return Ok(());
            }
            let mut ids: Vec<_> = hub.recordings.keys().cloned().collect();
            ids.sort_by_key(ToString::to_string);
            for id in ids {
                let others = hub
                    .recordings
                    .iter()
                    .filter(|(other, _)| **other != id)
                    .try_fold(0u64, |n, (_, r)| {
                        n.checked_add(
                            r.db.storage_engine()
                                .store()
                                .stats()
                                .total()
                                .total_size_bytes,
                        )
                    })
                    .context("Live chunk accounting overflow")?;
                let state = self
                    .stores
                    .get_mut(&id)
                    .context("Existing recording lacks live retention state")?;
                let recording = hub.recordings.get_mut(&id).unwrap();
                state.memory.enforce(
                    &mut recording.db,
                    &mut recording.transforms,
                    &mut state.dirty,
                    reserved
                        .checked_add(others)
                        .context("Live global reservation overflow")?,
                )?;
            }
        }
        let total = hub
            .recordings
            .values()
            .try_fold(reserved, |n, r| {
                n.checked_add(
                    r.db.storage_engine()
                        .store()
                        .stats()
                        .total()
                        .total_size_bytes,
                )
            })
            .context("Live total memory overflow")?;
        ensure!(
            total <= self.options.memory_limit,
            "Live protected working set exceeds memory limit; admission stopped"
        );
        Ok(())
    }
}
impl StoreHub {
    /// Full live-owner cache charge. Finite paging already reserves query working
    /// memory separately and continues using the converted-only accessor below.
    pub fn live_residency_cache_bytes(&self) -> u64 {
        self.recordings
            .values()
            .fold(self.live_cache_bytes(), |bytes, recording| {
                bytes.saturating_add(
                    recording
                        .db
                        .storage_engine()
                        .cache()
                        .conservative_heap_size_bytes(),
                )
            })
    }
    /// Converted models shared by live admission and finite paging accounting.
    pub fn live_cache_bytes(&self) -> u64 {
        self.recordings
            .values()
            .map(|recording| {
                let bytes = recording
                    .video_cache
                    .resident_bytes()
                    .saturating_add(recording.density_cache.resident_bytes())
                    .saturating_add(recording.tensor_ranges.bytes());
                #[cfg(feature = "splats")]
                let bytes = bytes.saturating_add(recording.splat_cache.bytes());
                #[cfg(feature = "volumes")]
                let bytes = bytes.saturating_add(recording.volume_cache.bytes());
                #[cfg(feature = "ros")]
                let bytes = bytes.saturating_add(recording.asset_cache.resident_bytes());
                bytes as u64
            })
            .fold(
                self.blueprints.borrow().cached_heap_bytes(),
                u64::saturating_add,
            )
    }
    fn clear_live_caches(&mut self) {
        self.blueprints.get_mut().clear_caches();
        for recording in self.recordings.values_mut() {
            recording
                .db
                .storage_engine()
                .cache()
                .purge_results_preserving_clear_knowledge();
            recording.video_cache = Default::default();
            recording.density_cache = Default::default();
            recording.tensor_ranges.clear();
            #[cfg(feature = "splats")]
            recording.splat_cache.clear();
            #[cfg(feature = "volumes")]
            recording.volume_cache.clear();
            #[cfg(feature = "ros")]
            {
                recording.asset_cache = Default::default();
            }
        }
    }
    pub fn ingest_live(
        &mut self,
        message: &LogMsg,
        retention: &mut LiveRetention,
    ) -> Result<LiveIngest> {
        let bytes = message.total_size_bytes();
        ensure!(
            bytes <= retention.options.max_message_bytes,
            "Live message exceeds bounded ingestion allocation"
        );
        let id = message.store_id().clone();
        ensure!(
            matches!(message, LogMsg::SetStoreInfo(_)) || self.recordings.contains_key(&id),
            "Live data arrived before SetStoreInfo"
        );
        retention.ensure_state(&id)?;
        let chunk_id = match message {
            LogMsg::ArrowMsg(_, arrow) => Some(arrow.batch.chunk_id()),
            _ => None,
        };
        if chunk_id.is_some_and(|chunk| retention.stores[&id].ids.contains(&chunk)) {
            let state = retention.stores.get_mut(&id).unwrap();
            state.duplicates = state.duplicates.saturating_add(1);
            return Ok(LiveIngest {
                store_id: id,
                duplicate: true,
                revision: state.dirty.snapshot().revision,
                chunk_id,
            });
        }
        let new_paths = match message {
            LogMsg::ArrowMsg(_, arrow) => retention.stores[&id]
                .entity_ids
                .prepare(arrow.batch.entity_path())?,
            _ => Vec::new(),
        };
        // Candidate is already parsed by upstream; reserve its complete size before mutating EntityDb.
        retention.reserve_global(self, bytes)?;
        let events = self.ingest_with_events(message)?;
        if matches!(message, LogMsg::SetStoreInfo(_)) {
            // Result histories may grow during paused/failed queries without new sensor rows.
            // Enable the cutoff inside the SDK query boundary, not merely on later ingestion.
            self.recordings[&id]
                .db
                .storage_engine()
                .cache()
                .set_results_capacity_bytes(16 * 1024 * 1024);
        }
        let state = retention.stores.get_mut(&id).unwrap();
        state
            .dirty
            .process(events.iter())
            .map_err(anyhow::Error::msg)?;
        state.entity_ids.commit(new_paths);
        state.messages = state.messages.saturating_add(1);
        if let Some(chunk) = chunk_id {
            state.ids.committed(chunk);
        }
        let revision = state.dirty.snapshot().revision;
        // Blueprint chunks have their own StoreId and activation emits no ChunkStoreEvents.
        // Invalidate sibling recordings explicitly, never unrelated applications.
        if !id.is_recording() {
            for (recording_id, sibling) in &mut retention.stores {
                if recording_id.is_recording()
                    && recording_id.application_id() == id.application_id()
                {
                    sibling.dirty.invalidate_full();
                }
            }
        }
        // Release event Arcs before measuring actual resident storage.
        drop(events);
        retention.reserve_global(self, 0)?;
        Ok(LiveIngest {
            store_id: id,
            duplicate: false,
            revision,
            chunk_id,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn messages() -> Result<Vec<LogMsg>> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("m4_retention_integration").memory()?;
        for frame in 0..8 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "sensor",
                &re_sdk_types::archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
            rec.flush_blocking()?;
        }
        Ok(storage.take())
    }
    #[test]
    fn actual_sdk_blueprint_activation_invalidates_only_same_application_recordings() -> Result<()>
    {
        let mut hub = StoreHub::default();
        let mut retention = LiveRetention::new(LiveOptions::default())?;
        for message in messages()? {
            hub.ingest_live(&message, &mut retention)?;
        }
        let fixture = crate::blueprint::fixture::messages()?;
        for message in &fixture {
            hub.ingest_live(message, &mut retention)?;
        }
        let activation = fixture
            .iter()
            .find(|message| matches!(message, LogMsg::BlueprintActivationCommand(_)))
            .context("Missing SDK blueprint activation")?;
        let app = activation.store_id().application_id();
        let before = retention
            .stores
            .iter()
            .map(|(id, state)| (id.clone(), state.dirty.snapshot().revision))
            .collect::<HashMap<_, _>>();
        for (id, revision) in &before {
            assert!(retention.acknowledge(id, *revision));
        }
        hub.ingest_live(activation, &mut retention)?;
        let mut affected = 0;
        let mut unaffected = 0;
        for (id, revision) in before {
            if !id.is_recording() {
                continue;
            }
            let dirty = retention.stores[&id].dirty.snapshot_since(revision);
            if id.application_id() == app {
                assert!(dirty.full && dirty.urgent);
                assert!(dirty.revision > revision);
                affected += 1;
            } else {
                assert!(dirty.is_empty());
                unaffected += 1;
            }
        }
        assert!(affected > 0 && unaffected > 0);
        Ok(())
    }
    #[test]
    fn actual_sdk_reconnect_deduplicates_exact_chunkids_and_expired_history_requires_resync()
    -> Result<()> {
        let messages = messages()?;
        let mut hub = StoreHub::default();
        let mut retention = LiveRetention::new(LiveOptions::default())?;
        for message in &messages {
            hub.ingest_live(message, &mut retention)?;
        }
        let count: usize = retention.stores.values().map(|s| s.ids.len()).sum();
        assert!(count > 0);
        retention.begin_reconnect()?;
        let mut duplicates = 0;
        for message in &messages {
            duplicates += usize::from(hub.ingest_live(message, &mut retention)?.duplicate);
        }
        assert_eq!(duplicates, count);
        assert_eq!(
            retention
                .stores
                .values()
                .map(|s| s.ids.len())
                .sum::<usize>(),
            count
        );
        let mut small = LiveRetention::new(LiveOptions {
            dedup_chunks: 1,
            ..Default::default()
        })?;
        let mut other = StoreHub::default();
        for message in &messages {
            other.ingest_live(message, &mut small)?;
        }
        assert!(small.begin_reconnect().is_err());
        assert!(small.stores.values().any(|s| s.ids.requires_resync()));
        Ok(())
    }
    #[test]
    fn failed_oversized_ingest_does_not_commit_chunkid_or_drop_prior_dirty_revision() -> Result<()>
    {
        let messages = messages()?;
        let mut hub = StoreHub::default();
        let mut retention = LiveRetention::new(LiveOptions::default())?;
        for message in &messages {
            if matches!(message, LogMsg::SetStoreInfo(_)) {
                hub.ingest_live(message, &mut retention)?;
            }
        }
        let message = messages
            .iter()
            .find(|m| matches!(m, LogMsg::ArrowMsg(..)))
            .unwrap();
        let id = message.store_id();
        let revision = retention.stores[id].dirty.snapshot().revision;
        retention.options.max_message_bytes = 1;
        assert!(hub.ingest_live(message, &mut retention).is_err());
        assert_eq!(retention.stores[id].ids.len(), 0);
        assert_eq!(retention.stores[id].dirty.snapshot().revision, revision);
        retention.options.max_message_bytes = 32 * 1024 * 1024;
        assert!(!hub.ingest_live(message, &mut retention)?.duplicate);
        Ok(())
    }
}
#[cfg(test)]
mod global_memory_tests {
    use super::*;
    #[cfg(feature = "splats")]
    #[test]
    fn converted_splat_cache_is_charged_and_evicted_before_source_history() -> Result<()> {
        let mut options = LiveOptions {
            max_stores: 1,
            dedup_chunks: 128,
            dirty_paths: 64,
            max_message_bytes: 2 * 1024 * 1024,
            ..Default::default()
        };
        options.external_bytes = options.fixed_external_floor()?;
        options.memory_limit = options.external_bytes + 3 * 1024 * 1024;
        let mut retention = LiveRetention::new(options)?;
        let mut hub = StoreHub::default();
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("splat_live_cache_budget").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time_sequence("frame", 0);
        rec.log(
            "s",
            &re_sdk_types::archetypes::GaussianSplats3D::new(
                (0..100000).map(|i| [i as f32 * 0.001, 0., 1.]),
            )
            .with_scales([[0.01, 0.02, 0.03]]),
        )?;
        rec.flush_blocking()?;
        for message in memory.take() {
            hub.ingest_live(&message, &mut retention)?;
        }
        let before = retention.snapshots(&hub)[0].memory.chunk_bytes;
        let id = hub.catalog()[0].store_id.clone();
        let quotas = std::collections::BTreeMap::from([("/s".to_string(), 100000)]);
        drop(hub.splats_at(
            &id,
            "frame",
            0,
            5,
            0,
            &crate::pose_options::GeometryOptions::default(),
            &quotas,
            None,
        )?);
        assert!(hub.live_cache_bytes() > 3 * 1024 * 1024);
        retention.reserve_global(&mut hub, 0)?;
        assert_eq!(hub.live_cache_bytes(), 0);
        let after = retention.snapshots(&hub);
        assert_eq!(after[0].memory.chunk_bytes, before);
        assert!(!after[0].memory.history_truncated);
        Ok(())
    }

    #[cfg(feature = "volumes")]
    #[test]
    fn converted_volume_cache_is_charged_and_evicted_before_recorded_history() -> Result<()> {
        let mut options = LiveOptions {
            max_stores: 1,
            dedup_chunks: 128,
            dirty_paths: 64,
            max_message_bytes: 1024 * 1024,
            ..Default::default()
        };
        options.external_bytes = options.fixed_external_floor()?;
        options.memory_limit = options.external_bytes + 3 * 1024 * 1024;
        let mut retention = LiveRetention::new(options)?;
        let mut hub = StoreHub::default();
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("volume_cache_admission").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "points",
            &re_sdk_types::archetypes::Points3D::new([[1., 2., 3.]]),
        )?;
        rec.flush_blocking()?;
        for message in memory.take() {
            hub.ingest_live(&message, &mut retention)?;
        }
        let before = retention.snapshots(&hub)[0].memory.chunk_bytes;
        hub.recordings
            .values_mut()
            .next()
            .unwrap()
            .volume_cache
            .insert(
                1,
                std::sync::Arc::new(rerun_xr_protocol::volumes::VolumeTile {
                    dimensions: [128; 3],
                    format: 2,
                    colormap: 1,
                    voxel_size: [1.; 3],
                    value_range: [0., 1.],
                    gamma: 1.,
                    optical_density: 1.,
                    values: vec![0; 128 * 128 * 128],
                }),
            );
        assert!(hub.live_cache_bytes() > 4 * 1024 * 1024);
        retention.reserve_global(&mut hub, 0)?;
        assert_eq!(hub.live_cache_bytes(), 0);
        let after = retention.snapshots(&hub);
        assert_eq!(after[0].memory.chunk_bytes, before);
        assert!(!after[0].memory.history_truncated);
        Ok(())
    }
    #[test]
    fn all_recordings_share_one_retention_budget_with_sticky_actual_gc() -> Result<()> {
        let mut options = LiveOptions {
            max_stores: 2,
            dedup_chunks: 128,
            dirty_paths: 64,
            max_message_bytes: 1024 * 1024,
            ..Default::default()
        };
        options.external_bytes = options.fixed_external_floor()?;
        options.memory_limit = options.external_bytes + 3 * 1024 * 1024;
        let mut hub = StoreHub::default();
        let mut retention = LiveRetention::new(options.clone())?;
        for source in 0..2 {
            let (rec, memory) = re_sdk::RecordingStreamBuilder::new(
                ["m4_global_memory_0", "m4_global_memory_1"][source],
            )
            .memory()?;
            rec.log_static(
                "calibration",
                &re_sdk_types::archetypes::Points3D::new([[1., 2., 3.]]),
            )?;
            rec.flush_blocking()?;
            for frame in 0..16 {
                rec.set_time_sequence("frame", frame);
                rec.log(
                    "points",
                    &re_sdk_types::archetypes::Points3D::new(
                        (0..65536).map(|i| [i as f32, frame as f32, 0.]),
                    ),
                )?;
                rec.flush_blocking()?;
            }
            for message in memory.take() {
                hub.ingest_live(&message, &mut retention)?;
                let chunks: u64 = retention
                    .snapshots(&hub)
                    .iter()
                    .map(|r| r.memory.chunk_bytes)
                    .sum();
                assert!(chunks + options.external_bytes <= options.memory_limit);
            }
        }
        let snapshots = retention.snapshots(&hub);
        assert_eq!(snapshots.len(), 2);
        assert!(snapshots.iter().any(|r| r.memory.history_truncated));
        assert!(snapshots.iter().all(|r| r.memory.static_bytes > 0));
        Ok(())
    }
}
