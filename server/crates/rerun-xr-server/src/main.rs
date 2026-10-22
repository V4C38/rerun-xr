mod adapters_session;
mod audio_coordinator;
mod audio_session;
mod audio_socket;
mod categorical_session;
mod connectivity_clock;
#[cfg(test)]
mod connectivity_tests;
mod control_request;
mod distribution;
#[cfg(test)]
mod geo_integration_tests;
mod geo_session;
mod geo_tiles;
mod goal_feedback_session;
mod graph_session;
mod grid_session;
mod image_admission;
mod image_session;
#[cfg(test)]
mod integration_tests;
mod live_session;
mod metadata_chunks;
mod navigation_session;
mod network;
mod paging_inspection;
mod paging_placements;
mod paging_prefetch;
mod paging_requests;
mod paging_session;
mod paging_socket;
mod paging_tables;
mod paging_video;
#[cfg(test)]
mod paging_video_tests;
#[cfg(test)]
mod panels_integration_tests;
mod panels_session;
mod placement_admission;
#[cfg(test)]
mod placement_selection_tests;
mod placement_session;
mod playback;
mod pose_session;
mod primitive_counts;
#[cfg(test)]
mod recorded_2d_tests;
mod recorded_auxiliary;
mod recorded_depth;
mod recorded_history;
mod recorded_views;
#[allow(dead_code)]
mod retained_placements;
mod scene_parts;
mod source_cli;
mod spatial_session;
mod splat_session;
mod table_session;
mod tensor_session;
mod video_delivery;
mod video_session;
mod video_transcode;
mod views;
mod volume_session;
mod writeback_session;
use anyhow::{Context, Result, bail, ensure};
use axum::{
    Router,
    extract::{State, WebSocketUpgrade, ws::Message},
    response::Response,
    routing::get,
};
use clap::{ArgGroup, Parser};
#[cfg(test)]
use futures::SinkExt;
use network::transport::WebSocket;
use rerun_xr_ingest::StoreHub;
use rerun_xr_protocol::{Header, PROTOCOL, PointTile, blob_id};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    net::SocketAddr,
    path::PathBuf,
    sync::{Arc, Mutex},
    time::{Duration, SystemTime, UNIX_EPOCH},
};

#[derive(Parser, Clone)]
#[command(
    name = "rerun-xr-server",
    version,
    about = "Rerun XR recording replay and live source server",
    group(ArgGroup::new("source").required(true).args(["file", "connect", "serve", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture", "depth_formats_fixture", "camera_same_entity_fixture", "doctor"]))
)]
struct Args {
    /// Print host/platform/optional decoder diagnostics without opening a source.
    #[arg(long)]
    doctor: bool,
    /// Explicit DimOS side-channel endpoint; never autodiscovered.
    #[arg(long)]
    dimos: Option<String>,
    /// Exact recording/view-origin to planner-world affine calibration JSON.
    #[arg(long, requires = "dimos")]
    dimos_navigation: Option<PathBuf>,
    /// Pinned loopback desktop ViewerControl endpoint.
    #[arg(long, requires = "viewer_store_map")]
    viewer_control: Option<String>,
    /// Explicit original source StoreID -> desktop StoreID JSON object.
    #[arg(long, requires = "viewer_control")]
    viewer_store_map: Option<PathBuf>,
    #[arg(long, conflicts_with_all = ["connect", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    file: Option<PathBuf>,
    /// Preserve the original eager finite-file path explicitly.
    #[arg(long)]
    eager_file: bool,
    /// Explicit external cache location; scripts/dev defaults under Builds.
    #[arg(long)]
    paging_cache: Option<PathBuf>,
    /// Shared source pages, metadata, conversion and session models.
    #[arg(long, default_value_t = 2048)]
    replay_memory_mib: u64,
    /// Maximum encoded or decoded source chunk; all allocations still share replay memory.
    #[arg(long, default_value_t = 256, value_parser = clap::value_parser!(u64).range(1..=512))]
    replay_chunk_mib: u64,
    #[arg(long, conflicts_with_all = ["file", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    connect: Option<String>,
    #[arg(long, conflicts_with_all = ["robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    fixture: bool,
    #[arg(long, conflicts_with_all = ["mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    robotics_fixture: bool,
    #[arg(long, conflicts_with_all = ["depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    mesh_fixture: bool,
    #[arg(long, conflicts_with_all = ["image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    depth_fixture: bool,
    #[arg(long, conflicts_with_all = ["encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    image_fixture: bool,
    #[arg(long, conflicts_with_all = ["camera_image_fixture", "rgbd_fixture"])]
    encoded_image_fixture: bool,
    #[arg(long, conflicts_with = "rgbd_fixture")]
    camera_image_fixture: bool,
    #[arg(long)]
    rgbd_fixture: bool,
    #[arg(long, conflicts_with_all = ["file", "connect", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture"])]
    depth_formats_fixture: bool,
    #[arg(long, conflicts_with_all = ["file", "connect", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture", "depth_formats_fixture"])]
    camera_same_entity_fixture: bool,
    #[arg(long, default_value = "0.0.0.0:9880")]
    bind: SocketAddr,
    /// Also serve TLS on loopback (LAN binding always requires TLS).
    #[arg(long)]
    tls: bool,
    #[arg(long, default_value = "127.0.0.1:9881")]
    status_bind: SocketAddr,
    #[arg(long)]
    advertise_host: Option<String>,
    #[arg(long, default_value = "RerunXR host")]
    host_name: String,
    /// Opt-in public PIN locator registration; never needed for IP/PIN or QR.
    #[arg(long)]
    pairing_relay: Option<String>,
    #[arg(long)]
    no_discovery: bool,
    /// Receive a continuous SDK stream on a local Rerun gRPC endpoint.
    #[arg(long)]
    serve: Option<SocketAddr>,
    /// Total live source memory budget, including queue, decoder and app reservations.
    #[arg(long, default_value_t = 2048)]
    live_memory_mib: u64,
    /// Local root for recorded ROS package/file mesh resources. No network fetching.
    #[arg(long)]
    ros_resource_root: Option<PathBuf>,
    #[arg(long)]
    no_map_tiles: bool,
    #[arg(long)]
    map_tile_cache: Option<PathBuf>,
    #[arg(long)]
    map_tile_directory: Option<PathBuf>,
    #[arg(long)]
    map_tile_url: Option<String>,
    #[arg(
        long,
        default_value = "rerun-xr/0.1 (recording viewer; current viewport tiles)"
    )]
    map_user_agent: String,
}
#[derive(Clone)]
struct App {
    adapters: Arc<adapters_session::Shared>,
    geo_tiles: Option<Arc<geo_tiles::Service>>,
    paged: Option<Arc<paging_session::FileOwner>>,
    hub: Arc<Mutex<StoreHub>>,
    token: Arc<String>,
    auto_layout: bool,
    live: Option<rerun_xr_ingest::live::owner::LiveSourceHandle>,
}
fn now() -> f64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs_f64()
}

fn main() -> Result<()> {
    let runtime = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .enable_all()
        .build()?;
    let result = runtime.block_on(run());
    runtime.shutdown_timeout(Duration::from_secs(3));
    result
}
async fn run() -> Result<()> {
    let mut args = Args::parse_from(source_cli::normalize(std::env::args_os())?);
    if args.doctor {
        println!(
            "{}",
            serde_json::to_string_pretty(&distribution::diagnostics())?
        );
        return Ok(());
    }
    let source_origin = if let Some(path) = &args.file {
        rerun_xr_ingest::source::input_origin(path)?
    } else if let Some(uri) = &args.connect {
        format!("proxy:{uri}")
    } else if let Some(address) = args.serve {
        format!("ingress:{address}")
    } else {
        "synthetic:fixture".into()
    };
    let network_config = rerun_xr_connectivity::server::Config {
        bind: args.bind,
        force_tls: args.tls,
        status_bind: args.status_bind,
        advertise_host: args.advertise_host.take(),
        name: args.host_name.clone(),
        source_name: args
            .file
            .as_ref()
            .map(|path| rerun_xr_ingest::source::input_label(path)),
        source_origin,
        token: std::env::var("RERUN_XR_TOKEN").ok(),
        discovery: !args.no_discovery,
        relay: args.pairing_relay.as_deref().map(str::parse).transpose()?,
    };
    let adapter_config = adapters_session::Config {
        dimos: args.dimos.take(),
        navigation: args.dimos_navigation.take(),
        desktop: args.viewer_control.take(),
        mapping: args.viewer_store_map.take(),
    };
    let connect = args.connect.take();
    let serve = args.serve;
    if let Some(address) = serve {
        ensure!(
            address.ip().is_loopback(),
            "SDK ingress requires a loopback address until authenticated remote ingress is available"
        );
    }
    let live_input = connect.is_some() || serve.is_some();
    let auto_layout = args.file.is_some() || live_input;
    let live_options = rerun_xr_ingest::live::store::LiveOptions {
        memory_limit: args
            .live_memory_mib
            .checked_mul(1024 * 1024)
            .context("Live memory limit overflow")?,
        ..Default::default()
    };
    if live_input {
        live_options.validate()?;
    }
    let cache = args.paging_cache.take().or_else(|| {
        std::env::var_os("RERUN_XR_BUILDS").map(|path| PathBuf::from(path).join("paging-cache"))
    });
    let mut network_replay_budget = None;
    let mut _network_replay_memory = None;
    let paged = if !args.eager_file
        && args.serve.is_none()
        && args.connect.is_none()
        && args.file.as_ref().is_some_and(|path| {
            rerun_xr_ingest::source::is_local_recording(path)
                && path
                    .extension()
                    .is_some_and(|extension| extension.eq_ignore_ascii_case("rrd"))
        })
        && let Some(cache) = cache
    {
        ensure!(
            (512..=16384).contains(&args.replay_memory_mib),
            "Replay process memory must be512..16384MiB"
        );
        let bytes = args
            .replay_memory_mib
            .checked_mul(1024 * 1024)
            .context("Replay memory bound overflow")?;
        Some(paging_session::FileOwner::start_with_limits(
            args.file.take().unwrap(),
            cache,
            {
                let budget = rerun_xr_ingest::paging::budget::PageBudget::new(bytes)?;
                if network_config.force_tls || !network_config.bind.ip().is_loopback() {
                    _network_replay_memory =
                        Some(budget.reserve(rerun_xr_connectivity::NETWORK_MEMORY_ALLOWANCE)?);
                }
                network_replay_budget = Some(budget.clone());
                budget
            },
            rerun_xr_ingest::paging::source::PagingLimits {
                chunk_bytes: args.replay_chunk_mib * 1024 * 1024,
                ..Default::default()
            },
        ))
    } else {
        None
    };
    let geo_args = args.clone();
    let preparing = paged.is_some();
    let hub = tokio::task::spawn_blocking(move || -> Result<_> {
        if preparing {Ok(StoreHub::default())} else if let Some(path) = args.file {
            if !rerun_xr_ingest::source::is_local_recording(&path) {
                let (hub,report) = rerun_xr_ingest::source::load_with_limits(path.to_str().context("Source path must be UTF-8")?,Duration::from_secs(300),false,args.ros_resource_root.clone(),rerun_xr_ingest::source::SourceLimits {file_bytes:args.replay_chunk_mib*1024*1024,input_bytes:args.replay_memory_mib.checked_mul(1024*1024).context("Import byte limit overflow")?,retained_chunk_bytes:args.replay_memory_mib.checked_mul(1024*1024).context("Import byte limit overflow")?,..Default::default()})?;
                eprintln!("Imported source: {}",serde_json::to_string(&report)?);
                Ok(hub)
            } else {rerun_xr_ingest::open_rrd(&path)}
        } else if live_input {
            Ok(StoreHub::default())
        } else if args.fixture || args.robotics_fixture || args.mesh_fixture || args.depth_fixture || args.image_fixture || args.encoded_image_fixture || args.camera_image_fixture || args.rgbd_fixture || args.depth_formats_fixture || args.camera_same_entity_fixture {
            let mut hub = StoreHub::default();
            let messages = if args.camera_same_entity_fixture {
                rerun_xr_ingest::images::same_entity_camera_fixture()?
            } else if args.depth_formats_fixture {
                rerun_xr_ingest::depth::depth_formats_fixture()?
            } else if args.rgbd_fixture {
                rerun_xr_ingest::depth::rgbd_fixture()?
            } else if args.camera_image_fixture {
                rerun_xr_ingest::images::camera_fixture()?
            } else if args.encoded_image_fixture {
                rerun_xr_ingest::images::encoded_fixture()?
            } else if args.image_fixture {
                rerun_xr_ingest::images::fixture()?
            } else if args.depth_fixture {
                rerun_xr_ingest::depth::fixture()?
            } else if args.mesh_fixture {
                rerun_xr_ingest::meshes::fixture()?
            } else if args.robotics_fixture {
                rerun_xr_ingest::robotics::fixture()?
            } else {
                rerun_xr_ingest::deterministic_fixture()?
            };
            for message in messages {
                hub.ingest(&message)?;
            }
            Ok(hub)
        } else {
            bail!("Choose --file, --connect, --serve, --fixture, --robotics-fixture, --mesh-fixture, --depth-fixture, --image-fixture, --encoded-image-fixture, --camera-image-fixture, or --rgbd-fixture");
        }
    })
    .await??;
    let hub = paged
        .as_ref()
        .map(|source| source.metadata.clone())
        .unwrap_or_else(|| Arc::new(Mutex::new(hub)));
    // Keep the owner alive until the WebSocket server has shut down. Handles never own its worker.
    let mut live_owner = if let Some(uri) = connect {
        Some(rerun_xr_ingest::live::owner::LiveSource::connect(
            uri,
            hub.clone(),
            live_options,
        )?)
    } else if let Some(address) = serve {
        let (owner, bound) =
            rerun_xr_ingest::live::owner::LiveSource::serve(address, hub.clone(), live_options)?;
        println!("SDK ingress: rerun+http://{bound}/proxy");
        Some(owner)
    } else {
        None
    };
    let live = live_owner.as_ref().map(|owner| owner.handle());
    // This allowance includes all 16 bounded status snapshots plus HTTP/TLS scratch.
    // The paged adapter reserves this same allowance from its PageBudget, not a second budget.
    let _network_memory = if network_config.force_tls || !network_config.bind.ip().is_loopback() {
        live.as_ref()
            .map(|source| {
                source.reserve_application(rerun_xr_connectivity::NETWORK_MEMORY_ALLOWANCE)
            })
            .transpose()?
    } else {
        None
    };
    let adapter_owner = adapters_session::Owner::start(adapter_config, hub.clone())?;
    let adapters = adapter_owner.shared.clone();
    let status_live = live.clone();
    let network_lease: Arc<dyn Send + Sync> = Arc::new((_network_memory, _network_replay_memory));
    let geo_tiles = geo_tiles::configure(&geo_args, paged.clone(), live.clone())?;
    let server = rerun_xr_connectivity::server::Server::start(network_config, |binding| {
        binding.gate.retain_network_lease(network_lease.clone());
        Router::new()
            .route("/ws", get(upgrade))
            .route("/rerun-xr", get(upgrade))
            .route("/health", get(|| async { "RerunXRServer\n" }))
            .with_state(App {
                adapters: adapters.clone(),
                geo_tiles,
                paged: paged.clone(),
                hub,
                token: Arc::new(binding.token.expose().into()),
                auto_layout,
                live,
            })
    })
    .await?;
    if let Some(host) = server.gate.host() {
        if let Some(budget) = network_replay_budget {
            let owner = paged.clone();
            host.status().set_memory_meter(Arc::new(move || {
                if owner
                    .as_ref()
                    .is_some_and(|owner| owner.finished() && owner.source().is_none())
                {
                    return Some(rerun_xr_connectivity::status::Memory::default());
                }
                Some(rerun_xr_connectivity::status::Memory {
                    charged_bytes: budget.used(),
                    peak_bytes: budget.peak(),
                    limit_bytes: budget.limit(),
                })
            }))?;
        } else if let Some(source) = status_live {
            let peak = std::sync::Arc::new(std::sync::atomic::AtomicU64::new(0));
            host.status().set_memory_meter(Arc::new(move || {
                let (used, limit) = source.memory_usage().ok()?;
                let maximum = peak
                    .fetch_max(used, std::sync::atomic::Ordering::Relaxed)
                    .max(used);
                Some(rerun_xr_connectivity::status::Memory {
                    charged_bytes: used,
                    peak_bytes: maximum,
                    limit_bytes: limit,
                })
            }))?;
        }
    }
    let scheme = if server.status_address.is_some() {
        "wss"
    } else {
        "ws"
    };
    println!(
        "RerunXRServer {scheme}://{}:{}/rerun-xr",
        server.advertised_host,
        server.address.port()
    );
    if let Some(status) = server.status_address {
        println!("Open http://{status}/ on this host to pair a headset or scan its QR code.");
    }
    if std::io::IsTerminal::is_terminal(&std::io::stdout())
        && let Some(code) = server.terminal_qr()?
    {
        println!(
            "Scan this temporary connect code from the headset wizard:
{code}"
        );
    }
    rerun_xr_connectivity::shutdown::signal().await?;
    // Priority Stop is delivered before WebSocket/source cancellation and drain.
    adapter_owner.shutdown().await;
    if let Some(owner) = live_owner.as_ref() {
        owner.request_close();
    }
    let network_result = server.stop().await;

    if let Some(owner) = &paged {
        owner.cancel();
    }
    if let Some(mut owner) = live_owner.take() {
        tokio::time::timeout(
            Duration::from_secs(3),
            tokio::task::spawn_blocking(move || owner.close()),
        )
        .await
        .context("Live source shutdown exceeded 3s")???;
    }
    network_result?;
    Ok(())
}
async fn upgrade(
    ws: WebSocketUpgrade,
    State(app): State<App>,
    gate: Option<axum::Extension<rerun_xr_connectivity::session::SessionGate>>,
) -> Response {
    // Client commands are bounded JSON; large source blobs travel in the opposite direction.
    let max_frame = 64 * 1024;
    ws.max_message_size(max_frame)
        .max_frame_size(max_frame)
        .on_upgrade(move |socket| async move {
            let operation = async move {
                let socket = WebSocket::new(socket);
                if let Some(source) = app.paged.clone() {
                    paging_socket::session(socket, app, source).await
                } else {
                    session(socket, app).await
                }
            };
            let result = if let Some(axum::Extension(gate)) = gate {
                gate.scope(operation).await
            } else {
                operation.await
            };
            if let Err(error) = result {
                eprintln!("Session ended: {error:#}");
            }
        })
}
async fn send(socket: &mut WebSocket, value: Value) -> Result<()> {
    let encoded = serde_json::to_string(&value)? + "\n";
    ensure!(
        encoded.len() <= 4 * 1024 * 1024,
        "Outbound control frame exceeds the client 4 MiB limit"
    );
    tokio::select! {_ =rerun_xr_connectivity::session::cancelled()=>bail!("Host shutting down"),result=socket.send(Message::Text(encoded.into()))=>result?}
    rerun_xr_connectivity::session::publish(&value)?;
    if value["type"] == "scene" && value["network_budget"].is_object() {
        let (wire, messages, segments, queued, peak) = socket.counters();
        let status = json!({"type":"network_status","budget":value["network_budget"],"wire_bytes":wire,"messages":messages,"segments":segments,"queued_bytes":queued,"peak_queue_bytes":peak,"elapsed_seconds":socket.elapsed_seconds(),"ts_server":now(),"measurement":"WebSocket framed bytes; excludes TLS/TCP/IP overhead"});
        socket
            .send(Message::Text(
                (serde_json::to_string(&status)? + "\n").into(),
            ))
            .await?;
    }
    Ok(())
}
async fn send_negotiated(socket: &mut WebSocket, value: Value, enabled: bool) -> Result<()> {
    if value["type"] == "recordings" {
        rerun_xr_connectivity::session::publish(&value)?;
    }
    let frames = match metadata_chunks::encode(value, enabled) {
        Ok(frames) => frames,
        Err(error) => {
            failure(socket, "metadata_limit", &error).await?;
            return Err(error);
        }
    };
    for frame in frames {
        send(socket, frame).await?;
    }
    Ok(())
}
async fn failure(socket: &mut WebSocket, code: &str, error: impl std::fmt::Display) -> Result<()> {
    send(
        socket,
        json!({"type":"error", "code":code, "message":error.to_string()}),
    )
    .await
}
#[derive(Deserialize)]
#[serde(tag = "type")]
enum Request {
    #[serde(rename = "navigation_pose_request")]
    GoalPose { request_id: u64 },
    #[serde(rename = "writeback_request")]
    Writeback(rerun_xr_adapters::control::Request),
    #[serde(rename = "link_request")]
    Link {
        request_id: u64,
        action: String,
        group: Option<String>,
        authority: Option<String>,
        desktop: Option<bool>,
    },
    #[serde(rename = "hello_request")]
    Hello {
        protocol: String,
        token: String,
        host_identity: Option<Value>,
        client: Option<Value>,
        ts_client: f64,
        rates: Option<Value>,
        budgets: Option<Value>,
        min_rates: Option<f64>,
        extensions: Option<Vec<String>>,
        max_minor: Option<u16>,
        decoders: Option<Vec<String>>,
    },
    #[serde(rename = "recording_request")]
    Recording { store_id: String },
    #[serde(rename = "time_request")]
    Time {
        timeline: Option<String>,
        t: Option<i64>,
        mode: Option<String>,
        speed: Option<f64>,
    },
    #[serde(rename = "step_request")]
    Step { direction: i32 },
    #[serde(rename = "plot_window_request")]
    PlotWindow {
        view_id: u32,
        start: i64,
        end: i64,
        pixels: u32,
    },
    #[serde(rename = "client_pose")]
    ClientPose(network::pose::ClientPose),
    #[serde(rename = "network_budget_request")]
    NetworkBudget(network::BudgetRequest),
    #[serde(rename = "splat_view_request")]
    SplatView {
        view_from_root: [f64; 16],
        focal: [f64; 2],
        tan_half_fov: [f64; 2],
    },
    #[serde(rename = "textlog_request")]
    TextLog(panels_session::TextLogRequest),
    #[serde(rename = "tensor_slice_request")]
    TensorSlice(tensor_session::Request),
    #[serde(rename = "geo_view_request")]
    GeoView(geo_session::Request),
    #[serde(rename = "categorical_view_request")]
    CategoricalView(categorical_session::Request),
    #[serde(rename = "table_request")]
    Table(table_session::Request),
    #[serde(rename = "audio_window_request")]
    AudioWindow(audio_session::WindowRequest),
    #[serde(rename = "video_failed")]
    VideoFailed {
        stream_id: u32,
        entity_idx: u32,
        reason: String,
    },
    #[serde(rename = "video_ack")]
    VideoAck { stream_id: u32, sample_id: u64 },
    #[serde(rename = "blob_request")]
    Blob { blob_ids: Vec<u64> },
    #[serde(rename = "select_request")]
    Select(selection_session::Select),
    #[serde(rename = "rate_request")]
    Rate(selection_session::Rate),
    #[serde(rename = "budget_request")]
    Budget {
        rates: Option<Value>,
        budgets: Option<Value>,
    },
    #[serde(rename = "subscribe_request")]
    Subscribe {
        views: Vec<u32>,
        #[serde(default, deserialize_with = "u32_key_map")]
        active_tabs: std::collections::BTreeMap<u32, usize>,
        #[serde(default, deserialize_with = "u32_key_map")]
        visibility: std::collections::BTreeMap<u32, bool>,
    },
}
// Internally tagged enum buffering exposes JSON object keys as strings, not numeric
// map-key deserializers. Parse these explicitly so actual UI tab requests work.
fn u32_key_map<'de, D, V>(
    deserializer: D,
) -> std::result::Result<std::collections::BTreeMap<u32, V>, D::Error>
where
    D: serde::Deserializer<'de>,
    V: serde::Deserialize<'de>,
{
    let values =
        <std::collections::BTreeMap<String, V> as serde::Deserialize>::deserialize(deserializer)?;
    values
        .into_iter()
        .map(|(key, value)| {
            key.parse::<u32>()
                .map(|key| (key, value))
                .map_err(serde::de::Error::custom)
        })
        .collect()
}
fn parse(message: Message) -> Result<Request> {
    let Message::Text(text) = message else {
        bail!("Expected a JSON text control frame");
    };
    ensure!(
        text.len() <= 32_768 && text.ends_with('\n'),
        "Control frames must end in newline and fit 32 KiB"
    );
    let mut frames = text.trim_end().lines();
    let first = frames.next().context("Empty control frame")?;
    ensure!(
        frames.next().is_none(),
        "Send one JSON control message per WebSocket frame"
    );
    let value: Value = serde_json::from_str(first)?;
    if value["type"] == "link_request" {
        let object = value
            .as_object()
            .context("Link control must be an object")?;
        ensure!(
            object.keys().all(|k| matches!(
                k.as_str(),
                "type" | "action" | "request_id" | "group" | "authority" | "desktop"
            )),
            "Unknown link control field"
        );
    }
    Ok(serde_json::from_value(value)?)
}
#[derive(Clone)]
struct ClientSession {
    /// Socket-issued accepted local navigation intent, never advanced by derived ticks/imports.
    link_intent: u64,
    link_recording_epoch: u64,
    /// Explicit source activation, including reopening the same original StoreID.
    activation_generation: u64,
    network: network::State,
    selection_enabled: bool,
    selection_offers: selection_offers::Offers,
    entity_rates: entity_rates::EntityRates,
    store: Option<String>,
    timeline: String,
    time: i64,
    cap: u32,
    budget: usize,
    triangle_budget: usize,
    instance_budget: usize,
    mesh_cap: u32,
    image_cap: u32,
    image_pixels: usize,
    texture_pixels: usize,
    depth_cap: u32,
    depth_pixels: usize,
    depth_sources: usize,
    splat: splat_session::Settings,
    splat_epochs: std::collections::BTreeMap<String, splat_session::Epoch>,
    tensor_encoded: std::collections::BTreeMap<(u64, usize), tensor_session::Encoded>,
    tensor_slices: bool,
    graph: graph_session::State,
    geo: geo_session::State,
    categories: categorical_session::State,
    audio: audio_session::State,
    tables: table_session::State,
    tensor_controls: std::collections::BTreeMap<(u32, u32), tensor_session::Controls>,
    tensor_epochs: std::collections::BTreeMap<(u32, u32), tensor_session::Epoch>,
    volume: volume_session::Settings,
    volume_epochs: std::collections::BTreeMap<String, volume_session::Epoch>,
    volume_encoded: std::collections::BTreeMap<u64, (u64, Arc<Vec<u8>>)>,
    min_rate: f64,
    entities: HashMap<String, u32>,
    blobs: Arc<HashMap<u64, Vec<u8>>>,
    paging_lease: Option<Arc<rerun_xr_ingest::paging::budget::PageCharge>>,
    replay_prefetch: bool,
    blob_recency: Vec<u64>,
    blob_history_limit: usize,
    subscription_announced: bool,
    visible: bool,
    entity_attachments: bool,
    wire_minor: u16,
    rich_series: bool,
    series_registry: rerun_xr_ingest::rich_series::SeriesRegistry,
    timeline_density: bool,
    typed_depth: bool,
    video_streams: bool,
    video_codecs: HashSet<String>,
    failed_video_entities: HashMap<u32, String>,
    video_limit: usize,
    video_pixels: usize,
    video_texture_reservation: usize,
    grid_cache: Arc<Mutex<rerun_xr_ingest::grids::GridCache>>,
    grid_texture_overlap: usize,
    label_budget: usize,
    image_origins: Vec<String>,
    image_epochs:
        std::collections::BTreeMap<rerun_xr_ingest::images::ImageQuotaKey, image_admission::Epoch>,
    image_texture_overlap: usize,
    instance_poses: bool,
    capsule_dimensions: bool,
    line_radii: bool,
    transform_axes: bool,
    arrow_radii: bool,
    instance_picking: bool,
    pose_budget: usize,
    transform_cap: u32,
    native_videos: Vec<video_session::NativeVideo>,
    fallback_videos: Vec<video_transcode::FallbackVideo>,
    video_frames: Arc<video_transcode::Snapshot>,
    video_transcoded_cap: u32,
    last_density: HashMap<String, Arc<rerun_xr_ingest::density::TimelineDensity>>,
    placement_updates: bool,
    multi_view: bool,
    metadata_chunks: bool,
    recorded_blueprints: bool,
    recorded_plan: Option<Arc<rerun_xr_ingest::blueprint::ViewPlan>>,
    scope_paths: Option<std::collections::BTreeSet<String>>,
    spatial_video_views: std::collections::BTreeSet<u32>,
    shared_image_canvas: bool,
    canvas_memberships: std::collections::BTreeMap<u32, std::collections::BTreeSet<String>>,
    layout: Option<views::Layout>,
    subscribed: HashSet<u32>,
    plot_windows: HashMap<u32, ([i64; 2], u32)>,
    playback: Option<playback::PlaybackClock>,
    live_source: Option<rerun_xr_ingest::live::owner::LiveSourceHandle>,
    scene_parts: Arc<scene_parts::SceneParts>,
    scene_pinholes: Arc<Vec<Value>>,
    extraction_scope: Option<scene_parts::ExtractionScope>,
    live_negotiated: bool,
    follow_live: bool,
}
impl Default for ClientSession {
    fn default() -> Self {
        Self {
            link_intent: 0,
            link_recording_epoch: 0,
            activation_generation: 0,
            network: network::State::default(),
            selection_enabled: false,
            selection_offers: selection_offers::Offers::default(),
            entity_rates: Default::default(),
            store: None,
            timeline: String::new(),
            time: 0,
            cap: 10,
            budget: 8_000_000,
            triangle_budget: 2_000_000,
            instance_budget: 32_768,
            mesh_cap: 2,
            image_cap: 10,
            image_pixels: 921_600,
            texture_pixels: 16_777_216,
            depth_cap: 5,
            depth_pixels: 76_800,
            depth_sources: 0,
            splat: Default::default(),
            splat_epochs: Default::default(),
            tensor_encoded: Default::default(),
            tensor_slices: false,
            geo: geo_session::State::default(),
            tables: table_session::State::default(),
            categories: categorical_session::State::default(),
            audio: Default::default(),
            graph: graph_session::State {
                cap: 5,
                ..Default::default()
            },
            tensor_controls: Default::default(),
            tensor_epochs: Default::default(),
            volume: Default::default(),
            volume_epochs: Default::default(),
            volume_encoded: Default::default(),
            min_rate: 1.0,
            entities: HashMap::new(),
            blobs: Arc::new(HashMap::new()),
            paging_lease: None,
            replay_prefetch: false,
            blob_recency: Vec::new(),
            blob_history_limit: 256 * 1024 * 1024,
            subscription_announced: false,
            visible: true,
            entity_attachments: false,
            wire_minor: 0,
            rich_series: false,
            series_registry: Default::default(),
            timeline_density: false,
            typed_depth: false,
            video_streams: false,
            video_codecs: HashSet::new(),
            failed_video_entities: HashMap::new(),
            video_limit: 2,
            video_pixels: 921_600,
            video_texture_reservation: 0,
            grid_cache: Arc::new(Mutex::new(Default::default())),
            grid_texture_overlap: 0,
            label_budget: 200,
            image_origins: Vec::new(),
            image_epochs: Default::default(),
            image_texture_overlap: 0,
            instance_poses: false,
            capsule_dimensions: false,
            line_radii: false,
            transform_axes: false,
            arrow_radii: false,
            instance_picking: false,
            pose_budget: 256,
            transform_cap: 30,
            native_videos: Vec::new(),
            fallback_videos: Vec::new(),
            video_frames: Arc::new(video_transcode::Snapshot::default()),
            video_transcoded_cap: 5,
            last_density: HashMap::new(),
            placement_updates: false,
            multi_view: false,
            metadata_chunks: false,
            recorded_blueprints: false,
            recorded_plan: None,
            scope_paths: None,
            spatial_video_views: Default::default(),
            shared_image_canvas: false,
            canvas_memberships: Default::default(),
            layout: None,
            subscribed: HashSet::new(),
            plot_windows: HashMap::new(),
            playback: None,
            live_source: None,
            scene_parts: Arc::new(scene_parts::SceneParts::default()),
            scene_pinholes: Arc::new(Vec::new()),
            extraction_scope: None,
            live_negotiated: false,
            follow_live: false,
        }
    }
}
impl ClientSession {
    fn budget(&mut self, rates: Option<Value>, budgets: Option<Value>) -> Result<()> {
        let network = network::updated_budget(self, rates.as_ref(), budgets.as_ref())?;
        let splat = self
            .splat
            .updated(rates.as_ref(), budgets.as_ref(), self.min_rate)?;
        let volume = self
            .volume
            .updated(rates.as_ref(), budgets.as_ref(), self.min_rate)?;
        let mut geo_cap = self.geo.cap;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("geo")) {
            geo_cap = value
                .as_u64()
                .context("geo cap must be an integer")?
                .try_into()?;
            ensure!(
                (1..=5).contains(&geo_cap) && f64::from(geo_cap) >= self.min_rate,
                "geo cap must be1..5Hz and respect min_rates"
            );
        }
        let mut graph_cap = self.graph.cap.max(1);
        if let Some(value) = rates.as_ref().and_then(|v| v.get("graphs")) {
            let hz = value.as_u64().context("Graph rate must be unsigned")?;
            ensure!(
                (1..=5).contains(&hz) && hz as f64 >= self.min_rate,
                "Graph rate must be min_rates..=5Hz"
            );
            graph_cap = hz as u32;
        }
        let mut pose_budget = self.pose_budget;
        let mut transform_cap = self.transform_cap;
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_instance_poses")) {
            pose_budget = value
                .as_u64()
                .context("max_instance_poses must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=32768).contains(&pose_budget),
                "max_instance_poses must be 1..=32768"
            );
        }
        if let Some(value) = rates.as_ref().and_then(|v| v.get("transforms")) {
            transform_cap = value
                .as_u64()
                .context("transforms must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=30).contains(&transform_cap) && f64::from(transform_cap) >= self.min_rate,
                "transforms must be min_rates..=30"
            );
        }
        let mut video_transcoded_cap = self.video_transcoded_cap;
        if let Some(value) = rates
            .as_ref()
            .and_then(|rates| rates.get("video_transcoded"))
        {
            video_transcoded_cap = value
                .as_u64()
                .context("video_transcoded must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=5).contains(&video_transcoded_cap)
                    && f64::from(video_transcoded_cap) >= self.min_rate,
                "video_transcoded must be min_rates..=5"
            );
        }
        let mut video_limit = self.video_limit;
        let mut video_pixels = self.video_pixels;
        if let Some(budgets) = &budgets {
            if let Some(value) = budgets.get("max_video_streams") {
                video_limit = value
                    .as_u64()
                    .context("max_video_streams must be unsigned")?
                    .try_into()?;
                ensure!(video_limit <= 8, "max_video_streams must be 0..=8");
            }
            if let Some(value) = budgets.get("max_video_px") {
                video_pixels = value
                    .as_u64()
                    .context("max_video_px must be unsigned")?
                    .try_into()?;
                ensure!(
                    (1..=2_304_000).contains(&video_pixels),
                    "max_video_px must be 1..=2304000"
                );
            }
        }
        let mut instance_budget = self.instance_budget;
        if let Some(value) = budgets
            .as_ref()
            .and_then(|value| value.get("max_instances"))
        {
            instance_budget = value
                .as_u64()
                .context("max_instances must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=32_768).contains(&instance_budget),
                "max_instances must be 1..=32768 for this client residency budget"
            );
        }
        let mut label_budget = self.label_budget;
        if let Some(value) = budgets.as_ref().and_then(|budget| budget.get("max_labels")) {
            label_budget = value
                .as_u64()
                .context("max_labels must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=200).contains(&label_budget),
                "max_labels must be 1..=200"
            );
        }
        let mut mesh_cap = self.mesh_cap;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("meshes")) {
            let hz = value.as_f64().context("meshes rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 2. && hz.fract() == 0.,
                "Mesh rate must be an integer between min_rates and 2 Hz"
            );
            mesh_cap = hz as u32;
        }
        let mut image_cap = self.image_cap;
        let mut image_pixels = self.image_pixels;
        let mut texture_pixels = self.texture_pixels;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("images")) {
            let hz = value.as_f64().context("images rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 10. && hz.fract() == 0.,
                "Image rate must be an integer between min_rates and 10 Hz"
            );
            image_cap = hz as u32;
        }
        for (name, target, limit) in [
            ("max_image_px", &mut image_pixels, 921_600),
            ("max_texture_px", &mut texture_pixels, 16_777_216),
        ] {
            if let Some(value) = budgets.as_ref().and_then(|v| v.get(name)) {
                *target = value
                    .as_u64()
                    .with_context(|| format!("{name} must be an unsigned integer"))?
                    .try_into()?;
                ensure!((1..=limit).contains(target), "{name} must be 1..={limit}");
            }
        }
        let mut cap = self.cap;
        let mut budget = self.budget;
        let mut triangle_budget = self.triangle_budget;
        let mut depth_cap = self.depth_cap;
        let mut depth_pixels = self.depth_pixels;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("depth")) {
            let hz = value.as_f64().context("depth rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 5. && hz.fract() == 0.,
                "Depth rate must be an integer between min_rates and 5 Hz"
            );
            depth_cap = hz as u32;
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_depth_px")) {
            depth_pixels = value
                .as_u64()
                .context("max_depth_px must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=76_800).contains(&depth_pixels),
                "max_depth_px must be 1..=76800 per image"
            );
        }
        if let Some(value) = rates.as_ref().and_then(|v| v.get("points")) {
            let hz = value.as_f64().context("points rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 10.0 && hz.fract() == 0.0,
                "This checkpoint accepts integer point rates between min_rates and 10 Hz"
            );
            cap = hz as u32;
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_points")) {
            budget = value
                .as_u64()
                .context("max_points must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=8_000_000).contains(&budget),
                "max_points must be 1..=8000000"
            );
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_triangles")) {
            triangle_budget = value
                .as_u64()
                .context("max_triangles must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=2_000_000).contains(&triangle_budget),
                "max_triangles must be 1..=2000000"
            );
        }
        ensure!(
            mesh_cap as f64 >= self.min_rate,
            "Mesh cap is below min_rates"
        );
        self.network = network;
        self.volume = volume;
        self.splat = splat;
        self.pose_budget = pose_budget;
        self.transform_cap = transform_cap;
        self.instance_budget = instance_budget;
        self.graph.cap = graph_cap;
        self.geo.cap = geo_cap;
        self.mesh_cap = mesh_cap;
        self.image_cap = image_cap;
        self.image_pixels = image_pixels;
        self.texture_pixels = texture_pixels;
        self.geo.pixel_limit = (texture_pixels / 4).min(4 * 1024 * 1024);
        self.triangle_budget = triangle_budget;
        self.label_budget = label_budget;
        self.depth_cap = depth_cap;
        self.depth_pixels = depth_pixels;
        self.cap = cap;
        self.budget = budget;
        self.video_transcoded_cap = video_transcoded_cap;
        self.video_limit = video_limit;
        self.video_pixels = video_pixels;
        Ok(())
    }
    fn density_frames(&mut self, hub: &StoreHub) -> Result<Vec<Value>> {
        if !self.timeline_density {
            return Ok(Vec::new());
        }
        let store = self.store.as_ref().context("No active recording")?;
        let mut frames = Vec::new();
        for info in hub
            .timeline_info(store)?
            .into_iter()
            .filter(|info| info.navigation.is_none())
        {
            let density =
                hub.timeline_density(store, &info.name, rerun_xr_ingest::density::DEFAULT_BINS)?;
            if self
                .last_density
                .get(&info.name)
                .is_none_or(|previous| !Arc::ptr_eq(previous, &density))
            {
                frames.push(json!({"type":"timeline_density","timeline":density.timeline,"bins":density.bins}));
                self.last_density.insert(info.name, density);
            }
        }
        Ok(frames)
    }
    fn activate(&mut self, hub: &StoreHub, store: String) -> Result<Vec<Value>> {
        self.categories.clear_controls();
        ensure!(
            hub.catalog()
                .iter()
                .any(|entry| entry.recording && entry.store_id == store),
            "Unknown recording"
        );
        let next_activation = self
            .activation_generation
            .checked_add(1)
            .context("Recording activation generation exhausted")?;
        let timelines = hub.timeline_info(&store)?;
        let timeline = timelines
            .iter()
            .find(|t| t.name == "frame")
            .or_else(|| timelines.iter().find(|t| t.name == "recording"))
            .or_else(|| timelines.iter().find(|t| t.name == "message_log_time"))
            .or_else(|| timelines.iter().find(|t| t.name == "log_time"))
            .or_else(|| timelines.iter().find(|t| t.time_type == "temporal"))
            .or_else(|| timelines.first())
            .context("Recording has no temporal data")?;
        self.failed_video_entities.clear();
        self.timeline = timeline.name.clone();
        self.time = timeline.range[0];
        self.playback = Some(playback::PlaybackClock::new(
            timeline.range,
            self.time,
            timeline.time_type == "temporal",
            std::time::Instant::now(),
        )?);
        let layout = if self.recorded_blueprints {
            views::Layout::recorded_from_hub(hub, &store)?
        } else {
            views::Layout::from_hub(hub, &store)?
        };
        self.depth_sources = layout.depth_views.len();
        self.image_origins = layout
            .image_views
            .iter()
            .map(|(_, path)| path.clone())
            .collect();
        self.layout = if self.multi_view { Some(layout) } else { None };
        self.subscribed = self
            .layout
            .as_ref()
            .map(|layout| layout.initial_subscriptions())
            .transpose()?
            .unwrap_or_else(|| HashSet::from([0]));
        self.subscription_announced = false;
        self.plot_windows.clear();
        self.series_registry = Default::default();
        self.store = Some(store.clone());
        self.visible = true;
        self.blob_recency.clear();
        self.blobs = Arc::new(HashMap::new());
        self.paging_lease = None;
        self.selection_offers.clear();
        self.entities.clear();
        self.entity_rates = Default::default();
        self.scene_parts = Arc::new(scene_parts::SceneParts::default());
        self.scene_pinholes = Arc::new(Vec::new());
        self.extraction_scope = None;
        self.follow_live = false;
        self.image_epochs.clear();
        self.splat_epochs.clear();
        self.graph.clear();
        self.audio.reset();
        self.geo.clear();
        self.tensor_encoded.clear();
        self.tensor_controls.clear();
        self.tensor_epochs.clear();
        self.volume_epochs.clear();
        self.volume_encoded.clear();
        self.grid_cache = Arc::new(Mutex::new(rerun_xr_ingest::grids::GridCache::default()));
        self.last_density.clear();
        let source_entities = self.entity_catalog(hub, &store)?;
        let application_id = hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .context("Missing active recording")?
            .0
            .application_id()
            .to_string();
        let mut frames = vec![
            json!({"type":"recording", "store_id":store,"application_id":application_id, "timelines":timelines, "history_truncated":false,"image_activity_timeline":self.timeline,"image_activity":hub.image_activity(&store,&self.timeline)?,
            "source_id":if self.live_source.is_some() {Some("live")} else {None},
            "upstream_history_complete":if self.live_source.is_some() {None} else {Some(true)},
            "entities":source_entities}),
        ];
        frames.extend(self.density_frames(hub)?);
        self.activation_generation = next_activation;
        Ok(frames)
    }
    fn scene(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        network::scene(self, hub)
    }
    fn scene_unmetered(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        let overrides = self.entity_rates.all().clone();
        rerun_xr_ingest::with_entity_rate_overrides(&overrides, || {
            if !self.visible || !self.placement_updates {
                return self.scene_scoped(hub);
            }
            let store = self.store.clone().context("No active recording")?;
            let timeline = self.timeline.clone();
            let cursor = self.time;
            let cap = self.transform_cap;
            hub.with_transform_clock(&store, &timeline, cursor, cap, |hub| self.scene_scoped(hub))
        })
    }
    fn scene_scoped(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        if self
            .layout
            .as_ref()
            .is_some_and(|layout| layout.recorded.is_some())
        {
            return recorded_views::scene(self, hub);
        }
        self.scene_auto(hub)
    }
    fn scene_auto(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        if let Some(layout) = &self.layout {
            layout.validate_subscriptions(&self.subscribed)?;
        }
        let mut density_frames = self.density_frames(hub)?;
        let selected_store = self.store.clone();
        let store = selected_store.as_ref().context("No active recording")?;
        self.video_texture_reservation = 0;
        self.grid_texture_overlap = 0;
        self.image_texture_overlap = 0;
        if let Some(scope) = &self.extraction_scope {
            self.native_videos
                .retain(|video| !scope.allows(scene_parts::Class::Video, &video.source.path));
            self.fallback_videos
                .retain(|video| !scope.allows(scene_parts::Class::Video, &video.source.path));
            self.video_texture_reservation = self
                .native_videos
                .iter()
                .map(|video| {
                    let width = usize::from(video.source.width);
                    let height = usize::from(video.source.height);
                    width * height + width.div_ceil(2) * height.div_ceil(2)
                })
                .sum();
        } else {
            self.native_videos.clear();
            self.fallback_videos.clear();
        }
        self.network.native_costs.retain(|id, _| {
            self.native_videos
                .iter()
                .any(|video| video.entity_idx == *id)
        });
        if !self.visible {
            // Hidden views retain their last scene/blob set and only receive cursor facts.
            density_frames.push(
                json!({"type":"time","timeline":self.timeline,"t":self.time,"mode":if self.follow_live {"follow_live"} else if self.playback.as_ref().is_some_and(|clock|clock.playing()) {"playing"} else {"paused"},"speed":self.playback.as_ref().map(|clock|clock.speed()).unwrap_or(1.0),"ts_server":now()}),
            );
            return Ok(density_frames);
        }
        let spatial_visible = self.layout.is_none() || self.subscribed.contains(&0);
        let mut blobs = HashMap::new();
        let all_paths = hub
            .catalog()
            .into_iter()
            .find(|recording| recording.store_id == *store)
            .context("Unknown active recording")?
            .entities;
        self.refresh_entity_ids(hub, store, &all_paths)?;
        let all_paths = all_paths
            .into_iter()
            .filter(|path| {
                self.scope_paths
                    .as_ref()
                    .is_none_or(|scope| scope.contains(path))
            })
            .collect::<Vec<_>>();
        let retained = if let Some(scope) = &self.extraction_scope {
            self.scene_parts
                .retained_footprint(&scope.due, &self.blobs)?
        } else {
            scene_parts::Footprint::default()
        };
        let point_available = self
            .budget
            .checked_sub(retained.points)
            .context("Retained point views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let triangle_available = self
            .triangle_budget
            .checked_sub(retained.triangles)
            .context("Retained mesh views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let instance_available = self
            .instance_budget
            .checked_sub(retained.instances)
            .context("Retained primitive views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let poses = pose_session::prepare(self, hub, spatial_visible, &all_paths, &mut blobs)?;
        let scope = self.extraction_scope.clone();
        let options_for = |classes: &[scene_parts::Class]| {
            scope.as_ref().map_or_else(
                || poses.options.clone(),
                |scope| scope.geometry_options(&poses.options, classes),
            )
        };
        let splat_options = options_for(&[scene_parts::Class::Splats]);
        let volume_options = options_for(&[scene_parts::Class::Volumes]);
        let points_options = options_for(&[scene_parts::Class::Points]);
        let meshes_options = options_for(&[scene_parts::Class::Meshes]);
        let mut auxiliary_options =
            options_for(&[scene_parts::Class::Points, scene_parts::Class::Meshes]);
        if let Some(scope) = &scope {
            auxiliary_options.mesh_paths = Some(
                scope
                    .paths_by_class
                    .get(&scene_parts::Class::Meshes)
                    .cloned()
                    .unwrap_or_default(),
            );
            auxiliary_options.primitive_paths = Some(
                scope
                    .paths_by_class
                    .get(&scene_parts::Class::Points)
                    .cloned()
                    .unwrap_or_default(),
            );
        }
        let video_entities = video_session::scene_videos(self, hub, &mut blobs)?;
        let (coordinates, extracted) = if spatial_visible {
            hub.points_at_with_options(store, &self.timeline, self.time, self.cap, &points_options)?
        } else {
            (
                hub.view_coordinates(store, &self.timeline, self.time)?,
                Vec::new(),
            )
        };
        let point_paths = extracted.iter().map(|e| e.path.clone()).collect();
        let cameras = if spatial_visible && !self.typed_depth {
            hub.cameras_at(
                store,
                &self.timeline,
                self.time,
                self.depth_cap,
                self.depth_pixels,
                &point_paths,
            )?
        } else {
            Vec::new()
        };
        // Bound panel, requested, in-flight and completed snapshots in the same 16 MiB arena.
        let depth_sources = self
            .layout
            .as_ref()
            .map(|layout| {
                layout
                    .depth_views
                    .iter()
                    .filter(|(view, _)| spatial_visible || self.subscribed.contains(view))
                    .count()
            })
            .unwrap_or(self.depth_sources)
            .max(1);
        let typed_pixels = self.depth_pixels.min(
            (4 * 1024 * 1024 / depth_sources / 12)
                .saturating_sub(16)
                .max(1),
        );
        let typed_cameras = if self.typed_depth
            && (spatial_visible
                || self.layout.as_ref().is_some_and(|layout| {
                    layout
                        .depth_views
                        .iter()
                        .any(|(view, _)| self.subscribed.contains(view))
                })) {
            let mut excluded = recorded_views::excluded(self, hub);
            if !spatial_visible && let Some(layout) = &self.layout {
                for (view, path) in &layout.depth_views {
                    if !self.subscribed.contains(view) {
                        excluded.insert(path.clone());
                    }
                }
            }
            if let Some(scope) = &scope {
                excluded.extend(
                    all_paths
                        .iter()
                        .filter(|path| !scope.allows(scene_parts::Class::Depth, path))
                        .cloned(),
                );
            }
            hub.cameras_at_typed_for_views(
                store,
                &self.timeline,
                self.time,
                self.depth_cap,
                typed_pixels,
                &excluded,
                spatial_visible,
            )?
        } else {
            Vec::new()
        };
        let mut slow_clouds: HashMap<_, _> =
            if self.typed_depth && spatial_visible && self.image_cap < self.depth_cap {
                hub.cameras_at_typed(
                    store,
                    &self.timeline,
                    self.time,
                    self.image_cap,
                    typed_pixels,
                    &recorded_views::excluded(self, hub),
                )?
                .into_iter()
                .filter_map(|entity| entity.panel.map(|panel| (entity.path, panel)))
                .collect()
            } else {
                HashMap::new()
            };
        ensure!(
            typed_cameras.iter().filter(|e| e.panel.is_some()).count() <= 32,
            "More than 32 visible depth images exceed the replay limit"
        );
        ensure!(
            cameras.iter().filter(|e| e.depth.is_some()).count() <= 32,
            "More than 32 visible depth images exceed the local replay limit"
        );
        let camera_paths: HashSet<_> = cameras
            .iter()
            .map(|e| e.path.clone())
            .chain(typed_cameras.iter().map(|e| e.path.clone()))
            .collect();
        let mut image_excluded: std::collections::BTreeSet<String> = cameras
            .iter()
            .filter(|e| e.pinhole.is_none())
            .map(|e| e.path.clone())
            .collect();
        if !spatial_visible && let Some(layout) = &self.layout {
            for (view, path) in &layout.image_views {
                if !self.subscribed.contains(view) {
                    image_excluded.insert(path.clone());
                }
            }
        }
        if let Some(scope) = &scope {
            image_excluded.extend(
                all_paths
                    .iter()
                    .filter(|path| !scope.allows(scene_parts::Class::Images, path))
                    .cloned(),
            );
        }
        let image_candidates = hub.image_candidates_at(
            store,
            &self.timeline,
            self.time,
            self.image_cap,
            &image_excluded,
        )?;
        let image_paths: HashSet<_> = image_candidates.iter().map(|c| c.path.clone()).collect();
        let video_paths: HashSet<_> = self
            .layout
            .as_ref()
            .map(|layout| {
                layout
                    .video_views
                    .iter()
                    .map(|(_, path)| path.clone())
                    .collect()
            })
            .unwrap_or_default();
        let converted_panels = if self.rich_series {
            self.layout
                .as_ref()
                .map(|layout| {
                    layout
                        .document_views
                        .iter()
                        .map(|(_, path)| path.clone())
                        .chain(
                            layout
                                .text_log_views
                                .iter()
                                .flat_map(|(_, paths)| paths.iter().cloned()),
                        )
                        .chain(
                            layout
                                .plot_views
                                .iter()
                                .flat_map(|view| view.paths.iter().cloned()),
                        )
                        .collect()
                })
                .unwrap_or_default()
        } else {
            std::collections::BTreeSet::new()
        };
        let mut auxiliary = if spatial_visible {
            hub.auxiliary_at_with_panel_paths(
                store,
                &self.timeline,
                self.time,
                &point_paths,
                self.cap,
                self.mesh_cap,
                Some(&auxiliary_options),
                &converted_panels,
            )?
            .into_iter()
            .filter(|e| {
                !e.archetypes.iter().all(|kind| {
                    (camera_paths.contains(&e.path) && kind == "rerun.archetypes.Pinhole")
                        || (image_paths.contains(&e.path)
                            && matches!(
                                kind.as_str(),
                                "rerun.archetypes.Image"
                                    | "rerun.archetypes.EncodedImage"
                                    | "rerun.archetypes.DepthImage"
                            ))
                        || (video_paths.contains(&e.path)
                            && matches!(
                                kind.as_str(),
                                "rerun.archetypes.VideoStream"
                                    | "rerun.archetypes.AssetVideo"
                                    | "rerun.archetypes.VideoFrameReference"
                            ))
                })
            })
            .filter(|e| {
                self.layout.as_ref().is_none_or(|layout| {
                    !layout
                        .plot_views
                        .iter()
                        .any(|view| view.paths.contains(&e.path))
                })
            })
            .collect::<Vec<_>>()
        } else {
            Vec::new()
        };
        let quotas = rerun_xr_scene::density_quotas(
            &extracted
                .iter()
                .map(|e| e.points.len().saturating_mul(poses.copies(&e.path)))
                .collect::<Vec<_>>(),
            point_available,
        )?;
        let assets = if spatial_visible {
            hub.assets_at_with_frame(
                store,
                &self.timeline,
                self.time,
                meshes_options.visible_paths.as_ref(),
                self.mesh_cap,
                2_000_000,
                poses.options.canonical_meshes,
            )?
        } else {
            Vec::new()
        };
        let mut material_textures = std::collections::BTreeMap::new();
        for texture in auxiliary
            .iter()
            .filter_map(|entity| entity.mesh.as_ref())
            .chain(assets.iter().flat_map(|asset| asset.meshes.iter()))
            .filter_map(|mesh| mesh.texture.as_ref())
        {
            let id = blob_id(*b"IMG ", &texture.encode_texture()?);
            material_textures.insert(id, texture.width as usize * texture.height as usize);
        }
        let material_texture_pixels: usize = material_textures.values().sum();
        let video_pixels: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"IMG ") && frame.get(28) != Some(&5))
            .map(|frame| {
                usize::from(u16::from_le_bytes([frame[24], frame[25]]))
                    * usize::from(u16::from_le_bytes([frame[26], frame[27]]))
            })
            .sum();
        let geo_texture_reservation = geo_session::texture_reservation(self)?;
        let texture_available = self
            .texture_pixels
            .checked_sub(
                material_texture_pixels
                    + video_pixels
                    + self.video_texture_reservation
                    + retained.texture_pixels
                    + geo_texture_reservation,
            )
            .context("Material and video textures exceed max_texture_px")?;
        let grid_candidates =
            grid_session::raster_candidates(self, hub, spatial_visible, &meshes_options)?;
        let (images, grid_quotas, grid_pixels) = image_admission::admit(
            self,
            hub,
            &image_candidates,
            &grid_candidates,
            texture_available,
            &image_excluded,
            &meshes_options,
        )?;
        let grid_plan = grid_session::prepare(
            self,
            hub,
            spatial_visible,
            grid_pixels,
            &meshes_options,
            Some(&grid_quotas),
        )?;
        auxiliary.retain(|entity| !grid_plan.replaces(entity));
        let (mesh_quotas, voxel_quotas) = grid_session::allocate_with_poses(
            &grid_plan,
            &auxiliary,
            &assets,
            triangle_available,
            &poses,
        )?;
        let mut instance_quotas = rerun_xr_scene::density_quotas(
            &auxiliary
                .iter()
                .filter(|entity| {
                    !entity.instances.is_empty()
                        || entity.capsules.is_some()
                        || self.transform_axes
                            && entity
                                .archetypes
                                .iter()
                                .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                })
                .map(|entity| {
                    entity
                        .instances
                        .iter()
                        .map(|tile| tile.instances.len())
                        .sum::<usize>()
                        + entity.capsules.as_ref().map_or(0, |c| c.0.len())
                        + if self.transform_axes {
                            entity
                                .provenance
                                .as_ref()
                                .and_then(|value| value["axis_frames"].as_array())
                                .map_or(0, |frames| frames.len())
                        } else {
                            0
                        }
                })
                .collect::<Vec<_>>(),
            instance_available,
        )?
        .into_iter();
        let mut mesh_quotas = mesh_quotas.into_iter();
        let mut entities = poses.suppressed.iter().map(|(path,reason)|json!({"entity_idx":self.entities[path],"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":path,"reason":reason,"rate_class":"transforms"}})).collect::<Vec<_>>();
        let mut decimated = Vec::new();
        let mut pinholes = Vec::new();
        for (entity, rendered_quota) in extracted.into_iter().zip(quotas) {
            let copies = poses.copies(&entity.path);
            let quota = rendered_quota / copies;
            ensure!(
                entity.points.is_empty() || quota > 0,
                "Point budget cannot retain every posed cloud"
            );
            if !self.visible {
                continue;
            }
            let entity_idx = self.entities[&entity.path];
            let source = entity.points.len();
            let tiles = if self.wire_minor >= 1 {
                entity.encoded_tiles(quota)?
            } else {
                rerun_xr_scene::point_tiles(&rerun_xr_scene::reduce_points(&entity.points, quota))?
                    .iter()
                    .map(|tile| Ok((0, PointTile::encode(tile, 0.01)?)))
                    .collect::<Result<Vec<_>>>()?
            };
            let mut ids = Vec::new();
            for (minor, payload) in tiles {
                let id = blob_id(*b"PNTS", &payload);
                let frame = Header {
                    fourcc: *b"PNTS",
                    minor: minor as u16,
                    flags: 0,
                    blob_id: id,
                    entity_idx,
                    payload_len: payload.len() as u32,
                }
                .encode(&payload)?;
                ids.push(id);
                blobs.insert(id, frame);
            }
            if entity.delivered_hz < entity.source_hz || quota < source {
                decimated.push(entity_idx);
            }
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":if source==0 && entity.reason.is_some(){"unsupported"}else{"points"},"blob_ids":ids,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                "params":{"root_from_geometry":entity.root_from_geometry,"rate_class":"points","entity_path":entity.path,"sample_time":entity.sample_time,"reason":entity.reason,"radius_fallback_m":if self.wire_minor==0 {Some(0.01)} else {None},"radius_semantics":if self.wire_minor>=1 {"recorded or Rerun default; signed world/UI radii"} else {"legacy uniform world radius"}},
                "rate":{"delivered_hz":entity.delivered_hz,"source_hz":entity.source_hz},"density":{"delivered":quota*copies,"source":source*copies,"unit":"points"}}));
        }
        for part in entities.iter_mut().filter(|p| p["kind"] == "points") {
            let path = part["params"]["entity_path"]
                .as_str()
                .unwrap_or_default()
                .to_owned();
            let mut resources = Vec::new();
            if part["params"]["root_from_geometry"].is_null() {
                part["params"]
                    .as_object_mut()
                    .unwrap()
                    .remove("root_from_geometry");
            }
            poses.attach(&path, &mut part["params"], &mut resources);
            part["resource_blob_ids"] = json!(resources);
        }
        let color_temporal = hub
            .timeline_info(store)?
            .iter()
            .any(|timeline| timeline.name == self.timeline && timeline.time_type == "temporal");
        let color_tolerance = if color_temporal { 34_000_000 } else { 0 };
        for entity in typed_cameras {
            let entity_idx = self.entities[&entity.path];
            if let Some(projection) = &entity.pinhole {
                pinholes.push(json!({"entity_idx":entity_idx,"entity_path":entity.path,"projection":projection}));
            }
            if spatial_visible && let Some(tile) = entity.frustum {
                let (tile, root) = if self.placement_updates {
                    let projection = entity
                        .pinhole
                        .as_ref()
                        .context("Pinhole frustum missing canonical calibration")?;
                    let (tile, root) = placement_session::frustum(&tile, projection)?;
                    (tile, Some(root))
                } else {
                    (tile, None)
                };
                let payload = tile.encode()?;
                let id = blob_id(*b"LINE", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"LINE",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"lines","blob_ids":[id],"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                    "params":{"entity_path":entity.path,"role":"pinhole_frustum","rate_class":"depth","root_from_geometry":root},"rate":{"source_hz":0.,"delivered_hz":0.},"density":{"source":16,"delivered":16,"unit":"vertices"}}));
            }
            if !self.placement_updates
                && let Some(part) = entities
                    .last_mut()
                    .filter(|part| part["params"]["role"] == "pinhole_frustum")
            {
                part["params"]
                    .as_object_mut()
                    .unwrap()
                    .remove("root_from_geometry");
            }
            if let Some(panel) = entity.panel {
                let base = scalar_record(
                    &entity.path,
                    entity_idx,
                    &panel,
                    self.layout.is_none(),
                    &mut blobs,
                )?;
                if panel.delivered_hz < panel.source_hz || panel.tile.pixels() < panel.source_pixels
                {
                    decimated.push(entity_idx);
                }
                if spatial_visible {
                    let cloud_panel = slow_clouds.remove(&entity.path);
                    let sample = cloud_panel.as_ref().unwrap_or(&panel);
                    if let Some(projection) = &sample.projection {
                        let mut cloud =
                            scalar_record(&entity.path, entity_idx, sample, false, &mut blobs)?;
                        cloud["kind"] = json!("depth");
                        cloud["params"].as_object_mut().unwrap().extend(
                            serde_json::to_value(projection)?
                                .as_object()
                                .unwrap()
                                .clone(),
                        );
                        let color = if let Some(camera_path) = &sample.registration_camera_path {
                            hub.registered_color_at(
                                store,
                                &self.timeline,
                                sample.sample_time,
                                camera_path,
                                sample.source_resolution,
                                sample.registration_image_from_pixel,
                                self.image_pixels,
                                color_tolerance,
                            )?
                        } else {
                            None
                        };
                        if let Some(image) = color
                            && let Some(tile) = image.tile
                        {
                            let payload = tile.encode()?;
                            let color_id = blob_id(*b"IMG ", &payload);
                            blobs.insert(
                                color_id,
                                Header {
                                    fourcc: *b"IMG ",
                                    minor: 0,
                                    flags: 0,
                                    blob_id: color_id,
                                    entity_idx,
                                    payload_len: payload.len() as u32,
                                }
                                .encode(&payload)?,
                            );
                            cloud["resource_blob_ids"] = json!([color_id]);
                            cloud["params"]["color_blob_id"] = json!(color_id);
                            cloud["params"]["color_sample_time"] = json!(image.sample_time);
                            cloud["params"]["color_depth_sample_time"] = json!(sample.sample_time);
                            cloud["params"]["color_max_delta_ns"] = if color_temporal {
                                json!(color_tolerance)
                            } else {
                                Value::Null
                            };
                            cloud["params"]["color_max_delta_source"] = json!(color_tolerance);
                            cloud["params"]["color_entity_path"] = json!(image.path);
                            cloud["params"]["color_registration"] = json!(
                                "matching source pinhole, dimensions and image affine; nearest original RGB row within 34 ms, earlier wins ties; selected median's source pixel"
                            );
                        } else {
                            cloud["params"]["color_registration_reason"] = json!(
                                "No unambiguous, calibrated same-pixel RGB sample within 34 ms of the selected depth row"
                            );
                        }
                        cloud["params"]["registration_rate_cap"] =
                            json!(self.image_cap.min(self.depth_cap));
                        cloud["params"]["invalid_sample_count"] = json!(sample.invalid_samples);
                        cloud["params"]["reduction_method"] =
                            json!("lower-median-positive-finite-source-pixel");
                        entities.push(cloud);
                    } else if self.layout.is_some() {
                        entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":entity.path,"reason":sample.cloud_reason,"rate_class":"depth"}}));
                    }
                }
                entities.push(base);
            } else if let Some(reason) = entity.reason
                && spatial_visible
            {
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":entity.path,"reason":reason,"rate_class":"depth"}}));
            }
        }
        for entity in cameras {
            let entity_idx = self.entities[&entity.path];
            let mut ids = Vec::new();
            let mut params = json!({"entity_path":entity.path,"archetypes":entity.archetypes,"reason":entity.reason,"rate_class":"depth"});
            let (kind, source, delivered, unit, source_hz, delivered_hz) = if let Some(cloud) =
                entity.depth
            {
                let payload = cloud.tile.encode()?;
                let id = blob_id(*b"DPTH", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"DPTH",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                params.as_object_mut().unwrap().extend(
                    serde_json::to_value(cloud.projection)?
                        .as_object()
                        .unwrap()
                        .clone(),
                );
                params["source_format"] = json!(cloud.source_format);
                params["source_meter"] = json!(cloud.source_meter);
                params["output_quantization_step"] = json!(1. / cloud.tile.meter);
                params["invalid_sample_count"] = json!(cloud.invalid_samples);
                params["reduction_method"] = json!("lower-median-valid-block");
                params["sample_time"] = json!(cloud.sample_time);
                params["density_method"] =
                    json!("lower median of valid depths in square blocks; top-left anchor");
                if cloud.delivered_hz < cloud.source_hz
                    || cloud.tile.values.len() < cloud.source_pixels
                {
                    decimated.push(entity_idx);
                }
                (
                    "depth",
                    cloud.source_pixels,
                    cloud.tile.values.len(),
                    "pixels",
                    cloud.source_hz,
                    cloud.delivered_hz,
                )
            } else if let Some(tile) = entity.frustum {
                let (tile, root) = if self.placement_updates {
                    let projection = entity
                        .pinhole
                        .as_ref()
                        .context("Pinhole frustum missing canonical calibration")?;
                    let (tile, root) = placement_session::frustum(&tile, projection)?;
                    (tile, Some(root))
                } else {
                    (tile, None)
                };
                if let Some(root) = root {
                    params["root_from_geometry"] = json!(root);
                }
                let payload = tile.encode()?;
                let id = blob_id(*b"LINE", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"LINE",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                if let Some(pinhole) = entity.pinhole {
                    pinholes.push(json!({"entity_idx":entity_idx,"entity_path":entity.path,"projection":pinhole}));
                }
                params["role"] = json!("pinhole_frustum");
                params["rate_reason"] =
                    json!("pinhole frustum rates and caps are pending; exact paused query");
                ("lines", 16, 16, "vertices", 0., 0.)
            } else {
                ("unsupported", 0, 0, "pixels", 0., 0.)
            };
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":params,
                "rate":{"source_hz":source_hz,"delivered_hz":delivered_hz},"density":{"source":source,"delivered":delivered,"unit":unit}}));
        }
        let image_links: Vec<(String, u32)> = images
            .iter()
            .filter_map(|image| {
                image
                    .camera_path
                    .clone()
                    .map(|path| (path, self.entities[&image.path]))
            })
            .collect();
        for entity in images {
            let entity_idx = self.entities[&entity.path];
            let mut ids = Vec::new();
            let source = entity.source_resolution[0] * entity.source_resolution[1]
                + entity
                    .layers
                    .iter()
                    .map(|l| l.source_resolution[0] * l.source_resolution[1])
                    .sum::<usize>();
            let mut delivered = 0;
            let mut resolution = [0, 0];
            let kind = if let Some(tile) = entity.tile {
                resolution = [tile.width, tile.height];
                delivered = tile.width as usize * tile.height as usize;
                let payload = tile.encode()?;
                let id = blob_id(*b"IMG ", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"IMG ",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                "image"
            } else {
                "unsupported"
            };
            let mut resources = Vec::new();
            let mut layers = Vec::new();
            for layer in entity.layers {
                delivered += layer.tile.width as usize * layer.tile.height as usize;
                let payload = layer.tile.encode()?;
                let id = blob_id(*b"IMG ", &payload);
                blobs.entry(id).or_insert(
                    Header {
                        fourcc: *b"IMG ",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len().try_into()?,
                    }
                    .encode(&payload)?,
                );
                resources.push(id);
                layers.push(json!({"blob_id":id,"source_kind":layer.source_kind,"sample_time":layer.sample_time,"source_resolution":layer.source_resolution,"opacity":layer.opacity,"draw_order":layer.draw_order,"filter":layer.filter,"image_from_pixel":layer.image_from_pixel,"source_hz":layer.source_hz,"delivered_hz":layer.delivered_hz,"density_method":layer.density_method,"source_range":layer.source_range,"source_format":layer.source_format}));
            }
            let mut params = json!({"entity_path":entity.path,"reason":entity.reason,"sample_time":entity.sample_time,"resolution":resolution,"source_resolution":entity.source_resolution,"opacity":entity.opacity,"filter":entity.filter,
                "source_kind":entity.source_kind,"draw_order":entity.draw_order,"image_from_pixel":entity.image_from_pixel,"source_range":entity.source_range,"source_format":entity.source_format,"image_layers":layers,
                "presentation":"standalone image panel","density_method":entity.density_method});
            if let (Some(camera_path), Some(plane)) = (entity.camera_path, entity.image_plane) {
                params["camera_path"] = json!(camera_path);
                params["image_plane"] = json!(plane);
                params["presentation"] = json!("panel plus pinhole image plane");
            }
            if delivered < source || entity.delivered_hz < entity.source_hz {
                decimated.push(entity_idx);
            }
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"resource_blob_ids":resources,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":params,
                "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"pixels"}}));
        }
        for (camera_path, image_idx) in &image_links {
            if let Some(record) = pinholes
                .iter_mut()
                .find(|record| record["entity_path"].as_str() == Some(camera_path.as_str()))
            {
                record
                    .as_object_mut()
                    .unwrap()
                    .entry("image_entity_idx")
                    .or_insert_with(|| json!([]))
                    .as_array_mut()
                    .unwrap()
                    .push(json!(*image_idx));
            }
        }
        for entity in entities.iter_mut() {
            if self.typed_depth || entity["kind"] != "depth" {
                continue;
            }
            let Some(camera) = entity["params"]["camera_path"].as_str() else {
                continue;
            };
            if let Some((_, image_idx)) = image_links.iter().find(|(path, _)| path == camera) {
                entity["params"]["color_entity_idx"] = json!(image_idx);
                entity["params"]["color_registration"] =
                    json!("nearest camera-image sample at the depth pixel's source coordinate");
            }
        }
        if self.visible {
            for mut entity in auxiliary {
                if entity.reason.is_none()
                    && entity.lines.is_none()
                    && entity.mesh.is_none()
                    && entity.capsules.is_none()
                    && entity.instances.is_empty()
                    && entity
                        .archetypes
                        .iter()
                        .any(|v| v == "rerun.archetypes.Arrows3D")
                {
                    continue;
                }
                let entity_idx = self.entities[&entity.path];
                if entity.delivered_hz < entity.source_hz && !decimated.contains(&entity_idx) {
                    decimated.push(entity_idx);
                }
                let mut ids = Vec::new();
                let mut resources = Vec::new();
                let mut count = 0;
                let mut source = 0;
                let mut unit = "vertices";
                let root_from_geometry = entity.root_from_geometry;
                if self.wire_minor == 0 && entity.instances.iter().any(|tile| tile.screen_space) {
                    entity.reason=Some("Screen-space arrow instances omitted: protocol minor1 is required; world-space instances remain visible".to_owned());
                }
                if self.transform_axes
                    && entity
                        .archetypes
                        .iter()
                        .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                    && let Some(frames) = entity
                        .provenance
                        .as_mut()
                        .and_then(|value| value["axis_frames"].as_array_mut())
                {
                    let quota = instance_quotas.next().context("Missing axes frame quota")?;
                    let source = entity
                        .instance_counts
                        .map_or(frames.len(), |count| count[0]);
                    frames.truncate(quota);
                    entity.instance_counts = Some([source, frames.len()]);
                    if source > frames.len() {
                        entity.reason = Some(format!(
                            "Transform axes reduced from {source} to {} frames by session instance budget",
                            frames.len()
                        ));
                    }
                }
                let primitive_counts = entity.instance_counts;
                if primitive_counts.is_some_and(|counts| counts[0] > counts[1]) {
                    decimated.push(entity_idx);
                }
                let axes_unavailable = entity
                    .archetypes
                    .iter()
                    .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                    && !self.transform_axes;
                if axes_unavailable {
                    entity.lines = None;
                    entity.reason = Some(
                        "TransformAxes3D frame placements require negotiated minor1 transform_axes"
                            .to_owned(),
                    );
                }
                let kind = if let Some(tile) = entity.lines {
                    count = tile.strips.iter().map(Vec::len).sum::<usize>();
                    source = count;
                    if !tile.legacy_compatible() && !self.line_radii {
                        count = 0;
                        entity.reason = Some(
                            "Varying/zero line radii require negotiated minor1 line_radii"
                                .to_owned(),
                        );
                        "unsupported"
                    } else {
                        let payload = if self.line_radii {
                            tile.encode_minor1()?
                        } else {
                            tile.encode()?
                        };
                        let id = blob_id(*b"LINE", &payload);
                        let frame = Header {
                            fourcc: *b"LINE",
                            minor: if tile.legacy_compatible() { 0 } else { 1 },
                            flags: 0,
                            blob_id: id,
                            entity_idx,
                            payload_len: payload.len() as u32,
                        }
                        .encode(&payload)?;
                        ids.push(id);
                        blobs.insert(id, frame);
                        "lines"
                    }
                } else if let Some(tile) = entity.mesh {
                    source = tile.indices.len() / 3;
                    count = mesh_quotas.next().context("Missing mesh quota")?;
                    unit = "triangles";
                    if count < source && !decimated.contains(&entity_idx) {
                        decimated.push(entity_idx);
                    }
                    let tile = rerun_xr_scene::simplify_mesh(&tile, count)?;
                    let mut texture_id = 0;
                    if self.wire_minor >= 1
                        && let Some(texture) = &tile.texture
                    {
                        let payload = texture.encode_texture()?;
                        texture_id = blob_id(*b"IMG ", &payload);
                        resources.push(texture_id);
                        blobs.insert(
                            texture_id,
                            Header {
                                fourcc: *b"IMG ",
                                minor: 1,
                                flags: 0,
                                blob_id: texture_id,
                                entity_idx,
                                payload_len: payload.len() as u32,
                            }
                            .encode(&payload)?,
                        );
                    }
                    let payload = if self.wire_minor >= 1 {
                        tile.encode_minor1(texture_id)?
                    } else {
                        tile.encode()?
                    };
                    let id = blob_id(*b"MESH", &payload);
                    let frame = Header {
                        fourcc: *b"MESH",
                        minor: self.wire_minor,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?;
                    ids.push(id);
                    blobs.insert(id, frame);
                    "mesh"
                } else if let Some(capsules) = &entity.capsules {
                    let quota = instance_quotas.next().context("Missing capsule quota")?;
                    source = capsules.0.len();
                    count = quota.min(source);
                    unit = "instances";
                    let reduced = rerun_xr_protocol::capsules::Capsules(
                        (0..count)
                            .map(|i| capsules.0[i * source / count].clone())
                            .collect(),
                    );
                    let payload = reduced.encode(1)?;
                    let id = blob_id(*b"INST", &payload);
                    blobs.insert(
                        id,
                        Header {
                            fourcc: *b"INST",
                            minor: 1,
                            flags: 0,
                            blob_id: id,
                            entity_idx,
                            payload_len: payload.len().try_into()?,
                        }
                        .encode(&payload)?,
                    );
                    ids.push(id);
                    "instances"
                } else if !entity.instances.is_empty() {
                    let quota = instance_quotas.next().context("Missing instance quota")?;
                    let source_instances: usize = entity
                        .instances
                        .iter()
                        .map(|tile| tile.instances.len())
                        .sum();
                    let parts = entity
                        .instances
                        .iter()
                        .filter(|tile| !tile.instances.is_empty())
                        .count();
                    ensure!(
                        quota >= parts,
                        "Instance budget cannot retain every primitive part"
                    );
                    let part_quotas = rerun_xr_scene::density_quotas(
                        &entity
                            .instances
                            .iter()
                            .map(|tile| tile.instances.len())
                            .collect::<Vec<_>>(),
                        quota,
                    )?;
                    for (tile, keep) in entity.instances.iter().zip(part_quotas) {
                        if tile.screen_space && self.wire_minor == 0 {
                            continue;
                        }
                        let reduced = rerun_xr_protocol::instances::Instances {
                            world_arrow: tile.world_arrow,
                            primitive: tile.primitive,
                            screen_space: tile.screen_space,
                            instances: (0..keep)
                                .map(|index| {
                                    tile.instances[index * tile.instances.len() / keep].clone()
                                })
                                .collect(),
                        };
                        let payload = reduced.encode()?;
                        count += keep;
                        let id = blob_id(*b"INST", &payload);
                        ids.push(id);
                        blobs.insert(
                            id,
                            Header {
                                fourcc: *b"INST",
                                minor: u16::from(tile.screen_space || tile.world_arrow),
                                flags: 0,
                                blob_id: id,
                                entity_idx,
                                payload_len: payload.len() as u32,
                            }
                            .encode(&payload)?,
                        );
                    }
                    source = source_instances;
                    if count < source && !decimated.contains(&entity_idx) {
                        decimated.push(entity_idx);
                    }
                    unit = "instances";
                    if ids.is_empty() {
                        "unsupported"
                    } else {
                        "instances"
                    }
                } else {
                    "unsupported"
                };
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"resource_blob_ids":resources,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                    "params":{"entity_path":entity.path,"archetypes":entity.archetypes,"provenance":entity.provenance,"reason":if kind == "unsupported" && !entity.instances.is_empty() {Some("Screen-space arrows require protocol minor 1".to_owned())} else {entity.reason},"sample_t":entity.sample_time,"rate_reason":"recording-time rate grid; geometry sampled independently from cursor transforms",
                        "rendering":if kind == "mesh" { Some("source face mode, vertex colors and albedo texture; unlit") } else { None },
                        "density_method":if kind == "mesh" { Some("topology and attribute-aware simplification; UV, normal and color seams retained") } else { None }},
                    "rate":{"delivered_hz":entity.delivered_hz,"source_hz":entity.source_hz},"density":{"delivered":count,"source":source,"unit":unit}}));
                let part = entities.last_mut().unwrap();
                part["params"]["rate_class"] = json!(entity.rate_class);
                part["params"]["line_radii"] = json!(self.line_radii);
                part["params"]["arrow_radii"] = json!(
                    self.arrow_radii
                        && entity
                            .archetypes
                            .iter()
                            .any(|v| v == "rerun.archetypes.Arrows3D")
                );
                if self.placement_updates
                    && root_from_geometry.is_some()
                    && matches!(kind, "lines" | "instances")
                {
                    part["params"]["local_pose_baked"] = json!(true);
                    retained_placements::primitives::mark(
                        &mut part["params"],
                        &poses,
                        &entity.path,
                    );
                }
                if kind == "lines"
                    && entity
                        .archetypes
                        .iter()
                        .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                {
                    part["params"]["axes_draws"] =
                        json!([{"blob_id":ids[0],"presentation":entity.provenance}]);
                }
                if let Some(counts) = primitive_counts.filter(|_| !axes_unavailable) {
                    part["params"]["primitive_counts"] = json!(counts);
                }
                if let Some(root) = root_from_geometry.filter(|_| kind != "mesh") {
                    part["params"]["root_from_geometry"] = json!(root);
                }
                if let Some(root) = root_from_geometry.filter(|_| kind == "mesh") {
                    let native_mesh = entity
                        .archetypes
                        .iter()
                        .any(|name| name == "rerun.archetypes.Mesh3D");
                    let copies = if native_mesh {
                        poses.copies(&entity.path)
                    } else {
                        1
                    };
                    part["params"]["local_pose_baked"] = json!(!native_mesh);
                    if !native_mesh && self.placement_updates {
                        retained_placements::primitives::mark(
                            &mut part["params"],
                            &poses,
                            &entity.path,
                        );
                    }
                    part["density"]["source"] = json!(source * copies);
                    part["density"]["delivered"] = json!(count * copies);
                    let mut draw_resources = Vec::new();
                    let draws = ids.iter().map(|id| {
                        let mut draw = json!({"blob_id":id,"root_from_mesh":root,"source_root_from_geometry":root,"source_geometry_from_mesh":rerun_xr_ingest::pose_options::IDENTITY,"rate_class":entity.rate_class});
                        if native_mesh && poses.resources.contains_key(&entity.path) {
                            draw["root_from_geometry"]=json!(root);draw["geometry_from_mesh"]=json!(rerun_xr_ingest::pose_options::IDENTITY);
                            poses.attach(&entity.path, &mut draw, &mut draw_resources);
                        }
                        draw
                    }).collect::<Vec<_>>();
                    part["params"]["mesh_draws"] = json!(draws);
                    part["resource_blob_ids"]
                        .as_array_mut()
                        .unwrap()
                        .extend(draw_resources.into_iter().map(|id| json!(id)));
                }
            }
        }
        entities.extend(grid_session::finish(
            self,
            hub,
            grid_plan,
            &meshes_options,
            &voxel_quotas,
            &mut blobs,
            &mut decimated,
        )?);
        entities.extend(spatial_session::assets(
            self,
            assets,
            &mut mesh_quotas,
            &poses,
            &mut blobs,
            &mut decimated,
        )?);
        if spatial_visible {
            spatial_session::annotations(
                self,
                hub,
                &points_options,
                &mut entities,
                &mut blobs,
                &mut decimated,
            )?;
        }
        splat_session::extract(
            self,
            hub,
            spatial_visible,
            (&splat_options, &poses.options),
            &mut entities,
            &mut blobs,
            &mut decimated,
        )?;
        volume_session::extract(
            self,
            hub,
            spatial_visible,
            (&volume_options, &poses.options),
            &mut entities,
            &mut blobs,
            &mut decimated,
        )?;
        entities.extend(video_entities);
        image_session::overlays(self, hub, &mut entities, &all_paths)?;
        if let Some(layout) = &self.layout {
            let mut panels = Vec::new();
            for entity in &mut entities {
                if entity["kind"] == "depth_panel" {
                    for (view_id, path) in &layout.depth_views {
                        if entity["params"]["entity_path"].as_str() == Some(path.as_str())
                            && self.subscribed.contains(view_id)
                        {
                            let mut panel = entity.clone();
                            panel["view_id"] = json!(view_id);
                            panel["params"]["panel_visible"] = json!(true);
                            panels.push(panel);
                        }
                    }
                }
                if (entity["kind"] == "image" || entity["kind"] == "image_overlay_panel")
                    && entity["view_id"] == 0
                {
                    entity["params"]["panel_visible"] = json!(false);
                    for (view_id, path) in &layout.image_views {
                        if (entity["params"]["canvas_origin"]
                            .as_str()
                            .or_else(|| entity["params"]["entity_path"].as_str()))
                            == Some(path.as_str())
                            && self.subscribed.contains(view_id)
                        {
                            let mut panel = entity.clone();
                            panel["view_id"] = json!(view_id);
                            panel["params"]["panel_visible"] = json!(true);
                            panel["params"]["plane_visible"] = json!(false);
                            panels.push(panel);
                        }
                    }
                }
            }
            if !self.subscribed.contains(&0) {
                // Recorded 2D workers have no synthetic spatial subscription. Canonical
                // overlays still need their view membership projected below.
                entities.retain(|entity| {
                    entity["view_id"].as_u64() != Some(0)
                        || (self.shared_image_canvas && entity["kind"] == "image_overlay")
                });
            } else {
                entities.retain(|entity| entity["kind"] != "depth_panel");
            }
            entities.extend(panels);
            for view in &layout.plot_views {
                if !self.subscribed.contains(&view.view_id) {
                    continue;
                }
                let info = hub
                    .timeline_info(store)?
                    .into_iter()
                    .find(|info| info.name == self.timeline)
                    .context("Missing plot timeline")?;
                let paths: Vec<_> = view
                    .paths
                    .iter()
                    .map(|path| (self.entities[path], path.clone()))
                    .collect();
                let rich_sources = if self.rich_series {
                    hub.rich_plot_sources(store, &paths)?
                } else {
                    vec![]
                };
                let source_range = if self.rich_series {
                    hub.rich_series_time_range(store, &self.timeline, &rich_sources)?
                } else {
                    hub.series_time_range(store, &self.timeline, &paths)?
                }
                .unwrap_or(info.range);
                let duration = if info.time_type == "temporal" {
                    30_000_000_000i64
                } else {
                    900i64
                };
                let default_window = [
                    source_range[0].max(source_range[1].saturating_sub(duration)),
                    source_range[1],
                ];
                let (window, pixels) = self
                    .plot_windows
                    .get(&view.view_id)
                    .copied()
                    .unwrap_or((default_window, 640));
                if let Some(scope) = &scope {
                    let owner = paths.first().context("Empty plot group")?.0;
                    if !scope
                        .due
                        .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                            view_id: recorded_views::delivery_view(view.view_id),
                            entity_idx: owner,
                            class: scene_parts::Class::Series as u16,
                        })
                    {
                        continue;
                    }
                }
                let rich = if self.rich_series {
                    match hub.rich_series_window(
                        store,
                        &self.timeline,
                        &rich_sources,
                        window,
                        pixels,
                        view.view_id,
                        &mut self.series_registry,
                    ) {
                        Ok(value) => Some(value),
                        Err(error) => {
                            entities.push(panels_session::diagnostic(
                                paths.first().context("Empty plot group")?.0,
                                view.view_id,
                                &view.name,
                                "series",
                                error,
                            ));
                            continue;
                        }
                    }
                } else {
                    None
                };
                let channels = rich.as_ref().map(|rich| json!(rich.channels));
                let diagnostics = rich.as_ref().map(|rich| json!(rich.diagnostics));
                let source_count = rich.as_ref().map(|rich| {
                    rich.channels
                        .iter()
                        .map(|channel| channel.source_count)
                        .sum::<usize>()
                });
                let tile = if let Some(rich) = rich {
                    rich.tile
                } else {
                    hub.series_window(store, &self.timeline, &paths, window, pixels, view.view_id)?
                };
                let payload = if self.wire_minor >= 1 {
                    tile.encode()?
                } else {
                    tile.encode_legacy()?
                };
                let id = blob_id(*b"SERS", &payload);
                let entity_idx = paths.first().context("Empty plot group")?.0;
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"SERS",
                        minor: self.wire_minor,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                entities.push(json!({"entity_idx":entity_idx,"view_id":view.view_id,"kind":"series","blob_ids":[id],"params":{"rate_class":"series","entity_path":paths.first().map(|(_,path)|path.as_str()).unwrap_or("/"),"name":view.name,"units":view.units,"time_type":info.time_type,"window":window,"channels":channels,"diagnostics":diagnostics,"series":paths.iter().map(|(idx,path)|json!({"entity_idx":idx,"name":path})).collect::<Vec<_>>()},"density":{"source":source_count.unwrap_or_else(||tile.series.iter().map(|series|series.times.len()).sum::<usize>()),"delivered":tile.series.iter().map(|series|series.times.len()).sum::<usize>(),"unit":"samples"}}));
            }
        }
        if self.rich_series
            && let Some(layout) = &self.layout
        {
            let mut documents = Vec::new();
            for (view_id, path) in &layout.document_views {
                if !self.subscribed.contains(view_id)
                    || scope.as_ref().is_some_and(|scope| {
                        !scope
                            .due
                            .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                                view_id: recorded_views::delivery_view(*view_id),
                                entity_idx: self.entities[path],
                                class: scene_parts::Class::Logs as u16,
                            })
                    })
                {
                    continue;
                }
                let paths = [(self.entities[path], path.clone())];
                match hub.text_documents_at(store, &self.timeline, self.time, &paths) {
                    Ok(values) => documents.push((*view_id, path, values.into_iter().next())),
                    Err(error) => entities.push(panels_session::diagnostic(
                        self.entities[path],
                        *view_id,
                        path,
                        "logs",
                        error,
                    )),
                }
            }
            documents.sort_by_key(|(_, path, doc)| {
                (
                    doc.as_ref().is_some_and(|doc| doc.sample_time.is_some()),
                    *path,
                )
            });
            let mut document_bytes = 0usize;
            for (view_id, path, document) in documents {
                let bytes = document.as_ref().map_or(0, |document| document.text.len());
                if document_bytes + bytes > 1024 * 1024 {
                    entities.push(panels_session::diagnostic(
                        self.entities[path],
                        view_id,
                        path,
                        "logs",
                        "Visible document budget1MiB exceeded; hide another document",
                    ));
                    continue;
                }
                document_bytes += bytes;
                entities.push(json!({"entity_idx":self.entities[path],"view_id":view_id,"kind":"text_document","blob_ids":[],"params":{"rate_class":"logs","entity_path":path,"document":document}}));
            }
            for (view_id, paths) in &layout.text_log_views {
                if !self.subscribed.contains(view_id) {
                    continue;
                }
                if let Some(path) = paths.first() {
                    entities.push(json!({"entity_idx":self.entities[path],"view_id":view_id,"kind":"text_log","blob_ids":[],"params":{"rate_class":"logs","entity_path":path,"paths":paths,"name":"Recorded logs"}}));
                }
            }
        }
        tensor_session::extract(self, hub, &mut entities, &mut blobs, &mut decimated)?;
        graph_session::extract(self, hub, &mut entities)?;
        audio_session::extract(self, hub, &mut entities, &mut blobs)?;
        geo_session::extract(self, hub, &mut entities)?;
        table_session::extract(self, hub, &mut entities)?;
        {
            let _mapping_work = categorical_session::working_reservation(self, hub)?;
            categorical_session::extract(self, hub, &mut entities)?;
        }
        recorded_views::prepare_parts(
            self,
            hub,
            &mut entities,
            &mut pinholes,
            &mut blobs,
            self.budget
                .checked_sub(retained.points)
                .context("Retained history points exceed budget")?,
            &poses,
        )?;
        if let Some(scope) = &scope {
            entities.retain(|part| {
                scene_parts::SceneParts::key(part).is_ok_and(|key| scope.due.contains(&key))
            });
        }
        if let Some(scope) = &scope {
            for pinhole in self.scene_pinholes.iter() {
                let path = pinhole["entity_path"].as_str().unwrap_or_default();
                if !scope.allows(scene_parts::Class::Depth, path)
                    && !pinholes
                        .iter()
                        .any(|p| p["entity_idx"] == pinhole["entity_idx"])
                {
                    pinholes.push(pinhole.clone());
                }
            }
        }
        if self.selection_enabled {
            selection_session::describe_rates(&mut entities, &self.entity_rates, |class| {
                self.rate_cap(class)
            });
        }
        if self.placement_updates {
            for part in entities
                .iter_mut()
                .filter(|part| part["kind"] == "skeleton")
            {
                let path = part["params"]["entity_path"]
                    .as_str()
                    .unwrap_or_default()
                    .to_owned();
                retained_placements::primitives::mark(&mut part["params"], &poses, &path);
            }
        }
        let mut merged_due = scope.as_ref().map(|scope| scope.due.clone());
        if let Some(due) = merged_due.as_mut().filter(|_| self.placement_updates) {
            let any_transform = due
                .iter()
                .any(|key| key.class == scene_parts::Class::Transforms as u16);
            let retained = self
                .scene_parts
                .values()
                .into_iter()
                .filter(|part| {
                    scene_parts::SceneParts::key(part).is_ok_and(|key| {
                        !due.contains(&key)
                            && (due.contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                                class: scene_parts::Class::Transforms as u16,
                                ..key
                            }) || any_transform
                                && matches!(
                                    part["kind"].as_str(),
                                    Some(
                                        "image"
                                            | "image_overlay"
                                            | "image_overlay_panel"
                                            | "depth_panel"
                                    )
                                ))
                    })
                })
                .collect::<Vec<_>>();
            let refreshed = retained_placements::refresh(
                hub,
                store,
                &self.timeline,
                self.time,
                &retained,
                self.recorded_plan.as_deref(),
                &poses,
                &self.blobs,
            )?;
            blobs.extend(refreshed.blobs);
            for pinhole in refreshed.pinholes {
                pinholes.retain(|old| old["entity_idx"] != pinhole["entity_idx"]);
                pinholes.push(pinhole);
            }

            for part in refreshed.parts {
                let key = scene_parts::SceneParts::key(&part)?;
                if !refreshed
                    .needs_class_hook
                    .contains(&(key.view_id, key.entity_idx))
                {
                    due.insert(key);
                    entities.push(part);
                }
            }
            for (original, reason) in refreshed.invalid {
                if original["params"]["role"] == "pinhole_frustum" {
                    pinholes.retain(|pinhole| pinhole["entity_idx"] != original["entity_idx"]);
                }
                let diagnostic = placement_session::invalidated(&original, reason);
                due.insert(scene_parts::SceneParts::key(&diagnostic)?);
                entities.push(diagnostic);
            }
        }
        if self.placement_updates {
            for part in entities.iter_mut().filter(|part| {
                matches!(part["kind"].as_str(), Some("lines" | "skeleton"))
                    || part["params"]["arrow_radii"] == true
            }) {
                placement_session::line_radius(&mut part["params"], &poses)?;
            }
            placement_session::describe(self, hub, &mut entities)?;
        }
        let mut parts = self.scene_parts.prepare(entities, merged_due.as_ref())?;
        parts.retain_resources(&mut blobs, &self.blobs)?;
        if self.placement_updates {
            let mut current = parts.values();
            placement_admission::reduce(self, hub, &mut current, &mut blobs, &poses)?;
            for part in current
                .iter()
                .filter(|part| !part["params"]["retained_lod_reason"].is_null())
            {
                if let Some(id) = part["entity_idx"].as_u64()
                    && !decimated.contains(&(id as u32))
                {
                    decimated.push(id as u32);
                }
            }
            parts = scene_parts::SceneParts::default().prepare(current, None)?;
            parts.retain_resources(&mut blobs, &self.blobs)?;
        }
        let network_metadata_bytes = if self.network.limit.is_some() {
            let blueprint = if let Some(plan) = &self.recorded_plan {
                Some(
                    plan.wire_for_ids(
                        &self
                            .entities
                            .iter()
                            .map(|(path, id)| (path.clone(), *id))
                            .collect(),
                    )?,
                )
            } else {
                self.layout.as_ref().map(|layout| {
                    layout.subscribed_blueprint(
                        json!(coordinates),
                        &parts.values(),
                        &self.subscribed,
                    )
                })
            };
            serde_json::to_vec(&blueprint)?
                .len()
                .checked_add(serde_json::to_vec(&pinholes)?.len())
                .and_then(|n| n.checked_add(serde_json::to_vec(&density_frames).ok()?.len()))
                .context("Network metadata bound overflow")?
        } else {
            0
        };
        network::prepare(
            self,
            hub,
            &mut parts,
            &mut blobs,
            &mut decimated,
            network_metadata_bytes,
        )?;
        let entities = parts.values();
        graph_session::validate(&entities)?;
        let texture_pixels: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"IMG ") && frame.get(28) != Some(&5))
            .map(|frame| {
                usize::from(u16::from_le_bytes([frame[24], frame[25]]))
                    * usize::from(u16::from_le_bytes([frame[26], frame[27]]))
            })
            .sum();
        ensure!(
            texture_pixels
                .saturating_add(self.video_texture_reservation)
                .saturating_add(self.grid_texture_overlap)
                .saturating_add(self.image_texture_overlap)
                .saturating_add(geo_texture_reservation)
                <= self.texture_pixels,
            "Visible camera, registration and material textures exceed max_texture_px; lower image resolution"
        );
        let mesh_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"MESH"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            mesh_bytes <= 64 * 1024 * 1024,
            "Visible mesh resources exceed shared 64 MiB GPU budget"
        );
        let line_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"LINE"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            line_bytes <= 32 * 1024 * 1024,
            "Visible line resources exceed the shared 32 MiB GPU budget; reduce visible source geometry"
        );
        let depth_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"DPTH"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            depth_bytes <= 8 * 1024 * 1024,
            "Visible DPTH resources exceed8MiBepoch admission (16MiBGPU old/new staging); narrow visible history or reduce depth resolution"
        );
        let aggregate = parts.retained_footprint(&std::collections::BTreeSet::new(), &blobs)?;
        ensure!(
            aggregate.splats <= self.splat.max_splats
                && aggregate.splat_bytes <= self.splat.gpu_bytes,
            "Merged splat geometry/sort exceeds negotiated budget"
        );
        ensure!(
            aggregate.points <= self.budget,
            "Merged live point presentations exceed max_points"
        );
        ensure!(
            aggregate.triangles <= self.triangle_budget,
            "Merged live mesh presentations exceed max_triangles"
        );
        ensure!(
            aggregate.instances <= self.instance_budget,
            "Merged live primitives exceed max_instances"
        );
        ensure!(
            aggregate.volume_bytes <= self.volume.gpu_bytes.saturating_sub(4 * 1024 * 1024),
            "Merged volume resources exceed GPU texture budget"
        );
        let pose_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"POSE"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            pose_bytes <= 2 * 1024 * 1024,
            "Merged live poses exceed shared 2 MiB GPU budget"
        );
        let document_bytes: usize = entities
            .iter()
            .filter(|part| part["kind"] == "text_document")
            .filter_map(|part| part["params"]["document"]["text"].as_str())
            .map(str::len)
            .sum();
        ensure!(
            document_bytes <= 1024 * 1024,
            "Merged visible documents exceed shared1MiB budget"
        );
        let entities = coalesce_entities(entities, self.entity_attachments)?;
        ensure!(
            serde_json::to_vec(&entities)?.len() + serde_json::to_vec(&pinholes)?.len()
                < 4 * 1024 * 1024 - 4096,
            "Visible scene metadata exceeds the client 4 MiB control limit; reduce instance or view budgets"
        );
        decimated.sort_unstable();
        decimated.dedup();
        // Retain previous frames while requests for the preceding scene are in flight.
        let current_bytes: usize = blobs.values().map(Vec::len).sum();
        ensure!(
            current_bytes <= 256 * 1024 * 1024,
            "Visible scene exceeds server blob budget"
        );
        let mut retained_bytes = current_bytes;
        let mut recency: Vec<_> = blobs.keys().copied().collect();
        recency.sort_unstable();
        for id in &self.blob_recency {
            if blobs.contains_key(id) {
                continue;
            }
            if let Some(frame) = self.blobs.get(id) {
                if retained_bytes + frame.len() > self.blob_history_limit {
                    continue;
                }
                retained_bytes += frame.len();
                blobs.insert(*id, frame.clone());
                recency.push(*id);
            }
        }
        self.scene_pinholes = Arc::new(pinholes.clone());
        self.scene_parts = Arc::new(parts);
        self.blob_recency = recency;
        self.blobs = Arc::new(blobs);
        let selection_offer = if self.selection_enabled {
            self.selection_offers.capture(
                &self.scene_parts.values(),
                &self.blobs,
                &self.timeline,
                self.time,
            )?
        } else {
            None
        };
        let blueprint = if let Some(plan) = &self.recorded_plan {
            Some(
                plan.wire_for_ids(
                    &self
                        .entities
                        .iter()
                        .map(|(path, id)| (path.clone(), *id))
                        .collect(),
                )?,
            )
        } else {
            self.layout.as_ref().map(|layout| {
                layout.subscribed_blueprint(json!(coordinates), &entities, &self.subscribed)
            })
        };
        if let Some(frame) = audio_session::extent_frame(self, hub)? {
            density_frames.push(frame);
        }
        density_frames.extend([
            blueprint.unwrap_or_else(|| json!({"type":"blueprint","source":"auto","containers":[],"views":[{"view_id":0,"class":"Spatial3D","name":"Local replay","space_origin":"/","view_coordinates":coordinates,"entity_idx":entities.iter().map(|e| e["entity_idx"].clone()).collect::<Vec<_>>()}]})),
        ]);
        if self.multi_view && !self.subscription_announced {
            let mut views = self
                .recorded_plan
                .as_ref()
                .map(|plan| plan.subscribed.iter().copied().collect::<Vec<_>>())
                .unwrap_or_else(|| self.subscribed.iter().copied().collect());
            views.sort_unstable();
            density_frames.push(json!({"type":"subscription","views":views}));
            self.subscription_announced = true;
        }
        density_frames.extend([
            json!({"type":"time","timeline":self.timeline,"t":self.time,"mode":if self.follow_live {"follow_live"} else if self.playback.as_ref().is_some_and(|clock|clock.playing()) {"playing"} else {"paused"},"speed":self.playback.as_ref().map(|clock|clock.speed()).unwrap_or(1.0),"ts_server":now()}),
            json!({"type":"scene","selection_offer":selection_offer,"max_labels":self.label_budget,"max_splats":self.splat.max_splats,"max_splat_sh_degree":self.splat.degree,"splat_gpu_bytes":self.splat.gpu_bytes,"volume_gpu_bytes":self.volume.gpu_bytes,"timeline":self.timeline,"t":self.time,"entities":entities,"pinholes":pinholes,"decimated":decimated,"prefetch":[],"class_rates":{"geo":self.geo.cap,"graphs":self.graph.cap,"points":self.cap,"images":self.image_cap,"depth":self.depth_cap,"meshes":self.mesh_cap,"splats":self.splat.cap,"volumes":self.volume.cap,"transforms":self.transform_cap,"video_transcoded":self.video_transcoded_cap},"min_rate":self.min_rate}),
        ]);
        if self.network.negotiated
            && let Some(scene) = density_frames
                .iter_mut()
                .find(|frame| frame["type"] == "scene")
        {
            scene["network_budget"] = network::summary(self);
        }
        density_frames.extend(self.geo.messages()?);
        Ok(density_frames)
    }
}
/// One immutable scalar resource may back independent cloud and panel instances.
fn scalar_record(
    path: &str,
    entity_idx: u32,
    panel: &rerun_xr_ingest::depth::DepthPanel,
    panel_visible: bool,
    blobs: &mut HashMap<u64, Vec<u8>>,
) -> Result<Value> {
    let payload = panel.tile.encode()?;
    let id = blob_id(*b"DPTH", &payload);
    blobs.insert(
        id,
        Header {
            fourcc: *b"DPTH",
            minor: 1,
            flags: 0,
            blob_id: id,
            entity_idx,
            payload_len: payload.len() as u32,
        }
        .encode(&payload)?,
    );
    Ok(
        json!({"entity_idx":entity_idx,"view_id":0,"kind":"depth_panel","blob_ids":[id],"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
        "params":{"entity_path":path,"source_format":panel.source_format,"source_meter":panel.source_meter,"source_resolution":panel.source_resolution,
            "resolution":[panel.tile.width,panel.tile.height],"source_range":panel.source_range,"colormap":panel.colormap,"image_from_pixel":panel.image_from_pixel,
            "sample_time":panel.sample_time,"camera_path":panel.camera_path,"cloud_reason":panel.cloud_reason,"reason":panel.presentation_reason,"panel_visible":panel_visible,"finite_range":panel.finite_range,
            "sample_stride":panel.sample_stride,"sample_origin":panel.sample_origin,"filter":panel.filter,"opacity":panel.opacity,"draw_order":panel.draw_order},
        "rate":{"source_hz":panel.source_hz,"delivered_hz":panel.delivered_hz},"density":{"source":panel.source_pixels,"delivered":panel.tile.pixels(),"unit":"pixels"}}),
    )
}
/// Preserve source identity while allowing independent compatible renderers.
fn coalesce_entities(entities: Vec<Value>, attachments_enabled: bool) -> Result<Vec<Value>> {
    let mut indices = HashMap::new();
    let mut groups: Vec<Vec<Value>> = Vec::new();
    for entity in entities {
        let key = (
            entity["view_id"]
                .as_u64()
                .context("Missing view identity")?,
            entity["entity_idx"]
                .as_u64()
                .context("Missing entity identity")?,
        );
        let next = groups.len();
        let index = *indices.entry(key).or_insert_with(|| {
            groups.push(Vec::new());
            next
        });
        groups[index].push(entity);
    }
    let priority = |e: &Value| match e["kind"].as_str() {
        Some("points") => 0,
        Some("depth") => 1,
        Some("image" | "image_overlay_panel") => 2,
        Some("unsupported") => 100,
        Some("mesh") => 3,
        Some("lines") => 4,
        _ => 5,
    };
    let mut output = Vec::with_capacity(groups.len());
    for mut group in groups {
        group.sort_by_key(priority);
        let mut primary = group.remove(0);
        let mut parts = Vec::new();
        let mut kinds = HashSet::new();
        kinds.insert(
            primary["kind"]
                .as_str()
                .context("Missing representation kind")?
                .to_owned(),
        );
        for mut part in group {
            let duplicate_kind = part["kind"].as_str().unwrap_or("");
            if attachments_enabled
                && matches!(
                    duplicate_kind,
                    "mesh" | "lines" | "instances" | "labels" | "image_overlay"
                )
            {
                let existing = if primary["kind"] == duplicate_kind {
                    Some(&mut primary)
                } else {
                    parts
                        .iter_mut()
                        .find(|value: &&mut Value| value["kind"] == duplicate_kind)
                };
                if let Some(existing) = existing {
                    merge_geometry_parts(existing, part)?;
                    continue;
                }
            }
            let kind = part["kind"]
                .as_str()
                .context("Missing representation kind")?;
            if kind == "unsupported" || !attachments_enabled {
                let reason = if kind == "unsupported" {
                    part["params"]["reason"]
                        .as_str()
                        .unwrap_or("Unsupported representation")
                        .to_owned()
                } else {
                    format!(
                        "Additional {kind} presentation requires the entity_attachments extension"
                    )
                };
                let previous = primary["params"]["reason"].as_str().unwrap_or("");
                primary["params"]["reason"] = json!(if previous.is_empty() {
                    reason
                } else {
                    format!("{previous}; {reason}")
                });
                continue;
            }
            ensure!(
                kinds.insert(kind.to_owned()),
                "Duplicate representation kind on source entity"
            );
            let object = part
                .as_object_mut()
                .context("Invalid scene representation")?;
            object.remove("entity_idx");
            object.remove("view_id");
            parts.push(part);
        }
        if !parts.is_empty() {
            primary["attachments"] = json!(parts);
        }
        output.push(primary);
    }
    Ok(output)
}

/// Equal geometry classes share one presentation part while preserving source
/// provenance. Canonical asset placements coexist with world-baked mesh parts.
fn merge_geometry_parts(target: &mut Value, source: Value) -> Result<()> {
    if target["kind"] == "mesh"
        && (target["params"]["mesh_draws"].is_array() || source["params"]["mesh_draws"].is_array())
    {
        let mut draws = Vec::new();
        for part in [&*target, &source] {
            if let Some(placements) = part["params"]["mesh_draws"].as_array() {
                draws.extend(placements.iter().cloned());
            } else {
                for id in part["blob_ids"]
                    .as_array()
                    .context("Missing geometry references")?
                {
                    draws.push(json!({"blob_id":id,"root_from_mesh":[1,0,0,0,1,0,0,0,1,0,0,0],"rate_class":part["params"]["rate_class"].as_str().unwrap_or("meshes")}));
                }
            }
        }
        target["params"]["mesh_draws"] = json!(draws);
        target["params"]
            .as_object_mut()
            .unwrap()
            .remove("bounds_min");
        target["params"]
            .as_object_mut()
            .unwrap()
            .remove("bounds_max");
    }
    let historical = target["params"]["history_samples"].is_array()
        || source["params"]["history_samples"].is_array();
    if historical {
        let mut samples = target["params"]["history_samples"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        samples.extend(
            source["params"]["history_samples"]
                .as_array()
                .into_iter()
                .flatten()
                .cloned(),
        );
        ensure!(
            samples.len() <= 4096,
            "Historical geometry sample count exceeds4096"
        );
        target["params"]["history_samples"] = json!(samples);
    }
    for field in ["blob_ids", "resource_blob_ids", "labels"] {
        let mut ids = target[field].as_array().cloned().unwrap_or_default();
        ids.extend(source[field].as_array().into_iter().flatten().cloned());
        if field != "labels" && !(field == "blob_ids" && historical && target["kind"] != "mesh") {
            ids.sort_by_key(|id| id.as_u64());
            ids.dedup();
        }
        target[field] = json!(ids);
    }
    for field in ["source", "delivered"] {
        target["density"][field] = json!(
            target["density"][field].as_u64().unwrap_or(0)
                + source["density"][field].as_u64().unwrap_or(0)
        );
    }
    for field in ["source_hz", "delivered_hz"] {
        target["rate"][field] = json!(
            target["rate"][field]
                .as_f64()
                .unwrap_or(0.)
                .max(source["rate"][field].as_f64().unwrap_or(0.))
        );
    }
    if let Some(additional) = source["params"]["axes_draws"].as_array() {
        let mut draws = target["params"]["axes_draws"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        draws.extend(additional.iter().cloned());
        ensure!(draws.len() <= 32768, "Merged axes draw admission exceeded");
        target["params"]["axes_draws"] = json!(draws);
    }
    primitive_counts::merge(&mut target["params"], &source["params"])?;
    let mut provenance = target["params"]["parts"]
        .as_array()
        .cloned()
        .unwrap_or_else(|| vec![target["params"].clone()]);
    provenance.push(source["params"].clone());
    target["params"]["parts"] = json!(provenance);
    Ok(())
}

async fn session(mut socket: WebSocket, app: App) -> Result<()> {
    let first = tokio::select! {_ =rerun_xr_connectivity::session::cancelled()=>return Ok(()),result=tokio::time::timeout(rerun_xr_connectivity::session::hello_timeout(),socket.recv())=>result?.context("Closed before hello")??};
    if let Message::Text(text) = &first {
        ensure!(text.len() <= 8192, "Hello exceeds its8KiB admission");
    }
    let request = parse(first)?;
    let mut client = ClientSession {
        live_source: app.live.clone(),
        ..Default::default()
    };
    let Request::Hello {
        protocol,
        token,
        host_identity,
        client: client_info,
        ts_client,
        rates,
        budgets,
        min_rates,
        extensions,
        max_minor,
        decoders,
    } = request
    else {
        failure(
            &mut socket,
            "hello_required",
            "First command must be hello_request",
        )
        .await?;
        return Ok(());
    };
    let authorized =
        rerun_xr_connectivity::session::authorize(&token, host_identity.as_ref(), &app.token);
    if protocol != PROTOCOL || !authorized || !ts_client.is_finite() {
        failure(
            &mut socket,
            if protocol != PROTOCOL {
                "protocol_mismatch"
            } else if !authorized {
                "unauthorized"
            } else {
                "invalid_request"
            },
            "Protocol or session token is invalid",
        )
        .await?;
        socket.close().await?;
        return Ok(());
    }
    let mut live_reservation = app
        .live
        .as_ref()
        .map(|source| source.reserve_application(128 * 1024 * 1024))
        .transpose()?;
    client.wire_minor = max_minor.unwrap_or(0).min(1);
    client.network.negotiated = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|items| items.iter().any(|v| v == "network_budget"));
    let zstd_negotiated = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|items| items.iter().any(|v| v == "zstd"));
    if client.network.negotiated || zstd_negotiated {
        let network_account = network::Account::new(&app)?;
        client.network.admission = Some(network_account.outbound());
        client.network.account = Some(network_account);
    }
    socket.configure_compression(zstd_negotiated, client.network.admission.clone());
    client.entity_attachments = extensions
        .as_ref()
        .is_some_and(|values| values.iter().any(|v| v == "entity_attachments"));
    client.multi_view = client.wire_minor >= 1
        && app.auto_layout
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "multi_view"));
    client.recorded_blueprints = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "recorded_blueprint"));
    client.selection_enabled = extensions
        .as_ref()
        .is_some_and(|values| values.iter().any(|value| value == "selection"));
    client.metadata_chunks = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "metadata_chunks"));
    client.typed_depth = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "typed_depth"));
    client.splat.enabled = extensions
        .as_ref()
        .is_some_and(|v| v.iter().any(|v| v == "splats"));
    client.categories.states_enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "state_timelines"));
    client.categories.bars_enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "bar_charts"));
    client.categories.mappings_enabled = client.wire_minor == 1
        && (client.categories.states_enabled || client.categories.bars_enabled)
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "component_mappings"));
    if client.categories.mappings_enabled {
        client.categories.working_arena = app
            .live
            .as_ref()
            .map(|source| source.application_arena())
            .transpose()?;
    }
    client.tables.enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "table_panels"));
    client.audio.enabled = client.wire_minor == 1
        && client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "audio_pcm"));
    client.geo.background = geo_tiles::background(app.geo_tiles.as_deref());
    client.geo.enabled = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|s| s == "geo_maps"));
    client.graph.enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "graph_panels"));
    client.tensor_slices = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "tensor_slices"));
    client.volume.enabled = extensions
        .as_ref()
        .is_some_and(|v| v.iter().any(|v| v == "volumes"));
    client.volume.raw_f16 = client.volume.enabled
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "volume_f16"));
    client.timeline_density = extensions
        .as_ref()
        .is_some_and(|values| values.iter().any(|value| value == "timeline_density"));
    client.video_streams = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "video_streams"));
    client.instance_poses = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "instance_poses"));
    client.placement_updates = client.instance_poses
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "retained_placements"));
    client.rich_series = client.wire_minor >= 1
        && client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "rich_series"));
    client.arrow_radii = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|s| s == "arrow_radii"));
    client.instance_picking = client.wire_minor >= 1
        && client.selection_enabled
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "instance_picking"));
    client.transform_axes = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "transform_axes"));
    client.line_radii = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "line_radii"));
    client.capsule_dimensions = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "capsule_dimensions"));
    client.live_negotiated = client.wire_minor >= 1
        && app.live.is_some()
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "live"));
    client.video_codecs = decoders.unwrap_or_default().into_iter().collect();
    client.min_rate = min_rates.unwrap_or(1.0);
    let negotiation = (|| -> Result<()> {
        ensure!(
            client.min_rate.is_finite() && (1.0..=2.0).contains(&client.min_rate),
            "min_rates must be 1..=2 Hz (the mesh class cap)"
        );
        ensure!(
            client.video_codecs.len() <= 5
                && client
                    .video_codecs
                    .iter()
                    .all(|codec| matches!(codec.as_str(), "h264" | "h265" | "av1" | "vp8" | "vp9")),
            "Invalid video decoder list"
        );
        client.budget(rates, budgets)
    })();
    if let Err(error) = negotiation {
        failure(&mut socket, "invalid_request", error).await?;
        socket.close().await?;
        return Ok(());
    }
    let device = client_info
        .as_ref()
        .and_then(|info| info["device"].as_str())
        .unwrap_or("WebSocket client");
    ensure!(
        device.len() <= 64 && !device.chars().any(char::is_control),
        "Invalid client device name"
    );
    rerun_xr_connectivity::session::authenticated(device)?;
    let mut writeback = app.adapters.writeback()?;
    let mut writeback_status = writeback.as_ref().map(|a| a.status.clone());
    let mut link = adapters_session::Link::new(app.adapters.clone())?;
    let mut link_updates = link.controller.member.updates.clone();
    let mut desktop_status = app.adapters.desktop_status();
    let mut previous_link_capability = app.adapters.link_capability();
    let unavailable = |reason: &str| json!({"available":false,"reason":reason});
    send(&mut socket, json!({"type":"hello","host_identity":rerun_xr_connectivity::session::identity(),"client_id":format!("local-{}", now()),"time_sync":{"ts_client":ts_client,"ts_server":now()},"server":{"version":env!("CARGO_PKG_VERSION"),"rerun_version":"0.39.0"},
        "minor":client.wire_minor,"extensions":([if zstd_negotiated{Some("zstd")}else{None},if client.categories.mappings_enabled{Some("component_mappings")}else{None},if client.audio.enabled{Some("audio_pcm")}else{None},if client.network.negotiated{Some("network_budget")}else{None},if client.geo.enabled{Some("geo_maps")}else{None},if client.categories.states_enabled{Some("state_timelines")}else{None},if client.categories.bars_enabled{Some("bar_charts")}else{None},if client.placement_updates{Some("retained_placements")}else{None},if client.tables.enabled{Some("table_panels")}else{None},if client.graph.enabled{Some("graph_panels")}else{None},if client.selection_enabled{Some("selection")}else{None},if client.splat.enabled{Some("splats")}else{None},if client.tensor_slices{Some("tensor_slices")}else{None},if client.metadata_chunks{Some("metadata_chunks")}else{None},if client.recorded_blueprints{Some("recorded_blueprint")}else{None}, if client.volume.enabled {Some("volumes")} else {None}, if client.volume.raw_f16 {Some("volume_f16")} else {None}, if client.rich_series {Some("rich_series")} else {None}, if client.live_negotiated {Some("live")} else {None}, if client.instance_poses {Some("instance_poses")} else {None}, if client.instance_picking {Some("instance_picking")} else {None}, if client.arrow_radii {Some("arrow_radii")} else {None}, if client.transform_axes {Some("transform_axes")} else {None}, if client.line_radii {Some("line_radii")} else {None}, if client.capsule_dimensions {Some("capsule_dimensions")} else {None}, if client.entity_attachments {Some("entity_attachments")} else {None}, if client.multi_view {Some("multi_view")} else {None}, if client.timeline_density {Some("timeline_density")} else {None}, if client.typed_depth {Some("typed_depth")} else {None}, if client.video_streams {Some("video_streams")} else {None}].into_iter().flatten().collect::<Vec<_>>()),
        "capabilities":{"component_mappings":{"available":client.categories.mappings_enabled,"view_classes":["StateTimeline","BarChart"],"max_active_instructions":64,"selector_runtime":"pinned_arrow"},"selection":{"available":client.selection_enabled},"extensions":["zstd","component_mappings","audio_pcm","network_budget","geo_maps","state_timelines","bar_charts","retained_placements","table_panels","selection","graph_panels","splats","tensor_slices","metadata_chunks","recorded_blueprint","volumes","volume_f16","rich_series","entity_attachments","multi_view","timeline_density","typed_depth","video_streams","instance_poses","capsule_dimensions","transform_axes","line_radii","arrow_radii","instance_picking","live"],"live":if app.live.is_some() {json!({"available":true})} else {unavailable("opened source is a finite recording")},"video":{"available":true,"codecs":["h264","h265","av1","vp8","vp9"],"max_streams":client.video_limit},"lazy_loading":unavailable("spike only; session integration pending"),
            "map_tiles":json!({"available":client.geo.enabled&&app.geo_tiles.is_some(),"geographic_features":client.geo.enabled,"max_views":8,"max_features":8192,"max_vertices":32768,"host_only":true,"current_viewport_only":true}),"writeback":writeback.as_ref().map(|a|a.capability()).unwrap_or_else(||unavailable("DimOS adapter not configured")),"viewer_sync":app.adapters.link_capability(),
            "archetypes":["Points3D","LineStrips3D","Boxes3D (source fill and wires)","Arrows3D","Mesh3D (UV/albedo/face modes)","Scalars (visible-window envelopes)",if client.typed_depth {"DepthImage (all numeric scalar types), EncodedDepthImage (PNG/TIFF/RVL), calibrated cloud and scalar panels"} else {"DepthImage (legacy U8/U16/F32), EncodedDepthImage (PNG/TIFF/RVL)"},"Pinhole","Image (raw U8 L/RGB/RGBA panels)"],"compression":if zstd_negotiated {vec!["zstd"]}else{vec![]},"time_modes":if client.live_negotiated {vec!["paused","playing","follow_live"]} else {vec!["paused","playing"]}}})).await?;
    network::configure(&socket, &client);
    let mut videos = video_session::VideoSessions::default();
    let mut transcodes = video_transcode::VideoTranscodes::default();
    let catalog = {
        app.hub
            .lock()
            .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?
            .catalog()
    };
    send(&mut socket, json!({"type":"recordings","recordings":catalog.iter().filter(|r| r.recording).map(|r| json!({"store_id":r.store_id,"name":r.store_id,"source":if app.live.is_some() {"live"} else {"snapshot"},"state":"ready","reason":null})).collect::<Vec<_>>()})).await?;
    if let Some(store) = catalog
        .iter()
        .find(|r| r.recording)
        .filter(|_| catalog.iter().filter(|r| r.recording).count() == 1)
    {
        let ready = !app
            .hub
            .lock()
            .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?
            .timeline_info(&store.store_id)?
            .is_empty();
        if ready {
            let frames = {
                let mut hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                let mut frames = client.activate(&hub, store.store_id.clone())?;
                match client.scene(&mut hub) {
                    Ok(scene)=>frames.extend(scene),
                    Err(error) if error.is::<network::state::AdmissionError>() => frames.push(json!({"type":"error","code":"network_budget_unsatisfiable","message":error.to_string(),"max_bitrate_mbps":client.network.limit.map(|limit|limit.0 as f64*8./1_000_000.)})),
                    Err(error)=>return Err(error),
                }
                frames
            };
            if let Some(reservation) = live_reservation.as_mut() {
                reservation.update(client.live_memory_reservation()?)?;
            }
            for frame in frames {
                send_negotiated(&mut socket, frame, client.metadata_chunks).await?;
            }
            let video_frames = {
                let mut hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                videos.synchronize(&mut hub, &client, false)?
            };
            video_session::send_frames(&mut socket, video_frames).await?;
            {
                let mut hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                transcodes.synchronize(&mut hub, &client, false)?;
            }
        }
    }
    let mut geo_jobs = geo_tiles::Jobs::new(app.geo_tiles.clone());
    let mut geo_cleanup = tokio::time::interval(Duration::from_millis(100));
    geo_cleanup.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut playback_metadata = playback::MetadataGate::default();
    let mut live_client = live_session::LiveClient::new()?;
    let mut source_version = (u64::MAX, u64::MAX);
    let mut audio_runtime = audio_socket::Runtime::default();
    let mut audio_tick = tokio::time::interval(Duration::from_millis(33));
    audio_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut graph_tick = tokio::time::interval(Duration::from_millis(200));
    graph_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut source_poll = tokio::time::interval(Duration::from_millis(33));
    source_poll.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut tick = tokio::time::interval(Duration::from_nanos(1_000_000_000 / 30));
    tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    loop {
        if link.committed(&client)? {
            send(
                &mut socket,
                json!({"type":"link_revoked","reason":"Recording or timeline changed"}),
            )
            .await?;
        }
        if let Some(update) = link.take_committed_update() {
            send(
                &mut socket,
                json!({"type":"link_update","local_commit":true,"update":update}),
            )
            .await?;
        }
        let link_capability = app.adapters.capability_for(client.store.as_deref());
        if link_capability != previous_link_capability {
            send(
                &mut socket,
                json!({"type":"capabilities","capabilities":{"viewer_sync":link_capability}}),
            )
            .await?;
            previous_link_capability = link_capability;
        }
        geo_jobs.sync(&client.geo)?;
        let message = tokio::select! {
            completion=async{match writeback.as_mut(){Some(a)=>a.rx.recv().await,None=>std::future::pending().await}}=>{
                if let Some(c)=completion && let Some(a)=writeback.as_mut() && let Some(frame)=a.complete(c){send(&mut socket,frame).await?;}
                continue;
            },
            changed=async{match writeback_status.as_mut(){Some(s)=>s.changed().await,None=>std::future::pending().await}}=>{
                if changed.is_err(){writeback_status=None;}
                if let Some(a)=writeback.as_ref(){send(&mut socket,json!({"type":"capabilities","capabilities":{"writeback":a.capability()}})).await?;}
                continue;
            },

            changed=async{match desktop_status.as_mut(){Some(s)=>s.changed().await,None=>std::future::pending().await}}=>{if changed.is_err(){desktop_status=None;}continue;},
            changed=link_updates.changed()=>{
                if changed.is_err(){break;}
                let update=link_updates.borrow_and_update().clone();
                if let Some(update)=update && update.revision>link.revision{
                    link.revision=update.revision;
                    let mut candidate=client.clone();
                    let result=(||->Result<Vec<Value>>{let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;let mut frames=adapters_session::import(&mut candidate,&update,&hub)?;frames.extend(candidate.scene(&mut hub)?);Ok(frames)})();
                    match result{Ok(frames)=>{link.imported(&candidate);if let Some(a)=writeback.as_mut(){a.reset_source()?;}client=candidate;for f in frames{send_negotiated(&mut socket,f,client.metadata_chunks).await?;}send(&mut socket,json!({"type":"link_update","update":rerun_xr_adapters::link_control::encode(&update)})).await?;},Err(e)=>{link.revoke();send(&mut socket,json!({"type":"link_revoked","reason":e.to_string()})).await?;}}
                }
                continue;
            },
            _=geo_cleanup.tick(),if geo_jobs.pending_cleanup()=>{continue;},
            Some(completion)=geo_jobs.rx.recv()=>{match geo_jobs.complete(&mut client.geo,completion,usize::MAX){Ok(true)=>{for frame in client.geo.messages()?{send_negotiated(&mut socket,frame,client.metadata_chunks).await?;}},Ok(false)=>{},Err(error)=>failure(&mut socket,"geo_tiles_failed",error).await?,}continue;},
            _ =rerun_xr_connectivity::session::cancelled()=>break,
            message = socket.recv() => { let Some(message) = message else { break; }; message? },
            _ = source_poll.tick(), if app.live.is_some() => {
                let source = app.live.as_ref().unwrap();
                let status = source.status();
                let version = (status.revision, status.log_messages);
                if version != source_version {
                    let snapshot = source.snapshot_since(&live_client.revisions)?;
                    let mut candidate = client.clone();
                    let frames = live_session::metadata(&app, &mut candidate, &snapshot)?;
                    if let Some(reservation)=live_reservation.as_mut(){reservation.update(candidate.live_memory_reservation()?)?;}
                    for frame in frames { send_negotiated(&mut socket, frame,client.metadata_chunks).await?; }
                    client = candidate;
                    {let hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;live_client.offer(snapshot,&client,&hub)?;}
                    source_version = version;
                }
                if client.follow_live
                    && let Some((prepared,scope))=live_client.prepare(&client)? {
                        let mut candidate=client.clone();
                        candidate.time=prepared.target;
                        candidate.extraction_scope=Some(scope);
                        let result={let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;rerun_xr_ingest::live::with_latest_samples(||candidate.scene(&mut hub))};
                        match result {
                            Ok(frames)=>{
                                if let Some(reservation)=live_reservation.as_mut()
                                    && let Err(error)=reservation.update(candidate.live_memory_reservation()?) {failure(&mut socket,"live_memory_pending",error).await?;continue;}
                                for frame in frames {send_negotiated(&mut socket,frame,client.metadata_chunks).await?;}
                                ensure!(live_client.commit(&prepared)?,"Live transaction invalidated before commit");
                                candidate.extraction_scope=None;
                                client=candidate;
                                let video_frames={let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;videos.synchronize(&mut hub,&client,false)?};
                                video_session::send_frames(&mut socket,video_frames).await?;
                                {let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;transcodes.synchronize(&mut hub,&client,false)?;}
                            },
                            Err(error)=>failure(&mut socket,"live_delivery_pending",error).await?,
                        }
                    }
                continue;
            },
            completion = transcodes.rx.recv() => {
                if let Some(completion)=completion {
                    transcodes.complete(completion);
                    let mut candidate=client.clone();candidate.video_frames=transcodes.snapshot();
                    if candidate.follow_live {
                        let mut scope=scene_parts::ExtractionScope::default();
                        for part in candidate.scene_parts.values().into_iter().filter(|part|scene_parts::Class::of(part)==scene_parts::Class::Video) {
                            let key=scene_parts::SceneParts::key(&part)?;
                            if candidate.fallback_videos.iter().any(|video|video.entity_idx==key.entity_idx) {
                                scope.due.insert(key);
                                if let Some(path)=part["params"]["entity_path"].as_str(){scope.paths_by_class.entry(scene_parts::Class::Video).or_default().insert(path.to_owned());}
                            }
                        }
                        candidate.extraction_scope=Some(scope);
                    }
                    let result={let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;candidate.scene(&mut hub)};
                    match result {
                        Ok(frames)=>{if let Some(reservation)=live_reservation.as_mut(){reservation.update(candidate.live_memory_reservation()?)?;} for frame in frames {send_negotiated(&mut socket,frame,client.metadata_chunks).await?;} candidate.extraction_scope=None;client=candidate;},
                        Err(error)=>failure(&mut socket,"transcode_scene_failed",error).await?,
                    }
                    {let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;transcodes.synchronize(&mut hub,&client,false)?;}
                }
                continue;
            },
            _ = audio_tick.tick(), if client.audio.enabled => {
                if audio_runtime.synchronize(&mut client,None)? {
                    let mut candidate=client.clone();candidate.extraction_scope=Some(audio_session::scope(&candidate));
                    let result={let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;candidate.scene(&mut hub)};
                    match result{Ok(frames)=>{if let Some(reservation)=live_reservation.as_mut(){reservation.update(candidate.live_memory_reservation()?)?;}candidate.extraction_scope=None;client=candidate;for frame in frames{if playback_metadata.include(&frame)?{send_negotiated(&mut socket,frame,client.metadata_chunks).await?;}}},Err(error)=>failure(&mut socket,"audio_scene_pending",error).await?,}
                }
                for target in audio_session::targets(&mut client)?{send_negotiated(&mut socket,target,client.metadata_chunks).await?;}
                continue;
            },
            _ = graph_tick.tick(), if client.graph.enabled && graph_session::pending(&client) && !(client.follow_live && live_client.graph_pending()) => {
                if let Some(scope)=graph_session::scope(&client){
                    let old=client.scene_parts.values().into_iter().filter(|p|scene_parts::Class::of(p)==scene_parts::Class::Graphs).collect::<Vec<_>>();
                    let mut candidate=client.clone();candidate.extraction_scope=Some(scope);candidate.graph.advance_only=true;
                    let result={let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;candidate.scene(&mut hub)};
                    match result{Ok(frames)=>{candidate.extraction_scope=None;candidate.graph.advance_only=false;let next=candidate.scene_parts.values().into_iter().filter(|p|scene_parts::Class::of(p)==scene_parts::Class::Graphs).collect::<Vec<_>>();if old!=next{if let Some(reservation)=live_reservation.as_mut(){reservation.update(candidate.live_memory_reservation()?)?;}client=candidate;for frame in frames{if playback_metadata.include(&frame)?{send_negotiated(&mut socket,frame,client.metadata_chunks).await?;}}}},Err(error)=>{failure(&mut socket,"graph_layout_failed",error).await?;}}
                }
                continue;
            },
            _ = tick.tick(), if client.playback.as_ref().is_some_and(|clock|clock.playing()) => {
                let now = std::time::Instant::now();
                let mut candidate = client.clone();
                let time = candidate.playback.as_mut().unwrap().cursor(now);
                if time != client.time {
                    candidate.time = time;
                    let result = { let mut hub = app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?; candidate.scene(&mut hub) };
                    match result {
                        Ok(frames) => {
                            if let Some(reservation)=live_reservation.as_mut(){reservation.update(candidate.live_memory_reservation()?)?;}
                            client = candidate; for frame in frames { if playback_metadata.include(&frame)? {send_negotiated(&mut socket,frame,client.metadata_chunks).await?;} }
                            let video_frames = { let mut hub = app.hub.lock().map_err(|_| anyhow::anyhow!("Store lock poisoned"))?; videos.synchronize(&mut hub,&client,false)? };
                            video_session::send_frames(&mut socket,video_frames).await?;
        {let mut hub=app.hub.lock().map_err(|_|anyhow::anyhow!("Store lock poisoned"))?;transcodes.synchronize(&mut hub,&client,false)?;}
                        },
                        Err(error) => {
                            let clock=client.playback.as_mut().unwrap();clock.set_playing(false,now);clock.seek(client.time,now);
                            failure(&mut socket,"playback_paused",error).await?;
                            send(&mut socket,json!({"type":"time","timeline":client.timeline,"t":client.time,"mode":"paused","speed":clock.speed(),"ts_server":self::now()})).await?;
                        }
                    }
                }
                continue;
            }
        };
        match message {
            Message::Close(_) => break,
            Message::Ping(data) => {
                socket.send(Message::Pong(data)).await?;
                continue;
            }
            Message::Pong(_) => continue,
            _ => {}
        }
        let request = match parse(message) {
            Ok(request) => request,
            Err(error) => {
                failure(&mut socket, "invalid_request", error).await?;
                continue;
            }
        };
        if let Request::ClientPose(pose) = request {
            if !client.network.negotiated {
                failure(
                    &mut socket,
                    "invalid_request",
                    "Network pose was not negotiated",
                )
                .await?;
                continue;
            }
            if pose
                .views
                .iter()
                .any(|view| !client.subscribed.contains(&view.view_id))
            {
                failure(
                    &mut socket,
                    "invalid_request",
                    "Pose view is not subscribed",
                )
                .await?;
                continue;
            }
            if let Err(error) = client.network.poses.update(pose) {
                failure(&mut socket, "invalid_request", error).await?;
            }
            continue;
        }
        if matches!(&request, Request::Time { .. } | Request::Step { .. }) {
            let result = {
                let hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                navigation_session::validate(&hub, &client, &request)
            };
            if let Err(error) = result {
                failure(&mut socket, "request_failed", error).await?;
                continue;
            }
        }
        if let Request::GoalPose { request_id } = request {
            let result = (|| {
                let (store, policy, frame) = writeback
                    .as_mut()
                    .context("DimOS adapter unavailable")?
                    .feedback_policy(&client)?;
                let mut hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                goal_feedback_session::observe(
                    &mut hub,
                    &store,
                    &client.timeline,
                    client.time,
                    &policy,
                    &frame,
                    request_id,
                )
            })();
            match result {Ok(frame)=>send(&mut socket,frame).await?,Err(error)=>send(&mut socket,json!({"type":"navigation_pose","request_id":request_id,"ok":false,"reason":error.to_string()})).await?,}
            continue;
        }
        if let Request::Writeback(request) = request {
            let id = request.id();
            let kind = request.kind();
            if let Err(error) = writeback
                .as_mut()
                .ok_or_else(|| anyhow::anyhow!("DimOS adapter not configured"))
                .and_then(|a| a.request(&client, request, (now() * 1000.).max(0.) as u64))
            {
                send(&mut socket,json!({"type":"writeback","request_id":id,"kind":kind,"ok":false,"reason":error.to_string()})).await?;
            }
            continue;
        }
        if let Request::Link {
            request_id,
            action,
            group,
            authority,
            desktop,
        } = request
        {
            let result = link.request(&client, request_id, action, group, authority, desktop);
            send(&mut socket,result.unwrap_or_else(|e|json!({"type":"link_result","request_id":request_id,"ok":false,"reason":e.to_string()}))).await?;
            continue;
        }
        // Revoke pending motion immediately on explicit source/view/cursor intent,
        // including requests whose later scene conversion is rejected.
        if matches!(
            &request,
            Request::Recording { .. }
                | Request::Subscribe { .. }
                | Request::Time { .. }
                | Request::Step { .. }
        ) && let Some(a) = writeback.as_mut()
        {
            a.reset_source()?;
        }
        if let Err(error) = link.permits_local(&request) {
            failure(&mut socket, "request_failed", error).await?;
            continue;
        }
        if let Request::GeoView(request) = request {
            let mut candidate = client.clone();
            match candidate.geo.request(&request, &candidate.subscribed) {
                Ok(frames) => {
                    geo_jobs.retry(request.view_id);
                    client = candidate;
                    for frame in frames {
                        send_negotiated(&mut socket, frame, client.metadata_chunks).await?;
                    }
                }
                Err(error) => failure(&mut socket, "geo_view_failed", error).await?,
            }
            continue;
        }
        if let Request::Table(request) = request {
            let mut candidate = client.clone();
            let result = (|| -> Result<Value> {
                let hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                let frame = candidate.table_request(&hub, &request)?;
                if let Some(reservation) = live_reservation.as_mut() {
                    reservation.update(candidate.live_memory_reservation()?)?;
                }
                Ok(frame)
            })();
            let frame = match result {
                Ok(frame) => {
                    client = candidate;
                    frame
                }
                Err(error) => {
                    json!({"type":"table_error","view_id":request.view_id,"request_id":request.request_id,"epoch":request.epoch,"message":error.to_string().chars().take(1024).collect::<String>()})
                }
            };
            send_negotiated(&mut socket, frame, client.metadata_chunks).await?;
            continue;
        }
        if let Request::TextLog(request) = request {
            let result = {
                let hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                client.textlog(&hub, &request)
            };
            match result {
                Ok(frame) => send_negotiated(&mut socket, frame, client.metadata_chunks).await?,
                Err(error) => failure(&mut socket, "textlog_request_failed", error).await?,
            }
            continue;
        }
        if let Request::VideoAck {
            stream_id,
            sample_id,
        } = request
        {
            let frames = {
                let mut hub = app
                    .hub
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                videos.acknowledge(&mut hub, &client, stream_id, sample_id)
            };
            match frames {
                Ok(frames) => video_session::send_frames(&mut socket, frames).await?,
                Err(error) => failure(&mut socket, "invalid_video_ack", error).await?,
            }
            continue;
        }
        let video_reset = matches!(
            &request,
            Request::Recording { .. } | Request::Step { .. } | Request::Time { t: Some(_), .. }
        );
        if let Request::Blob { blob_ids } = request {
            if blob_ids.len() > 256 {
                failure(
                    &mut socket,
                    "invalid_request",
                    "At most 256 blobs per request",
                )
                .await?;
                continue;
            }
            let mut seen = HashSet::new();
            for id in blob_ids {
                if !seen.insert(id) {
                    continue;
                }
                if let Some(bytes) = client
                    .geo
                    .encoded
                    .get(&id)
                    .map(|encoded| encoded.bytes.as_ref())
                    .or_else(|| client.blobs.get(&id))
                {
                    if socket.network_enabled() {
                        if !socket.try_blob(bytes)? {
                            send(&mut socket,json!({"type":"blob_deferred","blob_id":id,"retry_after_ms":250,"reason":"Network queue or shared source budget busy"})).await?;
                        }
                    } else {
                        socket.send(Message::Binary(bytes.clone().into())).await?;
                    }
                } else {
                    send(&mut socket, json!({"type":"error","code":"blob_unavailable","blob_id":id,"message":format!("Blob {id} is outside the retained scene history")})).await?;
                }
            }
            continue;
        }
        let control_failure = match &request {
            Request::Select(value) => Some(("selection_request_failed", value.request_id)),
            Request::Rate(value) => Some(("rate_request_failed", value.request_id)),
            Request::NetworkBudget(value) => Some(("network_budget_failed", value.request_id)),
            _ => None,
        };
        let mut candidate = client.clone();
        candidate.extraction_scope = None;
        if video_reset {
            candidate.video_frames = Arc::new(video_transcode::Snapshot {
                frames: candidate.video_frames.frames.clone(),
                last: HashMap::new(),
                errors: candidate.video_frames.errors.clone(),
            });
        }
        let result = (|| -> Result<Vec<Value>> {
            let mut hub = app
                .hub
                .lock()
                .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
            let mut frames = Vec::new();
            adapters_session::local_intent(&mut candidate, &request)?;
            match request {
                Request::Recording { store_id } => {
                    candidate.selection_offers.clear();
                    frames.extend(candidate.activate(&hub, store_id)?)
                }
                Request::Time {
                    timeline,
                    t,
                    mode,
                    speed,
                } => {
                    ensure!(
                        mode.as_deref().is_none_or(|mode| mode == "paused"
                            || mode == "playing"
                            || mode == "follow_live"),
                        "Unknown playback mode"
                    );
                    if t.is_some() || timeline.is_some() {
                        candidate.audio.invalidate();
                        candidate.selection_offers.clear();
                    }
                    let follow = mode.as_deref() == Some("follow_live");
                    ensure!(
                        !follow || (candidate.live_negotiated && t.is_none() && timeline.is_none()),
                        "Follow-live requires negotiated live input and cannot include a manual seek"
                    );
                    let was_following = candidate.follow_live;
                    candidate.follow_live = follow;
                    let timelines = hub
                        .timeline_info(candidate.store.as_ref().context("No active recording")?)?;
                    let selected = timeline.unwrap_or_else(|| candidate.timeline.clone());
                    let info = timelines
                        .iter()
                        .find(|i| i.name == selected)
                        .context("Unknown timeline")?;
                    let playback_bounds = audio_session::bounds(&candidate, &selected, info.range);
                    let current = if was_following {
                        candidate.time
                    } else {
                        candidate
                            .playback
                            .as_mut()
                            .map(|clock| clock.cursor(std::time::Instant::now()))
                            .unwrap_or(candidate.time)
                    };
                    let time = if follow {
                        info.range[1]
                    } else {
                        t.unwrap_or(current)
                    };
                    ensure!(
                        (playback_bounds[0]..=playback_bounds[1]).contains(&time),
                        "Cursor is outside recording range"
                    );
                    let now = std::time::Instant::now();
                    if selected != candidate.timeline {
                        candidate.plot_windows.clear();
                        candidate.categories.clear_controls();
                        candidate.audio.reset();
                        candidate.playback = Some(playback::PlaybackClock::new(
                            info.range,
                            time,
                            info.time_type == "temporal",
                            now,
                        )?);
                    }
                    let clock = candidate
                        .playback
                        .as_mut()
                        .context("Playback is inactive")?;
                    clock.update_bounds(playback_bounds, now)?;
                    clock.seek(time, now);
                    if let Some(speed) = speed {
                        clock.set_speed(speed, now)?;
                    }
                    if let Some(mode) = mode {
                        clock.set_playing(mode == "playing", now);
                    }
                    candidate.timeline = selected;
                    candidate.time = time;
                }
                Request::Step { direction } => {
                    candidate.selection_offers.clear();
                    candidate.follow_live = false;
                    let store = candidate.store.as_ref().context("No recording")?;
                    if let Some(time) =
                        hub.step_recorded(store, &candidate.timeline, candidate.time, direction)?
                    {
                        candidate.time = time;
                        if let Some(clock) = &mut candidate.playback {
                            clock.seek(time, std::time::Instant::now());
                            clock.set_playing(false, std::time::Instant::now());
                        }
                    }
                }
                Request::PlotWindow {
                    view_id,
                    start,
                    end,
                    pixels,
                } => {
                    ensure!(
                        candidate.layout.as_ref().is_some_and(|layout| layout
                            .plot_views
                            .iter()
                            .any(|view| view.view_id == view_id)),
                        "Unknown plot view"
                    );
                    ensure!(
                        start < end && (1..=4096).contains(&pixels),
                        "Invalid plot window"
                    );
                    candidate
                        .plot_windows
                        .insert(view_id, ([start, end], pixels));
                }
                Request::SplatView {
                    view_from_root,
                    focal,
                    tan_half_fov,
                } => {
                    ensure!(candidate.splat.enabled, "Splat views were not negotiated");
                    ensure!(
                        view_from_root.iter().all(|v| v.is_finite())
                            && [3, 7, 11].into_iter().all(|i| view_from_root[i] == 0.)
                            && view_from_root[15] == 1.
                            && focal
                                .iter()
                                .chain(tan_half_fov.iter())
                                .all(|v| v.is_finite() && *v > 0.),
                        "Invalid splat view calibration"
                    );
                    candidate.splat.view = Some(rerun_xr_ingest::splats::data::ImportanceView {
                        view_from_object: view_from_root,
                        focal,
                        tan_half_fov,
                    });
                }
                Request::TextLog(_)
                | Request::Table(_)
                | Request::GeoView(_)
                | Request::GoalPose { .. }
                | Request::Writeback(_)
                | Request::Link { .. } => unreachable!(),
                Request::VideoFailed {
                    stream_id,
                    entity_idx,
                    reason,
                } => {
                    ensure!(
                        candidate.video_streams && videos.owns(stream_id, entity_idx),
                        "Unknown failed video decoder"
                    );
                    ensure!(
                        !reason.is_empty() && reason.len() <= 2048,
                        "Invalid decoder failure reason"
                    );
                    candidate.failed_video_entities.insert(entity_idx, reason);
                }
                Request::AudioWindow(request) => audio_session::window(&mut candidate, request)?,
                Request::TensorSlice(request) => candidate.tensor_request(&hub, request)?,
                Request::CategoricalView(request) => {
                    frames.extend(candidate.categorical_request(request)?)
                }
                Request::Select(request) => frames.push(candidate.selection(&hub, request)?),
                Request::Rate(request) => frames.push(candidate.source_rate(request)?),
                Request::Budget { rates, budgets } => candidate.budget(rates, budgets)?,
                Request::NetworkBudget(request) => {
                    frames.push(network::budget(&mut candidate, request)?)
                }
                Request::Subscribe {
                    views,
                    active_tabs,
                    visibility,
                } => {
                    let membership = views.iter().copied().collect::<HashSet<_>>();
                    let visible = !views.is_empty();
                    let changed = candidate.visible != visible
                        || candidate.subscribed != membership
                        || candidate.layout.as_ref().is_some_and(|layout| {
                            layout.recorded.is_some()
                                && (layout.view_state.active_tabs != active_tabs
                                    || layout.view_state.visibility != visibility)
                        });
                    if changed {
                        candidate.selection_offers.clear();
                    }
                    ensure!(
                        views.iter().collect::<HashSet<_>>().len() == views.len()
                            && views.iter().all(|view| candidate
                                .layout
                                .as_ref()
                                .map(|layout| layout.known_views().contains(view))
                                .unwrap_or(*view == 0)),
                        "Unknown or duplicate view subscription"
                    );
                    if let Some(layout) = candidate.layout.as_mut() {
                        if let Some(recorded) = &layout.recorded {
                            let state = rerun_xr_ingest::blueprint::ViewState {
                                active_tabs,
                                visibility,
                            };
                            state.apply(recorded)?;
                            layout.view_state = state;
                        } else {
                            ensure!(
                                active_tabs.is_empty(),
                                "Automatic layout has no recorded tabs"
                            );
                        }
                    }
                    candidate.visible = !views.is_empty();
                    candidate.subscribed = views.iter().copied().collect();
                    candidate.geo.retain_views(&candidate.subscribed, changed);
                    frames.push(json!({"type":"subscription","views":views}));
                }
                Request::Hello { .. } => bail!("Session is already authenticated"),
                Request::ClientPose(_) => unreachable!(),
                Request::Blob { .. } | Request::VideoAck { .. } => unreachable!(),
            }
            if candidate.follow_live {
                frames.extend(rerun_xr_ingest::live::with_latest_samples(|| {
                    candidate.scene(&mut hub)
                })?);
            } else {
                frames.extend(candidate.scene(&mut hub)?);
            }
            Ok(frames)
        })();
        match result {
            Ok(frames) => {
                if let Some(reservation) = live_reservation.as_mut()
                    && let Err(error) = reservation.update(candidate.live_memory_reservation()?)
                {
                    failure(&mut socket, "application_memory_limit", error).await?;
                    continue;
                }
                if candidate.subscribed != client.subscribed
                    || candidate.network.limit != client.network.limit
                {
                    socket.cancel_blobs();
                }
                network::configure(&socket, &candidate);
                if video_reset {
                    socket.advance_epoch();
                }
                for frame in frames {
                    send_negotiated(&mut socket, frame, client.metadata_chunks).await?;
                }
                client = candidate;
                {
                    let hub = app
                        .hub
                        .lock()
                        .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                    live_client.refresh(&client, &hub)?;
                }
                let video_frames = {
                    let mut hub = app
                        .hub
                        .lock()
                        .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                    videos.synchronize(&mut hub, &client, video_reset)?
                };
                video_session::send_frames(&mut socket, video_frames).await?;
                {
                    let mut hub = app
                        .hub
                        .lock()
                        .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
                    transcodes.synchronize(&mut hub, &client, video_reset)?;
                }
            }
            Err(error) => {
                if let Some((code, request_id)) = control_failure {
                    send(&mut socket,json!({"type":"error","code":code,"request_id":request_id,"message":error.to_string()})).await?;
                } else {
                    failure(&mut socket, "request_failed", error).await?;
                }
            }
        }
    }
    if rerun_xr_connectivity::session::is_shutting_down() {
        let _ = tokio::time::timeout(
            Duration::from_millis(250),
            socket.send(Message::Close(None)),
        )
        .await;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use futures::StreamExt;
    use tokio_tungstenite::{connect_async, tungstenite::Message as ClientMessage};
    type Client = tokio_tungstenite::WebSocketStream<
        tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>,
    >;
    async fn start() -> Result<(String, tokio::task::JoinHandle<()>)> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let app = Router::new().route("/ws", get(upgrade)).with_state(App {
            adapters: Default::default(),
            geo_tiles: None,
            paged: None,
            hub: Arc::new(Mutex::new(hub)),
            auto_layout: false,
            live: None,
            token: Arc::new("test-token-with-at-least-24-chars".into()),
        });
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let uri = format!("ws://{}/ws", listener.local_addr()?);
        let task = tokio::spawn(async move {
            axum::serve(listener, app).await.unwrap();
        });
        Ok((uri, task))
    }
    async fn command(client: &mut Client, value: Value) -> Result<()> {
        client
            .send(ClientMessage::Text(
                (serde_json::to_string(&value)? + "\n").into(),
            ))
            .await?;
        Ok(())
    }
    async fn fact(client: &mut Client) -> Result<Value> {
        let message = tokio::time::timeout(Duration::from_secs(10), client.next())
            .await?
            .context("Missing reply")??;
        Ok(serde_json::from_str(message.to_text()?)?)
    }
    async fn scene(client: &mut Client) -> Result<Value> {
        for _ in 0..10 {
            let value = fact(client).await?;
            ensure!(value["type"] != "error", "Server error: {value}");
            if value["type"] == "scene" {
                return Ok(value);
            }
        }
        bail!("Scene did not arrive")
    }
    async fn hello(uri: &str) -> Result<Client> {
        let (mut client, _) = connect_async(uri).await?;
        command(&mut client, json!({"type":"hello_request","protocol":PROTOCOL,"token":"test-token-with-at-least-24-chars","ts_client":1})).await?;
        Ok(client)
    }
    #[test]
    fn actual_json_subscription_accepts_numeric_object_keys() -> Result<()> {
        let request: Request = serde_json::from_value(
            json!({"type":"subscribe_request","views":[1,2],"active_tabs":{"3":2},"visibility":{"7":false}}),
        )?;
        let Request::Subscribe {
            active_tabs,
            visibility,
            ..
        } = request
        else {
            panic!("wrong request")
        };
        assert_eq!(active_tabs.get(&3), Some(&2));
        assert_eq!(visibility.get(&7), Some(&false));
        assert!(
            serde_json::from_value::<Request>(
                json!({"type":"subscribe_request","views":[],"active_tabs":{"-1":0}})
            )
            .is_err()
        );
        Ok(())
    }

    #[test]
    #[ignore = "Requires authentic DimOS ReplayStream-derived grids on external SSD"]
    fn recorded_grids_joint_admission_reverse_seek_and_hidden_delivery() -> Result<()> {
        let file = std::env::var("RERUN_XR_GRID_RRD")?;
        let mut hub = rerun_xr_ingest::open_rrd(std::path::Path::new(&file))?;
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .context("Missing recording")?
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            multi_view: true,
            ..ClientSession::default()
        };
        client.activate(&hub, store)?;
        let first = client.scene(&mut hub)?;
        let initial = first
            .iter()
            .find(|frame| frame["type"] == "scene")
            .unwrap()
            .clone();
        assert_eq!(
            initial["entities"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|entity| entity["kind"] == "voxel_grid")
                .count(),
            2
        );
        assert_eq!(
            initial["entities"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|entity| entity["kind"] == "grid_map")
                .count(),
            1
        );
        let retained = Arc::clone(&client.blobs);
        let mut rejected = client.clone();
        rejected.budget(None, Some(json!({"max_triangles":1})))?;
        assert!(rejected.scene(&mut hub).is_err());
        assert!(Arc::ptr_eq(&retained, &client.blobs));
        let mut reduced = client.clone();
        reduced.budget(None, Some(json!({"max_triangles":1024})))?;
        let frames = reduced.scene(&mut hub)?;
        let reduced_scene = frames
            .iter()
            .find(|frame| frame["type"] == "scene")
            .unwrap();
        let triangles = reduced_scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|entity| entity["kind"] == "voxel_grid")
            .map(|entity| entity["params"]["triangles"].as_u64().unwrap())
            .sum::<u64>()
            + 2;
        assert!(triangles <= 1024);
        assert_eq!(reduced_scene["entities"].as_array().unwrap().len(), 3);
        let info = hub
            .timeline_info(client.store.as_ref().unwrap())?
            .into_iter()
            .find(|timeline| timeline.name == client.timeline)
            .unwrap();
        let original = client.time;
        client.time = info.range[1];
        client.scene(&mut hub)?;
        client.time = original;
        let reverse = client.scene(&mut hub)?;
        assert_eq!(
            reverse
                .iter()
                .find(|frame| frame["type"] == "scene")
                .unwrap()["entities"],
            initial["entities"]
        );
        client.visible = false;
        let hidden = client.scene(&mut hub)?;
        assert!(hidden.iter().all(|frame| frame["type"] != "scene"));
        Ok(())
    }
    #[test]
    fn mixed_mesh_parts_keep_canonical_draws_and_primitive_resources() -> Result<()> {
        let merged = coalesce_entities(
            vec![
                json!({"entity_idx":7,"view_id":2,"kind":"mesh","blob_ids":[11],"params":{"entity_path":"/mixed","archetypes":["Mesh3D"]},"density":{"source":2,"delivered":2,"unit":"triangles"}}),
                json!({"entity_idx":7,"view_id":2,"kind":"mesh","blob_ids":[12],"resource_blob_ids":[99],"params":{"entity_path":"/mixed","mesh_draws":[{"blob_id":12,"root_from_mesh":[1,0,0,0,1,0,0,0,1,3,4,5]}],"bounds_min":[3,4,5],"bounds_max":[4,5,6]},"density":{"source":3,"delivered":3,"unit":"triangles"}}),
                json!({"entity_idx":7,"view_id":2,"kind":"instances","blob_ids":[13],"params":{"archetypes":["Boxes3D"]}}),
                json!({"entity_idx":7,"view_id":2,"kind":"instances","blob_ids":[14],"params":{"archetypes":["Ellipsoids3D"]}}),
            ],
            true,
        )?;
        assert_eq!(merged.len(), 1);
        let mesh = &merged[0];
        assert_eq!(mesh["entity_idx"], 7);
        assert_eq!(mesh["view_id"], 2);
        assert_eq!(mesh["blob_ids"], json!([11, 12]));
        assert_eq!(mesh["resource_blob_ids"], json!([99]));
        assert_eq!(
            mesh["params"]["mesh_draws"][0]["root_from_mesh"],
            json!([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0])
        );
        assert_eq!(mesh["params"]["mesh_draws"][1]["root_from_mesh"][9], 3);
        assert!(mesh["params"].get("bounds_min").is_none());
        assert_eq!(mesh["density"]["delivered"], 5);
        assert_eq!(mesh["attachments"][0]["blob_ids"], json!([13, 14]));
        Ok(())
    }
    #[test]
    fn label_budget_is_transactional_with_geometry_limits() -> Result<()> {
        let mut client = ClientSession::default();
        client.budget(None, Some(json!({"max_labels":12})))?;
        for invalid in [json!(0), json!(201), json!(1.5), json!("12")] {
            assert!(
                client
                    .budget(None, Some(json!({"max_labels":invalid})))
                    .is_err()
            );
            assert_eq!(client.label_budget, 12);
        }
        assert!(
            client
                .budget(None, Some(json!({"max_labels":20,"max_triangles":0})))
                .is_err()
        );
        assert_eq!(client.label_budget, 12);
        Ok(())
    }
    #[test]
    fn mesh_budget_updates_are_transactional_and_respect_class_floor() -> Result<()> {
        let mut client = ClientSession::default();
        assert_eq!(client.mesh_cap, 2);
        client.budget(Some(json!({"meshes": 1})), None)?;
        assert_eq!(client.mesh_cap, 1);
        assert!(
            client
                .budget(Some(json!({"meshes": 2})), Some(json!({"max_triangles":0})))
                .is_err()
        );
        assert_eq!(client.mesh_cap, 1);
        assert_eq!(client.triangle_budget, 2_000_000);
        for value in [json!(0), json!(3), json!(1.5), json!("1")] {
            assert!(client.budget(Some(json!({"meshes":value})), None).is_err());
            assert_eq!(client.mesh_cap, 1);
        }
        client.min_rate = 2.;
        assert!(client.budget(Some(json!({"meshes":1})), None).is_err());
        client.budget(Some(json!({"meshes":2})), None)?;
        assert_eq!(client.mesh_cap, 2);
        Ok(())
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn wrong_token_is_explicit_and_closed() -> Result<()> {
        let (uri, task) = start().await?;
        let (mut client, _) = connect_async(uri).await?;
        command(
            &mut client,
            json!({"type":"hello_request","protocol":PROTOCOL,"token":"wrong","ts_client":1}),
        )
        .await?;
        assert_eq!(fact(&mut client).await?["code"], "unauthorized");
        assert!(matches!(
            client.next().await.transpose()?,
            Some(ClientMessage::Close(_))
        ));
        task.abort();
        Ok(())
    }
    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn reductions_preserve_presence_and_are_labelled() -> Result<()> {
        let (uri, task) = start().await?;
        let mut client = hello(&uri).await?;
        let _ = scene(&mut client).await?;
        command(
            &mut client,
            json!({"type":"budget_request","budgets":{"max_points":3}}),
        )
        .await?;
        let reduced = scene(&mut client).await?;
        let entities = reduced["entities"].as_array().unwrap();
        assert_eq!(entities.len(), 3, "{reduced}");
        assert!(entities.iter().all(|e| e["density"]["delivered"] == 1));
        assert_eq!(reduced["decimated"].as_array().unwrap().len(), 2);
        task.abort();
        Ok(())
    }
    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn independent_cursors_blob_reply_and_failed_budget_rollback() -> Result<()> {
        let (uri, task) = start().await?;
        let mut first = hello(&uri).await?;
        let mut second = hello(&uri).await?;
        let initial = scene(&mut first).await?;
        let other = scene(&mut second).await?;
        assert_eq!(initial["entities"], other["entities"]);
        let blob = initial["entities"][0]["blob_ids"][0].as_u64().unwrap();
        command(&mut first, json!({"type":"blob_request","blob_ids":[blob]})).await?;
        let frame = first.next().await.context("Missing blob")??.into_data();
        assert_eq!(Header::decode(&frame)?.blob_id, blob);
        assert_eq!(PointTile::decode(&frame[24..])?.points.len(), 1);
        command(
            &mut first,
            json!({"type":"budget_request","budgets":{"max_points":1}}),
        )
        .await?;
        assert_eq!(fact(&mut first).await?["type"], "error");
        command(
            &mut first,
            json!({"type":"time_request","timeline":"frame","t":20}),
        )
        .await?;
        let later = scene(&mut first).await?;
        assert_eq!(
            later["entities"]
                .as_array()
                .unwrap()
                .iter()
                .map(|e| e["density"]["source"].as_u64().unwrap())
                .sum::<u64>(),
            18
        );
        command(&mut second, json!({"type":"time_request","t":0})).await?;
        assert_eq!(scene(&mut second).await?["entities"], initial["entities"]);
        command(&mut first, json!({"type":"subscribe_request","views":[]})).await?;
        assert_eq!(
            fact(&mut first).await?,
            json!({"type":"subscription","views":[]})
        );
        assert_eq!(fact(&mut first).await?["type"], "time");
        // A hidden cursor change must not send a replacement scene or discard cached blobs.
        command(&mut first, json!({"type":"time_request","t":0})).await?;
        assert_eq!(fact(&mut first).await?["t"], 0);
        let retained = later["entities"][0]["blob_ids"][0].as_u64().unwrap();
        command(
            &mut first,
            json!({"type":"blob_request","blob_ids":[retained]}),
        )
        .await?;
        let frame = first
            .next()
            .await
            .context("Missing retained blob")??
            .into_data();
        assert_eq!(Header::decode(&frame)?.blob_id, retained);
        command(&mut first, json!({"type":"subscribe_request","views":[0]})).await?;
        assert_eq!(
            fact(&mut first).await?,
            json!({"type":"subscription","views":[0]})
        );
        assert_eq!(scene(&mut first).await?["entities"], initial["entities"]);
        task.abort();
        Ok(())
    }
    #[test]
    fn hidden_views_do_not_extract_and_failed_show_keeps_them_hidden() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store)?;
        client.scene(&mut hub)?;
        let blobs = Arc::clone(&client.blobs);
        client.visible = false;
        client.budget(None, Some(json!({"max_points":1})))?;
        assert_eq!(client.scene(&mut hub)?.len(), 1);
        assert!(Arc::ptr_eq(&blobs, &client.blobs));
        let mut candidate = client.clone();
        candidate.visible = true;
        assert!(candidate.scene(&mut hub).is_err());
        assert!(!client.visible);
        assert!(Arc::ptr_eq(&blobs, &client.blobs));
        Ok(())
    }
}

#[cfg(test)]
mod video_integration_tests;

mod entity_rates;

mod selection_session;

#[cfg(test)]
mod selection_tests;

mod selection_offers;

#[cfg(test)]
mod adapters_tests;

#[cfg(test)]
mod recording_activation_tests;

#[cfg(test)]
mod line_radii_tests;

#[cfg(test)]
mod zstd_integration_tests;

#[cfg(test)]
mod spatial_parity_tests;
