//! Annotation keypoint connections follow pinned Rerun class/time grouping and
//! last-instance-wins keypoint insertion. Missing endpoints are omitted.
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_sdk_types::{archetypes as a, components as c};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::lines::LineTile;
use std::collections::{BTreeMap, BTreeSet};
pub struct SkeletonEntity {
    pub root_from_geometry: Option<[f64; 12]>,
    pub path: String,
    pub lines: Option<LineTile>,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub source_connections: usize,
    pub delivered_connections: usize,
    pub reason: Option<String>,
}
fn connections(
    points: &[[f32; 3]],
    classes: &[u16],
    keypoints: &[u16],
    context: &c::AnnotationContext,
    limit: usize,
) -> Result<(LineTile, usize)> {
    ensure!(
        points.len() <= 1_000_000 && limit <= 65536,
        "Skeleton admission bounds exceeded"
    );
    let mut groups = BTreeMap::<u16, BTreeMap<u16, [f32; 3]>>::new();
    for (i, point) in points.iter().enumerate() {
        if let Some(&keypoint) = keypoints.get(i).or_else(|| keypoints.last()) {
            let class = classes
                .get(i)
                .or_else(|| classes.last())
                .copied()
                .unwrap_or(0);
            groups.entry(class).or_default().insert(keypoint, *point);
        }
    }
    let mut tile = LineTile {
        radii: None,
        strips: vec![],
        colours: vec![],
        radius: 1.5,
        screen_space: true,
    };
    let mut source = 0;
    for (class, keypoints) in groups {
        let Some(class) = context.0.iter().find(|v| v.class_id.0 == class) else {
            continue;
        };
        let description = &class.class_description;
        let rgba = description
            .info
            .color
            .map(|color| color.0.to_be_bytes())
            .unwrap_or_else(|| crate::annotations::auto_color(description.info.id));
        for pair in &description.keypoint_connections {
            if let (Some(a), Some(b)) = (
                keypoints.get(&pair.keypoint0.0),
                keypoints.get(&pair.keypoint1.0),
            ) {
                source += 1;
                if tile.strips.len() < limit {
                    tile.strips.push(vec![*a, *b]);
                    tile.colours.push(rgba);
                }
            }
        }
    }
    Ok((tile, source))
}
impl StoreHub {
    pub fn skeletons_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_connections: usize,
    ) -> Result<Vec<SkeletonEntity>> {
        self.skeletons_at_impl(store, timeline, cursor, visible, cap, max_connections, None)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn skeletons_at_with_options(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_connections: usize,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<SkeletonEntity>> {
        options.validate()?;
        self.skeletons_at_impl(
            store,
            timeline,
            cursor,
            visible.or(options.visible_paths.as_ref()),
            cap,
            max_connections,
            Some(options),
        )
    }
    #[allow(clippy::too_many_arguments)]
    fn skeletons_at_impl(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_connections: usize,
        options: Option<&crate::pose_options::GeometryOptions>,
    ) -> Result<Vec<SkeletonEntity>> {
        ensure!(
            (1..=10).contains(&cap) && (1..=65536).contains(&max_connections),
            "Invalid skeleton query bounds"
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
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let current = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        let position = a::Points3D::descriptor_positions().component;
        let class = a::Points3D::descriptor_class_ids().component;
        let keypoint = a::Points3D::descriptor_keypoint_ids().component;
        let mut result = vec![];
        let mut remaining = max_connections;
        for path in recording.db.sorted_entity_paths() {
            if visible.is_some_and(|visible| !visible.contains(&path.to_string())) {
                continue;
            }
            if !recording
                .source_descriptors(path)
                .iter()
                .any(|d| d.component == keypoint)
            {
                continue;
            }
            let request = crate::sampling::SamplingQuery {
                rate_class: "points",
                timeline: name,
                cursor,
                cap,
                temporal,
            };
            let Some(sample) = crate::sampling::sample(recording, &request, path, position)? else {
                continue;
            };
            let query = LatestAtQuery::new(name, sample.time);
            let Some(context) = crate::annotations::inherited(&recording.db, &current, path) else {
                continue;
            };
            let mut entity = SkeletonEntity {
                root_from_geometry: None,
                path: path.to_string(),
                lines: None,
                sample_time: sample.time,
                source_hz: sample.source_hz,
                delivered_hz: sample.delivered_hz,
                source_connections: 0,
                delivered_connections: 0,
                reason: None,
            };
            let extraction = (|| -> Result<()> {
                let latest = recording
                    .db
                    .latest_at(&query, path, [position, class, keypoint]);
                let points = latest
                    .component_batch::<c::Position3D>(position)
                    .unwrap_or_default()
                    .into_iter()
                    .map(|v| v.0.0)
                    .collect::<Vec<_>>();
                let classes = latest
                    .component_batch::<c::ClassId>(class)
                    .unwrap_or_default()
                    .into_iter()
                    .map(|v| v.0.0)
                    .collect::<Vec<_>>();
                let keypoints = latest
                    .component_batch::<c::KeypointId>(keypoint)
                    .unwrap_or_default()
                    .into_iter()
                    .map(|v| v.0.0)
                    .collect::<Vec<_>>();
                let limit = if options.is_some() {
                    remaining
                } else {
                    max_connections
                };
                let (base, source) = connections(&points, &classes, &keypoints, &context, limit)?;
                let poses = options
                    .map(|o| o.instances(&path.to_string()))
                    .unwrap_or(std::slice::from_ref(&crate::pose_options::IDENTITY));
                let source = source
                    .checked_mul(poses.len())
                    .context("Skeleton count overflow")?;
                entity.source_connections = source;
                if base.strips.is_empty() {
                    if source > 0 {
                        entity.reason =
                            Some(format!("Skeleton connections reduced from {source} to0"));
                    }
                    return Ok(());
                }
                let (_, resolved) = forest
                    .transform_from_to(
                        TransformFrameIdHash::from_entity_path(&re_log_types::EntityPath::root()),
                        std::iter::once(crate::robotics::source_frame(
                            &recording.db,
                            if options.is_some() { &current } else { &query },
                            path,
                        )),
                        &|_| 1.,
                    )
                    .next()
                    .context("Missing skeleton source transform")?;
                let source_world = resolved?.target_from_source.to_cols_array();
                let world = if options.is_some_and(|options| options.canonical_placements) {
                    entity.root_from_geometry = Some(source_world);
                    crate::pose_options::IDENTITY
                } else {
                    source_world
                };
                let mut lines = LineTile {
                    radii: None,
                    strips: vec![],
                    colours: vec![],
                    radius: base.radius,
                    screen_space: base.screen_space,
                };
                for pose in poses {
                    let matrix = crate::pose_options::compose(&world, pose);
                    for (strip, color) in base.strips.iter().zip(&base.colours) {
                        if lines.strips.len() >= limit {
                            break;
                        }
                        lines.strips.push(
                            strip
                                .iter()
                                .map(|p| crate::robotics::transform(&matrix, *p))
                                .collect(),
                        );
                        lines.colours.push(*color);
                    }
                    if lines.strips.len() >= limit {
                        break;
                    }
                }
                lines.encode()?;
                entity.delivered_connections = lines.strips.len();
                if options.is_some() {
                    remaining -= entity.delivered_connections;
                }
                if entity.delivered_connections < source {
                    entity.reason = Some(format!(
                        "Skeleton connections reduced from {source} to{}",
                        entity.delivered_connections
                    ));
                }
                entity.lines = Some(lines);
                Ok(())
            })();
            if let Err(error) = extraction {
                entity.reason = Some(error.to_string());
            }
            if entity.lines.is_some() || entity.reason.is_some() {
                result.push(entity);
            }
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::encodings as e;
    fn annotation() -> c::AnnotationContext {
        c::AnnotationContext(vec![e::ClassDescriptionMapElem {
            class_id: e::ClassId(7),
            class_description: e::ClassDescription {
                info: e::AnnotationInfo {
                    id: 7,
                    label: Some("body".into()),
                    color: Some(e::Rgba32(0x10203040)),
                },
                keypoint_annotations: vec![],
                keypoint_connections: vec![
                    e::KeypointPair {
                        keypoint0: e::KeypointId(10),
                        keypoint1: e::KeypointId(11),
                    },
                    e::KeypointPair {
                        keypoint0: e::KeypointId(11),
                        keypoint1: e::KeypointId(10),
                    },
                    e::KeypointPair {
                        keypoint0: e::KeypointId(10),
                        keypoint1: e::KeypointId(99),
                    },
                ],
            },
        }])
    }
    #[test]
    fn source_keypoint_grouping_matches_pinned_clamping_last_duplicate_and_missing_endpoint_policy()
    -> Result<()> {
        let (tile, source) = connections(
            &[[0., 0., 0.], [1., 0., 0.], [2., 0., 0.], [3., 0., 0.]],
            [7].as_slice(),
            &[10, 11, 10],
            &annotation(),
            1,
        )?;
        assert_eq!(source, 2);
        assert_eq!(tile.strips, [vec![[3., 0., 0.], [1., 0., 0.]]]);
        assert_eq!(tile.colours, [[16, 32, 48, 64]]);
        assert!(tile.screen_space);
        assert_eq!(tile.radius, 1.5);
        assert!(
            connections(&[[0.; 3]], &[7], &[], &annotation(), 10)?
                .0
                .strips
                .is_empty()
        );
        Ok(())
    }
    #[test]
    fn repeated_skeletons_have_one_global_cap_and_preserve_pose_coordinates() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("pose_skeleton_global_budget").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::AnnotationContext::new(annotation().0))?;
        rec.log("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        for path in ["world/a", "world/b"] {
            rec.log(
                path,
                &a::Points3D::new([[0., 0., 0.], [1., 0., 0.]])
                    .with_class_ids([7])
                    .with_keypoint_ids([10, 11]),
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
        let mut options = crate::pose_options::GeometryOptions {
            canonical_meshes: true,
            ..Default::default()
        };
        let mut translated = crate::pose_options::IDENTITY;
        translated[9] = 100.;
        for path in ["/world/a", "/world/b"] {
            options
                .poses
                .insert(path.into(), vec![crate::pose_options::IDENTITY, translated]);
        }
        let result = hub.skeletons_at_with_options(&id, "frame", 0, None, 10, 3, &options)?;
        assert_eq!(
            result
                .iter()
                .map(|e| e.delivered_connections)
                .sum::<usize>(),
            3
        );
        assert_eq!(
            result.iter().map(|e| e.source_connections).sum::<usize>(),
            8
        );
        let first = result.iter().find(|e| e.path == "/world/a").unwrap();
        assert_eq!(
            first.lines.as_ref().unwrap().strips[2],
            vec![[110., 0., 0.], [111., 0., 0.]]
        );
        assert!(result.iter().all(|e| e.reason.is_some()));
        Ok(())
    }
    #[test]
    fn inherited_context_empty_shadow_reverse_seeks_and_hidden_filter_are_clear_aware() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("inherited_skeleton_source_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::AnnotationContext::new(annotation().0))?;
        rec.log(
            "world/person",
            &a::Points3D::new([[0., 0., 0.], [1., 0., 0.]])
                .with_class_ids([7])
                .with_keypoint_ids([10, 11]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log(
            "world/person",
            &a::AnnotationContext::new(std::iter::empty::<e::ClassDescriptionMapElem>()),
        )?;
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
        for cursor in [0, 10, 0] {
            let value = hub.skeletons_at(&id, "frame", cursor, None, 10, 65536)?;
            if cursor == 10 {
                assert!(value.is_empty());
            } else {
                assert_eq!(value.len(), 1);
                assert!(value[0].reason.is_none(), "{:?}", value[0].reason);
                assert_eq!(value[0].source_connections, 2);
                assert_eq!(value[0].delivered_connections, 2);
            }
        }
        assert!(
            hub.skeletons_at(&id, "frame", 0, Some(&BTreeSet::new()), 10, 65536)?
                .is_empty()
        );
        Ok(())
    }
}
