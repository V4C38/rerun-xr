//! Complete categorical instruction aggregation; source IDs never become instruction IDs.
use super::*;
use rerun_xr_ingest::blueprint::{mapping_query::MappedSource, mappings::Binding};
struct Presentation {
    id: u32,
    path: String,
    mapped: Option<MappedSource>,
}
struct Prepared {
    presentations: Vec<Presentation>,
    diagnostics: Vec<Value>,
}
fn bounded_message(mut message: String) -> String {
    if message.len() > 4096 {
        let mut end = 4080;
        while !message.is_char_boundary(end) {
            end -= 1;
        }
        message.truncate(end);
        message.push_str("… [truncated]");
    }
    message
}
fn add_diagnostic(list: &mut Vec<Value>, value: Value) -> Result<()> {
    ensure!(list.len() < 64, "Mapping diagnostic allowance exceeded");
    let bytes = list
        .iter()
        .chain(std::iter::once(&value))
        .map(|d| {
            ["entity_path", "instruction_id", "message"]
                .iter()
                .map(|key| d[*key].as_str().map_or(0, str::len))
                .sum::<usize>()
        })
        .sum::<usize>();
    ensure!(bytes <= 65536, "Mapping diagnostic text allowance exceeded");
    list.push(value);
    Ok(())
}
fn prepare(
    client: &ClientSession,
    view: u32,
    class: &str,
    paths: &[(u32, String)],
) -> Result<Option<Prepared>> {
    if !client.categories.mappings_enabled {
        return Ok(None);
    }
    let Some(blueprint) = mapped_blueprint(client) else {
        return Ok(None);
    };
    let Some(source_view) = blueprint.views.get(&recorded_views::delivery_view(view)) else {
        return Ok(None);
    };
    if !paths.iter().any(|(_, path)| {
        source_view
            .entity_settings(&path.as_str().into())
            .is_some_and(|s| !s["ActiveVisualizers"].is_null())
    }) {
        return Ok(None);
    }
    let mut presentations = Vec::new();
    let mut diagnostics = Vec::new();
    let expected = if class == "StateTimeline" {
        "StateVisualizer"
    } else {
        "BarChart"
    };
    for (id, path) in paths {
        let explicit = source_view
            .entity_settings(&path.as_str().into())
            .is_some_and(|s| !s["ActiveVisualizers"].is_null());
        if !explicit {
            presentations.push(Presentation {
                id: *id,
                path: path.clone(),
                mapped: None,
            });
            continue;
        }
        for slot in source_view.mapping_instructions(&path.as_str().into())? {
            if let Some(message) = slot.diagnostic {
                add_diagnostic(
                    &mut diagnostics,
                    json!({"entity_idx":id,"entity_path":path,"instruction_id":slot.id,"message":bounded_message(message)}),
                )?;
            } else if let Some(instruction) = slot.instruction
                && instruction.visualizer == expected
            {
                presentations.push(Presentation {
                    id: *id,
                    path: path.clone(),
                    mapped: Some(MappedSource {
                        blueprint: blueprint.clone(),
                        view_id: source_view.id,
                        instruction,
                    }),
                });
            }
            ensure!(
                diagnostics.len() <= 64,
                "Mapping diagnostic allowance exceeded"
            );
            ensure!(
                presentations.len() <= if class == "StateTimeline" { 64 } else { 16 },
                "Active instruction presentation allowance exceeded"
            );
        }
    }
    Ok(Some(Prepared {
        presentations,
        diagnostics,
    }))
}
fn mappings(p: &Presentation) -> BTreeMap<String, MappedSource> {
    p.mapped.as_ref().map_or_else(BTreeMap::new, |m| {
        BTreeMap::from([(p.path.clone(), m.clone())])
    })
}
fn transient(error: &anyhow::Error) -> bool {
    error.is::<rerun_xr_ingest::paging::budget::PageAdmissionError>()
        || error.is::<rerun_xr_ingest::blueprint::mappings::MappingBusy>()
}
fn diagnostic(p: &Presentation, error: anyhow::Error) -> Value {
    json!({"entity_idx":p.id,"entity_path":p.path,"instruction_id":p.mapped.as_ref().map(|m|m.instruction.id.as_str()),"message":bounded_message(format!("{error:#}"))})
}
fn binding(p: &Presentation) -> Option<String> {
    p.mapped
        .as_ref()
        .and_then(|m| m.instruction.mappings.get("StateChange:state"))
        .and_then(|b| {
            if let Binding::SourceComponent { component, .. } = b {
                Some(component.clone())
            } else {
                None
            }
        })
}
fn state_page(
    client: &ClientSession,
    hub: &StoreHub,
    view: u32,
    prepared: &Prepared,
    window: [i64; 2],
    offset: usize,
) -> Result<Value> {
    let store = client.store.as_deref().context("No mapped recording")?;
    let mut groups = Vec::new();
    let mut diagnostics = prepared.diagnostics.clone();
    let mut total = 0usize;
    let mut delivered = 0usize;
    let mut phases = 0usize;
    let mut text = 0usize;
    for p in &prepared.presentations {
        let source = [(p.id, p.path.clone(), binding(p))];
        let paths = [(p.id, p.path.clone())];
        let ranges = visibility_ranges(client, view, &paths, hub)?;
        let styles = if p.mapped.is_some() {
            BTreeMap::new()
        } else {
            state_styles(client, view, &paths)?
        };
        match hub.state_timeline_window_with_mappings(
            store,
            &client.timeline,
            client.time,
            &source,
            window,
            offset.saturating_sub(total),
            (8 - delivered).max(1),
            &ranges,
            &styles,
            &mappings(p),
        ) {
            Ok(panel) => {
                total = total
                    .checked_add(panel.total_lanes)
                    .context("Mapped lane count overflow")?;
                ensure!(total <= 8192, "Mapped lane allowance exceeded");
                if delivered == 8 {
                    continue;
                }
                for group in panel.groups {
                    for lane in &group.lanes {
                        phases = phases
                            .checked_add(lane.phases.len())
                            .context("Mapped phase count overflow")?;
                        for phase in &lane.phases {
                            text = text
                                .checked_add(
                                    phase.source_row_id.as_ref().map_or(0, String::len)
                                        + phase
                                            .content
                                            .as_ref()
                                            .map_or(0, |c| c.value.len() + c.label.len()),
                                )
                                .context("Mapped text overflow")?;
                        }
                    }
                    ensure!(
                        phases <= 32768 && text <= 2 * 1024 * 1024,
                        "Mapped aggregate phase/text allowance exceeded"
                    );
                    delivered += group.lanes.len();
                    ensure!(delivered <= 8, "Mapped lane page exceeds allowance");
                    groups.push(group);
                }
            }
            Err(error) if transient(&error) => {
                return Err(error.context(format!(
                    "{} mapping instruction {:?}",
                    p.path,
                    p.mapped.as_ref().map(|m| m.instruction.id.as_str())
                )));
            }
            Err(error) => {
                add_diagnostic(&mut diagnostics, diagnostic(p, error))?;
                ensure!(
                    diagnostics.len() <= 64,
                    "Mapping diagnostic allowance exceeded"
                );
            }
        }
    }
    Ok(
        json!({"version":1,"window":window,"groups":groups,"lane_offset":offset,"total_lanes":total,"mapping_diagnostics":diagnostics}),
    )
}
#[allow(clippy::too_many_arguments)]
pub(super) fn render(
    client: &ClientSession,
    hub: &StoreHub,
    view: u32,
    class: &str,
    paths: &[(u32, String)],
    settings: &Value,
    controls: &mut Controls,
    pixels: usize,
) -> Result<Option<Value>> {
    let Some(prepared) = prepare(client, view, class, paths)? else {
        return Ok(None);
    };
    if class == "StateTimeline" {
        let (window, extent) = state_window(client, hub, &prepared, settings, controls)?;
        let mut page = state_page(
            client,
            hub,
            view,
            &prepared,
            window,
            controls.lane_offset as usize,
        )?;
        if page["total_lanes"].as_u64().unwrap_or(0) < u64::from(controls.lane_offset) {
            controls.lane_offset =
                page["total_lanes"].as_u64().unwrap_or(0).saturating_sub(1) as u32;
            page = state_page(
                client,
                hub,
                view,
                &prepared,
                window,
                controls.lane_offset as usize,
            )?;
        }
        page["source_extent"] = json!(extent);
        Ok(Some(page))
    } else {
        let (x, y, legend, corner) = bar_presentation(settings, controls)?;
        let mut charts = Vec::new();
        let mut diagnostics = prepared.diagnostics;
        let mut vertices = 0usize;
        for p in &prepared.presentations {
            let paths = [(p.id, p.path.clone())];
            let styles = if p.mapped.is_some() {
                BTreeMap::new()
            } else {
                bar_styles(client, view, &paths)?
            };
            match hub.bar_charts_at_with_mappings(
                client.store.as_deref().context("No mapped recording")?,
                &client.timeline,
                client.time,
                &paths,
                x,
                pixels,
                &styles,
                &mappings(p),
            ) {
                Ok(source) => {
                    vertices += source
                        .iter()
                        .map(|c| c.reduced.bars.len() * 4)
                        .sum::<usize>();
                    ensure!(
                        vertices <= 32768 && charts.len() + source.len() <= 16,
                        "Mapped chart geometry allowance exceeded"
                    );
                    charts.extend(source);
                }
                Err(error) if transient(&error) => {
                    return Err(error.context("Mapped chart scratch admission failed"));
                }
                Err(error) => {
                    add_diagnostic(&mut diagnostics, diagnostic(p, error))?;
                    ensure!(
                        diagnostics.len() <= 64,
                        "Mapping diagnostic allowance exceeded"
                    );
                }
            }
        }
        Ok(Some(
            json!({"version":1,"charts":charts,"x_range":x,"y_range":y,"legend":legend,"legend_corner":corner,"mapping_diagnostics":diagnostics}),
        ))
    }
}

fn state_window(
    client: &ClientSession,
    hub: &StoreHub,
    prepared: &Prepared,
    settings: &Value,
    controls: &Controls,
) -> Result<([i64; 2], Option<[i64; 2]>)> {
    let store = client.store.as_deref().context("No mapped recording")?;
    let mut extent: Option<[i64; 2]> = None;
    for p in &prepared.presentations {
        if p.mapped.as_ref().is_some_and(|m| {
            matches!(
                m.instruction.mappings.get("StateChange:state"),
                Some(Binding::Default | Binding::Override)
            )
        }) {
            continue;
        }
        if let Ok(Some(range)) = hub.state_timeline_extent(
            store,
            &client.timeline,
            &[(p.id, p.path.clone(), binding(p))],
        ) {
            extent = Some(extent.map_or(range, |old| [old[0].min(range[0]), old[1].max(range[1])]))
        }
    }
    let temporal = hub
        .timeline_info(store)?
        .iter()
        .any(|t| t.name == client.timeline && t.time_type == "temporal");
    let half = if temporal { 5_000_000_000i64 } else { 30 };
    let window = controls
        .window
        .or(recorded_window(
            settings,
            &client.timeline,
            client.time,
            extent.unwrap_or([i64::MIN, i64::MAX]),
        )?)
        .unwrap_or([
            client.time.saturating_sub(half),
            client.time.saturating_add(half),
        ]);

    Ok((window, extent))
}

/// Dependency descriptions use the same instruction/window resolver as extraction.
pub(super) fn page_requirements(
    client: &ClientSession,
    hub: &StoreHub,
) -> Result<Vec<super::MappingPageRequirement>> {
    if !client.visible || !client.categories.mappings_enabled {
        return Ok(vec![]);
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
        .map(|v| (v.view_id, v.class.clone()))
        .collect::<BTreeSet<_>>();
    ensure!(
        views.len() <= 24,
        "Mapped dependency view allowance exceeded"
    );
    let mut output = Vec::new();
    use re_sdk_types::{Archetype as _, archetypes as a};
    for (view, class) in views {
        let (_, paths, settings) = members(client, view)?;
        if !view_due(client, view, &class, &paths) {
            continue;
        }
        let Some(prepared) = prepare(client, view, &class, &paths)? else {
            continue;
        };
        let delivery = recorded_views::delivery_view(view);
        let expected = epoch(client, delivery, &class, &paths, &settings)?;
        let controls = client
            .categories
            .controls
            .get(&delivery)
            .filter(|(saved, _)| *saved == expected)
            .map(|(_, c)| c.clone())
            .unwrap_or_default();
        let window = if class == "StateTimeline" {
            Some(state_window(client, hub, &prepared, &settings, &controls)?.0)
        } else {
            None
        };
        let targets: BTreeSet<String> = if class == "StateTimeline" {
            a::StateConfiguration::all_components()
                .iter()
                .chain(a::StateChange::all_components().iter())
                .map(|d| d.component.to_string())
                .collect()
        } else {
            a::BarChart::all_components()
                .iter()
                .map(|d| d.component.to_string())
                .collect()
        };
        for p in prepared.presentations {
            if let Some(mapped) = p.mapped {
                output.push(super::MappingPageRequirement {
                    path: p.path,
                    instruction: mapped.instruction,
                    targets: targets.clone(),
                    state_window: window,
                });
            }
        }
        ensure!(
            output.len() <= 512,
            "Mapped dependency instruction allowance exceeded"
        );
    }
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn mapped_scene_preserves_original_sources_siblings_and_transactional_controls() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::blueprint::mapping_fixture::messages_with_diagnostic()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .context("recording")?
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            multi_view: true,
            recorded_blueprints: true,
            categories: State {
                states_enabled: true,
                bars_enabled: true,
                mappings_enabled: true,
                ..Default::default()
            },
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        client.time = 15;
        let mut parts = vec![];
        extract(&mut client, &hub, &mut parts)?;
        let states = parts
            .iter()
            .find(|p| p["kind"] == "states")
            .context("mapped states")?;
        let state_view = states["view_id"].as_u64().context("state view")? as u32;
        let data = &states["params"]["categorical"];
        assert_eq!(data["groups"].as_array().context("groups")?.len(), 4);
        assert_eq!(
            data["mapping_diagnostics"]
                .as_array()
                .context("diagnostics")?
                .len(),
            1
        );
        let source_id = client.entities["/sensors/points"];
        assert!(
            data["groups"]
                .as_array()
                .unwrap()
                .iter()
                .all(|g| g["entity_idx"] == source_id)
        );
        assert_eq!(data["total_lanes"], 6);
        let original = data.clone();
        let mut whole = client.clone();
        let frames = whole.scene(&mut hub)?;
        let scene = frames
            .iter()
            .find(|v| v["type"] == "scene")
            .context("whole recorded scene")?;
        let entries = scene["entities"].as_array().context("whole entities")?;
        let composed = entries
            .iter()
            .find(|v| v["kind"] == "states")
            .context("composed mapped states")?;
        assert_eq!(
            composed["params"]["categorical"]["groups"]
                .as_array()
                .context("composed groups")?
                .len(),
            4
        );
        assert_eq!(
            composed["view_id"], state_view,
            "worker alias must not escape delivery"
        );

        let epoch = data["epoch"].as_str().context("epoch")?.to_owned();
        let requirements = mapping_requirements(&client, &hub)?;
        assert_eq!(requirements.len(), 7);
        client.extraction_scope = Some(scene_parts::ExtractionScope::default());
        assert!(
            mapping_requirements(&client, &hub)?.is_empty(),
            "Nondue mappings must not page source rows"
        );
        assert!(
            !mapping_query_required(&client),
            "Nondue mappings must not reserve a working arena"
        );
        let mut nondue = vec![];
        extract(&mut client, &hub, &mut nondue)?;
        assert!(nondue.is_empty());
        client.extraction_scope = None;

        assert!(requirements.iter().any(|p| {
            p.targets.contains("StateChange:state")
                && p.instruction
                    .recording_dependencies(&p.targets)
                    .contains("sensor:axes")
        }));
        client.categorical_request(Request {
            view_id: state_view,
            epoch: epoch.clone(),
            controls: Controls {
                window: Some([2, 8]),
                ..Default::default()
            },
        })?;
        let saved = client.categories.controls.clone();
        let mut other_clock = client.clone();
        other_clock.timeline = "different-original-clock".into();
        assert!(
            other_clock
                .categorical_request(Request {
                    view_id: state_view,
                    epoch: epoch.clone(),
                    controls: Controls {
                        window: Some([2, 8]),
                        ..Default::default()
                    }
                })
                .is_err(),
            "Controls must belong to their original clock"
        );

        assert!(
            client
                .categorical_request(Request {
                    view_id: state_view,
                    epoch,
                    controls: Controls {
                        window: Some([8, 2]),
                        ..Default::default()
                    }
                })
                .is_err()
        );
        assert_eq!(
            serde_json::to_value(&saved)?,
            serde_json::to_value(&client.categories.controls)?
        );
        let mut after = vec![];
        extract(&mut client, &hub, &mut after)?;
        assert_eq!(
            after.iter().find(|p| p["kind"] == "states").unwrap()["params"]["categorical"]["window"],
            json!([2, 8])
        );
        client.categories.clear_controls();
        client.time = 0;
        let mut reverse = vec![];
        extract(&mut client, &hub, &mut reverse)?;
        client.time = 15;
        let mut repeated = vec![];
        extract(&mut client, &hub, &mut repeated)?;
        assert_eq!(
            repeated.iter().find(|p| p["kind"] == "states").unwrap()["params"]["categorical"],
            original
        );
        client.subscribed.remove(&state_view);
        let mut hidden = vec![];
        extract(&mut client, &hub, &mut hidden)?;
        assert!(hidden.iter().all(|p| p["view_id"] != state_view));
        assert!(
            mapping_requirements(&client, &hub)?
                .iter()
                .all(|p| p.state_window.is_none())
        );
        // Unnegotiated clients retain the explicit legacy diagnostic, never receive mapped fields.
        client.subscribed.insert(state_view);
        client.categories.mappings_enabled = false;
        let mut legacy = vec![];
        extract(&mut client, &hub, &mut legacy)?;
        assert!(legacy.iter().any(|p| p["kind"] == "panel_diagnostic"));
        assert!(
            legacy
                .iter()
                .all(|p| p["params"]["categorical"]["mapping_diagnostics"].is_null())
        );
        Ok(())
    }
}
