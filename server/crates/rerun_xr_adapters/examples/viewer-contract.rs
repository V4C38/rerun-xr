//! Run only against the acceptance host with an explicitly supplied source store ID.
use anyhow::{Context, Result, ensure};
use rerun_xr_adapters::viewer::ViewerClient;
use std::time::Duration;
#[tokio::main]
async fn main() -> Result<()> {
    let args: Vec<_> = std::env::args().collect();
    ensure!(
        args.len() == 5,
        "expected endpoint, original store ID, timeline and receipt path"
    );
    let mut client = ViewerClient::connect(args[1].clone()).await?;
    let source_uuid = args[2].rsplit(':').next().context("Source UUID missing")?;
    ensure!(source_uuid.len() == 32, "Invalid original recording UUID");
    let mut attempts = 0;
    let state = loop {
        let state = client.state().await?;
        if state.loading.is_empty()
            && state.recordings.iter().any(|r| {
                r.store_id.rsplit(':').next() == Some(source_uuid) && !r.timelines.is_empty()
            })
        {
            break state;
        }
        attempts += 1;
        if attempts % 100 == 0 {
            eprintln!(
                "load poll {}: loading={:?}; recordings={:?}",
                attempts, state.loading, state.recordings
            );
        }
        ensure!(
            attempts < 3000,
            "Original recording did not finish loading within300seconds"
        );
        tokio::time::sleep(Duration::from_millis(100)).await;
    };
    ensure!(
        state
            .recordings
            .iter()
            .filter(|r| r.store_id.rsplit(':').next() == Some(source_uuid))
            .count()
            == 1,
        "Ambiguous desktop source mapping"
    );
    let recording = state
        .recordings
        .iter()
        .find(|r| r.store_id.rsplit(':').next() == Some(source_uuid))
        .context("Original store ID absent")?;
    let desktop_store = recording.store_id.clone();
    let timeline = recording
        .timelines
        .iter()
        .find(|t| t.timeline.as_ref().is_some_and(|t| t.name == args[3]))
        .context("Original timeline absent")?;
    let range = timeline
        .time_range
        .as_ref()
        .context("Original timeline has no range")?;
    let middle =
        (i128::from(range.start) + (i128::from(range.end) - i128::from(range.start)) / 2) as i64;
    let mut exact = Vec::new();
    for target in [range.start, range.end, middle, range.start, middle] {
        let response = client
            .set_cursor(desktop_store.clone(), args[3].clone(), target, false)
            .await?;
        ensure!(
            response.time.context("No resolved cursor")?.time == target,
            "Viewer changed exact cursor value"
        );
        tokio::time::sleep(Duration::from_millis(120)).await;
        let current = client.state().await?;
        let current = current
            .recordings
            .iter()
            .find(|r| r.store_id == desktop_store)
            .context("Source identity changed")?;
        let cursor = current
            .current_time
            .as_ref()
            .context("No observed cursor")?;
        ensure!(
            cursor.timeline.as_ref().is_some_and(|t| t.name == args[3]),
            "Observed different timeline"
        );
        ensure!(
            cursor.time.context("No observed time")?.time == target,
            "Observed cursor differs from acknowledged target"
        );
        exact.push(target);
    }
    let blueprint = client.blueprint(desktop_store.clone()).await?;
    let receipt = serde_json::json!({"pass":true,"real_pinned_viewer":true,"mock":false,"source_store_id":args[2],"desktop_store_id":desktop_store,"recording_uuid":source_uuid,"application_namespace_remapped_by_viewer":desktop_store != args[2],"source_binding":"same checksum-locked input file and unique matching recording UUID; explicit application namespace mapping","timeline":args[3],"viewer_version":state.viewer_version,"exact_reverse_repeat_cursors":exact,"blueprint_id":blueprint.blueprint_id,"blueprint_json_bytes":blueprint.json.len(),"play_state_observable":false,"hardware_verified":false});
    std::fs::write(&args[4], serde_json::to_vec_pretty(&receipt)?)?;
    println!(
        "Pinned real viewer source identity, exact repeated/reverse cursor and blueprint contract PASS"
    );
    Ok(())
}
