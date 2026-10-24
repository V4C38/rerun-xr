//! Bounded, clear-aware label content with current-cursor frame transforms.
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_sdk_types::components as c;
use re_tf::TransformFrameIdHash;
use re_types_core::ComponentIdentifier;
use serde::Serialize;
use std::collections::BTreeSet;

#[derive(Clone, Debug, Serialize)]
pub struct Label {
    pub anchor: [f32; 3],
    pub text: String,
    pub rgba: [u8; 4],
    pub height_world: Option<f32>,
    pub source_instance: u32,
    #[serde(default)]
    pub pose_index: u32,
}
#[derive(Clone, Debug, Serialize)]
pub struct LabelEntity {
    pub source_kind: String,
    pub content_sample_time: i64,
    pub content_source_hz: f64,
    pub path: String,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub labels: Vec<Label>,
    pub reason: Option<String>,
}
#[derive(Clone, Default, Debug, Serialize)]
pub struct LabelSet {
    pub entities: Vec<LabelEntity>,
    pub reduced_candidates: usize,
    pub truncated_text: usize,
    pub reduced_diagnostics: usize,
}
#[derive(Clone)]
struct Candidate {
    anchor: [f32; 3],
    text: String,
    rgba: [u8; 4],
    height: Option<f32>,
    index: usize,
    pose_index: u32,
    truncated: bool,
}
fn component(prefix: &str, field: &str) -> ComponentIdentifier {
    ComponentIdentifier::try_new(format!("{prefix}:{field}"))
        .expect("nonempty component identifier")
}
fn center(points: &[[f32; 3]]) -> [f32; 3] {
    let mut lo = [f32::INFINITY; 3];
    let mut hi = [f32::NEG_INFINITY; 3];
    for p in points {
        for a in 0..3 {
            lo[a] = lo[a].min(p[a]);
            hi[a] = hi[a].max(p[a]);
        }
    }
    if points.is_empty() {
        [0.; 3]
    } else {
        std::array::from_fn(|a| (lo[a] as f64 * 0.5 + hi[a] as f64 * 0.5) as f32)
    }
}
fn bounded_text(value: &str, limit: usize) -> (&str, bool) {
    let mut end = value.len().min(limit);
    while !value.is_char_boundary(end) {
        end -= 1;
    }
    (&value[..end], end < value.len())
}

#[derive(Clone, Debug)]
pub struct LabelSampleRequest {
    pub path: String,
    pub source_kind: String,
    pub sample_time: i64,
    pub content_sample_time: i64,
}
impl StoreHub {
    /// Candidate order is stable source path then instance. Nearest-to-user
    /// selection of at most 200 labels belongs to the client camera, not source.
    pub fn labels_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible_paths: Option<&BTreeSet<String>>,
        cap: u32,
        candidate_limit: usize,
    ) -> Result<LabelSet> {
        self.labels_at_impl(
            store,
            timeline,
            cursor,
            visible_paths,
            cap,
            candidate_limit,
            None,
            None,
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn labels_at_with_options(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible_paths: Option<&BTreeSet<String>>,
        cap: u32,
        candidate_limit: usize,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<LabelSet> {
        options.validate()?;
        self.labels_at_impl(
            store,
            timeline,
            cursor,
            visible_paths.or(options.visible_paths.as_ref()),
            cap,
            candidate_limit,
            Some(options),
            None,
        )
    }
    /// Refresh anchors using the exact retained content/geometry rows and current placement.
    /// Ordinary geometry updates never get advanced by a faster transform clock.
    pub fn labels_at_sample(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        request: &LabelSampleRequest,
        candidate_limit: usize,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<LabelSet> {
        options.validate()?;
        if options
            .visible_paths
            .as_ref()
            .is_some_and(|paths| !paths.contains(&request.path))
        {
            return Ok(LabelSet::default());
        }
        let paths = BTreeSet::from([request.path.clone()]);
        self.labels_at_impl(
            store,
            timeline,
            cursor,
            Some(&paths),
            10,
            candidate_limit,
            Some(options),
            Some(request),
        )
    }
    #[allow(clippy::too_many_arguments)]
    fn labels_at_impl(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible_paths: Option<&BTreeSet<String>>,
        cap: u32,
        candidate_limit: usize,
        options: Option<&crate::pose_options::GeometryOptions>,
        exact: Option<&LabelSampleRequest>,
    ) -> Result<LabelSet> {
        ensure!(
            (1..=10).contains(&cap) && (1..=4096).contains(&candidate_limit),
            "Invalid label query bounds"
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
        let custom: ComponentIdentifier = crate::ros::marker_geometry::LABEL_COMPONENT.into();
        let mut result = LabelSet::default();
        let mut admitted = 0;
        let mut text_bytes = 0;
        let mut diagnostics = 0;
        for path in recording.db.sorted_entity_paths() {
            if visible_paths.is_some_and(|visible| !visible.contains(&path.to_string())) {
                continue;
            }
            let present = recording
                .source_descriptors(path)
                .into_iter()
                .map(|d| d.component)
                .collect::<BTreeSet<_>>();
            if (present.contains(&component("TransformAxes3D", "axis_length"))
                || present.contains(&component("TransformAxes3D", "show_frame")))
                && exact.is_none_or(|request| {
                    request.path == path.to_string() && request.source_kind == "TransformAxes3D"
                })
            {
                let length = component("TransformAxes3D", "axis_length");
                let primary = if recording
                    .db
                    .latest_at(&current, path, [length])
                    .component_batch::<c::AxisLength>(length)
                    .is_some()
                {
                    length
                } else {
                    component("TransformAxes3D", "show_frame")
                };
                let request = crate::sampling::SamplingQuery {
                    rate_class: "points",
                    timeline: name,
                    cursor,
                    cap,
                    temporal,
                };
                if let Some(mut sample) =
                    crate::sampling::sample(recording, &request, path, primary)?
                {
                    if let Some(exact) = exact {
                        sample.time = exact.sample_time;
                    }
                    let geometry = LatestAtQuery::new(name, sample.time);
                    if let Some(value) = crate::axes::presentation(
                        &recording.db,
                        &geometry,
                        &current,
                        path,
                        &forest,
                        &recording.transforms,
                        options,
                    )? && value.show_frame
                    {
                        let mut labels = Vec::new();
                        for frame in value.axis_frames {
                            if admitted >= candidate_limit {
                                result.reduced_candidates += 1;
                                continue;
                            }
                            let (text, truncated) = bounded_text(&frame.frame, 1024);
                            if text_bytes + text.len() > 256 * 1024 {
                                result.truncated_text += 1;
                                continue;
                            }
                            admitted += 1;
                            text_bytes += text.len();
                            result.truncated_text += usize::from(truncated);
                            labels.push(Label {
                                anchor: [
                                    frame.root_from_axes[9] as f32,
                                    frame.root_from_axes[10] as f32,
                                    frame.root_from_axes[11] as f32,
                                ],
                                text: text.to_owned(),
                                rgba: [204, 204, 204, 255],
                                height_world: None,
                                source_instance: frame.source_instance,
                                pose_index: 0,
                            });
                        }
                        result.entities.push(LabelEntity {
                            source_kind: "TransformAxes3D".into(),
                            content_sample_time: sample.time,
                            content_source_hz: sample.source_hz,
                            path: path.to_string(),
                            sample_time: sample.time,
                            source_hz: sample.source_hz,
                            delivered_hz: sample.delivered_hz,
                            labels,
                            reason: (!value.diagnostics.is_empty())
                                .then(|| value.diagnostics.join("; ")),
                        });
                    }
                }
            }
            let prefixes = [
                "Points3D",
                "Boxes3D",
                "Ellipsoids3D",
                "Cylinders3D",
                "Capsules3D",
                "Arrows3D",
                "LineStrips3D",
            ]
            .into_iter()
            .filter(|prefix| {
                present.contains(&component(prefix, "labels"))
                    || present.contains(&component(prefix, "class_ids"))
            })
            .collect::<Vec<_>>();
            let prefixes = if options.is_none() {
                prefixes.into_iter().take(1).collect::<Vec<_>>()
            } else {
                prefixes
            };
            let prefixes = if present.contains(&custom) {
                vec![None]
            } else {
                prefixes.into_iter().map(Some).collect::<Vec<_>>()
            };
            for prefix in prefixes {
                if exact.is_some_and(|request| {
                    request.path != path.to_string()
                        || request.source_kind != prefix.unwrap_or("ros_label")
                }) {
                    continue;
                }
                if let Some(exact) = exact {
                    let clear =
                        re_sdk_types::archetypes::Clear::descriptor_is_recursive().component;
                    let mut ancestor = Some(path.clone());
                    let mut invalidated = false;
                    while let Some(parent) = ancestor {
                        let value = recording.db.latest_at(&current, &parent, [clear]);
                        let recursive = value
                            .component_batch::<c::ClearIsRecursive>(clear)
                            .is_some_and(|values| values.first().is_some_and(|value| *value.0));
                        if (parent == *path || recursive)
                            && value
                                .get(clear)
                                .and_then(|chunk| chunk.index(Some(&name)))
                                .is_some_and(|(time, _)| {
                                    !time.is_static()
                                        && time.as_i64()
                                            > exact.sample_time.min(exact.content_sample_time)
                                })
                        {
                            invalidated = true;
                            break;
                        }
                        ancestor = parent.parent();
                    }
                    if invalidated {
                        continue;
                    }
                }

                let primary = if present.contains(&custom) {
                    custom
                } else if let Some(prefix) = prefix {
                    let field = match prefix {
                        "Points3D" => "positions",
                        "Boxes3D" | "Ellipsoids3D" => "half_sizes",
                        "Cylinders3D" | "Capsules3D" => "lengths",
                        "Arrows3D" => "vectors",
                        _ => "strips",
                    };
                    component(prefix, field)
                } else {
                    continue;
                };
                let request = crate::sampling::SamplingQuery {
                    rate_class: "points",
                    timeline: name,
                    cursor,
                    cap,
                    temporal,
                };
                let Some(mut sample) = crate::sampling::sample(recording, &request, path, primary)?
                else {
                    continue;
                };
                let content_component = prefix
                    .map(|prefix| {
                        let labels = component(prefix, "labels");
                        if present.contains(&labels) {
                            labels
                        } else {
                            component(prefix, "class_ids")
                        }
                    })
                    .unwrap_or(custom);
                let content =
                    crate::sampling::sample(recording, &request, path, content_component)?;
                let content_time = exact
                    .map(|request| request.content_sample_time)
                    .unwrap_or_else(|| content.as_ref().map_or(cursor, |sample| sample.time));
                if let Some(exact) = exact {
                    sample.time = exact.sample_time;
                }
                let content_query = LatestAtQuery::new(name, content_time);
                let query = LatestAtQuery::new(name, sample.time);
                let mut collapsed_heights = 0usize;
                let extracted = (|| -> Result<(Vec<Candidate>, usize)> {
                    let mut candidates = vec![];
                    let mut explicit_frame = None;
                    let mut candidate_bytes = 0usize;
                    let mut world_anchors = false;
                    let mut shared_world_anchor = None;
                    let mut total;
                    if primary == custom {
                        let values = recording
                            .db
                            .latest_at(&query, path, [custom])
                            .component_batch::<c::Text>(custom)
                            .unwrap_or_default();
                        let Some(text) = values.first() else {
                            return Ok((vec![], 0));
                        };
                        ensure!(
                            text.0.as_str().len() <= 64 * 1024,
                            "Label metadata exceeds64KiB"
                        );
                        let value: serde_json::Value = serde_json::from_str(text.0.as_str())?;
                        let frame = value["reference_frame"]
                            .as_str()
                            .context("Label has no reference frame")?;
                        ensure!(!frame.is_empty(), "Label has an empty reference frame");
                        explicit_frame =
                            Some(TransformFrameIdHash::new(&c::TransformFrameId::from(frame)));
                        let anchor = value["position"]
                            .as_array()
                            .context("Label has no source anchor")?;
                        ensure!(anchor.len() == 3, "Invalid label anchor");
                        let anchor =
                            std::array::from_fn(|i| anchor[i].as_f64().unwrap_or(f64::NAN) as f32);
                        let color = value["color"].as_array().context("Label has no RGBA")?;
                        ensure!(color.len() == 4, "Invalid label RGBA");
                        let mut rgba = [0; 4];
                        for (i, v) in color.iter().enumerate() {
                            rgba[i] = u8::try_from(v.as_u64().context("Invalid label RGBA")?)?;
                        }
                        let height = value["height_world"]
                            .as_f64()
                            .context("Label has no source height")?
                            as f32;
                        ensure!(height.is_finite() && height >= 0., "Invalid label height");
                        let text = value["text"].as_str().context("Label has no source text")?;
                        if height > 0. && !text.is_empty() {
                            candidates.push(Candidate {
                                anchor,
                                text: text.into(),
                                rgba,
                                height: Some(height),
                                index: 0,
                                pose_index: 0,
                                truncated: false,
                            });
                        }
                        total = candidates.len();
                    } else {
                        let prefix = prefix.unwrap();
                        let labels = component(prefix, "labels");
                        let colors = component(prefix, "colors");
                        let classes = component(prefix, "class_ids");
                        let keypoints = component(prefix, "keypoint_ids");
                        let show = component(prefix, "show_labels");
                        let ids = [
                            labels,
                            colors,
                            classes,
                            keypoints,
                            show,
                            component(prefix, "positions"),
                            component(prefix, "centers"),
                            component(prefix, "translations"),
                            component(prefix, "half_sizes"),
                            component(prefix, "lengths"),
                            component(prefix, "vectors"),
                            component(prefix, "origins"),
                            component(prefix, "strips"),
                        ];
                        let latest = recording.db.latest_at(&query, path, ids);
                        let label_content =
                            recording.db.latest_at(&content_query, path, [labels, show]);
                        let show = recording
                            .db
                            .latest_at(&current, path, [show])
                            .component_batch::<c::ShowLabels>(show)
                            .and_then(|v| v.first().copied())
                            .map(|v| bool::from(v.0));
                        if show == Some(false) {
                            return Ok((vec![], 0));
                        }
                        let labels = label_content
                            .component_batch::<c::Text>(labels)
                            .unwrap_or_default();
                        let colors = latest
                            .component_batch::<c::Color>(colors)
                            .unwrap_or_default();
                        let classes = latest
                            .component_batch::<c::ClassId>(classes)
                            .unwrap_or_default();
                        let keypoints = latest
                            .component_batch::<c::KeypointId>(keypoints)
                            .unwrap_or_default();
                        let mut anchors = match prefix {
                            "Points3D" => latest
                                .component_batch::<c::Position3D>(component(prefix, "positions"))
                                .unwrap_or_default()
                                .into_iter()
                                .map(|p| p.0.0)
                                .collect::<Vec<_>>(),
                            "LineStrips3D" => latest
                                .component_batch::<c::LineStrip3D>(component(prefix, "strips"))
                                .unwrap_or_default()
                                .into_iter()
                                .map(|s| center(&s.0.iter().map(|p| p.0).collect::<Vec<_>>()))
                                .collect(),
                            "Arrows3D" => {
                                let vectors = latest
                                    .component_batch::<c::Vector3D>(component(prefix, "vectors"))
                                    .unwrap_or_default();
                                let origins = latest
                                    .component_batch::<c::Position3D>(component(prefix, "origins"))
                                    .unwrap_or_default();
                                vectors
                                    .iter()
                                    .enumerate()
                                    .map(|(i, v)| {
                                        let origin = origins
                                            .get(i)
                                            .or_else(|| origins.first())
                                            .map(|v| v.0.0)
                                            .unwrap_or([0.; 3]);
                                        std::array::from_fn(|a| origin[a] + v.0.0[a] * 0.5)
                                    })
                                    .collect()
                            }
                            _ => {
                                let count = if prefix == "Cylinders3D" {
                                    latest
                                        .component_batch::<c::Length>(component(prefix, "lengths"))
                                        .map_or(0, |v| v.len())
                                } else {
                                    latest
                                        .component_batch::<c::HalfSize3D>(component(
                                            prefix,
                                            "half_sizes",
                                        ))
                                        .map_or(0, |v| v.len())
                                };
                                let centers = latest
                                    .component_batch::<c::Translation3D>(component(
                                        prefix, "centers",
                                    ))
                                    .unwrap_or_default();
                                (0..count)
                                    .map(|i| {
                                        centers
                                            .get(i)
                                            .or_else(|| centers.first())
                                            .map(|v| v.0.0)
                                            .unwrap_or([0.; 3])
                                    })
                                    .collect()
                            }
                        };
                        if let Some(options) = options
                            && matches!(
                                prefix,
                                "Boxes3D" | "Ellipsoids3D" | "Cylinders3D" | "Capsules3D"
                            )
                        {
                            let (_, resolved) = forest
                                .transform_from_to(
                                    TransformFrameIdHash::from_entity_path(
                                        &re_log_types::EntityPath::root(),
                                    ),
                                    std::iter::once(crate::robotics::source_frame(
                                        &recording.db,
                                        &current,
                                        path,
                                    )),
                                    &|_| 1.,
                                )
                                .next()
                                .context("Missing posed label frame")?;
                            if let Some(bounds) = crate::posed_solids::bounds(
                                &recording.db,
                                &query,
                                path,
                                &resolved?.target_from_source.to_cols_array(),
                                &format!("rerun.archetypes.{prefix}"),
                                options,
                            )? {
                                anchors = bounds.label_anchors;
                                world_anchors = true;
                                if let (Some(min), Some(max)) =
                                    (bounds.bounds_min, bounds.bounds_max)
                                {
                                    shared_world_anchor = Some(std::array::from_fn(|a| {
                                        ((min[a] as f64 + max[a] as f64) * 0.5) as f32
                                    }));
                                }
                            }
                        }
                        // Pinned component_fallbacks::show_labels_fallback: a shared
                        // label is visible; per-instance labels default off at30.
                        if !show.unwrap_or(labels.len() == 1 || anchors.len() < 30) {
                            return Ok((vec![], 0));
                        }
                        let context = crate::annotations::inherited(&recording.db, &current, path);
                        let count = if labels.len() == 1 && !anchors.is_empty() {
                            1
                        } else if !labels.is_empty() {
                            labels.len().min(anchors.len())
                        } else {
                            anchors.len()
                        };
                        ensure!(
                            anchors.len() <= 1_000_000,
                            "Label source exceeds one million anchors"
                        );
                        let mut valid_count = 0;
                        for i in 0..count {
                            let class = classes.get(i).or_else(|| {
                                if options.is_some() {
                                    classes.last()
                                } else {
                                    classes.first()
                                }
                            });
                            let keypoint = keypoints.get(i).or_else(|| {
                                if options.is_some() {
                                    keypoints.last()
                                } else {
                                    keypoints.first()
                                }
                            });
                            let info = class.and_then(|id| {
                                crate::annotations::info(
                                    context.as_ref(),
                                    id.0.0,
                                    keypoint.map(|v| v.0.0),
                                )
                            });
                            let text = labels
                                .get(i)
                                .map(|v| v.0.as_str())
                                .or_else(|| info.and_then(|v| v.label.as_ref().map(|v| v.as_str())))
                                .unwrap_or("");
                            if text.is_empty() {
                                continue;
                            }
                            valid_count += 1;
                            if candidates.len() >= candidate_limit.saturating_sub(admitted) {
                                continue;
                            }
                            let (text, truncated) = bounded_text(text, 4096);
                            if candidate_bytes + text.len() > 1024 * 1024 - text_bytes {
                                continue;
                            }
                            candidate_bytes += text.len();
                            let rgba = colors
                                .get(i)
                                .or_else(|| {
                                    if options.is_some() {
                                        colors.last()
                                    } else {
                                        colors.first()
                                    }
                                })
                                .map(|v| v.0.0.to_be_bytes())
                                .or_else(|| info.and_then(|v| v.color.map(|v| v.0.to_be_bytes())))
                                .unwrap_or_else(|| crate::annotations::entity_color(path));
                            let anchor = if labels.len() == 1 {
                                shared_world_anchor.unwrap_or_else(|| center(&anchors))
                            } else {
                                anchors[i]
                            };
                            candidates.push(Candidate {
                                anchor,
                                text: text.into(),
                                rgba,
                                height: None,
                                index: i,
                                pose_index: options
                                    .filter(|_| {
                                        matches!(
                                            prefix,
                                            "Boxes3D"
                                                | "Ellipsoids3D"
                                                | "Cylinders3D"
                                                | "Capsules3D"
                                        )
                                    })
                                    .map_or(0, |options| {
                                        i.min(options.instances(&path.to_string()).len() - 1) as u32
                                    }),
                                truncated,
                            });
                        }
                        total = valid_count;
                    }
                    let (_, resolved) = forest
                        .transform_from_to(
                            TransformFrameIdHash::from_entity_path(
                                &re_log_types::EntityPath::root(),
                            ),
                            std::iter::once(explicit_frame.unwrap_or_else(|| {
                                crate::robotics::source_frame(
                                    &recording.db,
                                    if options.is_some() { &current } else { &query },
                                    path,
                                )
                            })),
                            &|_| 1.,
                        )
                        .next()
                        .context("Missing label transform")?;
                    let world = resolved?.target_from_source.to_cols_array();
                    let poses = options
                        .map(|o| o.instances(&path.to_string()))
                        .unwrap_or(std::slice::from_ref(&crate::pose_options::IDENTITY));
                    let repeated =
                        options.is_some() && prefix == Some("Points3D") && primary != custom;
                    if repeated {
                        total = total
                            .checked_mul(poses.len())
                            .context("Label count overflow")?;
                    }
                    let mut transformed = Vec::with_capacity(
                        candidate_limit
                            .saturating_sub(admitted)
                            .min(candidates.len()),
                    );
                    let mut bytes = 0usize;
                    for (pose_index, pose) in
                        poses
                            .iter()
                            .enumerate()
                            .take(if repeated { poses.len() } else { 1 })
                    {
                        let matrix = if options.is_some() {
                            crate::pose_options::compose(&world, pose)
                        } else {
                            world
                        };
                        for candidate in &candidates {
                            if transformed.len() >= candidate_limit.saturating_sub(admitted)
                                || bytes + candidate.text.len() > 1024 * 1024 - text_bytes
                            {
                                break;
                            }
                            let mut candidate = candidate.clone();
                            bytes += candidate.text.len();
                            if !world_anchors {
                                candidate.anchor =
                                    crate::robotics::transform(&matrix, candidate.anchor);
                                candidate.pose_index = pose_index as u32;
                            }
                            ensure!(
                                candidate.anchor.iter().all(|v| v.is_finite()),
                                "Invalid label world anchor"
                            );
                            if let Some(height) = candidate.height.as_mut() {
                                *height *= crate::robotics::radius_scale(&matrix);
                                ensure!(
                                    height.is_finite(),
                                    "Label world height exceeds render precision"
                                );
                                if *height <= 0. {
                                    collapsed_heights += 1;
                                    continue;
                                }
                            }
                            transformed.push(candidate);
                        }
                        if transformed.len() >= candidate_limit.saturating_sub(admitted)
                            || bytes >= 1024 * 1024 - text_bytes
                        {
                            break;
                        }
                    }
                    let candidates = transformed;
                    Ok((candidates, total))
                })();
                let mut entity = LabelEntity {
                    source_kind: prefix.unwrap_or("ros_label").into(),
                    content_sample_time: content_time,
                    content_source_hz: content.as_ref().map_or(0., |sample| sample.source_hz),
                    path: path.to_string(),
                    sample_time: sample.time,
                    source_hz: sample.source_hz,
                    delivered_hz: sample.delivered_hz,
                    labels: vec![],
                    reason: None,
                };
                match extracted {
                    Err(error) => entity.reason = Some(error.to_string()),
                    Ok((candidates, total)) => {
                        result.reduced_candidates += total.saturating_sub(candidates.len());
                        if collapsed_heights > 0 {
                            entity.reason = Some(format!(
                                "{collapsed_heights} world-height labels suppressed by degenerate transform"
                            ));
                        }
                        for candidate in candidates {
                            if admitted >= candidate_limit || text_bytes >= 1024 * 1024 {
                                result.reduced_candidates += 1;
                                continue;
                            }
                            let (text, truncated) =
                                bounded_text(&candidate.text, 4096.min(1024 * 1024 - text_bytes));
                            result.truncated_text += usize::from(truncated || candidate.truncated);
                            text_bytes += text.len();
                            entity.labels.push(Label {
                                anchor: candidate.anchor,
                                text: text.into(),
                                rgba: candidate.rgba,
                                height_world: candidate.height,
                                source_instance: candidate.index as u32,
                                pose_index: candidate.pose_index,
                            });
                            admitted += 1;
                        }
                    }
                }
                if entity.reason.is_some() {
                    if diagnostics < 256 {
                        result.entities.push(entity);
                        diagnostics += 1;
                    } else {
                        result.reduced_diagnostics += 1;
                    }
                } else if !entity.labels.is_empty() {
                    result.entities.push(entity);
                }
            }
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn shared_labels_use_batch_center_current_transform_hidden_filter_and_reverse_clears()
    -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("label_content_transform_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::Transform3D::from_translation([0., 0., 0.]))?;
        rec.log(
            "world/points",
            &a::Points3D::new([[1., 0., 0.], [3., 0., 0.]])
                .with_labels(["shared source label"])
                .with_colors([0x10203040u32]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        rec.set_time_sequence("frame", 20);
        rec.log("world/points", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        for cursor in [0, 10, 20, 10, 0] {
            let result = hub.labels_at(&id, "frame", cursor, None, 10, 4096)?;
            if cursor == 20 {
                assert!(result.entities.is_empty());
                continue;
            }
            let entity = result
                .entities
                .iter()
                .find(|v| v.path == "/world/points")
                .unwrap();
            assert_eq!(entity.labels.len(), 1);
            assert_eq!(entity.sample_time, cursor);
            assert_eq!(
                entity.labels[0].anchor,
                [if cursor == 10 { 12. } else { 2. }, 0., 0.]
            );
            assert_eq!(entity.labels[0].text, "shared source label");
            assert_eq!(entity.labels[0].rgba, [16, 32, 48, 64]);
        }
        assert!(
            hub.labels_at(&id, "frame", 10, Some(&BTreeSet::new()), 10, 4096)?
                .entities
                .is_empty()
        );
        assert!(hub.labels_at(&id, "frame", 10, None, 0, 4096).is_err());
        assert!(hub.labels_at(&id, "frame", 10, None, 10, 4097).is_err());
        Ok(())
    }
    #[test]
    fn utf8_reduction_never_splits_codepoints() {
        assert_eq!(bounded_text("a😀z", 4), ("a", true));
        assert_eq!(bounded_text("a😀z", 5), ("a😀", true));
        assert_eq!(bounded_text("a😀z", 6), ("a😀z", false));
    }
}

#[cfg(test)]
mod bounds_tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn candidate_limit_utf8_and_current_show_labels_are_explicit() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("bounded_labels_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "points",
            &a::Points3D::new([[0., 0., 0.], [1., 0., 0.]])
                .with_labels(["😀".repeat(2000), "second".into()]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log(
            "points",
            &a::Points3D::update_fields().with_show_labels(false),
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
        let result = hub.labels_at(&id, "frame", 0, None, 10, 1)?;
        assert_eq!(result.reduced_candidates, 1);
        assert_eq!(result.truncated_text, 1);
        assert_eq!(result.entities[0].labels.len(), 1);
        assert_eq!(result.entities[0].labels[0].text.len(), 4096);
        assert!(result.entities[0].labels[0].text.is_char_boundary(4096));
        assert!(
            hub.labels_at(&id, "frame", 10, None, 10, 1)?
                .entities
                .is_empty()
        );
        Ok(())
    }
}

#[cfg(test)]
mod visibility_tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn pinned_default_hides_thirty_instance_labels_but_explicit_show_and_shared_label_work()
    -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("pinned_label_visibility_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "many",
            &a::Points3D::new((0..30).map(|i| [i as f32, 0., 0.]))
                .with_labels((0..30).map(|i| format!("point{i}"))),
        )?;
        rec.log(
            "shared",
            &a::Points3D::new((0..30).map(|i| [i as f32, 0., 0.])).with_labels(["shared"]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("many", &a::Points3D::update_fields().with_show_labels(true))?;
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
        let initial = hub.labels_at(&id, "frame", 0, None, 10, 4096)?;
        assert_eq!(initial.entities.len(), 1);
        assert_eq!(initial.entities[0].path, "/shared");
        assert_eq!(initial.entities[0].labels[0].anchor, [14.5, 0., 0.]);
        let overridden = hub.labels_at(&id, "frame", 10, None, 10, 4096)?;
        assert_eq!(
            overridden
                .entities
                .iter()
                .find(|v| v.path == "/many")
                .unwrap()
                .labels
                .len(),
            30
        );
        Ok(())
    }
}

#[cfg(test)]
mod pose_tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn singular_pose_suppresses_zero_height_world_labels_without_invalid_scene_data() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("singular_world_height_labels").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        let metadata = serde_json::json!({"text":"source text","position":[0,0,0],"reference_frame":"tf#/world","color":[255,255,255,255],"height_world":0.1});
        rec.log(
            "world/label",
            &re_sdk_types::AnyValues::default().with_component::<c::Text>(
                crate::ros::marker_geometry::LABEL_COMPONENT,
                [metadata.to_string()],
            ),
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
        let mut options = crate::pose_options::GeometryOptions {
            canonical_meshes: true,
            ..Default::default()
        };
        let mut singular = crate::pose_options::IDENTITY;
        singular[8] = 0.;
        options.poses.insert("/world/label".into(), vec![singular]);
        let collapsed = hub.labels_at_with_options(&id, "frame", 0, None, 10, 4096, &options)?;
        assert_eq!(collapsed.reduced_candidates, 1, "{collapsed:?}");
        assert!(collapsed.entities.iter().all(|v| v.labels.is_empty()));
        assert!(
            collapsed.entities[0]
                .reason
                .as_ref()
                .is_some_and(|v| v.contains("degenerate transform"))
        );
        options.poses.clear();
        let restored = hub.labels_at_with_options(&id, "frame", 0, None, 10, 4096, &options)?;
        assert_eq!(restored.entities[0].labels[0].height_world, Some(0.1));
        Ok(())
    }
    #[test]
    fn repeated_point_labels_keep_source_identity_pose_index_and_global_budget() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("pose_label_source_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        for path in ["world/a", "world/b"] {
            rec.log(
                path,
                &a::Points3D::new([[1., 0., 0.], [2., 0., 0.]])
                    .with_labels(["one", "two"])
                    .with_show_labels(true),
            )?;
        }
        rec.set_time_sequence("frame", 10);
        rec.log("world/a", &a::Clear::recursive())?;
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
        for cursor in [0, 10, 0] {
            let result = hub.labels_at_with_options(&id, "frame", cursor, None, 10, 3, &options)?;
            let labels = result
                .entities
                .iter()
                .flat_map(|e| e.labels.iter())
                .collect::<Vec<_>>();
            assert_eq!(labels.len(), 3);
            assert_eq!(result.reduced_candidates, if cursor == 10 { 1 } else { 5 });
            assert_eq!(
                (
                    labels[0].source_instance,
                    labels[0].pose_index,
                    labels[0].anchor
                ),
                (0, 0, [11., 0., 0.])
            );
            assert_eq!((labels[1].source_instance, labels[1].pose_index), (1, 0));
            assert_eq!(
                (
                    labels[2].source_instance,
                    labels[2].pose_index,
                    labels[2].anchor
                ),
                (0, 1, [111., 0., 0.])
            );
        }
        assert!(
            hub.labels_at_with_options(&id, "frame", 0, Some(&BTreeSet::new()), 10, 3, &options)?
                .entities
                .is_empty()
        );
        Ok(())
    }
}
