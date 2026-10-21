//! Bounded HTTP/TLS establishment. Source/session admission is a separate guard.
use anyhow::{Context, Result, ensure};
use axum::{Extension, Router};
use hyper_util::{
    rt::{TokioIo, TokioTimer},
    service::TowerToHyperService,
};
use rustls::pki_types::{CertificateDer, PrivateKeyDer, PrivatePkcs8KeyDer};
use std::{net::SocketAddr, sync::Arc, time::Duration};
use tokio::{
    net::TcpListener,
    sync::Semaphore,
    task::{JoinHandle, JoinSet},
};
use tokio_rustls::TlsAcceptor;
use tokio_util::sync::CancellationToken;

pub struct TlsMaterial {
    pub leaf_der: Vec<u8>,
    config: Arc<rustls::ServerConfig>,
}
impl TlsMaterial {
    pub fn generate(names: Vec<String>) -> Result<Self> {
        ensure!(
            !names.is_empty()
                && names.len() <= 32
                && names
                    .iter()
                    .all(|name| !name.is_empty() && name.len() <= 253),
            "Invalid TLS host names"
        );
        let mut params = rcgen::CertificateParams::new(names)?;
        let now = time::OffsetDateTime::now_utc();
        params.not_before = now - time::Duration::minutes(5);
        params.not_after = now + time::Duration::days(1);
        let key = rcgen::KeyPair::generate()?;
        let certificate = params.self_signed(&key)?;
        let leaf = certificate.der().to_vec();
        let provider = Arc::new(rustls::crypto::ring::default_provider());
        let mut config = rustls::ServerConfig::builder_with_provider(provider)
            .with_protocol_versions(&[&rustls::version::TLS13, &rustls::version::TLS12])?
            .with_no_client_auth()
            .with_single_cert(
                vec![CertificateDer::from(leaf.clone())],
                PrivateKeyDer::Pkcs8(PrivatePkcs8KeyDer::from(key.serialize_der())),
            )?;
        config.alpn_protocols = vec![b"http/1.1".to_vec()];
        Ok(Self {
            leaf_der: leaf,
            config: Arc::new(config),
        })
    }
}
#[derive(Clone, Copy)]
pub struct Peer(pub SocketAddr);
pub struct BoundServer {
    pub address: SocketAddr,
    cancel: CancellationToken,
    task: Option<JoinHandle<()>>,
}
impl Drop for BoundServer {
    fn drop(&mut self) {
        self.cancel.cancel();
    }
}
impl BoundServer {
    pub async fn stop(mut self) {
        self.cancel.cancel();
        if let Some(mut task) = self.task.take()
            && tokio::time::timeout(Duration::from_secs(3), &mut task)
                .await
                .is_err()
        {
            task.abort();
            let _ = task.await;
        }
    }
}
pub async fn bind(
    address: SocketAddr,
    router: Router,
    tls: Option<&TlsMaterial>,
    cancel: CancellationToken,
    max_pending: usize,
) -> Result<BoundServer> {
    ensure!(
        (1..=32).contains(&max_pending),
        "Invalid network admission limit"
    );
    ensure!(
        tls.is_some() || address.ip().is_loopback(),
        "Remote cleartext is disabled; use the TLS listener"
    );
    let listener = TcpListener::bind(address)
        .await
        .context("RerunXR port unavailable; choose another bind address")?;
    serve(listener, router, tls, cancel, max_pending).await
}
pub async fn serve(
    listener: TcpListener,
    router: Router,
    tls: Option<&TlsMaterial>,
    cancel: CancellationToken,
    max_pending: usize,
) -> Result<BoundServer> {
    ensure!(
        (1..=32).contains(&max_pending),
        "Invalid network admission limit"
    );
    let address = listener.local_addr()?;
    ensure!(
        tls.is_some() || address.ip().is_loopback(),
        "Remote cleartext is disabled; use the TLS listener"
    );
    let config = tls.map(|tls| tls.config.clone());
    let stopping = cancel.child_token();
    let worker_cancel = stopping.clone();
    let task = tokio::spawn(async move {
        let semaphore = Arc::new(Semaphore::new(max_pending));
        let mut tasks = JoinSet::new();
        loop {
            tokio::select! {
             _=worker_cancel.cancelled()=>break,
             Some(_)=tasks.join_next(),if !tasks.is_empty()=>{},
             accepted=listener.accept()=>{
              let Ok((stream,peer))=accepted else{break};
              let Ok(permit)=semaphore.clone().try_acquire_owned() else{drop(stream);continue};
              let router=router.clone().layer(Extension(Peer(peer)));let config=config.clone();let cancel=worker_cancel.clone();
              tasks.spawn(async move{
               let _permit=permit;
               let _=stream.set_nodelay(true);
               if let Some(config)=config{
                let accept=TlsAcceptor::from(config);
                let accepted=tokio::select!{_ = cancel.cancelled()=>return,result=tokio::time::timeout(Duration::from_secs(5),accept.accept(stream))=>result};
                if let Ok(Ok(stream))=accepted{serve_connection(stream,router,cancel).await;}
               }else{serve_connection(stream,router,cancel).await;}
              });
             }
            }
        }
        tasks.abort_all();
        while tasks.join_next().await.is_some() {}
    });
    Ok(BoundServer {
        address,
        cancel: stopping,
        task: Some(task),
    })
}
async fn serve_connection<S>(stream: S, router: Router, cancel: CancellationToken)
where
    S: tokio::io::AsyncRead + tokio::io::AsyncWrite + Unpin + Send + 'static,
{
    let mut builder = hyper::server::conn::http1::Builder::new();
    builder
        .timer(TokioTimer::new())
        .header_read_timeout(Duration::from_secs(5))
        .keep_alive(true)
        .max_buf_size(64 * 1024);
    let connection = builder
        .serve_connection(TokioIo::new(stream), TowerToHyperService::new(router))
        .with_upgrades();
    tokio::select! {_ =cancel.cancelled()=>{},_ =tokio::time::timeout(Duration::from_secs(15),connection)=>{}}
}
#[cfg(test)]
mod tests {
    use super::*;
    use tokio::net::TcpStream;
    #[tokio::test]
    async fn remote_plaintext_rejected_and_owned_listener_stops() -> Result<()> {
        let cancel = CancellationToken::new();
        assert!(
            bind("0.0.0.0:0".parse()?, Router::new(), None, cancel.clone(), 4)
                .await
                .is_err()
        );
        let server = bind("127.0.0.1:0".parse()?, Router::new(), None, cancel, 4).await?;
        let address = server.address;
        assert!(TcpStream::connect(address).await.is_ok());
        server.stop().await;
        assert!(TcpStream::connect(address).await.is_err());
        Ok(())
    }
    #[tokio::test]
    async fn tls_host_uses_fresh_leaf_and_bounded_admission() -> Result<()> {
        let first = TlsMaterial::generate(vec!["localhost".into(), "127.0.0.1".into()])?;
        let second = TlsMaterial::generate(vec!["localhost".into()])?;
        assert_ne!(first.leaf_der, second.leaf_der);
        let server = bind(
            "127.0.0.1:0".parse()?,
            Router::new(),
            Some(&first),
            CancellationToken::new(),
            2,
        )
        .await?;
        let _one = TcpStream::connect(server.address).await?;
        let _two = TcpStream::connect(server.address).await?;
        // A stalled TLS peer never allocates a scene or an authenticated client.
        let third = TcpStream::connect(server.address).await?;
        drop(third);
        server.stop().await;
        Ok(())
    }
}
