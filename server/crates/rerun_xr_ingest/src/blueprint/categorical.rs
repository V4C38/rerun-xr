//! Active instruction resolution uses the pinned UUID/name reflection, never an arbitrary child.
use super::View;
use anyhow::{Context, Result, ensure};
use re_log_types::EntityPath;
use serde_json::Value;
fn values(value: &Value) -> Vec<&Value> {
    if value.is_null() {
        vec![]
    } else {
        value
            .as_array()
            .map_or_else(|| vec![value], |v| v.iter().collect())
    }
}
fn scalar(value: &Value) -> &Value {
    value
        .as_array()
        .filter(|v| v.len() == 1)
        .map_or(value, |v| &v[0])
}
impl View {
    fn active_categorical_instructions(
        &self,
        path: &EntityPath,
        visualizer: &str,
    ) -> Result<Vec<&Value>> {
        let Some(settings) = self.entity_settings(path) else {
            return Ok(vec![]);
        };
        let ids = values(&settings["ActiveVisualizers"]["instruction_ids"]);
        ensure!(
            ids.len() <= 64,
            "Active state visualizer instruction bound exceeded"
        );
        let prefix = EntityPath::from("ViewContents/overrides")
            .join(path)
            .join(&EntityPath::from("visualizers"))
            .to_string();
        let mut found = Vec::new();
        for id in ids {
            let id = id.as_str().context("Malformed active visualizer UUID")?;
            let child =
                &self.settings["$entities"][format!("{}/{id}", prefix.trim_start_matches('/'))];
            let name = scalar(&child["VisualizerInstruction"]["visualizer_type"]).as_str();
            if name == Some(visualizer) {
                found.push(child);
            }
        }
        Ok(found)
    }
    pub fn categorical_instruction_settings(&self, path: &EntityPath) -> Result<Option<&Value>> {
        let visualizer = match self.class_identifier.as_str() {
            "StateTimeline" => "StateVisualizer",
            "BarChart" => "BarChart",
            _ => return Ok(None),
        };
        let instructions = self.active_categorical_instructions(path, visualizer)?;
        ensure!(
            instructions.len() <= 1,
            "Multiple active categorical instructions require separate instruction presentations"
        );
        let instruction = instructions.first().copied();
        if visualizer == "BarChart"
            && let Some(instruction) = instruction
        {
            for mapping in values(&instruction["VisualizerInstruction"]["component_map"]) {
                let target = mapping["target"]
                    .as_str()
                    .context("Invalid bar mapping target")?;
                ensure!(
                    mapping["selector"].is_null() || mapping["selector"].as_str() == Some(""),
                    "Bar component selectors are unavailable; original mapping retained"
                );
                let kind = mapping["source_kind"]
                    .as_u64()
                    .or_else(|| match mapping["source_kind"].as_str() {
                        Some("SourceComponent") => Some(1),
                        Some("Override") => Some(2),
                        _ => None,
                    });
                let native = kind == Some(1)
                    && mapping["source_component"].as_str().unwrap_or(target) == target;
                let field = target.strip_prefix("BarChart:").unwrap_or("");
                let style = kind == Some(2)
                    && ["widths", "color"].contains(&field)
                    && instruction["BarChart"].get(field).is_some();
                ensure!(
                    native || style,
                    "Bar component replacement is unavailable; original mapping retained"
                );
            }
        }
        Ok(instruction)
    }
    pub fn has_bar_visualizer(&self, path: &EntityPath) -> bool {
        self.active_categorical_instructions(path, "BarChart")
            .is_ok_and(|v| !v.is_empty())
    }
    pub fn has_state_visualizer(&self, path: &EntityPath) -> bool {
        self.active_categorical_instructions(path, "StateVisualizer")
            .is_ok_and(|v| !v.is_empty())
    }
    /// None means the native StateChange state slot. Unsupported selectors stay explicit errors.
    pub fn state_component_binding(&self, path: &EntityPath) -> Result<Option<String>> {
        let instructions = self.active_categorical_instructions(path, "StateVisualizer")?;
        ensure!(
            instructions.len() <= 1,
            "Multiple StateVisualizer instructions on one source require separate instruction lanes"
        );
        let Some(instruction) = instructions.first() else {
            return Ok(None);
        };
        let mappings = values(&instruction["VisualizerInstruction"]["component_map"]);
        ensure!(
            mappings.len() <= 1024,
            "State component mapping bound exceeded"
        );
        let mapping = mappings
            .iter()
            .filter(|m| m["target"] == "StateChange:state")
            .collect::<Vec<_>>();
        ensure!(mapping.len() <= 1, "Duplicate StateChange state mapping");
        let Some(mapping) = mapping.first() else {
            return Ok(None);
        };
        ensure!(
            mapping["selector"].is_null() || mapping["selector"].as_str() == Some(""),
            "State component selectors are unavailable; original mapping retained"
        );
        let source_kind = mapping["source_kind"]
            .as_str()
            .or_else(|| match mapping["source_kind"].as_u64() {
                Some(1) => Some("SourceComponent"),
                Some(3) => Some("Default"),
                _ => None,
            });
        match source_kind {
            Some("SourceComponent") => {
                let component = mapping["source_component"]
                    .as_str()
                    .unwrap_or("StateChange:state");
                ensure!(
                    !component.is_empty() && component.len() <= 4096,
                    "Invalid state source component"
                );
                Ok((component != "StateChange:state").then(|| component.to_owned()))
            }
            Some("Default") => anyhow::bail!(
                "Explicit default StateChange mapping is unavailable; original mapping retained"
            ),
            _ => {
                anyhow::bail!("State mapping source kind is unavailable; original mapping retained")
            }
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_active_instruction_is_used_and_selectors_are_explicit() -> Result<()> {
        use serde_json::json;
        use std::sync::Arc;
        let mut view = View {
            id: 1,
            source_uuid: "v".into(),
            class_identifier: "StateTimeline".into(),
            wire_class: "StateTimeline".into(),
            name: "mapped".into(),
            origin: "/".into(),
            queries: vec!["+ /**".into()],
            filter: re_log_types::EntityPathFilter::from_query_expressions(["+ /**"])
                .resolve_forgiving(&re_log_types::EntityPathSubs::new_with_origin(&"/".into())),
            visible: true,
            titlebar: true,
            settings: Arc::new(json!({"$entities":{
            "ViewContents/overrides/signal/visualizers":{"ActiveVisualizers":{"instruction_ids":["active"]}},
            "ViewContents/overrides/signal/visualizers/active":{"VisualizerInstruction":{"visualizer_type":["StateVisualizer"],"component_map":[{"target":"StateChange:state","source_kind":"SourceComponent","source_component":"Scalars:scalars","selector":null}]}},
            "ViewContents/overrides/signal/visualizers/inactive":{"VisualizerInstruction":{"visualizer_type":["StateVisualizer"],"component_map":[{"target":"StateChange:state","source_kind":"SourceComponent","source_component":"Wrong:wrong"}]}}
            }})),
            reason: None,
        };
        assert!(view.has_state_visualizer(&"/signal".into()));
        assert_eq!(
            view.state_component_binding(&"/signal".into())?,
            Some("Scalars:scalars".into())
        );
        Arc::make_mut(&mut view.settings)["$entities"]["ViewContents/overrides/signal/visualizers/active"]
            ["VisualizerInstruction"]["component_map"][0]["selector"] = json!(".nested");
        assert!(view.state_component_binding(&"/signal".into()).is_err());
        Ok(())
    }
}
#[cfg(test)]
#[test]
fn actual_sdk_mapped_scalar_state_membership_and_original_value_preview() -> anyhow::Result<()> {
    use re_sdk_types::{
        archetypes as a,
        blueprint::{archetypes as b, components as bc, encodings as be},
    };
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("mapped_state").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log("/signal", &a::Scalars::new([1.5, -2.0]))?;
    let (bp, bmem) = re_sdk::RecordingStreamBuilder::new("mapped_state")
        .blueprint()
        .memory()?;
    let instruction = bc::VisualizerInstructionId::new_deterministic(&"/signal".into(), 0);
    let id = re_sdk_types::encodings::Uuid::random();
    let path = format!("/view/{id}");
    bp.log_static(
        path.clone(),
        &b::ViewBlueprint::new("StateTimeline").with_space_origin("/"),
    )?;
    bp.log_static(
        format!("{path}/ViewContents"),
        &b::ViewContents::new(["+ /signal"]),
    )?;
    let visualizers = format!("{path}/ViewContents/overrides/signal/visualizers");
    bp.log_static(
        visualizers.clone(),
        &b::ActiveVisualizers::new([instruction]),
    )?;
    bp.log_static(
        format!("{visualizers}/{instruction}"),
        &b::VisualizerInstruction::new("StateVisualizer").with_component_map([
            be::VisualizerComponentMapping::new_source_component(
                "StateChange:state",
                "Scalars:scalars",
            ),
        ]),
    )?;
    bp.log_static(
        format!("{visualizers}/{instruction}"),
        &a::StateConfiguration::new()
            .with_values(["1.5"])
            .with_labels(["Mapped scalar"])
            .with_colors([[12, 45, 178, 128]]),
    )?;
    bp.flush_blocking()?;
    let msgs = bmem.take();
    let blueprint_id = msgs[0].store_id().clone();
    rec.send_blueprint(
        msgs,
        re_log_msg::BlueprintActivationCommand {
            blueprint_id,
            make_active: true,
            make_default: true,
        },
    );
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|c| c.recording)
        .unwrap()
        .store_id;
    let blueprint = hub.recorded_blueprint(&store)?.unwrap();
    let view = blueprint.views.values().next().unwrap();
    assert_eq!(
        view.state_component_binding(&"/signal".into())?,
        Some("Scalars:scalars".into()),
        "{:#}",
        view.settings
    );
    let recording = &hub
        .recordings
        .iter()
        .find(|(id, _)| id.to_string() == store)
        .unwrap()
        .1;
    assert!(blueprint.memberships(&recording.db, false)?[&view.id].contains(&"/signal".into()));
    assert_eq!(
        view.categorical_instruction_settings(&"/signal".into())?
            .unwrap()["StateConfiguration"]["labels"],
        "Mapped scalar"
    );
    assert!(hub.state_timeline_source_available(&store, "/signal", Some("Scalars:scalars"))?);
    assert!(!hub.state_timeline_source_available(&store, "/signal", Some("Missing:component"))?);
    let panel = hub.state_timeline_window(
        &store,
        "frame",
        0,
        &[(
            3,
            "/signal".into(),
            view.state_component_binding(&"/signal".into())?,
        )],
        [0, 5],
        0,
        8,
    )?;
    assert_eq!(
        panel.groups[0].lanes[0].phases[0]
            .content
            .as_ref()
            .unwrap()
            .value,
        "1.5"
    );
    assert_eq!(
        panel.groups[0].lanes[1].phases[0]
            .content
            .as_ref()
            .unwrap()
            .value,
        "-2"
    );
    Ok(())
}
