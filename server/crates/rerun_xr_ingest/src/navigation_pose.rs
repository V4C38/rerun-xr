//! Exact tree Transform3D observations; never instance geometry or an inferred robot path.
use crate::{StoreHub, scheduled_forest::TransformForest};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{Archetype as _, archetypes as a};
use re_tf::TransformFrameIdHash;
use std::collections::BTreeSet;
#[derive(Clone, Debug, serde::Serialize)]
pub struct NavigationPose {
    pub root_position: [f64; 3],
    /// Row-major affine root-from-source pose, including orientation.
    pub root_from_source: [f64; 16],
    /// Oldest dynamic edge timestamp; static calibration edges have none.
    pub source_time: Option<i64>,
    pub dependency_count: usize,
}
impl StoreHub {
    pub fn navigation_pose_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
    ) -> Result<NavigationPose> {
        ensure!(
            path.starts_with('/') && path.len() <= 4096,
            "Absolute configured robot pose path required"
        );
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == store)
            .context("Unknown navigation recording")?;
        let name = rec
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown navigation timeline")?;
        let entity = EntityPath::from(path);
        ensure!(
            entity.to_string() == path,
            "Configured robot path must preserve its canonical source identity"
        );
        let components = a::Transform3D::all_components()
            .iter()
            .map(|d| d.component)
            .collect::<BTreeSet<_>>();
        ensure!(
            rec.source_descriptors(&entity)
                .iter()
                .any(|d| components.contains(&d.component)),
            "Configured pose path has no recorded Transform3D"
        );
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, cursor);
        let motion = [
            a::Transform3D::descriptor_translation().component,
            a::Transform3D::descriptor_quaternion().component,
            a::Transform3D::descriptor_rotation_axis_angle().component,
            a::Transform3D::descriptor_mat3x3().component,
            a::Transform3D::descriptor_scale().component,
        ];
        let latest = rec.db.latest_at(&query, &entity, motion);
        ensure!(
            motion.into_iter().any(|component| latest
                .component_batch_raw(component)
                .is_some_and(|values| !values.is_empty())),
            "Configured robot pose has no active transform values"
        );
        let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
        let source = crate::robotics::source_frame(&rec.db, &query, &entity);
        let dependencies = forest.source_paths(source);
        ensure!(
            dependencies.len() <= 256,
            "Navigation pose dependency bound exceeded"
        );
        let (_, transform) = forest
            .transform_from_to(
                TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                std::iter::once(source),
                &|_| 1.,
            )
            .next()
            .context("Missing configured robot pose transform")?;
        let matrix = transform?.target_from_source.to_cols_array();
        ensure!(
            matrix.iter().all(|v| v.is_finite()),
            "Invalid configured robot pose transform"
        );
        let mut oldest = None;
        for owner in dependencies.iter().chain(std::iter::once(&entity)) {
            let edge = rec.db.latest_at(&query, owner, motion);
            for component in motion {
                // Read the actual selected source row's timestamp, not a cursor,
                // absolute grid, or an unrelated component's newer row. This also
                // avoids allocating a complete source-time index per observation.
                if let Some((time, _)) = edge
                    .get(component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                    && time != re_log_types::TimeInt::STATIC
                {
                    let time = time.as_i64();
                    oldest = Some(oldest.map_or(time, |old: i64| old.min(time)));
                }
            }
        }
        Ok(NavigationPose {
            root_position: [matrix[9], matrix[10], matrix[11]],
            root_from_source: [
                matrix[0], matrix[3], matrix[6], matrix[9], matrix[1], matrix[4], matrix[7],
                matrix[10], matrix[2], matrix[5], matrix[8], matrix[11], 0., 0., 0., 1.,
            ],
            source_time: oldest,
            dependency_count: dependencies.len(),
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_recorded_pose_rows_parent_calibration_reverse_and_clear() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("goal_feedback_original_rows").memory()?;
        rec.log_static("map", &a::Transform3D::from_translation([10., 0., 0.]))?;
        rec.set_time_sequence("frame", 10);
        rec.log("map/robot", &a::Transform3D::from_translation([1., 2., 3.]))?;
        // Unrelated styling and geometry must never advance pose freshness.
        rec.set_time_sequence("frame", 15);
        rec.log("map/robot", &a::Points3D::new([[99., 99., 99.]]))?;
        rec.set_time_sequence("frame", 20);
        rec.log("map/robot", &a::Transform3D::from_translation([4., 5., 6.]))?;
        rec.set_time_sequence("frame", 30);
        rec.log("map/robot", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        for (cursor, expected, time) in [
            (19, [11., 2., 3.], 10),
            (29, [14., 5., 6.], 20),
            (19, [11., 2., 3.], 10),
        ] {
            let pose = hub.navigation_pose_at(&store, "frame", cursor, "/map/robot")?;
            assert_eq!(pose.root_position, expected);
            assert_eq!(pose.source_time, Some(time));
        }
        assert!(
            hub.navigation_pose_at(&store, "frame", 31, "/map/robot")
                .is_err()
        );
        assert!(
            hub.navigation_pose_at("Recording:other", "frame", 19, "/map/robot")
                .is_err()
        );
        assert!(
            hub.navigation_pose_at(&store, "unknown", 19, "/map/robot")
                .is_err()
        );
        assert!(
            hub.navigation_pose_at(&store, "frame", 19, "/missing")
                .is_err()
        );
        Ok(())
    }
}
