//! Whole windowed categorical/scalar panels: membership, admission, and controls are transactional.
mod mappings;
use super::*;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Default)]
pub struct State {
    pub states_enabled: bool,
    pub mappings_enabled: bool,
    pub working_arena: Option<rerun_xr_ingest::live::owner::ApplicationArena>,
    pub bars_enabled: bool,
    pub controls: BTreeMap<u32, (String, Controls)>,
    pending_view: Option<u32>,
}
#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Controls {
    pub window: Option<[i64; 2]>,
    #[serde(default)]
    pub lane_offset: u32,
    pub x_range: Option<[f64; 2]>,
    pub y_range: Option<[f64; 2]>,
    pub legend: Option<bool>,
    #[serde(default)]
    pub fit: bool,
}
#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub view_id: u32,
    pub epoch: String,
    pub controls: Controls,
}
impl State {
    pub fn clear_controls(&mut self) {
        self.controls.clear();
        self.pending_view = None;
    }
}
impl Controls {
    fn validate(&self) -> Result<()> {
        if let Some(w) = self.window {
            ensure!(w[0] < w[1], "State window must be ascending");
        }
        ensure!(self.lane_offset <= 8192, "State lane offset exceeds bound");
        for range in [self.x_range, self.y_range].into_iter().flatten() {
            ensure!(
                range.iter().all(|v| v.is_finite())
                    && range[0] < range[1]
                    && (range[1] - range[0]).is_finite(),
                "Bar range must be finite ascending"
            );
        }
        Ok(())
    }
}
type ViewMembers = (String, Vec<(u32, String)>, Value);
type BarPresentation = (Option<[f64; 2]>, Option<[f64; 2]>, bool, u8);
pub type StatePageRequirement = (String, Option<String>, [i64; 2]);
fn members(client: &ClientSession, id: u32) -> Result<ViewMembers> {
    let layout = client.layout.as_ref().context("No categorical layout")?;
    let views = layout
        .data_views
        .iter()
        .filter(|v| v.view_id == id && ["StateTimeline", "BarChart"].contains(&v.class.as_str()))
        .collect::<Vec<_>>();
    let first = views.first().context("Unknown categorical view")?;
    let paths = views
        .iter()
        .filter_map(|v| client.entities.get(&v.path).map(|id| (*id, v.path.clone())))
        .collect::<Vec<_>>();
    ensure!(
        !paths.is_empty() && paths.len() <= 16,
        "Categorical source membership bound"
    );
    Ok((first.class.clone(), paths, first.settings.clone()))
}
fn state_bindings(
    client: &ClientSession,
    view: u32,
    paths: &[(u32, String)],
) -> Result<Vec<(u32, String, Option<String>)>> {
    let layout = client.layout.as_ref().context("No state layout")?;
    paths
        .iter()
        .map(|(id, path)| {
            let settings = &layout
                .data_views
                .iter()
                .find(|v| v.view_id == view && v.path == *path)
                .context("Missing state source settings")?
                .settings;
            ensure!(
                settings["$state_binding_error"].is_null(),
                "{}",
                settings["$state_binding_error"]
                    .as_str()
                    .unwrap_or("Invalid state binding")
            );
            Ok((
                *id,
                path.clone(),
                settings["$state_component"].as_str().map(str::to_owned),
            ))
        })
        .collect()
}
fn epoch(
    client: &ClientSession,
    id: u32,
    class: &str,
    paths: &[(u32, String)],
    settings: &Value,
) -> Result<String> {
    use std::hash::{Hash, Hasher};
    let mut h = std::collections::hash_map::DefaultHasher::new();
    serde_json::to_vec(&(
        client.store.as_deref(),
        &client.timeline,
        id,
        class,
        paths,
        settings,
    ))?
    .hash(&mut h);
    Ok(format!("categories_{:016x}", h.finish()))
}
fn enabled(client: &ClientSession, class: &str) -> bool {
    if class == "StateTimeline" {
        client.categories.states_enabled
    } else {
        client.categories.bars_enabled
    }
}
impl ClientSession {
    pub fn categorical_request(&mut self, request: Request) -> Result<Vec<Value>> {
        ensure!(
            self.visible && self.subscribed.contains(&request.view_id),
            "Categorical view is hidden"
        );
        let (class, paths, settings) = members(self, request.view_id)?;
        ensure!(enabled(self, &class), "Categorical provider not negotiated");
        let expected = epoch(
            self,
            recorded_views::delivery_view(request.view_id),
            &class,
            &paths,
            &settings,
        )?;
        ensure!(request.epoch == expected, "Stale categorical controls");
        request.controls.validate()?;
        ensure!(
            class == "StateTimeline"
                || request.controls.window.is_none() && request.controls.lane_offset == 0,
            "State controls on BarChart"
        );
        ensure!(
            class == "BarChart"
                || request.controls.x_range.is_none()
                    && request.controls.y_range.is_none()
                    && !request.controls.fit
                    && request.controls.legend.is_none(),
            "Bar controls on StateTimeline"
        );
        if class == "StateTimeline"
            && let Some(total) = self
                .scene_parts
                .values()
                .iter()
                .find(|part| {
                    part["kind"] == "states"
                        && part["view_id"].as_u64() == Some(u64::from(request.view_id))
                })
                .and_then(|part| part["params"]["categorical"]["total_lanes"].as_u64())
        {
            ensure!(
                u64::from(request.controls.lane_offset) <= total,
                "State lane offset exceeds presented source lanes"
            );
        }
        self.categories.pending_view = Some(recorded_views::delivery_view(request.view_id));
        self.categories.controls.insert(
            recorded_views::delivery_view(request.view_id),
            (expected.clone(), request.controls),
        );
        Ok(vec![
            json!({"type":"categorical_view_ack","view_id":request.view_id,"epoch":expected}),
        ])
    }
}
fn recorded_visible_window(
    settings: &Value,
    timeline: &str,
    cursor: i64,
    extent: [i64; 2],
) -> Result<Option<[i64; 2]>> {
    let Some(ranges) = settings
        .get("VisibleTimeRanges")
        .and_then(|v| v.get("ranges"))
    else {
        return Ok(None);
    };
    let rows = if let Some(a) = ranges.as_array() {
        a.iter().collect::<Vec<_>>()
    } else {
        vec![ranges]
    };
    ensure!(rows.len() <= 256, "Too many recorded state windows");
    fn edge(v: &Value, cursor: i64, infinite: i64) -> Result<i64> {
        if v.as_str() == Some("Infinite") {
            return Ok(infinite);
        }
        if let Some(delta) = v.get("CursorRelative").and_then(Value::as_i64) {
            return Ok((i128::from(cursor) + i128::from(delta))
                .clamp(i128::from(i64::MIN), i128::from(i64::MAX)) as i64);
        }
        v.get("Absolute")
            .and_then(Value::as_i64)
            .context("Invalid recorded state time boundary")
    }
    for row in rows {
        if row["timeline"].as_str() == Some(timeline) {
            let range = &row["range"];
            let lo = edge(&range["start"], cursor, extent[0])?;
            let hi = edge(&range["end"], cursor, extent[1])?;
            ensure!(lo <= hi, "Reversed recorded state time window");
            return Ok(Some([lo, hi]));
        }
    }
    Ok(None)
}
fn rgba(value: &Value) -> Result<[u8; 4]> {
    if let Some(text) = value.as_str() {
        let h = text
            .strip_prefix('#')
            .context("Invalid categorical color")?;
        ensure!(
            [6, 8].contains(&h.len()) && h.bytes().all(|c| c.is_ascii_hexdigit()),
            "Invalid categorical color"
        );
        let n = u32::from_str_radix(h, 16)?;
        return Ok(if h.len() == 6 {
            ((n << 8) | 255).to_be_bytes()
        } else {
            n.to_be_bytes()
        });
    }
    if let Some(n) = value.as_u64() {
        return Ok(u32::try_from(n)?.to_be_bytes());
    }
    let a = value.as_array().context("Invalid categorical RGBA")?;
    ensure!(a.len() == 4, "Invalid categorical RGBA cardinality");
    let mut result = [0; 4];
    for (i, v) in a.iter().enumerate() {
        result[i] = u8::try_from(v.as_u64().context("Invalid color channel")?)?;
    }
    Ok(result)
}
fn field_values(value: &Value) -> Vec<&Value> {
    value
        .as_array()
        .map_or_else(|| vec![value], |a| a.iter().collect())
}
fn state_styles(
    client: &ClientSession,
    view: u32,
    paths: &[(u32, String)],
) -> Result<BTreeMap<String, rerun_xr_ingest::state_timeline::StateStyleOverride>> {
    let mut result = BTreeMap::new();
    for (_, path) in paths {
        let Some(settings) = client
            .layout
            .as_ref()
            .and_then(|l| {
                l.data_views
                    .iter()
                    .find(|v| v.view_id == view && v.path == *path)
            })
            .map(|v| &v.settings)
        else {
            continue;
        };
        let Some(style) = settings.get("StateConfiguration") else {
            continue;
        };
        let strings = |field: &str| -> Result<Option<Vec<String>>> {
            style
                .get(field)
                .map(|v| {
                    let items = field_values(v);
                    ensure!(items.len() <= 1024, "State style array exceeds bound");
                    items
                        .into_iter()
                        .map(|v| {
                            let s = v.as_str().context("Invalid state style text")?;
                            ensure!(s.len() <= 4096, "State style text exceeds bound");
                            Ok(s.to_owned())
                        })
                        .collect()
                })
                .transpose()
        };
        let colors = style
            .get("colors")
            .map(|v| {
                field_values(v)
                    .into_iter()
                    .map(rgba)
                    .collect::<Result<Vec<_>>>()
            })
            .transpose()?;
        let visible = style
            .get("visible")
            .map(|v| {
                field_values(v)
                    .into_iter()
                    .map(|v| v.as_bool().context("Invalid state visibility override"))
                    .collect::<Result<Vec<_>>>()
            })
            .transpose()?;
        result.insert(
            path.clone(),
            rerun_xr_ingest::state_timeline::StateStyleOverride {
                values: strings("values")?,
                labels: strings("labels")?,
                rgba: colors,
                visible,
                fallback: settings
                    .get("$state_configuration_override")
                    .and_then(Value::as_bool)
                    != Some(true),
            },
        );
    }
    Ok(result)
}
fn bar_styles(
    client: &ClientSession,
    view: u32,
    paths: &[(u32, String)],
) -> Result<BTreeMap<String, rerun_xr_ingest::bar_charts::BarStyleOverride>> {
    let mut styles = BTreeMap::new();
    for (_, path) in paths {
        let settings = &client
            .layout
            .as_ref()
            .context("No bar layout")?
            .data_views
            .iter()
            .find(|v| v.view_id == view && v.path == *path)
            .context("Missing bar source settings")?
            .settings;
        ensure!(
            settings["$bar_binding_error"].is_null(),
            "{}",
            settings["$bar_binding_error"]
                .as_str()
                .unwrap_or("Invalid bar instruction")
        );
        if let Some(style) = settings.get("BarChart") {
            ensure!(
                style.get("values").is_none() && style.get("abscissa").is_none(),
                "Blueprint BarChart tensor replacements are unavailable; original values preserved"
            );
            let widths = style
                .get("widths")
                .map(|v| -> Result<Vec<f64>> {
                    let values = field_values(v);
                    ensure!(
                        values.len() <= rerun_xr_ingest::bar_charts::MAX_SOURCE_BARS,
                        "Blueprint widths exceed bound"
                    );
                    values
                        .into_iter()
                        .map(|n| {
                            let n = n.as_f64().context("Invalid bar width override")?;
                            ensure!(n.is_finite(), "Nonfinite bar width override");
                            Ok(n)
                        })
                        .collect()
                })
                .transpose()?;
            let color = style.get("color").map(|v| rgba(single(v))).transpose()?;
            styles.insert(
                path.clone(),
                rerun_xr_ingest::bar_charts::BarStyleOverride {
                    widths,
                    rgba: color,
                    fallback: settings["$bar_chart_override"] != true,
                },
            );
        }
    }
    Ok(styles)
}
fn single(v: &Value) -> &Value {
    v.as_array()
        .filter(|a| a.len() == 1)
        .and_then(|a| a.first())
        .unwrap_or(v)
}
fn bar_presentation(settings: &Value, controls: &Controls) -> Result<BarPresentation> {
    let mut x = None;
    let mut y = None;
    if let Some(bounds) = settings
        .get("VisualBounds2D")
        .and_then(|v| v.get("range"))
        .filter(|_| !controls.fit)
    {
        let bounds = single(bounds);
        x = Some(serde_json::from_value(bounds["x_range"].clone())?);
        y = Some(serde_json::from_value(bounds["y_range"].clone())?);
    }
    let legend = controls
        .legend
        .or(settings
            .get("PlotLegend")
            .and_then(|s| s.get("visible"))
            .map(single)
            .map(|v| v.as_bool().context("Invalid recorded bar legend"))
            .transpose()?)
        .unwrap_or(true);
    let corner = settings
        .get("PlotLegend")
        .and_then(|s| s.get("corner"))
        .map(single)
        .map(|v| match v.as_str() {
            Some("LeftTop") => Ok(1),
            Some("RightTop") => Ok(2),
            Some("LeftBottom") => Ok(3),
            Some("RightBottom") => Ok(4),
            _ => {
                let n = v.as_u64().context("Invalid recorded legend corner")?;
                ensure!((1..=4).contains(&n), "Invalid recorded legend corner");
                Ok(n as u8)
            }
        })
        .transpose()?
        .unwrap_or(4);
    let actual = Controls {
        x_range: controls.x_range.or(x),
        y_range: controls.y_range.or(y),
        ..Default::default()
    };
    actual.validate()?;
    Ok((actual.x_range, actual.y_range, legend, corner))
}
fn recorded_window(
    settings: &Value,
    timeline: &str,
    cursor: i64,
    extent: [i64; 2],
) -> Result<Option<[i64; 2]>> {
    let Some(value) = settings.get("TimeAxis").and_then(|v| v.get("view_range")) else {
        return Ok(None);
    };
    let value = value
        .as_array()
        .filter(|a| a.len() == 1)
        .and_then(|a| a.first())
        .unwrap_or(value);
    recorded_visible_window(
        &json!({"VisibleTimeRanges":{"ranges":{"timeline":timeline,"range":value}}}),
        timeline,
        cursor,
        extent,
    )
}
fn visibility_ranges(
    client: &ClientSession,
    view: u32,
    paths: &[(u32, String)],
    hub: &StoreHub,
) -> Result<BTreeMap<String, [i64; 2]>> {
    let mut ranges = BTreeMap::new();
    let store = client.store.as_deref().context("No recording")?;
    for (id, path) in paths {
        let settings = client
            .layout
            .as_ref()
            .and_then(|l| {
                l.data_views
                    .iter()
                    .find(|v| v.view_id == view && v.path == *path)
            })
            .map(|v| &v.settings)
            .context("Missing state source settings")?;
        let extent = hub
            .state_timeline_extent(store, &client.timeline, &[(*id, path.clone(), None)])?
            .unwrap_or([i64::MIN, i64::MAX]);
        if let Some(range) =
            recorded_visible_window(settings, &client.timeline, client.time, extent)?
        {
            ranges.insert(path.clone(), range);
        }
    }
    Ok(ranges)
}
fn view_due(client: &ClientSession, view: u32, class: &str, paths: &[(u32, String)]) -> bool {
    let rate_class = if class == "StateTimeline" {
        scene_parts::Class::States
    } else {
        scene_parts::Class::Bars
    };
    client.extraction_scope.as_ref().is_none_or(|scope| {
        paths.iter().any(|(id, _)| {
            scope
                .due
                .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: recorded_views::delivery_view(view),
                    entity_idx: *id,
                    class: rate_class as u16,
                })
        })
    })
}
fn mapped_blueprint(
    client: &ClientSession,
) -> Option<Arc<rerun_xr_ingest::blueprint::RecordedBlueprint>> {
    client
        .recorded_plan
        .as_ref()
        .map(|plan| plan.blueprint.clone())
        .or_else(|| {
            client
                .layout
                .as_ref()
                .and_then(|layout| layout.recorded.clone())
        })
}
pub fn mapping_query_required(client: &ClientSession) -> bool {
    client.visible
        && client.categories.mappings_enabled
        && client.layout.as_ref().is_some_and(|layout| {
            mapped_blueprint(client).is_some_and(|recorded| {
                layout.data_views.iter().any(|data| {
                    ["StateTimeline", "BarChart"].contains(&data.class.as_str())
                        && client.subscribed.contains(&data.view_id)
                        && enabled(client, &data.class)
                        && client.extraction_scope.as_ref().is_none_or(|scope| {
                            scope.due.iter().any(|key| {
                                key.view_id == recorded_views::delivery_view(data.view_id)
                                    && key.class
                                        == (if data.class == "StateTimeline" {
                                            scene_parts::Class::States
                                        } else {
                                            scene_parts::Class::Bars
                                        }) as u16
                            })
                        })
                        && recorded
                            .views
                            .get(&recorded_views::delivery_view(data.view_id))
                            .is_some_and(|view| {
                                view.entity_settings(&data.path.as_str().into())
                                    .is_some_and(|settings| {
                                        !settings["ActiveVisualizers"].is_null()
                                    })
                            })
                })
            })
        })
}
pub struct MappingWork {
    _live: Option<Arc<rerun_xr_ingest::live::owner::ApplicationCharge>>,
    _page: Option<Arc<rerun_xr_ingest::paging::budget::PageCharge>>,
}
pub fn working_reservation(
    client: &ClientSession,
    hub: &mut StoreHub,
) -> Result<Option<MappingWork>> {
    if !mapping_query_required(client) {
        return Ok(None);
    }
    let due = client.extraction_scope.as_ref().is_none_or(|scope| {
        scope.due.iter().any(|key| {
            key.class == scene_parts::Class::States as u16
                || key.class == scene_parts::Class::Bars as u16
        })
    });
    if !due {
        return Ok(None);
    }
    let page = rerun_xr_ingest::blueprint::mappings::reserve_query_metadata(
        client.store.as_deref().context("No mapped recording")?,
    )?;
    let live = client
        .categories
        .working_arena
        .as_ref()
        .map(|arena| arena.reserve_with_hub(hub, 64 * 1024 * 1024))
        .transpose()?;
    Ok(Some(MappingWork {
        _live: live,
        _page: page,
    }))
}
pub fn extract(client: &mut ClientSession, hub: &StoreHub, parts: &mut Vec<Value>) -> Result<()> {
    if !client.categories.states_enabled && !client.categories.bars_enabled {
        return Ok(());
    }
    parts.retain_mut(|part| {
        if part["kind"] != "unsupported"
            || !part["params"]["reason"]
                .as_str()
                .is_some_and(|r| r.starts_with("Archetype not implemented in local viewer: "))
        {
            return true;
        }
        let Some(archetypes) = part["params"]["archetypes"].as_array() else {
            return true;
        };
        let keep = archetypes
            .iter()
            .filter(|a| {
                !((client.categories.states_enabled
                    && [
                        Some("rerun.archetypes.StateChange"),
                        Some("rerun.archetypes.StateConfiguration"),
                    ]
                    .contains(&a.as_str()))
                    || (client.categories.bars_enabled
                        && a.as_str() == Some("rerun.archetypes.BarChart")))
            })
            .cloned()
            .collect::<Vec<_>>();
        if keep.len() == archetypes.len() {
            return true;
        }
        if keep.is_empty() {
            return false;
        }
        part["params"]["reason"] = json!(format!(
            "Archetype not implemented in local viewer: {}",
            keep.iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join(", ")
        ));
        part["params"]["archetypes"] = json!(keep);
        true
    });
    let views = client
        .layout
        .as_ref()
        .into_iter()
        .flat_map(|l| l.data_views.iter())
        .filter(|v| {
            enabled(client, &v.class)
                && ["StateTimeline", "BarChart"].contains(&v.class.as_str())
                && client.subscribed.contains(&v.view_id)
        })
        .map(|v| v.view_id)
        .collect::<BTreeSet<_>>();
    ensure!(views.len() <= 8, "Categorical panel budget is8");
    let bar_copies = client
        .layout
        .as_ref()
        .into_iter()
        .flat_map(|l| l.data_views.iter())
        .filter(|v| v.class == "BarChart" && client.subscribed.contains(&v.view_id))
        .count();
    let bar_pixels = (8192usize / (2 * bar_copies.max(1))).clamp(1, 512);
    let mut total_bytes = 0usize;
    let mut total_bar_vertices = 0usize;
    for view in views {
        let (class, paths, settings) = members(client, view)?;
        let (owner, path) = paths.first().context("Empty categorical view")?;
        let delivery = recorded_views::delivery_view(view);
        let rate_class = if class == "StateTimeline" {
            scene_parts::Class::States
        } else {
            scene_parts::Class::Bars
        };
        if client.extraction_scope.as_ref().is_some_and(|s| {
            !paths.iter().any(|(id, _)| {
                s.due.contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: delivery,
                    entity_idx: *id,
                    class: rate_class as u16,
                })
            })
        }) {
            continue;
        }
        let epoch = epoch(client, delivery, &class, &paths, &settings)?;
        let mut controls = client
            .categories
            .controls
            .get(&delivery)
            .filter(|(saved, _)| *saved == epoch)
            .map(|(_, c)| c.clone())
            .unwrap_or_default();
        controls.validate()?;
        let data = (|| -> Result<Value> {
            if let Some(mut mapped) = mappings::render(
                client,
                hub,
                view,
                &class,
                &paths,
                &settings,
                &mut controls,
                bar_pixels,
            )? {
                if class == "BarChart" {
                    let vertices = mapped["charts"]
                        .as_array()
                        .into_iter()
                        .flatten()
                        .map(|chart| {
                            chart["reduced"]["bars"]
                                .as_array()
                                .map_or(0, |bars| bars.len() * 4)
                        })
                        .sum::<usize>();
                    total_bar_vertices = total_bar_vertices
                        .checked_add(vertices)
                        .context("Mapped bar vertex overflow")?;
                    ensure!(
                        total_bar_vertices <= 32768,
                        "Categorical bar vertex allowance exceeded; narrow view or hide panels"
                    );
                }
                mapped["epoch"] = json!(epoch);
                return Ok(mapped);
            }
            if class == "StateTimeline" {
                let bindings = state_bindings(client, view, &paths)?;
                let source_extent = hub.state_timeline_extent(
                    client.store.as_deref().context("No recording")?,
                    &client.timeline,
                    &bindings,
                )?;
                let extent = source_extent.unwrap_or([i64::MIN, i64::MAX]);
                let temporal = hub
                    .timeline_info(client.store.as_deref().context("No recording")?)?
                    .iter()
                    .any(|t| t.name == client.timeline && t.time_type == "temporal");
                let half = if temporal { 5_000_000_000i64 } else { 30i64 };
                let default = [
                    client.time.saturating_sub(half),
                    client.time.saturating_add(half),
                ];
                let window = controls
                    .window
                    .or(recorded_window(
                        &settings,
                        &client.timeline,
                        client.time,
                        extent,
                    )?)
                    .unwrap_or(default);
                let ranges = visibility_ranges(client, view, &paths, hub)?;
                let styles = state_styles(client, view, &paths)?;
                let mut panel = hub.state_timeline_window_with_settings(
                    client.store.as_deref().context("No recording")?,
                    &client.timeline,
                    client.time,
                    &bindings,
                    window,
                    controls.lane_offset as usize,
                    8,
                    &ranges,
                    &styles,
                )?;
                if controls.lane_offset as usize > panel.total_lanes {
                    controls.lane_offset = panel.total_lanes.saturating_sub(1) as u32;
                    panel = hub.state_timeline_window_with_settings(
                        client.store.as_deref().context("No recording")?,
                        &client.timeline,
                        client.time,
                        &bindings,
                        window,
                        controls.lane_offset as usize,
                        8,
                        &ranges,
                        &styles,
                    )?;
                }
                let mut data = serde_json::to_value(panel)?;
                data["version"] = json!(1);
                data["epoch"] = json!(epoch);
                data["source_extent"] = json!(source_extent);
                Ok(data)
            } else {
                let (view_x, view_y, legend, corner) = bar_presentation(&settings, &controls)?;
                let charts = hub.bar_charts_at_with_styles(
                    client.store.as_deref().context("No recording")?,
                    &client.timeline,
                    client.time,
                    &paths,
                    view_x,
                    bar_pixels,
                    &bar_styles(client, view, &paths)?,
                )?;
                total_bar_vertices += charts
                    .iter()
                    .map(|c| c.reduced.bars.len() * 4)
                    .sum::<usize>();
                ensure!(
                    total_bar_vertices <= 32768,
                    "Categorical bar vertex allowance exceeded; narrow view or hide panels"
                );
                Ok(
                    json!({"version":1,"epoch":epoch,"charts":charts,"x_range":view_x,"y_range":view_y,"legend":legend,"legend_corner":corner}),
                )
            }
        })();
        let (kind, params) = match data {
            Ok(mut data) => {
                if let Some((_, saved)) = client.categories.controls.get_mut(&delivery) {
                    saved.lane_offset = controls.lane_offset;
                }
                data["non_interactive_sources"] = json!(
                    paths
                        .iter()
                        .filter_map(|(id, path)| client
                            .layout
                            .as_ref()
                            .and_then(|l| l
                                .data_views
                                .iter()
                                .find(|v| v.view_id == view && v.path == *path))
                            .filter(|v| v.settings["$interactive"] == false)
                            .map(|_| *id))
                        .collect::<Vec<_>>()
                );
                let bytes = serde_json::to_vec(&data)?.len();
                total_bytes = total_bytes
                    .checked_add(bytes)
                    .context("Categorical JSON overflow")?;
                ensure!(
                    total_bytes <= 4 * 1024 * 1024,
                    "Categorical aggregate JSON allowance exceeded"
                );
                (
                    if class == "StateTimeline" {
                        "states"
                    } else {
                        "bars"
                    },
                    json!({"entity_path":path,"rate_class":if class=="StateTimeline"{"states"}else{"bars"},"categorical":data}),
                )
            }
            Err(error)
                if error.is::<rerun_xr_ingest::paging::budget::PageAdmissionError>()
                    || error.is::<rerun_xr_ingest::blueprint::mappings::MappingBusy>() =>
            {
                return Err(error);
            }
            Err(error) if client.categories.pending_view == Some(delivery) => {
                return Err(error
                    .context("Categorical control conversion failed; previous canvas retained"));
            }
            Err(error) => (
                "panel_diagnostic",
                json!({"entity_path":path,"rate_class":if class=="StateTimeline"{"states"}else{"bars"},"reason":error.to_string()}),
            ),
        };
        parts.push(
            json!({"view_id":view,"entity_idx":owner,"kind":kind,"blob_ids":[],"params":params}),
        );
    }
    client.categories.pending_view = None;
    Ok(())
}
/// Source-only dependency expansion; callers merge pages without changing visible membership.
pub fn state_requirements(
    client: &ClientSession,
    hub: &StoreHub,
) -> Result<Vec<StatePageRequirement>> {
    if !client.categories.states_enabled || !client.visible {
        return Ok(vec![]);
    }
    let views = client
        .layout
        .as_ref()
        .into_iter()
        .flat_map(|l| l.data_views.iter())
        .filter(|v| v.class == "StateTimeline" && client.subscribed.contains(&v.view_id))
        .map(|v| v.view_id)
        .collect::<BTreeSet<_>>();
    ensure!(views.len() <= 8, "State dependency view allowance exceeded");
    let store = client.store.as_deref().context("No recording")?;
    let temporal = hub
        .timeline_info(store)?
        .iter()
        .any(|t| t.name == client.timeline && t.time_type == "temporal");
    let half = if temporal { 5_000_000_000i64 } else { 30i64 };
    let mut requirements = Vec::new();
    for view in views {
        let (_, paths, settings) = members(client, view)?;
        if !view_due(client, view, "StateTimeline", &paths) {
            continue;
        }
        let Ok(bindings) = state_bindings(client, view, &paths) else {
            continue;
        };
        let mut available = true;
        for (_, path, binding) in &bindings {
            available &= hub.state_timeline_source_available(store, path, binding.as_deref())?;
        }
        if !available {
            continue;
        }
        let extent = hub
            .state_timeline_extent(store, &client.timeline, &bindings)?
            .unwrap_or([i64::MIN, i64::MAX]);
        let delivery = recorded_views::delivery_view(view);
        let expected = epoch(client, delivery, "StateTimeline", &paths, &settings)?;
        let controls = client
            .categories
            .controls
            .get(&delivery)
            .filter(|(saved, _)| *saved == expected)
            .map(|(_, c)| c.clone())
            .unwrap_or_default();
        let window = controls
            .window
            .or(recorded_window(
                &settings,
                &client.timeline,
                client.time,
                extent,
            )?)
            .unwrap_or([
                client.time.saturating_sub(half),
                client.time.saturating_add(half),
            ]);
        for (_, path, binding) in bindings {
            requirements.push((path, binding, window));
        }
    }
    Ok(requirements)
}

/// Original recording-component dependencies; projected view/source identities stay unchanged.
pub struct MappingPageRequirement {
    pub path: String,
    pub instruction: rerun_xr_ingest::blueprint::mappings::Instruction,
    pub targets: BTreeSet<String>,
    pub state_window: Option<[i64; 2]>,
}
pub fn mapping_requirements(
    client: &ClientSession,
    hub: &StoreHub,
) -> Result<Vec<MappingPageRequirement>> {
    mappings::page_requirements(client, hub)
}

/// Group owner delivery is dirtied when any original member changes, including mapped components.
pub fn mark_dirty(
    client: &ClientSession,
    dirty: &mut rerun_xr_ingest::live::dirty::DirtySnapshot,
) -> Result<()> {
    if !client.visible {
        return Ok(());
    }
    let views = client
        .layout
        .as_ref()
        .into_iter()
        .flat_map(|l| l.data_views.iter())
        .filter(|v| {
            client.subscribed.contains(&v.view_id)
                && ((v.class == "StateTimeline" && client.categories.states_enabled)
                    || (v.class == "BarChart" && client.categories.bars_enabled))
        })
        .map(|v| v.view_id)
        .collect::<BTreeSet<_>>();
    ensure!(
        views.len() <= 24,
        "Categorical live view allowance exceeded"
    );
    let original = dirty.clone();
    for view in views {
        let (_, paths, _) = members(client, view)?;
        if paths
            .iter()
            .any(|(_, path)| original.contains(&path.as_str().into(), false))
            && let Some((_, owner)) = paths.first()
        {
            dirty.entities.insert(owner.as_str().into());
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests;
