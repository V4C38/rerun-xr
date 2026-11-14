//! Exact production Go2 source observations. Geometry freshness is not transport liveness.
use crate::{StoreHub, scheduled_forest::TransformForest};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use re_tf::TransformFrameIdHash;

#[derive(Clone, Debug, serde::Serialize)]
pub struct Go2Source {
    pub root_from_base: [f64; 16],
    pub pose_time: i64,
    pub lidar_time: i64,
    pub costmap_time: Option<i64>,
    pub costmap_quad: [[f64; 3]; 4],
}
impl StoreHub {
    pub fn go2_source(
        &mut self,
        store: &str,
        timeline: &str,
        pose_path: &str,
        lidar_path: &str,
        costmap_path: &str,
    ) -> Result<Go2Source> {
        self.go2_source_at(
            store,
            timeline,
            pose_path,
            lidar_path,
            costmap_path,
            i64::MAX,
        )
    }
    /// Retain the source geometry from the exact presented cursor, never a newer map.
    pub fn go2_source_at(
        &mut self,
        store: &str,
        timeline: &str,
        pose_path: &str,
        lidar_path: &str,
        costmap_path: &str,
        cursor: i64,
    ) -> Result<Go2Source> {
        for path in [pose_path, lidar_path, costmap_path] {
            ensure!(
                path.starts_with('/')
                    && path.len() <= 4096
                    && EntityPath::from(path).to_string() == path,
                "Exact absolute Go2 entity path required"
            );
        }
        let pose = self.navigation_pose_at(store, timeline, cursor, pose_path)?;
        let pose_time = pose
            .source_time
            .context("Static robot pose cannot establish live readiness")?;
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == store)
            .context("Unknown Go2 recording")?;
        let name = rec
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown Go2 timeline")?;
        let query = LatestAtQuery::new(name, cursor);
        let lidar = EntityPath::from(lidar_path);
        let positions = a::Points3D::descriptor_positions().component;
        let latest = rec.db.latest_at(&query, &lidar, [positions]);
        ensure!(
            latest
                .component_batch_raw(positions)
                .is_some_and(|v| !v.is_empty()),
            "Missing active LiDAR points"
        );
        let (time, _) = latest
            .get(positions)
            .and_then(|chunk| chunk.index(Some(&name)))
            .context("Missing LiDAR source timestamp")?;
        ensure!(
            time != re_log_types::TimeInt::STATIC,
            "Static LiDAR cannot establish live readiness"
        );
        let lidar_time = time.as_i64();
        let costmap = EntityPath::from(costmap_path);
        let vertices = a::Mesh3D::descriptor_vertex_positions().component;
        let indices = a::Mesh3D::descriptor_triangle_indices().component;
        let latest = rec.db.latest_at(&query, &costmap, [vertices, indices]);
        let values = latest
            .component_batch::<c::Position3D>(vertices)
            .context("Missing costmap mesh")?;
        ensure!(
            values.len() == 4,
            "Production costmap must be a four-vertex quad"
        );
        let triangles = latest
            .component_batch::<c::TriangleIndices>(indices)
            .context("Missing costmap triangles")?;
        ensure!(
            triangles.len() == 2 && triangles[0].0.0 == [0, 1, 2] && triangles[1].0.0 == [0, 2, 3],
            "Unexpected costmap topology"
        );
        let costmap_time = latest
            .get(vertices)
            .and_then(|chunk| chunk.index(Some(&name)))
            .and_then(|(t, _)| (t != re_log_types::TimeInt::STATIC).then_some(t.as_i64()));
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
        let source = crate::robotics::source_frame(&rec.db, &query, &costmap);
        let (_, transform) = forest
            .transform_from_to(
                TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                std::iter::once(source),
                &|_| 1.,
            )
            .next()
            .context("Disconnected costmap transform")?;
        let m = transform?.target_from_source.to_cols_array();
        let quad = std::array::from_fn(|i| {
            let p = values[i].0.0;
            std::array::from_fn(|r| {
                m[r] * p[0] as f64 + m[3 + r] * p[1] as f64 + m[6 + r] * p[2] as f64 + m[9 + r]
            })
        });
        ensure!(
            quad.iter().flatten().all(|v| v.is_finite()),
            "Nonfinite costmap geometry"
        );
        Ok(Go2Source {
            root_from_base: pose.root_from_source,
            pose_time,
            lidar_time,
            costmap_time,
            costmap_quad: quad,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_rows_quad_transforms_and_clears() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("go2_source_contract").memory()?;
        rec.log_static("world", &a::Transform3D::from_translation([10., 20., 0.]))?;
        rec.set_time_sequence("frame", 10);
        rec.log(
            "world/odom",
            &a::Transform3D::from_translation([1., 2., 3.]),
        )?;
        rec.log("world/lidar", &a::Points3D::new([[1., 2., 3.]]))?;
        rec.log(
            "world/global_costmap",
            &a::Mesh3D::new([[0., 0., 0.], [2., 0., 0.], [2., 3., 0.], [0., 3., 0.]])
                .with_triangle_indices([[0, 1, 2], [0, 2, 3]]),
        )?;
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
        let value = hub.go2_source(
            &store,
            "frame",
            "/world/odom",
            "/world/lidar",
            "/world/global_costmap",
        )?;
        assert_eq!(value.pose_time, 10);
        assert_eq!(value.lidar_time, 10);
        assert_eq!(value.costmap_time, Some(10));
        assert_eq!(
            value.costmap_quad,
            [
                [10., 20., 0.],
                [12., 20., 0.],
                [12., 23., 0.],
                [10., 23., 0.]
            ]
        );
        assert_eq!(
            [
                value.root_from_base[3],
                value.root_from_base[7],
                value.root_from_base[11]
            ],
            [11., 22., 3.]
        );
        assert!(
            hub.go2_source(
                &store,
                "frame",
                "/world/odom",
                "/missing",
                "/world/global_costmap"
            )
            .is_err()
        );
        rec.set_time_sequence("frame", 20);
        rec.log("world/global_costmap", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        assert!(
            hub.go2_source(
                &store,
                "frame",
                "/world/odom",
                "/world/lidar",
                "/world/global_costmap"
            )
            .is_err()
        );
        let retained = hub.go2_source_at(
            &store,
            "frame",
            "/world/odom",
            "/world/lidar",
            "/world/global_costmap",
            10,
        )?;
        assert_eq!(retained.costmap_quad, value.costmap_quad);
        assert_eq!(retained.pose_time, 10);
        Ok(())
    }
}
