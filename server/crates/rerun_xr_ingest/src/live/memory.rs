//! Source retention budget, measured from real chunk-store accounting plus caller-owned residency.
use super::dirty::DirtyTracker;
use anyhow::{Result, ensure};
use re_chunk_store::{
    ChunkDeletionReason, ChunkStoreDiff, GarbageCollectionOptions, GarbageCollectionTarget,
};
use re_entity_db::EntityDb;
use re_tf::TransformResolutionCache;
#[derive(Clone, Debug)]
pub struct MemoryReport {
    pub chunk_bytes: u64,
    pub external_bytes: u64,
    pub total_bytes: u64,
    pub limit_bytes: u64,
    pub excess_bytes: u64,
    pub static_bytes: u64,
    pub removed_chunks: usize,
    pub history_truncated: bool,
}
pub struct LiveMemory {
    limit: u64,
    max_incoming: u64,
    history_truncated: bool,
    max_gc_passes: usize,
}
impl LiveMemory {
    pub fn new(limit: u64, max_incoming: u64) -> Result<Self> {
        ensure!(
            limit > 0 && max_incoming > 0 && max_incoming <= limit,
            "Invalid live memory bounds"
        );
        Ok(Self {
            limit,
            max_incoming,
            history_truncated: false,
            max_gc_passes: 4,
        })
    }
    pub fn report(&self, db: &EntityDb, external_bytes: u64) -> MemoryReport {
        let stats = db.storage_engine().store().stats();
        let chunk_bytes = stats.total().total_size_bytes;
        let total_bytes = chunk_bytes.saturating_add(external_bytes);
        MemoryReport {
            chunk_bytes,
            external_bytes,
            total_bytes,
            limit_bytes: self.limit,
            excess_bytes: total_bytes.saturating_sub(self.limit),
            static_bytes: stats.static_chunks.total_size_bytes,
            removed_chunks: 0,
            history_truncated: self.history_truncated,
        }
    }
    /// `external_bytes` must include model/blob caches, decoder buffers, transform
    /// caches and other memory retained outside ChunkStore. This helper does not
    /// mislabel raw chunk bytes as complete process RSS.
    pub fn enforce(
        &mut self,
        db: &mut EntityDb,
        transforms: &mut TransformResolutionCache,
        dirty: &mut DirtyTracker,
        external_bytes: u64,
    ) -> Result<MemoryReport> {
        let mut removed = 0;
        for _ in 0..self.max_gc_passes {
            let report = self.report(db, external_bytes);
            if report.excess_bytes == 0 {
                break;
            }
            let protected_chunks = crate::video::latest_gop_chunks(db)?.into_iter().collect();
            let events = db.gc_with_options(&GarbageCollectionOptions {
                target: GarbageCollectionTarget::DropAtLeastBytes(report.excess_bytes),
                time_budget: std::time::Duration::from_millis(10),
                protect_latest: 1,
                protected_chunks,
                ..GarbageCollectionOptions::gc_everything()
            });
            if events.is_empty() {
                break;
            }
            transforms.process_store_events(events.iter());
            dirty.process(events.iter()).map_err(anyhow::Error::msg)?;
            for event in &events {
                if let ChunkStoreDiff::Deletion(deletion) = &event.diff
                    && deletion.reason == ChunkDeletionReason::GarbageCollection
                {
                    removed += 1;
                    self.history_truncated |= !deletion.is_static();
                }
            }
            // Dropping the event Arcs is necessary before measuring reclaimed residency.
            drop(events);
        }
        let mut report = self.report(db, external_bytes);
        report.removed_chunks = removed;
        Ok(report)
    }
    /// Call before accepting a new message. A protected static/latest working set
    /// that cannot fit is a visible admission error, not permission to grow forever.
    pub fn reserve(
        &mut self,
        db: &mut EntityDb,
        transforms: &mut TransformResolutionCache,
        dirty: &mut DirtyTracker,
        incoming_bytes: u64,
        external_bytes: u64,
    ) -> Result<MemoryReport> {
        ensure!(
            incoming_bytes <= self.max_incoming,
            "Incoming live message exceeds bounded allocation limit"
        );
        let reserved = external_bytes
            .checked_add(incoming_bytes)
            .ok_or_else(|| anyhow::anyhow!("Live reservation overflow"))?;
        let report = self.enforce(db, transforms, dirty, reserved)?;
        ensure!(
            report.excess_bytes == 0,
            "Live protected working set exceeds memory limit by {} bytes",
            report.excess_bytes
        );
        Ok(report)
    }
}

#[cfg(test)]
mod tests {
    use super::LiveMemory;
    use crate::live::dirty::DirtyTracker;
    use re_sdk_types::archetypes as a;
    #[test]
    fn gc_publishes_cached_query_row_count_and_transform_invalidations() -> anyhow::Result<()> {
        use anyhow::Context;
        use re_chunk_store::{ChunkStoreConfig, LatestAtQuery};
        use re_log_types::EntityPath;
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("live_cached_gc").memory()?;
        rec.disable_timeline("log_time");
        rec.disable_timeline("log_tick");
        rec.log_static("calibration", &a::Points3D::new([[1., 2., 3.]]))?;
        for frame in 0..64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "sensor/points",
                &a::Points3D::new((0..4096).map(|i| [i as f32, frame as f32, 0.])),
            )?;
            rec.log(
                "sensor",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
            if frame == 31 {
                rec.log("sensor", &a::Clear::recursive())?;
            }
            rec.flush_blocking()?;
        }
        let messages = storage.take();
        let id = messages
            .iter()
            .find(|m| m.store_id().is_recording())
            .unwrap()
            .store_id()
            .clone();
        let mut config = ChunkStoreConfig::from_env().unwrap_or_default();
        config.chunk_max_rows = 0;
        let mut db = re_entity_db::EntityDb::with_store_config(id.clone(), true, config);
        for message in &messages {
            db.add_log_msg(message)?;
        }
        let component = a::Points3D::descriptor_positions().component;
        let path = EntityPath::from("sensor/points");
        // Populate query-cache entries which must not outlive physical source history.
        for time in [0, 16, 32, 63] {
            assert_eq!(
                db.latest_at(
                    &LatestAtQuery::new("frame".into(), time),
                    &path,
                    [component]
                )
                .component_batch_raw(component)
                .map(|a| a.len()),
                Some(4096)
            );
        }
        let before_rows = db.num_temporal_rows_on_timeline(&"frame".into());
        assert_eq!(before_rows, 129);
        let before_bytes = db.storage_engine().store().stats().total().total_size_bytes;
        let mut transforms = re_tf::TransformResolutionCache::new(&db);
        transforms.ensure_timeline_is_initialized(db.storage_engine().store(), "frame".into());
        let mut dirty = DirtyTracker::new(id.clone(), 64).unwrap();
        let mut memory = LiveMemory::new(before_bytes / 3, 1024)?;
        let report = memory.enforce(&mut db, &mut transforms, &mut dirty, 0)?;
        assert!(report.removed_chunks > 0 && report.history_truncated);
        let physical_rows: u64 = db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.timelines().contains_key(&"frame".into()))
            .map(|chunk| chunk.num_rows() as u64)
            .sum();
        assert!(physical_rows < before_rows);
        assert_eq!(
            db.num_temporal_rows_on_timeline(&"frame".into()),
            physical_rows,
            "Private EntityDb metadata must consume the same deletion events as the query cache"
        );
        assert!(
            db.latest_at(&LatestAtQuery::new("frame".into(), 0), &path, [component])
                .component_batch_raw(component)
                .is_none(),
            "Collected old row must not be resurrected from cache"
        );
        assert_eq!(
            db.latest_at(&LatestAtQuery::new("frame".into(), 63), &path, [component])
                .component_batch_raw(component)
                .map(|a| a.len()),
            Some(4096)
        );
        let mut hub = crate::StoreHub::default();
        let mut recording = crate::Recording::from_db(db);
        recording.transforms = transforms;
        hub.recordings.insert(id, recording);
        let samples = hub.sample("frame", &[63, 0, 63], &[path], &EntityPath::root())?;
        assert_eq!(samples[0].point_count, Some(4096));
        assert_eq!(samples[1].point_count, None);
        assert_eq!(samples[2].point_count, Some(4096));
        let matrix = samples[0]
            .target_from_entity
            .context("Latest transform missing after GC")?;
        assert_eq!(&matrix[9..12], &[63., 0., 0.]);
        assert_eq!(samples[2].target_from_entity, Some(matrix));
        Ok(())
    }

    #[test]
    fn real_gc_reports_truncation_and_preserves_static_with_atomic_reservations()
    -> anyhow::Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("isolated_live_gc").memory()?;
        rec.log_static("calibration", &a::Points3D::new([[1., 2., 3.]]))?;
        rec.flush_blocking()?;
        for frame in 0..64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "sensor/points",
                &a::Points3D::new((0..16384).map(|i| [i as f32, frame as f32, 0.])),
            )?;
            rec.flush_blocking()?;
        }
        let messages = storage.take();
        let id = messages
            .iter()
            .find(|m| m.store_id().is_recording())
            .unwrap()
            .store_id()
            .clone();
        let mut db = re_entity_db::EntityDb::new(id.clone());
        for message in messages {
            db.add_log_msg(&message)?;
        }
        let mut tf = re_tf::TransformResolutionCache::new(&db);
        let mut dirty = DirtyTracker::new(id, 64).unwrap();
        dirty.acknowledge(dirty.snapshot().revision);
        let before = db.storage_engine().store().stats().total().total_size_bytes;
        let static_before = db
            .storage_engine()
            .store()
            .stats()
            .static_chunks
            .total_size_bytes;
        let mut memory = LiveMemory::new(before / 2, 1024)?;
        let report = memory.enforce(&mut db, &mut tf, &mut dirty, 0)?;
        assert!(report.removed_chunks > 0, "{report:?}");
        assert!(report.history_truncated);
        assert_eq!(report.static_bytes, static_before);
        assert!(report.chunk_bytes < before);
        assert!(!dirty.snapshot().is_empty());
        let after = report.chunk_bytes;
        assert!(
            memory
                .reserve(&mut db, &mut tf, &mut dirty, 1025, 0)
                .is_err()
        );
        assert_eq!(memory.report(&db, 0).chunk_bytes, after);
        assert!(memory.report(&db, 0).history_truncated);
        assert!(
            memory
                .reserve(&mut db, &mut tf, &mut dirty, 1, u64::MAX)
                .is_err()
        );
        Ok(())
    }
}
