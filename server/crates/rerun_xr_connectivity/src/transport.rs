//! Plain HTTP/WebSocket listener with bounded connection lifetime.
use anyhow::{Context, Result, ensure};
use axum::{Extension, Router};
use hyper_util::{
    rt::{TokioIo, TokioTimer},
    service::TowerToHyperService,
};
use std::{net::SocketAddr, sync::Arc, time::Duration};
use tokio::{
    net::TcpListener,
    sync::Semaphore,
    task::{JoinHandle, JoinSet},
};
use tokio_util::sync::CancellationToken;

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
    cancel: CancellationToken,
    max_pending: usize,
) -> Result<BoundServer> {
    ensure!(
        (1..=32).contains(&max_pending),
        "Invalid network admission limit"
    );
    let listener = TcpListener::bind(address)
        .await
        .context("RerunXR port unavailable; choose another bind address")?;
    serve(listener, router, cancel, max_pending).await
}
pub async fn serve(
    listener: TcpListener,
    router: Router,
    cancel: CancellationToken,
    max_pending: usize,
) -> Result<BoundServer> {
    ensure!(
        (1..=32).contains(&max_pending),
        "Invalid network admission limit"
    );
    let address = listener.local_addr()?;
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
              let router=router.clone().layer(Extension(Peer(peer)));let cancel=worker_cancel.clone();
              tasks.spawn(async move{
               let _permit=permit;
               let _=stream.set_nodelay(true);
               serve_connection(stream,router,cancel).await;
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
    #[tokio::test]
    async fn plain_lan_listener_accepts_and_stops() -> Result<()> {
        let server = bind(
            "0.0.0.0:0".parse()?,
            Router::new(),
            CancellationToken::new(),
            4,
        )
        .await?;
        let address = (std::net::Ipv4Addr::LOCALHOST, server.address.port());
        assert!(tokio::net::TcpStream::connect(address).await.is_ok());
        server.stop().await;
        assert!(tokio::net::TcpStream::connect(address).await.is_err());
        Ok(())
    }
}
