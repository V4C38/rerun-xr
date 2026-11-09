use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, OriginalUri, State},
    http::{HeaderMap, StatusCode},
    routing::post,
};
use rerun_xr_connectivity::{credentials::secret_matches, session::SessionGate};
use serde_json::{Value, json};
use std::{sync::Arc, time::Duration};
use tokio::sync::Semaphore;

const LIMIT: usize = 2 * 1024 * 1024;

#[derive(Clone)]
struct Gateway {
    gate: SessionGate,
    legacy_token: String,
    worker_token: Option<String>,
    port: u16,
    client: reqwest::Client,
    active: Arc<Semaphore>,
}

pub fn configured() -> anyhow::Result<impl FnOnce(SessionGate, String) -> Router> {
    let worker_token = std::env::var("RERUN_XR_ASSISTANT_TOKEN").ok();
    if let Some(token) = &worker_token {
        anyhow::ensure!(token.len() >= 32, "Assistant worker token is too short");
    }
    let port = std::env::var("RERUN_XR_ASSISTANT_PORT")
        .map(|value| value.parse::<u16>())
        .unwrap_or(Ok(9890))?;
    anyhow::ensure!(port != 0, "Assistant worker port must be nonzero");
    let client = reqwest::Client::builder()
        .no_proxy()
        .redirect(reqwest::redirect::Policy::none())
        .timeout(Duration::from_secs(65))
        .build()?;
    Ok(move |gate, legacy_token| {
        let state = Gateway {
            gate,
            legacy_token,
            worker_token,
            port,
            client,
            active: Arc::new(Semaphore::new(2)),
        };
        Router::new()
            .route("/v1/assistant/responses", post(respond))
            .route("/v1/assistant/query", post(respond))
            .route("/v1/assistant/speech", post(respond))
            .layer(DefaultBodyLimit::max(LIMIT))
            .with_state(state)
    })
}

fn failure(status: StatusCode, code: &str) -> (StatusCode, Json<Value>) {
    (status, Json(json!({"error":code})))
}

async fn respond(
    State(state): State<Gateway>,
    headers: HeaderMap,
    OriginalUri(uri): OriginalUri,
    Json(value): Json<Value>,
) -> (StatusCode, Json<Value>) {
    let token = headers
        .get("authorization")
        .and_then(|v| v.to_str().ok())
        .and_then(|v| v.strip_prefix("Bearer "))
        .unwrap_or("");
    let authorized = if let Some(host) = state.gate.host() {
        let credentials = host.credentials();
        credentials.authorizes(
            token,
            &credentials.identity.server_id,
            &credentials.identity.source_id,
        )
    } else {
        secret_matches(&state.legacy_token, token)
    };
    if !authorized {
        return failure(StatusCode::UNAUTHORIZED, "unauthorized");
    }
    let Some(worker_token) = &state.worker_token else {
        return failure(StatusCode::SERVICE_UNAVAILABLE, "assistant_not_configured");
    };
    let Ok(_permit) = state.active.try_acquire() else {
        return failure(StatusCode::TOO_MANY_REQUESTS, "busy");
    };
    let endpoint = format!("http://127.0.0.1:{}{}", state.port, uri.path());
    let response = state
        .client
        .post(endpoint)
        .bearer_auth(worker_token)
        .json(&value)
        .send()
        .await;
    let Ok(mut response) = response else {
        return failure(StatusCode::BAD_GATEWAY, "assistant_unavailable");
    };
    let status = response.status();
    let mut bytes = Vec::new();
    loop {
        match response.chunk().await {
            Ok(Some(chunk)) if bytes.len() + chunk.len() <= LIMIT => {
                bytes.extend_from_slice(&chunk);
            }
            Ok(None) => break,
            _ => return failure(StatusCode::BAD_GATEWAY, "invalid_assistant_response"),
        }
    }
    match serde_json::from_slice::<Value>(&bytes) {
        Ok(value) if value.is_object() => (status, Json(value)),
        _ => failure(StatusCode::BAD_GATEWAY, "invalid_assistant_response"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tokio_util::sync::CancellationToken;

    async fn start(router: Router) -> (String, tokio::task::JoinHandle<()>) {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let task = tokio::spawn(async move {
            axum::serve(listener, router).await.unwrap();
        });
        (format!("http://{address}"), task)
    }

    fn gateway(port: u16, token: Option<String>) -> Router {
        Router::new()
            .route("/v1/assistant/responses", post(respond))
            .route("/v1/assistant/query", post(respond))
            .route("/v1/assistant/speech", post(respond))
            .layer(DefaultBodyLimit::max(LIMIT))
            .with_state(Gateway {
                gate: SessionGate::new(None, CancellationToken::new()),
                legacy_token: "client-test-token".into(),
                worker_token: token,
                port,
                client: reqwest::Client::builder()
                    .no_proxy()
                    .timeout(Duration::from_secs(2))
                    .build()
                    .unwrap(),
                active: Arc::new(Semaphore::new(2)),
            })
    }

    #[tokio::test]
    async fn authorization_and_configuration_are_explicit() {
        let (url, server) = start(gateway(1, None)).await;
        let client = reqwest::Client::new();
        let endpoint = format!("{url}/v1/assistant/responses");
        let denied = client
            .post(&endpoint)
            .json(&json!({}))
            .send()
            .await
            .unwrap();
        assert_eq!(denied.status(), StatusCode::UNAUTHORIZED);
        let missing = client
            .post(&endpoint)
            .bearer_auth("client-test-token")
            .json(&json!({}))
            .send()
            .await
            .unwrap();
        assert_eq!(missing.status(), StatusCode::SERVICE_UNAVAILABLE);
        assert_eq!(
            missing.json::<Value>().await.unwrap()["error"],
            "assistant_not_configured"
        );
        server.abort();
    }

    #[tokio::test]
    async fn forwards_with_worker_credential_and_preserves_context() {
        async fn worker(
            headers: HeaderMap,
            OriginalUri(uri): OriginalUri,
            Json(value): Json<Value>,
        ) -> Json<Value> {
            assert_eq!(headers["authorization"], "Bearer worker-credential");
            Json(
                json!({"forwarded_path":uri.path(),"context":value["context"],"response":{"output":[{"type":"function_call","call_id":"exact-call"}]}}),
            )
        }
        let (worker_url, worker_task) = start(
            Router::new()
                .route("/v1/assistant/responses", post(worker))
                .route("/v1/assistant/query", post(worker))
                .route("/v1/assistant/speech", post(worker)),
        )
        .await;
        let port = reqwest::Url::parse(&worker_url).unwrap().port().unwrap();
        let (url, server) = start(gateway(port, Some("worker-credential".into()))).await;
        let context =
            json!({"source_generation":1,"intent_revision":2,"turn_id":3,"focus_revision":4});
        for route in ["responses", "query", "speech"] {
            let response = reqwest::Client::new()
                .post(format!("{url}/v1/assistant/{route}"))
                .bearer_auth("client-test-token")
                .json(&json!({"context":context}))
                .send()
                .await
                .unwrap();
            assert_eq!(response.status(), StatusCode::OK);
            let result = response.json::<Value>().await.unwrap();
            assert_eq!(result["context"], context);
            assert_eq!(result["response"]["output"][0]["call_id"], "exact-call");
            assert_eq!(result["forwarded_path"], format!("/v1/assistant/{route}"));
        }
        server.abort();
        worker_task.abort();
    }
}
