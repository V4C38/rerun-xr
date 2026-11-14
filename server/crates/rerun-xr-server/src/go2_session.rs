//! Showcase controls live outside scene clones. Every main XR session owns one AR identity.
use crate::{ClientSession, go2_config::Config, go2_detector::DetectorWorker};
use anyhow::{Context, Result, bail, ensure};
use rerun_xr_adapters::ar_module::{Client, Snapshot};
use rerun_xr_connectivity::credentials::random_hex;
use rerun_xr_ingest::{StoreHub, go2_source::Go2Source, live::owner::LiveSourceHandle};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::{BTreeSet, VecDeque},
    sync::{
        Arc, Mutex, Weak,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};
use tokio::sync::{mpsc, watch};
use tokio_util::sync::CancellationToken;

#[derive(Clone, Copy, Debug, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
pub enum StopScope {
    Owned,
    Global,
}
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
    #[serde(default)]
    pub stop_scope: Option<StopScope>,
    #[serde(default)]
    pub epoch: Option<String>,
    #[serde(default)]
    pub stop_id: Option<String>,
}
#[derive(Clone, Debug, PartialEq, Eq)]
struct PoseAgreementKey {
    store: String,
    reference: String,
    proxy_reconnects: u64,
    backend_generation: u64,
    interaction_epoch: String,
    xy_correction_bits: u64,
}
#[derive(Clone, Copy, Debug)]
struct PoseSample {
    time: f64,
    position: [f64; 3],
    yaw: f64,
}
#[derive(Clone, Default)]
struct PoseAgreement {
    key: Option<PoseAgreementKey>,
    ar: VecDeque<PoseSample>,
    native: VecDeque<PoseSample>,
}
impl PoseAgreement {
    fn observe(
        &mut self,
        now: f64,
        key: PoseAgreementKey,
        ar: PoseSample,
        native: PoseSample,
    ) -> Result<()> {
        if self.key.as_ref() != Some(&key) {
            *self = Self {
                key: Some(key),
                ..Default::default()
            };
        }
        ensure!(
            [ar, native]
                .iter()
                .all(|sample| sample.time.is_finite() && (now - sample.time).abs() <= 0.5),
            "Pose agreement requires fresh samples"
        );
        for (history, sample) in [(&mut self.ar, ar), (&mut self.native, native)] {
            history.retain(|old| (now - old.time).abs() <= 0.5);
            // The actual AR measurement/Rerun row timestamp identifies a sample.
            // Polling an unchanged sample must never refresh its agreement age.
            if !history.iter().any(|old| old.time == sample.time) {
                history.push_back(sample);
            }
            while history.len() > 16 {
                history.pop_front();
            }
        }
        let position_matches = |a: &PoseSample, b: &PoseSample| {
            (a.time - b.time).abs() <= 0.5 && distance(a.position, b.position) <= 0.15
        };
        let matches = |a: &PoseSample, b: &PoseSample| {
            position_matches(a, b)
                && (a.yaw - b.yaw).sin().atan2((a.yaw - b.yaw).cos()).abs() <= 10f64.to_radians()
        };
        // At least one end of the join must be a latest observation. An old-old
        // match cannot grandfather two unrelated new poses into a ready binding.
        ensure!(
            self.native.iter().any(|old| position_matches(&ar, old))
                || self.ar.iter().any(|old| position_matches(old, &native)),
            "ARModule/Rerun pose mismatch; check configured same-stack/frame binding"
        );
        ensure!(
            self.native.iter().any(|old| matches(&ar, old))
                || self.ar.iter().any(|old| matches(old, &native)),
            "ARModule/Rerun heading mismatch"
        );
        Ok(())
    }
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
    pose_agreement: PoseAgreement,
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
            pose_agreement: PoseAgreement::default(),
        }
    }
}
type PoseBindingProbe = (String, Go2Source, PoseAgreementKey, PoseSample, PoseSample);
impl Binding {
    fn apply_pose_probe(&mut self, now: f64, result: Result<PoseBindingProbe>) {
        let result = result.and_then(|(store, source, key, ar, native)| {
            self.pose_agreement.observe(now, key, ar, native)?;
            Ok((store, source))
        });
        match result {
            Ok((store, source)) => {
                if self.store.as_ref().is_some_and(|old| old != &store) {
                    self.generation = self.generation.saturating_add(1);
                    self.pose_seen = None;
                    self.lidar_seen = None;
                    self.pose_advances = 0;
                    self.lidar_advances = 0;
                }
                if self.pose_seen.is_none_or(|old| source.pose_time > old) {
                    self.pose_advances = self.pose_advances.saturating_add(1);
                    self.pose_seen = Some(source.pose_time);
                }
                if self.lidar_seen.is_none_or(|old| source.lidar_time > old) {
                    self.lidar_advances = self.lidar_advances.saturating_add(1);
                    self.lidar_seen = Some(source.lidar_time);
                }
                self.store = Some(store);
                self.source = Some(source);
                self.ready = self.pose_advances >= 2 && self.lidar_advances >= 2;
                self.reason = if self.ready {
                    String::new()
                } else {
                    "Waiting for continuing odometry and LiDAR samples".into()
                };
            }
            Err(error) => {
                if self.ready {
                    self.generation = self.generation.saturating_add(1);
                }
                self.ready = false;
                self.reason = error.to_string();
                self.source = None;
                self.pose_advances = 0;
                self.lidar_advances = 0;
                self.pose_seen = None;
                self.lidar_seen = None;
            }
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
    fallback_stops: tokio::sync::Mutex<BTreeSet<(u64, u64)>>,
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
            fallback_stops: tokio::sync::Mutex::new(BTreeSet::new()),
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
        let now = crate::now();
        let result = (|| -> Result<PoseBindingProbe> {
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
            let q: [f64; 4] = serde_json::from_value(pose["orientation"].clone())?;
            let yaw =
                (2. * (q[3] * q[2] + q[0] * q[1])).atan2(1. - 2. * (q[1] * q[1] + q[2] * q[2]));
            let m = &source.root_from_base;
            let expected_yaw = m[4].atan2(m[0])
                + self.config.ar_from_native[4].atan2(self.config.ar_from_native[0]);
            let key = PoseAgreementKey {
                store: store.clone(),
                reference: reference.clone(),
                proxy_reconnects: status.reconnects,
                backend_generation: snapshot.generation,
                interaction_epoch: snapshot
                    .interaction
                    .as_ref()
                    .and_then(|s| s["epoch"].as_str())
                    .unwrap_or_default()
                    .to_owned(),
                xy_correction_bits: hello.robot.odom_scale_correction_factor.to_bits(),
            };
            let native_sample = PoseSample {
                time: source.pose_time as f64 * 1e-9,
                position: expected,
                yaw: expected_yaw,
            };
            Ok((
                store,
                source,
                key,
                PoseSample {
                    time: ts,
                    position: ar,
                    yaw,
                },
                native_sample,
            ))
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
        binding.apply_pose_probe(now, result);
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
    async fn fallback_owned_via(&self, proof: &Snapshot, channel: &Client) -> Result<()> {
        let mut sent = self.fallback_stops.lock().await;
        let key = (proof.generation, proof.motion_sequence);
        if sent.contains(&key) {
            return Ok(());
        }
        let current = channel.refresh_snapshot().await?;
        ensure!(
            fallback_owned_channel(proof, &current),
            "No current own-motion proof for fallback retirement"
        );
        channel.stop().await?;
        sent.insert(key);
        while sent.len() > 256 {
            sent.pop_first();
        }
        Ok(())
    }
    async fn retire_controller_owned(&self, client: &Client) -> Result<()> {
        match client.retire_owned().await {
            Ok(()) => Ok(()),
            Err(error) => {
                let proof = client.snapshot();
                if !teardown_needs_fallback(&proof) {
                    return Err(error);
                }
                let monitor = self.monitor.lock().unwrap().clone();
                self.fallback_owned_via(&proof, &monitor)
                    .await
                    .with_context(|| format!("Owned retirement failed: {error:#}"))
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
    watchdog_retired: bool,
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
    last_safety_stop: Option<String>,
    resume_fence: Option<Arc<AtomicBool>>,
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
            watchdog_retired: false,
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
            last_safety_stop: None,
            resume_fence: None,
            execution: None,
            sightings: VecDeque::new(),
            camera_ticket: ticket,
            camera_attached: false,
            camera_claimed: false,
            observed_tracking: None,
        }
    }
    fn invalidate(&mut self) {
        if let Some(fence) = self.resume_fence.take() {
            fence.store(false, Ordering::Release);
        }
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
    fn retire_nonexplicit(&mut self, snapshot: &Snapshot) {
        self.invalidate();
        self.execution = if teardown_needs_fallback(snapshot) {
            Some(Execution {
                baseline: Value::Null,
                revision: snapshot
                    .interaction
                    .as_ref()
                    .and_then(|i| i["revision"].as_u64()),
                nav_sequence: snapshot.nav_sequence,
                stopping: true,
                seen_active: true,
                view_from_root: IDENTITY,
            })
        } else {
            None
        };
    }
    fn observe_backend(&mut self, s: &Snapshot) {
        let nav = s.nav.clone().unwrap_or(Value::Null);
        let interaction = s.interaction.clone().unwrap_or(Value::Null);
        let active = nav["state"] == "following_path" || !interaction["active_goal"].is_null();
        let safety = s.safety.as_ref().filter(|safety| safety.stopped);
        let safety_uncertain = safety.is_some_and(|safety| !safety.can_resume);
        if let Some(safety) = safety {
            if self.last_safety_stop != safety.stop_id {
                self.last_safety_stop = safety.stop_id.clone();
                self.invalidate();
            }
            if safety.can_resume && !active {
                // Canonical native-stop recovery is complete. The latch remains;
                // new stationary odometry and camera captures still have to qualify.
                self.execution = None;
            }
        } else {
            if self.last_safety_stop.is_some() && s.safety.is_some() && !active {
                self.execution = None;
            }
            self.last_safety_stop = None;
        }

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
        if active || authority_held || self.execution.is_some() || safety_uncertain {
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
        if active
            || authority_held
            || self.execution.is_some()
            || safety_uncertain
            || crate::now() - ts > 0.5
        {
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
        self.qualify_observation_at(value, stamp, Instant::now())
    }
    fn qualify_observation_at(
        &mut self,
        value: &mut Value,
        stamp: (u64, u64),
        now: Instant,
    ) -> Result<()> {
        ensure!(self.capture_current(stamp), "Capture generation retired");
        if value["qualified"] != true {
            self.sightings.clear();
            return Ok(());
        }
        let matrix: [f64; 16] = serde_json::from_value(value["room_from_base"].clone())?;
        while self
            .sightings
            .front()
            .is_some_and(|(t, _)| now.duration_since(*t) > Duration::from_secs(1))
        {
            self.sightings.pop_front();
        }
        if self.sightings.front().is_some_and(|(_, m)| {
            distance([m[3], m[7], m[11]], [matrix[3], matrix[7], matrix[11]]) > 0.03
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
                .is_some_and(|(t, _)| now.duration_since(*t) >= Duration::from_millis(590));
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
            s.retire_nonexplicit(&backend);
            let state = self.state.clone();
            let destination = self.client.clone();
            let service = self.service.clone();
            tokio::spawn(async move {
                let dead = destination.lock().unwrap().clone();
                let unresolved = if service.retire_controller_owned(&dead).await.is_err() {
                    let proof = dead.snapshot();
                    teardown_needs_fallback(&proof).then_some(proof)
                } else {
                    None
                };
                tokio::time::sleep(Duration::from_millis(500)).await;
                let result = Client::connect(
                    &service.config.ar_endpoint,
                    "Rerun XR Go2 reattached controller",
                )
                .await;
                let alive = state.lock().unwrap().alive;
                if let Ok(client) = result {
                    if alive {
                        if let Some(proof) = unresolved {
                            let mut facts = client.subscribe();
                            let _ = tokio::time::timeout(Duration::from_secs(1), async {
                                loop {
                                    if facts.borrow().interaction.is_some() {
                                        break;
                                    }
                                    facts.changed().await?;
                                }
                                Ok::<_, anyhow::Error>(())
                            })
                            .await;
                            let _ = service.fallback_owned_via(&proof, &client).await;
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
            s.generation = binding.generation;
            s.retire_nonexplicit(&backend);
            let client = self.client.lock().unwrap().clone();
            let service = self.service.clone();
            tokio::spawn(async move {
                let _ = service.retire_controller_owned(&client).await;
            });
        }
        if s.last_heartbeat.elapsed() > Duration::from_secs(2) {
            if !s.watchdog_retired {
                s.watchdog_retired = true;
                s.retire_nonexplicit(&backend);
                let client = self.client.lock().unwrap().clone();
                let service = self.service.clone();
                tokio::spawn(async move {
                    let _ = service.retire_controller_owned(&client).await;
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
        let safety_stopping = backend
            .safety
            .as_ref()
            .is_some_and(|safety| safety.stopped && !safety.can_resume);
        let state = json!({"type":"go2_state","source_generation":s.generation,"ready":ready,"reason":readiness_reason,"store_id":binding.store,"timeline":self.service.config.timeline,"costmap_path":self.service.config.costmap_path,"offer_id":offer.as_ref().map(|o|o.id),"offer_sample_time":offer.as_ref().map(|o|o.time),"offer_view_id":offer.as_ref().map(|o|o.view),"offer_space_origin":offer.as_ref().map(|o|&o.origin),"offer_view_from_root":offer.as_ref().map(|o|o.view_from_root),"odom_reference_id":binding.reference,"backend":backend,"camera_ticket":s.camera_ticket,"camera_path":"/go2-camera","reacquisition_generation":s.reacquisition_generation,"outline_eligible":ready && !s.motion_suppressed && detector_status["available"]==true,"detector_status":detector_status,"motion_phase":if safety_stopping || s.execution.as_ref().is_some_and(|e|e.stopping){"stopping"}else if s.execution.is_some(){"executing"}else if s.motion_suppressed{"reacquiring"}else{"stationary"},"workspace_visible":s.visible,"candidate_id":s.candidate.as_ref().map(|c|&c.id),"candidate_position":s.candidate.as_ref().map(|c|c.position),"candidate_yaw":s.candidate.as_ref().map(|c|c.yaw),"effective_goal_position":effective_goal.map(|g|g.0),"effective_goal_yaw":effective_goal.map(|g|g.1)});
        drop(s);
        if state != self.last_state {
            self.last_state = state.clone();
            Ok(Some(state))
        } else {
            Ok(None)
        }
    }
    pub fn reset_source(&mut self) {
        let client = self.client.lock().unwrap().clone();
        let snapshot = client.snapshot();
        self.state.lock().unwrap().retire_nonexplicit(&snapshot);
        let service = self.service.clone();
        tokio::spawn(async move {
            let _ = service.retire_controller_owned(&client).await;
        });
    }
    pub fn request(&mut self, scene: &ClientSession, r: Request) -> Result<()> {
        ensure!(
            r.stop_scope.is_none() || r.action == "workspace",
            "Stop scope is only valid for workspace visibility"
        );
        let owned_workspace = r.stop_scope == Some(StopScope::Owned);
        let binding = self.service.binding.lock().unwrap().clone();
        let backend = self.client.lock().unwrap().snapshot();
        let client = self.client.lock().unwrap().clone();
        let state = self.state.clone();
        let tx = self.tx.clone();
        let mut s = state.lock().unwrap();
        ensure!(r.request_id > s.last_id, "Go2 request_id must increase");
        s.last_id = r.request_id;
        s.last_heartbeat = Instant::now();
        s.watchdog_retired = false;
        let priority = matches!(
            r.action.as_str(),
            "stop" | "retire" | "cancel" | "workspace" | "heartbeat"
        );
        ensure!(priority || !s.pending, "Previous Go2 operation pending");
        let generation = s.generation;
        let mut id = None;
        let mut ar_pose = None;
        let mut candidate_position = None;
        let mut yaw = 0.;
        let mut candidate_view_from_root = IDENTITY;
        let mut resume_fence = None;
        match r.action.as_str() {
            "heartbeat" => {}
            "workspace" => {
                s.visible = r.visible.context("Workspace visibility missing")?;
                if !s.visible {
                    if owned_workspace {
                        s.retire_nonexplicit(&backend);
                    } else {
                        s.mark_stopping(&backend);
                    }
                }
            }
            "stop" => {
                s.mark_stopping(&backend);
            }
            "retire" => {
                s.retire_nonexplicit(&backend);
            }
            "cancel" => {
                s.intent = s.intent.saturating_add(1);
                s.candidate = None;
            }
            "resume" => {
                ensure!(
                    binding.ready && backend.connected && r.source_generation == Some(generation),
                    "Resume source/backend is not currently ready"
                );
                let epoch = r
                    .epoch
                    .as_deref()
                    .context("Resume interaction epoch missing")?;
                let stop_id = r
                    .stop_id
                    .as_deref()
                    .context("Resume stop identity missing")?;
                ensure!(
                    [epoch, stop_id]
                        .iter()
                        .all(|id| !id.trim().is_empty() && id.len() <= 128),
                    "Invalid Resume identity"
                );
                ensure!(
                    backend
                        .interaction
                        .as_ref()
                        .is_some_and(|state| state["epoch"].as_str() == Some(epoch)
                            && state.get("authority").is_some_and(Value::is_null)),
                    "Resume epoch changed or editing authority remains"
                );
                ensure!(
                    backend.safety.as_ref().is_some_and(|safety| safety.stopped
                        && safety.can_resume
                        && safety.stop_id.as_deref() == Some(stop_id)),
                    "Operation is not resumable or Stop identity changed"
                );
                ensure!(
                    s.candidate.is_none(),
                    "Cancel the current destination before Resume"
                );
                let fence = Arc::new(AtomicBool::new(true));
                if let Some(old) = s.resume_fence.replace(fence.clone()) {
                    old.store(false, Ordering::Release);
                }
                resume_fence = Some(fence);
                s.pending = true;
            }
            "candidate" => {
                ensure!(
                    !backend.safety.as_ref().is_some_and(|safety| safety.stopped),
                    "Operation stopped; explicit Resume is required before planning"
                );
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
                    !backend.safety.as_ref().is_some_and(|safety| safety.stopped),
                    "Operation stopped; explicit Resume is required before confirming"
                );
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
                    "resume" => {
                        let resume_service = Arc::downgrade(&service);
                        let fence = resume_fence.as_ref().unwrap().clone();
                        client
                            .resume_guarded(
                                r.epoch.as_deref().unwrap(),
                                r.stop_id.as_deref().unwrap(),
                                Arc::new(move || {
                                    fence.load(Ordering::Acquire)
                                        && resume_service.upgrade().is_some_and(|service| {
                                            service.capture_binding_current(generation)
                                        })
                                }),
                            )
                            .await
                    }
                    "cancel" => client.cancel().await,
                    "retire" => service.retire_controller_owned(&client).await,
                    "stop" => service.stop_controller(&client).await,
                    "workspace" if !visible && owned_workspace => {
                        service.retire_controller_owned(&client).await
                    }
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
        let client = self.client.lock().unwrap().clone();
        let service = self.service.clone();
        tokio::spawn(async move {
            // The control actor has the ordered ownership facts. A polled scene/execution
            // guard may still describe our completed goal while a peer already owns a new one.
            if client.shutdown().await.is_err() {
                let proof = client.snapshot();
                if teardown_needs_fallback(&proof) {
                    let monitor = service.monitor.lock().unwrap().clone();
                    let _ = service.fallback_owned_via(&proof, &monitor).await;
                }
            }
        });
    }
}
fn teardown_needs_fallback(snapshot: &Snapshot) -> bool {
    snapshot.owns_motion && !snapshot.confirmed_target_superseded
}
fn fallback_owned_channel(proof: &Snapshot, current: &Snapshot) -> bool {
    if !teardown_needs_fallback(proof) || !current.connected {
        return false;
    }
    let (Some(old), Some(new)) = (&proof.hello, &current.hello) else {
        return false;
    };
    if old.odom_reference_id != new.odom_reference_id {
        return false;
    }
    let (Some(before), Some(now)) = (&proof.interaction, &current.interaction) else {
        return false;
    };
    if before["epoch"] != now["epoch"] {
        return false;
    }
    if now["authority"]["client_id"]
        .as_str()
        .is_some_and(|id| id != old.client_id)
        && matches!(now["authority"]["kind"].as_str(), Some("joystick" | "live"))
    {
        return false;
    }
    let newer =
        now["revision"].as_u64().unwrap_or(0) > before["revision"].as_u64().unwrap_or(u64::MAX);
    let committed = now["targets"].as_array().and_then(|targets| {
        targets
            .iter()
            .find(|t| t["domain"] == "navigation" && t["phase"] == "committed")
    });
    if newer && let Some(target) = committed {
        if let Some(accepted) = &proof.confirmed_target {
            if target != accepted {
                return false;
            }
        } else if let Some(pose) = proof.submitted_pose {
            let position = target["position"].as_array();
            let orientation = target["orientation"].as_array();
            if let (Some(position), Some(orientation)) = (position, orientation) {
                let same_position = position.len() == 3
                    && position
                        .iter()
                        .zip(&pose[..3])
                        .all(|(a, b)| a.as_f64().is_some_and(|a| (a - b).abs() < 1e-6));
                let expected = [0., 0., (pose[3] / 2.).sin(), (pose[3] / 2.).cos()];
                let same_orientation = orientation.len() == 4
                    && orientation
                        .iter()
                        .zip(expected)
                        .map(|(a, b)| a.as_f64().unwrap_or(f64::NAN) * b)
                        .sum::<f64>()
                        .abs()
                        > 1. - 1e-8;
                if !same_position || !same_orientation {
                    return false;
                }
            }
        }
    }
    true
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
    fn pose_key() -> PoseAgreementKey {
        PoseAgreementKey {
            store: "recording".into(),
            reference: "odom".into(),
            proxy_reconnects: 0,
            backend_generation: 1,
            interaction_epoch: "epoch".into(),
            xy_correction_bits: 1.25f64.to_bits(),
        }
    }
    fn pose_sample(time: f64, x: f64, yaw: f64) -> PoseSample {
        PoseSample {
            time,
            position: [x, 0., 0.],
            yaw,
        }
    }
    #[test]
    fn fresh_pose_join_preserves_moving_translation_heading_and_terminal_step_with_300ms_lag() {
        let mut agreement = PoseAgreement::default();
        let trajectory = |t: f64| if t < 3. { (t * 0.8, t) } else { (4., -2.5) };
        for tick in 0..74 {
            let t = tick as f64 * 0.05;
            let (ar_x, ar_yaw) = trajectory(t);
            let (native_x, native_yaw) = trajectory((t - 0.3).max(0.));
            // Rerun records bridge arrival time, not the original AR measurement time.
            agreement
                .observe(
                    100. + t,
                    pose_key(),
                    pose_sample(100. + t, ar_x, ar_yaw),
                    pose_sample(100. + t, native_x, native_yaw),
                )
                .unwrap_or_else(|error| panic!("fresh stream lag retired motion at{t}s: {error}"));
            assert!(agreement.ar.len() <= 16 && agreement.native.len() <= 16);
        }
    }
    #[test]
    fn initially_moving_lagged_streams_recover_admission_only_after_two_advancing_rows() {
        let mut binding = Binding::default();
        for tick in 0..16 {
            let t = tick as f64 * 0.1;
            let now = 100. + t;
            let ar = pose_sample(now, (t + 0.3) * 0.8, t + 0.3);
            let native = pose_sample(now - 0.3, t * 0.8, t);
            let source = Go2Source {
                root_from_base: [0.; 16],
                pose_time: (native.time * 1e9) as i64,
                lidar_time: (now * 1e9) as i64,
                costmap_time: None,
                costmap_quad: [[0.; 3]; 4],
            };
            binding.apply_pose_probe(
                now,
                Ok(("recording".into(), source, pose_key(), ar, native)),
            );
            if tick <= 2 {
                assert!(
                    !binding.ready,
                    "admission skipped initial agreement/two advancing rows"
                );
            }
            if tick >= 4 {
                assert!(
                    binding.ready,
                    "fresh moving streams never recovered overlap at{t}s: {}",
                    binding.reason
                );
            }
        }
        let mut frozen = Binding::default();
        for tick in 0..10 {
            let now = 100. + tick as f64 * 0.01;
            let source = Go2Source {
                root_from_base: [0.; 16],
                pose_time: 100_000_000_000,
                lidar_time: (now * 1e9) as i64,
                costmap_time: None,
                costmap_quad: [[0.; 3]; 4],
            };
            frozen.apply_pose_probe(
                now,
                Ok((
                    "recording".into(),
                    source,
                    pose_key(),
                    pose_sample(now, 0., 0.),
                    pose_sample(100., 0., 0.),
                )),
            );
            assert!(
                !frozen.ready,
                "repeated polling masqueraded as advancing source pose rows"
            );
        }
    }
    #[test]
    fn pose_join_expires_real_samples_and_does_not_refresh_them_when_polled() {
        let mut agreement = PoseAgreement::default();
        let original = pose_sample(100., 0., 0.);
        for tick in 0..10 {
            agreement
                .observe(100. + tick as f64 * 0.04, pose_key(), original, original)
                .unwrap();
        }
        assert_eq!((agreement.ar.len(), agreement.native.len()), (1, 1));
        assert!(
            agreement
                .observe(100.501, pose_key(), original, original)
                .is_err()
        );
        let mut agreement = PoseAgreement::default();
        agreement
            .observe(100., pose_key(), original, original)
            .unwrap();
        for tick in 1..10 {
            let now = 100. + tick as f64 * 0.05;
            agreement
                .observe(
                    now,
                    pose_key(),
                    pose_sample(now, 0., 0.),
                    pose_sample(now, 1., 0.),
                )
                .unwrap();
        }
        assert!(
            agreement
                .observe(
                    100.501,
                    pose_key(),
                    pose_sample(100.501, 0., 0.),
                    pose_sample(100.501, 1., 0.)
                )
                .is_err(),
            "persistent offset outlived the500ms observation horizon"
        );
    }
    #[test]
    fn old_old_pose_agreement_cannot_mask_two_unrelated_latest_observations() {
        let mut agreement = PoseAgreement::default();
        agreement
            .observe(
                100.,
                pose_key(),
                pose_sample(100., 0., 0.),
                pose_sample(100., 0., 0.),
            )
            .unwrap();
        assert!(
            agreement
                .observe(
                    100.1,
                    pose_key(),
                    pose_sample(100.1, 1., 0.),
                    pose_sample(100.1, -1., 0.)
                )
                .is_err()
        );
        assert!(
            agreement
                .observe(
                    100.2,
                    pose_key(),
                    pose_sample(100.2, 0., 1.),
                    pose_sample(100.2, 0., -1.)
                )
                .is_err()
        );
    }
    #[test]
    fn pose_join_never_crosses_store_reference_backend_proxy_epoch_or_correction_changes() {
        for field in [
            "store",
            "reference",
            "backend",
            "proxy",
            "epoch",
            "correction",
        ] {
            let mut agreement = PoseAgreement::default();
            agreement
                .observe(
                    100.,
                    pose_key(),
                    pose_sample(100., 0., 0.),
                    pose_sample(100., 0., 0.),
                )
                .unwrap();
            let mut key = pose_key();
            match field {
                "store" => key.store = "replacement".into(),
                "reference" => key.reference = "replacement".into(),
                "backend" => key.backend_generation += 1,
                "proxy" => key.proxy_reconnects += 1,
                "epoch" => key.interaction_epoch = "replacement".into(),
                "correction" => key.xy_correction_bits = 1.5f64.to_bits(),
                _ => unreachable!(),
            }
            assert!(
                agreement
                    .observe(
                        100.1,
                        key,
                        pose_sample(100.1, 0., 0.),
                        pose_sample(100.1, 1., 0.)
                    )
                    .is_err(),
                "old agreement leaked across{field}"
            );
            assert_eq!((agreement.ar.len(), agreement.native.len()), (1, 1));
        }
        let mut agreement = PoseAgreement::default();
        for tick in 0..100 {
            let now = 100. + tick as f64 * 0.001;
            agreement
                .observe(
                    now,
                    pose_key(),
                    pose_sample(now, 0., 3.13),
                    pose_sample(now, 0., -3.13),
                )
                .unwrap();
        }
        assert_eq!((agreement.ar.len(), agreement.native.len()), (16, 16));
        assert!(
            agreement
                .observe(
                    101.,
                    pose_key(),
                    pose_sample(100.4, 0., 0.),
                    pose_sample(101., 0., 0.)
                )
                .is_err()
        );
    }
    #[test]
    fn latched_native_stop_allows_fresh_stationary_outline_without_restoring_a_draft() {
        use rerun_xr_adapters::ar_module::SafetyState;
        let mut state = ControlState::new(1, "latched".into());
        state.candidate = Some(Candidate {
            id: "old-draft".into(),
            at: Instant::now(),
            position: [0.; 3],
            yaw: 0.,
            view_from_root: IDENTITY,
        });
        let fence = Arc::new(AtomicBool::new(true));
        state.resume_fence = Some(fence.clone());
        let now = crate::now();
        for i in 0..9 {
            let mut frame = snapshot(now - 0.4 + i as f64 * 0.13, 0.);
            frame.safety = Some(SafetyState {
                stopped: true,
                can_resume: true,
                stop_id: Some("stop-a".into()),
            });
            state.observe_backend(&frame);
        }
        assert!(state.candidate.is_none());
        assert!(!fence.load(Ordering::Acquire));
        assert!(
            !state.motion_suppressed,
            "Confirmed latched Stop prevented stationary odometry qualification"
        );
        let matrix = [
            1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
        ];
        let start = Instant::now();
        let stamp = (state.generation, state.reacquisition_generation);
        for capture in 0..4 {
            let mut observation = json!({"qualified":true,"room_from_base":matrix});
            state
                .qualify_observation_at(
                    &mut observation,
                    stamp,
                    start + Duration::from_millis(200 * capture),
                )
                .unwrap();
            assert_eq!(observation["outline_eligible"], capture == 3);
        }
        let old_reacquisition = state.reacquisition_generation;
        let mut newer = snapshot(now + 1., 0.);
        newer.safety = Some(SafetyState {
            stopped: true,
            can_resume: false,
            stop_id: Some("stop-b".into()),
        });
        state.observe_backend(&newer);
        assert!(state.motion_suppressed && state.sightings.is_empty());
        assert!(state.reacquisition_generation > old_reacquisition);
        assert!(
            !state.capture_current(stamp),
            "An old observation survived a newer Stop identity"
        );
        state.execution = Some(Execution {
            baseline: Value::Null,
            revision: Some(100),
            nav_sequence: 0,
            stopping: true,
            seen_active: true,
            view_from_root: IDENTITY,
        });
        let mut released = snapshot(now + 1.1, 0.);
        released.safety = Some(SafetyState {
            stopped: false,
            can_resume: false,
            stop_id: None,
        });
        state.observe_backend(&released);
        assert!(
            state.execution.is_none() && state.candidate.is_none(),
            "Canonical unlatch revived a pre-Stop execution/draft"
        );
    }
    #[test]
    fn source_intent_retirement_cancels_an_inflight_resume_fence() {
        let mut state = ControlState::new(3, "resume".into());
        let fence = Arc::new(AtomicBool::new(true));
        state.resume_fence = Some(fence.clone());
        state.retire_nonexplicit(&Snapshot::default());
        assert!(!fence.load(Ordering::Acquire));
        assert!(state.resume_fence.is_none() && state.candidate.is_none());
    }
    #[test]
    fn workspace_stop_scope_is_explicit_and_strict_at_the_wire_boundary() {
        let base = json!({"request_id":1,"action":"workspace","visible":false});
        let legacy: Request = serde_json::from_value(base.clone()).unwrap();
        assert_eq!(legacy.stop_scope, None); // Missing scope retains global semantics.
        for (wire, expected) in [("owned", StopScope::Owned), ("global", StopScope::Global)] {
            let mut request = base.clone();
            request["stop_scope"] = json!(wire);
            let parsed: Request = serde_json::from_value(request).unwrap();
            assert_eq!(parsed.stop_scope, Some(expected));
        }
        for invalid in [
            json!("passive"),
            json!("OWNED"),
            json!(false),
            json!(1),
            json!({}),
        ] {
            let mut request = base.clone();
            request["stop_scope"] = invalid;
            assert!(serde_json::from_value::<Request>(request).is_err());
        }
    }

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
    fn continuous_stationary_sightings_stay_qualified_across_many_window_expirations() {
        let matrix = [
            1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
        ];
        for period in [Duration::from_millis(200), Duration::from_millis(303)] {
            let mut state = ControlState::new(1, "continuous".into());
            state.motion_suppressed = false;
            let start = Instant::now();
            for capture in 0..36 {
                let at = start + period * capture;
                let mut result = json!({"qualified":true,"room_from_base":matrix});
                state
                    .qualify_observation_at(&mut result, (1, 1), at)
                    .unwrap();
                assert_eq!(
                    result["qualified"],
                    capture >= 3,
                    "stationary stream lost qualification at capture{capture}, period{period:?}"
                );
                assert_eq!(result["outline_eligible"], capture >= 3);
                assert!(
                    state
                        .sightings
                        .iter()
                        .all(|(t, _)| at.duration_since(*t) <= Duration::from_secs(1))
                );
            }
        }
    }
    #[test]
    fn sighting_gap_miss_and_pose_jump_each_require_new_qualified_samples() {
        let matrix = [
            1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
        ];
        for discontinuity in ["gap", "miss", "translation", "rotation"] {
            let mut state = ControlState::new(1, "discontinuity".into());
            state.motion_suppressed = false;
            let start = Instant::now();
            for capture in 0..6 {
                let mut result = json!({"qualified":true,"room_from_base":matrix});
                state
                    .qualify_observation_at(
                        &mut result,
                        (1, 1),
                        start + Duration::from_millis(200 * capture),
                    )
                    .unwrap();
            }
            let mut next = matrix;
            let resume = match discontinuity {
                "gap" => start + Duration::from_millis(2001),
                "miss" => {
                    state
                        .qualify_observation_at(
                            &mut json!({"qualified":false}),
                            (1, 1),
                            start + Duration::from_millis(1100),
                        )
                        .unwrap();
                    assert!(state.sightings.is_empty());
                    start + Duration::from_millis(1200)
                }
                "translation" => {
                    next[3] = 0.04;
                    start + Duration::from_millis(1200)
                }
                "rotation" => {
                    let angle = 6f64.to_radians();
                    next[0] = angle.cos();
                    next[1] = -angle.sin();
                    next[4] = angle.sin();
                    next[5] = angle.cos();
                    start + Duration::from_millis(1200)
                }
                _ => unreachable!(),
            };
            for capture in 0..4 {
                let mut result = json!({"qualified":true,"room_from_base":next});
                state
                    .qualify_observation_at(
                        &mut result,
                        (1, 1),
                        resume + Duration::from_millis(200 * capture),
                    )
                    .unwrap();
                assert_eq!(
                    result["qualified"],
                    capture == 3,
                    "premature reacquisition after{discontinuity}"
                );
            }
            state.invalidate(); // Submission/motion retires the entire observation generation.
            assert!(state.sightings.is_empty());
            assert!(
                state
                    .qualify_observation_at(
                        &mut json!({"qualified":true,"room_from_base":next}),
                        (1, 1),
                        resume + Duration::from_secs(1)
                    )
                    .is_err()
            );
        }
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
    #[test]
    fn teardown_fallback_uses_actor_ownership_not_stale_host_execution() {
        let passive = Snapshot::default();
        assert!(!teardown_needs_fallback(&passive));
        let uncertain = Snapshot {
            owns_motion: true,
            connected: false,
            ..Default::default()
        };
        assert!(teardown_needs_fallback(&uncertain));
        let foreign = Snapshot {
            owns_motion: true,
            confirmed_target_superseded: true,
            ..Default::default()
        };
        assert!(!teardown_needs_fallback(&foreign));
        let completed = Snapshot {
            owns_motion: false,
            last_confirmation: Some(json!({"status":"accepted"})),
            ..Default::default()
        };
        assert!(!teardown_needs_fallback(&completed));
    }
    fn ownership_pair() -> (Snapshot, Snapshot) {
        let mut proof = snapshot(crate::now(), 0.);
        proof.connected = false;
        proof.owns_motion = true;
        proof.generation = 7;
        proof.motion_sequence = 2;
        proof.submitted_pose = Some([0.625, 0., 0., 0.]);
        proof.hello=Some(serde_json::from_value(json!({"protocol_version":2,"client_id":"owner","odom_reference_id":"odom","bulk_epoch":"bulk","robot":{"display_name":"Go2","body_bounds_m":[0.7,0.5,0.55],"footprint_m":[0.7,0.5],"base_height_m":0.33,"odom_scale_correction_factor":1.25},"capabilities":{},"localization":{}})).unwrap());
        let canonical = json!({"domain":"navigation","phase":"committed","position":[0.625,0.,0.],"orientation":[0.,0.,0.,1.],"revision":3});
        proof.confirmed_target = Some(canonical.clone());
        proof.confirmed_goal = Some(json!({"pose":[0.725,0.,0.,0.]}));
        proof.confirmed_goal_revision = 3;
        proof.interaction = Some(
            json!({"epoch":"interaction","revision":4,"authority":null,"targets":[canonical],"active_goal":{"pose":[0.725,0.,0.,0.]}}),
        );
        let mut observer = proof.clone();
        observer.connected = true;
        observer.owns_motion = false;
        observer.hello.as_mut().unwrap().client_id = "observer".into();
        (proof, observer)
    }
    #[test]
    fn lifecycle_candidate_pending_and_stale_execution_are_not_mobile_ownership() {
        for lifecycle in ["heartbeat loss", "source loss", "backend reconnect"] {
            let mut state = ControlState::new(4, "test".into());
            state.pending = true;
            state.candidate = Some(Candidate {
                id: "draft".into(),
                at: Instant::now(),
                position: [1., 2., 0.],
                yaw: 0.,
                view_from_root: IDENTITY,
            });
            state.execution = Some(Execution {
                baseline: Value::Null,
                revision: Some(1),
                nav_sequence: 1,
                stopping: false,
                seen_active: true,
                view_from_root: IDENTITY,
            });
            let (_, mut foreign) = ownership_pair();
            foreign.owns_motion = false;
            foreign.confirmed_target_superseded = true;
            state.retire_nonexplicit(&foreign);
            assert!(
                state.execution.is_none(),
                "{lifecycle} trusted stale local execution"
            );
            assert!(state.candidate.is_none());
            assert!(!teardown_needs_fallback(&foreign));
            assert!(!fallback_owned_channel(&foreign, &foreign));
        }
    }
    #[test]
    fn fallback_preserves_adjusted_owned_goal_and_distinguishes_foreign_draft_from_commit() {
        let (proof, mut observer) = ownership_pair();
        assert!(
            fallback_owned_channel(&proof, &observer),
            "Effective .725 endpoint was confused with canonical .625 destination"
        );
        observer.interaction.as_mut().unwrap()["revision"] = json!(5);
        observer.interaction.as_mut().unwrap()["authority"] =
            json!({"client_id":"foreign","kind":"navigation_planning","held":false});
        observer.interaction.as_mut().unwrap()["targets"] = json!([{"domain":"navigation","phase":"draft","position":[9.,8.,0.],"orientation":[0.,0.,0.,1.]}]);
        assert!(
            fallback_owned_channel(&proof, &observer),
            "A peer's planning draft erased ownership of our continuing mobile goal"
        );
        observer.interaction.as_mut().unwrap()["authority"] = Value::Null;
        observer.interaction.as_mut().unwrap()["targets"] = json!([]);
        assert!(fallback_owned_channel(&proof, &observer));
        observer.interaction.as_mut().unwrap()["targets"] = json!([{"domain":"navigation","phase":"committed","position":[9.,8.,0.],"orientation":[0.,0.,0.,1.],"revision":5}]);
        assert!(
            !fallback_owned_channel(&proof, &observer),
            "Known later committed foreign motion was stopped"
        );
        observer.hello.as_mut().unwrap().odom_reference_id = "new-robot-reference".into();
        assert!(!fallback_owned_channel(&proof, &observer));
    }
}
