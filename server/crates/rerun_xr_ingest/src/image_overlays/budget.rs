use super::{ImageOverlayRequest, Kind, OverlayKey};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::TimeInt;
use re_sdk_types::components as c;
use std::collections::BTreeMap;
#[derive(Clone, Copy, Debug, Default)]
pub struct OverlayQuota {
    pub max_primitives: usize,
    pub max_vertices: usize,
    pub max_labels: usize,
}
#[derive(Clone, Debug)]
pub struct ImageOverlayCandidate {
    pub path: String,
    pub source_kind: &'static str,
    pub camera_path: Option<String>,
    pub source_primitives: usize,
    pub requested_vertices: usize,
    pub minimum_vertices: usize,
    pub requested_labels: usize,
    pub static_data: bool,
}
impl ImageOverlayCandidate {
    pub fn key(&self) -> OverlayKey {
        (self.path.clone(), self.source_kind)
    }
}
fn allocate(
    candidates: &[ImageOverlayCandidate],
    budget: usize,
    vertices: bool,
) -> Result<BTreeMap<OverlayKey, usize>> {
    let minimum = |candidate: &ImageOverlayCandidate| {
        if vertices {
            candidate.minimum_vertices
        } else {
            usize::from(candidate.source_primitives > 0)
        }
    };
    let requested = |candidate: &ImageOverlayCandidate| {
        if vertices {
            candidate.requested_vertices
        } else {
            candidate.source_primitives
        }
    };
    let presence = candidates.iter().try_fold(0usize, |sum, candidate| {
        sum.checked_add(minimum(candidate))
            .context("Overlay presence budget overflow")
    })?;
    ensure!(
        presence <= budget,
        "Overlay budget cannot preserve all visible source shapes ({presence} required, {budget} available)"
    );
    let mut quotas: BTreeMap<_, _> = candidates
        .iter()
        .map(|candidate| (candidate.key(), minimum(candidate)))
        .collect();
    let mut remaining = budget - presence;
    for static_data in [true, false] {
        loop {
            let active: Vec<_> = candidates
                .iter()
                .filter(|candidate| {
                    candidate.static_data == static_data
                        && quotas[&candidate.key()] < requested(candidate)
                })
                .collect();
            if active.is_empty() || remaining == 0 {
                break;
            }
            let share = (remaining / active.len()).max(1);
            for candidate in active {
                let key = candidate.key();
                let allowance = share
                    .min(remaining)
                    .min(requested(candidate) - quotas[&key]);
                *quotas.get_mut(&key).unwrap() += allowance;
                remaining -= allowance;
                if remaining == 0 {
                    break;
                }
            }
        }
    }
    Ok(quotas)
}
pub fn allocate_overlay_budget(
    candidates: &[ImageOverlayCandidate],
    max_primitives: usize,
    max_vertices: usize,
    max_labels: usize,
) -> Result<BTreeMap<OverlayKey, OverlayQuota>> {
    ensure!(
        max_primitives <= 20000 && max_vertices <= 60000 && max_labels <= 200,
        "Overlay aggregate budget exceeds negotiated client limits"
    );
    let primitives = allocate(candidates, max_primitives, false)?;
    let vertices = allocate(candidates, max_vertices, true)?;
    let mut label_quotas: BTreeMap<_, usize> = candidates
        .iter()
        .map(|candidate| (candidate.key(), 0))
        .collect();
    let mut labels_remaining = max_labels;
    for static_data in [true, false] {
        loop {
            let active: Vec<_> = candidates
                .iter()
                .filter(|candidate| {
                    candidate.static_data == static_data
                        && label_quotas[&candidate.key()]
                            < candidate.requested_labels.min(primitives[&candidate.key()])
                })
                .collect();
            if active.is_empty() || labels_remaining == 0 {
                break;
            }
            let share = (labels_remaining / active.len()).max(1);
            for candidate in active {
                let key = candidate.key();
                let n = share
                    .min(labels_remaining)
                    .min(candidate.requested_labels.min(primitives[&key]) - label_quotas[&key]);
                *label_quotas.get_mut(&key).unwrap() += n;
                labels_remaining -= n;
            }
        }
    }
    let mut out = BTreeMap::new();
    let mut order: Vec<_> = candidates.iter().collect();
    order.sort_by_key(|candidate| {
        (
            !candidate.static_data,
            candidate.path.clone(),
            candidate.source_kind,
        )
    });
    for candidate in order {
        let key = candidate.key();
        let labels = label_quotas[&key];
        out.insert(
            key.clone(),
            OverlayQuota {
                max_primitives: primitives[&key],
                max_vertices: vertices[&key],
                max_labels: labels,
            },
        );
    }
    Ok(out)
}
/// Visible presentation copies consume geometry/labels independently even
/// when their source membership and immutable image pixels are shared.
pub fn allocate_overlay_budget_for_presentations(
    candidates: &[ImageOverlayCandidate],
    max_primitives: usize,
    max_vertices: usize,
    max_labels: usize,
    copies: &BTreeMap<OverlayKey, usize>,
) -> Result<BTreeMap<OverlayKey, OverlayQuota>> {
    ensure!(
        max_primitives <= 20000 && max_vertices <= 60000 && max_labels <= 200,
        "Overlay aggregate budget exceeds negotiated client limits"
    );
    ensure!(
        copies.len() == candidates.len()
            && candidates
                .iter()
                .all(|candidate| copies.get(&candidate.key()).is_some_and(|n| *n >= 1)),
        "Overlay presentation copies must name every admitted source"
    );
    let primitives = allocate_weighted(
        candidates,
        copies,
        max_primitives,
        |c| usize::from(c.source_primitives > 0),
        |c| c.source_primitives,
    )?;
    let vertices = allocate_weighted(
        candidates,
        copies,
        max_vertices,
        |c| c.minimum_vertices,
        |c| c.requested_vertices,
    )?;
    let labels = allocate_weighted(
        candidates,
        copies,
        max_labels,
        |_| 0,
        |c| c.requested_labels.min(primitives[&c.key()]),
    )?;
    Ok(candidates
        .iter()
        .map(|candidate| {
            let key = candidate.key();
            let quota = OverlayQuota {
                max_primitives: primitives[&key],
                max_vertices: vertices[&key],
                max_labels: labels[&key],
            };
            (key, quota)
        })
        .collect())
}
fn allocate_weighted(
    candidates: &[ImageOverlayCandidate],
    copies: &BTreeMap<OverlayKey, usize>,
    budget: usize,
    minimum: impl Fn(&ImageOverlayCandidate) -> usize,
    requested: impl Fn(&ImageOverlayCandidate) -> usize,
) -> Result<BTreeMap<OverlayKey, usize>> {
    let presence = candidates.iter().try_fold(0usize, |sum, candidate| {
        minimum(candidate)
            .checked_mul(copies[&candidate.key()])
            .and_then(|n| sum.checked_add(n))
            .context("Overlay presentation budget overflow")
    })?;
    ensure!(
        presence <= budget,
        "Overlay budget cannot preserve every visible source in all canvas copies ({presence} required, {budget} available)"
    );
    let mut out: BTreeMap<_, _> = candidates
        .iter()
        .map(|candidate| (candidate.key(), minimum(candidate)))
        .collect();
    let mut remaining = budget - presence;
    for static_data in [true, false] {
        loop {
            let active: Vec<_> = candidates
                .iter()
                .filter(|candidate| {
                    candidate.static_data == static_data
                        && out[&candidate.key()] < requested(candidate)
                        && copies[&candidate.key()] <= remaining
                })
                .collect();
            if active.is_empty() {
                break;
            }
            let total = active.iter().try_fold(0usize, |sum, c| {
                sum.checked_add(copies[&c.key()])
                    .context("Overlay copy count overflow")
            })?;
            let share = (remaining / total).max(1);
            for candidate in active {
                let key = candidate.key();
                let weight = copies[&key];
                let amount = share
                    .min(requested(candidate) - out[&key])
                    .min(remaining / weight);
                *out.get_mut(&key).unwrap() += amount;
                remaining -= amount * weight;
            }
        }
    }
    Ok(out)
}
impl StoreHub {
    pub fn image_overlay_candidates_at(
        &mut self,
        request: &ImageOverlayRequest<'_>,
    ) -> Result<Vec<ImageOverlayCandidate>> {
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == request.store)
            .context("Unknown recording")?;
        let timelines = recording.db.timelines();
        let (&name, _) = timelines
            .iter()
            .find(|(name, _)| name.as_str() == request.timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, request.time);
        let mut candidates = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if request
                .visible_paths
                .is_some_and(|paths| !paths.contains(&path.to_string()))
            {
                continue;
            }
            let forest = re_tf::TransformForest::new(&recording.db, &recording.transforms, &query);
            let frame = crate::robotics::source_frame(&recording.db, &query, path);
            let camera_path = crate::depth::typed_camera_path(recording, &query, &forest, frame)
                .map(|path| path.to_string());
            for kind in [
                Kind::Points,
                Kind::Boxes,
                Kind::Lines,
                Kind::Arrows,
                Kind::Ellipses,
            ] {
                let fields = kind.fields();
                let latest = recording.db.latest_at(&query, path, [fields[0]]);
                let Some(array) = latest
                    .component_batch_raw(fields[0])
                    .filter(|array| !array.is_empty())
                else {
                    continue;
                };
                let (source_primitives, requested_vertices) = if matches!(kind, Kind::Lines) {
                    let strips = latest
                        .component_batch::<c::LineStrip2D>(fields[0])
                        .unwrap_or_default();
                    (
                        strips.iter().filter(|strip| strip.0.len() >= 2).count(),
                        strips
                            .iter()
                            .map(|strip| strip.0.len().saturating_sub(1).saturating_mul(4))
                            .sum(),
                    )
                } else {
                    (array.len(), array.len().saturating_mul(kind.minimum()))
                };
                if source_primitives == 0 {
                    continue;
                }
                if source_primitives == 0 {
                    continue;
                }
                let edge_count = if matches!(kind, Kind::Points) {
                    super::keypoints::connections(recording, &query, path).len()
                } else {
                    0
                };
                let requested_vertices = requested_vertices + edge_count * 4;
                let primary_primitives = source_primitives;
                let source_primitives = source_primitives + edge_count;
                let mut drivers: Vec<_> = kind
                    .drivers()
                    .iter()
                    .map(|field| (path.clone(), field.component))
                    .collect();
                crate::image_sampling::annotation_drivers(
                    recording,
                    &query,
                    name,
                    path,
                    &mut drivers,
                );
                let static_data = !drivers.iter().any(|(driver, component)| {
                    if recording
                        .db
                        .latest_at(&query, driver, [*component])
                        .get(*component)
                        .and_then(|chunk| chunk.index(Some(&name)))
                        .is_some_and(|(time, _)| time == TimeInt::STATIC)
                    {
                        return false;
                    }
                    recording
                        .db
                        .storage_engine()
                        .store()
                        .physical_chunks()
                        .filter(|chunk| chunk.entity_path() == driver)
                        .any(|chunk| {
                            chunk
                                .iter_component_indices(name, *component)
                                .any(|(time, _)| time != TimeInt::STATIC)
                        })
                });
                let metadata =
                    recording
                        .db
                        .latest_at(&query, path, [fields[3], fields[5], fields[6]]);
                let labels = metadata
                    .component_batch::<c::Text>(fields[5])
                    .unwrap_or_default();
                let classes = metadata
                    .component_batch::<c::ClassId>(fields[3])
                    .unwrap_or_default();
                let show = metadata
                    .component_batch::<c::ShowLabels>(fields[6])
                    .unwrap_or_default();
                let point_keypoints = if matches!(kind, Kind::Points) {
                    let component =
                        re_sdk_types::archetypes::Points2D::descriptor_keypoint_ids().component;
                    !recording
                        .db
                        .latest_at(&query, path, [component])
                        .component_batch::<c::KeypointId>(component)
                        .unwrap_or_default()
                        .is_empty()
                } else {
                    false
                };
                let requested_labels = if show.first().is_some_and(|v| !v.0.0)
                    || (show.is_empty() && labels.len() != 1 && primary_primitives >= 30)
                {
                    0
                } else if labels.len() == 1 {
                    1
                } else if !labels.is_empty() || !classes.is_empty() || point_keypoints {
                    primary_primitives
                } else {
                    0
                };
                candidates.push(ImageOverlayCandidate {
                    path: path.to_string(),
                    source_kind: kind.name(),
                    camera_path: camera_path.clone(),
                    source_primitives,
                    requested_vertices,
                    minimum_vertices: kind.minimum(),
                    requested_labels,
                    static_data,
                });
            }
        }
        Ok(candidates)
    }
}
