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
            let events = db.gc(&GarbageCollectionOptions {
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
