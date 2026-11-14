mod adapters_session;
mod assistant_gateway;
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
mod go2_camera;
mod go2_config;
mod go2_detector;
mod go2_recovery;
mod go2_session;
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
pub mod preparation;
#[cfg(test)]
mod recorded_2d_tests;
mod recorded_auxiliary;
mod recorded_depth;
mod recorded_history;
mod recorded_views;
mod replay_engine;
#[allow(dead_code)]
mod retained_placements;
mod scene_parts;
mod shared_blob;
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
    group(ArgGroup::new("source").required(true).multiple(true).args(["file", "connect", "serve", "fixture", "robotics_fixture", "mesh_fixture", "depth_fixture", "image_fixture", "encoded_image_fixture", "camera_image_fixture", "rgbd_fixture", "depth_formats_fixture", "camera_same_entity_fixture", "doctor", "go2_showcase"])),
    group(ArgGroup::new("data_source").multiple(false).args(["file","connect","serve","fixture","robotics_fixture","mesh_fixture","depth_fixture","image_fixture","encoded_image_fixture","camera_image_fixture","rgbd_fixture","depth_formats_fixture","camera_same_entity_fixture"]))
)]
struct Args {
    /// Saved configuration attaching to the normally launched Go2 stack.
    #[arg(long, conflicts_with_all=["file","connect","serve","fixture","robotics_fixture","mesh_fixture","depth_fixture","image_fixture","encoded_image_fixture","camera_image_fixture","rgbd_fixture","depth_formats_fixture","camera_same_entity_fixture","dimos","dimos_navigation"])]
    go2_showcase: Option<PathBuf>,
    /// Print host/platform/optional decoder diagnostics without opening a source.
    #[arg(long, conflicts_with_all=["file","connect","serve","fixture","robotics_fixture","mesh_fixture","depth_fixture","image_fixture","encoded_image_fixture","camera_image_fixture","rgbd_fixture","depth_formats_fixture","camera_same_entity_fixture"])]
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

pub fn run_host() -> Result<()> {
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
    let go2_config = args
        .go2_showcase
        .as_deref()
        .map(go2_config::Config::load)
        .transpose()?;
    if args.doctor {
        let mut diagnostics = distribution::diagnostics();
        if let Some(config) = &go2_config {
            let worker = go2_detector::DetectorWorker::spawn(&config.python).await?;
            diagnostics["go2_showcase"] = json!({"available":true,"detector":worker.ready,"same_stack_asserted":config.same_stack});
            worker.shutdown().await;
        }
        println!("{}", serde_json::to_string_pretty(&diagnostics)?);
        return Ok(());
    }
    if let Some(config) = &go2_config {
        args.connect = Some(config.rerun_proxy.clone());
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
    let mut adapter_owner = adapters_session::Owner::start(adapter_config, hub.clone())?;
    if let Some(config) = go2_config {
        let source = live
            .clone()
            .context("Showcase requires a live Rerun proxy")?;
        let service = go2_session::Service::start(config, hub.clone(), source).await?;
        adapter_owner.configure_go2(service)?;
    }
    let adapters = adapter_owner.shared.clone();
    let status_live = live.clone();
    let network_lease: Arc<dyn Send + Sync> = Arc::new((_network_memory, _network_replay_memory));
    let geo_tiles = geo_tiles::configure(&geo_args, paged.clone(), live.clone())?;
    let assistant_router = assistant_gateway::configured()?;
    let server = rerun_xr_connectivity::server::Server::start(network_config, |binding| {
        binding.gate.retain_network_lease(network_lease.clone());
        let assistant = assistant_router(binding.gate.clone(), binding.token.expose().into());
        Router::new()
            .route("/ws", get(upgrade))
            .route("/rerun-xr", get(upgrade))
            .route("/go2-camera", get(go2_camera::upgrade))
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
            .merge(assistant)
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
    #[serde(rename = "go2_request")]
    Go2(go2_session::Request),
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
use replay_engine::ClientSession;

use rerun_xr_replay::assembly::{coalesce_entities, scalar_record};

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
    // Showcase has its own live map/LiDAR presentation; native desktop blueprint hides LiDAR.
    client.recorded_blueprints = app.adapters.go2.is_none()
        && client.multi_view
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
    let mut go2 = if extensions
        .as_ref()
        .is_some_and(|e| e.iter().any(|e| e == "go2_demo"))
    {
        match &app.adapters.go2 {
            Some(service) => Some(service.attach(device).await?),
            None => None,
        }
    } else {
        None
    };
    let mut go2_tick = tokio::time::interval(Duration::from_millis(100));
    go2_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut writeback = app.adapters.writeback()?;
    let mut writeback_status = writeback.as_ref().map(|a| a.status.clone());
    let mut link = adapters_session::Link::new(app.adapters.clone())?;
    let mut link_updates = link.controller.member.updates.clone();
    let mut desktop_status = app.adapters.desktop_status();
    let mut previous_link_capability = app.adapters.link_capability();
    let unavailable = |reason: &str| json!({"available":false,"reason":reason});
    send(&mut socket, json!({"type":"hello","host_identity":rerun_xr_connectivity::session::identity(),"client_id":format!("local-{}", now()),"time_sync":{"ts_client":ts_client,"ts_server":now()},"server":{"version":env!("CARGO_PKG_VERSION"),"rerun_version":"0.39.0"},
        "minor":client.wire_minor,"extensions":([if go2.is_some(){Some("go2_demo")}else{None},if zstd_negotiated{Some("zstd")}else{None},if client.categories.mappings_enabled{Some("component_mappings")}else{None},if client.audio.enabled{Some("audio_pcm")}else{None},if client.network.negotiated{Some("network_budget")}else{None},if client.geo.enabled{Some("geo_maps")}else{None},if client.categories.states_enabled{Some("state_timelines")}else{None},if client.categories.bars_enabled{Some("bar_charts")}else{None},if client.placement_updates{Some("retained_placements")}else{None},if client.tables.enabled{Some("table_panels")}else{None},if client.graph.enabled{Some("graph_panels")}else{None},if client.selection_enabled{Some("selection")}else{None},if client.splat.enabled{Some("splats")}else{None},if client.tensor_slices{Some("tensor_slices")}else{None},if client.metadata_chunks{Some("metadata_chunks")}else{None},if client.recorded_blueprints{Some("recorded_blueprint")}else{None}, if client.volume.enabled {Some("volumes")} else {None}, if client.volume.raw_f16 {Some("volume_f16")} else {None}, if client.rich_series {Some("rich_series")} else {None}, if client.live_negotiated {Some("live")} else {None}, if client.instance_poses {Some("instance_poses")} else {None}, if client.instance_picking {Some("instance_picking")} else {None}, if client.arrow_radii {Some("arrow_radii")} else {None}, if client.transform_axes {Some("transform_axes")} else {None}, if client.line_radii {Some("line_radii")} else {None}, if client.capsule_dimensions {Some("capsule_dimensions")} else {None}, if client.entity_attachments {Some("entity_attachments")} else {None}, if client.multi_view {Some("multi_view")} else {None}, if client.timeline_density {Some("timeline_density")} else {None}, if client.typed_depth {Some("typed_depth")} else {None}, if client.video_streams {Some("video_streams")} else {None}].into_iter().flatten().collect::<Vec<_>>()),
        "capabilities":{"go2_demo":{"available":go2.is_some()},"component_mappings":{"available":client.categories.mappings_enabled,"view_classes":["StateTimeline","BarChart"],"max_active_instructions":64,"selector_runtime":"pinned_arrow"},"selection":{"available":client.selection_enabled},"extensions":["go2_demo","zstd","component_mappings","audio_pcm","network_budget","geo_maps","state_timelines","bar_charts","retained_placements","table_panels","selection","graph_panels","splats","tensor_slices","metadata_chunks","recorded_blueprint","volumes","volume_f16","rich_series","entity_attachments","multi_view","timeline_density","typed_depth","video_streams","instance_poses","capsule_dimensions","transform_axes","line_radii","arrow_radii","instance_picking","live"],"live":if app.live.is_some() {json!({"available":true})} else {unavailable("opened source is a finite recording")},"video":{"available":true,"codecs":["h264","h265","av1","vp8","vp9"],"max_streams":client.video_limit},"lazy_loading":unavailable("spike only; session integration pending"),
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
    send(&mut socket, json!({"type":"recordings","recordings":catalog.iter().filter(|r| r.recording).map(|r| json!({"store_id":r.store_id,"name":r.store_id,"source":if app.live.is_some() {"live"} else {"snapshot"},"state":"ready","reason":null,"semantic_preparation":{"state":"preparation_required","code":"semantic_preparation_required","action":"Run rerun-xr-prepare export, then configure assistant.broker --semantic-jobs with allowed input roots"}})).collect::<Vec<_>>()})).await?;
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
            _=go2_tick.tick(),if go2.is_some()=>{if let Some(g)=go2.as_mut() && let Some(frame)=g.refresh(&client)?{send(&mut socket,frame).await?;}continue;},
            frame=async{match go2.as_mut(){Some(g)=>g.rx.recv().await,None=>std::future::pending().await}}=>{if let Some(frame)=frame{send(&mut socket,frame).await?;}continue;},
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
        if let Request::Go2(request) = request {
            let id = request.request_id;
            if let Err(error) = go2
                .as_mut()
                .context("Go2 showcase extension unavailable")
                .and_then(|g| g.request(&client, request))
            {
                send(&mut socket,json!({"type":"go2_result","request_id":id,"ok":false,"reason":error.to_string()})).await?;
            }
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
        if matches!(
            &request,
            Request::Recording { .. }
                | Request::Subscribe { .. }
                | Request::Time { .. }
                | Request::Step { .. }
        ) && let Some(g) = go2.as_mut()
        {
            g.reset_source();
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
                    .or_else(|| client.blobs.get(&id).map(|v| &**v))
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
                Request::Go2(_) => unreachable!("Go2 control handled outside scene transactions"),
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
