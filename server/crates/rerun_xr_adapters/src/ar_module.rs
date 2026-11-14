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

#[derive(Clone, Debug, Default, Serialize)]
pub struct Snapshot {
    pub connected: bool,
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
    /// Only acknowledges transport delivery. Physical stationarity needs new observations.
    pub async fn stop(&self) -> Result<()> {
        self.priority(Priority::Stop).await
    }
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
