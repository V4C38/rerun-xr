use super::*;
use anyhow::{Context, bail};
use futures::{SinkExt, StreamExt};
use serde_json::json;
use std::{
    collections::HashMap,
    sync::atomic::{AtomicU64, Ordering},
    time::{Instant, SystemTime, UNIX_EPOCH},
};
use tokio::net::TcpStream;
use tokio_tungstenite::{
    MaybeTlsStream, WebSocketStream,
    tungstenite::{Message, client::IntoClientRequest},
};

type Socket = WebSocketStream<MaybeTlsStream<TcpStream>>;
const WRITE: Duration = Duration::from_millis(250);
const HANDSHAKE: Duration = Duration::from_secs(5);
static GENERATION: AtomicU64 = AtomicU64::new(1);

fn now() -> f64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs_f64()
}
async fn send(socket: &mut Socket, body: Value) -> Result<()> {
    let text = serde_json::to_string(&body)? + "\n";
    ensure!(
        text.len() <= 16384,
        "ARModule control record exceeds 16 KiB"
    );
    tokio::time::timeout(WRITE, socket.send(Message::Text(text.into()))).await??;
    Ok(())
}
fn records(text: &str, buffer: &mut String) -> Result<Vec<Value>> {
    records_with_limit(text, buffer, 16_384)
}
fn records_with_limit(text: &str, buffer: &mut String, record_limit: usize) -> Result<Vec<Value>> {
    ensure!(text.len() <= 65536, "ARModule batch exceeds 64 KiB");
    buffer.push_str(text);
    ensure!(
        buffer.len() <= 65536 + record_limit,
        "ARModule framing buffer exceeds budget"
    );
    let Some(end) = buffer.rfind('\n') else {
        ensure!(
            buffer.len() <= record_limit,
            "Unterminated ARModule record exceeds budget"
        );
        return Ok(Vec::new());
    };
    let remainder = buffer[end + 1..].to_owned();
    let mut values = Vec::new();
    for line in buffer[..=end].lines().filter(|s| !s.trim().is_empty()) {
        ensure!(
            line.len() <= record_limit && values.len() < 32,
            "ARModule control batch exceeds bounds"
        );
        let value: Value = serde_json::from_str(line)?;
        ensure!(value.is_object(), "Expected ARModule object");
        values.push(value);
    }
    *buffer = remainder;
    ensure!(
        buffer.len() <= record_limit,
        "Unterminated ARModule record exceeds budget"
    );
    Ok(values)
}
async fn first(
    socket: &mut Socket,
    kind: &str,
    buffer: &mut String,
) -> Result<(Value, Vec<Value>)> {
    tokio::time::timeout(HANDSHAKE, async {
        loop {
            match socket
                .next()
                .await
                .context("ARModule closed during handshake")??
            {
                Message::Text(text) => {
                    let mut batch = records(&text, buffer)?;
                    if batch.is_empty() {
                        continue;
                    }
                    let first = batch.remove(0);
                    ensure!(
                        first["type"] == kind,
                        "Unexpected ARModule handshake message"
                    );
                    return Ok((first, batch));
                }
                Message::Ping(_) | Message::Pong(_) => continue,
                _ => bail!("ARModule handshake requires text"),
            }
        }
    })
    .await?
}

pub(super) async fn connect(url: &str, _name: &str) -> Result<Client> {
    ensure!(url.len() <= 4096, "ARModule URL too long");
    let req = url.into_client_request()?;
    ensure!(
        req.uri().scheme_str() == Some("ws"),
        "ARModule requires local ws endpoint"
    );
    let host = req.uri().host().context("ARModule URL has no host")?;
    ensure!(
        matches!(host, "127.0.0.1" | "localhost" | "[::1]" | "::1"),
        "ARModule must be computer-local"
    );
    let authority = req
        .uri()
        .authority()
        .context("Missing ARModule authority")?
        .as_str()
        .to_owned();
    let (mut control, _) =
        tokio::time::timeout(HANDSHAKE, tokio_tungstenite::connect_async(url)).await??;
    let timestamp = now();
    send(
        &mut control,
        json!({"type":"hello_request","protocol_version":2,"ts_client":timestamp}),
    )
    .await?;
    let mut control_buffer = String::new();
    let (body, initial) = first(&mut control, "hello", &mut control_buffer).await?;
    ensure!(
        body["time_sync"]["ts_client"].as_f64() == Some(timestamp),
        "ARModule clock echo mismatch"
    );
    ensure!(
        body["time_sync"]["ts_server"]
            .as_f64()
            .is_some_and(f64::is_finite),
        "Invalid ARModule clock"
    );
    ensure!(
        body["resume_token"]
            .as_str()
            .is_some_and(|s| s.len() == 64 && s.bytes().all(|c| c.is_ascii_hexdigit())),
        "Missing recovery identity"
    );
    let hello: Hello = serde_json::from_value(body.clone())?;
    validate_hello(&hello)?;
    let bulk_path = body["bulk_url"]
        .as_str()
        .context("Missing advertised bulk URL")?;
    ensure!(
        bulk_path.starts_with('/')
            && !bulk_path.starts_with("//")
            && !bulk_path.contains(['#', '?', '\\']),
        "Invalid local bulk route"
    );
    let token = body["bulk_token"]
        .as_str()
        .context("Missing bulk credential")?;
    ensure!(
        token.len() == 64 && token.bytes().all(|c| c.is_ascii_hexdigit()),
        "Invalid bulk credential"
    );
    let bulk_url = format!("ws://{authority}{bulk_path}");
    let (mut bulk, _) =
        tokio::time::timeout(HANDSHAKE, tokio_tungstenite::connect_async(bulk_url)).await??;
    send(&mut bulk, json!({"type":"bulk_hello_request","protocol_version":2,"client_id":hello.client_id,"token":token})).await?;
    let mut bulk_buffer = String::new();
    let (paired, initial_bulk) = first(&mut bulk, "bulk_hello", &mut bulk_buffer).await?;
    ensure!(
        paired["protocol_version"] == 2 && paired["epoch"] == hello.bulk_epoch,
        "Bulk pairing mismatch"
    );
    let snapshot = Snapshot {
        connected: true,
        hello: Some(hello),
        generation: GENERATION.fetch_add(1, Ordering::Relaxed),
        ..Default::default()
    };
    let (state, receiver) = watch::channel(snapshot.clone());
    let (commands, rx) = mpsc::channel(16);
    let (priority, px) = mpsc::channel(8);
    tokio::spawn(async move {
        let mut actor = Actor {
            control,
            bulk,
            control_buffer,
            bulk_buffer,
            state,
            snapshot,
            candidate: None,
            pending: HashMap::new(),
            serial: 0,
            routes: HashMap::new(),
            route_requests: HashMap::new(),
            seen_candidates: std::collections::HashSet::new(),
            confirmation: None,
            owns_motion: false,
        };
        let outcome = actor.run(rx, px, initial, initial_bulk).await;
        // Publish the terminal cause before cleanup can await a socket write.
        // Otherwise callers can see a closed command queue while observers still
        // see a healthy connection, and reattachment can hide the actual fault.
        actor.snapshot.connected = false;
        actor.snapshot.candidate_id = None;
        actor.snapshot.failure = outcome.err().map(|e| Failure {
            code: FailureCode::ActorClosed,
            message: format!("{e:#}").chars().take(512).collect(),
        });
        actor.snapshot.error = actor.snapshot.failure.as_ref().map(|e| e.message.clone());
        actor.publish();
        if actor.owns_motion {
            actor.discard_candidate();
            let _ = send(&mut actor.control, json!({"type":"estop_request"})).await;
        } else {
            let _ = actor.retire().await;
        }
        actor.retire_confirms();
        actor.publish();
        let _ = tokio::time::timeout(WRITE, actor.control.close(None)).await;
        let _ = tokio::time::timeout(WRITE, actor.bulk.close(None)).await;
    });
    Ok(Client(Arc::new(Handle {
        commands,
        priority,
        state: receiver,
    })))
}
fn validate_hello(h: &Hello) -> Result<()> {
    ensure!(
        h.protocol_version == 2
            && !h.client_id.is_empty()
            && !h.odom_reference_id.is_empty()
            && !h.bulk_epoch.is_empty(),
        "Invalid ARModule identity/version"
    );
    ensure!(
        h.robot.odom_scale_correction_factor.is_finite()
            && h.robot.odom_scale_correction_factor > 0.0,
        "Invalid XY correction"
    );
    ensure!(
        h.robot
            .body_bounds_m
            .iter()
            .chain(h.robot.footprint_m.iter())
            .all(|v| v.is_finite() && *v > 0.)
            && h.robot.base_height_m.is_finite()
            && h.robot.base_height_m >= 0.,
        "Invalid robot dimensions"
    );
    for name in [
        "lidar",
        "navigation",
        "localization",
        "estop",
        "agent",
        "manipulation",
        "object_detection",
    ] {
        ensure!(
            h.capabilities[name]["available"].is_boolean(),
            "Missing capability {name}"
        );
    }
    ensure!(
        h.capabilities["navigation"]["nav_goal"]["available"] == true
            && h.capabilities["navigation"]["available"] == true
            && h.capabilities["estop"]["available"] == true,
        "Navigation/Stop capability unavailable"
    );
    ensure!(
        h.capabilities["navigation"]["nav_goal"]["preview"].is_boolean()
            && h.capabilities["navigation"]["nav_joystick"]["available"].is_boolean(),
        "Missing nested navigation capabilities"
    );
    ensure!(
        h.localization["providers"].is_array(),
        "Missing localization inventory"
    );
    Ok(())
}

struct Draft {
    id: String,
    pose: [f64; 4],
    generation: u64,
    expires: Instant,
    acquisition: String,
    lease: Option<String>,
    sequence: u64,
    released: bool,
    reply: Option<Reply>,
    grant_revision: u64,
}
enum Pending {
    Acquire(String),
    Release(String),
    Confirm(Reply, Instant, [f64; 4]),
}
struct Confirmation {
    revision: u64,
    pose: [f64; 4],
}
struct Route {
    reference: Value,
    parts: usize,
    next: usize,
    points: Vec<Value>,
    bytes: usize,
    records: Vec<Value>,
    order: u64,
}
struct Actor {
    control: Socket,
    bulk: Socket,
    control_buffer: String,
    bulk_buffer: String,
    state: watch::Sender<Snapshot>,
    snapshot: Snapshot,
    candidate: Option<Draft>,
    pending: HashMap<String, Pending>,
    serial: u64,
    routes: HashMap<String, Route>,
    route_requests: HashMap<String, Value>,
    seen_candidates: std::collections::HashSet<(u64, String)>,
    confirmation: Option<Confirmation>,
    owns_motion: bool,
}
impl Actor {
    fn id(&mut self) -> String {
        self.serial += 1;
        format!("xr-{}-{}", self.snapshot.generation, self.serial)
    }
    fn publish(&self) {
        self.state.send_replace(self.snapshot.clone());
    }
    fn epoch(&self) -> Result<&str> {
        self.snapshot
            .interaction
            .as_ref()
            .and_then(|s| s["epoch"].as_str())
            .context("ARModule interaction state not ready")
    }
    async fn request(&mut self, mut body: Value) -> Result<String> {
        let id = self.id();
        body["type"] = json!("interaction_request");
        body["request_id"] = json!(id);
        if body["action"] != "snapshot" {
            body["epoch"] = json!(self.epoch()?);
        }
        send(&mut self.control, body).await?;
        Ok(id)
    }
    async fn run(
        &mut self,
        mut commands: mpsc::Receiver<Command>,
        mut priority: mpsc::Receiver<Priority>,
        initial: Vec<Value>,
        initial_bulk: Vec<Value>,
    ) -> Result<()> {
        for record in initial_bulk {
            self.bulk_record(record)?;
        }
        for record in initial {
            self.record(record).await?;
        }
        self.request(json!({"action":"snapshot"})).await?;
        send(&mut self.control, json!({"type":"state_request"})).await?;
        send(&mut self.control,json!({"type":"lidar_settings_request","enabled":false,"min_height_m":0.1,"max_height_m":1.5,"max_range_m":5.0})).await?;
        let mut tick = tokio::time::interval(Duration::from_millis(100));
        loop {
            tokio::select! { biased;
                request=priority.recv() => match request {
                    Some(Priority::Cancel(reply))=> { self.reject_queued(&mut commands);let outcome=self.retire().await; let _=reply.send(outcome); }
                    Some(Priority::Stop(reply))=> { self.discard_candidate(); self.retire_confirms(); self.reject_queued(&mut commands); let outcome=send(&mut self.control,json!({"type":"estop_request"})).await; if outcome.is_ok(){self.owns_motion=false;}let _=reply.send(outcome); }
                    Some(Priority::Shutdown(reply))=> { self.discard_candidate(); self.retire_confirms(); self.reject_queued(&mut commands); let outcome=send(&mut self.control,json!({"type":"estop_request"})).await; if outcome.is_ok(){self.owns_motion=false;}let _=reply.send(outcome); return Ok(()); }
                    None=>return Ok(()),
                },
                frame=self.control.next()=> {
                    match frame.context("ARModule control disconnected")?? {
                        Message::Text(text)=> for record in records(&text,&mut self.control_buffer)? {self.record(record).await?;},
                        Message::Ping(_)|Message::Pong(_)=>{},
                        Message::Close(_)=>bail!("ARModule control closed"),
                        _=>bail!("Unexpected binary control record"),
                    }
                },
                _=tick.tick()=>self.tick().await?,
                frame=self.bulk.next()=> {
                    match frame.context("ARModule bulk disconnected")?? {
                        Message::Text(text)=>for record in records_with_limit(&text,&mut self.bulk_buffer,65_536)? {self.bulk_record(record)?;},
                        Message::Binary(_)=>{}, // Optional LiDAR is not used by this control client.
                        Message::Ping(_)|Message::Pong(_)=>{},
                        Message::Close(_)=>bail!("ARModule bulk closed"),
                        _=>{},
                    }
                },
                command=commands.recv()=>match command {Some(c)=>self.command(c).await?,None=>return Ok(())},
            }
            self.publish();
        }
    }
    fn reject_queued(&mut self, commands: &mut mpsc::Receiver<Command>) {
        while let Ok(command) = commands.try_recv() {
            match command {
                Command::Candidate {
                    id,
                    generation,
                    reply,
                    ..
                } => {
                    self.seen_candidates.insert((generation, id));
                    let _ = reply.send(Err(anyhow::anyhow!("Retired by Stop or Cancel")));
                }
                Command::Confirm { reply, .. } => {
                    let _ = reply.send(Err(anyhow::anyhow!("Retired by Stop")));
                }
            }
        }
    }
    fn retire_confirms(&mut self) {
        let keys: Vec<_> = self
            .pending
            .iter()
            .filter(|(_, p)| matches!(p, Pending::Confirm(..)))
            .map(|(k, _)| k.clone())
            .collect();
        for key in keys {
            if let Some(Pending::Confirm(reply, ..)) = self.pending.remove(&key) {
                let _ = reply.send(Err(anyhow::anyhow!("Confirmation retired by Stop")));
            }
        }
    }
    fn discard_candidate(&mut self) {
        if let Some(mut candidate) = self.candidate.take()
            && let Some(reply) = candidate.reply.take()
        {
            let _ = reply.send(Err(anyhow::anyhow!("Candidate retired by Stop")));
        }
        self.snapshot.candidate_id = None;
    }
    async fn retire(&mut self) -> Result<()> {
        if let Some(mut draft) = self.candidate.take() {
            if let Some(reply) = draft.reply.take() {
                let _ = reply.send(Err(anyhow::anyhow!("Candidate retired")));
            }
            if let Some(lease) = draft.lease {
                self.request(json!({"action":"cancel","lease_id":lease}))
                    .await?;
            } else {
                self.request(json!({"action":"cancel_acquire","acquisition_id":draft.acquisition}))
                    .await?;
            }
        }
        self.snapshot.candidate_id = None;
        Ok(())
    }
    async fn command(&mut self, command: Command) -> Result<()> {
        match command {
            Command::Candidate {
                id,
                source,
                pose,
                generation,
                ttl,
                reply,
            } => {
                if self.candidate.is_some()
                    || self
                        .pending
                        .values()
                        .any(|p| matches!(p, Pending::Confirm(..)))
                    || !self.seen_candidates.insert((generation, id.clone()))
                {
                    let _ = reply.send(Err(anyhow::anyhow!("Candidate already active or retired")));
                    return Ok(());
                }
                // Bound replay tombstones; exceeding this admission budget requires a fresh session.
                if self.seen_candidates.len() > 4096 {
                    let _ =
                        reply.send(Err(anyhow::anyhow!("Candidate admission budget exhausted")));
                    return Ok(());
                }
                let acquisition = self.id();
                let body = json!({"action":"acquire","kind":"navigation_planning","source_id":source,"acquisition_id":acquisition,"position":&pose[..3],"orientation":orientation(pose[3])});
                match self.request(body).await {
                    Ok(request) => {
                        self.pending
                            .insert(request, Pending::Acquire(acquisition.clone()));
                        self.candidate = Some(Draft {
                            id: id.clone(),
                            pose,
                            generation,
                            expires: Instant::now() + ttl,
                            acquisition,
                            lease: None,
                            sequence: 0,
                            released: false,
                            reply: Some(reply),
                            grant_revision: 0,
                        });
                        self.snapshot.candidate_id = Some(id);
                    }
                    Err(error) => {
                        let _ = reply.send(Err(error));
                    }
                }
            }
            Command::Confirm {
                id,
                generation,
                reply,
            } => {
                let valid = self.candidate.as_ref().is_some_and(|c| {
                    c.id == id
                        && c.generation == generation
                        && c.released
                        && Instant::now() < c.expires
                });
                if !valid {
                    let _ = reply.send(Err(anyhow::anyhow!("Candidate stale or not ready")));
                    return Ok(());
                }
                let draft = self.candidate.take().unwrap();
                self.snapshot.candidate_id = None;
                self.owns_motion = true;
                let body = json!({"action":"confirm","lease_id":draft.lease,"sequence":draft.sequence+1,"position":&draft.pose[..3],"orientation":orientation(draft.pose[3])});
                match self.request(body).await {
                    Ok(request) => {
                        self.pending
                            .insert(request, Pending::Confirm(reply, Instant::now(), draft.pose));
                    }
                    Err(error) => {
                        let _ = reply.send(Err(error));
                        bail!("Confirmation delivery unknown; Stop requested");
                    }
                }
            }
        }
        Ok(())
    }
    async fn tick(&mut self) -> Result<()> {
        if self.pending.values().any(|p|matches!(p,Pending::Confirm(reply,at,_) if reply.is_closed() || at.elapsed()>Duration::from_secs(2))) {
            self.retire_confirms();send(&mut self.control,json!({"type":"estop_request"})).await?;bail!("Confirmation outcome unknown; Stop requested");
        }
        if self.candidate.as_ref().is_some_and(|c| {
            Instant::now() >= c.expires || c.reply.as_ref().is_some_and(Reply::is_closed)
        }) {
            self.retire().await?;
        }
        if let Some(lease) = self.candidate.as_ref().and_then(|c| c.lease.clone()) {
            self.request(json!({"action":"renew","lease_id":lease}))
                .await?;
        }
        Ok(())
    }
    async fn record(&mut self, record: Value) -> Result<()> {
        match record["type"].as_str() {
            Some("interaction_state") => {
                ensure!(
                    record["epoch"].is_string() && record["revision"].is_u64(),
                    "Invalid interaction state"
                );
                if let Some(old) = &self.snapshot.interaction {
                    if old["epoch"] != record["epoch"] {
                        self.retire().await?;
                        bail!("ARModule interaction reference changed");
                    }
                    if old["revision"].as_u64() >= record["revision"].as_u64() {
                        return Ok(());
                    }
                }
                if !record["active_goal"].is_null() {
                    self.snapshot.last_active_goal = Some(record["active_goal"].clone());
                    self.snapshot.last_active_goal_revision = record["revision"].as_u64().unwrap();
                }
                self.snapshot.interaction = Some(record);
                self.bind_confirmation();
                self.observe_supersession();
                let lost = self.candidate.as_ref().is_some_and(|c| {
                    c.lease.as_ref().is_some_and(|lease| {
                        self.snapshot.interaction.as_ref().is_some_and(|s| {
                            s["revision"].as_u64().unwrap_or(0) >= c.grant_revision
                                && s["authority"]["lease_id"].as_str() != Some(lease)
                        })
                    })
                });
                if lost {
                    self.retire().await?;
                }
                self.request_routes().await?;
            }
            Some("state") => {
                ensure!(
                    matches!(
                        record["nav"]["state"].as_str(),
                        Some("idle" | "following_path" | "resolved")
                    ),
                    "Invalid navigation state"
                );
                self.snapshot.nav = Some(record["nav"].clone());
                self.snapshot.nav_sequence = self.snapshot.nav_sequence.saturating_add(1);
                if record["nav"]["state"] == "resolved"
                    && self
                        .snapshot
                        .interaction
                        .as_ref()
                        .is_some_and(|s| s["active_goal"].is_null())
                {
                    self.owns_motion = false;
                }
            }
            Some("pose") => {
                ensure!(
                    finite_array(&record["position"], 3)
                        && finite_array(&record["orientation"], 4)
                        && record["ts"].as_f64().is_some_and(f64::is_finite),
                    "Invalid robot pose"
                );
                if self
                    .snapshot
                    .pose
                    .as_ref()
                    .is_none_or(|old| old["ts"].as_f64() < record["ts"].as_f64())
                {
                    self.snapshot.pose = Some(record);
                }
            }
            Some("interaction_result") => self.result(record).await?,
            Some("hello") => bail!("Unexpected duplicate hello"),
            _ => {} // Localization is XR-owned; server capture prompts are deliberately not answered.
        }
        Ok(())
    }
    async fn result(&mut self, result: Value) -> Result<()> {
        let id = result["request_id"]
            .as_str()
            .context("Missing interaction result identity")?;
        let Some(pending) = self.pending.remove(id) else {
            return Ok(());
        };
        let accepted =
            result["status"] == "accepted" && result["epoch"].as_str() == Some(self.epoch()?);
        if let Pending::Confirm(reply, _, pose) = pending {
            self.owns_motion = accepted;
            self.snapshot.last_confirmation = Some(result.clone());
            self.snapshot.confirmed_goal = None;
            self.snapshot.confirmed_goal_revision = 0;
            self.snapshot.confirmed_target = None;
            self.snapshot.confirmed_target_superseded = false;
            self.confirmation = if accepted {
                Some(Confirmation {
                    revision: result["revision"]
                        .as_u64()
                        .context("Missing confirmation revision")?,
                    pose,
                })
            } else {
                None
            };
            self.bind_confirmation();
            self.publish();
            let _ = reply.send(if accepted {
                Ok(())
            } else {
                Err(anyhow::anyhow!(
                    "ARModule confirm rejected: {}",
                    result["code"]
                ))
            });
            return Ok(());
        }
        if !accepted {
            let acquisition = match &pending {
                Pending::Acquire(a) | Pending::Release(a) => a,
                Pending::Confirm(..) => unreachable!(),
            };
            if self
                .candidate
                .as_ref()
                .is_some_and(|c| &c.acquisition == acquisition)
            {
                self.snapshot.error =
                    Some(format!("ARModule planning rejected: {}", result["code"]));
                self.retire().await?;
            }
            return Ok(());
        }
        match pending {
            Pending::Acquire(acquisition) => {
                let lease = result["lease_id"]
                    .as_str()
                    .context("Grant missing lease")?
                    .to_owned();
                if let Some(c) = self
                    .candidate
                    .as_mut()
                    .filter(|c| c.acquisition == acquisition)
                {
                    c.lease = Some(lease.clone());
                    c.sequence += 1;
                    c.grant_revision = result["revision"]
                        .as_u64()
                        .context("Missing grant revision")?;
                    let body = json!({"action":"release","lease_id":lease,"sequence":c.sequence,"position":&c.pose[..3],"orientation":orientation(c.pose[3])});
                    let id = self.request(body).await?;
                    self.pending.insert(id, Pending::Release(acquisition));
                } else {
                    self.request(json!({"action":"cancel","lease_id":lease}))
                        .await?;
                }
            }
            Pending::Release(acquisition) => {
                let preview =
                    self.snapshot.hello.as_ref().is_some_and(|h| {
                        h.capabilities["navigation"]["nav_goal"]["preview"] == true
                    });
                if let Some(c) = self
                    .candidate
                    .as_mut()
                    .filter(|c| c.acquisition == acquisition)
                {
                    c.released = true;
                    if let Some(reply) = c.reply.take() {
                        let _ = reply.send(Ok(()));
                    }
                    if preview {
                        c.sequence += 1;
                        let body = json!({"type":"nav_goal_request","preview":true,"epoch":self.snapshot.interaction.as_ref().unwrap()["epoch"],"lease_id":c.lease,"sequence":c.sequence,"position":&c.pose[..3],"orientation":orientation(c.pose[3])});
                        send(&mut self.control, body).await?;
                    }
                }
            }
            Pending::Confirm(..) => unreachable!(),
        }
        Ok(())
    }
    fn bind_confirmation(&mut self) {
        if self.snapshot.confirmed_goal.is_some() {
            return;
        }
        let Some(confirmation) = &self.confirmation else {
            return;
        };
        let Some(state) = &self.snapshot.interaction else {
            return;
        };
        let Some(revision) = state["revision"]
            .as_u64()
            .filter(|r| *r >= confirmation.revision)
        else {
            return;
        };
        if state["active_goal"].is_null() {
            return;
        }
        let matched = state["targets"].as_array().and_then(|targets| {
            targets.iter().find(|target| {
                target["domain"] == "navigation"
                    && target["phase"] == "committed"
                    && target["position"].as_array().is_some_and(|p| {
                        p.len() == 3
                            && p.iter()
                                .zip(&confirmation.pose[..3])
                                .all(|(a, b)| a.as_f64().is_some_and(|a| (a - b).abs() < 1e-6))
                    })
                    && target["orientation"].as_array().is_some_and(|q| {
                        q.len() == 4 && {
                            let expected = orientation(confirmation.pose[3]);
                            q.iter()
                                .zip(expected)
                                .map(|(a, b)| a.as_f64().unwrap_or(f64::NAN) * b)
                                .sum::<f64>()
                                .abs()
                                > 1. - 1e-8
                        }
                    })
            })
        });
        if let Some(target) = matched {
            self.snapshot.confirmed_goal = Some(state["active_goal"].clone());
            self.snapshot.confirmed_goal_revision = revision;
            self.snapshot.confirmed_target = Some(target.clone());
        }
    }
    fn observe_supersession(&mut self) {
        let foreign = self.snapshot.interaction.as_ref().is_some_and(|state| {
            state["authority"]["client_id"]
                .as_str()
                .is_some_and(|client| {
                    self.snapshot
                        .hello
                        .as_ref()
                        .is_some_and(|hello| hello.client_id != client)
                })
        });
        if foreign {
            self.owns_motion = false;
        }
        let Some(target) = &self.snapshot.confirmed_target else {
            return;
        };
        let Some(state) = &self.snapshot.interaction else {
            return;
        };
        if state["revision"].as_u64().unwrap_or(0) <= self.snapshot.confirmed_goal_revision {
            return;
        }
        let same = state["targets"]
            .as_array()
            .is_some_and(|targets| targets.iter().any(|current| current == target));
        if foreign || !same {
            self.snapshot.confirmed_target_superseded = true;
            self.owns_motion = false;
        }
    }
    async fn request_routes(&mut self) -> Result<()> {
        for slot in ["preview", "active_goal"] {
            let Some(reference) = self
                .snapshot
                .interaction
                .as_ref()
                .and_then(|s| s[slot]["route_ref"].as_object())
                .cloned()
            else {
                continue;
            };
            let reference = Value::Object(reference);
            ensure!(
                reference["epoch"].as_str()
                    == self.snapshot.hello.as_ref().map(|h| h.bulk_epoch.as_str()),
                "Route epoch mismatch"
            );
            let key = serde_json::to_string(&reference)?;
            if self.route_requests.get(slot) == Some(&reference) {
                if let Some(route) = self
                    .routes
                    .get(&key)
                    .filter(|r| r.parts > 0 && r.next == r.parts)
                    && let Some(state) = self.snapshot.interaction.as_mut()
                {
                    state[slot]["path_poses"] = json!(route.points);
                }
                continue;
            }
            self.route_requests.insert(slot.into(), reference.clone());
            // Independent TCP lanes can deliver the asset before its control
            // reference. Never discard an already-received prefix here.
            self.ensure_route(&reference)?;
            if let Some(route) = self
                .routes
                .get(&key)
                .filter(|r| r.parts > 0 && r.next == r.parts)
            {
                if let Some(state) = self.snapshot.interaction.as_mut() {
                    state[slot]["path_poses"] = json!(route.points);
                }
                continue;
            }
            let mut request = reference;
            request["type"] = json!("bulk_get");
            request["kind"] = json!("route");
            // Bulk congestion must not consume the control lease or delay Stop.
            tokio::time::timeout(Duration::from_millis(20), send(&mut self.bulk, request))
                .await??;
        }
        Ok(())
    }
    fn ensure_route(&mut self, reference: &Value) -> Result<String> {
        ensure!(
            reference["epoch"].as_str()
                == self.snapshot.hello.as_ref().map(|h| h.bulk_epoch.as_str()),
            "Bulk route epoch mismatch"
        );
        for field in ["id", "revision"] {
            ensure!(
                reference[field]
                    .as_str()
                    .is_some_and(|s| !s.is_empty() && s.len() <= 512),
                "Invalid bulk route identity"
            );
        }
        let key = serde_json::to_string(reference)?;
        if !self.routes.contains_key(&key) {
            // Two current navigation slots plus two early revisions, never an
            // unbounded cache of unsolicited route references.
            if self.routes.len() >= 4 {
                let victim = self
                    .routes
                    .iter()
                    .filter(|(_, r)| !self.route_requests.values().any(|v| v == &r.reference))
                    .min_by_key(|(_, r)| r.order)
                    .map(|(k, _)| k.clone())
                    .context("Bulk route cache admission exhausted")?;
                self.routes.remove(&victim);
            }
            self.serial += 1;
            self.routes.insert(
                key.clone(),
                Route {
                    reference: reference.clone(),
                    parts: 0,
                    next: 0,
                    points: Vec::new(),
                    bytes: 0,
                    records: Vec::new(),
                    order: self.serial,
                },
            );
        }
        Ok(key)
    }
    fn bulk_record(&mut self, record: Value) -> Result<()> {
        if record["type"] != "bulk_record" || record["kind"] != "route" {
            return Ok(());
        }
        let reference =
            json!({"epoch":record["epoch"],"id":record["id"],"revision":record["revision"]});
        let part = record["part"].as_u64().context("Missing route part")? as usize;
        let parts = record["parts"].as_u64().context("Missing route parts")? as usize;
        let key = serde_json::to_string(&reference)?;
        // A tail of an evicted, never-advertised old revision is expendable.
        if part > 0 && !self.routes.contains_key(&key) {
            return Ok(());
        }
        self.ensure_route(&reference)?;
        let route = self.routes.get_mut(&key).unwrap();
        ensure!(
            parts > 0
                && parts <= 4096
                && part < parts
                && (route.parts == 0 || route.parts == parts),
            "Invalid bulk route framing"
        );
        // ARModule pushes referenced immutable assets automatically. A fallback
        // bulk_get racing that completed push can legitimately replay the asset.
        // Identical already-seen parts are idempotent; conflicting content is not.
        if part < route.next {
            ensure!(
                route.records.get(part) == Some(&record),
                "Conflicting immutable bulk route part"
            );
            return Ok(());
        }
        ensure!(part == route.next, "Out-of-order bulk route part");
        route.parts = parts;
        route.next += 1;
        route.records.push(record.clone());
        route.bytes += serde_json::to_vec(&record)?.len();
        ensure!(
            route.bytes <= 16_777_216,
            "Bulk route exceeds protocol asset budget"
        );
        if let Some(points) = record["data"]["points"].as_array() {
            ensure!(
                points.iter().all(|p| finite_array(p, 4)),
                "Invalid route point"
            );
            route.points.extend(points.iter().cloned());
        }
        if route.next == route.parts
            && let Some(state) = self.snapshot.interaction.as_mut()
        {
            for slot in ["preview", "active_goal"] {
                if state[slot]["route_ref"] == reference {
                    state[slot]["path_poses"] = json!(route.points);
                }
            }
        }
        Ok(())
    }
}
fn orientation(yaw: f64) -> [f64; 4] {
    [0., 0., (yaw / 2.).sin(), (yaw / 2.).cos()]
}
fn finite_array(value: &Value, count: usize) -> bool {
    value.as_array().is_some_and(|a| {
        a.len() == count && a.iter().all(|v| v.as_f64().is_some_and(f64::is_finite))
    })
}

#[cfg(test)]
mod framing_tests {
    use super::*;

    #[test]
    fn newline_records_survive_frame_splits_and_preserve_partial_tail() {
        let mut pending = String::new();
        assert!(records("{\"type\":\"st", &mut pending).unwrap().is_empty());
        let messages = records("ate\"}\n{\"type\":\"pose\"}\n{\"ty", &mut pending).unwrap();
        assert_eq!(
            messages,
            vec![json!({"type":"state"}), json!({"type":"pose"})]
        );
        assert_eq!(pending, "{\"ty");
        assert_eq!(
            records("pe\":\"state\"}\n", &mut pending).unwrap(),
            vec![json!({"type":"state"})]
        );
        assert!(pending.is_empty());
    }

    #[test]
    fn malformed_and_unbounded_records_fail_closed() {
        assert!(records("[]\n", &mut String::new()).is_err());
        assert!(records(&" ".repeat(16385), &mut String::new()).is_err());
        assert!(records(&"{}\n".repeat(33), &mut String::new()).is_err());
    }

    #[test]
    fn high_precision_bulk_record_uses_transport_budget_independently_of_controls() {
        let points = vec![
            [
                1.2345678901234567,
                -2.345678901234567,
                3.456789012345678,
                0.1234567890123456
            ];
            256
        ];
        let text = json!({"type":"bulk_record","data":{"points":points}}).to_string() + "\n";
        assert!(text.len() > 16_384 && text.len() < 65_536);
        assert!(records(&text, &mut String::new()).is_err());
        let bulk = records_with_limit(&text, &mut String::new(), 65_536).unwrap();
        assert_eq!(bulk[0]["data"]["points"].as_array().unwrap().len(), 256);
    }
}
