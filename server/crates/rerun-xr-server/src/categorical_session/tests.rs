use super::*;
use re_sdk_types::{
    archetypes as a,
    encodings::{TensorBuffer, TensorData},
};
fn source() -> Result<(StoreHub, String)> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("categories_session").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "/states",
        &a::StateChange::new().with_state(["idle", "ready"]),
    )?;
    rec.log(
        "/bars",
        &a::BarChart::new(TensorData::new(
            vec![3],
            TensorBuffer::I32(vec![3, -2, 7].into()),
        )),
    )?;
    rec.set_time_sequence("frame", 10);
    rec.log("/states", &a::Clear::recursive())?;
    rec.log("/bars", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    Ok((hub, store))
}
#[test]
fn whole_source_to_scene_controls_membership_clear_and_legacy_gating() -> Result<()> {
    let (hub, store) = source()?;
    let mut client = ClientSession {
        multi_view: true,
        categories: State {
            states_enabled: true,
            bars_enabled: true,
            ..Default::default()
        },
        ..Default::default()
    };
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 0;
    let mut parts = Vec::new();
    extract(&mut client, &hub, &mut parts)?;
    assert_eq!(parts.len(), 2);
    assert!(parts.iter().any(|p| p["kind"] == "states"));
    let bars = parts.iter().find(|p| p["kind"] == "bars").unwrap();
    assert_eq!(
        bars["params"]["categorical"]["charts"][0]["reduced"]["bars"][1]["value"],
        -2.0
    );
    let states = parts.iter().find(|p| p["kind"] == "states").unwrap();
    let view = states["view_id"].as_u64().unwrap() as u32;
    let token = states["params"]["categorical"]["epoch"]
        .as_str()
        .unwrap()
        .to_owned();
    let reply = client.categorical_request(Request {
        view_id: view,
        epoch: token.clone(),
        controls: Controls {
            window: Some([2, 8]),
            ..Default::default()
        },
    })?;
    assert_eq!(reply[0]["type"], "categorical_view_ack");
    let original = client.categories.controls.clone();
    assert!(
        client
            .categorical_request(Request {
                view_id: view,
                epoch: "stale".into(),
                controls: Controls::default()
            })
            .is_err()
    );
    assert_eq!(
        serde_json::to_value(&original)?,
        serde_json::to_value(&client.categories.controls)?
    );
    assert!(
        client
            .categorical_request(Request {
                view_id: view,
                epoch: token.clone(),
                controls: Controls {
                    window: Some([8, 2]),
                    ..Default::default()
                }
            })
            .is_err()
    );
    parts.clear();
    extract(&mut client, &hub, &mut parts)?;
    let states = parts.iter().find(|p| p["kind"] == "states").unwrap();
    assert_eq!(states["params"]["categorical"]["window"], json!([2, 8]));
    client.subscribed.remove(&view);
    assert!(
        client
            .categorical_request(Request {
                view_id: view,
                epoch: token,
                controls: Controls::default()
            })
            .is_err()
    );
    parts.clear();
    extract(&mut client, &hub, &mut parts)?;
    assert!(parts.iter().all(|p| p["view_id"] != view));
    client.time = 10;
    parts.clear();
    extract(&mut client, &hub, &mut parts)?;
    let bars = parts.iter().find(|p| p["kind"] == "bars").unwrap();
    assert!(
        bars["params"]["categorical"]["charts"]
            .as_array()
            .unwrap()
            .is_empty()
    );
    client.categories.states_enabled = false;
    client.categories.bars_enabled = false;
    parts.clear();
    extract(&mut client, &hub, &mut parts)?;
    assert!(parts.is_empty());
    Ok(())
}
#[test]
fn recorded_viewport_and_visible_data_ranges_are_independent_and_exact() -> Result<()> {
    let t = 1_792_330_155_551_222_001i64;
    let settings = json!({"TimeAxis":{"view_range":{"start":{"CursorRelative":-20},"end":{"CursorRelative":20}}},"VisibleTimeRanges":{"ranges":{"timeline":"capture","range":{"start":{"Absolute":t-5},"end":{"Absolute":t+7}}}}});
    assert_eq!(
        recorded_window(&settings, "capture", t, [i64::MIN, i64::MAX])?,
        Some([t - 20, t + 20])
    );
    assert_eq!(
        recorded_visible_window(&settings, "capture", t, [i64::MIN, i64::MAX])?,
        Some([t - 5, t + 7])
    );
    let settings = json!({"VisualBounds2D":{"range":{"x_range":[-2.0,8.0],"y_range":[-3.0,12.0]}},"PlotLegend":{"visible":false,"corner":"LeftTop"}});
    let (x, y, legend, corner) = bar_presentation(&settings, &Controls::default())?;
    assert_eq!(x, Some([-2.0, 8.0]));
    assert_eq!(y, Some([-3.0, 12.0]));
    assert!(!legend);
    assert_eq!(corner, 1);
    assert!(
        bar_presentation(
            &settings,
            &Controls {
                fit: true,
                ..Default::default()
            }
        )?
        .0
        .is_none()
    );
    Ok(())
}

#[test]
fn grouped_panel_selection_uses_original_source_and_rejects_noninteractive_members() -> Result<()> {
    let (hub, store) = source()?;
    let mut client = ClientSession::default();
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 0;
    client.selection_enabled = true;
    client.subscribed = HashSet::from([0]);
    let state = client.entities["/states"];
    let bars = client.entities["/bars"];
    let mut part = json!({"view_id":0,"entity_idx":state,"kind":"states","blob_ids":[],"params":{"entity_path":"/states","view_origin":"/","rate_class":"states","categorical":{"groups":[{"entity_idx":state},{"entity_idx":bars}],"non_interactive_sources":[]}}});
    client.scene_parts = client.scene_parts.prepare(vec![part.clone()], None)?.into();
    let make = || crate::selection_session::Select {
        request_id: 1,
        offer_id: None,
        view_id: 0,
        entity_idx: bars,
        entity_path: "/bars".into(),
        space_origin: Some("/".into()),
        sample_time: 0,
        hit: None,
        rate_class: None,
    };
    client.validate_selection_offer(&make())?;
    let reply = client.selection(&hub, make())?;
    assert_eq!(reply["entity_path"], "/bars");
    assert!(!reply["components"].as_array().unwrap().is_empty());
    assert!(
        reply["rate"].is_null(),
        "Series sources must not expose fictional geometry rate overrides"
    );
    part["params"]["categorical"]["non_interactive_sources"] = json!([bars]);
    client.scene_parts = client.scene_parts.prepare(vec![part], None)?.into();
    assert!(client.validate_selection_offer(&make()).is_err());
    assert!(client.selection(&hub, make()).is_err());
    Ok(())
}

#[test]
fn control_conversion_errors_reject_candidate_instead_of_replacing_valid_canvas() -> Result<()> {
    let (hub, store) = source()?;
    let mut client = ClientSession {
        multi_view: true,
        categories: State {
            states_enabled: true,
            bars_enabled: true,
            ..Default::default()
        },
        ..Default::default()
    };
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 0;
    let mut valid = Vec::new();
    extract(&mut client, &hub, &mut valid)?;
    let view = valid.iter().find(|p| p["kind"] == "states").unwrap()["view_id"]
        .as_u64()
        .unwrap() as u32;
    client.scene_parts = client.scene_parts.prepare(valid.clone(), None)?.into();
    let mut beyond = client.clone();
    let (class, paths, settings) = members(&beyond, view)?;
    let token = epoch(
        &beyond,
        recorded_views::delivery_view(view),
        &class,
        &paths,
        &settings,
    )?;
    assert!(
        beyond
            .categorical_request(Request {
                view_id: view,
                epoch: token,
                controls: Controls {
                    lane_offset: 8192,
                    ..Default::default()
                }
            })
            .is_err()
    );
    let mut candidate = client.clone();
    candidate
        .layout
        .as_mut()
        .unwrap()
        .data_views
        .iter_mut()
        .find(|v| v.view_id == view)
        .unwrap()
        .settings["$state_component"] = json!("Missing:component");
    // Initial unsupported recordings retain a visible diagnostic. A user control
    // transaction must instead fail and leave the committed model unchanged.
    let mut diagnostic = Vec::new();
    extract(&mut candidate, &hub, &mut diagnostic)?;
    assert!(diagnostic.iter().any(|p| p["kind"] == "panel_diagnostic"));
    let (class, paths, settings) = members(&candidate, view)?;
    let epoch = epoch(
        &candidate,
        recorded_views::delivery_view(view),
        &class,
        &paths,
        &settings,
    )?;
    candidate.categorical_request(Request {
        view_id: view,
        epoch,
        controls: Controls {
            window: Some([0, 5]),
            ..Default::default()
        },
    })?;
    assert!(extract(&mut candidate, &hub, &mut Vec::new()).is_err());
    let mut unchanged = Vec::new();
    extract(&mut client, &hub, &mut unchanged)?;
    assert_eq!(unchanged, valid);
    assert!(client.categories.controls.is_empty());
    Ok(())
}

#[test]
fn panning_from_a_valid_late_lane_page_clamps_after_source_cardinality_shrinks() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("shrinking_state_lanes").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "/state",
        &a::StateChange::new().with_state((0..33).map(|i| format!("lane{i}"))),
    )?;
    rec.set_time_sequence("frame", 100);
    rec.log("/state", &a::StateChange::single("only lane zero"))?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|c| c.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession {
        multi_view: true,
        categories: State {
            states_enabled: true,
            ..Default::default()
        },
        ..Default::default()
    };
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 0;
    let mut parts = Vec::new();
    extract(&mut client, &hub, &mut parts)?;
    let view = parts[0]["view_id"].as_u64().unwrap() as u32;
    let token = parts[0]["params"]["categorical"]["epoch"]
        .as_str()
        .unwrap()
        .to_owned();
    client.scene_parts = client.scene_parts.prepare(parts, None)?.into();
    client.categorical_request(Request {
        view_id: view,
        epoch: token.clone(),
        controls: Controls {
            window: Some([-1, 1]),
            lane_offset: 32,
            ..Default::default()
        },
    })?;
    let mut page = Vec::new();
    extract(&mut client, &hub, &mut page)?;
    assert_eq!(page[0]["params"]["categorical"]["lane_offset"], 32);
    client.scene_parts = client.scene_parts.prepare(page, None)?.into();
    client.categorical_request(Request {
        view_id: view,
        epoch: token,
        controls: Controls {
            window: Some([101, 105]),
            lane_offset: 32,
            ..Default::default()
        },
    })?;
    let mut shrunk = Vec::new();
    extract(&mut client, &hub, &mut shrunk)?;
    assert_eq!(shrunk[0]["params"]["categorical"]["total_lanes"], 1);
    assert_eq!(shrunk[0]["params"]["categorical"]["lane_offset"], 0);
    assert_eq!(
        shrunk[0]["params"]["categorical"]["groups"][0]["lanes"][0]["source_instance"],
        0
    );
    Ok(())
}
