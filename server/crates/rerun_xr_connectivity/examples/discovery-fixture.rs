//! Isolated multicast port: actual original publisher, no public relay/discovery mutation.
use anyhow::Result;
use rerun_xr_connectivity::{credentials::RunCredentials, discovery::Advertisement, shutdown};
#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<()> {
    let path = std::env::args()
        .nth(1)
        .ok_or_else(|| anyhow::anyhow!("Expected external output file"))?;
    let socket = std::net::UdpSocket::bind("0.0.0.0:0")?;
    let port = socket.local_addr()?.port();
    drop(socket);
    let run = RunCredentials::new("synthetic:mdns-interop", b"synthetic-leaf", None)?;
    let _publisher = Advertisement::publish_on(
        &run.identity,
        "Original publisher to managed browser",
        9880,
        &[],
        port,
    )?;
    std::fs::write(
        path,
        serde_json::to_vec(
            &serde_json::json!({"port":port,"server_id":run.identity.server_id,"synthetic":true,"pid":std::process::id()}),
        )?,
    )?;
    tokio::select! {_ =tokio::time::sleep(std::time::Duration::from_secs(60))=>{},result=shutdown::signal()=>result?}
    Ok(())
}
