//! Showcase controls live outside scene clones. Every main XR session owns one AR identity.
use crate::{ClientSession, go2_config::Config, go2_detector::DetectorWorker};
use anyhow::{Context, Result, bail, ensure};
use rerun_xr_adapters::ar_module::{Client, Snapshot};
use rerun_xr_connectivity::credentials::random_hex;
use rerun_xr_ingest::{StoreHub, go2_source::Go2Source, live::owner::LiveSourceHandle};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::VecDeque,
    sync::{
        Arc, Mutex, Weak,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};
use tokio::sync::{mpsc, watch};
use tokio_util::sync::CancellationToken;

#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub request_id: u64,
    pub action: String,
    #[serde(default)]
    pub offer_id: Option<u64>,
    #[serde(default)]
    pub source_generation: Option<u64>,
    #[serde(default)]
    pub view_id: Option<u32>,
    #[serde(default)]
    pub entity_path: Option<String>,
    #[serde(default)]
    pub space_origin: Option<String>,
    #[serde(default)]
    pub sample_time: Option<i64>,
    #[serde(default)]
    pub position: Option<[f64; 3]>,
    #[serde(default)]
    pub yaw: Option<f64>,
    #[serde(default)]
    pub candidate_id: Option<String>,
    #[serde(default)]
    pub visible: Option<bool>,
}
#[derive(Clone)]
struct Binding {
    generation: u64,
    store: Option<String>,
    reference: String,
    reconnects: u64,
    pose_seen: Option<i64>,
    lidar_seen: Option<i64>,
    pose_advances: u8,
    lidar_advances: u8,
    ready: bool,
    reason: String,
    source: Option<Go2Source>,
}
impl Default for Binding {
    fn default() -> Self {
        Self {
            generation: 1,
            store: None,
            reference: String::new(),
            reconnects: 0,
            pose_seen: None,
            lidar_seen: None,
            pose_advances: 0,
            lidar_advances: 0,
            ready: false,
            reason: "Waiting for current robot and Rerun data".into(),
            source: None,
        }
    }
}
struct Registration {
    state: Weak<Mutex<ControlState>>,
    client: Arc<Mutex<Client>>,
}
pub struct Service {
    pub config: Config,
    monitor: Mutex<Client>,
    closed: AtomicBool,
    hub: Arc<Mutex<StoreHub>>,
    live: LiveSourceHandle,
    binding: Mutex<Binding>,
    sessions: Mutex<Vec<Registration>>,
    pub detector: Arc<tokio::sync::Mutex<Option<DetectorWorker>>>,
    detector_status: watch::Receiver<Value>,
    detector_cancel: CancellationToken,
    detector_task: Mutex<Option<tokio::task::JoinHandle<()>>>,
    pub detector_ready: Value,
}
impl Service {
    pub async fn start(
        config: Config,
        hub: Arc<Mutex<StoreHub>>,
        live: LiveSourceHandle,
    ) -> Result<Arc<Self>> {
        let worker = DetectorWorker::spawn(&config.python).await?;
        let detector_ready = worker.ready.clone();
        let (detector_status_tx, detector_status) = watch::channel(
            json!({"available":true,"generation":1,"restarting":false,"reason":null,"profile":detector_ready}),
        );
        let monitor =
            Client::connect(&config.ar_endpoint, "Rerun XR Go2 preflight observer").await?;
        let service = Arc::new(Self {
            config,
            monitor: Mutex::new(monitor),
            closed: AtomicBool::new(false),
            hub,
            live,
            binding: Mutex::new(Binding::default()),
            sessions: Mutex::new(Vec::new()),
            detector: Arc::new(tokio::sync::Mutex::new(Some(worker))),
            detector_status,
            detector_cancel: CancellationToken::new(),
            detector_task: Mutex::new(None),
            detector_ready,
        });
        let weak_service = Arc::downgrade(&service);
        let retired = Arc::new(move || {
            if let Some(service) = weak_service.upgrade() {
                let sessions = service.sessions.lock().unwrap();
                for registered in sessions.iter() {
                    if let Some(state) = registered.state.upgrade() {
                        let mut state = state.lock().unwrap();
                        state.retire_detector();
                    }
                }
            }
        });
        let recovery = crate::go2_recovery::start(
            service.config.python.clone(),
            Arc::downgrade(&service.detector),
            detector_status_tx,
            service.detector_cancel.clone(),
            retired,
        );
        *service.detector_task.lock().unwrap() = Some(recovery);
        let weak = Arc::downgrade(&service);
        tokio::spawn(async move {
            let mut tick = tokio::time::interval(Duration::from_millis(100));
            loop {
                tick.tick().await;
                let Some(service) = weak.upgrade() else { break };
                if service.closed.load(Ordering::Acquire) {
                    break;
                }
                service.poll_binding();
                let lost = !service.monitor.lock().unwrap().snapshot().connected;
                if lost {
                    if let Ok(client) = Client::connect(
                        &service.config.ar_endpoint,
                        "Rerun XR Go2 preflight observer",
                    )
                    .await
                    {
                        if service.closed.load(Ordering::Acquire) {
                            let _ = client.shutdown().await;
                            break;
                        }
                        let old = std::mem::replace(&mut *service.monitor.lock().unwrap(), client);
                        let _ = old.shutdown().await;
                    } else {
                        tokio::time::sleep(Duration::from_millis(500)).await;
                    }
                }
            }
        });
        Ok(service)
    }
    fn poll_binding(&self) {
        let snapshot = self.monitor.lock().unwrap().snapshot();
        let status = self.live.status();
        let reference = snapshot
            .hello
            .as_ref()
            .map(|h| h.odom_reference_id.clone())
            .unwrap_or_default();
        let result = (|| -> Result<(String, Go2Source)> {
            ensure!(
                snapshot.connected,
                "ARModule disconnected; waiting for a fresh backend attachment"
            );
            let hello = snapshot
                .hello
                .as_ref()
                .context("ARModule handshake incomplete")?;
            ensure!(
                hello.capabilities["navigation"]["nav_goal"]["available"] == true
                    && hello.capabilities["estop"]["available"] == true,
                "ARModule navigation confirmation and Stop capabilities required"
            );
            ensure!(
                status.transport_ready
                    && !matches!(
                        status.state,
                        rerun_xr_ingest::live::owner::SourceState::Reconnecting
                            | rerun_xr_ingest::live::owner::SourceState::ResyncRequired
                            | rerun_xr_ingest::live::owner::SourceState::Failed
                            | rerun_xr_ingest::live::owner::SourceState::Closed
                    ),
                "Rerun proxy disconnected or resynchronizing"
            );
            let mut hub = self
                .hub
                .lock()
                .map_err(|_| anyhow::anyhow!("Source lock poisoned"))?;
            let stores = hub
                .recordings()
                .filter(|(id, _)| {
                    id.is_recording()
                        && id.application_id().to_string() == self.config.application_id
                })
                .map(|(id, _)| id.to_string())
                .collect::<Vec<_>>();
            let now = crate::now();
            let mut eligible = Vec::new();
            let mut failures = Vec::new();
            for store in stores {
                let source = (|| -> Result<Go2Source> {
                    let source = hub.go2_source(
                        &store,
                        &self.config.timeline,
                        &self.config.pose_path,
                        &self.config.lidar_path,
                        &self.config.costmap_path,
                    )?;
                    fresh(now, source.pose_time, 0.5, "Robot odometry")?;
                    fresh(now, source.lidar_time, 2.5, "LiDAR")?;
                    if let Some(time) = source.costmap_time {
                        fresh(now, time, 3., "Navigation costmap")?;
                    }
                    Ok(source)
                })();
                match source {
                    Ok(source) => eligible.push((store, source)),
                    Err(error) => failures.push(error.to_string()),
                }
            }
            ensure!(
                eligible.len() == 1,
                "Expected exactly one fresh live recording for configured Rerun application; found {}{}",
                eligible.len(),
                if eligible.is_empty() {
                    format!(
                        ": {}",
                        failures
                            .first()
                            .map(String::as_str)
                            .unwrap_or("no matching recording")
                    )
                } else {
                    String::new()
                }
            );
            let (store, source) = eligible.pop().unwrap();
            let pose = snapshot
                .pose
                .as_ref()
                .context("ARModule current pose unavailable")?;
            let ts = pose["ts"]
                .as_f64()
                .context("ARModule pose timestamp missing")?;
            ensure!((now - ts).abs() <= 0.5, "ARModule pose is stale");
            let ar: [f64; 3] = serde_json::from_value(pose["position"].clone())?;
            let native = [
                source.root_from_base[3],
                source.root_from_base[7],
                source.root_from_base[11],
            ];
            let expected = self
                .config
                .map(native, hello.robot.odom_scale_correction_factor);
            ensure!(
                distance(ar, expected) <= 0.15,
                "ARModule/Rerun pose mismatch; check configured same-stack/frame binding"
            );
            let q: [f64; 4] = serde_json::from_value(pose["orientation"].clone())?;
            let yaw =
                (2. * (q[3] * q[2] + q[0] * q[1])).atan2(1. - 2. * (q[1] * q[1] + q[2] * q[2]));
            let m = &source.root_from_base;
            let expected_yaw = m[4].atan2(m[0])
                + self.config.ar_from_native[4].atan2(self.config.ar_from_native[0]);
            ensure!(
                (yaw - expected_yaw)
                    .sin()
                    .atan2((yaw - expected_yaw).cos())
                    .abs()
                    <= 10f64.to_radians(),
                "ARModule/Rerun heading mismatch"
            );
            Ok((store, source))
        })();
        let mut binding = self.binding.lock().unwrap();
        let identity_changed =
            binding.reference != reference || binding.reconnects != status.reconnects;
        if identity_changed {
            binding.generation = binding.generation.saturating_add(1);
            binding.reference = reference;
            binding.reconnects = status.reconnects;
            binding.pose_seen = None;
            binding.lidar_seen = None;
            binding.pose_advances = 0;
            binding.lidar_advances = 0;
        }
        match result {
            Ok((store, source)) => {
                if binding.store.as_ref().is_some_and(|old| old != &store) {
                    binding.generation = binding.generation.saturating_add(1);
                    binding.pose_seen = None;
                    binding.lidar_seen = None;
                    binding.pose_advances = 0;
                    binding.lidar_advances = 0;
                }
                if binding.pose_seen.is_none_or(|old| source.pose_time > old) {
                    binding.pose_advances = binding.pose_advances.saturating_add(1);
                    binding.pose_seen = Some(source.pose_time);
                }
                if binding.lidar_seen.is_none_or(|old| source.lidar_time > old) {
                    binding.lidar_advances = binding.lidar_advances.saturating_add(1);
                    binding.lidar_seen = Some(source.lidar_time);
                }
                binding.store = Some(store);
                binding.source = Some(source);
                binding.ready = binding.pose_advances >= 2 && binding.lidar_advances >= 2;
                binding.reason = if binding.ready {
                    String::new()
                } else {
                    "Waiting for continuing odometry and LiDAR samples".into()
                };
            }
            Err(error) => {
                if binding.ready {
                    binding.generation = binding.generation.saturating_add(1);
                }
                binding.ready = false;
                binding.reason = error.to_string();
                binding.source = None;
                binding.pose_advances = 0;
                binding.lidar_advances = 0;
                binding.pose_seen = None;
                binding.lidar_seen = None;
            }
        }
    }
    pub async fn attach(self: &Arc<Self>, name: &str) -> Result<Controller> {
        let client = Arc::new(Mutex::new(
            Client::connect(&self.config.ar_endpoint, name).await?,
        ));
        let ticket = random_hex::<32>()?;
        let (tx, rx) = mpsc::channel(16);
        let generation = self.binding.lock().unwrap().generation;
        let state = Arc::new(Mutex::new(ControlState::new(generation, ticket.clone())));
        let mut sessions = self.sessions.lock().unwrap();
        sessions.retain(|r| r.state.strong_count() > 0);
        ensure!(sessions.len() < 8, "Showcase controller capacity reached");
        sessions.push(Registration {
            state: Arc::downgrade(&state),
            client: client.clone(),
        });
        Ok(Controller {
            service: self.clone(),
            client,
            state,
            ticket,
            tx,
            rx,
            last_state: Value::Null,
        })
    }
    async fn stop_controller(&self, client: &Client) -> Result<()> {
        match client.stop().await {
            Ok(()) => Ok(()),
            Err(error) => {
                let observer = self.monitor.lock().unwrap().clone();
                observer.stop().await.with_context(|| {
                    format!("Controller Stop failed ({error}); observer Stop also failed")
                })
            }
        }
    }
    pub async fn shutdown(&self) {
        self.closed.store(true, Ordering::Release);
        self.detector_cancel.cancel();
        let task = self.detector_task.lock().unwrap().take();
        if let Some(mut task) = task
            && tokio::time::timeout(Duration::from_secs(3), &mut task)
                .await
                .is_err()
        {
            task.abort();
            let _ = task.await;
        }
        let clients = {
            let mut all = self.sessions.lock().unwrap();
            for r in all.iter() {
                if let Some(s) = r.state.upgrade() {
                    let mut s = s.lock().unwrap();
                    s.alive = false;
                    s.invalidate();
                }
            }
            let clients = all.iter().map(|r| r.client.clone()).collect::<Vec<_>>();
            all.clear();
            clients
        };
        // Stop through the surviving observer first, before joining independent clients.
        let monitor = self.monitor.lock().unwrap().clone();
        let _ = monitor.stop().await;
        futures::future::join_all(clients.into_iter().map(|client| async move {
            let client = client.lock().unwrap().clone();
            let _ = client.shutdown().await;
        }))
        .await;
        let _ = monitor.shutdown().await;
        if let Some(worker) = self.detector.lock().await.take() {
            worker.shutdown().await;
        }
    }
    pub(crate) fn detector_status(&self) -> Value {
        self.detector_status.borrow().clone()
    }
    pub(crate) fn capture_binding_current(&self, generation: u64) -> bool {
        let binding = self.binding.lock().unwrap();
        binding.ready && binding.generation == generation && !self.closed.load(Ordering::Acquire)
    }
    pub(crate) fn camera_owner(&self, ticket: &str) -> Result<CameraAttachment> {
        ensure!(ticket.len() == 64, "Invalid camera attachment ticket");
        let sessions = self.sessions.lock().unwrap();
        for session in sessions.iter() {
            if let Some(owner) = session.state.upgrade() {
                let mut state = owner.lock().unwrap();
                if rerun_xr_connectivity::credentials::secret_matches(&state.camera_ticket, ticket)
                {
                    ensure!(
                        state.alive && !state.camera_attached && !state.camera_claimed,
                        "Camera attachment ticket already used or expired"
                    );
                    state.camera_attached = true;
                    state.camera_claimed = true;
                    drop(state);
                    return Ok(CameraAttachment { state: owner });
                }
            }
        }
        bail!("Camera controller session expired")
    }
}
pub(crate) struct CameraAttachment {
    pub state: Arc<Mutex<ControlState>>,
}
impl Drop for CameraAttachment {
    fn drop(&mut self) {
        let mut state = self.state.lock().unwrap();
        state.camera_attached = false;
        state.sightings.clear();
    }
}
fn fresh(now: f64, stamp: i64, max_age: f64, label: &str) -> Result<()> {
    let age = now - stamp as f64 * 1e-9;
    ensure!(
        age >= -0.25 && age <= max_age,
        "{label} is stale or clock binding differs"
    );
    Ok(())
}
#[derive(Clone)]
struct Offer {
    id: u64,
    view: u32,
    time: i64,
    at: Instant,
    quad: [[f64; 3]; 4],
    origin: String,
    view_from_root: [f64; 12],
}
struct Execution {
    baseline: Value,
    revision: Option<u64>,
    nav_sequence: u64,
    stopping: bool,
    seen_active: bool,
    view_from_root: [f64; 12],
}
struct Candidate {
    id: String,
    at: Instant,
    position: [f64; 3],
    yaw: f64,
    view_from_root: [f64; 12],
}
pub(crate) struct ControlState {
    alive: bool,
    reconnecting: bool,
    intent: u64,
    generation: u64,
    visible: bool,
    last_id: u64,
    offer_serial: u64,
    offers: VecDeque<Offer>,
    candidate: Option<Candidate>,
    pending: bool,
    last_heartbeat: Instant,
    pub(crate) reacquisition_generation: u64,
    motion_suppressed: bool,
    pose_history: VecDeque<(f64, [f64; 3], [f64; 4])>,
    last_pose_ts: Option<f64>,
    last_nav: Value,
    execution: Option<Execution>,
    sightings: VecDeque<(Instant, [f64; 16])>,
    camera_ticket: String,
    camera_attached: bool,
    camera_claimed: bool,
    observed_tracking: Option<(u64, u64, u64)>,
}
impl ControlState {
    fn new(generation: u64, ticket: String) -> Self {
        Self {
            alive: true,
            reconnecting: false,
            intent: 0,
            generation,
            visible: true,
            last_id: 0,
            offer_serial: 0,
            offers: VecDeque::new(),
            candidate: None,
            pending: false,
            last_heartbeat: Instant::now(),
            reacquisition_generation: 1,
            motion_suppressed: true,
            pose_history: VecDeque::new(),
            last_pose_ts: None,
            last_nav: Value::Null,
            execution: None,
            sightings: VecDeque::new(),
            camera_ticket: ticket,
            camera_attached: false,
            camera_claimed: false,
            observed_tracking: None,
        }
    }
    fn invalidate(&mut self) {
        self.intent = self.intent.saturating_add(1);
        self.candidate = None;
        self.offers.clear();
        self.reacquisition_generation = self.reacquisition_generation.saturating_add(1);
        self.motion_suppressed = true;
        self.pose_history.clear();
        self.observed_tracking = None;
        self.sightings.clear();
    }
    fn retire_detector(&mut self) {
        self.reacquisition_generation = self.reacquisition_generation.saturating_add(1);
        self.sightings.clear();
        self.observed_tracking = None;
    }
    fn mark_stopping(&mut self, snapshot: &Snapshot) {
        let moving = self.execution.is_some()
            || snapshot
                .interaction
                .as_ref()
                .is_some_and(|i| !i["active_goal"].is_null());
        self.invalidate();
        if moving {
            self.execution = Some(Execution {
                baseline: Value::Null,
                revision: snapshot
                    .interaction
                    .as_ref()
                    .and_then(|i| i["revision"].as_u64()),
                nav_sequence: snapshot.nav_sequence,
                stopping: true,
                seen_active: true,
                view_from_root: IDENTITY,
            });
        }
    }
    fn observe_backend(&mut self, s: &Snapshot) {
        let nav = s.nav.clone().unwrap_or(Value::Null);
        let interaction = s.interaction.clone().unwrap_or(Value::Null);
        let active = nav["state"] == "following_path" || !interaction["active_goal"].is_null();
        let authority_held = interaction["authority"]["held"] == true
            && s.hello.as_ref().is_none_or(|hello| {
                interaction["authority"]["client_id"].as_str() != Some(hello.client_id.as_str())
            });
        let mut terminal = false;
        let mut retired = false;
        if let Some(execution) = self.execution.as_mut() {
            let revision = interaction["revision"].as_u64().unwrap_or(0);
            if execution.stopping {
                terminal = execution.revision.is_some_and(|r| revision > r)
                    && !active
                    && s.nav_sequence > execution.nav_sequence
                    && (nav["state"] == "resolved" || nav["state"] == "idle");
            } else if let Some(confirmation) = s
                .last_confirmation
                .as_ref()
                .filter(|c| *c != &execution.baseline)
            {
                if confirmation["status"] != "accepted" {
                    retired = true;
                } else if confirmation["epoch"] == interaction["epoch"]
                    && s.confirmed_goal.is_some()
                    && s.confirmed_goal_revision
                        >= confirmation["revision"].as_u64().unwrap_or(u64::MAX)
                {
                    execution.revision = Some(s.confirmed_goal_revision);
                    execution.seen_active = true;
                    // A subsequent shared goal cannot be reported as this controller's completion.
                    retired = s.confirmed_target_superseded;
                    terminal = !retired
                        && revision > s.confirmed_goal_revision
                        && !active
                        && s.nav_sequence > execution.nav_sequence
                        && nav["state"] == "resolved";
                }
            }
        }
        if terminal || retired {
            self.execution = None;
            self.invalidate();
        }
        if active || authority_held || self.execution.is_some() {
            if !self.motion_suppressed {
                self.invalidate();
            }
            self.motion_suppressed = true;
            self.pose_history.clear();
        }
        self.last_nav = nav;
        let Some(p) = &s.pose else { return };
        let Some(ts) = p["ts"].as_f64() else { return };
        if self.last_pose_ts == Some(ts) {
            return;
        }
        self.last_pose_ts = Some(ts);
        let Ok(pos) = serde_json::from_value::<[f64; 3]>(p["position"].clone()) else {
            return;
        };
        let Ok(q) = serde_json::from_value::<[f64; 4]>(p["orientation"].clone()) else {
            return;
        };
        if active || authority_held || self.execution.is_some() || crate::now() - ts > 0.5 {
            self.pose_history.clear();
            return;
        }
        let factor = s
            .hello
            .as_ref()
            .map_or(1., |h| h.robot.odom_scale_correction_factor);
        if self.pose_history.back().is_some_and(|(t, p, r)| {
            let dt = ts - *t;
            dt <= 0.
                || distance(
                    [p[0] / factor, p[1] / factor, p[2]],
                    [pos[0] / factor, pos[1] / factor, pos[2]],
                ) / dt
                    > 0.04
                || quaternion_angle(*r, q) / dt > 5f64.to_radians()
        }) {
            self.pose_history.clear();
            self.motion_suppressed = true;
            self.sightings.clear();
        }
        if self.pose_history.front().is_some_and(|(_, p, r)| {
            distance(*p, pos) > 0.03 || quaternion_angle(*r, q) > 5f64.to_radians()
        }) {
            self.pose_history.clear();
        }
        self.pose_history.push_back((ts, pos, q));
        while self.pose_history.len() > 32 {
            self.pose_history.pop_front();
        }
        if self.pose_history.len() >= 4
            && self.pose_history.back().unwrap().0 - self.pose_history.front().unwrap().0 >= 0.6
        {
            self.motion_suppressed = false;
        }
    }
    pub(crate) fn admit_capture(&mut self, m: &Value) -> Result<(u64, u64)> {
        ensure!(self.alive, "Camera owner disconnected");
        ensure!(
            m["session_generation"].as_u64() == Some(self.generation)
                && m["reacquisition_generation"].as_u64() == Some(self.reacquisition_generation),
            "Capture generation retired"
        );
        ensure!(
            !self.motion_suppressed && self.last_heartbeat.elapsed() < Duration::from_secs(2),
            "Waiting for measured stationary robot"
        );
        let tracking = (
            m["tracking_generation"]
                .as_u64()
                .context("Tracking generation missing")?,
            m["camera_generation"]
                .as_u64()
                .context("Camera generation missing")?,
            m["calibration_generation"]
                .as_u64()
                .context("Calibration generation missing")?,
        );
        if self.observed_tracking.is_some_and(|old| old != tracking) {
            self.reacquisition_generation = self.reacquisition_generation.saturating_add(1);
            self.observed_tracking = Some(tracking);
            bail!("Tracking or camera reference changed; reacquire");
        }
        self.observed_tracking = Some(tracking);
        Ok((self.generation, self.reacquisition_generation))
    }
    pub(crate) fn qualify_observation(
        &mut self,
        value: &mut Value,
        stamp: (u64, u64),
    ) -> Result<()> {
        ensure!(self.capture_current(stamp), "Capture generation retired");
        if value["qualified"] != true {
            self.sightings.clear();
            return Ok(());
        }
        let matrix: [f64; 16] = serde_json::from_value(value["room_from_base"].clone())?;
        let now = Instant::now();
        if self.sightings.front().is_some_and(|(t, m)| {
            t.elapsed() > Duration::from_secs(1)
                || distance([m[3], m[7], m[11]], [matrix[3], matrix[7], matrix[11]]) > 0.03
                || matrix_angle(*m, matrix) > 5f64.to_radians()
        }) {
            self.sightings.clear();
        }
        self.sightings.push_back((now, matrix));
        while self.sightings.len() > 8 {
            self.sightings.pop_front();
        }
        let stable = self.sightings.len() >= 4
            && self
                .sightings
                .front()
                .is_some_and(|(t, _)| t.elapsed() >= Duration::from_millis(590));
        value["qualified"] = json!(stable);
        value["outline_eligible"] = json!(stable);
        if !stable {
            value["reason"] = json!("Waiting for stable stationary robot sightings");
        }
        Ok(())
    }
    pub(crate) fn capture_current(&self, stamp: (u64, u64)) -> bool {
        self.alive
            && !self.motion_suppressed
            && self.generation == stamp.0
            && self.reacquisition_generation == stamp.1
            && self.last_heartbeat.elapsed() < Duration::from_secs(2)
    }
}
pub struct Controller {
    service: Arc<Service>,
    client: Arc<Mutex<Client>>,
    state: Arc<Mutex<ControlState>>,
    ticket: String,
    tx: mpsc::Sender<Value>,
    pub rx: mpsc::Receiver<Value>,
    last_state: Value,
}
impl Controller {
    pub fn refresh(&mut self, scene: &ClientSession) -> Result<Option<Value>> {
        let binding = self.service.binding.lock().unwrap().clone();
        let backend = self.client.lock().unwrap().snapshot();
        let mut s = self.state.lock().unwrap();
        if !s.camera_attached && s.camera_claimed {
            s.camera_ticket = random_hex::<32>()?;
            s.camera_claimed = false;
        }
        if !backend.connected && !s.reconnecting {
            s.reconnecting = true;
            let owned = s.execution.is_some() || s.pending || s.candidate.is_some();
            if owned {
                s.mark_stopping(&backend);
            } else {
                s.invalidate();
            }
            let state = self.state.clone();
            let destination = self.client.clone();
            let service = self.service.clone();
            tokio::spawn(async move {
                if owned {
                    let dead = destination.lock().unwrap().clone();
                    let _ = service.stop_controller(&dead).await;
                }
                tokio::time::sleep(Duration::from_millis(500)).await;
                let result = Client::connect(
                    &service.config.ar_endpoint,
                    "Rerun XR Go2 reattached controller",
                )
                .await;
                let alive = state.lock().unwrap().alive;
                if let Ok(client) = result {
                    if alive {
                        if owned {
                            let _ = service.stop_controller(&client).await;
                        }
                        {
                            let mut s = state.lock().unwrap();
                            if let Some(execution) = s.execution.as_mut() {
                                execution.nav_sequence = 0;
                            }
                        }
                        let old = std::mem::replace(&mut *destination.lock().unwrap(), client);
                        let _ = old.shutdown().await;
                    } else {
                        let _ = client.shutdown().await;
                    }
                }
                state.lock().unwrap().reconnecting = false;
            });
        }
        if s.generation != binding.generation {
            let owned = s.execution.is_some() || s.pending || s.candidate.is_some();
            s.generation = binding.generation;
            s.execution = None;
            s.invalidate();
            let c = self.client.lock().unwrap().clone();
            let service = self.service.clone();
            tokio::spawn(async move {
                if owned {
                    let _ = service.stop_controller(&c).await;
                }
            });
        }
        if s.last_heartbeat.elapsed() > Duration::from_secs(2) {
            if s.candidate.is_some()
                || s.pending
                || s.execution.as_ref().is_some_and(|e| !e.stopping)
            {
                s.mark_stopping(&backend);
                let c = self.client.lock().unwrap().clone();
                let service = self.service.clone();
                tokio::spawn(async move {
                    let _ = service.stop_controller(&c).await;
                });
            }
            s.motion_suppressed = true;
            s.pose_history.clear();
            s.sightings.clear();
        } else {
            s.observe_backend(&backend);
        }
        if !binding.ready {
            s.motion_suppressed = true;
            s.pose_history.clear();
        }
        let mut offer = None;
        if binding.ready
            && s.visible
            && scene.visible
            && scene.follow_live
            && scene.store == binding.store
            && scene.timeline == self.service.config.timeline
            && binding.source.is_some()
        {
            let part = scene.scene_parts.values().into_iter().find(|p| {
                p["params"]["entity_path"] == self.service.config.costmap_path
                    && p["kind"] == "mesh"
                    && p["view_id"]
                        .as_u64()
                        .is_some_and(|v| scene.subscribed.contains(&(v as u32)))
            });
            if let Some(part) = part {
                let view = part["view_id"].as_u64().unwrap() as u32;
                if s.offers
                    .back()
                    .is_none_or(|o| o.time != scene.time || o.view != view)
                {
                    s.offer_serial = s
                        .offer_serial
                        .checked_add(1)
                        .context("Navigation offer ids exhausted")?;
                    let id = s.offer_serial;
                    s.offers.push_back(Offer {
                        id,
                        view,
                        time: scene.time,
                        at: Instant::now(),
                        origin: part["params"]["view_origin"]
                            .as_str()
                            .unwrap_or("/")
                            .to_owned(),
                        view_from_root: part["params"]
                            .get("view_from_root")
                            .map(|v| serde_json::from_value(v.clone()))
                            .transpose()?
                            .unwrap_or(IDENTITY),
                        quad: self
                            .service
                            .hub
                            .lock()
                            .map_err(|_| anyhow::anyhow!("Source lock poisoned"))?
                            .go2_source_at(
                                scene.store.as_deref().unwrap(),
                                &self.service.config.timeline,
                                &self.service.config.pose_path,
                                &self.service.config.lidar_path,
                                &self.service.config.costmap_path,
                                scene.time,
                            )?
                            .costmap_quad,
                    });
                }
                while s.offers.len() > 64
                    || s.offers
                        .front()
                        .is_some_and(|o| o.at.elapsed() > Duration::from_secs(3))
                {
                    s.offers.pop_front();
                }
                offer = s.offers.back().cloned();
            }
        }
        let ready = binding.ready
            && backend.connected
            && backend
                .hello
                .as_ref()
                .is_some_and(|h| h.odom_reference_id == binding.reference);
        let effective_goal = s
            .execution
            .as_ref()
            .filter(|e| !e.stopping)
            .and_then(|execution| {
                let pose = backend
                    .confirmed_goal
                    .as_ref()
                    .and_then(|g| g["pose"].as_array())?;
                if pose.len() != 4 {
                    return None;
                }
                let p = [pose[0].as_f64()?, pose[1].as_f64()?, pose[2].as_f64()?];
                let yaw = pose[3].as_f64()?;
                let factor = backend.hello.as_ref()?.robot.odom_scale_correction_factor;
                Some((
                    transform(
                        execution.view_from_root,
                        self.service.config.unmap(p, factor),
                    ),
                    yaw - self.service.config.ar_from_native[4]
                        .atan2(self.service.config.ar_from_native[0])
                        + execution.view_from_root[1].atan2(execution.view_from_root[0]),
                ))
            });
        let readiness_reason = if ready {
            None
        } else if !binding.ready {
            Some(binding.reason.clone())
        } else if !backend.connected {
            Some(
                backend
                    .error
                    .clone()
                    .unwrap_or_else(|| "Robot controller reconnecting".into()),
            )
        } else {
            Some("Waiting for the controller's current odometry reference".into())
        };
        let detector_status = self.service.detector_status();
        let state = json!({"type":"go2_state","source_generation":s.generation,"ready":ready,"reason":readiness_reason,"store_id":binding.store,"timeline":self.service.config.timeline,"costmap_path":self.service.config.costmap_path,"offer_id":offer.as_ref().map(|o|o.id),"offer_sample_time":offer.as_ref().map(|o|o.time),"offer_view_id":offer.as_ref().map(|o|o.view),"offer_space_origin":offer.as_ref().map(|o|&o.origin),"offer_view_from_root":offer.as_ref().map(|o|o.view_from_root),"odom_reference_id":binding.reference,"backend":backend,"camera_ticket":s.camera_ticket,"camera_path":"/go2-camera","reacquisition_generation":s.reacquisition_generation,"outline_eligible":ready && !s.motion_suppressed && detector_status["available"]==true,"detector_status":detector_status,"motion_phase":if s.execution.as_ref().is_some_and(|e|e.stopping){"stopping"}else if s.execution.is_some(){"executing"}else if s.motion_suppressed{"reacquiring"}else{"stationary"},"workspace_visible":s.visible,"candidate_id":s.candidate.as_ref().map(|c|&c.id),"candidate_position":s.candidate.as_ref().map(|c|c.position),"candidate_yaw":s.candidate.as_ref().map(|c|c.yaw),"effective_goal_position":effective_goal.map(|g|g.0),"effective_goal_yaw":effective_goal.map(|g|g.1)});
        drop(s);
        if state != self.last_state {
            self.last_state = state.clone();
            Ok(Some(state))
        } else {
            Ok(None)
        }
    }
    pub fn reset_source(&mut self) {
        let snapshot = self.client.lock().unwrap().snapshot();
        self.state.lock().unwrap().mark_stopping(&snapshot);
        let client = self.client.lock().unwrap().clone();
        let service = self.service.clone();
        tokio::spawn(async move {
            let _ = client.cancel().await;
            let _ = service.stop_controller(&client).await;
        });
    }
    pub fn request(&mut self, scene: &ClientSession, r: Request) -> Result<()> {
        let binding = self.service.binding.lock().unwrap().clone();
        let backend = self.client.lock().unwrap().snapshot();
        let client = self.client.lock().unwrap().clone();
        let state = self.state.clone();
        let tx = self.tx.clone();
        let mut s = state.lock().unwrap();
        ensure!(r.request_id > s.last_id, "Go2 request_id must increase");
        s.last_id = r.request_id;
        s.last_heartbeat = Instant::now();
        let priority = matches!(
            r.action.as_str(),
            "stop" | "cancel" | "workspace" | "heartbeat"
        );
        ensure!(priority || !s.pending, "Previous Go2 operation pending");
        let generation = s.generation;
        let mut id = None;
        let mut ar_pose = None;
        let mut candidate_position = None;
        let mut yaw = 0.;
        let mut candidate_view_from_root = IDENTITY;
        match r.action.as_str() {
            "heartbeat" => {}
            "workspace" => {
                s.visible = r.visible.context("Workspace visibility missing")?;
                if !s.visible {
                    s.mark_stopping(&backend);
                }
            }
            "stop" => {
                s.mark_stopping(&backend);
            }
            "cancel" => {
                s.intent = s.intent.saturating_add(1);
                s.candidate = None;
            }
            "candidate" => {
                ensure!(
                    binding.ready
                        && s.visible
                        && scene.visible
                        && scene.follow_live
                        && scene.store == binding.store
                        && scene.timeline == self.service.config.timeline,
                    "Navigation source/workspace not ready"
                );
                ensure!(
                    r.source_generation == Some(generation),
                    "Navigation source generation changed"
                );
                ensure!(
                    r.entity_path.as_deref() == Some(self.service.config.costmap_path.as_str()),
                    "Navigation costmap source differs from binding"
                );
                let offer = s
                    .offers
                    .iter()
                    .find(|o| {
                        Some(o.id) == r.offer_id
                            && Some(o.view) == r.view_id
                            && Some(o.time) == r.sample_time
                            && o.at.elapsed() <= Duration::from_secs(3)
                    })
                    .context("Navigation presentation offer expired")?;
                ensure!(
                    r.space_origin.as_deref() == Some(offer.origin.as_str()),
                    "Navigation view origin differs from presentation offer"
                );
                candidate_view_from_root = offer.view_from_root;
                let position = r.position.context("Destination missing")?;
                ensure!(
                    position.iter().all(|n| n.is_finite()),
                    "Destination must be finite"
                );
                let root_position = transform(invert_affine(offer.view_from_root)?, position);
                validate_quad(offer.quad, root_position)?;
                yaw = r.yaw.unwrap_or(0.);
                ensure!(yaw.is_finite(), "Heading must be finite");
                let h = backend
                    .hello
                    .as_ref()
                    .context("ARModule handshake incomplete")?;
                let p = self
                    .service
                    .config
                    .map(root_position, h.robot.odom_scale_correction_factor);
                let matrix = &self.service.config.ar_from_native;
                let ar_yaw = yaw - candidate_view_from_root[1].atan2(candidate_view_from_root[0])
                    + matrix[4].atan2(matrix[0]);
                ar_pose = Some([p[0], p[1], p[2], ar_yaw]);
                id = Some(random_hex::<16>()?);
                candidate_position = Some(position);
                s.candidate = None;
                s.pending = true;
            }
            "confirm" => {
                ensure!(
                    binding.ready
                        && s.visible
                        && scene.visible
                        && scene.follow_live
                        && scene.store == binding.store
                        && scene.timeline == self.service.config.timeline
                        && r.source_generation == Some(generation),
                    "Navigation source/workspace no longer ready"
                );
                let candidate = s
                    .candidate
                    .take()
                    .context("Candidate absent or already consumed")?;
                ensure!(
                    r.candidate_id.as_deref() == Some(&candidate.id)
                        && candidate.at.elapsed() <= Duration::from_secs(10),
                    "Candidate expired or differs"
                );
                id = Some(candidate.id);
                s.invalidate();
                s.execution = Some(Execution {
                    baseline: backend.last_confirmation.clone().unwrap_or(Value::Null),
                    revision: None,
                    nav_sequence: backend.nav_sequence,
                    stopping: false,
                    seen_active: false,
                    view_from_root: candidate.view_from_root,
                });
                s.pending = true;
            }
            _ => bail!("Unknown Go2 action"),
        }
        let visible = s.visible;
        let intent = s.intent;
        drop(s);
        let source = self.ticket.clone();
        let config = self.service.config.clone();
        let service = self.service.clone();
        let admitted = Instant::now();
        tokio::spawn(async move {
            let result = async {
                ensure!(
                    {
                        let s = state.lock().unwrap();
                        s.alive
                            && s.generation == generation
                            && s.intent == intent
                            && s.last_heartbeat.elapsed() < Duration::from_secs(2)
                    },
                    "Go2 session invalidated before delivery"
                );
                match r.action.as_str() {
                    "candidate" => {
                        client
                            .candidate(
                                id.as_deref().unwrap(),
                                &source,
                                ar_pose.unwrap(),
                                generation,
                                Duration::from_secs(10),
                            )
                            .await
                    }
                    "confirm" => client.confirm(id.as_deref().unwrap(), generation).await,
                    "cancel" => client.cancel().await,
                    "stop" => service.stop_controller(&client).await,
                    "workspace" if !visible => {
                        let _ = client.cancel().await;
                        service.stop_controller(&client).await
                    }
                    _ => Ok(()),
                }
            }
            .await;
            if r.action == "candidate" && result.is_ok() {
                let snapshot = client.snapshot();
                if let (Some(interaction), Some(hello)) = (snapshot.interaction, snapshot.hello)
                    && let (Ok(position), Ok(q)) = (
                        serde_json::from_value::<[f64; 3]>(
                            interaction["target"]["position"].clone(),
                        ),
                        serde_json::from_value::<[f64; 4]>(
                            interaction["target"]["orientation"].clone(),
                        ),
                    )
                {
                    candidate_position = Some(transform(
                        candidate_view_from_root,
                        config.unmap(position, hello.robot.odom_scale_correction_factor),
                    ));
                    yaw = (2. * (q[3] * q[2] + q[0] * q[1]))
                        .atan2(1. - 2. * (q[1] * q[1] + q[2] * q[2]))
                        - config.ar_from_native[4].atan2(config.ar_from_native[0])
                        + candidate_view_from_root[1].atan2(candidate_view_from_root[0]);
                }
            }
            let mut stale = false;
            {
                let mut s = state.lock().unwrap();
                if !priority {
                    s.pending = false;
                }
                if r.action == "confirm" && result.is_err() && s.intent == intent {
                    s.execution = None;
                    s.invalidate();
                }
                if r.action == "candidate" && result.is_ok() {
                    if s.alive && s.generation == generation && s.intent == intent && s.visible {
                        s.candidate = Some(Candidate {
                            id: id.clone().unwrap(),
                            at: admitted,
                            position: candidate_position.unwrap(),
                            yaw,
                            view_from_root: candidate_view_from_root,
                        });
                    } else {
                        stale = true;
                    }
                }
            }
            if stale {
                let _ = client.cancel().await;
            }
            let frame = json!({"type":"go2_result","request_id":r.request_id,"ok":result.is_ok() && !stale,"reason":if stale{Some("Candidate invalidated".to_owned())}else{result.err().map(|e|e.to_string())},"candidate_id":id,"candidate_position":candidate_position,"candidate_yaw":yaw,"expires_in_ms":10000u128.saturating_sub(admitted.elapsed().as_millis())});
            let _ = tx.send(frame).await;
        });
        Ok(())
    }
}
impl Drop for Controller {
    fn drop(&mut self) {
        {
            let mut s = self.state.lock().unwrap();
            s.alive = false;
            s.invalidate();
        }
        let moving = self.state.lock().unwrap().execution.is_some();
        let client = self.client.lock().unwrap().clone();
        let service = self.service.clone();
        tokio::spawn(async move {
            if moving {
                let _ = service.stop_controller(&client).await;
            } else {
                let _ = client.cancel().await;
            }
            let _ = client.shutdown().await;
        });
    }
}
const IDENTITY: [f64; 12] = [1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.];
fn transform(m: [f64; 12], p: [f64; 3]) -> [f64; 3] {
    std::array::from_fn(|r| m[r] * p[0] + m[3 + r] * p[1] + m[6 + r] * p[2] + m[9 + r])
}
fn invert_affine(m: [f64; 12]) -> Result<[f64; 12]> {
    ensure!(
        m.iter().all(|v| v.is_finite()),
        "Invalid presented view transform"
    );
    let a = m[0];
    let b = m[3];
    let c = m[6];
    let d = m[1];
    let e = m[4];
    let f = m[7];
    let g = m[2];
    let h = m[5];
    let i = m[8];
    let det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
    ensure!(det.abs() > 1e-12, "Singular presented view transform");
    let mut n = [
        (e * i - f * h) / det,
        (f * g - d * i) / det,
        (d * h - e * g) / det,
        (c * h - b * i) / det,
        (a * i - c * g) / det,
        (b * g - a * h) / det,
        (b * f - c * e) / det,
        (c * d - a * f) / det,
        (a * e - b * d) / det,
        0.,
        0.,
        0.,
    ];
    let t = transform(n, [-m[9], -m[10], -m[11]]);
    n[9..].copy_from_slice(&t);
    Ok(n)
}
fn distance(a: [f64; 3], b: [f64; 3]) -> f64 {
    a.into_iter()
        .zip(b)
        .map(|(x, y)| (x - y).powi(2))
        .sum::<f64>()
        .sqrt()
}
fn matrix_angle(a: [f64; 16], b: [f64; 16]) -> f64 {
    let trace = (0..3)
        .flat_map(|r| (0..3).map(move |c| a[r * 4 + c] * b[r * 4 + c]))
        .sum::<f64>();
    ((trace - 1.) / 2.).clamp(-1., 1.).acos()
}
fn quaternion_angle(a: [f64; 4], b: [f64; 4]) -> f64 {
    let d = a
        .into_iter()
        .zip(b)
        .map(|(x, y)| x * y)
        .sum::<f64>()
        .abs()
        .min(1.);
    2. * d.acos()
}
fn validate_quad(q: [[f64; 3]; 4], p: [f64; 3]) -> Result<()> {
    let sub = |a: [f64; 3], b: [f64; 3]| std::array::from_fn::<_, 3, _>(|i| a[i] - b[i]);
    let dot = |a: [f64; 3], b: [f64; 3]| a.into_iter().zip(b).map(|(x, y)| x * y).sum::<f64>();
    let u = sub(q[1], q[0]);
    let v = sub(q[3], q[0]);
    let w = sub(p, q[0]);
    let uu = dot(u, u);
    let vv = dot(v, v);
    let uv = dot(u, v);
    let d = uu * vv - uv * uv;
    ensure!(d.is_finite() && d > 1e-12, "Costmap quad is degenerate");
    let a = (dot(w, u) * vv - dot(w, v) * uv) / d;
    let b = (dot(w, v) * uu - dot(w, u) * uv) / d;
    ensure!(
        (-1e-5..=1.00001).contains(&a) && (-1e-5..=1.00001).contains(&b),
        "Destination outside costmap"
    );
    let projected = std::array::from_fn(|i| q[0][i] + a * u[i] + b * v[i]);
    ensure!(
        distance(projected, p) <= 0.01,
        "Destination off costmap plane"
    );
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn costmap_bounds_and_plane_are_validated() {
        let q = [[0., 0., 0.], [2., 0., 0.], [2., 3., 0.], [0., 3., 0.]];
        assert!(validate_quad(q, [1., 2., 0.]).is_ok());
        assert!(validate_quad(q, [1., 2., 0.1]).is_err());
        assert!(validate_quad(q, [3., 2., 0.]).is_err());
        assert!(validate_quad([[0.; 3]; 4], [0.; 3]).is_err());
    }
    #[test]
    fn source_clock_cannot_be_backlog_or_future() {
        assert!(fresh(100., 99_500_000_000, 0.75, "test").is_ok());
        assert!(fresh(100., 90_000_000_000, 0.75, "test").is_err());
        assert!(fresh(100., 101_000_000_000, 0.75, "test").is_err());
    }
    fn snapshot(ts: f64, x: f64) -> Snapshot {
        Snapshot {
            connected: true,
            interaction: Some(json!({"revision":1,"authority":null,"active_goal":null})),
            nav: Some(json!({"state":"idle"})),
            pose: Some(json!({"ts":ts,"position":[x,0.,0.],"orientation":[0.,0.,0.,1.]})),
            ..Default::default()
        }
    }
    #[test]
    fn stationary_gate_requires_duration_and_rejects_native_motion() {
        let mut state = ControlState::new(1, "test".into());
        let now = crate::now();
        for i in 0..6 {
            state.observe_backend(&snapshot(now - 0.4 + i as f64 * 0.13, 0.));
        }
        assert!(!state.motion_suppressed);
        state.observe_backend(&snapshot(now + 0.38, 0.02));
        assert!(state.motion_suppressed);
        assert_eq!(state.pose_history.len(), 1);
    }
    #[test]
    fn cached_terminal_and_stop_delivery_never_restore_outline() {
        let mut state = ControlState::new(1, "test".into());
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: None,
            nav_sequence: 0,
            stopping: false,
            seen_active: false,
            view_from_root: IDENTITY,
        });
        let mut frame = snapshot(crate::now(), 0.);
        frame.nav = Some(json!({"state":"resolved","outcome":"succeeded"}));
        state.observe_backend(&frame);
        assert!(state.execution.is_some());
        assert!(state.motion_suppressed);
        frame.last_confirmation = Some(
            json!({"request_id":"confirm-new","epoch":"epoch","revision":8,"status":"accepted"}),
        );
        frame.interaction = Some(
            json!({"epoch":"epoch","revision":8,"authority":null,"active_goal":{"pose":[1.,0.,0.,0.]}}),
        );
        frame.confirmed_goal = Some(json!({"pose":[1.,0.,0.,0.]}));
        frame.confirmed_goal_revision = 8;
        frame.last_active_goal_revision = 8;
        frame.nav = Some(json!({"state":"following_path"}));
        frame.nav_sequence = 1;
        state.observe_backend(&frame);
        assert!(state.execution.as_ref().unwrap().seen_active);
        frame.interaction =
            Some(json!({"epoch":"epoch","revision":9,"authority":null,"active_goal":null}));
        frame.nav = Some(json!({"state":"resolved","outcome":"succeeded"}));
        frame.nav_sequence = 2;
        state.observe_backend(&frame);
        assert!(state.execution.is_none());
        assert!(state.motion_suppressed);
        assert!(state.pose_history.len() <= 1);
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: Some(9),
            nav_sequence: 2,
            stopping: true,
            seen_active: true,
            view_from_root: IDENTITY,
        });
        state.observe_backend(&frame);
        assert!(
            state.execution.is_some(),
            "Old stopped snapshot is not a Stop outcome"
        );
    }
    #[test]
    fn tracking_changes_and_retired_capture_cannot_restore_a_sighting() {
        let mut state = ControlState::new(4, "test".into());
        state.motion_suppressed = false;
        let mut meta = json!({"session_generation":4,"reacquisition_generation":1,"tracking_generation":1,"camera_generation":1,"calibration_generation":1});
        let stamp = state.admit_capture(&meta).unwrap();
        assert!(state.capture_current(stamp));
        meta["tracking_generation"] = json!(2);
        assert!(state.admit_capture(&meta).is_err());
        assert!(!state.capture_current(stamp));
        meta["reacquisition_generation"] = json!(2);
        assert!(state.admit_capture(&meta).is_ok());
        state.invalidate();
        assert!(!state.capture_current((4, 2)));
    }
    #[test]
    fn single_visual_measurement_is_not_qualified_and_miss_clears_history() {
        let mut state = ControlState::new(1, "test".into());
        state.motion_suppressed = false;
        let matrix = [
            1., 0., 0., 1., 0., 1., 0., 2., 0., 0., 1., 3., 0., 0., 0., 1.,
        ];
        let mut result = json!({"qualified":true,"room_from_base":matrix});
        state.qualify_observation(&mut result, (1, 1)).unwrap();
        assert_eq!(result["qualified"], false);
        state.sightings.clear();
        for ms in [650, 450, 250] {
            state
                .sightings
                .push_back((Instant::now() - Duration::from_millis(ms), matrix));
        }
        result["qualified"] = json!(true);
        state.qualify_observation(&mut result, (1, 1)).unwrap();
        assert_eq!(result["qualified"], true);
        state
            .qualify_observation(&mut json!({"qualified":false}), (1, 1))
            .unwrap();
        assert!(state.sightings.is_empty());
    }
    #[test]
    fn rejected_confirmation_and_foreign_success_cannot_finish_own_goal() {
        let mut state = ControlState::new(1, "test".into());
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: None,
            nav_sequence: 0,
            stopping: false,
            seen_active: false,
            view_from_root: IDENTITY,
        });
        let mut frame = snapshot(crate::now(), 0.);
        frame.last_confirmation = Some(json!({"status":"rejected","epoch":"epoch","revision":8}));
        state.observe_backend(&frame);
        assert!(state.execution.is_none());
        assert!(state.motion_suppressed);
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: None,
            nav_sequence: 0,
            stopping: false,
            seen_active: false,
            view_from_root: IDENTITY,
        });
        frame.last_confirmation = Some(json!({"status":"accepted","epoch":"epoch","revision":8}));
        frame.confirmed_goal = Some(json!({"pose":[1.,0.,0.,0.]}));
        frame.confirmed_goal_revision = 8;
        frame.last_active_goal_revision = 10;
        frame.confirmed_target_superseded = true;
        frame.interaction =
            Some(json!({"epoch":"epoch","revision":11,"authority":null,"active_goal":null}));
        frame.nav = Some(json!({"state":"resolved","outcome":"succeeded"}));
        frame.nav_sequence = 5;
        state.observe_backend(&frame);
        assert!(state.execution.is_none());
        assert!(state.motion_suppressed);
    }
    #[test]
    fn coalesced_fast_success_uses_immutable_confirmed_goal() {
        let mut state = ControlState::new(1, "test".into());
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: None,
            nav_sequence: 0,
            stopping: false,
            seen_active: false,
            view_from_root: IDENTITY,
        });
        let frame = Snapshot {
            last_confirmation: Some(json!({"status":"accepted","epoch":"epoch","revision":8})),
            confirmed_goal: Some(json!({"pose":[1.,0.,0.,0.]})),
            confirmed_goal_revision: 8,
            last_active_goal_revision: 8,
            interaction: Some(
                json!({"epoch":"epoch","revision":9,"authority":null,"active_goal":null}),
            ),
            nav: Some(json!({"state":"resolved","outcome":"succeeded"})),
            nav_sequence: 2,
            ..Default::default()
        };
        state.observe_backend(&frame);
        assert!(state.execution.is_none());
        assert!(state.motion_suppressed);
        assert_eq!(state.reacquisition_generation, 2);
    }
    #[test]
    fn presented_view_affine_round_trip_is_exact() {
        let m = [0., 1., 0., -1., 0., 0., 0., 0., 1., 3., 4., 5.];
        let p = [1., 2., 3.];
        let q = transform(m, p);
        assert_eq!(transform(invert_affine(m).unwrap(), q), p);
        assert!(invert_affine([0.; 12]).is_err());
    }
    #[test]
    fn own_route_updates_do_not_look_like_foreign_takeover() {
        let mut state = ControlState::new(1, "test".into());
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: None,
            nav_sequence: 0,
            stopping: false,
            seen_active: false,
            view_from_root: IDENTITY,
        });
        let frame = Snapshot {
            last_confirmation: Some(json!({"status":"accepted","epoch":"epoch","revision":8})),
            confirmed_goal: Some(json!({"pose":[1.,0.,0.,0.]})),
            confirmed_goal_revision: 8,
            last_active_goal_revision: 10,
            confirmed_target_superseded: false,
            interaction: Some(
                json!({"epoch":"epoch","revision":11,"authority":null,"active_goal":null}),
            ),
            nav: Some(json!({"state":"resolved","outcome":"succeeded"})),
            nav_sequence: 3,
            ..Default::default()
        };
        state.observe_backend(&frame);
        assert!(state.execution.is_none());
        assert_eq!(state.reacquisition_generation, 2);
    }
    #[test]
    fn detector_failure_retires_camera_without_cancelling_robot_intent() {
        let mut state = ControlState::new(4, "test".into());
        state.motion_suppressed = false;
        state.candidate = Some(Candidate {
            id: "frozen-draft".into(),
            at: Instant::now(),
            position: [1., 2., 0.],
            yaw: 0.,
            view_from_root: IDENTITY,
        });
        let intent = state.intent;
        let reacquisition = state.reacquisition_generation;
        state.observed_tracking = Some((1, 1, 1));
        state.retire_detector();
        assert_eq!(state.intent, intent);
        assert_eq!(state.candidate.as_ref().unwrap().id, "frozen-draft");
        assert!(!state.motion_suppressed);
        assert_eq!(state.reacquisition_generation, reacquisition + 1);
        assert!(state.sightings.is_empty() && state.observed_tracking.is_none());
    }
    #[test]
    fn own_stationary_planning_lease_retains_draft_but_foreign_held_lease_retires_it() {
        let mut state = ControlState::new(4, "test".into());
        state.motion_suppressed = false;
        state.candidate = Some(Candidate {
            id: "draft".into(),
            at: Instant::now(),
            position: [1., 2., 0.],
            yaw: 0.,
            view_from_root: IDENTITY,
        });
        let mut frame = snapshot(crate::now(), 0.);
        frame.hello=Some(serde_json::from_value(json!({"protocol_version":2,"client_id":"own","odom_reference_id":"odom","bulk_epoch":"bulk","robot":{"display_name":"Go2","body_bounds_m":[0.7,0.5,0.55],"footprint_m":[0.7,0.5],"base_height_m":0.33,"odom_scale_correction_factor":1.25},"capabilities":{},"localization":{}})).unwrap());
        frame.interaction = Some(
            json!({"revision":1,"authority":{"held":true,"client_id":"own"},"active_goal":null}),
        );
        state.observe_backend(&frame);
        assert!(state.candidate.is_some());
        frame.interaction = Some(
            json!({"revision":2,"authority":{"held":false,"client_id":"own"},"active_goal":null}),
        );
        state.observe_backend(&frame);
        assert!(state.candidate.is_some());
        frame.interaction = Some(
            json!({"revision":3,"authority":{"held":true,"client_id":"other"},"active_goal":null}),
        );
        state.observe_backend(&frame);
        assert!(state.candidate.is_none());
        assert!(state.motion_suppressed);
    }
}
