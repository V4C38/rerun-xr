//! Current-cursor placements for immutable retained source geometry. No geometry samples are read.
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use std::collections::BTreeSet;
#[derive(Clone, Debug)]
pub struct SpatialPlacement {
    pub path: String,
    pub root_frame: String,
    pub source_frame: String,
    pub dependency_paths: Vec<String>,
    pub sources: Vec<crate::transform_clock::TransformSourceClock>,
    pub root_from_geometry: Option<[f64; 12]>,
    pub reason: Option<String>,
}
impl StoreHub {
    /// `cursor` is the transform clock. Geometry sample times and row identities are untouched.
    /// Canonical points/meshes consume this directly. A world-baked representation must not
    /// apply it without first changing its source extraction to canonical local geometry.
    pub fn spatial_placements_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &BTreeSet<String>,
    ) -> Result<Vec<SpatialPlacement>> {
        ensure!(
            paths.len() <= 65536,
            "Placement source inventory exceeds bound"
        );
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown placement recording")?;
        let name = rec
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown placement timeline")?;
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
        let root = forest.default_target_frame();
        let clocks = crate::transform_clock::active_sources()
            .into_iter()
            .map(|clock| (clock.path.clone(), clock))
            .collect::<std::collections::BTreeMap<_, _>>();
        Ok(paths
            .iter()
            .map(|path| {
                let entity = EntityPath::from(path.as_str());
                let source = crate::robotics::source_frame(&rec.db, &query, &entity);
                let dependencies = forest.source_paths(source);
                let sources = dependencies
                    .iter()
                    .map(ToString::to_string)
                    .chain(std::iter::once(path.clone()))
                    .collect::<BTreeSet<_>>()
                    .iter()
                    .filter_map(|path| clocks.get(path).cloned())
                    .collect::<Vec<_>>();
                let result = (|| {
                    let matrix = forest
                        .transform_from_to(root, std::iter::once(source), &|_| 1.)
                        .next()
                        .context("Missing source frame transform")?
                        .1?
                        .target_from_source
                        .to_cols_array();
                    ensure!(
                        matrix
                            .iter()
                            .all(|value| value.is_finite() && value.abs() <= f32::MAX as f64),
                        "Current source placement exceeds render precision"
                    );
                    Ok::<_, anyhow::Error>(matrix)
                })();
                match result {
                    Ok(matrix) => SpatialPlacement {
                        path: path.clone(),
                        root_frame: format!("{root:?}"),
                        source_frame: format!("{source:?}"),
                        dependency_paths: dependencies.iter().map(ToString::to_string).collect(),
                        sources: sources.clone(),
                        root_from_geometry: Some(matrix),
                        reason: None,
                    },
                    Err(error) => SpatialPlacement {
                        path: path.clone(),
                        root_frame: format!("{root:?}"),
                        source_frame: format!("{source:?}"),
                        dependency_paths: dependencies.iter().map(ToString::to_string).collect(),
                        sources: sources.clone(),
                        root_from_geometry: None,
                        reason: Some(error.to_string()),
                    },
                }
            })
            .collect())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retained_geometry_can_refresh_its_pose_without_reading_or_reencoding_samples() -> Result<()>
    {
        let mut hub = StoreHub::default();
        for message in crate::blueprint::fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let paths = BTreeSet::from(["/world/shared".to_owned()]);
        let (_, entities) = hub.points_at_with_frame(&store, "frame", 9, 10, true)?;
        let entity = entities
            .iter()
            .find(|entity| entity.path == "/world/shared")
            .unwrap();
        let original = entity.encoded_tiles(entity.points.len())?;
        for cursor in [9, 10, 9] {
            let value = hub
                .spatial_placements_at(&store, "frame", cursor, &paths)?
                .remove(0);
            assert!(
                (value.root_from_geometry.unwrap()[9] - (10. + cursor as f64 * 0.1)).abs() < 1e-5
            );
            assert_eq!(original, entity.encoded_tiles(entity.points.len())?);
        }
        Ok(())
    }
}
