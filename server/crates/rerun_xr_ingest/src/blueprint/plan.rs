//! Shared validated view plan for source extraction, server scene assembly and client layout.
use super::*;
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_log_types::EntityPath;
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};
#[derive(Clone, Debug, Default)]
pub struct ViewState {
    pub active_tabs: BTreeMap<u32, usize>,
    pub visibility: BTreeMap<u32, bool>,
}
impl ViewState {
    pub fn apply(&self, recorded: &RecordedBlueprint) -> Result<RecordedBlueprint> {
        ensure!(
            self.active_tabs.len() <= 256 && self.visibility.len() <= 256,
            "View state exceeds bound"
        );
        let mut model = recorded.clone();
        for (id, index) in &self.active_tabs {
            let container = model
                .containers
                .get_mut(id)
                .context("Unknown recorded tab container")?;
            ensure!(
                container.kind == ContainerKind::Tabs && *index < container.children.len(),
                "Invalid recorded active tab"
            );
            container.active_tab = *index;
        }
        for (id, visible) in &self.visibility {
            model
                .views
                .get_mut(id)
                .context("Unknown recorded visibility view")?
                .visible = *visible;
        }
        Ok(model)
    }
}
#[derive(Clone, Debug)]
pub struct PlannedView {
    pub view: View,
    pub members: BTreeSet<String>,
    pub origin: Option<Origin>,
    pub window: Option<[i64; 2]>,
    pub accumulation: Option<[i64; 2]>,
    pub entity_ranges: BTreeMap<String, Option<[i64; 2]>>,
    pub interactive: BTreeMap<String, bool>,
    pub pixel_from_source: BTreeMap<String, [f64; 6]>,
    pub source_reasons: BTreeMap<String, String>,
    pub reason: Option<String>,
}
#[derive(Clone, Debug)]
pub struct ViewPlan {
    pub blueprint: Arc<RecordedBlueprint>,
    pub views: BTreeMap<u32, PlannedView>,
    pub subscribed: BTreeSet<u32>,
    pub extraction_paths: BTreeSet<String>,
}
impl StoreHub {
    pub fn recorded_view_plan(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        subscribed: &BTreeSet<u32>,
        state: &ViewState,
    ) -> Result<Option<ViewPlan>> {
        let Some(recorded) = self.recorded_blueprint(store)? else {
            return Ok(None);
        };
        if recorded.views.is_empty() && recorded.auto_views {
            return Ok(None);
        }
        let model = Arc::new(state.apply(&recorded)?);
        ensure!(
            subscribed.iter().all(|id| model.views.contains_key(id)),
            "Subscription references unknown recorded view"
        );
        let rec = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording for view plan")?
            .1;
        let memberships = model.memberships(&rec.db, false)?;
        let active = model.active_views()?;
        let info = self
            .timeline_info(store)?
            .into_iter()
            .find(|info| info.name == timeline)
            .context("Unknown view timeline")?;
        let subscribed = subscribed
            .intersection(&active)
            .copied()
            .collect::<BTreeSet<_>>();
        ensure!(
            subscribed.len() <= 64,
            "Visible panel budget is64; hide a view before showing another"
        );
        let count = |class: &str| {
            subscribed
                .iter()
                .filter(|id| model.views[id].wire_class == class)
                .count()
        };
        ensure!(
            count("Spatial3D") <= 8
                && count("Spatial2D") <= 32
                && count("TimeSeries") <= 32
                && count("Tensor") <= 32
                && count("Graph") <= 16
                && count("Dataframe") <= 8
                && count("Map") <= 8
                && count("StateTimeline") + count("BarChart") <= 8
                && count("Audio") <= 8
                && count("TextLog") + count("TextDocument") <= 32,
            "Recorded visible panel class budget exceeded"
        );
        let mut views = BTreeMap::new();
        let mut extraction_paths = BTreeSet::new();
        for (id, view) in &model.views {
            let mut reason = view.reason.clone();
            let origin = if subscribed.contains(id) && view.wire_class == "Spatial3D" {
                match self.blueprint_origin_with_frame(
                    store,
                    timeline,
                    time,
                    &view.origin,
                    view.settings["SpatialInformation"]["target_frame"].as_str(),
                ) {
                    Ok(origin) => Some(origin),
                    Err(error) => {
                        reason = Some(error.to_string());
                        None
                    }
                }
            } else {
                None
            };
            let mut members = memberships[id]
                .iter()
                .map(ToString::to_string)
                .collect::<BTreeSet<_>>();
            let mut interactive = BTreeMap::new();
            let mut hidden = BTreeSet::new();
            for member in &members {
                let path = EntityPath::from(member.as_str());
                let (visible, hit) = view.entity_behavior(&path)?;
                if !visible {
                    hidden.insert(member.clone());
                }
                interactive.insert(member.clone(), hit);
            }
            members.retain(|path| !hidden.contains(path));
            let window = resolve_window(
                view.settings
                    .get("TimeAxis")
                    .and_then(|value| value.get("view_range")),
                time,
                info.range,
            )?;
            let accumulation = visible_range(&view.settings, timeline, time, info.range)?;
            let mut entity_ranges = BTreeMap::new();
            for member in &members {
                let path = EntityPath::from(member.as_str());
                let own = view
                    .entity_settings(&path)
                    .map(|settings| visible_range(settings, timeline, time, info.range))
                    .transpose()?
                    .flatten();
                entity_ranges.insert(member.clone(), own.or(accumulation));
            }
            let mut pixel_from_source = BTreeMap::new();
            let mut source_reasons = BTreeMap::new();
            if subscribed.contains(id) && view.wire_class == "Spatial2D" && reason.is_none() {
                let target_frame = view.settings["SpatialInformation"]["target_frame"].as_str();
                for member in &members {
                    match self.image_affine_to_origin(
                        store,
                        timeline,
                        time,
                        &view.origin.to_string(),
                        member,
                        target_frame,
                    ) {
                        Ok(matrix) => {
                            pixel_from_source.insert(member.clone(), matrix);
                        }
                        Err(error) => {
                            source_reasons.insert(member.clone(), error.to_string());
                        }
                    }
                }
            }
            if subscribed.contains(id) && reason.is_none() {
                extraction_paths.extend(members.iter().cloned());
            }
            views.insert(
                *id,
                PlannedView {
                    view: view.clone(),
                    members,
                    origin,
                    window,
                    accumulation,
                    entity_ranges,
                    interactive,
                    pixel_from_source,
                    source_reasons,
                    reason,
                },
            );
        }
        ensure!(
            extraction_paths.len() <= 65536,
            "Visible view source inventory exceeds bound"
        );
        Ok(Some(ViewPlan {
            blueprint: model,
            views,
            subscribed,
            extraction_paths,
        }))
    }
}
impl ViewPlan {
    /// Enables a future-class provider only after its client capability is negotiated.
    /// Authored settings/membership remain unchanged and unsupported peers retain cards.
    pub fn enable_provider(&mut self, class: &str) -> Result<()> {
        ensure!(
            [
                "Tensor",
                "Graph",
                "Map",
                "Dataframe",
                "StateTimeline",
                "BarChart",
                "Audio"
            ]
            .contains(&class),
            "Unknown recorded view provider"
        );
        for (id, planned) in &mut self.views {
            if planned.view.wire_class == class {
                planned.reason = None;
                if self.subscribed.contains(id) {
                    self.extraction_paths
                        .extend(planned.members.iter().cloned());
                }
            }
        }
        ensure!(
            self.extraction_paths.len() <= 65536,
            "Visible view source inventory exceeds bound"
        );
        Ok(())
    }
    pub fn spatial(&self) -> impl Iterator<Item = (&u32, &PlannedView)> {
        self.views.iter().filter(|(id, v)| {
            self.subscribed.contains(id) && v.reason.is_none() && v.view.wire_class == "Spatial3D"
        })
    }
    pub fn memberships(&self) -> BTreeMap<u32, BTreeSet<EntityPath>> {
        self.views
            .iter()
            .map(|(id, v)| {
                (
                    *id,
                    v.members
                        .iter()
                        .map(|p| EntityPath::from(p.as_str()))
                        .collect(),
                )
            })
            .collect()
    }
    pub fn wire_for_ids(&self, ids: &BTreeMap<String, u32>) -> Result<Value> {
        self.wire(
            &ids.iter()
                .map(|(path, id)| (EntityPath::from(path.as_str()), *id))
                .collect(),
        )
    }
    pub fn wire(&self, ids: &BTreeMap<EntityPath, u32>) -> Result<Value> {
        let mut wire = self.blueprint.wire(&self.memberships(), ids)?;
        let authored_active = self.blueprint.active_views()?;
        for view in wire["views"]
            .as_array_mut()
            .context("Missing planned views")?
        {
            let id = view["view_id"].as_u64().context("Invalid view ID")? as u32;
            let planned = &self.views[&id];
            view["reason"] = serde_json::json!(planned.reason);
            if let Some(origin) = &planned.origin {
                view["view_from_root"] = serde_json::json!(origin.view_from_root);
                view["view_coordinates"] = serde_json::json!(origin.coordinates);
            }
            view["resolved_time_window"] = serde_json::json!(planned.window);
            view["visible"] = serde_json::json!(
                planned.view.visible
                    && (!authored_active.contains(&id) || self.subscribed.contains(&id))
            );
            view["subscribed"] = serde_json::json!(self.subscribed.contains(&id));
            view["resolved_visible_time_range"] = serde_json::json!(planned.accumulation);
            view["entity_visible_time_ranges"] = serde_json::json!(planned.entity_ranges);
            view["entity_interactive"] = serde_json::json!(planned.interactive);
        }
        wire["active_views"] = serde_json::json!(self.subscribed);
        let all = self.blueprint.active_views()?.len();
        if all > self.subscribed.len() {
            wire["budget_notice"] = serde_json::json!(format!(
                "{}of{all}recorded views shown. Page the bounded view controls to change visibility; source entities remain in the browser.",
                self.subscribed.len()
            ));
        }
        wire["layout_rects"] = serde_json::json!(
            self.blueprint
                .layout()?
                .into_iter()
                .map(|(id, r)| serde_json::json!({"view_id":id,"rect":[r.x,r.y,r.width,r.height]}))
                .collect::<Vec<_>>()
        );
        Ok(wire)
    }
}
fn visible_range(
    settings: &Value,
    timeline: &str,
    time: i64,
    range: [i64; 2],
) -> Result<Option<[i64; 2]>> {
    let Some(ranges) = settings
        .get("VisibleTimeRanges")
        .and_then(|value| value.get("ranges"))
    else {
        return Ok(None);
    };
    let list = if let Some(values) = ranges.as_array() {
        values.iter().collect::<Vec<_>>()
    } else {
        vec![ranges]
    };
    ensure!(
        list.len() <= 256,
        "Visible timeline range count exceeds bound"
    );
    for value in list {
        if value["timeline"].as_str() == Some(timeline) {
            return resolve_window(value.get("range"), time, range);
        }
    }
    Ok(None)
}
fn resolve_window(value: Option<&Value>, time: i64, range: [i64; 2]) -> Result<Option<[i64; 2]>> {
    let Some(value) = value else {
        return Ok(None);
    };
    fn boundary(value: &Value, cursor: i64, infinite: i64) -> Result<i64> {
        if value.as_str() == Some("Infinite") {
            return Ok(infinite);
        }
        if let Some(delta) = value.get("CursorRelative").and_then(Value::as_i64) {
            return Ok(
                (cursor as i128 + delta as i128).clamp(i64::MIN as i128, i64::MAX as i128) as i64,
            );
        }
        value
            .get("Absolute")
            .and_then(Value::as_i64)
            .context("Invalid recorded time range boundary")
    }
    let start = boundary(&value["start"], time, range[0])?;
    let end = boundary(&value["end"], time, range[1])?;
    ensure!(start <= end, "Recorded time range is reversed");
    Ok(Some([start, end]))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn precise_ranges_and_state_validation() -> Result<()> {
        let cursor = 1_700_000_000_000_000_001;
        let raw = serde_json::json!({"start":{"CursorRelative":-5},"end":{"Absolute":cursor+7}});
        assert_eq!(
            resolve_window(Some(&raw), cursor, [0, i64::MAX])?,
            Some([cursor - 5, cursor + 7])
        );
        let reversed = serde_json::json!({"start":{"Absolute":3},"end":{"Absolute":2}});
        assert!(resolve_window(Some(&reversed), 0, [0, 10]).is_err());
        Ok(())
    }
}
