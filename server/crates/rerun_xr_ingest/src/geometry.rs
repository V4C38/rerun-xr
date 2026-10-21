//! M1 point extraction. Coordinates stay in the Rerun root frame.
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::Point;
use serde::Serialize;

#[derive(Debug, Serialize)]
pub struct TimelineInfo {
    pub name: String,
    pub time_type: &'static str,
    pub range: [i64; 2],
    pub playback_rate: u32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub navigation: Option<crate::navigation::NavigationClock>,
}
#[derive(Debug)]
pub struct PointEntity {
    /// Some only for explicitly negotiated canonical geometry; never inverted.
    pub root_from_geometry: Option<[f64; 12]>,
    pub path: String,
    pub points: Vec<Point>,
    pub radii: Vec<f32>,
    pub labels: Vec<Option<String>>,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub sample_time: i64,
    pub reason: Option<String>,
}

impl PointEntity {
    /// Legacy viewers retain all colors and positions; callers display the capability fallback.
    pub fn encoded_tiles_legacy(&self, quota: usize) -> Result<Vec<(u8, Vec<u8>)>> {
        self.encoded_tiles(quota)?
            .into_iter()
            .map(|(minor, bytes)| {
                if minor == 0 {
                    Ok((0, bytes))
                } else {
                    let (tile, _) = rerun_xr_protocol::point_style::decode(&bytes, minor)?;
                    Ok((0, rerun_xr_protocol::PointTile::encode(&tile.points, 0.01)?))
                }
            })
            .collect()
    }
    /// Preserve paired styles through deterministic reduction and octree shuffling.
    pub fn encoded_tiles(&self, quota: usize) -> Result<Vec<(u8, Vec<u8>)>> {
        let count = quota.min(self.points.len());
        if count == 0 {
            return Ok(Vec::new());
        }
        let indices: Vec<_> = (0..count)
            .map(|i| {
                let index = i * self.points.len() / count;
                Point {
                    position: self.points[index].position,
                    rgba: (index as u32).to_le_bytes(),
                }
            })
            .collect();
        rerun_xr_scene::point_tiles(&indices)?
            .into_iter()
            .map(|tile| {
                let indices: Vec<_> = tile
                    .iter()
                    .map(|v| u32::from_le_bytes(v.rgba) as usize)
                    .collect();
                let points: Vec<_> = indices.iter().map(|&i| self.points[i]).collect();
                let radii: Vec<_> = indices.iter().map(|&i| self.radii[i]).collect();
                rerun_xr_protocol::point_style::encode(&points, &radii)
            })
            .collect()
    }
}

impl StoreHub {
    pub fn view_coordinates(&self, store: &str, timeline: &str, time: i64) -> Result<String> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown timeline")?;
        let component = archetypes::ViewCoordinates::descriptor_xyz().component;
        Ok(recording
            .db
            .latest_at(
                &LatestAtQuery::new(name, time),
                &EntityPath::root(),
                [component],
            )
            .component_batch::<components::ViewCoordinates>(component)
            .and_then(|values| values.first().copied())
            .unwrap_or_default()
            .describe_short())
    }
    pub fn timeline_info(&self, store: &str) -> Result<Vec<TimelineInfo>> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let clocks = recording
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
                    navigation: None,
                })
            })
            .collect::<Vec<_>>();
        if clocks.is_empty() {
            Ok(vec![TimelineInfo {
                name: crate::navigation::STATIC_TIMELINE.into(),
                time_type: "sequence",
                range: [0, 0],
                playback_rate: 0,
                navigation: Some(crate::navigation::NavigationClock::static_recording()),
            }])
        } else {
            Ok(clocks)
        }
    }

    pub fn points_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
    ) -> Result<(String, Vec<PointEntity>)> {
        self.points_at_with_frame(store, timeline, time, cap, false)
    }

    /// Canonical local positions retain exact source transforms, including singular frames.
    /// Consumers must apply `root_from_geometry` once before presentation placement.
    pub fn points_at_with_frame(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        canonical: bool,
    ) -> Result<(String, Vec<PointEntity>)> {
        self.points_at_impl(store, timeline, time, cap, canonical, None, None)
    }
    pub fn points_at_with_options(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<(String, Vec<PointEntity>)> {
        options.validate()?;
        self.points_at_impl(
            store,
            timeline,
            time,
            cap,
            options.canonical_meshes,
            options.visible_paths.as_ref(),
            None,
        )
    }
    /// Exact admitted history row with current-cursor transforms and annotations.
    #[allow(clippy::too_many_arguments)]
    pub(crate) fn points_at_exact_sample(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        sample: i64,
        canonical: bool,
        visible: Option<&std::collections::BTreeSet<String>>,
    ) -> Result<(String, Vec<PointEntity>)> {
        self.points_at_impl(
            store,
            timeline,
            cursor,
            30,
            canonical,
            visible,
            Some(sample),
        )
    }
    #[allow(clippy::too_many_arguments)]
    fn points_at_impl(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        canonical: bool,
        visible: Option<&std::collections::BTreeSet<String>>,
        exact_sample: Option<i64>,
    ) -> Result<(String, Vec<PointEntity>)> {
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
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
            if visible.is_some_and(|visible| !visible.contains(&path.to_string())) {
                continue;
            }
            let sample = if let Some(time) = exact_sample {
                Some(crate::sampling::Sample {
                    time,
                    source_hz: 0.,
                    delivered_hz: 0.,
                })
            } else {
                crate::sampling::sample(
                    recording,
                    &crate::sampling::SamplingQuery {
                        rate_class: "points",
                        timeline: name,
                        cursor: time,
                        cap,
                        temporal,
                    },
                    path,
                    positions,
                )?
            };
            let Some(sample) = sample else {
                continue;
            };
            let sample_time = sample.time;
            let query = LatestAtQuery::new(name, sample_time);
            let radius_component = archetypes::Points3D::descriptor_radii().component;
            let class_component = archetypes::Points3D::descriptor_class_ids().component;
            let keypoint_component = archetypes::Points3D::descriptor_keypoint_ids().component;
            let label_component = archetypes::Points3D::descriptor_labels().component;
            let latest = recording.db.latest_at(
                &query,
                path,
                [
                    positions,
                    colours,
                    radius_component,
                    class_component,
                    keypoint_component,
                    label_component,
                ],
            );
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
            let radius_values = latest
                .component_batch::<components::Radius>(radius_component)
                .unwrap_or_default();
            let classes = latest
                .component_batch::<components::ClassId>(class_component)
                .unwrap_or_default();
            let keypoints = latest
                .component_batch::<components::KeypointId>(keypoint_component)
                .unwrap_or_default();
            let label_values = latest
                .component_batch::<components::Text>(label_component)
                .unwrap_or_default();
            for len in [
                radius_values.len(),
                classes.len(),
                keypoints.len(),
                label_values.len(),
            ] {
                ensure!(
                    len == 0 || len == 1 || len == values.len(),
                    "Points3D component cardinality mismatch for {path}"
                );
            }
            let cursor_query = LatestAtQuery::new(name, time);
            let context = crate::annotations::inherited(&recording.db, &cursor_query, path);
            let infos: Vec<_> = (0..values.len())
                .map(|i| {
                    let class = classes.get(i).or_else(|| classes.first()).map(|c| c.0.0)?;
                    let keypoint = keypoints
                        .get(i)
                        .or_else(|| keypoints.first())
                        .map(|k| k.0.0);
                    crate::annotations::info(context.as_ref(), class, keypoint)
                })
                .collect();
            let mut radii: Vec<f32> = (0..values.len())
                .map(|i| {
                    let radius = radius_values.get(i).or_else(|| radius_values.first());
                    let signed = radius
                        .map(|r| {
                            r.scene_units()
                                .unwrap_or_else(|| -r.ui_points().unwrap_or(1.5))
                        })
                        .unwrap_or(-1.5);
                    ensure!(
                        signed.is_finite() && signed != 0.,
                        "Invalid point radius for {path}"
                    );
                    Ok(signed)
                })
                .collect::<Result<Vec<_>>>()?;
            let labels = (0..values.len())
                .map(|i| {
                    label_values
                        .get(i)
                        .or_else(|| label_values.first())
                        .map(|v| v.0.to_string())
                        .or_else(|| {
                            infos[i]
                                .and_then(|v| v.label.as_ref())
                                .map(|v| v.as_str().to_owned())
                        })
                })
                .collect();
            let forest = TransformForest::new(&recording.db, &recording.transforms, &cursor_query);
            let matrix = forest
                .transform_from_to(
                    TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                    std::iter::once(crate::robotics::source_frame(
                        &recording.db,
                        &cursor_query,
                        path,
                    )),
                    &|_| 1.0,
                )
                .next()
                .context("Missing transform result")
                .and_then(|(_, transform)| {
                    transform.with_context(|| format!("Cannot resolve {path} into root frame"))
                })
                .map(|transform| transform.target_from_source.to_cols_array());
            let matrix = match matrix {
                Ok(matrix) => matrix,
                Err(error) => {
                    entities.push(PointEntity {
                        root_from_geometry: None,
                        path: path.to_string(),
                        points: Vec::new(),
                        radii: Vec::new(),
                        labels: Vec::new(),
                        source_hz: sample.source_hz,
                        delivered_hz: sample.delivered_hz,
                        sample_time,
                        reason: Some(format!("{error:#}")),
                    });
                    continue;
                }
            };
            let root_from_geometry = canonical.then_some(matrix);
            let matrix = if canonical {
                [1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.]
            } else {
                matrix
            };
            let radius_scale = crate::robotics::radius_scale(&matrix);
            for radius in &mut radii {
                if *radius > 0. {
                    *radius *= radius_scale;
                }
            }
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
                        .or_else(|| {
                            infos[index]
                                .and_then(|v| v.color)
                                .map(|v| v.0.to_be_bytes())
                        })
                        .or_else(|| infos[index].map(|v| crate::annotations::auto_color(v.id)))
                        .or_else(|| {
                            classes
                                .get(index)
                                .or_else(|| classes.first())
                                .map(|v| crate::annotations::auto_color(v.0.0))
                        })
                        .unwrap_or_else(|| crate::annotations::entity_color(path));
                    Point { position, rgba }
                })
                .collect();
            let reason = None;
            entities.push(PointEntity {
                root_from_geometry,
                path: path.to_string(),
                points,
                radii,
                labels,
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
    fn annotation_inheritance_time_and_explicit_colors_follow_rerun() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("annotations").memory()?;
        rec.log_static(
            "/",
            &archetypes::AnnotationContext::new([(
                1,
                "root",
                re_sdk_types::encodings::Rgba32::from_rgb(10, 20, 30),
            )]),
        )?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "scene/cloud",
            &archetypes::Points3D::new([[0., 0., 0.]]).with_class_ids([1]),
        )?;
        rec.set_time_sequence("frame", 1);
        rec.log(
            "scene",
            &archetypes::AnnotationContext::new([(
                1,
                "near",
                re_sdk_types::encodings::Rgba32::from_rgb(50, 60, 70),
            )]),
        )?;
        rec.set_time_sequence("frame", 2);
        rec.log(
            "scene/cloud",
            &archetypes::Points3D::new([[0., 0., 0.]]).with_class_ids([1]),
        )?;
        rec.set_time_sequence("frame", 3);
        rec.log(
            "scene/cloud",
            &archetypes::Points3D::new([[0., 0., 0.]])
                .with_class_ids([1])
                .with_colors([[90, 100, 110]]),
        )?;
        rec.flush_blocking()?;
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
        for (time, color, label) in [
            (0, [10, 20, 30, 255], "root"),
            (2, [50, 60, 70, 255], "near"),
            (3, [90, 100, 110, 255], "near"),
            (0, [10, 20, 30, 255], "root"),
        ] {
            let points = hub.points_at(&id, "frame", time, 10)?.1;
            assert_eq!(points[0].points[0].rgba, color);
            assert_eq!(points[0].labels[0].as_deref(), Some(label));
        }
        Ok(())
    }
    #[test]
    fn coordinate_frame_uses_named_links_instead_of_entity_hierarchy() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("named_frames").memory()?;
        rec.log_static(
            "tf_links/base",
            &archetypes::Transform3D::from_translation([10., 20., 30.])
                .with_parent_frame("tf#/")
                .with_child_frame("base"),
        )?;
        rec.log_static("cloud", &archetypes::CoordinateFrame::new("base"))?;
        rec.set_time_sequence("frame", 0);
        rec.log("cloud", &archetypes::Points3D::new([[1., 2., 3.]]))?;
        rec.flush_blocking()?;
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
        assert_eq!(
            hub.points_at(&id, "frame", 0, 10)?.1[0].points[0].position,
            [11., 22., 33.]
        );
        Ok(())
    }
    #[test]
    #[ignore = "requires the authentic external-SSD Go2 recording"]
    fn authentic_go2_spatial_scene_source_styles() -> Result<()> {
        let path = std::env::var("RERUN_XR_GO2_RECORDING").unwrap_or_else(|_| {
            "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd".into()
        });
        let mut hub = crate::open_rrd(std::path::Path::new(&path))?;
        let entry = hub.catalog().into_iter().find(|e| e.recording).unwrap();
        for timeline in &entry.timelines {
            let (_, points) = hub.points_at(&entry.store_id, timeline, i64::MAX, 10)?;
            eprintln!("Go2 timeline {timeline}: {} point entities", points.len());
            for point in &points {
                eprintln!(
                    "{}: {} points colors {:?} radii {:?}",
                    point.path,
                    point.points.len(),
                    point
                        .points
                        .iter()
                        .take(3)
                        .map(|v| v.rgba)
                        .collect::<Vec<_>>(),
                    &point.radii[..point.radii.len().min(3)]
                );
                assert!(point.reason.is_none());
                assert_eq!(point.points.len(), point.radii.len());
                assert!(
                    point
                        .points
                        .iter()
                        .all(|p| p.position.iter().all(|v| v.is_finite()))
                );
            }
            let aux = hub.auxiliary_at(
                &entry.store_id,
                timeline,
                i64::MAX,
                &points.iter().map(|p| p.path.clone()).collect(),
            )?;
            for entity in &aux {
                eprintln!(
                    "{} {:?}: lines={} meshes={} instances={} reason={:?}",
                    entity.path,
                    entity.archetypes,
                    entity.lines.is_some(),
                    entity.mesh.is_some(),
                    entity
                        .instances
                        .iter()
                        .map(|v| v.instances.len())
                        .sum::<usize>(),
                    entity.reason
                );
            }
            if !points.is_empty() {
                assert!(points.iter().any(|p| p.path == "/world/global_map"));
                assert!(points.iter().any(|p| p.path == "/world/lidar"));
                for entity in aux.iter().filter(|e| {
                    e.archetypes.iter().any(|a| {
                        a.ends_with("Arrows3D")
                            || a.ends_with("Boxes3D")
                            || a.ends_with("LineStrips3D")
                    })
                }) {
                    assert!(
                        entity.reason.is_none(),
                        "{} {:?}",
                        entity.path,
                        entity.reason
                    );
                }
                return Ok(());
            }
        }
        anyhow::bail!("No Go2 spatial samples found")
    }
    #[test]
    fn point_fields_are_preserved_without_losing_points() -> Result<()> {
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
        assert_eq!(points[0].radii, [0.25, -5.]);
        assert_eq!(points[0].labels, [Some("a".into()), Some("b".into())]);
        assert!(points[0].reason.is_none());
        let tiles = points[0].encoded_tiles(2)?;
        let (_, radii) = rerun_xr_protocol::point_style::decode(&tiles[0].1, tiles[0].0)?;
        assert_eq!(radii.len(), 2);
        assert!(radii.contains(&0.25) && radii.contains(&-5.));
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
        assert!(points[1].root_from_geometry.is_none());
        let canonical = hub.points_at_with_frame(&id, "frame", 10, 10, true)?.1;
        let entity = &canonical[1];
        let world = entity.root_from_geometry.unwrap();
        for (local, legacy) in entity.points.iter().zip(&points[1].points) {
            assert_eq!(
                crate::robotics::transform(&world, local.position),
                legacy.position
            );
        }
        assert_eq!(entity.sample_time, points[1].sample_time);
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

#[cfg(test)]
mod frame_diagnostic_tests {
    use super::*;
    #[test]
    fn unresolved_named_frame_is_a_diagnostic_without_dropping_valid_sources() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("point_frame_diagnostics").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("valid", &archetypes::Points3D::new([[1., 2., 3.]]))?;
        rec.log(
            "missing",
            &archetypes::CoordinateFrame::new("unrecorded_sensor"),
        )?;
        rec.log("missing", &archetypes::Points3D::new([[4., 5., 6.]]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .0
            .to_string();
        let (_, entities) = hub.points_at(&store, "frame", 0, 30)?;
        let valid = entities
            .iter()
            .find(|entity| entity.path == "/valid")
            .unwrap();
        assert_eq!(valid.points[0].position, [1., 2., 3.]);
        assert!(valid.reason.is_none());
        let missing = entities
            .iter()
            .find(|entity| entity.path == "/missing")
            .unwrap();
        assert!(missing.points.is_empty());
        assert!(
            missing
                .reason
                .as_ref()
                .unwrap()
                .contains("Cannot resolve /missing")
        );
        Ok(())
    }
}
