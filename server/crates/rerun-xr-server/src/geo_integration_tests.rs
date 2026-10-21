use super::*;
use re_sdk_types::{archetypes as a, components as c};
const BASE: i64 = 1_792_330_155_551_222_001;
fn fixture() -> Result<(StoreHub, String)> {
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("geo_protocol_fixture_SYNTHETIC").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/geo/archive",
        &a::GeoPoints::from_lat_lon([[55.1234567890123, 12.9876543210987]])
            .with_radii([c::Radius::new_ui_points(3.)]),
    )?;
    for (i, p) in [[10., 179.9], [10., -179.9], [11., -178.9]]
        .into_iter()
        .enumerate()
    {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                BASE + i as i64 * 1_000_000_000,
            ),
        );
        rec.log(
            "/geo/moving",
            &a::GeoPoints::from_lat_lon([p]).with_radii([c::Radius::new_ui_points(7.)]),
        )?;
    }
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .unwrap()
        .store_id;
    Ok((hub, store))
}
fn client(hub: &StoreHub, store: &str) -> Result<ClientSession> {
    let mut client = ClientSession {
        multi_view: true,
        entity_attachments: true,
        wire_minor: 1,
        ..Default::default()
    };
    client.geo.enabled = true;
    client.activate(hub, store.into())?;
    Ok(client)
}
#[test]
fn geo_source_to_scene_native_rows_viewport_partial_and_rollback() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut client = client(&hub, &store)?;
    let frames = client.scene(&mut hub)?;
    let payload = frames
        .iter()
        .find(|f| f["type"] == "geo")
        .context("No geo output")?;
    ensure!(
        payload["source_reason"].is_null(),
        "Source conversion failed: {payload}"
    );
    let view = payload["view_id"].as_u64().unwrap() as u32;
    assert_eq!(
        client
            .layout
            .as_ref()
            .unwrap()
            .data_views
            .iter()
            .filter(|v| v.class == "Map")
            .map(|v| v.view_id)
            .collect::<HashSet<_>>()
            .len(),
        1
    );
    let moving = client.entities["/geo/moving"];
    let original = payload["features"]
        .as_array()
        .unwrap()
        .iter()
        .find(|f| f["entity_idx"] == moving)
        .unwrap();
    assert_eq!(original["sample_time"], BASE);
    let row = original["source_row_id"].clone();
    let signature = payload["feature_revision"].clone();
    let update = client.geo.request(
        &geo_session::Request {
            view_id: view,
            center: [10., 179.9],
            zoom: 3.5,
            request_id: 1,
            reset: false,
        },
        &client.subscribed,
    )?;
    assert_eq!(update.len(), 1);
    assert!(update[0].get("features").is_none());
    assert_eq!(update[0]["feature_revision"], signature);
    let previous = serde_json::to_value(&**client.geo.payloads.get(&view).unwrap())?;
    assert!(
        client
            .geo
            .request(
                &geo_session::Request {
                    view_id: view,
                    center: [91., 0.],
                    zoom: 3.5,
                    request_id: 2,
                    reset: false
                },
                &client.subscribed
            )
            .is_err()
    );
    assert_eq!(
        serde_json::to_value(&**client.geo.payloads.get(&view).unwrap())?,
        previous
    );
    client.time = BASE + 2_000_000_000;
    let later = client.scene(&mut hub)?;
    assert!(
        later
            .iter()
            .any(|f| f["type"] == "geo" && f.get("features").is_some())
    );
    client.time = BASE;
    let repeated = client.scene(&mut hub)?;
    let p = repeated.iter().find(|f| f["type"] == "geo").unwrap();
    assert_eq!(p["feature_revision"], signature);
    assert_eq!(
        p["features"]
            .as_array()
            .unwrap()
            .iter()
            .find(|f| f["entity_idx"] == moving)
            .unwrap()["source_row_id"],
        row
    );
    assert_eq!(p["center"], json!([10., 179.9]));
    client.subscribed.remove(&view);
    let hidden = client.scene(&mut hub)?;
    assert!(hidden.iter().all(|f| f["type"] != "geo"));
    assert!(client.geo.payloads.is_empty());
    assert!(client.geo.encoded.is_empty());
    Ok(())
}
#[test]
fn geo_caps_are_transactional_and_minor0_never_implicitly_enabled() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut client = client(&hub, &store)?;
    client.budget(Some(json!({"geo":3})), None)?;
    let frames = client.scene(&mut hub)?;
    assert_eq!(
        frames.iter().find(|f| f["type"] == "scene").unwrap()["class_rates"]["geo"],
        3
    );
    assert!(
        client
            .budget(Some(json!({"geo":6,"points":1})), None)
            .is_err()
    );
    assert_eq!(client.geo.cap, 3);
    assert_eq!(client.cap, 10);
    let mut legacy = ClientSession::default();
    legacy.activate(&hub, store)?;
    assert!(legacy.scene(&mut hub)?.iter().all(|f| f["type"] != "geo"));
    assert!(!legacy.geo.enabled);
    Ok(())
}
#[test]
fn geo_prepared_source_preserves_newer_viewport_delivery_without_replacing_features() -> Result<()>
{
    let (mut hub, store) = fixture()?;
    let mut client = client(&hub, &store)?;
    client.scene(&mut hub)?;
    let view = *client.geo.payloads.keys().next().unwrap();
    let mut pending = client.clone();
    pending.time = BASE + 2_000_000_000;
    pending.scene(&mut hub)?;
    let expected = pending.geo.payloads[&view].feature_revision;
    client.geo.request(
        &geo_session::Request {
            view_id: view,
            center: [-10., -170.],
            zoom: 8.25,
            request_id: 99,
            reset: false,
        },
        &client.subscribed,
    )?;
    pending.geo.inherit(&client.geo)?;
    assert_eq!(pending.geo.payloads[&view].center, [-10., -170.]);
    assert_eq!(pending.geo.payloads[&view].feature_revision, expected);
    assert!(
        pending
            .geo
            .messages()?
            .iter()
            .any(|f| f.get("features").is_some())
    );
    Ok(())
}
#[test]
#[ignore = "Authentic NOAA corpus: set RERUN_XR_GEO_CORPUS to the converted original-data recording"]
fn authentic_noaa_original_bits_and_recorded_map_settings() -> Result<()> {
    let path = PathBuf::from(
        std::env::var_os("RERUN_XR_GEO_CORPUS").context("Authentic corpus path required")?,
    );
    let reference: Value = serde_json::from_slice(&std::fs::read(
        path.parent().unwrap().join("source-reference.json"),
    )?)?;
    let mut hub = rerun_xr_ingest::open_rrd(&path)?;
    let store = hub
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .unwrap()
        .store_id;
    let mut client = client(&hub, &store)?;
    client.recorded_blueprints = true;
    client.layout = None;
    client.activate(&hub, store.clone())?;
    let rows = reference["positions"].as_array().unwrap();
    for index in [0, 17, 33, 2, 33, 0] {
        client.time = rows[index]["t"].as_str().unwrap().parse()?;
        let frames = client.scene(&mut hub)?;
        let payload = frames
            .iter()
            .find(|f| f["type"] == "geo")
            .context("Recorded Map missing geo message")?;
        ensure!(payload["source_reason"].is_null(), "{payload}");
        let id = client.entities["/original/current_position"];
        let point = payload["features"]
            .as_array()
            .unwrap()
            .iter()
            .find(|f| f["entity_idx"] == id)
            .unwrap();
        assert_eq!(point["sample_time"].as_i64(), Some(client.time));
        for axis in 0..2 {
            let expected = rows[index]["latlon_f64_bits"][axis].as_str().unwrap();
            let actual = point["latlon"][0][axis]
                .as_f64()
                .unwrap()
                .to_le_bytes()
                .iter()
                .map(|b| format!("{b:02x}"))
                .collect::<String>();
            assert_eq!(&actual, expected);
        }
        assert_eq!(payload["zoom"], 3.5);
        assert_eq!(payload["requested_provider"], "OpenStreetMap");
        assert_eq!(
            payload["features"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|f| f["entity_idx"] == client.entities["/original/observations"])
                .count(),
            34
        );
    }
    Ok(())
}

#[test]
fn geo_fractional_camera_motion_keeps_physical_tile_jobs_and_updates_only_presentation()
-> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut c = client(&hub, &store)?;
    c.scene(&mut hub)?;
    let id = *c.geo.payloads.keys().next().unwrap();
    c.geo.request(
        &geo_session::Request {
            view_id: id,
            center: [0., 0.],
            zoom: 3.,
            request_id: 1,
            reset: false,
        },
        &c.subscribed,
    )?;
    let first = c.geo.payloads[&id].clone();
    let key = first.tile_key()?;
    let revision = first.feature_revision;
    for i in 1..=30 {
        c.geo.request(
            &geo_session::Request {
                view_id: id,
                center: [0., i as f64 * 0.000001],
                zoom: 3.,
                request_id: i + 1,
                reset: false,
            },
            &c.subscribed,
        )?;
        assert_eq!(c.geo.payloads[&id].tile_key()?, key);
        assert_eq!(c.geo.payloads[&id].feature_revision, revision);
    }
    assert_ne!(
        c.geo.payloads[&id].viewport_revision,
        first.viewport_revision
    );
    Ok(())
}

#[test]
fn geo_source_diagnostics_obey_utf8_wire_bound_without_splitting_scalars() {
    let source = "🗺️".repeat(2000);
    let reason = geo_session::bounded_reason(source);
    assert!(reason.len() <= 2048);
    assert!(reason.ends_with('…'));
    assert!(reason.is_char_boundary(reason.len()));
}

#[test]
fn geo_group_members_keep_source_identity_and_per_source_geo_rate_controls() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut c = client(&hub, &store)?;
    c.selection_enabled = true;
    c.scene(&mut hub)?;
    let archive = c.entities["/geo/archive"];
    let moving = c.entities["/geo/moving"];
    let parts = c.scene_parts.values();
    assert_eq!(
        selection_session::available_classes(&parts, archive),
        vec!["geo"]
    );
    assert_eq!(
        selection_session::available_classes(&parts, moving),
        vec!["geo"]
    );
    let result = c.source_rate(selection_session::Rate {
        request_id: 71,
        entity_idx: moving,
        rate_class: "geo".into(),
        hz: Some(2),
    })?;
    assert_eq!(result["effective_hz"], 2);
    assert_eq!(c.entity_rates.desired("/geo/archive", "geo"), None);
    assert_eq!(c.entity_rates.desired("/geo/moving", "geo"), Some(2));
    Ok(())
}

#[test]
fn geo_recent_viewport_controls_evict_hidden_views_without_losing_active_intent() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut c = client(&hub, &store)?;
    c.scene(&mut hub)?;
    let original = *c.geo.payloads.keys().next().unwrap();
    let other = original + 100;
    let mut second = (*c.geo.payloads[&original]).clone();
    second.view_id = other;
    c.geo.payloads.insert(other, Arc::new(second));
    c.subscribed.insert(other);
    let viewport = rerun_xr_geo::projection::Viewport::checked([0., 0.], 3.)?;
    c.geo
        .controls
        .insert(original, geo_session::Control { viewport, id: 0 });
    for i in 1..64 {
        c.geo.controls.insert(
            u32::MAX - i,
            geo_session::Control {
                viewport,
                id: u64::from(i),
            },
        );
    }
    c.geo.request(
        &geo_session::Request {
            view_id: other,
            center: [1., 2.],
            zoom: 4.,
            request_id: 100,
            reset: false,
        },
        &c.subscribed,
    )?;
    assert_eq!(c.geo.controls.len(), 64);
    assert!(c.geo.controls.contains_key(&original));
    assert!(c.geo.controls.contains_key(&other));
    assert!(!c.geo.controls.contains_key(&(u32::MAX - 1)));
    Ok(())
}

#[test]
fn geo_committed_hide_and_rapid_reactivation_resend_original_feature_array() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut committed = client(&hub, &store)?;
    committed.scene(&mut hub)?;
    let view = *committed.geo.payloads.keys().next().unwrap();
    let original = committed.geo.payloads[&view].features.clone();
    let subscribe = |client: &mut ClientSession, views: Vec<u32>| {
        control_request::apply(
            client,
            Request::Subscribe {
                views,
                active_tabs: Default::default(),
                visibility: Default::default(),
            },
            &hub,
            &video_session::VideoSessions::default(),
        )
    };
    // ACK retirement is immediate; do not wait for a replacement source scene.
    let mut hidden = committed.clone();
    subscribe(&mut hidden, Vec::new())?;
    assert!(hidden.geo.payloads.is_empty());
    hidden.geo.inherit(&committed.geo)?;
    assert!(
        hidden.geo.messages()?.is_empty(),
        "publish inheritance revived a hidden epoch"
    );
    // A queued reopen must not inherit an old acknowledgement from the still-active committed scene.
    let mut rapid = hidden.clone();
    subscribe(&mut rapid, vec![view])?;
    paging_session::inherit_delivery(&mut rapid, &committed);
    rapid.scene(&mut hub)?;
    rapid.geo.inherit(&committed.geo)?;
    let frames = rapid.geo.messages()?;
    let full = frames
        .iter()
        .find(|frame| frame["type"] == "geo")
        .context("reopen did not resend source")?;
    assert_eq!(full["features"], serde_json::to_value(&original)?);
    // Also exercise reactivation after the empty source scene has committed.
    let mut completed_hidden = committed.clone();
    control_request::apply(
        &mut completed_hidden,
        Request::Subscribe {
            views: Vec::new(),
            active_tabs: Default::default(),
            visibility: Default::default(),
        },
        &hub,
        &video_session::VideoSessions::default(),
    )?;
    completed_hidden.scene(&mut hub)?;
    completed_hidden.geo.inherit(&committed.geo)?;
    let mut restored = completed_hidden.clone();
    control_request::apply(
        &mut restored,
        Request::Subscribe {
            views: vec![view],
            active_tabs: Default::default(),
            visibility: Default::default(),
        },
        &hub,
        &video_session::VideoSessions::default(),
    )?;
    paging_session::inherit_delivery(&mut restored, &completed_hidden);
    restored.scene(&mut hub)?;
    restored.geo.inherit(&completed_hidden.geo)?;
    assert!(
        restored
            .geo
            .messages()?
            .iter()
            .any(|frame| frame["features"] == serde_json::to_value(&original).unwrap())
    );
    Ok(())
}

#[test]
fn geo_queued_class_and_texture_limits_survive_committed_delivery_inheritance() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut committed = client(&hub, &store)?;
    committed.scene(&mut hub)?;
    let mut desired = committed.clone();
    desired.budget(
        Some(json!({"geo":2})),
        Some(json!({"max_texture_px":262144})),
    )?;
    assert_eq!(desired.geo.cap, 2);
    assert_eq!(desired.geo.pixel_limit, 65536);
    paging_session::inherit_delivery(&mut desired, &committed);
    assert_eq!(
        desired.geo.cap, 2,
        "delivery cache overwrote queued class intent"
    );
    assert_eq!(
        desired.geo.pixel_limit, 65536,
        "delivery cache overwrote queued texture quota"
    );
    let frames = desired.scene(&mut hub)?;
    desired.geo.inherit(&committed.geo)?;
    assert_eq!(desired.geo.cap, 2);
    assert_eq!(desired.geo.pixel_limit, 65536);
    assert_eq!(
        frames
            .iter()
            .find(|frame| frame["type"] == "scene")
            .unwrap()["class_rates"]["geo"],
        2
    );
    Ok(())
}
