use anyhow::{Result, ensure};
use rerun_xr_adapters::{actor::Adapter, dimos::Message};
use std::time::Duration;
#[tokio::main]
async fn main() -> Result<()> {
    let endpoint = std::env::args()
        .nth(1)
        .expect("ephemeral loopback test endpoint");
    ensure!(
        endpoint.starts_with("ws://127.0.0.1:"),
        "Acceptance driver only connects to ephemeral loopback test servers"
    );
    let adapter = Adapter::connect(endpoint)?;
    let client = adapter.register()?;
    tokio::time::timeout(Duration::from_secs(5), async {
        while !adapter.connected() {
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    })
    .await?;
    client
        .send(Message::click([1.5, 2.5, 0.], "/robot/base".into(), 5000)?)
        .await?;
    client
        .send(Message::twist([0.5, 0., 0.], [0., 0., 0.8])?)
        .await?;
    client
        .send(Message::Heartbeat { timestamp_ms: 5000 })
        .await?;
    client.stop().await?;
    adapter.shutdown().await;
    println!("DIMOS_CONTRACT_MESSAGES_DELIVERED");
    Ok(())
}
