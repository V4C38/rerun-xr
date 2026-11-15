//! Plain LAN connection information and local read-only status.
use crate::{credentials::RunIdentity, qr, status::StatusRegistry};
use anyhow::{Result, ensure};
use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::StatusCode,
    response::{Html, IntoResponse, Response},
    routing::get,
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::sync::{Arc, Mutex};
#[derive(Clone)]
pub struct Host {
    inner: Arc<Inner>,
}
struct Inner {
    run: RunIdentity,
    pin: Mutex<Option<String>>,
    status: Arc<StatusRegistry>,
    name: String,
    qr_svg: String,
    qr_uri: String,
    discovery: Mutex<Option<String>>,
    relay: Mutex<Option<String>>,
}
impl Host {
    pub fn new(
        run: RunIdentity,
        name: String,
        advertised_host: &str,
        port: u16,
        _status_port: u16,
    ) -> Result<Self> {
        ensure!(
            !name.is_empty() && name.len() <= 96 && !name.chars().any(char::is_control),
            "Invalid host name"
        );
        let uri = run.qr(advertised_host, port)?;
        Ok(Self {
            inner: Arc::new(Inner {
                run,
                pin: Mutex::new(None),
                status: Arc::new(StatusRegistry::default()),
                name,
                qr_svg: qr::svg(&uri)?,
                qr_uri: uri,
                discovery: Mutex::new(None),
                relay: Mutex::new(Some("Getting PIN…".into())),
            }),
        })
    }
    pub fn retain_network_lease(&self, lease: Arc<dyn Send + Sync>) {
        self.inner.status.retain_network_lease(lease);
    }
    pub fn qr_uri(&self) -> &str {
        &self.inner.qr_uri
    }
    pub fn run(&self) -> &RunIdentity {
        &self.inner.run
    }
    pub fn status(&self) -> &Arc<StatusRegistry> {
        &self.inner.status
    }
    pub fn pin(&self) -> Result<Option<String>> {
        Ok(self
            .inner
            .pin
            .lock()
            .map_err(|_| anyhow::anyhow!("PIN status unavailable"))?
            .clone())
    }
    pub fn set_pin(&self, pin: String) -> Result<()> {
        ensure!(
            pin.len() == 6 && pin.bytes().all(|b| b.is_ascii_digit()),
            "Invalid locator PIN"
        );
        *self
            .inner
            .pin
            .lock()
            .map_err(|_| anyhow::anyhow!("PIN status unavailable"))? = Some(pin);
        Ok(())
    }
    pub fn clear_pin(&self) {
        if let Ok(mut p) = self.inner.pin.lock() {
            *p = None;
        }
    }
    pub fn discovery_reason(&self, reason: Option<String>) {
        if let Ok(mut v) = self.inner.discovery.lock() {
            *v = reason;
        }
    }
    pub fn relay_reason(&self, reason: Option<String>) {
        if let Ok(mut v) = self.inner.relay.lock() {
            *v = reason;
        }
    }
    pub fn remote_router(&self) -> Router {
        Router::new()
            .route("/connect/info", get(info))
            .with_state(self.clone())
    }
    pub fn status_router(&self) -> Router {
        Router::new()
            .route("/", get(page))
            .route("/api/status", get(status))
            .route("/api/qr.svg", get(code))
            .route("/api/clients/{id}/rates", get(rates))
            .with_state(self.clone())
    }
}
async fn info(State(host): State<Host>) -> Json<Value> {
    Json(
        json!({"protocol":"rerun-xr/1","identity":host.inner.run.identity,"name":host.inner.name,"uri":host.qr_uri()}),
    )
}
type ApiResult = std::result::Result<Json<Value>, ApiError>;
struct ApiError(anyhow::Error);
impl<E: Into<anyhow::Error>> From<E> for ApiError {
    fn from(e: E) -> Self {
        Self(e.into())
    }
}
impl IntoResponse for ApiError {
    fn into_response(self) -> Response {
        (
            StatusCode::BAD_REQUEST,
            Json(json!({"error":"status_failed","message":self.0.to_string()})),
        )
            .into_response()
    }
}
async fn status(State(host): State<Host>) -> ApiResult {
    Ok(Json(
        json!({"identity":host.inner.run.identity,"name":host.inner.name,"pin":host.pin()?,"summary":host.inner.status.summary()?,"discovery_reason":host.inner.discovery.lock().ok().and_then(|v|v.clone()),"relay_reason":host.inner.relay.lock().ok().and_then(|v|v.clone())}),
    ))
}
async fn code(State(host): State<Host>) -> impl IntoResponse {
    (
        [("content-type", "image/svg+xml")],
        host.inner.qr_svg.clone(),
    )
}
async fn page() -> Html<&'static str> {
    Html(include_str!("status.html"))
}
#[derive(Deserialize)]
struct RateQuery {
    #[serde(default)]
    offset: usize,
    #[serde(default = "page_size")]
    limit: usize,
}
fn page_size() -> usize {
    64
}
async fn rates(
    State(host): State<Host>,
    Path(id): Path<u64>,
    Query(query): Query<RateQuery>,
) -> ApiResult {
    Ok(Json(serde_json::to_value(host.inner.status.rates(
        id,
        query.offset,
        query.limit,
    )?)?))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[tokio::test]
    async fn qr_is_a_plain_locator_and_no_local_pin_is_invented() -> Result<()> {
        let h = Host::new(
            RunIdentity::new("test")?,
            "Host".into(),
            "192.168.0.101",
            9880,
            9881,
        )?;
        assert_eq!(h.qr_uri(), "rerun-xr://192.168.0.101:9880");
        assert_eq!(h.pin()?, None);
        h.set_pin("123456".into())?;
        assert_eq!(h.pin()?.as_deref(), Some("123456"));
        h.clear_pin();
        assert_eq!(h.pin()?, None);
        Ok(())
    }
}
