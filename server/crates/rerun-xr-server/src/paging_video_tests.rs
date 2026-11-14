//! Ordinary-file WS coverage; SDK AV1 packets are synthetic regression evidence.
use super::*;
use futures::StreamExt;
use rerun_xr_ingest::paging::budget::PageBudget;
use rerun_xr_protocol::video::{VideoSample, VideoStreamControl};
use tokio_tungstenite::{connect_async, tungstenite::Message as PeerMessage};
type Peer =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
const BASE: i64 = 1_700_000_000_000_000_001;
const TOKEN: &str = "paged-video-integration-test-token-long-enough";
struct Running {
    task: tokio::task::JoinHandle<()>,
    owner: Arc<paging_session::FileOwner>,
}
impl Drop for Running {
    fn drop(&mut self) {
        self.owner.cancel();
        self.task.abort();
    }
}
async fn command(peer: &mut Peer, value: Value) -> Result<()> {
    peer.send(PeerMessage::Text(
        (serde_json::to_string(&value)? + "\n").into(),
    ))
    .await?;
    Ok(())
}
async fn next(peer: &mut Peer) -> Result<PeerMessage> {
    tokio::time::timeout(Duration::from_secs(30), peer.next())
        .await?
        .context("Paged video socket closed")?
        .map_err(Into::into)
}
async fn control(peer: &mut Peer, kind: &str) -> Result<Value> {
    for _ in 0..1024 {
        let frame = next(peer).await?;
        if !frame.is_text() {
            continue;
        }
        let value: Value = serde_json::from_str(frame.to_text()?)?;
        ensure!(value["type"] != "error", "Paged video error: {value}");
        if value["type"] == kind {
            return Ok(value);
        }
    }
    bail!("Missing paged video control {kind}")
}
async fn packet(peer: &mut Peer) -> Result<(Header, VideoSample)> {
    for _ in 0..1024 {
        let frame = next(peer).await?;
        if let PeerMessage::Binary(bytes) = frame {
            let header = Header::decode(&bytes)?;
            ensure!(header.fourcc == *b"VSMP", "Unexpected native bytes");
            return Ok((
                header,
                VideoSample::decode_minor(&bytes[24..], header.minor)?,
            ));
        }
        let value: Value = serde_json::from_str(frame.to_text()?)?;
        ensure!(value["type"] != "error", "Paged video error: {value}");
    }
    bail!("Missing paged native packet")
}
async fn open(
    file: &std::path::Path,
    cache: &std::path::Path,
    native: bool,
) -> Result<(Peer, Running)> {
    open_peer(file, cache, native, false).await
}
async fn open_peer(
    file: &std::path::Path,
    cache: &std::path::Path,
    native: bool,
    legacy: bool,
) -> Result<(Peer, Running)> {
    let owner = paging_session::FileOwner::start(
        file.to_path_buf(),
        cache.to_path_buf(),
        PageBudget::new(2 * 1024 * 1024 * 1024)?,
    );
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: Some(owner.clone()),
        hub: owner.metadata.clone(),
        auto_layout: true,
        live: None,
        token: Arc::new(TOKEN.into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let running = Running { task, owner };
    let (mut peer, _) = connect_async(uri).await?;
    command(&mut peer,json!({"type":"hello_request","protocol":PROTOCOL,"token":TOKEN,"max_minor":if legacy{0}else{1},"extensions":if legacy{vec![]}else{vec!["paged_replay","multi_view","video_streams","selection","tensor_slices"]},"decoders":if native{vec!["av1"]}else{vec!["h264"]},"budgets":{"max_video_streams":2,"max_video_px":2304000},"ts_client":1})).await?;
    let hello = control(&mut peer, "hello").await?;
    if !legacy {
        assert!(
            hello["extensions"]
                .as_array()
                .unwrap()
                .contains(&json!("paged_replay"))
        );
    }
    Ok((peer, running))
}
async fn image(peer: &mut Peer) -> Result<Value> {
    for _ in 0..64 {
        let scene = control(peer, "scene").await?;
        for part in scene["entities"].as_array().unwrap() {
            if part["kind"] == "image" && part["params"]["transcoded"] == true {
                return Ok(part.clone());
            }
        }
    }
    bail!("No completed paged JPEG")
}
#[tokio::test]
async fn ordinary_file_video_native_credits_reverse_epochs_and_jpeg_fallback_use_paged_queries()
-> Result<()> {
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("synthetic-video.rrd");
    let messages = rerun_xr_ingest::video::fixture()?;
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    {
        let (mut peer, running) = open(&file, &temp.path().join("native"), true).await?;
        let config: VideoStreamControl =
            serde_json::from_value(control(&mut peer, "video_stream").await?)?;
        assert_eq!(config.timescale, 1_000_000_000);
        assert_eq!(config.pts_origin, BASE);
        let mut first = 0;
        for ordinal in 0..32 {
            let (header, sample) = packet(&mut peer).await?;
            assert_eq!(sample.pts, BASE + ordinal * 33_333_333);
            if ordinal == 0 {
                first = header.blob_id;
            }
        }
        command(
            &mut peer,
            json!({"type":"video_ack","stream_id":config.stream_id,"sample_id":first}),
        )
        .await?;
        assert_eq!(packet(&mut peer).await?.1.pts, BASE + 32 * 33_333_333);
        for frame in [45, 10, 45] {
            command(&mut peer,json!({"type":"time_request","timeline":"recording","t":BASE+frame*33_333_333,"mode":"paused"})).await?;
            let next: VideoStreamControl =
                serde_json::from_value(control(&mut peer, "video_stream").await?)?;
            assert_ne!(next.stream_id, config.stream_id);
            let (_, sample) = packet(&mut peer).await?;
            assert_eq!(sample.pts, BASE + (frame / 30) * 30 * 33_333_333);
            assert!(sample.keyframe);
        }
        ensure!(
            running.owner.state()["mode"] == "paged",
            "Native path fell back to eager loading"
        );
    }
    {
        let (mut peer, running) = open(&file, &temp.path().join("fallback"), false).await?;
        let initial = image(&mut peer).await?;
        assert_eq!(initial["params"]["source_pts"], BASE);
        assert_eq!(initial["rate"]["delivered_hz"], 5.0);
        command(&mut peer,json!({"type":"time_request","timeline":"recording","t":BASE+250_000_000,"mode":"paused"})).await?;
        let advanced = image(&mut peer).await?;
        assert_eq!(advanced["params"]["source_pts"], BASE + 6 * 33_333_333);
        let blob = advanced["blob_ids"][0]
            .as_u64()
            .context("Missing paged JPEG id")?;
        command(&mut peer, json!({"type":"blob_request","blob_ids":[blob]})).await?;
        loop {
            let frame = next(&mut peer).await?;
            if let PeerMessage::Binary(bytes) = frame {
                let header = Header::decode(&bytes)?;
                assert_eq!(header.blob_id, blob);
                assert_eq!(header.fourcc, *b"IMG ");
                let tile = rerun_xr_protocol::images::ImageTile::decode(&bytes[24..])?;
                assert_eq!(tile.format, rerun_xr_protocol::images::FORMAT_JPEG);
                assert!(tile.body.starts_with(&[0xff, 0xd8]));
                break;
            }
        }
        ensure!(
            running.owner.state()["mode"] == "paged",
            "Fallback path fell back to eager loading"
        );
    }
    Ok(())
}

#[tokio::test]
async fn ordinary_file_entity_override_pages_its_grid_and_offered_inspection_reads_original_cursor()
-> Result<()> {
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("synthetic-picking.rrd");
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("synthetic-paged-selection").memory()?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    for frame in 0..=60_i64 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "points",
            &re_sdk_types::archetypes::Points3D::new([[frame as f32, 0., 0.]]),
        )?;
        rec.flush_blocking()?;
    }
    let messages = memory.take();
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let (mut peer, _running) = open(&file, &temp.path().join("cache"), true).await?;
    let initial = control(&mut peer, "scene").await?;
    let entity = initial["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|part| part["kind"] == "points")
        .context("No point source")?;
    let entity_id = entity["entity_idx"].clone();
    let view = entity["view_id"].clone();
    command(&mut peer,json!({"type":"rate_request","request_id":1,"entity_idx":entity_id,"rate_class":"points","hz":7})).await?;
    control(&mut peer, "scene").await?;
    command(
        &mut peer,
        json!({"type":"time_request","timeline":"frame","t":54,"mode":"paused"}),
    )
    .await?;
    let captured = control(&mut peer, "scene").await?;
    assert_eq!(captured["t"], 54);
    let part = captured["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|part| part["kind"] == "points")
        .context("No overridden point source")?;
    let blob = part["blob_ids"][0].as_u64().context("No point blob")?;
    command(&mut peer, json!({"type":"blob_request","blob_ids":[blob]})).await?;
    loop {
        let message = next(&mut peer).await?;
        if let PeerMessage::Binary(bytes) = message {
            let header = Header::decode(&bytes)?;
            assert_eq!(header.blob_id, blob);
            let (tile, _) =
                rerun_xr_protocol::point_style::decode(&bytes[24..], header.minor as u8)?;
            assert_eq!(
                tile.points[0].position,
                [50., 0., 0.],
                "7Hz source grid was not paged independently of global class grids"
            );
            break;
        }
    }
    command(&mut peer,json!({"type":"rate_request","request_id":3,"entity_idx":entity_id,"rate_class":"points","hz":31})).await?;
    loop {
        let message = next(&mut peer).await?;
        if !message.is_text() {
            continue;
        }
        let value: Value = serde_json::from_str(message.to_text()?)?;
        if value["type"] == "error" {
            assert_eq!(value["code"], "rate_request_failed");
            assert_eq!(value["request_id"], 3);
            break;
        }
    }
    // Normal playback advances while the offered epoch remains inspectable.
    command(&mut peer, json!({"type":"time_request","mode":"playing"})).await?;
    loop {
        let scene = control(&mut peer, "scene").await?;
        if scene["t"].as_i64().unwrap() > 54 {
            break;
        }
    }
    command(&mut peer, json!({"type":"time_request","mode":"paused"})).await?;
    // A playing clock frame can already be queued behind the advancing scene.
    // The next time frame is therefore not necessarily this Pause's acknowledgement.
    // Wait for the actual paused clock within the existing socket deadline; errors
    // and unexpected modes still fail rather than being treated as acknowledgement.
    let paused = tokio::time::timeout(Duration::from_secs(30), async {
        for _ in 0..1024 {
            let time = control(&mut peer, "time").await?;
            if time["mode"] == "playing" {
                continue;
            }
            ensure!(time["mode"] == "paused", "Unexpected clock mode: {time}");
            return Ok::<_, anyhow::Error>(time);
        }
        bail!("Missing paused clock acknowledgement")
    })
    .await??;
    assert_eq!(paused["timeline"], "frame");
    ensure!(
        paused["t"].as_i64().is_some_and(|time| time > 54),
        "Pause did not acknowledge the advanced playback cursor: {paused}"
    );
    command(&mut peer,json!({"type":"select_request","request_id":2,"offer_id":captured["selection_offer"],"entity_idx":entity_id,"view_id":view,"entity_path":"/points","space_origin":"/","sample_time":54,"hit":{"kind":"point","primitive_index":0,"pose_index":0,"blob_id":blob,"pos":[50.,0.,0.]}})).await?;
    let selection = control(&mut peer, "selection").await?;
    assert_eq!(selection["t"], 54);
    assert_eq!(selection["rate"]["effective_hz"], 7);
    let position = selection["components"]
        .as_array()
        .unwrap()
        .iter()
        .find(|part| {
            part["component"]
                .as_str()
                .is_some_and(|name| name.ends_with(":positions"))
        })
        .context("No original source position")?;
    assert_eq!(
        position["value"],
        json!([54., 0., 0.]),
        "Inspection returned delivered-grid or newer playback source values instead of the offered cursor"
    );
    peer.close(None).await?;
    Ok(())
}

#[tokio::test]
async fn paged_tensor_controls_validate_committed_source_rows_and_preserve_rejected_settings()
-> Result<()> {
    use re_sdk_types::{
        archetypes as a,
        encodings::{TensorBuffer, TensorData},
    };
    let directory = tempfile::tempdir()?;
    let file = directory.path().join("tensor-controls.rrd");
    let (recording, memory) =
        re_sdk::RecordingStreamBuilder::new("paged_tensor_controls").memory()?;
    recording.set_log_time_enabled(false);
    recording.set_log_tick_enabled(false);
    for (time, offset) in [(0, 0.), (100_000_000, 100.), (300_000_000, 200.)] {
        recording.set_time("capture", re_log_types::TimeCell::from_duration_nanos(time));
        recording.log(
            "tensor",
            &a::Tensor::new(TensorData::new(
                vec![2, 3, 4],
                TensorBuffer::F32(
                    (0..24)
                        .map(|value| value as f32 + offset)
                        .collect::<Vec<_>>()
                        .into(),
                ),
            )),
        )?;
    }
    recording.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(200_000_000),
    );
    recording.log("tensor", &a::Clear::recursive())?;
    recording.flush_blocking()?;
    let messages = memory.take();
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let (mut peer, _running) = open(&file, &directory.path().join("cache"), true).await?;
    let initial = control(&mut peer, "scene").await?;
    let panel = initial["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|part| part["kind"] == "tensor_panel")
        .context("No original tensor panel")?;
    let view = panel["view_id"].clone();
    let entity = panel["entity_idx"].clone();
    let index = 1 - panel["params"]["selection"]["indices"]["0"]
        .as_u64()
        .context("No tensor plane index")?;
    let mut controls = json!({"selection":{"width":{"dimension":2,"invert":false},"height":{"dimension":1,"invert":false},"indices":{"0":index},"sliders":[0]},"colormap":"Turbo","gamma":0.75,"filter":"Bicubic","value_range":[0.,224.]});
    command(&mut peer,json!({"type":"tensor_slice_request","view_id":view,"entity_idx":entity,"controls":controls})).await?;
    let changed = control(&mut peer, "scene").await?;
    let part = changed["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|part| part["kind"] == "tensor_panel")
        .unwrap();
    assert_eq!(part["params"]["gamma"], 0.75);
    assert_ne!(part["blob_ids"], panel["blob_ids"]);
    let selected = part["blob_ids"].clone();
    controls["selection"]["indices"]["0"] = json!(2);
    command(&mut peer,json!({"type":"tensor_slice_request","view_id":view,"entity_idx":entity,"controls":controls})).await?;
    // This error is the expected rejection; the normal helper rejects errors.
    loop {
        let frame = next(&mut peer).await?;
        if let PeerMessage::Text(text) = frame {
            let value: Value = serde_json::from_str(&text)?;
            if value["type"] == "error" {
                assert_eq!(value["code"], "request_failed");
                break;
            }
        }
    }
    for time in [100_000_000, 0, 200_000_000, 300_000_000, 0] {
        command(
            &mut peer,
            json!({"type":"time_request","timeline":"capture","t":time,"mode":"paused"}),
        )
        .await?;
        let scene = control(&mut peer, "scene").await?;
        let panel = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|part| part["kind"] == "tensor_panel");
        if time == 200_000_000 {
            assert!(panel.is_none());
            continue;
        }
        let panel = panel.context("Cleared tensor did not return")?;
        assert_eq!(panel["params"]["gamma"], 0.75);
        if time == 0 {
            assert_eq!(panel["blob_ids"], selected);
        } else {
            assert_ne!(panel["blob_ids"], selected);
        }
    }
    Ok(())
}

#[tokio::test]
async fn batched_ordinary_file_native_ack_pages_drain_beyond_128_original_rows() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("synthetic-batched-long-video.rrd");
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("synthetic-batched-long-video").memory()?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    rec.log_static(
        "video",
        &re_sdk_types::archetypes::VideoStream::new(re_sdk_types::components::VideoCodec::AV1),
    )?;
    // Original transport chunks overlap in time: the first holds both ends,
    // the second the middle. Direct packet-chunk loading alone leaves an
    // unresolved virtual latest-at dependency when ACKs reach ordinal 128.
    for (transport, frame) in (0..32_i64).chain(128..160).chain(32..128).enumerate() {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(BASE + frame * 33_333_333),
        );
        rec.log(
            "video",
            &re_sdk_types::archetypes::VideoStream::update_fields()
                .with_sample(
                    if frame % 30 == 0 {
                        re_video::AV1_TEST_KEYFRAME
                    } else {
                        re_video::AV1_TEST_INTER_FRAME
                    }
                    .to_vec(),
                )
                .with_is_keyframe(frame % 30 == 0),
        )?;
        // Exercise multi-row source chunks rather than one physical chunk per packet.
        if transport == 63 {
            rec.flush_blocking()?;
        }
    }
    rec.flush_blocking()?;
    let messages = memory.take();
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let (mut peer, _running) = open(&file, &temp.path().join("cache"), true).await?;
    let config = control(&mut peer, "video_stream").await?;
    let stream = config["stream_id"].as_u64().context("No stream")?;
    for frame in 0..160_i64 {
        let (header, sample) = packet(&mut peer).await?;
        assert_eq!(sample.pts, BASE + frame * 33_333_333);
        assert_eq!(header.blob_id, (stream << 32) | (frame as u64 + 1));
        assert_eq!(
            sample.data,
            if frame % 30 == 0 {
                re_video::AV1_TEST_KEYFRAME
            } else {
                re_video::AV1_TEST_INTER_FRAME
            }
        );
        command(
            &mut peer,
            json!({"type":"video_ack","stream_id":stream,"sample_id":header.blob_id}),
        )
        .await?;
    }
    Ok(())
}

#[tokio::test]
async fn failed_finite_source_reports_error_to_legacy_peers_without_progress_extension()
-> Result<()> {
    let temp = tempfile::tempdir()?;
    let (mut peer, _running) = open_peer(
        &temp.path().join("missing-source.rrd"),
        &temp.path().join("cache"),
        false,
        true,
    )
    .await?;
    for _ in 0..32 {
        let message = next(&mut peer).await?;
        if !message.is_text() {
            continue;
        }
        let frame: Value = serde_json::from_str(message.to_text()?)?;
        if frame["type"] == "error" {
            assert_eq!(frame["code"], "recording_failed");
            assert!(
                !frame["message"]
                    .as_str()
                    .context("Missing source diagnostic")?
                    .is_empty()
            );
            return Ok(());
        }
    }
    bail!("Legacy peer received no source failure")
}
#[test]
fn source_chunk_profile_is_explicit_and_bounded() {
    assert_eq!(
        Args::try_parse_from(["server", "--file", "source.rrd"])
            .unwrap()
            .replay_chunk_mib,
        256
    );
    assert_eq!(
        Args::try_parse_from([
            "server",
            "--file",
            "source.rrd",
            "--replay-chunk-mib",
            "512"
        ])
        .unwrap()
        .replay_chunk_mib,
        512
    );
    assert!(
        Args::try_parse_from([
            "server",
            "--file",
            "source.rrd",
            "--replay-chunk-mib",
            "513"
        ])
        .is_err()
    );
    assert!(
        Args::try_parse_from(["server", "--file", "source.rrd", "--replay-chunk-mib", "0"])
            .is_err()
    );
}

#[tokio::test]
async fn paged_playback_failure_and_mode_only_pause_acknowledge_the_retained_front_under_pressure()
-> Result<()> {
    let directory = tempfile::tempdir_in(std::env::var("RERUN_XR_PACKAGE_TEST_ROOT")?)?;
    let file = directory.path().join("pause-pressure.rrd");
    {
        let rec = re_sdk::RecordingStreamBuilder::new("pause-pressure").save(&file)?;
        rec.disable_timeline("log_time");
        rec.disable_timeline("log_tick");
        for t in 0..31 {
            rec.set_time(
                "recording",
                re_log_types::TimeCell::from_duration_nanos(t * 1_000_000_000),
            );
            rec.log(
                "points",
                &re_sdk_types::archetypes::Points3D::new([[t as f32, 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
    }
    let (mut peer, running) =
        open_peer(&file, &directory.path().join("cache"), false, false).await?;
    let _ = control(&mut peer, "scene").await?;
    command(&mut peer, json!({"type":"time_request","mode":"playing"})).await?;
    let playing = control(&mut peer, "time").await?;
    assert_eq!(playing["mode"], "playing");
    let scene = control(&mut peer, "scene").await?;
    let mut last_scene = scene["t"].as_i64().unwrap();
    let source = running.owner.source().unwrap();
    let mut pressure = Vec::new();
    loop {
        let available = source.budget.limit() - source.budget.used();
        match source.budget.reserve(available) {
            Ok(charge) => {
                pressure.push(charge);
                break;
            }
            Err(_) => tokio::task::yield_now().await,
        }
    }
    let paused = tokio::time::timeout(Duration::from_secs(5), async {
        let mut diagnostic = false;
        loop {
            let frame = next(&mut peer).await?;
            if !frame.is_text() {
                continue;
            }
            let value: Value = serde_json::from_str(frame.to_text()?)?;
            if value["type"] == "scene" {
                last_scene = value["t"].as_i64().unwrap();
            }
            if value["type"] == "error" {
                ensure!(
                    value["code"] == "request_failed" || value["code"] == "playback_paused",
                    "Unexpected failure: {value}"
                );
                diagnostic |= value["code"] == "playback_paused";
            }
            if value["type"] == "time" && value["mode"] == "paused" {
                ensure!(
                    diagnostic,
                    "Playback stopped without its explicit failure diagnostic"
                );
                break Ok::<_, anyhow::Error>(value);
            }
        }
    })
    .await??;
    assert_eq!(
        paused["t"], last_scene,
        "Failure acknowledged an unadmitted future cursor"
    );
    loop {
        let available = source.budget.limit() - source.budget.used();
        match source.budget.reserve(available) {
            Ok(charge) => {
                pressure.push(charge);
                break;
            }
            Err(_) => tokio::task::yield_now().await,
        }
    }
    assert!(source.budget.reserve(1).is_err());
    command(&mut peer, json!({"type":"time_request","mode":"paused"})).await?;
    let ack = tokio::time::timeout(Duration::from_secs(2), control(&mut peer, "time")).await??;
    assert_eq!(ack["mode"], "paused");
    assert_eq!(ack["t"], last_scene);
    if let Ok(Some(Ok(frame))) = tokio::time::timeout(Duration::from_millis(200), peer.next()).await
        && frame.is_text()
    {
        let value: Value = serde_json::from_str(frame.to_text()?)?;
        if value["type"] == "time" {
            assert_eq!(value["mode"], "paused");
            assert_eq!(value["t"], last_scene);
        }
        ensure!(
            value["type"] != "error",
            "Pure Pause attempted fresh admission: {value}"
        );
    }
    // A resource-starved Resume may reject, but must publish truthful paused
    // clock facts again rather than leave an optimistic/frozen playing mode.
    command(&mut peer, json!({"type":"time_request","mode":"playing"})).await?;
    let rejected = tokio::time::timeout(Duration::from_secs(5), async {
        let mut diagnosed = false;
        loop {
            let frame = next(&mut peer).await?;
            if !frame.is_text() {
                continue;
            }
            let value: Value = serde_json::from_str(frame.to_text()?)?;
            if value["type"] == "error" {
                diagnosed |= value["code"] == "playback_paused";
            }
            if value["type"] == "time" {
                ensure!(
                    value["mode"] == "paused",
                    "Unadmitted Resume published playing"
                );
                ensure!(diagnosed, "Rejected Resume omitted paused diagnostic");
                break Ok::<_, anyhow::Error>(value);
            }
        }
    })
    .await??;
    assert_eq!(rejected["t"], last_scene);
    drop(pressure);
    command(&mut peer, json!({"type":"time_request","mode":"playing"})).await?;
    let resumed = control(&mut peer, "time").await?;
    assert_eq!(resumed["mode"], "playing");
    peer.close(None).await?;
    Ok(())
}
