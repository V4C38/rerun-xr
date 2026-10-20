//! M1 point extraction. Coordinates stay in the Rerun root frame.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{archetypes, components};
use re_tf::{TransformForest, TransformFrameIdHash};
use rerun_xr_protocol::Point;
use serde::Serialize;
use std::collections::BTreeSet;

#[derive(Debug, Serialize)]
pub struct TimelineInfo {
    pub name: String,
    pub time_type: &'static str,
    pub range: [i64; 2],
    pub playback_rate: u32,
}
#[derive(Debug)]
pub struct PointEntity {
    pub path: String,
    pub points: Vec<Point>,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub sample_time: i64,
}

impl StoreHub {
    pub fn timeline_info(&self, store: &str) -> Result<Vec<TimelineInfo>> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        Ok(recording
            .db
            .timelines()
            .iter()
            .filter_map(|(name, timeline)| {
                recording.db.time_range_for(name).map(|range| TimelineInfo {
                    name: name.to_string(),
                    time_type: if timeline.typ().is_temporal() {
                        "temporal"
                    } else {
                        "sequence"
                    },
                    range: [range.min.as_i64(), range.max.as_i64()],
                    playback_rate: 30,
                })
            })
            .collect())
    }

    pub fn points_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
    ) -> Result<(String, Vec<PointEntity>)> {
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.db.timelines();
        let (&name, timeline_value) = timelines
            .iter()
            .find(|(name, _)| name.as_str() == timeline)
            .context("Unknown timeline")?;
        let temporal = timeline_value.typ().is_temporal();
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let positions = archetypes::Points3D::descriptor_positions().component;
        let colours = archetypes::Points3D::descriptor_colors().component;
        let coordinates = archetypes::ViewCoordinates::descriptor_xyz().component;
        let query = LatestAtQuery::new(name, time);
        let root_coordinates = recording
            .db
            .latest_at(&query, &EntityPath::root(), [coordinates])
            .component_batch::<components::ViewCoordinates>(coordinates)
            .and_then(|values| values.first().copied())
            .unwrap_or_default()
            .describe_short();
        let mut entities = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            let times: BTreeSet<i64> = recording
                .db
                .storage_engine()
                .store()
                .physical_chunks()
                .filter(|chunk| chunk.entity_path() == path)
                .flat_map(|chunk| {
                    chunk
                        .iter_component_indices(name, positions)
                        .map(|(t, _)| t)
                })
                .filter(|t| *t != TimeInt::STATIC)
                .map(|t| t.as_i64())
                .collect();
            let source_hz = if times.len() < 2 {
                0.0
            } else {
                let duration =
                    (*times.last().unwrap() as i128 - *times.first().unwrap() as i128) as f64;
                (times.len() - 1) as f64 / duration * if temporal { 1e9 } else { 30.0 }
            };
            let sample_time = if temporal {
                rerun_xr_scene::temporal_sample(time, cap, source_hz)?
            } else if source_hz > cap as f64 {
                rerun_xr_scene::sequence_sample(time, cap, 30)?
            } else {
                time
            };
            let query = LatestAtQuery::new(name, sample_time);
            let latest = recording.db.latest_at(&query, path, [positions, colours]);
            let Some(values) = latest.component_batch::<components::Position3D>(positions) else {
                continue;
            };
            if values.is_empty() {
                continue;
            }
            let colours = latest
                .component_batch::<components::Color>(colours)
                .unwrap_or_default();
            ensure!(
                colours.is_empty() || colours.len() == 1 || colours.len() == values.len(),
                "Unsupported colour cardinality for {path}"
            );
            let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
            let (_, transform) = forest
                .transform_from_to(
                    TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                    std::iter::once(TransformFrameIdHash::from_entity_path(path)),
                    &|_| 1.0,
                )
                .next()
                .context("Missing transform result")?;
            let matrix = transform
                .with_context(|| format!("Cannot resolve {path} into root frame"))?
                .target_from_source
                .to_cols_array();
            let points = values
                .iter()
                .enumerate()
                .map(|(index, value)| {
                    let p = value.0.0;
                    let position = std::array::from_fn(|axis| {
                        (matrix[axis] * p[0] as f64
                            + matrix[3 + axis] * p[1] as f64
                            + matrix[6 + axis] * p[2] as f64
                            + matrix[9 + axis]) as f32
                    });
                    let rgba = colours
                        .get(index)
                        .or_else(|| colours.first())
                        .map(|c| c.0.0.to_be_bytes())
                        .unwrap_or([180, 210, 255, 255]);
                    Point { position, rgba }
                })
                .collect();
            entities.push(PointEntity {
                path: path.to_string(),
                points,
                source_hz,
                delivered_hz: source_hz.min(cap as f64),
                sample_time,
            });
        }
        Ok((root_coordinates, entities))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn extracted_points_use_hierarchical_root_transform() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let (coordinates, points) = hub.points_at(&id, "frame", 10, 10)?;
        assert_eq!(coordinates, "RFU");
        assert_eq!(points.len(), 3);
        assert_eq!(points[1].points.len(), 4);
        assert_eq!(points[1].points[0].position, [11.0, 22.0, 31.0]);
        assert_eq!(points[1].source_hz, 3.0);
        assert_eq!(
            hub.timeline_info(&id)?
                .iter()
                .find(|t| t.name == "frame")
                .unwrap()
                .range,
            [0, 20]
        );
        Ok(())
    }
}
