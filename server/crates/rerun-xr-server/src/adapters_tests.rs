//! Production handlers exercised through real loopback WebSockets, no robot hardware.
use super::*;
use futures::StreamExt;
use tokio_tungstenite::{connect_async, tungstenite::Message as PeerMessage};
type Peer =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
async fn command(peer: &mut Peer, value: Value) -> Result<()> {
    peer.send(PeerMessage::Text(
        (serde_json::to_string(&value)? + "\n").into(),
    ))
    .await?;
    Ok(())
}
async fn control(peer: &mut Peer, kind: &str) -> Result<Value> {
    tokio::time::timeout(Duration::from_secs(10), async {
        loop {
            let message = peer.next().await.context("Control socket closed")??;
            if message.is_text() {
                let value: Value = serde_json::from_str(message.to_text()?)?;
                ensure!(
                    value["type"] != "error",
                    "Unexpected control failure: {value}"
                );
                if value["type"] == kind {
                    return Ok(value);
                }
            }
        }
    })
    .await?
}
async fn open(uri: &str) -> Result<Peer> {
    let (mut peer, _) = connect_async(uri).await?;
    command(&mut peer,json!({"type":"hello_request","protocol":PROTOCOL,"token":"m6-production-test-token","ts_client":1,"max_minor":1,"extensions":["selection","live"]})).await?;
    control(&mut peer, "scene").await?;
    Ok(peer)
}
#[tokio::test]
async fn production_two_client_clock_intents_transactional_no_echo_and_source_control_stop()
-> Result<()> {
    let mut hub = StoreHub::default();
    for msg in rerun_xr_ingest::deterministic_fixture()? {
        hub.ingest(&msg)?;
    }
    let hub = Arc::new(Mutex::new(hub));
    let owner = adapters_session::Owner::start(
        adapters_session::Config {
            dimos: None,
            navigation: None,
            desktop: None,
            mapping: None,
        },
        hub.clone(),
    )?;
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        geo_tiles: None,
        adapters: owner.shared.clone(),
        paged: None,
        hub,
        token: Arc::new("m6-production-test-token".into()),
        auto_layout: false,
        live: None,
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let mut a = open(&uri).await?;
    let mut b = open(&uri).await?;
    let mut original_store = String::new();
    for peer in [&mut a, &mut b] {
        command(peer,json!({"type":"link_request","action":"join","request_id":1,"group":"production","authority":"clients","desktop":false})).await?;
        let ack = control(peer, "link_result").await?;
        assert_eq!(ack["ok"], true);
        original_store = ack["update"]["store_id"].as_str().unwrap().to_owned();
    }
    // Exact same cursor, only explicit modes/speeds change. All authoritative
    // resulting clocks must propagate despite unchanged source time.
    let mut revision = 1;
    for (index, speed) in [0.5, 1., 2., 3., 5., 10.].into_iter().enumerate() {
        command(
            &mut a,
            json!({"type":"time_request","mode":"paused","speed":speed}),
        )
        .await?;
        let update = loop {
            let u = control(&mut b, "link_update").await?;
            if u["update"]["revision"].as_u64().unwrap() > revision {
                break u;
            }
        };
        revision = update["update"]["revision"].as_u64().unwrap();
        assert_eq!(update["update"]["playback"]["speed"], speed);
        assert_eq!(update["update"]["playback"]["mode"], "paused");
        if index == 0 {
            assert!(update["update"]["revision"].as_u64().unwrap() > 1);
        }
    }
    command(
        &mut b,
        json!({"type":"recording_request","store_id":original_store}),
    )
    .await?;
    assert!(
        control(&mut b, "link_revoked").await?["reason"]
            .as_str()
            .unwrap()
            .contains("Recording")
    );
    command(&mut b,json!({"type":"link_request","action":"join","request_id":2,"group":"production","authority":"clients","desktop":false})).await?;
    assert_eq!(control(&mut b, "link_result").await?["ok"], true);
    command(
        &mut b,
        json!({"type":"link_request","action":"leave","request_id":3}),
    )
    .await?;
    assert_eq!(control(&mut b, "link_result").await?["linked"], false);
    command(
        &mut a,
        json!({"type":"writeback_request","kind":"stop","request_id":1}),
    )
    .await?;
    let stopped = control(&mut a, "writeback").await?;
    assert_eq!(stopped["ok"], false);
    assert!(
        stopped["reason"]
            .as_str()
            .unwrap()
            .contains("not configured")
    );
    a.close(None).await?;
    b.close(None).await?;
    task.abort();
    owner.shutdown().await;
    Ok(())
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn production_live_peers_share_all_nine_clock_modes_without_echo() -> Result<()> {
    use rerun_xr_ingest::live::{owner::LiveSource, store::LiveOptions};
    let hub = Arc::new(Mutex::new(StoreHub::default()));
    let (mut source, address) =
        LiveSource::serve("127.0.0.1:0".parse()?, hub.clone(), LiveOptions::default())?;
    let rec = re_sdk::RecordingStreamBuilder::new("m6_original_anchor_live_regression")
        .connect_grpc_opts(format!("rerun+http://{address}/proxy"))?;
    rec.set_time_sequence("frame", 1);
    rec.log(
        "world/points",
        &re_sdk_types::archetypes::Points3D::new([[1., 2., 3.]]),
    )?;
    rec.set_time_sequence("frame", 100);
    rec.log(
        "world/points",
        &re_sdk_types::archetypes::Points3D::new([[2., 3., 4.]]),
    )?;
    rec.flush_blocking()?;
    tokio::time::timeout(Duration::from_secs(10), async {
        loop {
            let ready = {
                let h = hub.lock().unwrap();
                h.catalog()
                    .into_iter()
                    .find(|r| r.recording)
                    .is_some_and(|r| {
                        h.timeline_info(&r.store_id).is_ok_and(|t| {
                            t.iter().any(|i| i.name == "frame" && i.range == [1, 100])
                        })
                    })
            };
            if ready {
                break;
            }
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    })
    .await?;
    let adapters = adapters_session::Owner::start(
        adapters_session::Config {
            dimos: None,
            navigation: None,
            desktop: None,
            mapping: None,
        },
        hub.clone(),
    )?;
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        geo_tiles: None,
        adapters: adapters.shared.clone(),
        paged: None,
        hub,
        token: Arc::new("m6-production-test-token".into()),
        auto_layout: false,
        live: Some(source.handle()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let mut a = open(&uri).await?;
    let mut b = open(&uri).await?;
    let mut revision = 0;
    for peer in [&mut a, &mut b] {
        command(
            peer,
            json!({"type":"time_request","timeline":"frame","t":1,"mode":"paused"}),
        )
        .await?;
        control(peer, "scene").await?;
        command(peer,json!({"type":"link_request","action":"join","request_id":1,"group":"live9","authority":"clients","desktop":false})).await?;
        let ack = control(peer, "link_result").await?;
        assert_eq!(ack["ok"], true);
        revision = ack["update"]["revision"].as_u64().unwrap();
    }
    for mode in ["paused", "playing", "follow_live"] {
        for speed in [0.5, 1., 2., 3., 5., 10.] {
            let mut frame = json!({"type":"time_request","mode":mode,"speed":speed});
            if mode != "follow_live" {
                frame["timeline"] = json!("frame");
                frame["t"] = json!(1);
            }
            command(&mut a, frame).await?;
            let update = loop {
                let u = control(&mut b, "link_update").await?;
                if u["update"]["revision"].as_u64().unwrap() > revision {
                    break u;
                }
            };
            revision = update["update"]["revision"].as_u64().unwrap();
            assert_eq!(
                update["update"]["playback"],
                json!({"mode":mode,"speed":speed})
            );
        }
    }
    a.close(None).await?;
    b.close(None).await?;
    task.abort();
    drop(rec);
    source.request_close();
    tokio::task::spawn_blocking(move || source.close()).await??;
    adapters.shutdown().await;
    Ok(())
}
