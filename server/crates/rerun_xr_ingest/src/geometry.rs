//! M1 point extraction. Coordinates stay in the Rerun root frame.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components};
use re_tf::{TransformForest, TransformFrameIdHash};
use rerun_xr_protocol::Point;
use serde::Serialize;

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
    pub reason: Option<String>,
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
            let Some(sample) = crate::sampling::sample(
                recording,
                &crate::sampling::SamplingQuery {
                    timeline: name,
                    cursor: time,
                    cap,
                    temporal,
                },
                path,
                positions,
            )?
            else {
                continue;
            };
            let sample_time = sample.time;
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
            let unsupported = [
                (archetypes::Points3D::descriptor_radii().component, "radii"),
                (
                    archetypes::Points3D::descriptor_labels().component,
                    "labels",
                ),
                (
                    archetypes::Points3D::descriptor_class_ids().component,
                    "class_ids",
                ),
                (
                    archetypes::Points3D::descriptor_keypoint_ids().component,
                    "keypoint_ids",
                ),
                (
                    archetypes::Points3D::descriptor_show_labels().component,
                    "show_labels",
                ),
            ];
            let ignored: Vec<_> = unsupported
                .iter()
                .filter_map(|(component, field)| {
                    recording
                        .db
                        .latest_at(&query, path, [*component])
                        .component_batch_raw(*component)
                        .filter(|values| !values.is_empty())
                        .map(|_| *field)
                })
                .collect();
            let reason = (!ignored.is_empty()).then(|| format!(
                "Ignored unsupported Points3D fields: {}. PNTS uses fallback world-space radius 0.01 m; valid positions and colors retained",
                ignored.join(", ")
            ));
            entities.push(PointEntity {
                path: path.to_string(),
                points,
                source_hz: sample.source_hz,
                delivered_hz: sample.delivered_hz,
                sample_time,
                reason,
            });
        }
        Ok((root_coordinates, entities))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn unsupported_point_fields_are_diagnosed_without_losing_points() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("point_fields").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "cloud",
            &archetypes::Points3D::new([[0., 0., 1.], [1., 0., 1.]])
                .with_colors([[255, 0, 0], [0, 255, 0]])
                .with_radii([0.25, -5.0])
                .with_labels(["a", "b"])
                .with_class_ids([1, 2])
                .with_keypoint_ids([3, 4]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub.catalog()[0].store_id.clone();
        let (_, points) = hub.points_at(&id, "frame", 0, 10)?;
        assert_eq!(points[0].points.len(), 2);
        assert_eq!(points[0].points[0].rgba, [255, 0, 0, 255]);
        let reason = points[0].reason.as_ref().unwrap();
        for field in ["radii", "labels", "class_ids", "keypoint_ids", "0.01 m"] {
            assert!(reason.contains(field), "{reason}");
        }
        Ok(())
    }
    fn cleared_fixture(clear_path: &str, recursive: bool) -> Result<(StoreHub, String)> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("clear_rate_grid").memory()?;
        stream.log_static(
            "scene",
            &archetypes::Transform3D::from_translation([10., 0., 0.]),
        )?;
        for frame in 0..=10_i64 {
            stream.set_time_sequence("frame", frame);
            stream.log(
                "scene/scan",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        stream.set_time_sequence("frame", 4);
        stream.log(clear_path, &archetypes::Clear::new(recursive))?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        Ok((hub, id))
    }
    #[test]
    fn recursive_clear_is_immediate_between_rate_grid_samples() -> Result<()> {
        let (mut hub, id) = cleared_fixture("scene", true)?;
        assert!(
            hub.points_at(&id, "frame", 4, 10)?.1.is_empty(),
            "Rate reduction resurrected points hidden by a recursive clear"
        );
        let restarted = hub.points_at(&id, "frame", 5, 10)?.1;
        assert_eq!(restarted[0].points[0].position, [15., 0., 0.]);
        assert_eq!(restarted[0].sample_time, 5);
        assert_eq!(
            hub.points_at(&id, "frame", 3, 10)?.1[0].points[0].position,
            [13., 0., 0.]
        );
        Ok(())
    }
    #[test]
    fn flat_clear_affects_its_entity_but_not_descendants() -> Result<()> {
        let (mut hub, id) = cleared_fixture("scene", false)?;
        assert_eq!(
            hub.points_at(&id, "frame", 4, 10)?.1[0].points[0].position,
            [13., 0., 0.]
        );
        let (mut hub, id) = cleared_fixture("scene/scan", false)?;
        assert!(hub.points_at(&id, "frame", 4, 10)?.1.is_empty());
        assert_eq!(
            hub.points_at(&id, "frame", 5, 10)?.1[0].points[0].position,
            [15., 0., 0.]
        );
        Ok(())
    }
    #[test]
    fn temporal_clear_starts_a_deterministic_new_sample_lifetime() -> Result<()> {
        let (stream, storage) =
            re_sdk::RecordingStreamBuilder::new("temporal_clear_grid").memory()?;
        for frame in 0..=12_u64 {
            stream.set_time(
                "sensor_time",
                std::time::Duration::from_nanos(frame * 10_000_000),
            );
            stream.log(
                "scene/scan",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        stream.set_time("sensor_time", std::time::Duration::from_nanos(45_000_000));
        stream.log("scene", &archetypes::Clear::recursive())?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        assert!(
            hub.points_at(&id, "sensor_time", 46_000_000, 10)?
                .1
                .is_empty()
        );
        for cursor in [55_000_000, 99_000_000] {
            let points = hub.points_at(&id, "sensor_time", cursor, 10)?.1;
            assert_eq!(points[0].sample_time, 50_000_000);
            assert_eq!(points[0].points[0].position, [5., 0., 0.]);
        }
        assert_eq!(
            hub.points_at(&id, "sensor_time", 100_000_000, 10)?.1[0].sample_time,
            100_000_000
        );
        Ok(())
    }
    #[test]
    fn entities_appear_before_the_first_complete_grid_cell() -> Result<()> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("first_grid_cell").memory()?;
        for frame in 1..=10_i64 {
            stream.set_time_sequence("frame", frame);
            stream.log("scan", &archetypes::Points3D::new([[frame as f32, 0., 0.]]))?;
        }
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        let points = hub.points_at(&id, "frame", 1, 10)?.1;
        assert_eq!(points.len(), 1);
        assert_eq!(points[0].sample_time, 1);
        assert_eq!(points[0].points[0].position, [1., 0., 0.]);
        Ok(())
    }
    #[test]
    fn static_points_keep_rerun_precedence_over_temporal_clears() -> Result<()> {
        let (stream, storage) =
            re_sdk::RecordingStreamBuilder::new("static_clear_precedence").memory()?;
        for frame in 0..=10_i64 {
            stream.set_time_sequence("frame", frame);
            stream.log(
                "scene/scan",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        stream.log_static("scene/scan", &archetypes::Points3D::new([[123., 0., 0.]]))?;
        stream.set_time_sequence("frame", 4);
        stream.log("scene", &archetypes::Clear::recursive())?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        let points = hub.points_at(&id, "frame", 4, 10)?.1;
        assert_eq!(points[0].points[0].position, [123., 0., 0.]);
        assert_eq!(points[0].source_hz, 0.);
        Ok(())
    }
    #[test]
    fn a_later_row_at_the_clear_time_can_start_the_next_lifetime() -> Result<()> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("clear_row_order").memory()?;
        for frame in 0..=10_i64 {
            stream.set_time_sequence("frame", frame);
            stream.log(
                "scene/scan",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        stream.set_time_sequence("frame", 4);
        stream.log("scene", &archetypes::Clear::recursive())?;
        stream.log("scene/scan", &archetypes::Points3D::new([[99., 0., 0.]]))?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        let points = hub.points_at(&id, "frame", 4, 10)?.1;
        assert_eq!(points[0].points[0].position, [99., 0., 0.]);
        assert_eq!(points[0].sample_time, 4);
        Ok(())
    }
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
