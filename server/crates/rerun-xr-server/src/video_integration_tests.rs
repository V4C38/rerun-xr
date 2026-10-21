//! Actual WebSocket video contract tests. Source packets are synthetic AV1
//! regression fixtures; authentic video acceptance is recorded separately.
use super::*;
use futures::StreamExt;
use rerun_xr_protocol::video::{VideoSample, VideoStreamControl};
use tokio_tungstenite::{connect_async, tungstenite::Message as PeerMessage};
type Peer =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
const VIDEO_TOKEN: &str = "video-integration-test-token-long-enough";
const BASE: i64 = 1_700_000_000_000_000_001;
async fn open(minor: u16, video: bool) -> Result<(Peer, tokio::task::JoinHandle<()>)> {
    open_options(minor, video, vec!["av1"], 2).await
}
async fn open_options(
    minor: u16,
    video: bool,
    decoders: Vec<&str>,
    limit: usize,
) -> Result<(Peer, tokio::task::JoinHandle<()>)> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::video::fixture()? {
        hub.ingest(&message)?;
    }
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: true,
        live: None,
        token: Arc::new(VIDEO_TOKEN.into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let (mut socket, _) = connect_async(uri).await?;
    let extensions = if video {
        vec!["multi_view", "video_streams"]
    } else {
        vec!["multi_view"]
    };
    command(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":VIDEO_TOKEN,"max_minor":minor,"extensions":extensions,"decoders":decoders,"budgets":{"max_video_streams":limit,"max_video_px":2304000},"ts_client":1})).await?;
    Ok((socket, task))
}
async fn command(peer: &mut Peer, value: Value) -> Result<()> {
    peer.send(PeerMessage::Text(
        (serde_json::to_string(&value)? + "\n").into(),
    ))
    .await?;
    Ok(())
}
async fn next(peer: &mut Peer) -> Result<PeerMessage> {
    tokio::time::timeout(Duration::from_secs(10), peer.next())
        .await?
        .context("Video session closed")?
        .map_err(Into::into)
}
async fn control(peer: &mut Peer, kind: &str) -> Result<Value> {
    for _ in 0..512 {
        let frame = next(peer)
            .await
            .with_context(|| format!("Waiting for control {kind}"))?;
        if frame.is_binary() {
            continue;
        }
        let value: Value = serde_json::from_str(frame.to_text()?)?;
        if kind != "error" {
            ensure!(value["type"] != "error", "Video server error: {value}");
        }
        if value["type"] == kind {
            return Ok(value);
        }
    }
    bail!("Missing video control {kind}")
}
async fn sample(peer: &mut Peer) -> Result<(Header, VideoSample)> {
    for _ in 0..64 {
        let frame = next(peer).await?;
        if let PeerMessage::Binary(bytes) = frame {
            let header = Header::decode(&bytes)?;
            ensure!(&header.fourcc == b"VSMP", "Unexpected video binary type");
            return Ok((
                header,
                VideoSample::decode_minor(&bytes[24..], header.minor)?,
            ));
        }
        let value: Value = serde_json::from_str(frame.to_text()?)?;
        ensure!(value["type"] != "error", "Video server error: {value}");
    }
    bail!("Missing encoded video sample")
}
#[tokio::test]
async fn native_video_ws_credits_epoch_visibility_and_budget_rollback() -> Result<()> {
    let (mut peer, server) = open(1, true).await?;
    let hello = control(&mut peer, "hello").await?;
    assert!(
        hello["extensions"]
            .as_array()
            .unwrap()
            .contains(&json!("video_streams"))
    );
    let blueprint = control(&mut peer, "blueprint").await?;
    let views = blueprint["views"]
        .as_array()
        .unwrap()
        .iter()
        .filter_map(|v| v["view_id"].as_u64())
        .collect::<Vec<_>>();
    let config: VideoStreamControl =
        serde_json::from_value(control(&mut peer, "video_stream").await?)?;
    assert_eq!(config.timescale, 1_000_000_000);
    assert_eq!(config.pts_origin, BASE);
    let mut initial = Vec::new();
    for ordinal in 1..=32 {
        let (header, packet) = sample(&mut peer).await?;
        assert_eq!(packet.stream_id, config.stream_id);
        assert_eq!(packet.pts, BASE + (ordinal - 1) * 33_333_333);
        assert_eq!(
            header.blob_id,
            (u64::from(config.stream_id) << 32) | ordinal as u64
        );
        initial.push((header, packet));
    }
    assert!(
        tokio::time::timeout(Duration::from_millis(50), peer.next())
            .await
            .is_err(),
        "Server emitted samples beyond transport credits"
    );
    command(
        &mut peer,
        json!({"type":"video_ack","stream_id":config.stream_id,"sample_id":initial[0].0.blob_id}),
    )
    .await?;
    let (_, packet) = sample(&mut peer).await?;
    assert_eq!(packet.pts, BASE + 32 * 33_333_333);
    // Invalid budgets must leave both the recording and active decoder intact.
    command(
        &mut peer,
        json!({"type":"budget_request","budgets":{"max_video_streams":9}}),
    )
    .await?;
    let error = control(&mut peer, "error").await?;
    assert_eq!(error["code"], "request_failed");
    // Seeking backwards/repeatedly allocates a fresh epoch and starts at its keyframe.
    let seek = BASE + 45 * 33_333_333;
    command(
        &mut peer,
        json!({"type":"time_request","timeline":"recording","t":seek,"mode":"paused"}),
    )
    .await?;
    let replacement: VideoStreamControl =
        serde_json::from_value(control(&mut peer, "video_stream").await?)?;
    assert!(replacement.stream_id > config.stream_id);
    assert_eq!(replacement.target_pts, seek);
    let (_, key) = sample(&mut peer).await?;
    assert!(key.keyframe && key.pts <= seek);
    let original = key.data.clone();
    let original_pts = key.pts;
    // Stale acknowledgements cannot replenish a replacement decoder.
    command(
        &mut peer,
        json!({"type":"video_ack","stream_id":config.stream_id,"sample_id":initial[1].0.blob_id}),
    )
    .await?;
    command(
        &mut peer,
        json!({"type":"time_request","t":seek,"mode":"paused"}),
    )
    .await?;
    let repeated: VideoStreamControl =
        serde_json::from_value(control(&mut peer, "video_stream").await?)?;
    let (_, same) = sample(&mut peer).await?;
    assert!(repeated.stream_id > replacement.stream_id);
    assert_eq!(same.pts, original_pts);
    assert_eq!(same.data, original);
    command(&mut peer, json!({"type":"subscribe_request","views":[]})).await?;
    let hidden = control(&mut peer, "subscription").await?;
    assert!(hidden["views"].as_array().unwrap().is_empty());
    let stopped = control(&mut peer, "video_stop").await?;
    assert_eq!(stopped["stream_id"], repeated.stream_id);
    command(&mut peer, json!({"type":"subscribe_request","views":views})).await?;
    let restored: VideoStreamControl =
        serde_json::from_value(control(&mut peer, "video_stream").await?)?;
    assert!(restored.stream_id > repeated.stream_id);
    assert_eq!(restored.entity_idx, config.entity_idx);
    let panel_view = restored.view_id;
    command(
        &mut peer,
        json!({"type":"subscribe_request","views":[panel_view]}),
    )
    .await?;
    let panel_only = control(&mut peer, "scene").await?;
    assert!(
        panel_only["entities"]
            .as_array()
            .unwrap()
            .iter()
            .any(|entity| entity["kind"] == "video" && entity["view_id"] == panel_view),
        "Hidden spatial view removed a visible video panel"
    );
    command(&mut peer,json!({"type":"video_failed","stream_id":config.stream_id,"entity_idx":config.entity_idx,"reason":"stale failure must not demote a replacement"})).await?;
    assert_eq!(control(&mut peer, "error").await?["code"], "request_failed");
    command(&mut peer,json!({"type":"video_failed","stream_id":restored.stream_id,"entity_idx":restored.entity_idx,"reason":"synthetic runtime decoder failure"})).await?;
    let fallback = transcoded_image(&mut peer).await?;
    assert_eq!(
        fallback["params"]["decoder_failure"],
        "synthetic runtime decoder failure"
    );
    assert!(fallback["params"]["source_pts"].as_i64().unwrap() <= seek);
    server.abort();
    Ok(())
}
#[tokio::test]
async fn native_video_requires_minor_one_explicit_negotiation() -> Result<()> {
    for (minor, extension) in [(0, true), (1, false)] {
        let (mut peer, server) = open(minor, extension).await?;
        let hello = control(&mut peer, "hello").await?;
        assert!(
            !hello["extensions"]
                .as_array()
                .unwrap()
                .contains(&json!("video_streams"))
        );
        let scene = control(&mut peer, "scene").await?;
        assert!(
            scene["entities"]
                .as_array()
                .unwrap()
                .iter()
                .all(|e| e["kind"] != "video")
        );
        server.abort();
    }
    Ok(())
}

async fn transcoded_image(peer: &mut Peer) -> Result<Value> {
    for _ in 0..64 {
        let scene = control(peer, "scene").await?;
        if let Some(image) = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|entity| entity["kind"] == "image" && entity["params"]["transcoded"] == true)
        {
            return Ok(image.clone());
        }
        for entity in scene["entities"].as_array().unwrap() {
            if entity["params"]["video"] == true {
                let reason = entity["params"]["reason"].as_str().unwrap_or("");
                ensure!(
                    reason.is_empty() || reason.contains("Preparing"),
                    "Transcode failed: {reason}"
                );
            }
        }
    }
    bail!("No completed transcoded image")
}
#[tokio::test]
async fn jpeg_video_fallback_codec_limit_rate_and_hidden_completion() -> Result<()> {
    for (decoders, limit) in [(vec!["h264"], 2), (vec!["av1"], 0)] {
        let (mut peer, server) = open_options(1, true, decoders, limit).await?;
        let first = transcoded_image(&mut peer).await?;
        assert_eq!(first["params"]["source_pts"], BASE);
        assert_eq!(first["params"]["sample_time"], BASE);
        assert_eq!(first["rate"]["delivered_hz"], 5.0);
        let blob = first["blob_ids"][0]
            .as_u64()
            .context("Missing transcoded image blob")?;
        command(&mut peer, json!({"type":"blob_request","blob_ids":[blob]})).await?;
        let binary = next(&mut peer).await?;
        let bytes = binary.into_data();
        let header = Header::decode(&bytes)?;
        assert_eq!(header.fourcc, *b"IMG ");
        assert_eq!(header.blob_id, blob);
        let image = rerun_xr_protocol::images::ImageTile::decode(&bytes[24..])?;
        assert_eq!(image.format, rerun_xr_protocol::images::FORMAT_JPEG);
        assert!(image.body.starts_with(&[0xff, 0xd8]));
        command(
            &mut peer,
            json!({"type":"time_request","t":BASE+50_000_000,"mode":"paused"}),
        )
        .await?;
        let same = transcoded_image(&mut peer).await?;
        assert_eq!(
            same["params"]["source_pts"], BASE,
            "5Hz transcode cap returned another frame in the same grid interval"
        );
        command(
            &mut peer,
            json!({"type":"time_request","t":BASE+250_000_000,"mode":"paused"}),
        )
        .await?;
        let advanced = transcoded_image(&mut peer).await?;
        let pts = advanced["params"]["source_pts"].as_i64().unwrap();
        assert!(
            pts > BASE && pts <= BASE + 250_000_000,
            "Transcode displayed a future or stale source frame"
        );
        // A completion racing a hide must never republish a hidden presentation.
        command(
            &mut peer,
            json!({"type":"time_request","t":BASE+1_750_000_000,"mode":"paused"}),
        )
        .await?;
        command(&mut peer, json!({"type":"subscribe_request","views":[]})).await?;
        let hidden = control(&mut peer, "subscription").await?;
        assert!(hidden["views"].as_array().unwrap().is_empty());
        let deadline = tokio::time::Instant::now() + Duration::from_millis(250);
        while let Ok(Some(message)) = tokio::time::timeout_at(deadline, peer.next()).await {
            let message = message?;
            if !message.is_text() {
                continue;
            }
            let value: Value = serde_json::from_str(message.to_text()?)?;
            if value["type"] == "scene" {
                assert!(
                    value["entities"].as_array().unwrap().is_empty(),
                    "Late transcode resurrected a hidden panel"
                );
            }
        }
        server.abort();
    }
    Ok(())
}

#[test]
fn video_texture_budget_reserves_native_and_pending_jpeg_before_delivery() -> Result<()> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::video::fixture()? {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    for native in [true, false] {
        let mut client = ClientSession {
            video_streams: true,
            wire_minor: 1,
            video_codecs: if native {
                HashSet::from(["av1".to_owned()])
            } else {
                HashSet::new()
            },
            multi_view: true,
            ..ClientSession::default()
        };
        client.activate(&hub, store.clone())?;
        let frames = client.scene(&mut hub)?;
        let snapshot = frames
            .iter()
            .find(|frame| frame["type"] == "scene")
            .unwrap();
        assert_eq!(snapshot["timeline"], client.timeline);
        assert_eq!(snapshot["t"], client.time);
        assert!(client.video_texture_reservation > 0);
        assert_eq!(client.native_videos.len(), usize::from(native));
        assert_eq!(client.fallback_videos.len(), usize::from(!native));
        let original_blobs = Arc::clone(&client.blobs);
        let mut rejected = client.clone();
        rejected.texture_pixels = client.video_texture_reservation - 1;
        assert!(
            rejected.scene(&mut hub).is_err(),
            "Unallocated video bypassed texture budget"
        );
        assert!(Arc::ptr_eq(&original_blobs, &client.blobs));
    }
    Ok(())
}
