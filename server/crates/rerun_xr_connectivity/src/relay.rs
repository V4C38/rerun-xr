//! Exact Spectacles locator protocol. Explicit opt-in; no token/certificate is
//! uploaded, redirects are rejected, every response/body/operation is bounded.
use crate::{credentials::Token, host::Host};
use anyhow::{Context, Result, ensure};

use reqwest::{
    Client,
    header::{AUTHORIZATION, HeaderValue},
};
use serde_json::{Value, json};
use std::{net::IpAddr, time::Duration};
use tokio_util::sync::CancellationToken;
use url::Url;
pub const DEFAULT_RELAY: &str = "https://spectacles-ip-relay.johannestscharn.workers.dev/";
#[derive(Clone)]
pub struct RelayClient {
    base: Url,
    client: Client,
}
pub struct Lease {
    pub pin: String,
    key: Token,
}
impl RelayClient {
    pub fn new(base: Url, allow_loopback_http: bool) -> Result<Self> {
        let loopback = base.host_str().is_some_and(|host| {
            host == "localhost" || host.parse::<IpAddr>().is_ok_and(|ip| ip.is_loopback())
        });
        ensure!(
            base.scheme() == "https"
                || (allow_loopback_http && loopback && base.scheme() == "http"),
            "PIN relay requires trusted HTTPS"
        );
        ensure!(
            base.username().is_empty()
                && base.password().is_none()
                && base.query().is_none()
                && base.fragment().is_none()
                && base.as_str().len() <= 512,
            "Invalid relay URL"
        );
        let mut base = base;
        let path = base.path().trim_end_matches('/').to_owned() + "/";
        base.set_path(&path);
        let client = Client::builder()
            .connect_timeout(Duration::from_secs(2))
            .timeout(Duration::from_secs(5))
            .redirect(reqwest::redirect::Policy::none())
            .user_agent("RerunXR/0.1")
            .build()?;
        Ok(Self { base, client })
    }
    async fn request(
        &self,
        method: reqwest::Method,
        path: &str,
        body: Option<Value>,
        key: Option<&Token>,
    ) -> Result<Value> {
        let mut request = self.client.request(method, self.base.join(path)?);
        if let Some(body) = body {
            request = request.json(&body);
        }
        if let Some(key) = key {
            let mut value = HeaderValue::from_str(&format!("Bearer {}", key.expose()))?;
            value.set_sensitive(true);
            request = request.header(AUTHORIZATION, value);
        }
        let mut response = request.send().await?;
        ensure!(
            response.status().is_success(),
            "PIN relay returned HTTP{}",
            response.status().as_u16()
        );
        ensure!(
            response.content_length().is_none_or(|size| size <= 8192),
            "PIN relay response exceeds8KiB"
        );
        let mut bytes = Vec::new();
        while let Some(part) = response.chunk().await? {
            ensure!(
                bytes.len() + part.len() <= 8192,
                "PIN relay response exceeds8KiB"
            );
            bytes.extend_from_slice(&part);
        }
        if bytes.is_empty() {
            return Ok(json!({}));
        }
        let value: Value = serde_json::from_slice(&bytes)?;
        ensure!(value.is_object(), "Invalid relay response");
        Ok(value)
    }
    pub async fn register(&self, ip: IpAddr, port: u16) -> Result<Lease> {
        ensure!(
            port != 0 && !ip.is_unspecified() && !ip.is_multicast(),
            "Invalid published LAN address"
        );
        let value = self
            .request(
                reqwest::Method::POST,
                "v1/pins",
                Some(json!({"ip":ip.to_string(),"port":port})),
                None,
            )
            .await?;
        let pin = value["pin"].as_str().context("Relay PIN missing")?;
        ensure!(
            pin.len() == 6 && pin.bytes().all(|c| c.is_ascii_digit()),
            "Invalid relay PIN"
        );
        let key = Token::new(
            value["key"]
                .as_str()
                .context("Relay refresh key missing")?
                .into(),
        )?;
        Ok(Lease {
            pin: pin.into(),
            key,
        })
    }
    pub async fn refresh(&self, lease: &Lease) -> Result<()> {
        self.request(
            reqwest::Method::PUT,
            &format!("v1/pins/{}", lease.pin),
            None,
            Some(&lease.key),
        )
        .await?;
        Ok(())
    }
    pub async fn remove(&self, lease: &Lease) -> Result<()> {
        self.request(
            reqwest::Method::DELETE,
            &format!("v1/pins/{}", lease.pin),
            None,
            Some(&lease.key),
        )
        .await?;
        Ok(())
    }
    pub async fn resolve(&self, pin: &str) -> Result<(IpAddr, u16)> {
        ensure!(
            pin.len() == 6 && pin.bytes().all(|c| c.is_ascii_digit()),
            "PIN must have six digits"
        );
        let value = self
            .request(reqwest::Method::GET, &format!("v1/pins/{pin}"), None, None)
            .await?;
        let ip: IpAddr = value["ip"]
            .as_str()
            .context("Relay address missing")?
            .parse()?;
        let port = value["port"]
            .as_u64()
            .filter(|port| (1..=65535).contains(port))
            .context("Invalid relay port")? as u16;
        ensure!(
            !ip.is_unspecified() && !ip.is_multicast(),
            "Invalid relay address"
        );
        Ok((ip, port))
    }
    /// Keeps a single lease alive. Failed registration gets3attempts; persistent
    /// failures fall back to local PIN/manual IP instead of retrying forever.
    pub fn start(
        self,
        host: Host,
        ip: IpAddr,
        port: u16,
        cancel: CancellationToken,
    ) -> tokio::task::JoinHandle<()> {
        tokio::spawn(async move {
            let mut lease = None;
            loop {
                if cancel.is_cancelled() {
                    break;
                }
                if lease.is_none() {
                    for attempt in 0..3 {
                        let result = tokio::select! {_ =cancel.cancelled()=>break,result=self.register(ip,port)=>result};
                        match result {
                            Ok(created) => {
                                if host.set_pin(created.pin.clone()).is_ok() {
                                    host.relay_reason(None);
                                    lease = Some(created);
                                }
                                break;
                            }
                            Err(_) => host.relay_reason(Some(
                                "PIN relay unavailable; enter the host IP and its local PIN".into(),
                            )),
                        }
                        if attempt < 2 {
                            tokio::select! {_ =cancel.cancelled()=>break,_ =tokio::time::sleep(Duration::from_secs(1<<attempt))=>{}}
                        }
                    }
                    if lease.is_none() {
                        break;
                    }
                }
                tokio::select! {_ =cancel.cancelled()=>break,_ =tokio::time::sleep(Duration::from_secs(30))=>{}}
                if let Some(current) = &lease {
                    let result = tokio::select! {_ =cancel.cancelled()=>break,result=self.refresh(current)=>result};
                    if result.is_err() {
                        lease = None;
                        host.relay_reason(Some(
                            "PIN relay expired; refreshing the host PIN".into(),
                        ));
                    }
                }
            }
            if let Some(lease) = lease {
                let _ = self.remove(&lease).await;
            }
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use axum::{
        Json, Router,
        http::{HeaderMap, StatusCode},
        routing::{get, post},
    };
    use std::sync::{Arc, Mutex};
    #[tokio::test]
    async fn existing_worker_protocol_uses_only_locator_and_private_refresh_key() -> Result<()> {
        let events = Arc::new(Mutex::new(Vec::<String>::new()));
        let create = events.clone();
        let update = events.clone();
        let delete = events.clone();
        let app=Router::new().route("/v1/pins",post(move|Json(value):Json<Value>|{let events=create.clone();async move{assert_eq!(value,json!({"ip":"192.168.1.2","port":9880}));events.lock().unwrap().push("register".into());Json(json!({"pin":"123456","key":"test-private-worker-key-with-enough-entropy"}))}})).route("/v1/pins/123456",get(||async{Json(json!({"ip":"192.168.1.2","port":9880}))}).put(move|headers:HeaderMap|{let events=update.clone();async move{assert_eq!(headers[AUTHORIZATION],"Bearer test-private-worker-key-with-enough-entropy");events.lock().unwrap().push("refresh".into());StatusCode::NO_CONTENT}}).delete(move|headers:HeaderMap|{let events=delete.clone();async move{assert!(headers.contains_key(AUTHORIZATION));events.lock().unwrap().push("remove".into());StatusCode::NO_CONTENT}}));
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let address = listener.local_addr()?;
        let task = tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
        assert!(RelayClient::new(Url::parse(&format!("http://{address}"))?, false).is_err());
        let relay = RelayClient::new(Url::parse(&format!("http://{address}"))?, true)?;
        let lease = relay.register("192.168.1.2".parse()?, 9880).await?;
        assert_eq!(
            relay.resolve(&lease.pin).await?,
            ("192.168.1.2".parse()?, 9880)
        );
        relay.refresh(&lease).await?;
        relay.remove(&lease).await?;
        assert_eq!(
            *events.lock().unwrap(),
            vec!["register", "refresh", "remove"]
        );
        task.abort();
        Ok(())
    }
}
