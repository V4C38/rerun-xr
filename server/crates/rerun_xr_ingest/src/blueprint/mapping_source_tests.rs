use super::{mapping_query::MappedSource, mappings::Binding};
use anyhow::{Context, Result};
use std::collections::BTreeMap;
fn fixture() -> Result<(crate::StoreHub, String)> {
    let mut hub = crate::StoreHub::default();
    for message in super::mapping_fixture::messages()? {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|c| c.recording)
        .context("recording")?
        .store_id;
    Ok((hub, store))
}
#[test]
fn original_sdk_multiple_state_instructions_selectors_defaults_override_clear_reverse() -> Result<()>
{
    let (hub, store) = fixture()?;
    let blueprint = hub.recorded_blueprint(&store)?.context("blueprint")?;
    let view = blueprint
        .views
        .values()
        .find(|v| v.class_identifier == "StateTimeline")
        .context("state view")?;
    let slots = view.mapping_instructions(&"/sensors/points".into())?;
    assert_eq!(slots.len(), 4);
    let mut groups = Vec::new();
    for slot in slots {
        let instruction = slot.instruction.context("valid SDK instruction")?;
        let is_default = matches!(instruction.mappings["StateChange:state"], Binding::Default);
        let is_override = matches!(instruction.mappings["StateChange:state"], Binding::Override);
        let mapped = MappedSource {
            blueprint: blueprint.clone(),
            view_id: view.id,
            instruction: instruction.clone(),
        };
        let mappings = BTreeMap::from([("/sensors/points".into(), mapped)]);
        let query = || {
            hub.state_timeline_window_with_mappings(
                &store,
                "frame",
                15,
                &[(7, "/sensors/points".into(), None)],
                [-1, 20],
                0,
                8,
                &BTreeMap::new(),
                &BTreeMap::new(),
                &mappings,
            )
        };
        let panel = query()?;
        assert_eq!(panel.groups.len(), 1);
        let group = &panel.groups[0];
        assert_eq!(group.entity_idx, 7);
        assert_eq!(group.entity_path, "/sensors/points");
        assert_eq!(
            group.instruction_id.as_deref(),
            Some(instruction.id.as_str())
        );
        assert_eq!(
            serde_json::to_value(query()?)?,
            serde_json::to_value(&panel)?
        );
        if is_default || is_override {
            assert!(group.static_data);
            assert_eq!(group.lanes.len(), 1);
            assert_eq!(group.lanes[0].phases.len(), 2);
            let phase = &group.lanes[0].phases[0];
            assert_eq!((phase.start, phase.end), (-1, 10));
            assert_eq!(phase.source_end, Some(10));
            assert!(group.lanes[0].phases[1].content.is_none());
            assert_eq!(phase.source_start, None);
            assert_eq!(
                phase.content.as_ref().unwrap().value,
                if is_default { "900" } else { "800" }
            );
            let source = &group.component_sources["StateChange:state"];
            assert_eq!(source.source_store_id, blueprint.store_id.to_string());
            assert_eq!(
                phase.source_row_id.as_deref(),
                Some(source.source_row_id.as_str())
            );
        } else {
            assert_eq!(group.lanes.len(), 2);
            let phases = &group.lanes[0].phases;
            assert_eq!(
                phases.iter().map(|p| p.source_start).collect::<Vec<_>>(),
                vec![None, Some(0), Some(5), Some(10), Some(15)]
            );
            assert!(phases[3].content.is_none());
            assert!(phases[0].source_static);
            assert_eq!(phases[0].content.as_ref().unwrap().value, "900");
            assert!(!group.static_data);
            assert_eq!(
                group.lanes[1]
                    .phases
                    .iter()
                    .map(|p| p.source_start)
                    .collect::<Vec<_>>(),
                vec![Some(0), Some(5), Some(10), Some(15)],
                "missing default instance must remain a leading gap"
            );

            assert_eq!(
                group.component_sources["StateChange:state"].origin,
                "recording"
            );
            assert_eq!(
                group.component_sources["StateChange:state"].source_component,
                "sensor:axes"
            );
            assert_eq!(
                group.fallback_component_sources["StateChange:state"].origin,
                "view_default"
            );
            assert_eq!(
                group.fallback_component_sources["StateChange:state"].source_time,
                None
            );

            let x = group.selector.as_deref() == Some(".x");
            assert_eq!(
                phases[1].content.as_ref().unwrap().rgba,
                if x {
                    [220, 80, 100, 255]
                } else {
                    [60, 180, 210, 255]
                },
                "instruction-scoped configuration was lost"
            );
            assert_eq!(
                phases[1].content.as_ref().unwrap().value,
                if x { "1" } else { "10" }
            );
            assert_eq!(
                phases[4].content.as_ref().unwrap().value,
                if x { "5" } else { "50" }
            );
            assert!(phases.iter().all(|p| {
                p.source_row_id
                    .as_deref()
                    .is_some_and(|id| id.starts_with("row_"))
            }));
        }
        groups.push(group.clone());
    }
    assert_eq!(groups.iter().map(|g| g.lanes.len()).sum::<usize>(), 6);
    assert_eq!(
        groups.iter().filter(|g| g.entity_idx == 7).count(),
        4,
        "instruction identity must not invent source entities"
    );
    Ok(())
}
#[test]
fn original_sdk_bar_replacements_keep_sensor_and_blueprint_row_provenance() -> Result<()> {
    let (hub, store) = fixture()?;
    let blueprint = hub.recorded_blueprint(&store)?.context("blueprint")?;
    let view = blueprint
        .views
        .values()
        .find(|v| v.class_identifier == "BarChart")
        .context("bar view")?;
    let members = blueprint.memberships(
        &hub.recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .unwrap()
            .1
            .db,
        false,
    )?;
    assert!(members[&view.id].contains(&"/sensors/tensor".into()));
    let slots = view.mapping_instructions(&"/sensors/tensor".into())?;
    assert_eq!(slots.len(), 2);
    for slot in slots {
        let instruction = slot.instruction.context("valid bar instruction")?;
        let is_default = matches!(instruction.mappings["BarChart:values"], Binding::Default);
        let context = MappedSource {
            blueprint: blueprint.clone(),
            view_id: view.id,
            instruction: instruction.clone(),
        };
        let charts = hub.bar_charts_at_with_mappings(
            &store,
            "frame",
            5,
            &[(9, "/sensors/tensor".into())],
            None,
            640,
            &BTreeMap::new(),
            &BTreeMap::from([("/sensors/tensor".into(), context)]),
        )?;
        assert_eq!(charts.len(), 1);
        let chart = &charts[0];
        assert_eq!(chart.entity_idx, 9);
        assert_eq!(
            chart.instruction_id.as_deref(),
            Some(instruction.id.as_str())
        );
        assert_eq!(chart.source_value_count, 3);
        let origin = &chart.component_sources["BarChart:values"];
        assert_eq!(chart.source_row_id, origin.source_row_id);
        assert_eq!(
            origin.source_store_id,
            if is_default {
                blueprint.store_id.to_string()
            } else {
                store.clone()
            }
        );
        assert_eq!(
            origin.source_component,
            if is_default {
                "BarChart:values"
            } else {
                "Tensor:data"
            }
        );
        assert_eq!(
            chart.reduced.bars[0].value,
            if is_default { 9. } else { 3. }
        );
        assert_eq!(
            chart.component_sources["BarChart:widths"].source_component,
            "Scalars:scalars"
        );
        assert_eq!(
            chart.component_sources["BarChart:widths"].source_time,
            Some(5)
        );
    }
    Ok(())
}

#[test]
fn optional_missing_field_has_no_invented_rows_and_preserves_static_fallback_clear() -> Result<()> {
    let (hub, store) = fixture()?;
    let blueprint = hub.recorded_blueprint(&store)?.context("blueprint")?;
    let view = blueprint
        .views
        .values()
        .find(|v| v.class_identifier == "StateTimeline")
        .context("state view")?;
    let mut instruction = view
        .mapping_instructions(&"/sensors/points".into())?
        .into_iter()
        .next()
        .context("slot")?
        .instruction
        .context("instruction")?;
    instruction.mappings.insert(
        "StateChange:state".into(),
        Binding::SourceComponent {
            component: "sensor:axes".into(),
            selector: ".missing?".into(),
        },
    );
    let mapped = MappedSource {
        blueprint: blueprint.clone(),
        view_id: view.id,
        instruction,
    };
    let result = hub.state_timeline_window_with_mappings(
        &store,
        "frame",
        15,
        &[(7, "/sensors/points".into(), None)],
        [-1, 20],
        0,
        8,
        &BTreeMap::new(),
        &BTreeMap::new(),
        &BTreeMap::from([("/sensors/points".into(), mapped)]),
    )?;
    let group = &result.groups[0];
    assert!(group.static_data);
    assert_eq!(group.lanes.len(), 1);
    let phases = &group.lanes[0].phases;
    assert_eq!(phases.len(), 2);
    assert_eq!(phases[0].source_start, None);
    assert!(phases[0].source_static);
    assert_eq!(phases[0].content.as_ref().context("default")?.value, "900");
    assert_eq!(phases[0].end, 10);
    assert!(phases[1].content.is_none());
    Ok(())
}

#[test]
fn explicit_state_mapping_admits_raw_only_schema_without_fabricating_archetypes() -> Result<()> {
    let mut hub = crate::StoreHub::default();
    for message in super::mapping_fixture::messages_raw_only()? {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .context("recording")?
        .store_id;
    let blueprint = hub.recorded_blueprint(&store)?.context("blueprint")?;
    let view = blueprint
        .views
        .values()
        .find(|v| v.class_identifier == "StateTimeline")
        .context("state view")?;
    let recording = hub
        .recordings
        .iter()
        .find(|(id, _)| id.to_string() == store)
        .context("recording db")?
        .1;
    let membership = blueprint.memberships(&recording.db, false)?;
    assert!(membership[&view.id].contains(&"/sensors/points".into()));
    let source = recording.source_descriptors(&"/sensors/points".into());
    assert!(
        source.iter().all(|d| d.archetype.is_none()),
        "Fixture must genuinely be raw-only"
    );
    Ok(())
}
