//! Read-only exact-source pose feedback; never publishes commands or interprets delivery as arrival.
use anyhow::{Result, ensure};
use rerun_xr_adapters::navigation::NavigationFeedback;
use rerun_xr_ingest::StoreHub;
use serde_json::{Value, json};
pub(crate) fn observe(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    policy: &NavigationFeedback,
    frame: &str,
    request_id: u64,
) -> Result<Value> {
    ensure!(timeline == policy.timeline, "Feedback timeline changed");
    let info = hub
        .timeline_info(store)?
        .into_iter()
        .find(|info| info.name == timeline)
        .ok_or_else(|| anyhow::anyhow!("Unknown feedback timeline"))?;
    ensure!(
        info.time_type == "sequence" || policy.seconds_per_tick == 1e-9,
        "Temporal feedback must use exact nanosecond source units"
    );
    let pose = hub.navigation_pose_at(store, timeline, cursor, &policy.pose_path)?;
    let position = policy.planner_position(pose.root_position)?;
    Ok(
        json!({"type":"navigation_pose","request_id":request_id,"ok":true,"store_id":store,"timeline":timeline,"cursor":cursor,"pose_path":policy.pose_path,"frame_id":frame,"source_time":pose.source_time,"planner_position":position,"dependency_count":pose.dependency_count,"physical_arrival_verified":false}),
    )
}
