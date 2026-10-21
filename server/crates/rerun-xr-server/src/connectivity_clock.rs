//! The UI-only static cursor disappears when a live recording acquires its first real clock.
use super::*;
pub(crate) fn promote_static_navigation(
    client: &mut ClientSession,
    hub: &StoreHub,
) -> Result<Vec<Value>> {
    if client.timeline != rerun_xr_ingest::navigation::STATIC_TIMELINE {
        return Ok(Vec::new());
    }
    let store = client.store.as_ref().context("No active recording")?;
    let timelines = hub.timeline_info(store)?;
    if timelines.iter().any(|info| info.name == client.timeline) {
        return Ok(Vec::new());
    }
    let selected = timelines
        .iter()
        .find(|info| info.name == "frame")
        .or_else(|| timelines.iter().find(|info| info.name == "recording"))
        .or_else(|| {
            timelines
                .iter()
                .find(|info| info.name == "message_log_time")
        })
        .or_else(|| timelines.iter().find(|info| info.name == "log_time"))
        .or_else(|| timelines.iter().find(|info| info.time_type == "temporal"))
        .or_else(|| timelines.first())
        .context("Source has no recorded clock")?;
    ensure!(
        selected.navigation.is_none(),
        "A derived clock cannot replace static navigation"
    );
    client.timeline = selected.name.clone();
    client.time = selected.range[0];
    client.follow_live = false;
    client.playback = Some(playback::PlaybackClock::new(
        selected.range,
        client.time,
        selected.time_type == "temporal",
        std::time::Instant::now(),
    )?);
    // Timeline promotion invalidates old offered cursor credentials, but preserves actual
    // source IDs, subscriptions, visibility, manual rates and the previous blob loans.
    client.selection_offers.clear();
    client.last_density.clear();
    client.plot_windows.clear();
    client.scene_parts = Arc::new(Default::default());
    client.scene_pinholes = Arc::new(Vec::new());
    client.extraction_scope = None;
    Ok(vec![
        json!({"type":"time","timeline":client.timeline,"t":client.time,"mode":"paused","speed":1.,"ts_server":now()}),
    ])
}
