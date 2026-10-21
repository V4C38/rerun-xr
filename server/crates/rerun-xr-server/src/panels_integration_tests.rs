//! Public-wire rich panel acceptance on an SDK-authored synthetic source.
use super::*;
use futures::{SinkExt, StreamExt};
use tokio_tungstenite::{connect_async, tungstenite::Message as Wire};
type Socket =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
async fn send(socket: &mut Socket, value: Value) -> Result<()> {
    socket
        .send(Wire::Text((serde_json::to_string(&value)? + "\n").into()))
        .await?;
    Ok(())
}
async fn receive(socket: &mut Socket, kind: &str) -> Result<Value> {
    for _ in 0..24 {
        let msg = tokio::time::timeout(Duration::from_secs(10), socket.next())
            .await?
            .context("Closed rich panel socket")??;
        if !msg.is_text() {
            continue;
        }
        let value: Value = serde_json::from_str(msg.to_text()?)?;
        if kind != "error" {
            ensure!(value["type"] != "error", "Unexpected panel error: {value}");
        }
        if value["type"] == kind {
            return Ok(value);
        }
    }
    bail!("Missing panel response {kind}")
}
async fn scene_at(socket: &mut Socket, time: i64) -> Result<Value> {
    for _ in 0..8 {
        let scene = receive(socket, "scene").await?;
        if scene["t"].as_i64() == Some(time) {
            return Ok(scene);
        }
    }
    bail!("Missing exact panel scene cursor")
}
#[tokio::test]
async fn panels_public_source_wire_bands_log_paging_hiding_and_reverse_documents() -> Result<()> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::rich_panels_fixture::fixture()? {
        hub.ingest(&message)?;
    }
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: true,
        live: None,
        token: Arc::new("rich-panel-regression-token".into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let address = listener.local_addr()?;
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let (mut socket, _) = connect_async(format!("ws://{address}/ws")).await?;
    send(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":"rich-panel-regression-token","max_minor":1,"ts_client":1,"extensions":["multi_view","entity_attachments","rich_series"]})).await?;
    let hello = receive(&mut socket, "hello").await?;
    assert!(
        hello["extensions"]
            .as_array()
            .unwrap()
            .contains(&json!("rich_series"))
    );
    let recording = receive(&mut socket, "recording").await?;
    let blueprint = receive(&mut socket, "blueprint").await?;
    let log_view = blueprint["views"]
        .as_array()
        .unwrap()
        .iter()
        .find(|v| v["class"] == "TextLog")
        .unwrap()["view_id"]
        .as_u64()
        .unwrap();
    let document_view = blueprint["views"]
        .as_array()
        .unwrap()
        .iter()
        .find(|v| v["class"] == "TextDocument" && v["name"] == "/documents/status")
        .unwrap()["view_id"]
        .as_u64()
        .unwrap();
    receive(&mut socket, "scene").await?;
    let base = rerun_xr_ingest::rich_panels_fixture::BASE;
    send(&mut socket,json!({"type":"time_request","timeline":"recording","t":base+50*10_000_003,"mode":"paused"})).await?;
    let scene = scene_at(&mut socket, base + 50 * 10_000_003).await?;
    let entities = scene["entities"].as_array().unwrap();
    let plot = entities.iter().find(|v| v["kind"] == "series").unwrap();
    assert!(plot["params"]["channels"].as_array().unwrap().len() >= 5);
    let id = plot["blob_ids"][0].as_u64().unwrap();
    send(&mut socket, json!({"type":"blob_request","blob_ids":[id]})).await?;
    let msg = tokio::time::timeout(Duration::from_secs(10), socket.next())
        .await?
        .context("Missing SERS frame")??;
    let bytes = msg.into_data();
    let header = Header::decode(&bytes)?;
    assert_eq!(header.fourcc, *b"SERS");
    assert_eq!(header.minor, 1);
    let tile =
        rerun_xr_protocol::series::SeriesTile::decode(&bytes[rerun_xr_protocol::HEADER_SIZE..])?;
    assert!(tile.series.iter().all(|s| s.values.is_some()));
    assert!(tile.series.iter().any(|s| s.band.is_some()));
    assert!(entities.iter().any(|v| {
        v["view_id"] == document_view
            && v["params"]["document"]["text"]
                .as_str()
                .is_some_and(|t| t.starts_with("Running"))
    }));
    let request = json!({"type":"textlog_request","view_id":log_view,"request_id":1,"store_id":recording["store_id"],"timeline":"recording","t":base+50*10_000_003,"limit":14,"levels":[],"filter":""});
    send(&mut socket, request.clone()).await?;
    let page = receive(&mut socket, "textlog").await?;
    assert_eq!(page["rows"].as_array().unwrap().len(), 14);
    let row = page["rows"].as_array().unwrap().last().unwrap();
    let token = json!({"t":row["t"],"row_id":row["row_id"],"entity_idx":row["entity_idx"]});
    let mut next = request.clone();
    next["request_id"] = json!(2);
    next["after"] = token.clone();
    send(&mut socket, next).await?;
    let next = receive(&mut socket, "textlog").await?;
    assert_ne!(next["rows"][0]["row_id"], token["row_id"]);
    send(&mut socket,json!({"type":"time_request","timeline":"recording","t":base+100*10_000_003,"mode":"paused"})).await?;
    let cleared = scene_at(&mut socket, base + 100 * 10_000_003).await?;
    assert!(
        cleared["entities"]
            .as_array()
            .unwrap()
            .iter()
            .any(|v| v["view_id"] == document_view && v["params"]["document"].is_null())
    );
    send(&mut socket,json!({"type":"time_request","timeline":"recording","t":base+50*10_000_003,"mode":"paused"})).await?;
    let reverse = scene_at(&mut socket, base + 50 * 10_000_003).await?;
    assert!(
        reverse["entities"]
            .as_array()
            .unwrap()
            .iter()
            .any(|v| v["view_id"] == document_view && !v["params"]["document"].is_null())
    );
    send(&mut socket, json!({"type":"subscribe_request","views":[0]})).await?;
    receive(&mut socket, "scene").await?;
    let mut hidden = request;
    hidden["request_id"] = json!(3);
    send(&mut socket, hidden).await?;
    let error = receive(&mut socket, "error").await?;
    assert!(error["message"].as_str().unwrap().contains("hidden"));
    socket.close(None).await?;
    task.abort();
    Ok(())
}
