//! Public pairing routes release no credential until trusted loopback approval.
use crate::{
    credentials::{RunCredentials, random_hex, secret_matches},
    pairing::{Begin, Grant, Pairing},
    qr,
    status::StatusRegistry,
    transport::Peer,
};
use anyhow::{Result, ensure};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
fn compact_hex(value: &str) -> Result<String> {
    let bytes = (0..value.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&value[i..i + 2], 16))
        .collect::<std::result::Result<Vec<_>, _>>()?;
    Ok(URL_SAFE_NO_PAD.encode(bytes))
}
use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, Path, Query, Request, State},
    http::{
        StatusCode,
        header::{HeaderName, HeaderValue},
    },
    middleware::{self, Next},
    response::{Html, IntoResponse, Response},
    routing::{get, post},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    sync::{Arc, Mutex},
    time::Instant,
};
#[derive(Clone)]
pub struct Host {
    inner: Arc<Inner>,
}
struct Inner {
    pub run: RunCredentials,
    pairing: Mutex<Pairing>,
    pin: Mutex<String>,
    pub status: Arc<StatusRegistry>,
    name: String,
    csrf: String,
    status_port: u16,
    qr_svg: String,
    qr_uri: String,
    qr_capability: String,
    qr_credentials: String,
    qr_attempts: Mutex<(Instant, u32)>,
    discovery: Mutex<Option<String>>,
    relay: Mutex<Option<String>>,
}
impl Host {
    pub fn new(
        run: RunCredentials,
        name: String,
        advertised_host: &str,
        port: u16,
        status_port: u16,
    ) -> Result<Self> {
        ensure!(
            !name.is_empty()
                && name.len() <= 96
                && !name.chars().any(char::is_control)
                && status_port != 0,
            "Invalid host status metadata"
        );
        let random = random_hex::<4>()?;
        let pin = format!("{:06}", u32::from_str_radix(&random, 16)? % 1_000_000);
        let mut pairing = Pairing::new(run.clone(), Instant::now());
        pairing.set_pin(Some(pin.clone()))?;
        let uri = run.qr(advertised_host, port)?;
        let qr_capability = random_hex::<16>()?;
        let mut compact = url::Url::parse(&uri)?;
        compact.set_path("/q");
        compact.set_query(None);
        compact
            .query_pairs_mut()
            .append_pair("c", &compact_hex(&qr_capability)?)
            .append_pair("fp", &compact_hex(&run.identity.certificate_sha256)?);
        Ok(Self {
            inner: Arc::new(Inner {
                run,
                pairing: Mutex::new(pairing),
                pin: Mutex::new(pin),
                status: Arc::new(StatusRegistry::default()),
                name,
                csrf: random_hex::<32>()?,
                status_port,
                qr_svg: qr::svg(compact.as_str())?,
                qr_uri: compact.into(),
                qr_capability,
                qr_credentials: uri,
                qr_attempts: Mutex::new((Instant::now(), 0)),
                discovery: Mutex::new(None),
                relay: Mutex::new(None),
            }),
        })
    }
    /// One process-wide reservation follows every HTTP/WS clone until its bytes retire.
    pub fn retain_network_lease(&self, lease: Arc<dyn Send + Sync>) {
        self.inner.status.retain_network_lease(lease);
    }
    pub fn qr_uri(&self) -> &str {
        &self.inner.qr_uri
    }
    pub fn credentials(&self) -> &RunCredentials {
        &self.inner.run
    }
    pub fn status(&self) -> &Arc<StatusRegistry> {
        &self.inner.status
    }
    pub fn pin(&self) -> Result<String> {
        Ok(self
            .inner
            .pin
            .lock()
            .map_err(|_| anyhow::anyhow!("Pairing status poisoned"))?
            .clone())
    }
    pub fn set_pin(&self, pin: String) -> Result<()> {
        self.inner
            .pairing
            .lock()
            .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
            .set_pin(Some(pin.clone()))?;
        *self
            .inner
            .pin
            .lock()
            .map_err(|_| anyhow::anyhow!("Pairing status poisoned"))? = pin;
        Ok(())
    }
    pub fn discovery_reason(&self, reason: Option<String>) {
        if let Ok(mut target) = self.inner.discovery.lock() {
            *target = reason.map(|s| s.chars().take(256).collect());
        }
    }
    pub fn relay_reason(&self, reason: Option<String>) {
        if let Ok(mut target) = self.inner.relay.lock() {
            *target = reason.map(|s| s.chars().take(256).collect());
        }
    }
    pub fn remote_router(&self) -> Router {
        Router::new()
            .route("/connect/info", get(info))
            .route("/pair/qr", post(resolve_qr))
            .route("/pair/challenges", post(begin))
            .route("/pair/requests", post(begin_request))
            .route("/pair/challenges/{id}/reveal", post(reveal))
            .route("/pair/challenges/{id}/poll", post(poll))
            .layer(DefaultBodyLimit::max(8192))
            .layer(middleware::from_fn(no_store))
            .with_state(self.clone())
    }
    pub fn status_router(&self) -> Router {
        Router::new()
            .route("/", get(page))
            .route("/api/status", get(status))
            .route("/api/qr.svg", get(code))
            .route("/api/clients/{id}/rates", get(rates))
            .route("/api/pair/{id}/approve", post(approve))
            .route("/api/pair/{id}/reject", post(reject))
            .layer(DefaultBodyLimit::max(8192))
            .layer(middleware::from_fn_with_state(self.clone(), local_guard))
            .with_state(self.clone())
    }
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct QrResolve {
    code: String,
}
async fn resolve_qr(State(host): State<Host>, Json(request): Json<QrResolve>) -> ApiResult {
    {
        let mut attempts = host
            .inner
            .qr_attempts
            .lock()
            .map_err(|_| anyhow::anyhow!("Pairing unavailable"))?;
        if attempts.0.elapsed().as_secs() >= 60 {
            *attempts = (Instant::now(), 0);
        }
        if attempts.1 >= 30 {
            return Err(anyhow::anyhow!("Pairing busy").into());
        }
        attempts.1 += 1;
    }
    if request.code.len() != 32 || !secret_matches(&request.code, &host.inner.qr_capability) {
        return Err(anyhow::anyhow!("Pairing code expired").into());
    }
    Ok(Json(json!({"uri":host.inner.qr_credentials})))
}
async fn info(State(host): State<Host>) -> Json<Value> {
    Json(
        json!({"protocol":"rerun-xr/1","identity":host.inner.run.identity,"name":host.inner.name,"pairing":"host_confirmation","direct_pairing":true,"version":1}),
    )
}
type ApiResult = std::result::Result<Json<Value>, ApiError>;
struct ApiError(anyhow::Error);
impl<E: Into<anyhow::Error>> From<E> for ApiError {
    fn from(error: E) -> Self {
        Self(error.into())
    }
}
impl IntoResponse for ApiError {
    fn into_response(self) -> Response {
        let text = self.0.to_string();
        let status = if text.contains("Too many")
            || text.contains("busy")
            || text.contains("full")
            || text.contains("peer limit")
        {
            StatusCode::TOO_MANY_REQUESTS
        } else if text.contains("expired") || text.contains("consumed") {
            StatusCode::GONE
        } else if text.contains("PIN unavailable") || text.contains("nonce is invalid") {
            StatusCode::UNAUTHORIZED
        } else {
            StatusCode::BAD_REQUEST
        };
        let mut response = (
            status,
            Json(json!({"error":"pairing_failed","message":text})),
        )
            .into_response();
        if status == StatusCode::TOO_MANY_REQUESTS {
            response
                .headers_mut()
                .insert("retry-after", HeaderValue::from_static("60"));
        }
        response
    }
}
async fn begin(
    State(host): State<Host>,
    axum::Extension(Peer(peer)): axum::Extension<Peer>,
    Json(request): Json<Begin>,
) -> ApiResult {
    let value = host
        .inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .begin(peer.ip(), request, Instant::now())?;
    Ok(Json(serde_json::to_value(value)?))
}
async fn begin_request(
    State(host): State<Host>,
    axum::Extension(Peer(peer)): axum::Extension<Peer>,
    Json(request): Json<Begin>,
) -> ApiResult {
    let value = host
        .inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .begin_request(peer.ip(), request, Instant::now())?;
    Ok(Json(serde_json::to_value(value)?))
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Nonce {
    client_nonce: String,
}
async fn reveal(
    State(host): State<Host>,
    Path(id): Path<String>,
    Json(request): Json<Nonce>,
) -> ApiResult {
    ensure_id(&id)?;
    let value = host
        .inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .reveal(&id, &request.client_nonce, Instant::now())?;
    Ok(Json(serde_json::to_value(value)?))
}
async fn poll(
    State(host): State<Host>,
    Path(id): Path<String>,
    Json(request): Json<Nonce>,
) -> ApiResult {
    ensure_id(&id)?;
    let grant = host
        .inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .poll(&id, &request.client_nonce, Instant::now())?;
    Ok(Json(match grant {
        Grant::Pending => json!({"state":"pending"}),
        Grant::Approved { identity, token } => {
            json!({"state":"approved","identity":identity,"token":token.expose()})
        }
    }))
}
fn ensure_id(id: &str) -> Result<()> {
    ensure!(
        id.len() == 32 && id.bytes().all(|c| c.is_ascii_hexdigit()),
        "Invalid pairing identity"
    );
    Ok(())
}
async fn status(State(host): State<Host>) -> ApiResult {
    let pending = host
        .inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .pending(Instant::now());
    let discovery = host
        .inner
        .discovery
        .lock()
        .map_err(|_| anyhow::anyhow!("Discovery poisoned"))?
        .clone();
    let relay = host
        .inner
        .relay
        .lock()
        .map_err(|_| anyhow::anyhow!("Relay poisoned"))?
        .clone();
    Ok(Json(
        json!({"identity":host.inner.run.identity,"name":host.inner.name,"pin":host.pin()?,"pending":pending,"summary":host.inner.status.summary()?,"discovery_reason":discovery,"relay_reason":relay}),
    ))
}
async fn code(State(host): State<Host>) -> impl IntoResponse {
    (
        [("content-type", "image/svg+xml")],
        host.inner.qr_svg.clone(),
    )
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
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Confirmation {
    comparison: String,
}
async fn approve(
    State(host): State<Host>,
    Path(id): Path<String>,
    Json(request): Json<Confirmation>,
) -> ApiResult {
    ensure_id(&id)?;
    host.inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .approve(&id, &request.comparison, Instant::now())?;
    Ok(Json(json!({"state":"approved"})))
}
async fn reject(State(host): State<Host>, Path(id): Path<String>) -> ApiResult {
    ensure_id(&id)?;
    host.inner
        .pairing
        .lock()
        .map_err(|_| anyhow::anyhow!("Pairing poisoned"))?
        .reject(&id);
    Ok(Json(json!({"state":"rejected"})))
}
async fn no_store(request: Request, next: Next) -> Response {
    let mut response = next.run(request).await;
    response
        .headers_mut()
        .insert("cache-control", HeaderValue::from_static("no-store"));
    response.headers_mut().insert(
        "x-content-type-options",
        HeaderValue::from_static("nosniff"),
    );
    response
}
async fn local_guard(State(host): State<Host>, request: Request, next: Next) -> Response {
    let allowed = request
        .extensions()
        .get::<Peer>()
        .is_some_and(|peer| peer.0.ip().is_loopback());
    let actual = request
        .headers()
        .get("host")
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");
    let hosts = [
        format!("127.0.0.1:{}", host.inner.status_port),
        format!("localhost:{}", host.inner.status_port),
        format!("[::1]:{}", host.inner.status_port),
    ];
    let origin = request
        .headers()
        .get("origin")
        .and_then(|v| v.to_str().ok());
    let origin_allowed =
        origin.is_none_or(|origin| hosts.iter().any(|host| origin == format!("http://{host}")));
    let cross_site = request
        .headers()
        .get("sec-fetch-site")
        .is_some_and(|v| v == "cross-site");
    let mutating =
        request.method() != axum::http::Method::GET && request.method() != axum::http::Method::HEAD;
    let proof = request
        .headers()
        .get("x-rerun-status")
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");
    if !allowed
        || !hosts.iter().any(|host| host == actual)
        || !origin_allowed
        || cross_site
        || mutating && !secret_matches(&host.inner.csrf, proof)
    {
        return (
            StatusCode::FORBIDDEN,
            "Open status directly on this host to pair a device",
        )
            .into_response();
    }
    let mut response = next.run(request).await;
    let headers = response.headers_mut();
    headers.insert("referrer-policy", HeaderValue::from_static("no-referrer"));
    headers.insert("cache-control", HeaderValue::from_static("no-store"));
    headers.insert("x-frame-options", HeaderValue::from_static("DENY"));
    headers.insert(
        "cross-origin-resource-policy",
        HeaderValue::from_static("same-origin"),
    );
    headers.insert(
        "x-content-type-options",
        HeaderValue::from_static("nosniff"),
    );
    let policy = format!(
        "default-src 'none'; img-src 'self'; script-src 'nonce-{}'; style-src 'unsafe-inline'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
        host.inner.csrf
    );
    if let Ok(policy) = HeaderValue::from_str(&policy) {
        headers.insert(HeaderName::from_static("content-security-policy"), policy);
    }
    response
}
async fn page(State(host): State<Host>) -> Html<String> {
    Html(include_str!("status.html").replace("{{NONCE}}", &host.inner.csrf))
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        credentials::RunCredentials,
        pairing::{Challenge, Revelation, client_commit, comparison, server_commit},
        transport,
    };
    use tokio_util::sync::CancellationToken;
    #[tokio::test]
    async fn compact_qr_requires_run_capability_and_never_exposes_credentials_on_failure()
    -> Result<()> {
        let tls = transport::TlsMaterial::generate(vec!["localhost".into()])?;
        let run = RunCredentials::new("qr-test", &tls.leaf_der, None)?;
        let host = Host::new(run.clone(), "Test".into(), "localhost", 9880, 9881)?;
        assert!(
            resolve_qr(
                State(host.clone()),
                Json(QrResolve {
                    code: "0".repeat(32)
                })
            )
            .await
            .is_err()
        );
        let response = resolve_qr(
            State(host.clone()),
            Json(QrResolve {
                code: host.inner.qr_capability.clone(),
            }),
        )
        .await
        .map_err(|error| error.0)?;
        assert_eq!(
            response.0["uri"].as_str(),
            Some(host.inner.qr_credentials.as_str())
        );
        let replacement = Host::new(run, "Test".into(), "localhost", 9880, 9881)?;
        assert!(
            resolve_qr(
                State(replacement),
                Json(QrResolve {
                    code: host.inner.qr_capability.clone()
                })
            )
            .await
            .is_err()
        );
        Ok(())
    }
    #[tokio::test]
    async fn actual_tls_pairing_requires_matching_commitments_local_approval_and_one_use_grant()
    -> Result<()> {
        let tls = transport::TlsMaterial::generate(vec!["localhost".into(), "127.0.0.1".into()])?;
        let run = RunCredentials::new("rrd:real-source-scope", &tls.leaf_der, None)?;
        let remote = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let remote_address = remote.local_addr()?;
        let local = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let local_address = local.local_addr()?;
        let host = Host::new(
            run.clone(),
            "Host <script>".into(),
            "127.0.0.1",
            remote_address.port(),
            local_address.port(),
        )?;
        let _remote = transport::serve(
            remote,
            host.remote_router(),
            Some(&tls),
            CancellationToken::new(),
            8,
        )
        .await?;
        let _local = transport::serve(
            local,
            host.status_router(),
            None,
            CancellationToken::new(),
            8,
        )
        .await?;
        let client = reqwest::Client::builder()
            .add_root_certificate(reqwest::Certificate::from_der(&tls.leaf_der)?)
            .timeout(std::time::Duration::from_secs(5))
            .build()?;
        let remote = format!("https://{remote_address}");
        let local = format!("http://{local_address}");
        let info = client
            .get(format!("{remote}/connect/info"))
            .send()
            .await?
            .error_for_status()?
            .text()
            .await?;
        assert!(!info.contains(run.token().expose()));
        let wrong = transport::TlsMaterial::generate(vec!["127.0.0.1".into()])?;
        let wrong_client = reqwest::Client::builder()
            .add_root_certificate(reqwest::Certificate::from_der(&wrong.leaf_der)?)
            .build()?;
        assert!(
            wrong_client
                .get(format!("{remote}/connect/info"))
                .send()
                .await
                .is_err()
        );
        let nonce = "ab".repeat(32);
        let challenge:Challenge=client.post(format!("{remote}/pair/challenges")).json(&json!({"pin":host.pin()?,"client_name":"Headset <img>","client_commit":client_commit(&run.identity,&nonce)?})).send().await?.error_for_status()?.json().await?;
        let reveal: Revelation = client
            .post(format!("{remote}/pair/challenges/{}/reveal", challenge.id))
            .json(&json!({"client_nonce":nonce}))
            .send()
            .await?
            .error_for_status()?
            .json()
            .await?;
        assert_eq!(
            challenge.server_commit,
            server_commit(&run.identity, &challenge.id, &reveal.server_nonce)?
        );
        let code = comparison(&run.identity, &challenge.id, &nonce, &reveal.server_nonce)?;
        let poll = format!("{remote}/pair/challenges/{}/poll", challenge.id);
        let pending: Value = client
            .post(&poll)
            .json(&json!({"client_nonce":nonce}))
            .send()
            .await?
            .json()
            .await?;
        assert_eq!(pending["state"], "pending");
        assert!(pending.get("token").is_none());
        let status = client
            .get(format!("{local}/api/status"))
            .send()
            .await?
            .error_for_status()?
            .text()
            .await?;
        assert!(!status.contains(run.token().expose()));
        let page = client.get(&local).send().await?.error_for_status()?;
        assert_eq!(
            page.headers()["cross-origin-resource-policy"],
            "same-origin"
        );
        let html = page.text().await?;
        assert!(html.contains("textContent"));
        assert!(!html.contains("innerHTML"));
        assert!(!html.contains("Headset <img>"));
        let approve = format!("{local}/api/pair/{}/approve", challenge.id);
        assert_eq!(
            client
                .post(&approve)
                .json(&json!({"comparison":code}))
                .send()
                .await?
                .status(),
            StatusCode::FORBIDDEN
        );
        assert_eq!(
            client
                .post(&approve)
                .header("x-rerun-status", &host.inner.csrf)
                .header("origin", "https://evil.test")
                .json(&json!({"comparison":code}))
                .send()
                .await?
                .status(),
            StatusCode::FORBIDDEN
        );
        assert_eq!(
            client
                .get(format!("{local}/api/status"))
                .header("host", "evil.test")
                .send()
                .await?
                .status(),
            StatusCode::FORBIDDEN
        );
        client
            .post(&approve)
            .header("x-rerun-status", &host.inner.csrf)
            .json(&json!({"comparison":code}))
            .send()
            .await?
            .error_for_status()?;
        let approved: Value = client
            .post(&poll)
            .json(&json!({"client_nonce":nonce}))
            .send()
            .await?
            .error_for_status()?
            .json()
            .await?;
        assert_eq!(approved["state"], "approved");
        assert!(run.authorizes(
            approved["token"].as_str().unwrap(),
            approved["identity"]["server_id"].as_str().unwrap(),
            approved["identity"]["source_id"].as_str().unwrap()
        ));
        assert_eq!(
            client
                .post(&poll)
                .json(&json!({"client_nonce":nonce}))
                .send()
                .await?
                .status(),
            StatusCode::GONE
        );
        let oversized=client.post(format!("{remote}/pair/challenges")).json(&json!({"pin":"123456","client_name":"x".repeat(9000),"client_commit":"ab".repeat(32)})).send().await?;
        assert_eq!(oversized.status(), StatusCode::PAYLOAD_TOO_LARGE);
        Ok(())
    }
}
