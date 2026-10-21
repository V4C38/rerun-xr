//! Image-space geometry, queried independently from its receiving image.
//! Geometry retains source entity identity, inherited annotations and native
//! pixel coordinates. A panel composes inverse(image affine)*overlay affine.
use crate::scheduled_forest::TransformForest;
use crate::{StoreHub, sampling::SamplingQuery};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::Archetype as _;
use re_sdk_types::{archetypes as a, components as c};
use re_types_core::ComponentIdentifier;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};
mod budget;
mod keypoints;
pub use budget::{
    ImageOverlayCandidate, OverlayQuota, allocate_overlay_budget,
    allocate_overlay_budget_for_presentations,
};
pub type OverlayKey = (String, &'static str);
#[derive(Clone, Debug, Serialize)]
pub struct OverlayPrimitive {
    pub kind: &'static str,
    pub positions: Vec<[f32; 2]>,
    pub rgba: [u8; 4],
    pub radius: f32,
    pub closed: bool,
    pub source_instance: u32,
    pub label: Option<String>,
    pub label_position: Option<[f32; 2]>,
}
#[derive(Clone, Debug, Serialize)]
pub struct ImageOverlayEntity {
    pub path: String,
    pub source_kind: &'static str,
    pub camera_path: Option<String>,
    pub image_from_pixel: [f64; 6],
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub source_primitives: usize,
    pub draw_order: f32,
    pub primitives: Vec<OverlayPrimitive>,
    pub reason: Option<String>,
}
pub struct ImageOverlayRequest<'a> {
    pub store: &'a str,
    pub timeline: &'a str,
    pub time: i64,
    pub image_hz: u32,
    pub max_primitives: usize,
    pub max_vertices: usize,
    pub max_labels: usize,
    pub quotas: Option<&'a BTreeMap<OverlayKey, OverlayQuota>>,
    pub visible_paths: Option<&'a BTreeSet<String>>,
}
#[derive(Clone, Copy)]
enum Kind {
    Points,
    Boxes,
    Lines,
    Arrows,
    Ellipses,
}
impl Kind {
    fn name(self) -> &'static str {
        match self {
            Self::Points => "Points2D",
            Self::Boxes => "Boxes2D",
            Self::Lines => "LineStrips2D",
            Self::Arrows => "Arrows2D",
            Self::Ellipses => "Ellipses2D",
        }
    }
    fn fields(self) -> [ComponentIdentifier; 7] {
        macro_rules! fields {
            ($t:ident,$primary:ident,$radius:ident) => {
                [
                    a::$t::$primary().component,
                    a::$t::descriptor_colors().component,
                    a::$t::$radius().component,
                    a::$t::descriptor_class_ids().component,
                    a::$t::descriptor_draw_order().component,
                    a::$t::descriptor_labels().component,
                    a::$t::descriptor_show_labels().component,
                ]
            };
        }
        match self {
            Self::Points => fields!(Points2D, descriptor_positions, descriptor_radii),
            Self::Boxes => fields!(Boxes2D, descriptor_half_sizes, descriptor_radii),
            Self::Lines => fields!(LineStrips2D, descriptor_strips, descriptor_radii),
            Self::Arrows => fields!(Arrows2D, descriptor_vectors, descriptor_radii),
            Self::Ellipses => fields!(Ellipses2D, descriptor_half_sizes, descriptor_line_radii),
        }
    }
    fn drivers(self) -> std::borrow::Cow<'static, [re_types_core::ComponentDescriptor]> {
        match self {
            Self::Points => a::Points2D::all_components(),
            Self::Boxes => a::Boxes2D::all_components(),
            Self::Lines => a::LineStrips2D::all_components(),
            Self::Arrows => a::Arrows2D::all_components(),
            Self::Ellipses => a::Ellipses2D::all_components(),
        }
    }
    fn minimum(self) -> usize {
        match self {
            Self::Points => 48,
            Self::Boxes => 16,
            Self::Lines => 4,
            Self::Arrows => 7,
            Self::Ellipses => 192,
        }
    }
    fn order(self) -> f32 {
        match self {
            Self::Points => 30.,
            Self::Boxes | Self::Ellipses => 10.,
            Self::Lines | Self::Arrows => 20.,
        }
    }
}
fn pick<T>(values: &[T], i: usize) -> Option<&T> {
    if values.is_empty() {
        None
    } else {
        values.get(i.min(values.len() - 1))
    }
}
fn bounded_label(value: &str, limit: usize) -> (String, bool) {
    let mut end = value.len().min(limit);
    while !value.is_char_boundary(end) {
        end -= 1;
    }
    (value[..end].to_owned(), end < value.len())
}
impl StoreHub {
    pub fn image_overlays_at(
        &mut self,
        request: ImageOverlayRequest<'_>,
    ) -> Result<Vec<ImageOverlayEntity>> {
        ensure!(
            (1..=10).contains(&request.image_hz),
            "Invalid overlay image rate"
        );
        let candidates = self.image_overlay_candidates_at(&request)?;
        let allocated = allocate_overlay_budget(
            &candidates,
            request.max_primitives,
            request.max_vertices,
            request.max_labels,
        )?;
        let quotas = if let Some(quotas) = request.quotas {
            ensure!(
                quotas.len() == candidates.len()
                    && candidates.iter().all(|candidate| quotas
                        .get(&candidate.key())
                        .is_some_and(|quota| quota.max_primitives >= 1
                            && quota.max_vertices >= candidate.minimum_vertices)),
                "Invalid overlay source quotas"
            );
            ensure!(
                quotas.values().map(|q| q.max_primitives).sum::<usize>() <= request.max_primitives
                    && quotas.values().map(|q| q.max_vertices).sum::<usize>()
                        <= request.max_vertices
                    && quotas.values().map(|q| q.max_labels).sum::<usize>() <= request.max_labels,
                "Overlay quotas exceed aggregate budget"
            );
            quotas
        } else {
            &allocated
        };
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == request.store)
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(name, _)| name.as_str() == request.timeline)
            .context("Unknown timeline")?;
        let sampling = SamplingQuery {
            rate_class: "images",
            timeline: name,
            cursor: request.time,
            cap: request.image_hz,
            temporal: definition.typ().is_temporal(),
        };
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let current = LatestAtQuery::new(name, request.time);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        let paths: Vec<EntityPath> = recording.db.sorted_entity_paths().cloned().collect();
        let mut entities = Vec::new();
        for path in paths {
            if request
                .visible_paths
                .is_some_and(|visible| !visible.contains(&path.to_string()))
            {
                continue;
            }
            for kind in [
                Kind::Points,
                Kind::Boxes,
                Kind::Lines,
                Kind::Arrows,
                Kind::Ellipses,
            ] {
                let Some(quota) = quotas.get(&(path.to_string(), kind.name())) else {
                    continue;
                };
                let fields = kind.fields();
                let mut drivers: Vec<_> = kind
                    .drivers()
                    .iter()
                    .map(|field| (path.clone(), field.component))
                    .collect();
                crate::image_sampling::annotation_drivers(
                    recording,
                    &current,
                    name,
                    &path,
                    &mut drivers,
                );
                let Some(sampled) = crate::image_sampling::sample_driven(
                    recording, &sampling, &path, fields[0], &drivers,
                )?
                else {
                    continue;
                };
                let frame = crate::robotics::source_frame(&recording.db, &current, &path);
                let mut entity = ImageOverlayEntity {
                    path: path.to_string(),
                    source_kind: kind.name(),
                    camera_path: crate::depth::typed_camera_path(
                        recording, &current, &forest, frame,
                    )
                    .map(|path| path.to_string()),
                    image_from_pixel: [1., 0., 0., 1., 0., 0.],
                    sample_time: sampled.time,
                    source_hz: sampled.source_hz,
                    delivered_hz: sampled.delivered_hz,
                    source_primitives: 0,
                    draw_order: kind.order(),
                    primitives: Vec::new(),
                    reason: None,
                };
                let mut truncated_labels = 0;
                let result = (|| -> Result<()> {
                    entity.image_from_pixel =
                        crate::depth::image_affine(&forest, frame)?.map(f64::from);
                    let query = LatestAtQuery::new(name, sampled.time);
                    let latest = recording.db.latest_at(&query, &path, fields);
                    let colors = latest
                        .component_batch::<c::Color>(fields[1])
                        .unwrap_or_default();
                    let radii = latest
                        .component_batch::<c::Radius>(fields[2])
                        .unwrap_or_default();
                    let classes = latest
                        .component_batch::<c::ClassId>(fields[3])
                        .unwrap_or_default();
                    let orders = latest
                        .component_batch::<c::DrawOrder>(fields[4])
                        .unwrap_or_default();
                    let labels = latest
                        .component_batch::<c::Text>(fields[5])
                        .unwrap_or_default();
                    ensure!(orders.len() <= 1, "Overlay draw order must be singular");
                    entity.draw_order = orders.first().map_or(kind.order(), |order| order.0.0);
                    ensure!(
                        entity.draw_order.is_finite(),
                        "Nonfinite overlay draw order"
                    );
                    let show_labels = latest
                        .component_batch::<c::ShowLabels>(fields[6])
                        .unwrap_or_default();
                    ensure!(
                        show_labels.len() <= 1,
                        "Overlay ShowLabels must be singular"
                    );
                    let context = crate::annotations::inherited(&recording.db, &query, &path);
                    let fallback = crate::annotations::entity_color(&path);
                    let point_keypoints = if matches!(kind, Kind::Points) {
                        let component = a::Points2D::descriptor_keypoint_ids().component;
                        recording
                            .db
                            .latest_at(&query, &path, [component])
                            .component_batch::<c::KeypointId>(component)
                            .unwrap_or_default()
                    } else {
                        Vec::new()
                    };
                    let mut geometries: Vec<(&'static str, Vec<[f32; 2]>, bool, usize)> =
                        Vec::new();
                    match kind {
                        Kind::Points => {
                            for value in latest
                                .component_batch::<c::Position2D>(fields[0])
                                .unwrap_or_default()
                            {
                                geometries.push(("point", vec![value.0.0], false, 48));
                            }
                        }
                        Kind::Lines => {
                            for value in latest
                                .component_batch::<c::LineStrip2D>(fields[0])
                                .unwrap_or_default()
                            {
                                if value.0.len() >= 2 {
                                    let n = value.0.len();
                                    geometries.push((
                                        "path",
                                        value.0.iter().map(|v| v.0).collect(),
                                        false,
                                        (n - 1) * 4,
                                    ));
                                }
                            }
                        }
                        Kind::Arrows => {
                            let origins = recording
                                .db
                                .latest_at(
                                    &query,
                                    &path,
                                    [a::Arrows2D::descriptor_origins().component],
                                )
                                .component_batch::<c::Position2D>(
                                    a::Arrows2D::descriptor_origins().component,
                                )
                                .unwrap_or_default();
                            for (i, value) in latest
                                .component_batch::<c::Vector2D>(fields[0])
                                .unwrap_or_default()
                                .iter()
                                .enumerate()
                            {
                                let origin = pick(&origins, i).map_or([0., 0.], |v| v.0.0);
                                geometries.push((
                                    "arrow",
                                    vec![
                                        origin,
                                        [origin[0] + value.0.0[0], origin[1] + value.0.0[1]],
                                    ],
                                    false,
                                    7,
                                ));
                            }
                        }
                        Kind::Boxes | Kind::Ellipses => {
                            let component = if matches!(kind, Kind::Boxes) {
                                a::Boxes2D::descriptor_centers().component
                            } else {
                                a::Ellipses2D::descriptor_centers().component
                            };
                            let centers = recording
                                .db
                                .latest_at(&query, &path, [component])
                                .component_batch::<c::Position2D>(component)
                                .unwrap_or_default();
                            for (i, value) in latest
                                .component_batch::<c::HalfSize2D>(fields[0])
                                .unwrap_or_default()
                                .iter()
                                .enumerate()
                            {
                                let center = pick(&centers, i).map_or([0., 0.], |v| v.0.0);
                                let half = value.0.0;
                                ensure!(
                                    half.iter().all(|x| x.is_finite() && *x >= 0.),
                                    "Invalid overlay half size"
                                );
                                if matches!(kind, Kind::Ellipses) {
                                    geometries.push(("ellipse", vec![center, half], true, 192));
                                } else {
                                    geometries.push((
                                        "path",
                                        vec![
                                            [center[0] - half[0], center[1] - half[1]],
                                            [center[0] + half[0], center[1] - half[1]],
                                            [center[0] + half[0], center[1] + half[1]],
                                            [center[0] - half[0], center[1] + half[1]],
                                        ],
                                        true,
                                        16,
                                    ));
                                }
                            }
                        }
                    }
                    let primary_primitives = geometries.len();
                    let connections = if matches!(kind, Kind::Points) {
                        keypoints::connections(recording, &query, &path)
                    } else {
                        Vec::new()
                    };
                    for connection in &connections {
                        geometries.push(("path", connection.positions.clone(), false, 4));
                    }
                    entity.source_primitives = geometries.len();
                    let source_vertices: usize = geometries.iter().map(|entry| entry.3).sum();
                    let stride = entity
                        .source_primitives
                        .div_ceil(quota.max_primitives)
                        .max(source_vertices.div_ceil(quota.max_vertices))
                        .max(1);
                    let shared_label_position = if labels.len() == 1 {
                        let mut lo = [f32::INFINITY; 2];
                        let mut hi = [f32::NEG_INFINITY; 2];
                        for (shape, points, _, _) in &geometries {
                            let bounds = if *shape == "ellipse" {
                                vec![
                                    [points[0][0] - points[1][0], points[0][1] - points[1][1]],
                                    [points[0][0] + points[1][0], points[0][1] + points[1][1]],
                                ]
                            } else {
                                points.clone()
                            };
                            for p in bounds {
                                for axis in 0..2 {
                                    lo[axis] = lo[axis].min(p[axis]);
                                    hi[axis] = hi[axis].max(p[axis]);
                                }
                            }
                        }
                        Some([(lo[0] + hi[0]) * 0.5, (lo[1] + hi[1]) * 0.5])
                    } else {
                        None
                    };
                    let mut delivered_vertices = 0;
                    let mut delivered_labels = 0;
                    for (i, (primitive, mut positions, closed, mut cost)) in
                        geometries.into_iter().enumerate()
                    {
                        if primitive == "path"
                            && !closed
                            && cost > quota.max_vertices
                            && positions.len() > 2
                        {
                            let n = (quota.max_vertices / 4 + 1).max(2);
                            let last = positions.len() - 1;
                            positions = (0..n)
                                .map(|index| positions[index * last / (n - 1)])
                                .collect();
                            cost = (positions.len() - 1) * 4;
                        }
                        if i % stride != 0 || delivered_vertices + cost > quota.max_vertices {
                            continue;
                        }
                        ensure!(
                            positions.iter().flatten().all(|value| value.is_finite()),
                            "Nonfinite overlay coordinate"
                        );
                        let connection = i
                            .checked_sub(primary_primitives)
                            .and_then(|index| connections.get(index));
                        let radius = if connection.is_some() {
                            -1.5
                        } else {
                            pick(&radii, i).map_or(-1.5, |v| v.0.0)
                        };
                        ensure!(radius.is_finite(), "Nonfinite overlay radius");
                        let class = pick(&classes, i).map(|value| value.0.0);
                        let keypoint = pick(&point_keypoints, i).map(|v| v.0.0);
                        let info = class.or_else(|| keypoint.map(|_| 0)).and_then(|class| {
                            crate::annotations::info(context.as_ref(), class, keypoint)
                        });
                        let rgba = connection
                            .map(|edge| edge.rgba)
                            .or_else(|| {
                                pick(&colors, i)
                                    .map(|color| color.0.to_array())
                                    .or_else(|| {
                                        info.and_then(|info| info.color)
                                            .map(|color| color.to_array())
                                    })
                                    .or_else(|| class.map(crate::annotations::auto_color))
                            })
                            .unwrap_or(fallback);
                        let label = if connection.is_none()
                            && delivered_labels < quota.max_labels
                            && (labels.len() != 1 || delivered_labels == 0)
                            && show_labels
                                .first()
                                .map_or(labels.len() == 1 || primary_primitives < 30, |value| {
                                    value.0.0
                                }) {
                            pick(&labels, i)
                                .map(|text| {
                                    let (value, truncated) = bounded_label(text.0.as_str(), 4096);
                                    truncated_labels += usize::from(truncated);
                                    value
                                })
                                .or_else(|| {
                                    info.and_then(|info| info.label.as_ref()).map(|text| {
                                        let (value, truncated) = bounded_label(text.as_str(), 4096);
                                        truncated_labels += usize::from(truncated);
                                        value
                                    })
                                })
                        } else {
                            None
                        };
                        if let Some(label) = &label {
                            delivered_labels += 1;
                            debug_assert!(label.len() <= 4096);
                        }
                        entity.primitives.push(OverlayPrimitive {
                            kind: primitive,
                            positions,
                            rgba,
                            radius,
                            closed,
                            source_instance: connection
                                .map_or(i as u32, |edge| edge.source_instance),
                            label_position: label.as_ref().and(shared_label_position),
                            label,
                        });
                        delivered_vertices += cost;
                    }
                    if entity.primitives.len() < entity.source_primitives
                        || delivered_vertices < source_vertices
                    {
                        entity.reason = Some(format!(
                            "Overlay class/presentation quotas reduced whole source primitives/vertices: {}/{} primitives, {}/{} vertices",
                            entity.primitives.len(),
                            entity.source_primitives,
                            delivered_vertices,
                            source_vertices
                        ));
                    }
                    if matches!(kind, Kind::Points) {
                        entity
                            .primitives
                            .sort_by_key(|primitive| primitive.kind == "point");
                    }
                    Ok(())
                })();
                if let Err(error) = result {
                    entity.primitives.clear();
                    entity.reason = Some(error.to_string());
                }
                if truncated_labels > 0 && entity.reason.is_none() {
                    entity.reason = Some(format!(
                        "{truncated_labels} overlay labels truncated at4096UTF8bytes; geometry preserved"
                    ));
                }
                entities.push(entity);
            }
        }
        let mut text_bytes = 0;
        for entity in &mut entities {
            let mut reduced = 0;
            for primitive in &mut entity.primitives {
                if let Some(label) = primitive.label.take() {
                    let remaining = 65536usize.saturating_sub(text_bytes);
                    if remaining == 0 {
                        primitive.label_position = None;
                        reduced += 1;
                        continue;
                    }
                    let (label, truncated) = bounded_label(&label, remaining);
                    text_bytes += label.len();
                    reduced += usize::from(truncated);
                    primitive.label = Some(label);
                }
            }
            if reduced > 0 {
                let prior = entity.reason.take().unwrap_or_default();
                entity.reason=Some(format!("{prior} {reduced} overlay labels reduced by aggregate64KiBUTF8 budget; geometry preserved").trim().to_owned());
            }
        }
        Ok(entities)
    }
}

/// Transform-only overlay query. Shape/label/color component rows remain in the
/// retained scene at their own source time; this query never reads those buffers.
#[derive(Clone, Debug)]
pub struct OverlayPlacement {
    pub path: String,
    pub image_from_pixel: Option<[f64; 6]>,
    pub reason: Option<String>,
}
impl StoreHub {
    pub fn overlay_placements_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &BTreeSet<String>,
    ) -> Result<Vec<OverlayPlacement>> {
        ensure!(
            paths.len() <= 65536,
            "Overlay placement source bound exceeded"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown overlay placement recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown overlay placement timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        Ok(paths
            .iter()
            .map(|path| {
                let entity = EntityPath::from(path.as_str());
                let frame = crate::robotics::source_frame(&recording.db, &query, &entity);
                match crate::depth::image_affine(&forest, frame) {
                    Ok(affine) => OverlayPlacement {
                        path: path.clone(),
                        image_from_pixel: Some(affine.map(f64::from)),
                        reason: None,
                    },
                    Err(error) => OverlayPlacement {
                        path: path.clone(),
                        image_from_pixel: None,
                        reason: Some(error.to_string()),
                    },
                }
            })
            .collect())
    }
}
