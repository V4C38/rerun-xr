//! Cross-layer regressions for protocol negotiation and source/visibility transitions.
use super::*;
use futures::StreamExt;
use tokio_tungstenite::{connect_async, tungstenite::Message as ClientMessage};
type Socket =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
const TOKEN: &str = "integration-test-token-long-enough";
async fn start(hub: StoreHub) -> Result<(String, tokio::task::JoinHandle<()>)> {
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: true,
        live: None,
        token: Arc::new(TOKEN.into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    Ok((uri, task))
}
async fn send(socket: &mut Socket, message: Value) -> Result<()> {
    socket
        .send(ClientMessage::Text(
            (serde_json::to_string(&message)? + "\n").into(),
        ))
        .await?;
    Ok(())
}
async fn receive(socket: &mut Socket, kind: &str) -> Result<Value> {
    for _ in 0..12 {
        let message = tokio::time::timeout(Duration::from_secs(10), socket.next())
            .await?
            .context("Session ended")??;
        let value: Value = serde_json::from_str(message.to_text()?)?;
        ensure!(value["type"] != "error", "Server error: {value}");
        if value["type"] == kind {
            return Ok(value);
        }
    }
    bail!("Missing {kind}")
}
fn sources(count: usize) -> Result<(StoreHub, Vec<String>)> {
    let mut hub = StoreHub::default();
    for index in 0..count {
        for message in rerun_xr_ingest::series::fixture(&format!("series_integration_{index}"))? {
            hub.ingest(&message)?;
        }
    }
    let ids = hub
        .catalog()
        .into_iter()
        .filter(|s| s.recording)
        .map(|s| s.store_id)
        .collect();
    Ok((hub, ids))
}
#[tokio::test]
async fn legacy_minor_with_multi_view_extension_has_graceful_legacy_scene() -> Result<()> {
    let (hub, _) = sources(1)?;
    let (uri, task) = start(hub).await?;
    let (mut socket, _) = connect_async(uri).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":0,"extensions":["multi_view","entity_attachments"],"ts_client":1})).await?;
    let hello = receive(&mut socket, "hello").await?;
    assert_eq!(hello["minor"], 0);
    assert!(
        !hello["extensions"]
            .as_array()
            .unwrap()
            .contains(&json!("multi_view"))
    );
    let scene = receive(&mut socket, "scene").await?;
    assert!(
        scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .all(|e| e["view_id"] == 0)
    );
    assert!(
        scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .any(|e| e["kind"] == "points")
    );
    task.abort();
    Ok(())
}
#[tokio::test]
async fn switching_source_while_hidden_restores_authoritative_new_source_views() -> Result<()> {
    let (hub, ids) = sources(2)?;
    let (uri, task) = start(hub).await?;
    let (mut socket, _) = connect_async(uri).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":1,"extensions":["multi_view","entity_attachments"],"ts_client":1})).await?;
    receive(&mut socket, "recordings").await?;
    send(
        &mut socket,
        json!({"type":"recording_request","store_id":ids[0]}),
    )
    .await?;
    receive(&mut socket, "scene").await?;
    send(&mut socket, json!({"type":"subscribe_request","views":[]})).await?;
    receive(&mut socket, "subscription").await?;
    receive(&mut socket, "time").await?;
    send(
        &mut socket,
        json!({"type":"recording_request","store_id":ids[1]}),
    )
    .await?;
    let recording = receive(&mut socket, "recording").await?;
    assert_eq!(recording["store_id"], ids[1]);
    let blueprint = receive(&mut socket, "blueprint").await?;
    let scene = receive(&mut socket, "scene").await?;
    assert!(!scene["entities"].as_array().unwrap().is_empty());
    let visible: HashSet<_> = scene["entities"]
        .as_array()
        .unwrap()
        .iter()
        .map(|e| e["view_id"].as_u64().unwrap())
        .collect();
    assert!(visible.contains(&0));
    assert!(
        blueprint["views"].as_array().unwrap().iter().any(
            |v| v["class"] == "TimeSeries" && visible.contains(&v["view_id"].as_u64().unwrap())
        )
    );
    send(&mut socket, json!({"type":"time_request","t":10})).await?;
    receive(&mut socket, "scene").await?;
    task.abort();
    Ok(())
}
#[test]
fn most_recent_scene_blobs_precede_older_low_hash_history() -> Result<()> {
    let (mut hub, ids) = sources(1)?;
    let mut client = ClientSession::default();
    client.activate(&hub, ids[0].clone())?;
    client.scene(&mut hub)?;
    let first: HashSet<_> = client.blobs.keys().copied().collect();
    let mut frames = (*client.blobs).clone();
    frames.insert(0, vec![1]);
    client.blobs = Arc::new(frames);
    client.blob_recency.push(0);
    client.time = 20;
    client.scene(&mut hub)?;
    let positions: HashMap<_, _> = client
        .blob_recency
        .iter()
        .enumerate()
        .map(|(i, id)| (*id, i))
        .collect();
    for id in first {
        assert!(
            positions[&id] < positions[&0],
            "Hash-order retention displaced the immediately preceding scene"
        );
    }
    Ok(())
}

#[tokio::test]
async fn plot_window_does_not_cross_sequence_and_temporal_domains() -> Result<()> {
    let (hub, _) = sources(1)?;
    let (uri, task) = start(hub).await?;
    let (mut socket, _) = connect_async(uri).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":1,"extensions":["multi_view","entity_attachments"],"ts_client":1})).await?;
    let recording = receive(&mut socket, "recording").await?;
    let scene = receive(&mut socket, "scene").await?;
    let view = scene["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|e| e["kind"] == "series")
        .unwrap()["view_id"]
        .clone();
    send(
        &mut socket,
        json!({"type":"plot_window_request","view_id":view,"start":0,"end":5,"pixels":64}),
    )
    .await?;
    let zoomed = receive(&mut socket, "scene").await?;
    assert_eq!(
        zoomed["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["kind"] == "series")
            .unwrap()["params"]["window"],
        json!([0, 5])
    );
    let timeline = recording["timelines"]
        .as_array()
        .unwrap()
        .iter()
        .find(|t| t["name"] == "log_time")
        .unwrap();
    send(
        &mut socket,
        json!({"type":"time_request","timeline":"log_time","t":timeline["range"][1]}),
    )
    .await?;
    let changed = receive(&mut socket, "scene").await?;
    let plot = changed["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|e| e["kind"] == "series")
        .unwrap();
    assert_eq!(plot["params"]["time_type"], "temporal");
    assert!(
        plot["params"]["window"][0].as_i64().unwrap() > 5,
        "Sequence window survived in nanosecond domain"
    );
    task.abort();
    Ok(())
}

#[test]
fn density_is_opt_in_cached_and_independent_of_hidden_views() -> Result<()> {
    let (mut hub, ids) = sources(1)?;
    let mut legacy = ClientSession::default();
    let initial = legacy.activate(&hub, ids[0].clone())?;
    assert!(initial.iter().all(|f| f["type"] != "timeline_density"));
    let mut client = ClientSession {
        timeline_density: true,
        ..Default::default()
    };
    let initial = client.activate(&hub, ids[0].clone())?;
    let densities: Vec<_> = initial
        .iter()
        .filter(|f| f["type"] == "timeline_density")
        .collect();
    assert_eq!(densities.len(), hub.timeline_info(&ids[0])?.len());
    let frame = densities.iter().find(|f| f["timeline"] == "frame").unwrap();
    assert_eq!(
        frame["bins"]
            .as_array()
            .unwrap()
            .iter()
            .map(|b| b["count"].as_u64().unwrap())
            .sum::<u64>(),
        6
    );
    assert!(
        client.density_frames(&hub)?.is_empty(),
        "Unchanged source resent histogram"
    );
    client.visible = false;
    client.time = 10;
    assert_eq!(
        client
            .scene(&mut hub)?
            .iter()
            .map(|f| f["type"].as_str().unwrap())
            .collect::<Vec<_>>(),
        vec!["time"]
    );
    client.visible = true;
    client.time = 20;
    assert!(
        client
            .scene(&mut hub)?
            .iter()
            .all(|f| f["type"] != "timeline_density")
    );
    Ok(())
}

#[test]
fn scene_reports_authoritative_class_caps_after_success_and_failed_budget() -> Result<()> {
    let (mut hub, ids) = sources(1)?;
    let mut client = ClientSession::default();
    client.activate(&hub, ids[0].clone())?;
    client.budget(Some(json!({"points":9})), None)?;
    let frames = client.scene(&mut hub)?;
    let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
    assert_eq!(
        scene["class_rates"],
        json!({"geo":5,"graphs":5,"points":9,"images":10,"depth":5,"meshes":2,"splats":5,"volumes":2,"transforms":30,"video_transcoded":5})
    );
    assert_eq!(scene["min_rate"], 1.0);
    assert!(
        client
            .budget(Some(json!({"points":4,"images":11})), None)
            .is_err()
    );
    let frames = client.scene(&mut hub)?;
    let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
    assert_eq!(scene["class_rates"]["points"], 9);
    assert_eq!(scene["class_rates"]["images"], 10);
    Ok(())
}

#[tokio::test]
async fn density_extension_is_json_compatible_with_minor_zero_and_not_resent_per_seek() -> Result<()>
{
    let (hub, _) = sources(1)?;
    let (uri, task) = start(hub).await?;
    let (mut socket, _) = connect_async(uri).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":0,"extensions":["timeline_density"],"ts_client":1})).await?;
    let hello = receive(&mut socket, "hello").await?;
    assert_eq!(hello["minor"], 0);
    assert!(
        hello["extensions"]
            .as_array()
            .unwrap()
            .contains(&json!("timeline_density"))
    );
    let recording = receive(&mut socket, "recording").await?;
    for _ in recording["timelines"].as_array().unwrap() {
        let density = receive(&mut socket, "timeline_density").await?;
        assert!(
            density["bins"].as_array().unwrap().len() <= rerun_xr_ingest::density::DEFAULT_BINS
        );
        assert_eq!(
            density["bins"]
                .as_array()
                .unwrap()
                .iter()
                .map(|bin| bin["count"].as_u64().unwrap())
                .sum::<u64>(),
            6
        );
    }
    receive(&mut socket, "scene").await?;
    send(&mut socket, json!({"type":"time_request","t":10})).await?;
    for expected in ["blueprint", "time", "scene"] {
        let frame = tokio::time::timeout(Duration::from_secs(10), socket.next())
            .await?
            .unwrap()?;
        let message: Value = serde_json::from_str(frame.to_text()?)?;
        assert_eq!(
            message["type"], expected,
            "Unchanged density was resent during cursor-only update"
        );
    }
    task.abort();
    Ok(())
}

fn typed_sources() -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::depth::typed_rate_fixture()? {
        hub.ingest(&message)?;
    }
    let id = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    Ok((hub, id))
}
#[test]
fn sensor_recording_timeline_takes_precedence_over_conversion_log_time() -> Result<()> {
    let (hub, id) = typed_sources()?;
    let timelines = hub.timeline_info(&id)?;
    assert!(timelines.iter().any(|timeline| timeline.name == "log_time"));
    let mut client = ClientSession::default();
    client.activate(&hub, id)?;
    assert_eq!(client.timeline, "recording");
    assert_eq!(client.time, 1_700_000_000_000_000_001);
    Ok(())
}
fn typed_client(hub: &StoreHub, id: &str) -> Result<ClientSession> {
    let mut client = ClientSession {
        wire_minor: 1,
        typed_depth: true,
        multi_view: true,
        entity_attachments: true,
        ..Default::default()
    };
    client.activate(hub, id.to_owned())?;
    client.timeline = "recording".into();
    Ok(client)
}
fn at_scene(client: &mut ClientSession, hub: &mut StoreHub, time: i64) -> Result<Value> {
    client.time = time;
    client
        .scene(hub)?
        .into_iter()
        .find(|frame| frame["type"] == "scene")
        .context("Missing scene")
}
fn flattened(scene: &Value) -> Vec<Value> {
    let mut output = Vec::new();
    for parent in scene["entities"].as_array().unwrap() {
        output.push(parent.clone());
        if let Some(parts) = parent["attachments"].as_array() {
            for part in parts {
                let mut entity = part.clone();
                entity["entity_idx"] = parent["entity_idx"].clone();
                entity["view_id"] = parent["view_id"].clone();
                output.push(entity);
            }
        }
    }
    output
}
fn kind<'a>(entities: &'a [Value], name: &str) -> &'a Value {
    entities
        .iter()
        .find(|entity| entity["kind"] == name)
        .unwrap_or_else(|| panic!("Missing {name}: {entities:?}"))
}

#[tokio::test]
async fn typed_depth_requires_minor_one_and_explicit_extension_on_actual_wire() -> Result<()> {
    for (minor, requested, expected) in [(0, true, false), (1, false, false), (1, true, true)] {
        let (hub, _) = typed_sources()?;
        let (uri, task) = start(hub).await?;
        let (mut socket, _) = connect_async(uri).await?;
        let mut extensions = vec!["multi_view", "entity_attachments"];
        if requested {
            extensions.push("typed_depth");
        }
        send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":minor,"extensions":extensions,"ts_client":1})).await?;
        let hello = receive(&mut socket, "hello").await?;
        assert_eq!(
            hello["extensions"]
                .as_array()
                .unwrap()
                .contains(&json!("typed_depth")),
            expected
        );
        let scene = receive(&mut socket, "scene").await?;
        let entities = flattened(&scene);
        let cloud = kind(&entities, "depth");
        assert_eq!(
            entities
                .iter()
                .any(|entity| entity["kind"] == "depth_panel"),
            expected
        );
        let id = cloud["blob_ids"][0].as_u64().unwrap();
        send(&mut socket, json!({"type":"blob_request","blob_ids":[id]})).await?;
        let response = tokio::time::timeout(Duration::from_secs(10), socket.next())
            .await?
            .context("Missing blob")??;
        let frame = response.into_data();
        let header = Header::decode(&frame)?;
        assert_eq!(header.blob_id, id);
        assert_eq!(header.minor, if expected { 1 } else { 0 });
        if expected {
            rerun_xr_protocol::depth::ScalarDepthTile::decode(&frame[24..], header.minor)?;
        } else {
            rerun_xr_protocol::depth::DepthTile::decode(&frame[24..])?;
        }
        task.abort();
    }
    Ok(())
}

#[test]
fn typed_depth_shared_identity_panel_only_views_and_reverse_seek_are_independent() -> Result<()> {
    const BASE: i64 = 1_700_000_000_000_000_001;
    let (mut hub, id) = typed_sources()?;
    let mut client = typed_client(&hub, &id)?;
    let first = at_scene(&mut client, &mut hub, BASE + 350_000_000)?;
    let first_entities = flattened(&first);
    let cloud = kind(&first_entities, "depth");
    let panel = kind(&first_entities, "depth_panel");
    assert_eq!(cloud["entity_idx"], panel["entity_idx"]);
    assert_ne!(cloud["view_id"], panel["view_id"]);
    assert_eq!(
        cloud["blob_ids"], panel["blob_ids"],
        "Default caps must share one immutable source depth tile"
    );
    assert_eq!(cloud["rate"]["delivered_hz"], 5.0);
    assert_eq!(panel["rate"]["delivered_hz"], 5.0);
    let index = panel["entity_idx"].as_u64().unwrap();
    let first_id = panel["blob_ids"][0].as_u64().unwrap();
    let panel_view = panel["view_id"].as_u64().unwrap() as u32;
    at_scene(&mut client, &mut hub, BASE + 1_350_000_000)?;
    let again = at_scene(&mut client, &mut hub, BASE + 350_000_000)?;
    assert_eq!(
        kind(&flattened(&again), "depth_panel")["blob_ids"][0],
        first_id
    );
    client.subscribed = HashSet::from([panel_view]);
    let panel_only = at_scene(&mut client, &mut hub, BASE + 750_000_000)?;
    let presentations = flattened(&panel_only);
    assert!(!presentations.is_empty());
    assert!(
        presentations
            .iter()
            .all(|entity| entity["kind"] == "depth_panel")
    );
    assert_eq!(kind(&presentations, "depth_panel")["entity_idx"], index);
    assert!(panel_only["pinholes"].as_array().unwrap().is_empty());
    let source = hub.cameras_at_typed_for_views(
        &id,
        "recording",
        BASE + 750_000_000,
        5,
        76800,
        &Default::default(),
        false,
    )?;
    assert!(
        source
            .iter()
            .all(|entity| entity.frustum.is_none() && entity.pinhole.is_none())
    );
    assert!(
        source
            .iter()
            .filter_map(|entity| entity.panel.as_ref())
            .all(|panel| panel.projection.is_none()),
        "Panel-only extraction calculated hidden cloud bounds"
    );
    client.subscribed.clear();
    let hidden = at_scene(&mut client, &mut hub, BASE + 950_000_000)?;
    assert!(hidden["entities"].as_array().unwrap().is_empty());
    Ok(())
}

#[test]
fn registered_cloud_obeys_image_rate_while_scalar_panel_keeps_five_hz() -> Result<()> {
    const BASE: i64 = 1_700_000_000_000_000_001;
    let (mut hub, id) = typed_sources()?;
    let mut client = typed_client(&hub, &id)?;
    client.budget(Some(json!({"images":1})), None)?;
    let rgb_path = client.layout.as_ref().unwrap().image_views[0].1.clone();
    let rows = hub.image_timestamps(&id, "recording", &rgb_path)?;
    assert_eq!(rows.len(), 61);
    assert_eq!(rows[0], BASE);
    assert_eq!(rows[60], BASE + 60 * 33_333_333);
    let sampled = |cursor: i64, rate: i64| {
        let period = 1_000_000_000 / rate;
        let boundary = cursor.div_euclid(period) * period;
        *rows
            .iter()
            .rev()
            .find(|&&t| t <= boundary)
            .unwrap_or(&rows[0])
    };
    let mut rgb_by_cloud = std::collections::BTreeMap::new();
    let mut panel_times = std::collections::BTreeSet::new();
    let mut previous = None;
    let mut independent = false;
    for tick in 0..=39 {
        let cursor = BASE + tick * 50_000_000;
        let scene = at_scene(&mut client, &mut hub, cursor)?;
        let entities = flattened(&scene);
        let cloud = kind(&entities, "depth");
        let panel = kind(&entities, "depth_panel");
        assert_eq!(scene["class_rates"]["images"], 1);
        assert_eq!(scene["class_rates"]["depth"], 5);
        assert_eq!(cloud["rate"]["delivered_hz"], 1.0);
        assert_eq!(panel["rate"]["delivered_hz"], 5.0);
        let cloud_time = cloud["params"]["sample_time"].as_i64().unwrap();
        let panel_time = panel["params"]["sample_time"].as_i64().unwrap();
        assert_eq!(cloud_time, sampled(cursor, 1));
        assert_eq!(panel_time, sampled(cursor, 5));
        assert_eq!(cloud["params"]["color_sample_time"], cloud_time);
        assert_eq!(cloud["params"]["registration_rate_cap"], 1);
        assert_eq!(cloud["entity_idx"], panel["entity_idx"]);
        let rgb = cloud["params"]["color_blob_id"]
            .as_u64()
            .context("Missing fixture registration")?;
        assert!(
            cloud["resource_blob_ids"]
                .as_array()
                .unwrap()
                .contains(&json!(rgb))
        );
        if let Some(previous_rgb) = rgb_by_cloud.insert(cloud_time, rgb) {
            assert_eq!(
                previous_rgb, rgb,
                "One registration grid cell delivered multiple RGB resources"
            );
        }
        panel_times.insert(panel_time);
        if let Some((old_cloud, old_panel)) = previous {
            independent |= old_cloud == cloud_time && old_panel != panel_time;
        }
        previous = Some((cloud_time, panel_time));
    }
    assert_eq!(rgb_by_cloud.len(), 2);
    assert!(panel_times.len() >= 9);
    assert!(
        independent,
        "Scalar panel was accidentally slowed with registered clouds"
    );
    let unique_rgb: HashSet<_> = rgb_by_cloud.values().collect();
    assert_eq!(
        unique_rgb.len(),
        2,
        "Temporal fixture must actually change RGB bytes across1Hz cells"
    );
    Ok(())
}

#[test]
fn typed_depth_budget_transactions_preserve_scene_and_selected_median_coordinates() -> Result<()> {
    const BASE: i64 = 1_700_000_000_000_000_001;
    let (mut hub, id) = typed_sources()?;
    let mut client = typed_client(&hub, &id)?;
    let before = at_scene(&mut client, &mut hub, BASE + 350_000_000)?;
    let before_blobs = Arc::clone(&client.blobs);
    for (rates, budgets) in [
        (Some(json!({"images":1,"depth":6})), None),
        (None, Some(json!({"max_depth_px":0}))),
        (None, Some(json!({"max_depth_px":76801}))),
        (None, Some(json!({"max_texture_px":0}))),
    ] {
        assert!(client.budget(rates, budgets).is_err());
        assert_eq!(client.depth_cap, 5);
        assert_eq!(client.image_cap, 10);
        assert_eq!(client.depth_pixels, 76800);
        assert!(Arc::ptr_eq(&client.blobs, &before_blobs));
    }
    let after = at_scene(&mut client, &mut hub, BASE + 350_000_000)?;
    assert_eq!(before, after);
    client.budget(None, Some(json!({"max_depth_px":1})))?;
    let scene = at_scene(&mut client, &mut hub, BASE + 350_000_000)?;
    let entities = flattened(&scene);
    let panel = kind(&entities, "depth_panel");
    let cloud = kind(&entities, "depth");
    assert_eq!(panel["blob_ids"], cloud["blob_ids"]);
    assert_eq!(panel["density"]["delivered"], 1);
    assert_eq!(panel["density"]["source"], 4);
    let id = panel["blob_ids"][0].as_u64().unwrap();
    let frame = &client.blobs[&id];
    let tile = rerun_xr_protocol::depth::ScalarDepthTile::decode(&frame[24..], 1)?;
    assert_eq!(tile.pixels(), 1);
    assert_eq!(
        tile.source_indices,
        Some(vec![1]),
        "Median must retain its original physical source pixel"
    );
    let source_frame = (panel["params"]["sample_time"].as_i64().unwrap() - BASE) / 33_333_333;
    assert_eq!(
        u16::from_le_bytes(tile.values[..2].try_into()?),
        2000 + source_frame as u16
    );
    assert_eq!(panel["params"]["sample_stride"], 2);
    assert_eq!(panel["params"]["source_resolution"], json!([2, 2]));
    // Derived resources count once even when their scalar blob is referenced from two views.
    let current: HashSet<_> = entities
        .iter()
        .flat_map(|entity| {
            entity["blob_ids"]
                .as_array()
                .into_iter()
                .flatten()
                .chain(entity["resource_blob_ids"].as_array().into_iter().flatten())
        })
        .filter_map(Value::as_u64)
        .collect();
    let depth_bytes: usize = current
        .iter()
        .filter_map(|id| client.blobs.get(id))
        .filter(|frame| frame.starts_with(b"DPTH"))
        .map(|frame| frame.len() - 24)
        .sum();
    assert!(depth_bytes <= 16 * 1024 * 1024);
    Ok(())
}

#[tokio::test]
async fn typed_depth_failed_scene_budget_rolls_back_rates_and_keeps_published_blobs() -> Result<()>
{
    const TIME: i64 = 1_700_000_000_350_000_001;
    let (hub, _) = typed_sources()?;
    let (uri, task) = start(hub).await?;
    let (mut socket, _) = connect_async(uri).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":1,"extensions":["multi_view","entity_attachments","typed_depth"],"ts_client":1})).await?;
    receive(&mut socket, "scene").await?;
    send(
        &mut socket,
        json!({"type":"time_request","timeline":"recording","t":TIME}),
    )
    .await?;
    let before = receive(&mut socket, "scene").await?;
    let before_entities = flattened(&before);
    let published = kind(&before_entities, "depth")["blob_ids"][0]
        .as_u64()
        .unwrap();
    // Every individual setting is legal, but a four-pixel required RGB texture cannot fit one pixel.
    send(
        &mut socket,
        json!({"type":"budget_request","rates":{"images":1},"budgets":{"max_texture_px":1}}),
    )
    .await?;
    let reply = tokio::time::timeout(Duration::from_secs(10), socket.next())
        .await?
        .context("No budget error")??;
    let error: Value = serde_json::from_str(reply.to_text()?)?;
    assert_eq!(error["type"], "error");
    assert_eq!(error["code"], "request_failed");
    send(
        &mut socket,
        json!({"type":"time_request","timeline":"recording","t":TIME}),
    )
    .await?;
    let after = receive(&mut socket, "scene").await?;
    assert_eq!(
        before, after,
        "A failed extracted-scene budget changed authoritative rates or identities"
    );
    send(
        &mut socket,
        json!({"type":"blob_request","blob_ids":[published]}),
    )
    .await?;
    let frame = tokio::time::timeout(Duration::from_secs(10), socket.next())
        .await?
        .context("Published depth evicted by failed budget")??;
    let bytes = frame.into_data();
    assert_eq!(Header::decode(&bytes)?.blob_id, published);
    rerun_xr_protocol::depth::ScalarDepthTile::decode(&bytes[24..], 1)?;
    socket.close(None).await?;
    task.abort();
    Ok(())
}

#[test]
fn history_pressure_discards_only_old_frames_and_preserves_current_scene() -> Result<()> {
    let (mut hub, ids) = sources(1)?;
    let mut client = ClientSession::default();
    client.activate(&hub, ids[0].clone())?;
    client.scene(&mut hub)?;
    let current = (*client.blobs).clone();
    let mut frames = current.clone();
    frames.insert(0, vec![1; 4096]);
    client.blobs = Arc::new(frames);
    client.blob_recency.push(0);
    client.blob_history_limit = 0;
    client.scene(&mut hub)?;
    assert!(!client.blobs.contains_key(&0));
    assert_eq!(*client.blobs, current);
    Ok(())
}

#[test]
fn initial_multi_view_membership_is_announced_before_panel_scene() -> Result<()> {
    let (mut hub, ids) = sources(1)?;
    let mut client = ClientSession {
        multi_view: true,
        wire_minor: 1,
        ..Default::default()
    };
    client.activate(&hub, ids[0].clone())?;
    let frames = client.scene(&mut hub)?;
    let at = frames
        .iter()
        .position(|frame| frame["type"] == "subscription")
        .context("Missing initial membership")?;
    assert!(
        at > frames
            .iter()
            .position(|frame| frame["type"] == "blueprint")
            .unwrap()
    );
    assert!(
        at < frames
            .iter()
            .position(|frame| frame["type"] == "scene")
            .unwrap()
    );
    let announced: HashSet<u32> = serde_json::from_value(frames[at]["views"].clone())?;
    assert_eq!(announced, client.subscribed);
    assert!(
        !client
            .scene(&mut hub)?
            .iter()
            .any(|frame| frame["type"] == "subscription")
    );
    client.activate(&hub, ids[0].clone())?;
    assert!(
        client
            .scene(&mut hub)?
            .iter()
            .any(|frame| frame["type"] == "subscription")
    );
    Ok(())
}
