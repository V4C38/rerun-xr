//! Acceptance observer for the actual pinned native Viewer, never a mock.
use anyhow::{Context, Result, ensure};
use rerun_xr_adapters::viewer::ViewerClient;
#[tokio::main]
async fn main() -> Result<()> {
    let args: Vec<_> = std::env::args().collect();
    ensure!(
        (4..=5).contains(&args.len()),
        "endpoint desktopStoreID timeline [explicit paused cursor]"
    );
    let mut viewer = ViewerClient::connect(args[1].clone()).await?;
    if let Some(time) = args.get(4) {
        viewer
            .set_cursor(args[2].clone(), args[3].clone(), time.parse()?, false)
            .await?;
    }
    let state = viewer.state().await?;
    let recording = state
        .recordings
        .iter()
        .find(|r| r.store_id == args[2])
        .context("Exact mapped recording is not open")?;
    let cursor = recording
        .current_time
        .as_ref()
        .context("Native cursor absent")?;
    println!(
        "{}",
        serde_json::json!({"store_id":recording.store_id,"timeline":cursor.timeline.as_ref().map(|t|&t.name),"t":cursor.time.as_ref().map(|t|t.time),"native_playback_mode_observable":false})
    );
    Ok(())
}
