//! Pinned upstream atomic InstancePoses3D resolution, independent of tree transforms.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::{LatestAtQuery, MissingChunkReporter};
use re_sdk_types::archetypes as a;
use re_tf::{TransformForest, TransformFrameIdHash};
use serde::Serialize;
use std::collections::BTreeSet;
#[derive(Clone, Debug, Serialize)]
pub struct PoseTrs {
    pub position: [f32; 3],
    pub quaternion: [f32; 4],
    pub scale: [f32; 3],
}
impl From<rerun_xr_protocol::instances::Pose> for PoseTrs {
    fn from(value: rerun_xr_protocol::instances::Pose) -> Self {
        Self {
            position: value.position,
            quaternion: value.quaternion,
            scale: value.scale,
        }
    }
}
#[derive(Clone, Debug, Serialize)]
pub struct EntityPoses {
    pub path: String,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub world_from_entity: [f64; 12],
    pub local_from_instances: Vec<[f64; 12]>,
    /// A sheared local pose has no exact TRS; the original affine remains above.
    pub trs: Option<Vec<PoseTrs>>,
    pub source_count: usize,
    pub delivered_count: usize,
    pub reason: Option<String>,
}
impl StoreHub {
    pub fn instance_poses_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_poses: usize,
    ) -> Result<Vec<EntityPoses>> {
        ensure!(
            (1..=30).contains(&cap) && (1..=32768).contains(&max_poses),
            "Invalid pose query bounds"
        );
        let temporal = self
            .timeline_info(store)?
            .into_iter()
            .find(|t| t.name == timeline)
            .context("Unknown timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let current = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        let cache = recording.transforms.transforms_for_timeline(name);
        let components = [
            a::InstancePoses3D::descriptor_translations().component,
            a::InstancePoses3D::descriptor_rotation_axis_angles().component,
            a::InstancePoses3D::descriptor_quaternions().component,
            a::InstancePoses3D::descriptor_scales().component,
            a::InstancePoses3D::descriptor_mat3x3().component,
        ];
        let mut output = vec![];
        for path in recording.db.sorted_entity_paths() {
            if visible.is_some_and(|paths| !paths.contains(&path.to_string())) {
                continue;
            }
            let Some(poses) = cache.pose_transforms(path.hash()) else {
                continue;
            };
            let times = recording
                .db
                .storage_engine()
                .store()
                .physical_chunks()
                .filter(|chunk| chunk.entity_path() == path)
                .flat_map(|chunk| {
                    components.iter().flat_map(move |component| {
                        chunk
                            .iter_component_indices(name, *component)
                            .map(|(time, _)| time)
                    })
                })
                .filter(|time| !time.is_static())
                .map(|t| t.as_i64())
                .collect::<BTreeSet<_>>();
            let hz = if times.len() < 2 {
                0.
            } else {
                (times.len() - 1) as f64
                    / (*times.last().unwrap() as i128 - *times.first().unwrap() as i128) as f64
                    * if temporal { 1e9 } else { 30. }
            };
            let mut sampled = if temporal {
                rerun_xr_scene::temporal_sample(cursor, cap, hz)?
            } else if hz > cap as f64 {
                rerun_xr_scene::sequence_sample(cursor, cap, 30)?
            } else {
                cursor
            };
            if let Some(&first) = times.first().filter(|&&t| t > sampled && t <= cursor) {
                sampled = first;
            }
            let clear = a::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(path.clone());
            let mut cleared = None;
            while let Some(ancestor_path) = ancestor {
                let value = recording.db.latest_at(&current, &ancestor_path, [clear]);
                let recursive = value
                    .component_batch::<re_types_core::components::ClearIsRecursive>(clear)
                    .is_some_and(|v| v.first().is_some_and(|v| bool::from(v.0)));
                if (ancestor_path == *path || recursive)
                    && let Some((time, _)) =
                        value.get(clear).and_then(|chunk| chunk.index(Some(&name)))
                    && !time.is_static()
                {
                    cleared =
                        Some(cleared.map_or(time.as_i64(), |old: i64| old.max(time.as_i64())));
                }
                ancestor = ancestor_path.parent();
            }
            if let Some(clear) = cleared.filter(|&clear| clear > sampled) {
                sampled = times
                    .range(clear..=cursor)
                    .next()
                    .copied()
                    .unwrap_or(cursor);
            }
            let missing = MissingChunkReporter::default();
            let mut local = poses.latest_at_instance_poses(
                &recording.db,
                &missing,
                &LatestAtQuery::new(name, sampled),
            );
            if local.is_empty()
                && sampled < cursor
                && let Some(&first) = times.range(sampled..=cursor).next()
            {
                sampled = first;
                local = poses.latest_at_instance_poses(
                    &recording.db,
                    &missing,
                    &LatestAtQuery::new(name, sampled),
                );
            }
            let mut entity = EntityPoses {
                path: path.to_string(),
                sample_time: sampled,
                source_hz: hz,
                delivered_hz: hz.min(cap as f64),
                world_from_entity: [0.; 12],
                local_from_instances: vec![],
                trs: Some(vec![]),
                source_count: local.len(),
                delivered_count: 0,
                reason: None,
            };
            let result = (|| -> Result<()> {
                ensure!(
                    !missing.any_missing(),
                    "Instance pose source chunks are missing"
                );
                ensure!(
                    local.len() <= 1_000_000,
                    "Instance pose source exceeds one million admission limit"
                );
                let (_, resolved) = forest
                    .transform_from_to(
                        TransformFrameIdHash::from_entity_path(&re_log_types::EntityPath::root()),
                        std::iter::once(crate::robotics::source_frame(
                            &recording.db,
                            &current,
                            path,
                        )),
                        &|_| 1.,
                    )
                    .next()
                    .context("Missing entity frame for instance poses")?;
                entity.world_from_entity = resolved?.target_from_source.to_cols_array();
                let keep = local.len().min(max_poses);
                for value in local.iter().take(keep) {
                    let affine = value.to_cols_array();
                    ensure!(
                        affine.iter().all(|v| v.is_finite()),
                        "Nonfinite instance pose"
                    );
                    entity.local_from_instances.push(affine);
                    match crate::primitive_geometry::build(
                        rerun_xr_protocol::instances::Primitive::Box,
                        affine,
                        [255; 4],
                    )? {
                        crate::primitive_geometry::Solid::Instance(instance) => {
                            if let Some(trs) = entity.trs.as_mut() {
                                trs.push(instance.pose.into());
                            }
                        }
                        crate::primitive_geometry::Solid::Mesh(_) => entity.trs = None,
                    }
                }
                entity.delivered_count = keep;
                if keep < local.len() {
                    entity.reason = Some(format!(
                        "Instance poses reduced from {} to first {keep}",
                        local.len()
                    ));
                }
                Ok(())
            })();
            if let Err(error) = result {
                entity.local_from_instances.clear();
                entity.trs = None;
                entity.delivered_count = 0;
                entity.reason = Some(error.to_string());
            }
            output.push(entity);
        }
        Ok(output)
    }
}
/// Exact bounds of transformed canonical AABBs (conservative for curved shapes).
pub fn transformed_bounds(
    min: [f32; 3],
    max: [f32; 3],
    world: &[f64; 12],
    poses: &[[f64; 12]],
) -> Result<Option<([f32; 3], [f32; 3])>> {
    ensure!(
        min.iter().chain(&max).all(|v| v.is_finite()) && (0..3).all(|a| min[a] <= max[a]),
        "Invalid canonical bounds"
    );
    let mut lo = [f32::INFINITY; 3];
    let mut hi = [f32::NEG_INFINITY; 3];
    for pose in poses {
        let affine = crate::ros::tf::compose(world, pose);
        for corner in 0..8 {
            let p = crate::robotics::transform(
                &affine,
                std::array::from_fn(|a| {
                    if corner & (1 << a) == 0 {
                        min[a]
                    } else {
                        max[a]
                    }
                }),
            );
            ensure!(
                p.iter().all(|v| v.is_finite()),
                "Transformed instance bounds exceed render precision"
            );
            for a in 0..3 {
                lo[a] = lo[a].min(p[a]);
                hi[a] = hi[a].max(p[a]);
            }
        }
    }
    Ok((!poses.is_empty()).then_some((lo, hi)))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pinned_whole_pose_reset_current_frame_clear_reverse_and_limits() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("atomic_pose_source_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        rec.log(
            "world/object",
            &a::InstancePoses3D::new().with_translations([[1., 0., 0.], [2., 0., 0.]]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("world", &a::Transform3D::from_translation([20., 0., 0.]))?;
        rec.log(
            "world/object",
            &a::InstancePoses3D::new().with_quaternions([
                re_sdk_types::encodings::Quaternion::from_xyzw([0., 0., 0., 1.]),
            ]),
        )?;
        rec.set_time_sequence("frame", 20);
        rec.log("world/object", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        for cursor in [0, 10, 20, 10, 0] {
            let result = hub.instance_poses_at(&id, "frame", cursor, None, 30, 32768)?;
            let entity = result.iter().find(|e| e.path == "/world/object").unwrap();
            assert!(entity.reason.is_none(), "{:?}", entity.reason);
            if cursor == 20 {
                assert_eq!(entity.source_count, 0);
                continue;
            }
            assert_eq!(
                entity.world_from_entity[9],
                if cursor == 0 { 10. } else { 20. }
            );
            assert_eq!(entity.source_count, if cursor == 0 { 2 } else { 1 });
            assert_eq!(
                entity.local_from_instances[0][9],
                if cursor == 0 { 1. } else { 0. }
            );
        }
        let limited = hub.instance_poses_at(&id, "frame", 0, None, 30, 1)?;
        assert_eq!(limited[0].source_count, 2);
        assert_eq!(limited[0].delivered_count, 1);
        assert!(
            hub.instance_poses_at(&id, "frame", 0, Some(&BTreeSet::new()), 30, 32768)?
                .is_empty()
        );
        assert!(
            hub.instance_poses_at(&id, "frame", 0, None, 31, 32768)
                .is_err()
        );
        Ok(())
    }
    #[test]
    fn pinned_static_pose_is_initial_state_and_temporal_atomic_rows_override() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("static_pose_transaction_semantics").memory()?;
        rec.log_static(
            "object",
            &a::InstancePoses3D::new().with_translations([[7., 0., 0.]]),
        )?;
        rec.log_static(
            "only_static",
            &a::InstancePoses3D::new().with_translations([[3., 0., 0.]]),
        )?;
        for tick in [0, 10] {
            rec.set_time_sequence("frame", tick);
            rec.log(
                "object",
                &a::InstancePoses3D::new().with_translations([[tick as f32, 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        for (cursor, expected) in [(-1, 7.), (0, 0.), (10, 10.), (-1, 7.)] {
            let values = hub.instance_poses_at(&id, "frame", cursor, None, 30, 256)?;
            let object = values.iter().find(|v| v.path == "/object").unwrap();
            assert_eq!(object.local_from_instances[0][9], expected);
            assert_eq!(object.source_hz, 3.); // one transition over ten sequence ticks at 30 ticks/sec.
            let stat = values.iter().find(|v| v.path == "/only_static").unwrap();
            assert_eq!((stat.source_hz, stat.delivered_hz), (0., 0.));
        }
        Ok(())
    }
    #[test]
    fn bounds_apply_each_local_pose_and_current_world_transform_exactly() -> Result<()> {
        let world = [1., 0., 0., 0., 1., 0., 0., 0., 1., 10., 0., 0.];
        let pose = [0., 1., 0., -1., 0., 0., 0., 0., 1., 2., 0., 0.];
        assert_eq!(
            transformed_bounds([-1., -2., -3.], [1., 2., 3.], &world, &[pose])?,
            Some(([10., -1., -3.], [14., 1., 3.]))
        );
        assert_eq!(transformed_bounds([-1.; 3], [1.; 3], &world, &[])?, None);
        assert!(transformed_bounds([1.; 3], [-1.; 3], &world, &[pose]).is_err());
        Ok(())
    }
}
