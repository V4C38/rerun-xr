//! Listener orchestration shared by ordinary-file, paged and live hosts.
use crate::{
    credentials::{RunCredentials, Token},
    discovery::Advertisement,
    host::Host,
    relay::RelayClient,
    session::SessionGate,
    transport::{self, BoundServer, TlsMaterial},
};
use anyhow::{Context, Result, ensure};
use axum::{Extension, Router};
use std::{
    net::{IpAddr, SocketAddr, UdpSocket},
    time::Duration,
};
use tokio::{net::TcpListener, task::JoinHandle};
use tokio_util::sync::CancellationToken;

pub struct Config {
    pub bind: SocketAddr,
    pub force_tls: bool,
    pub status_bind: SocketAddr,
    pub advertise_host: Option<String>,
    pub name: String,
    pub source_name: Option<String>,
    pub source_origin: String,
    pub token: Option<String>,
    pub discovery: bool,
    pub relay: Option<url::Url>,
}
pub struct Binding {
    pub gate: SessionGate,
    pub token: Token,
}
pub struct Server {
    pub address: SocketAddr,
    pub status_address: Option<SocketAddr>,
    pub advertised_host: String,
    pub gate: SessionGate,
    secure: Option<BoundServer>,
    status: Option<BoundServer>,
    relay: Option<JoinHandle<()>>,
    advertisement: Option<Advertisement>,
    cancel: CancellationToken,
}
fn default_host(bind: SocketAddr) -> String {
    if !bind.ip().is_unspecified() {
        return bind.ip().to_string();
    }
    // UDP connect chooses a route without sending a packet or querying an external service.
    UdpSocket::bind("0.0.0.0:0")
        .and_then(|socket| {
            socket.connect("192.0.2.1:9")?;
            socket.local_addr()
        })
        .map(|address| address.ip().to_string())
        .unwrap_or_else(|_| "127.0.0.1".into())
}
impl Server {
    /// The caller may print this only to an interactive terminal; never redirect it to logs.
    pub fn terminal_qr(&self) -> Result<Option<String>> {
        self.gate
            .host()
            .map(|host| {
                crate::qr::terminal(
                    &host
                        .credentials()
                        .qr(&self.advertised_host, self.address.port())?,
                )
            })
            .transpose()
    }
    pub async fn start(config: Config, router: impl FnOnce(Binding) -> Router) -> Result<Self> {
        ensure!(
            config.status_bind.ip().is_loopback(),
            "The host status page must bind to loopback"
        );
        ensure!(
            !config.source_origin.is_empty() && config.source_origin.len() <= 4096,
            "Invalid source origin"
        );
        let secure = config.force_tls || !config.bind.ip().is_loopback();
        ensure!(
            secure || config.token.is_some(),
            "Plain loopback compatibility requires RERUN_XR_TOKEN; use --tls for the pairing status page"
        );
        ensure!(
            secure || config.relay.is_none(),
            "PIN relay registration requires TLS"
        );
        let listener = TcpListener::bind(config.bind)
            .await
            .context("RerunXR port is unavailable")?;
        let address = listener.local_addr()?;
        let explicit_advertisement = config.advertise_host.is_some();
        let advertised = config
            .advertise_host
            .unwrap_or_else(|| default_host(address));
        crate::credentials::endpoint(&advertised, address.port())?;
        ensure!(
            advertised.is_ascii(),
            "Use an ASCII DNS name or an IP literal for --advertise-host"
        );
        let certificate_host = advertised
            .trim_start_matches('[')
            .trim_end_matches(']')
            .to_string();
        let cancel = CancellationToken::new();
        let tls = if secure {
            Some(TlsMaterial::generate(vec![
                certificate_host,
                "localhost".into(),
                "127.0.0.1".into(),
            ])?)
        } else {
            None
        };
        let local = if secure {
            Some(
                TcpListener::bind(config.status_bind)
                    .await
                    .context("Local status port is unavailable; choose --status-bind")?,
            )
        } else {
            None
        };
        let status_address = local.as_ref().map(TcpListener::local_addr).transpose()?;
        let host = if let Some(tls) = &tls {
            let run =
                RunCredentials::new(&config.source_origin, &tls.leaf_der, config.token.clone())?;
            Some(Host::new(
                run,
                config.name.clone(),
                &advertised,
                address.port(),
                status_address.context("Missing status listener")?.port(),
            )?)
        } else {
            None
        };
        if let Some(host) = &host {
            let mode = if config.source_origin.starts_with("proxy:")
                || config.source_origin.starts_with("ingress:")
            {
                "live"
            } else {
                "replay"
            };
            host.status().update_source(
                vec![crate::status::Source {
                    source_id: host.credentials().identity.source_id.clone(),
                    name: config
                        .source_name
                        .unwrap_or_else(|| "Recording source".into()),
                    mode: mode.into(),
                    stores: vec![],
                    store_count: 0,
                }],
                crate::status::Memory::default(),
            )?;
        }
        let token = if let Some(host) = &host {
            host.credentials().token().clone()
        } else {
            match config.token {
                Some(token) => Token::new(token)?,
                None => Token::new(crate::credentials::random_hex::<32>()?)?,
            }
        };
        let gate = SessionGate::new(host.clone(), cancel.clone());
        let app = router(Binding {
            gate: gate.clone(),
            token,
        })
        .layer(Extension(gate.clone()));
        let app = if let Some(host) = &host {
            app.merge(host.remote_router())
        } else {
            app
        };
        let remote = transport::serve(listener, app, tls.as_ref(), cancel.clone(), 16).await?;
        let status = if let (Some(local), Some(host)) = (local, host.as_ref()) {
            Some(transport::serve(local, host.status_router(), None, cancel.clone(), 4).await?)
        } else {
            None
        };
        let mut advertisement = None;
        let mut relay = None;
        if let Some(host) = &host {
            if config.discovery && !address.ip().is_loopback() {
                let addresses: Vec<IpAddr> = if !address.ip().is_unspecified() {
                    vec![address.ip()]
                } else if explicit_advertisement {
                    advertised.parse().ok().into_iter().collect()
                } else {
                    Vec::new()
                };
                match Advertisement::publish(
                    &host.credentials().identity,
                    &config.name,
                    address.port(),
                    &addresses,
                ) {
                    Ok(value) => advertisement = Some(value),
                    Err(_) => host.discovery_reason(Some(
                        "LAN discovery is unavailable. Use this host's IP/PIN or QR code.".into(),
                    )),
                }
            } else {
                host.discovery_reason(Some(
                    "LAN discovery is disabled; use the host IP/PIN or QR code.".into(),
                ));
            }
            if let Some(url) = config.relay {
                let ip = advertised.parse::<IpAddr>().context(
                    "Relay registration requires --advertise-host with a LAN IP literal",
                )?;
                let client = RelayClient::new(url, false)?;
                relay = Some(client.start(host.clone(), ip, address.port(), cancel.clone()));
            } else {
                host.relay_reason(Some("Public PIN lookup is disabled. Enter this host's IP and local PIN, or scan the QR code.".into()));
            }
        }
        Ok(Self {
            address,
            status_address,
            advertised_host: advertised,
            gate,
            secure: Some(remote),
            status,
            relay,
            advertisement,
            cancel,
        })
    }
    /// Call the robot adapter's synchronous stop_all() before this; join its actor afterward.
    pub async fn stop(mut self) -> Result<()> {
        self.cancel.cancel();
        self.advertisement.take();
        let remote = self.secure.take();
        let local = self.status.take();
        let mut relay = self.relay.take();
        let gate = self.gate.clone();
        let work = async {
            let a = async {
                if let Some(server) = remote {
                    server.stop().await;
                }
            };
            let b = async {
                if let Some(server) = local {
                    server.stop().await;
                }
            };
            let c = async {
                if let Some(task) = relay.as_mut() {
                    let _ = task.await;
                }
            };
            let d = gate.drain(Duration::from_secs(3));
            let (_, _, _, result) = tokio::join!(a, b, c, d);
            result
        };
        match tokio::time::timeout(Duration::from_secs(4), work).await {
            Ok(result) => result,
            Err(_) => {
                if let Some(task) = relay {
                    task.abort();
                }
                anyhow::bail!("Host shutdown exceeded its bounded drain deadline")
            }
        }
    }
}
impl Drop for Server {
    fn drop(&mut self) {
        self.cancel.cancel();
        if let Some(relay) = &self.relay {
            relay.abort();
        }
    }
}
