//! SDK-authored navigation feedback regression. No robot recording or physical arrival claim.
use anyhow::{Context, Result};
use re_sdk_types::archetypes as a;
fn main() -> Result<()> {
    let output = std::path::PathBuf::from(
        std::env::args()
            .nth(1)
            .context("output directory required")?,
    );
    std::fs::create_dir_all(&output)?;
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("goal-feedback-sdk-regression").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::FLU())?;
    rec.log_static(
        "/target",
        &a::Points3D::new([[2., 0., 0.]])
            .with_radii([0.06])
            .with_colors([[24, 106, 221]]),
    )?;
    rec.log_static(
        "/guide",
        &a::Points3D::new([[-1., -1., 0.], [-1., 1., 0.], [3., -1., 0.], [3., 1., 0.]])
            .with_radii([0.01]),
    )?;
    for frame in 0..=900 {
        rec.set_time_sequence("frame", frame);
        let x = if frame < 180 {
            0.
        } else if frame < 240 {
            1.
        } else {
            2.
        };
        rec.log("/robot", &a::Transform3D::from_translation([x, 0., 0.]))?;
    }
    rec.flush_blocking()?;
    let messages = memory.take();
    let store = messages
        .first()
        .context("No SDK messages")?
        .store_id()
        .to_string();
    std::fs::write(
        output.join("goal-feedback.rrd"),
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let identity = [
        1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
    ];
    std::fs::write(
        output.join("navigation.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"store_id":store,"space_origin":"/","frame_id":"world","planner_from_origin":identity,"feedback":{"timeline":"frame","pose_path":"/robot","planner_from_root":identity,"distance_metres":0.15,"hold_seconds":0.5,"max_pose_age_seconds":1.0,"seconds_per_tick":1.0/30.0}}),
        )?,
    )?;
    std::fs::write(
        output.join("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"synthetic":true,"source":"Pinned SDK-authored regression; no robot recording","store_id":store,"timeline":"frame","robot_pose_path":"/robot","target":[2,0,0],"source_positions":{"0..179":[0,0,0],"180..239":[1,0,0],"240..900":[2,0,0]},"physical_arrival_verified":false}),
        )?,
    )?;
    Ok(())
}
