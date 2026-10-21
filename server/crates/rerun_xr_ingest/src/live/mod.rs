//! M4 owned live source, retention and transactional wall-clock scheduling.
pub mod caps;
pub mod dedup;
pub mod dirty;
pub mod memory;
pub mod ring;
pub type ChunkIdWindow = dedup::ReconnectWindow<re_chunk::ChunkId>;

pub mod barrier;
pub mod owner;
pub mod proxy;
pub mod session;
pub mod store;

/// Follow-live extraction chooses newest component rows; wall-clock caps are enforced by session.
/// The closure must complete synchronously, without returning deferred work/futures.
pub fn with_latest_samples<T>(operation: impl FnOnce() -> anyhow::Result<T>) -> anyhow::Result<T> {
    crate::sampling::with_latest(operation)
}
#[cfg(test)]
mod sampling_tests {
    use super::*;
    use crate::StoreHub;
    #[test]
    fn latest_scope_bypasses_recorded_grid_and_restores_it_after_success_and_panic()
    -> anyhow::Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("m4_latest_not_recorded_grid").memory()?;
        for frame in 0..20 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world/points",
                &re_sdk_types::archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let read = |hub: &mut StoreHub| -> anyhow::Result<f32> {
            Ok(hub
                .points_at(&store, "frame", 17, 5)?
                .1
                .into_iter()
                .find(|p| p.path == "/world/points")
                .unwrap()
                .points[0]
                .position[0])
        };
        assert_eq!(read(&mut hub)?, 12.);
        assert_eq!(with_latest_samples(|| read(&mut hub))?, 17.);
        assert_eq!(read(&mut hub)?, 12.);
        let panic = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            with_latest_samples::<()>(|| panic!("verify restore"))
        }));
        assert!(panic.is_err());
        assert_eq!(read(&mut hub)?, 12.);
        Ok(())
    }
    #[cfg(feature = "ros")]
    #[test]
    fn live_instance_pose_sampling_uses_latest_and_preserves_recorded_grid() -> anyhow::Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("m4_latest_instance_poses").memory()?;
        for frame in 0..20 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "object",
                &re_sdk_types::archetypes::InstancePoses3D::new().with_translations([[
                    frame as f32,
                    0.,
                    0.,
                ]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let read = |hub: &mut StoreHub| -> anyhow::Result<f64> {
            Ok(hub
                .instance_poses_at(&store, "frame", 17, None, 5, 32768)?
                .into_iter()
                .find(|p| p.path == "/object")
                .unwrap()
                .local_from_instances[0][9])
        };
        assert_eq!(read(&mut hub)?, 12.);
        assert_eq!(with_latest_samples(|| read(&mut hub))?, 17.);
        assert_eq!(read(&mut hub)?, 12.);
        Ok(())
    }
}

pub mod entities;

#[cfg(test)]
mod query_cache_tests;
