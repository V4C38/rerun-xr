//! Real loopback sockets around the production writer, without SDK/source fixtures.
use super::{
    compression::{TEST_PAUSE, TestPause},
    policy::Limit,
    transport,
};
use axum::{
    Router,
    extract::{
        State,
        ws::{Message, WebSocketUpgrade},
    },
    response::IntoResponse,
    routing::get,
};
use futures::{SinkExt, StreamExt};
use rerun_xr_protocol::Header;
use std::sync::{
    Arc, LazyLock,
    atomic::{AtomicUsize, Ordering},
};
use tokio::sync::Mutex;
use tokio_tungstenite::{connect_async, tungstenite::Message as ClientMessage};
static SERIAL: LazyLock<Mutex<()>> = LazyLock::new(|| Mutex::new(()));
#[derive(Clone)]
struct Config {
    frame: Arc<Vec<u8>>,
    used: Arc<AtomicUsize>,
    zstd: bool,
    network: bool,
    codec_workspace: bool,
}
struct Loan(Arc<AtomicUsize>, usize);
impl Drop for Loan {
    fn drop(&mut self) {
        self.0.fetch_sub(self.1, Ordering::AcqRel);
    }
}
async fn handler(ws: WebSocketUpgrade, State(config): State<Config>) -> impl IntoResponse {
    ws.on_upgrade(move |raw| async move {
        let mut socket = transport::WebSocket::new(raw);
        let used = config.used.clone();
        let codec_workspace = config.codec_workspace;
        let admit: transport::Admission = Arc::new(move |n, _| {
            anyhow::ensure!(
                codec_workspace || n != rerun_xr_protocol::compression::CONTEXT_BOUND + 64 * 1024,
                "codec workspace refused"
            );
            used.fetch_add(n, Ordering::AcqRel);
            Ok(Box::new(Loan(used.clone(), n)))
        });
        socket.configure_compression(config.zstd, Some(admit.clone()));
        if config.network {
            socket.configure(Limit(8_000_000), Some(admit));
        }
        if !socket.try_blob(&config.frame).unwrap() {
            return;
        }
        while let Some(Ok(message)) = socket.recv().await {
            match message {
                Message::Text(text) if text == "control" => {
                    if socket
                        .send(Message::Text("control_ack".into()))
                        .await
                        .is_err()
                    {
                        break;
                    }
                }
                Message::Text(text) if text == "cancel" => {
                    socket.cancel_blobs();
                    if socket
                        .send(Message::Text("cancel_ack".into()))
                        .await
                        .is_err()
                    {
                        break;
                    }
                }
                Message::Close(_) => break,
                _ => {}
            }
        }
    })
}
async fn server(
    zstd: bool,
    network: bool,
    minor: u16,
) -> (String, Config, tokio::task::JoinHandle<()>) {
    server_profile(zstd, network, minor, true).await
}
async fn server_profile(
    zstd: bool,
    network: bool,
    minor: u16,
    codec_workspace: bool,
) -> (String, Config, tokio::task::JoinHandle<()>) {
    let payload = vec![42; 1024 * 1024];
    let frame = Header {
        fourcc: *b"TEST",
        minor,
        flags: 0,
        blob_id: 0xfedcba9876543210,
        entity_idx: 7,
        payload_len: payload.len() as u32,
    }
    .encode(&payload)
    .unwrap();
    let config = Config {
        frame: Arc::new(frame),
        used: Arc::new(AtomicUsize::new(0)),
        zstd,
        network,
        codec_workspace,
    };
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let url = format!("ws://{}/", listener.local_addr().unwrap());
    let app = Router::new()
        .route("/", get(handler))
        .with_state(config.clone());
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    (url, config, task)
}
async fn released(used: &AtomicUsize) {
    for _ in 0..3000 {
        if used.load(Ordering::Acquire) == 0 {
            return;
        }
        tokio::time::sleep(std::time::Duration::from_millis(1)).await;
    }
    panic!("Compression/queue memory lease leaked");
}
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn generic_zstd_writer_and_legacy_have_identical_canonical_identity() {
    let _serial = SERIAL.lock().await;
    for (zstd, network, minor) in [
        (false, false, 0),
        (true, false, 0),
        (true, true, 0),
        (true, true, 1),
    ] {
        let (url, config, server) = server(zstd, network, minor).await;
        let (mut peer, _) = connect_async(url).await.unwrap();
        let mut assembled = Vec::new();
        let wire = loop {
            let item = tokio::time::timeout(std::time::Duration::from_secs(3), peer.next())
                .await
                .unwrap()
                .unwrap()
                .unwrap();
            if let ClientMessage::Binary(bytes) = item {
                if bytes.starts_with(b"NSEG") {
                    let header = Header::decode(&bytes).unwrap();
                    assert_eq!(header.entity_idx, 0);
                    let total = u32::from_le_bytes(bytes[24..28].try_into().unwrap()) as usize;
                    let offset = u32::from_le_bytes(bytes[28..32].try_into().unwrap()) as usize;
                    assert_eq!(offset, assembled.len());
                    assembled.extend_from_slice(&bytes[32..]);
                    if assembled.len() == total {
                        break assembled;
                    }
                } else {
                    break bytes.to_vec();
                }
            }
        };
        assert_eq!(
            rerun_xr_protocol::compression::decode(&wire, zstd)
                .unwrap()
                .as_ref(),
            config.frame.as_slice()
        );
        assert_eq!(
            Header::decode_wire(&wire).unwrap().flags,
            if zstd { 1 } else { 0 }
        );
        if zstd {
            assert!(wire.len() < config.frame.len() / 10);
        }
        peer.close(None).await.unwrap();
        drop(peer);
        server.abort();
        released(&config.used).await;
    }
}
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn controls_preempt_cpu_work_and_cancel_does_not_release_running_worker_memory() {
    let _serial = SERIAL.lock().await;
    let pause = Arc::new(TestPause::default());
    *TEST_PAUSE.lock().unwrap() = Some(pause.clone());
    let (url, config, server) = server(true, true, 0).await;
    let (mut peer, _) = connect_async(url).await.unwrap();
    for _ in 0..2000 {
        if pause.entered.load(Ordering::Acquire) {
            break;
        }
        tokio::time::sleep(std::time::Duration::from_millis(1)).await;
    }
    assert!(pause.entered.load(Ordering::Acquire));
    assert!(config.used.load(Ordering::Acquire) > 1024 * 1024);
    peer.send(ClientMessage::Text("control".into()))
        .await
        .unwrap();
    let reply = tokio::time::timeout(std::time::Duration::from_millis(250), peer.next())
        .await
        .unwrap()
        .unwrap()
        .unwrap();
    assert_eq!(reply, ClientMessage::Text("control_ack".into()));
    peer.send(ClientMessage::Text("cancel".into()))
        .await
        .unwrap();
    loop {
        let reply = tokio::time::timeout(std::time::Duration::from_millis(250), peer.next())
            .await
            .unwrap()
            .unwrap()
            .unwrap();
        if reply == ClientMessage::Text("cancel_ack".into()) {
            break;
        }
        if let ClientMessage::Text(value) = reply {
            assert!(value.contains("network_cancel"));
        } else {
            panic!("Cancelled resource published");
        }
    }
    assert!(
        config.used.load(Ordering::Acquire) > 1024 * 1024,
        "CPU job released its leases before actually ending"
    );
    pause.release.store(true, Ordering::Release);
    peer.close(None).await.unwrap();
    drop(peer);
    server.abort();
    released(&config.used).await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn rejected_optional_codec_workspace_preserves_admitted_raw_delivery() {
    let _serial = SERIAL.lock().await;
    let (url, config, server) = server_profile(true, false, 0, false).await;
    let (mut peer, _) = connect_async(url).await.unwrap();
    let bytes = tokio::time::timeout(std::time::Duration::from_secs(3), peer.next())
        .await
        .unwrap()
        .unwrap()
        .unwrap();
    let ClientMessage::Binary(bytes) = bytes else {
        panic!("Expected admitted raw resource")
    };
    assert_eq!(bytes.as_ref(), config.frame.as_slice());
    assert_eq!(Header::decode(&bytes).unwrap().flags, 0);
    peer.close(None).await.unwrap();
    drop(peer);
    server.abort();
    released(&config.used).await;
}
