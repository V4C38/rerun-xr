//! EPSG:4326 source coordinates stay f64; geometry never passes through world-space f32.
//! Only rendering clamps latitude to Web Mercator's domain. Original values remain inspectable.
use crate::{StoreHub, sampling::SamplingQuery};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{Archetype as _, archetypes as a, components as c};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
pub const MAX_FEATURES: usize = 8192;
pub const MAX_VERTICES: usize = 32768;
pub const MAX_HISTORY_ROWS: usize = 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
pub struct Feature {
    pub entity_idx: u32,
    pub instance: u32,
    pub kind: String,
    /// North/east-positive degrees, exactly as recorded, NOT lon/lat GeoJSON order.
    pub latlon: Vec<[f64; 2]>,
    pub rgba: [u8; 4],
    /// Positive metres; negative UI pixels (the SDK's Radius encoding).
    pub radius: f32,
    pub sample_time: Option<i64>,
    pub source_row_id: String,
    #[serde(skip)]
    pub query_time: i64,
}
#[derive(Clone, Debug, Default, Serialize, Deserialize)]
pub struct Features {
    pub features: Vec<Feature>,
    pub sample_times: BTreeMap<u32, Option<i64>>,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub mercator_clamped: usize,
    pub longitude_wrapped: usize,
}
#[derive(Clone, Debug)]
pub struct Member {
    pub entity_idx: u32,
    pub path: String,
    pub window: Option<[i64; 2]>,
}
fn at<T: Copy>(values: &[T], index: usize) -> Option<T> {
    values
        .get(index.min(values.len().saturating_sub(1)))
        .copied()
}
impl StoreHub {
    pub fn geo_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
        paths: &[(u32, String)],
    ) -> Result<Features> {
        self.geo_window_at(
            store,
            timeline,
            cursor,
            cap,
            &paths
                .iter()
                .map(|(entity_idx, path)| Member {
                    entity_idx: *entity_idx,
                    path: path.clone(),
                    window: None,
                })
                .collect::<Vec<_>>(),
        )
    }
    /// Caller supplies exact visible view membership. No hidden-view source query occurs.
    /// Oversized feature/history sets fail before publication, preserving the complete old scene.
    pub fn geo_window_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
        paths: &[Member],
    ) -> Result<Features> {
        ensure!(
            (1..=5).contains(&cap) && paths.len() <= 4096,
            "Geo query exceeds bounded rate/membership"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown geo recording")?;
        let (name, kind) = recording
            .query_timelines()
            .into_iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown geo timeline")?;
        let mut output = Features::default();
        let mut vertices = 0usize;
        let mut seen = BTreeSet::new();
        for member in paths {
            ensure!(
                seen.insert(member.entity_idx),
                "Duplicate geo source entity ID"
            );
            let path = EntityPath::from(member.path.as_str());
            for is_points in [true, false] {
                let descriptors = if is_points {
                    a::GeoPoints::all_components()
                } else {
                    a::GeoLineStrings::all_components()
                };
                let primary = if is_points {
                    a::GeoPoints::descriptor_positions().component
                } else {
                    a::GeoLineStrings::descriptor_line_strings().component
                };
                let mut drivers = descriptors
                    .iter()
                    .map(|d| (path.clone(), d.component))
                    .collect::<Vec<_>>();
                if is_points {
                    let mut parent = Some(path.clone());
                    while let Some(current) = parent {
                        drivers.push((
                            current.clone(),
                            a::AnnotationContext::descriptor_context().component,
                        ));
                        parent = current.parent();
                    }
                }
                let request = SamplingQuery {
                    rate_class: "geo",
                    timeline: name,
                    cursor,
                    cap,
                    temporal: kind.typ().is_temporal(),
                };
                let Some(current) = crate::image_sampling::sample_driven(
                    recording, &request, &path, primary, &drivers,
                )?
                else {
                    continue;
                };
                output.source_hz = output.source_hz.max(current.source_hz);
                output.delivered_hz = output.delivered_hz.max(current.delivered_hz);
                output
                    .sample_times
                    .insert(member.entity_idx, Some(current.time));
                let mut samples = BTreeSet::from([current.time]);
                if let Some([lo, hi]) = member.window {
                    ensure!(lo <= hi, "Reversed geo visible window");
                    samples.clear();
                    let times =
                        recording.component_times_union(name, &[(path.clone(), primary)])?;
                    // Current Clear lifetime gates history just as it gates latest-at delivery.
                    let clear = latest_clear(recording, name, cursor, &path);
                    let first = clear.map_or(lo, |clear| clear.max(lo));
                    let mut examined = 0;
                    for &time in times.range(first.min(hi)..=hi) {
                        if time < first {
                            continue;
                        }
                        examined += 1;
                        ensure!(
                            examined <= 65536,
                            "Geo history source clock scan exceeds65536 rows; narrow visible window"
                        );
                        let historic = SamplingQuery {
                            cursor: time,
                            ..request
                        };
                        if let Some(sample) = crate::image_sampling::sample_driven(
                            recording, &historic, &path, primary, &drivers,
                        )? {
                            samples.insert(sample.time);
                        }
                        ensure!(
                            samples.len() <= MAX_HISTORY_ROWS,
                            "Geo visible history exceeds1024 sampled rows"
                        );
                    }
                    // Static source rows are timeless and appear once, independent of the window.
                    if times.is_empty() {
                        samples.insert(current.time);
                    }
                }
                let mut source_rows = BTreeSet::new();
                for sample_time in samples {
                    let query = LatestAtQuery::new(name, sample_time);
                    let latest = recording.db.latest_at(
                        &query,
                        &path,
                        descriptors.iter().map(|d| d.component),
                    );
                    let Some((source_time, row_id)) = latest
                        .get(primary)
                        .and_then(|chunk| chunk.index(Some(&name)))
                    else {
                        continue;
                    };
                    if !source_rows.insert(row_id) {
                        continue;
                    }
                    let original_time = (source_time != re_log_types::TimeInt::STATIC)
                        .then_some(source_time.as_i64());
                    if member.window.is_some_and(|[lo, hi]| {
                        original_time.is_some_and(|time| time < lo || time > hi)
                    }) {
                        continue;
                    }
                    let color_component = if is_points {
                        a::GeoPoints::descriptor_colors().component
                    } else {
                        a::GeoLineStrings::descriptor_colors().component
                    };
                    let radius_component = if is_points {
                        a::GeoPoints::descriptor_radii().component
                    } else {
                        a::GeoLineStrings::descriptor_radii().component
                    };
                    let colors = latest
                        .component_batch::<c::Color>(color_component)
                        .unwrap_or_default();
                    let radii = latest
                        .component_batch::<c::Radius>(radius_component)
                        .unwrap_or_default();
                    ensure!(
                        colors.len() <= MAX_FEATURES && radii.len() <= MAX_FEATURES,
                        "Geo styles exceed8192 values"
                    );
                    let classes = if is_points {
                        latest
                            .component_batch::<c::ClassId>(
                                a::GeoPoints::descriptor_class_ids().component,
                            )
                            .unwrap_or_default()
                    } else {
                        Vec::new()
                    };
                    ensure!(
                        classes.len() <= MAX_FEATURES,
                        "Geo classes exceed8192 values"
                    );
                    let annotations = if is_points {
                        crate::annotations::inherited(&recording.db, &query, &path)
                    } else {
                        None
                    };
                    let raw = latest.component_batch_raw(primary);
                    let count = raw.as_ref().map_or(0, |a| a.len());
                    ensure!(
                        count <= MAX_FEATURES - output.features.len(),
                        "Geo feature admission exceeds8192; narrow visible sources/window"
                    );
                    let positions = if is_points {
                        latest
                            .component_batch::<c::LatLon>(primary)
                            .unwrap_or_default()
                            .into_iter()
                            .map(|p| vec![p.0.0])
                            .collect::<Vec<_>>()
                    } else {
                        // Admit raw nested values before converting to owned coordinate vectors.
                        ensure!(
                            raw.as_ref()
                                .is_none_or(|v| v.get_array_memory_size() <= 8 * 1024 * 1024),
                            "Geo source row exceeds8MiB"
                        );
                        latest
                            .component_batch::<c::GeoLineString>(primary)
                            .unwrap_or_default()
                            .into_iter()
                            .map(|line| line.0.into_iter().map(|p| p.0).collect())
                            .collect::<Vec<_>>()
                    };
                    for (instance, latlon) in positions.into_iter().enumerate() {
                        ensure!(
                            latlon.len() <= MAX_VERTICES - vertices,
                            "Geo vertex admission exceeds32768; narrow visible sources/window"
                        );
                        ensure!(
                            is_points || latlon.len() >= 2,
                            "Geo line requires at least two source vertices"
                        );
                        for &[lat, lon] in &latlon {
                            ensure!(
                                lat.is_finite() && lon.is_finite() && (-90.0..=90.0).contains(&lat),
                                "Invalid EPSG:4326 source coordinate"
                            );
                            output.mercator_clamped += usize::from(lat.abs() > 85.0511287798066);
                            output.longitude_wrapped +=
                                usize::from(!(-180.0..=180.0).contains(&lon));
                        }
                        vertices += latlon.len();
                        let radius = at(&radii, instance).unwrap_or_default().0.0;
                        ensure!(radius.is_finite(), "Nonfinite geo radius");
                        let annotation = at(&classes, instance).and_then(|class| {
                            crate::annotations::info(annotations.as_ref(), class.0.0, None)
                        });
                        let rgba = at(&colors, instance)
                            .map(|c| c.to_array())
                            .or_else(|| {
                                annotation
                                    .and_then(|a| a.color.as_ref())
                                    .map(|c| c.to_array())
                            })
                            .unwrap_or_else(|| crate::annotations::entity_color(&path));
                        output.features.push(Feature {
                            entity_idx: member.entity_idx,
                            instance: instance.try_into()?,
                            kind: if is_points { "points" } else { "line" }.into(),
                            latlon,
                            rgba,
                            radius,
                            sample_time: original_time,
                            source_row_id: row_id.to_string(),
                            query_time: sample_time,
                        });
                    }
                }
            }
        }
        Ok(output)
    }
}
fn latest_clear(
    recording: &crate::Recording,
    name: re_log_types::TimelineName,
    time: i64,
    path: &EntityPath,
) -> Option<i64> {
    let component = a::Clear::descriptor_is_recursive().component;
    let query = LatestAtQuery::new(name, time);
    let mut current = Some(path.clone());
    let mut result = None;
    while let Some(parent) = current {
        let latest = recording.db.latest_at(&query, &parent, [component]);
        let recursive = latest
            .component_batch::<re_types_core::components::ClearIsRecursive>(component)
            .and_then(|v| v.first().map(|v| v.0.0))
            .unwrap_or(false);
        if (&parent == path || recursive)
            && let Some((t, _)) = latest
                .get(component)
                .and_then(|chunk| chunk.index(Some(&name)))
            && t != re_log_types::TimeInt::STATIC
        {
            result = Some(result.map_or(t.as_i64(), |old: i64| old.max(t.as_i64())));
        }
        current = parent.parent();
    }
    result
}
#[cfg(test)]
mod tests;
