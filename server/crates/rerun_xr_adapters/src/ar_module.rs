//! Computer-local ARModule v2 client. A delivered Stop is not a measured stop.
//! Each instance has its own server identity; goals are never replayed after loss.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{sync::Arc, time::Duration};
use tokio::sync::{mpsc, oneshot, watch};

#[cfg(test)]
mod tests;
mod transport;

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum FailureCode {
    ActorClosed,
    QueueFull,
    QueueClosed,
}
#[derive(Clone, Debug, Serialize)]
pub struct Failure {
    pub code: FailureCode,
    pub message: String,
}
impl std::fmt::Display for Failure {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{:?}: {}", self.code, self.message)
    }
}
impl std::error::Error for Failure {}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Robot {
    pub display_name: String,
    pub body_bounds_m: [f64; 3],
    pub footprint_m: [f64; 2],
    pub base_height_m: f64,
    pub odom_scale_correction_factor: f64,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Hello {
    pub protocol_version: u64,
    pub client_id: String,
    pub odom_reference_id: String,
    pub bulk_epoch: String,
    pub robot: Robot,
    pub capabilities: Value,
    pub localization: Value,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct SafetyState {
    pub stopped: bool,
    pub can_resume: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub stop_id: Option<String>,
}
impl SafetyState {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            !self.can_resume || self.stopped,
            "Unlatched safety cannot advertise Resume"
        );
        ensure!(
            if self.stopped {
                self.stop_id
                    .as_ref()
                    .is_some_and(|id| !id.trim().is_empty() && id.len() <= 128)
            } else {
                self.stop_id.is_none()
            },
            "Invalid canonical safety stop identity"
        );
        Ok(())
    }
}
#[derive(Clone, Debug, Default, Serialize)]
pub struct Snapshot {
    pub connected: bool,
    /// Actor-ordered ownership, including confirmation whose delivery/outcome is uncertain.
    pub owns_motion: bool,
    /// Monotonic own submission, used only to deduplicate fallback retirement.
    pub motion_sequence: u64,
    /// Canonical AR destination submitted before transport delivery is known.
    pub submitted_pose: Option<[f64; 4]>,
    pub hello: Option<Hello>,
    pub interaction: Option<Value>,
    /// Retains execution admission evidence across coalesced watch updates.
    pub last_active_goal: Option<Value>,
    pub last_active_goal_revision: u64,
    /// First matching committed goal after this controller's accepted confirmation.
    /// Retained across later shared goals and watch coalescing until the next confirm.
    pub confirmed_goal: Option<Value>,
    pub confirmed_goal_revision: u64,
    pub confirmed_target: Option<Value>,
    /// Retains observed controller/target supersession across coalesced updates.
    pub confirmed_target_superseded: bool,
    pub nav: Option<Value>,
    /// Optional upstream extension. Absence preserves legacy protocol-v2 behavior.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub safety: Option<SafetyState>,
    /// Local ordered receipt counter, never an upstream revision or permission token.
    pub safety_sequence: u64,
    /// Local ordered-stream receipt counter, not an upstream goal identity.
    pub nav_sequence: u64,
    pub pose: Option<Value>,
    pub candidate_id: Option<String>,
    /// Exact correlated v2 result; its revision is the execution-admission baseline.
    pub last_confirmation: Option<Value>,
    pub error: Option<String>,
    pub failure: Option<Failure>,
    pub generation: u64,
}

type Reply = oneshot::Sender<Result<()>>;
enum Command {
    Candidate {
        id: String,
        source: String,
        pose: [f64; 4],
        generation: u64,
        ttl: Duration,
        reply: Reply,
    },
    Confirm {
        id: String,
        generation: u64,
        reply: Reply,
    },
}
enum Priority {
    Cancel(Reply),
    Snapshot(Reply),
    Resume {
        epoch: String,
        stop_id: String,
        valid: Arc<dyn Fn() -> bool + Send + Sync>,
        reply: Reply,
    },
    RetireOwned(Reply),
    Stop(Reply),
    Shutdown(Reply),
}
struct Handle {
    commands: mpsc::Sender<Command>,
    priority: mpsc::Sender<Priority>,
    state: watch::Receiver<Snapshot>,
}

/// Clones refer to one logical controller. Last-handle drop cancels its draft and
/// requests Stop only for its own submitted motion; passive observers do not stop peers.
#[derive(Clone)]
pub struct Client(Arc<Handle>);
impl Client {
    /// Explicit opt-in. Plain WebSocket stays on this computer; XR uses its secure connection.
    pub async fn connect(url: &str, client_name: &str) -> Result<Self> {
        ensure!(
            !client_name.is_empty() && client_name.len() <= 256,
            "Invalid XR identity"
        );
        transport::connect(url, client_name).await
    }
    pub fn subscribe(&self) -> watch::Receiver<Snapshot> {
        self.0.state.clone()
    }
    pub fn snapshot(&self) -> Snapshot {
        self.0.state.borrow().clone()
    }

    /// Pose is ARModule odometry [x,y,z,yaw], already corrected exactly once by the caller.
    /// Completes only after acquisition and planning release. Never executes navigation.
    pub async fn candidate(
        &self,
        id: &str,
        source_id: &str,
        pose: [f64; 4],
        session_generation: u64,
        ttl: Duration,
    ) -> Result<()> {
        ensure!(
            !id.is_empty() && id.len() <= 256 && !source_id.is_empty() && source_id.len() <= 256,
            "Invalid candidate identity"
        );
        ensure!(pose.iter().all(|n| n.is_finite()), "Nonfinite destination");
        ensure!(
            !ttl.is_zero() && ttl <= Duration::from_secs(30),
            "Candidate lifetime must be in (0,30] seconds"
        );
        let (reply, result) = oneshot::channel();
        self.0
            .commands
            .try_send(Command::Candidate {
                id: id.into(),
                source: source_id.into(),
                pose,
                generation: session_generation,
                ttl,
                reply,
            })
            .map_err(|e| self.queue_failure(matches!(e, mpsc::error::TrySendError::Full(_))))?;
        receive(result).await
    }
    /// Single use: the actor consumes the candidate before writing this command.
    pub async fn confirm(&self, id: &str, session_generation: u64) -> Result<()> {
        let (reply, result) = oneshot::channel();
        self.0
            .commands
            .try_send(Command::Confirm {
                id: id.into(),
                generation: session_generation,
                reply,
            })
            .map_err(|e| self.queue_failure(matches!(e, mpsc::error::TrySendError::Full(_))))?;
        receive(result).await
    }
    pub async fn cancel(&self) -> Result<()> {
        self.priority(Priority::Cancel).await
    }
    /// Read an ordered server snapshot without acquiring authority or retiring a draft.
    pub async fn refresh_snapshot(&self) -> Result<Snapshot> {
        self.priority(Priority::Snapshot).await?;
        Ok(self.snapshot())
    }
    /// Explicit operator action. Sends once after fresh canonical validation and
    /// resolves only after a new safety state confirms that the latch was cleared.
    pub async fn resume(&self, epoch: &str, stop_id: &str) -> Result<()> {
        ensure!(
            [epoch, stop_id]
                .iter()
                .all(|id| !id.trim().is_empty() && id.len() <= 128),
            "Resume requires canonical epoch and stop identity"
        );
        self.resume_guarded(epoch, stop_id, Arc::new(|| true)).await
    }
    pub async fn resume_guarded(
        &self,
        epoch: &str,
        stop_id: &str,
        valid: Arc<dyn Fn() -> bool + Send + Sync>,
    ) -> Result<()> {
        ensure!(
            [epoch, stop_id]
                .iter()
                .all(|id| !id.trim().is_empty() && id.len() <= 128),
            "Resume requires canonical epoch and stop identity"
        );
        self.priority(|reply| Priority::Resume {
            epoch: epoch.into(),
            stop_id: stop_id.into(),
            valid,
            reply,
        })
        .await
    }
    /// Retire only this controller's draft/motion on source or view changes.
    /// Keeps the connection alive and never deliberately stops a known foreign goal.
    pub async fn retire_owned(&self) -> Result<()> {
        self.priority(Priority::RetireOwned).await
    }
    /// Only acknowledges transport delivery. Physical stationarity needs new observations.
    pub async fn stop(&self) -> Result<()> {
        self.priority(Priority::Stop).await
    }
    /// Close this controller: cancel its draft and Stop only its own motion.
    /// Use stop() explicitly when a global Emergency Stop is intended.
    pub async fn shutdown(&self) -> Result<()> {
        self.priority(Priority::Shutdown).await
    }
    fn queue_failure(&self, full: bool) -> anyhow::Error {
        let failure = if full {
            Failure {
                code: FailureCode::QueueFull,
                message: "ARModule command admission queue full".into(),
            }
        } else {
            self.snapshot().failure.unwrap_or_else(|| Failure {
                code: FailureCode::QueueClosed,
                message: "ARModule control actor unavailable".into(),
            })
        };
        anyhow::Error::new(failure)
    }
    async fn priority(&self, make: impl FnOnce(Reply) -> Priority) -> Result<()> {
        let (reply, result) = oneshot::channel();
        tokio::time::timeout(
            Duration::from_millis(250),
            self.0.priority.send(make(reply)),
        )
        .await
        .map_err(|_| anyhow::anyhow!("ARModule priority queue stalled"))?
        .map_err(|_| self.queue_failure(false))?;
        receive(result).await
    }
}
async fn receive(result: oneshot::Receiver<Result<()>>) -> Result<()> {
    tokio::time::timeout(Duration::from_secs(5), result)
        .await
        .map_err(|_| anyhow::anyhow!("ARModule command timeout; command is not retried"))?
        .map_err(|_| anyhow::anyhow!("ARModule disconnected"))?
}
