//! Cross-layer regressions for protocol negotiation and source/visibility transitions.
use super::*;
use futures::StreamExt;
use tokio_tungstenite::{connect_async, tungstenite::Message as ClientMessage};
type Socket =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
const TOKEN: &str = "integration-test-token-long-enough";
async fn start(hub: StoreHub) -> Result<(String, tokio::task::JoinHandle<()>)> {
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: true,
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
        json!({"points":9,"images":10,"depth":5,"meshes":2})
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
