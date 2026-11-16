//! Task-scoped WS lifetime: admission is held through upgrade and every source query.
use crate::{
    host::Host,
    status::{ClientRegistration, StatusRegistry},
};
use anyhow::{Result, ensure};
use serde_json::Value;
use std::{
    future::Future,
    sync::Arc,
    time::{Duration, Instant},
};
use tokio_util::sync::CancellationToken;

#[derive(Clone)]
pub struct SessionGate {
    host: Option<Host>,
    status: Arc<StatusRegistry>,
    cancel: CancellationToken,
}
struct Context {
    gate: SessionGate,
    registration: ClientRegistration,
}
tokio::task_local! {static CURRENT:Context;}
impl SessionGate {
    pub fn new(host: Option<Host>, cancel: CancellationToken) -> Self {
        let status = host
            .as_ref()
            .map(|host| host.status().clone())
            .unwrap_or_default();
        Self {
            host,
            status,
            cancel,
        }
    }
    pub fn retain_network_lease(&self, lease: Arc<dyn Send + Sync>) {
        if let Some(host) = &self.host {
            host.retain_network_lease(lease);
        }
    }
    pub fn host(&self) -> Option<&Host> {
        self.host.as_ref()
    }
    pub fn status(&self) -> &Arc<StatusRegistry> {
        &self.status
    }
    pub async fn scope<T>(&self, operation: impl Future<Output = Result<T>>) -> Result<T> {
        let registration = self.status.acquire()?;
        CURRENT
            .scope(
                Context {
                    gate: self.clone(),
                    registration,
                },
                operation,
            )
            .await
    }
    pub fn cancel(&self) {
        self.cancel.cancel();
    }
    /// stop_all is called by the adapter owner before this method; the actor is joined after.
    pub async fn drain(&self, limit: Duration) -> Result<()> {
        self.cancel.cancel();
        let deadline = Instant::now() + limit;
        loop {
            if self.status.active_count()? == 0 {
                return Ok(());
            }
            ensure!(Instant::now() < deadline, "WebSocket drain timed out");
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    }
}
pub fn identity() -> Value {
    CURRENT
        .try_with(|current| {
            current
                .gate
                .host
                .as_ref()
                .map(|host| serde_json::to_value(&host.run().identity).unwrap_or(Value::Null))
                .unwrap_or(Value::Null)
        })
        .unwrap_or(Value::Null)
}
pub fn connected(name: &str) -> Result<()> {
    CURRENT
        .try_with(|current| current.registration.connect(name))
        .unwrap_or(Ok(()))
}
pub fn publish(frame: &Value) -> Result<()> {
    CURRENT
        .try_with(|current| {
            if current.gate.host.is_some() {
                current
                    .registration
                    .sink()
                    .publish(std::slice::from_ref(frame), Instant::now())
            } else {
                Ok(())
            }
        })
        .unwrap_or(Ok(()))
}
pub fn admission_failure(limit: u64, resident: u64, requested: u64) -> Result<()> {
    CURRENT
        .try_with(|current| {
            if current.gate.host.is_none() {
                return Ok(());
            }
            current
                .registration
                .sink()
                .admission(crate::status::Admission::new(
                    limit,
                    resident,
                    requested,
                    crate::NETWORK_MEMORY_ALLOWANCE,
                ))
        })
        .unwrap_or(Ok(()))
}
pub fn is_shutting_down() -> bool {
    CURRENT
        .try_with(|current| current.gate.cancel.is_cancelled())
        .unwrap_or(false)
}
pub async fn cancelled() {
    let token = CURRENT.try_with(|current| current.gate.cancel.clone());
    match token {
        Ok(token) => token.cancelled().await,
        Err(_) => std::future::pending::<()>().await,
    }
}
pub fn hello_timeout() -> Duration {
    CURRENT
        .try_with(|current| {
            if current.gate.host.is_some() {
                Duration::from_secs(5)
            } else {
                Duration::from_secs(60)
            }
        })
        .unwrap_or(Duration::from_secs(60))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[tokio::test]
    async fn upgraded_sessions_hold_admission_and_cancel_before_bounded_drain() -> Result<()> {
        let gate = SessionGate::new(None, CancellationToken::new());
        let mut jobs = Vec::new();
        for _ in 0..16 {
            let worker = gate.clone();
            jobs.push(tokio::spawn(async move {
                worker
                    .scope(async {
                        cancelled().await;
                        Ok(())
                    })
                    .await
            }));
        }
        let deadline = Instant::now() + Duration::from_secs(2);
        while gate.status().active_count()? < 16 {
            ensure!(Instant::now() < deadline, "admission did not start");
            tokio::task::yield_now().await;
        }
        assert!(gate.scope(async { Ok(()) }).await.is_err());
        gate.cancel();
        for task in jobs {
            task.await??;
        }
        gate.drain(Duration::from_millis(50)).await?;
        assert_eq!(gate.status().active_count()?, 0);
        Ok(())
    }
    #[tokio::test]
    async fn plain_hello_keeps_functional_identity_and_status_task_local() -> Result<()> {
        let run = crate::credentials::RunIdentity::new("rrd:source-a")?;
        let host = Host::new(run.clone(), "Host".into(), "127.0.0.1", 9880, 9881)?;
        let gate = SessionGate::new(Some(host), CancellationToken::new());
        gate.scope(async {
            assert_eq!(identity(), serde_json::to_value(&run.identity)?);
            connected("PICO")?;
            publish(&serde_json::json!({"type":"scene","entities":[]}))?;
            assert_eq!(gate.status().summary()?.clients[0].name, "PICO");
            Ok(())
        })
        .await?;
        assert!(identity().is_null());
        assert_eq!(gate.status().summary()?.status_bytes, 0);
        Ok(())
    }
}
