//! A client may pair while an SDK recording contains only its first static rows.
use super::*;
use re_sdk_types::archetypes as a;
#[test]
fn static_startup_then_real_source_clock_never_publishes_navigation_density() -> Result<()> {
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("connectivity-static-then-live").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("world/reference", &a::Points3D::new([[1., 2., 3.]]))?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    let mut client = ClientSession {
        wire_minor: 1,
        timeline_density: true,
        ..Default::default()
    };
    let frames = client.activate(&hub, store.clone())?;
    assert!(frames.iter().any(|frame| frame["type"] == "recording"));
    assert!(
        frames
            .iter()
            .all(|frame| frame["type"] != "timeline_density")
    );
    assert_eq!(
        client.timeline,
        rerun_xr_ingest::navigation::STATIC_TIMELINE
    );
    assert!(hub.recordings().next().unwrap().1.db.timelines().is_empty());
    assert!(
        hub.timeline_density(&store, rerun_xr_ingest::navigation::STATIC_TIMELINE, 512)
            .is_err()
    );
    let scene = client.scene(&mut hub)?;
    assert!(
        scene
            .iter()
            .any(|frame| frame["type"] == "scene"
                && !frame["entities"].as_array().unwrap().is_empty())
    );
    // Independent native i64 times are supplied by the source, never UI navigation.
    let first = 1_792_330_155_551_222_001i64;
    for index in 0..3 {
        rec.set_time(
            "recording",
            re_sdk::TimeCell::from_timestamp_nanos_since_epoch(first + index * 33_333_333),
        );
        rec.log("world/scan", &a::Points3D::new([[index as f32, 0., 0.]]))?;
        rec.flush_blocking()?;
        for message in memory.take() {
            hub.ingest(&message)?;
        }
    }
    let was_visible = client.visible;
    let subscriptions = client.subscribed.clone();
    let promoted = crate::connectivity_clock::promote_static_navigation(&mut client, &hub)?;
    assert_eq!(promoted.len(), 1);
    assert_eq!(promoted[0]["timeline"], "recording");
    assert_eq!(promoted[0]["t"], first);
    assert_eq!(client.visible, was_visible);
    assert_eq!(client.subscribed, subscriptions);
    let metadata = client.density_frames(&hub)?;
    assert_eq!(client.timeline, "recording");
    assert_eq!(client.time, first);
    let densities = metadata
        .iter()
        .filter(|frame| frame["type"] == "timeline_density")
        .collect::<Vec<_>>();
    assert_eq!(densities.len(), 1);
    assert_eq!(densities[0]["timeline"], "recording");
    let total = densities[0]["bins"]
        .as_array()
        .unwrap()
        .iter()
        .map(|bin| bin["count"].as_u64().unwrap())
        .sum::<u64>();
    assert_eq!(total, 3);
    assert_eq!(hub.recordings().next().unwrap().1.db.timelines().len(), 1);
    assert!(
        client
            .scene(&mut hub)?
            .iter()
            .any(|frame| frame["type"] == "scene")
    );
    Ok(())
}
