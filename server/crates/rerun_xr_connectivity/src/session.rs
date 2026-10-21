//! Task-scoped WS lifetime: admission is held through upgrade and every source query.
use crate::{
    credentials::secret_matches,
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
pub fn authorize(token: &str, identity: Option<&Value>, legacy_token: &str) -> bool {
    CURRENT
        .try_with(|current| {
            if let Some(host) = &current.gate.host {
                let Some(identity) = identity.and_then(Value::as_object) else {
                    return false;
                };
                let Some(server) = identity.get("server_id").and_then(Value::as_str) else {
                    return false;
                };
                let Some(source) = identity.get("source_id").and_then(Value::as_str) else {
                    return false;
                };
                let Some(fp) = identity.get("certificate_sha256").and_then(Value::as_str) else {
                    return false;
                };
                secret_matches(&host.credentials().identity.certificate_sha256, fp)
                    && host.credentials().authorizes(token, server, source)
            } else {
                secret_matches(legacy_token, token)
            }
        })
        .unwrap_or_else(|_| secret_matches(legacy_token, token))
}
pub fn identity() -> Value {
    CURRENT
        .try_with(|current| {
            current
                .gate
                .host
                .as_ref()
                .map(|host| {
                    serde_json::to_value(&host.credentials().identity).unwrap_or(Value::Null)
                })
                .unwrap_or(Value::Null)
        })
        .unwrap_or(Value::Null)
}
pub fn authenticated(name: &str) -> Result<()> {
    CURRENT
        .try_with(|current| current.registration.authenticate(name))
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
    use crate::credentials::RunCredentials;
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
    async fn secure_hello_binds_token_run_source_leaf_and_keeps_status_task_local() -> Result<()> {
        let run = RunCredentials::new("rrd:source-a", b"actual-leaf", None)?;
        let host = Host::new(run.clone(), "Host".into(), "127.0.0.1", 9880, 9881)?;
        let gate = SessionGate::new(Some(host), CancellationToken::new());
        gate.scope(async {
            let public = serde_json::to_value(&run.identity)?;
            assert!(authorize(run.token().expose(), Some(&public), "unused"));
            assert!(!authorize("wrong", Some(&public), "unused"));
            assert!(!authorize(run.token().expose(), None, "unused"));
            for field in ["source_id", "server_id", "certificate_sha256"] {
                let mut wrong = public.clone();
                wrong[field] = Value::String("00".repeat(32));
                assert!(!authorize(run.token().expose(), Some(&wrong), "unused"));
            }
            assert_eq!(identity(), public);
            authenticated("PICO <script>")?;
            publish(&serde_json::json!({"type":"scene","entities":[]}))?;
            assert_eq!(gate.status().summary()?.clients[0].name, "PICO <script>");
            Ok(())
        })
        .await?;
        assert!(identity().is_null());
        assert_eq!(gate.status().summary()?.status_bytes, 0);
        Ok(())
    }
}
