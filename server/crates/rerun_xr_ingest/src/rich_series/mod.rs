//! Rich Scalars/Measurements panels. Uses indexed upstream range queries and
//! bootstrapped source style streams; immutable per-run SERS resources are shared.
pub mod reduce;
use crate::{StoreHub, panel_query as q};
use anyhow::{Context, Result, ensure};
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components as c};
use reduce::{Aggregation, Sample};
use rerun_xr_protocol::series::SeriesTile;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum PlotKind {
    Scalars,
    Measurements,
    Points,
}
#[derive(Clone, Debug)]
pub struct PlotSource {
    pub entity_idx: u32,
    pub path: String,
    pub kind: PlotKind,
}
#[derive(Clone, Debug, PartialEq, Serialize)]
pub struct Style {
    pub name: String,
    pub unit: String,
    pub rgba: [u8; 4],
    pub width: f32,
    pub visible: bool,
    pub marker: u8,
    pub marker_size: f32,
    pub interpolation: u8,
    pub aggregation: u8,
    pub points: bool,
}
#[derive(Clone, Debug, Serialize)]
pub struct Channel {
    pub series_idx: u32,
    pub entity_idx: u32,
    pub entity_path: String,
    pub column: u32,
    pub source_kind: PlotKind,
    pub style: Style,
    pub source_count: usize,
    pub delivered_count: usize,
}
pub struct RichSeries {
    pub tile: SeriesTile,
    pub channels: Vec<Channel>,
    pub diagnostics: Vec<String>,
}
/// IDs remain stable across reverse seeks/window changes/style changes. Different
/// columns/runs never overwrite source identity. Registry is session-owned/bounded.
#[derive(Clone, Default)]
pub struct SeriesRegistry {
    ids: BTreeMap<(u32, u32, String, String), u32>,
    next: u32,
}
impl SeriesRegistry {
    fn get(
        &mut self,
        source: u32,
        column: u32,
        kind: PlotKind,
        style: &Style,
        reserved: &BTreeSet<u32>,
    ) -> Result<u32> {
        let key = (
            source,
            column,
            format!("{kind:?}"),
            serde_json::to_string(style)?,
        );
        if let Some(id) = self.ids.get(&key) {
            return Ok(*id);
        }
        ensure!(
            self.ids.len() < 65_536,
            "Plot style registry exceeds session limit"
        );
        loop {
            let id = u32::MAX - self.next;
            self.next = self
                .next
                .checked_add(1)
                .context("Plot ID space exhausted")?;
            if !reserved.contains(&id) && !self.ids.values().any(|v| *v == id) {
                self.ids.insert(key, id);
                return Ok(id);
            }
        }
    }
}
impl StoreHub {
    pub fn rich_plot_sources(
        &self,
        store: &str,
        paths: &[(u32, String)],
    ) -> Result<Vec<PlotSource>> {
        let inventory = self.inventory();
        let source = inventory
            .as_array()
            .context("Invalid source inventory")?
            .iter()
            .find(|v| v["store_id"].as_str() == Some(store))
            .context("Unknown plot recording")?;
        let mut out = vec![];
        for (id, path) in paths {
            let Some(descriptors) = source["entities"][path].as_array() else {
                continue;
            };
            let has = |prefix: &str| {
                descriptors
                    .iter()
                    .filter_map(serde_json::Value::as_str)
                    .any(|s| s.starts_with(prefix))
            };
            if has("rerun.archetypes.Scalars:") {
                if has("rerun.archetypes.SeriesPoints:") {
                    out.push(PlotSource {
                        entity_idx: *id,
                        path: path.clone(),
                        kind: PlotKind::Points,
                    });
                }
                if has("rerun.archetypes.SeriesLines:") || !has("rerun.archetypes.SeriesPoints:") {
                    out.push(PlotSource {
                        entity_idx: *id,
                        path: path.clone(),
                        kind: PlotKind::Scalars,
                    });
                }
            }
            if has("rerun.archetypes.Measurements:") {
                out.push(PlotSource {
                    entity_idx: *id,
                    path: path.clone(),
                    kind: PlotKind::Measurements,
                });
            }
        }
        Ok(out)
    }
    pub fn rich_series_time_range(
        &self,
        store: &str,
        timeline: &str,
        sources: &[PlotSource],
    ) -> Result<Option<[i64; 2]>> {
        use re_chunk_store::{ChunkTrackingMode, RangeQuery};
        use re_log_types::AbsoluteTimeRange;
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|t| t.as_str() == timeline)
            .context("Unknown plot timeline")?;
        let query = RangeQuery::new(name, AbsoluteTimeRange::EVERYTHING);
        let engine = recording.db.storage_engine();
        let mut range: Option<[i64; 2]> = None;
        for source in sources {
            let component = if source.kind == PlotKind::Measurements {
                archetypes::Measurements::descriptor_values().component
            } else {
                archetypes::Scalars::descriptor_scalars().component
            };
            for chunk in engine
                .store()
                .range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &query,
                    &EntityPath::from(source.path.as_str()),
                    component,
                )
                .chunks
            {
                if let Some(times) = chunk.timelines().get(&name)
                    && let Some(bounds) = times
                        .time_range_per_component(chunk.components())
                        .get(&component)
                {
                    let lo = bounds.min().as_i64();
                    let hi = bounds.max().as_i64();
                    range = Some(range.map_or([lo, hi], |r| [r[0].min(lo), r[1].max(hi)]));
                }
            }
        }
        Ok(range)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn rich_series_window(
        &self,
        store: &str,
        timeline: &str,
        sources: &[PlotSource],
        window: [i64; 2],
        pixels: u32,
        view_id: u32,
        registry: &mut SeriesRegistry,
    ) -> Result<RichSeries> {
        ensure!(
            window[0] <= window[1] && (1..=4096).contains(&pixels) && sources.len() <= 64,
            "Invalid rich plot allocation"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|t| t.as_str() == timeline)
            .context("Unknown plot timeline")?;
        let db = &recording.db;
        let reserved = sources.iter().map(|s| s.entity_idx).collect();
        let mut registry_next = registry.clone();
        let mut channels = vec![];
        let mut series = vec![];
        let mut diagnostics = vec![];
        let mut total_cells = 0usize;
        let mut total_columns = 0usize;
        for source in sources {
            let path = EntityPath::from(source.path.as_str());
            let measured = source.kind == PlotKind::Measurements;
            let prefix = if measured {
                "Measurements"
            } else if source.kind == PlotKind::Points {
                "SeriesPoints"
            } else {
                "SeriesLines"
            };
            let values = if measured {
                archetypes::Measurements::descriptor_values().component
            } else {
                archetypes::Scalars::descriptor_scalars().component
            };
            let mut data = q::rows::<c::Scalar>(db, name, &path, values, window, false)?;
            if data.keys().any(|index| index.0 == i64::MIN) {
                diagnostics.push(format!(
                    "{}: statically logged plot values have no temporal dimension",
                    source.path
                ));
                data.retain(|index, _| index.0 != i64::MIN);
            }
            let columns = data.values().find(|v| !v.is_empty()).map_or(0, Vec::len);
            total_columns += columns;
            ensure!(
                columns <= 64 && total_columns <= 64,
                "Plot exceeds64 authored channels"
            );
            if columns == 0 {
                continue;
            }
            total_cells = total_cells
                .checked_add(data.values().map(Vec::len).sum::<usize>())
                .context("Plot source size overflow")?;
            ensure!(
                total_cells <= 1_000_000,
                "Visible plot window exceeds one million scalar cells"
            );
            if data.values().any(|v| !v.is_empty() && v.len() != columns) {
                diagnostics.push(format!(
                    "{}: scalar column count varies; missing columns break traces",
                    source.path
                ));
            }
            let clear = q::clears(db, name, &path, window)?;
            let colors = q::rows::<c::Color>(
                db,
                name,
                &path,
                q::component(prefix, "colors"),
                window,
                true,
            )?;
            let widths = q::rows::<c::StrokeWidth>(
                db,
                name,
                &path,
                q::component(prefix, "widths"),
                window,
                true,
            )?;
            let names =
                q::rows::<c::Name>(db, name, &path, q::component(prefix, "names"), window, true)?;
            let visible = q::rows::<c::Visible>(
                db,
                name,
                &path,
                q::component(prefix, "visible_series"),
                window,
                true,
            )?;
            let units =
                q::rows::<c::Unit>(db, name, &path, q::component(prefix, "units"), window, true)?;
            let interpolation = q::rows::<c::InterpolationMode>(
                db,
                name,
                &path,
                q::component(prefix, "interpolation_mode"),
                window,
                true,
            )?;
            let aggregation = q::rows::<c::AggregationPolicy>(
                db,
                name,
                &path,
                q::component(prefix, "aggregation_policy"),
                window,
                true,
            )?;
            let markers = q::rows::<c::MarkerShape>(
                db,
                name,
                &path,
                q::component(prefix, "markers"),
                window,
                true,
            )?;
            let sizes = q::rows::<c::MarkerSize>(
                db,
                name,
                &path,
                q::component(prefix, "marker_sizes"),
                window,
                true,
            )?;
            // Variance is data, not styling. No bootstrap from outside the queried
            // interval; range zip within it matches pinned collect_variances.
            let variances = if measured {
                q::rows::<c::Variance>(
                    db,
                    name,
                    &path,
                    archetypes::Measurements::descriptor_variances().component,
                    window,
                    false,
                )?
            } else {
                BTreeMap::new()
            };
            for column in 0..columns {
                let mut runs: Vec<(Style, Vec<Sample>)> = vec![];
                let mut last_index = None;
                for (&index, row) in &data {
                    let mut style = Style {
                        name: q::value_after_clears(&names, index, column, &clear)
                            .map(|v| v.0.as_str().to_owned())
                            .unwrap_or_else(|| {
                                if columns == 1 {
                                    source.path.clone()
                                } else {
                                    format!("{}[{column}]", source.path)
                                }
                            }),
                        unit: q::value_after_clears(&units, index, column, &clear)
                            .map(|v| v.0.as_str().to_owned())
                            .unwrap_or_default(),
                        rgba: q::value_after_clears(&colors, index, column, &clear)
                            .map(|v| v.0.to_array())
                            .unwrap_or_else(|| crate::annotations::entity_color(&path)),
                        width: q::value_after_clears(&widths, index, column, &clear)
                            .map_or(1., |v| v.0.0),
                        visible: q::value_after_clears(&visible, index, column, &clear)
                            .is_none_or(|v| bool::from(v.0)),
                        marker: q::value_after_clears(&markers, index, column, &clear)
                            .map_or(1, |v| *v as u8),
                        marker_size: q::value_after_clears(&sizes, index, column, &clear)
                            .map_or(3., |v| v.0.0),
                        interpolation: q::value_after_clears(&interpolation, index, 0, &clear)
                            .map_or(1, |v| *v as u8),
                        aggregation: q::value_after_clears(&aggregation, index, 0, &clear).map_or(
                            if source.kind == PlotKind::Points {
                                1
                            } else {
                                6
                            },
                            |v| *v as u8,
                        ),
                        points: source.kind == PlotKind::Points,
                    };
                    ensure!(
                        style.name.len() <= 4096
                            && style.unit.len() <= 256
                            && style.width.is_finite()
                            && style.width >= 0.
                            && style.marker_size.is_finite()
                            && style.marker_size >= 0.
                            && (1..=10).contains(&style.marker)
                            && (1..=4).contains(&style.interpolation),
                        "Invalid source plot style"
                    );
                    let policy = Aggregation::try_from(style.aggregation)?;
                    if style.points {
                        style.aggregation = Aggregation::Off as u8;
                    }
                    let changed = runs.last().is_none_or(|(previous, _)| previous != &style);
                    let crossed_clear = clear
                        .iter()
                        .any(|&c| c <= index && last_index.is_some_and(|last| c > last));
                    let variance =
                        q::value_after_clears(&variances, index, column, &clear).map(|v| v.0.0);
                    if variance.is_some_and(|v| !v.is_finite() || v < 0.) {
                        diagnostics.push(format!(
                            "{}[{column}]: invalid variance at{}; uncertainty omitted",
                            source.path, index.0
                        ));
                    }
                    let value = row.get(column).map_or(f64::NAN, |v| v.0.0);
                    let sample = Sample {
                        time: index.0,
                        value,
                        variance,
                        break_before: changed || crossed_clear,
                    };
                    if changed {
                        ensure!(
                            runs.len() < 1024,
                            "Too many plot style changes in visible window"
                        );
                        runs.push((style, vec![]));
                    }
                    runs.last_mut().unwrap().1.push(sample);
                    last_index = Some(index);
                    let _ = policy;
                }
                // Reusing a style after a different run must not join across it.
                let mut merged: BTreeMap<u32, (Style, Vec<Sample>)> = BTreeMap::new();
                for (style, samples) in runs {
                    let id = registry_next.get(
                        source.entity_idx,
                        column as u32,
                        source.kind,
                        &style,
                        &reserved,
                    )?;
                    let entry = merged.entry(id).or_insert_with(|| (style, vec![]));
                    entry.1.extend(samples);
                }
                for (id, (style, samples)) in merged {
                    let tile = reduce::reduce(
                        id,
                        &samples,
                        window,
                        pixels,
                        Aggregation::try_from(style.aggregation)?,
                    )?;
                    channels.push(Channel {
                        series_idx: id,
                        entity_idx: source.entity_idx,
                        entity_path: source.path.clone(),
                        column: column as u32,
                        source_kind: source.kind,
                        source_count: samples.len(),
                        delivered_count: tile.times.len(),
                        style,
                    });
                    series.push(tile);
                }
            }
        }
        ensure!(
            series.len() <= 1024 && diagnostics.len() <= 4096,
            "Plot metadata limit exceeded"
        );
        ensure!(
            series.iter().map(|s| s.times.len()).sum::<usize>() <= 65_536,
            "Plot output exceeds65536samples; narrow visible window"
        );
        let tile = SeriesTile { view_id, series };
        tile.encode()?;
        *registry = registry_next;
        Ok(RichSeries {
            tile,
            channels,
            diagnostics,
        })
    }
}
