//! Explicit synthetic SDK source for pairing during the static-only startup interval.
use anyhow::{Context, Result, ensure};
use re_sdk_types::archetypes as a;
use std::{
    path::PathBuf,
    time::{Duration, Instant},
};
fn main() -> Result<()> {
    let mut args = std::env::args().skip(1);
    let uri = args.next().context("Missing local SDK ingress URI")?;
    let root = PathBuf::from(args.next().context("Missing external control directory")?);
    let builds =
        PathBuf::from(std::env::var_os("RERUN_XR_BUILDS").context("Run through scripts/dev")?);
    ensure!(
        root.starts_with(builds),
        "Control directory must stay on external build storage"
    );
    std::fs::create_dir_all(&root)?;
    let rec = re_sdk::RecordingStreamBuilder::new("synthetic-connectivity-startup")
        .connect_grpc_opts(uri)?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("world/reference", &a::Points3D::new([[1., 2., 3.]]))?;
    rec.flush_blocking()?;
    std::fs::write(root.join("published"), "static")?;
    let deadline = Instant::now() + Duration::from_secs(180);
    while std::fs::read_to_string(root.join("command"))
        .unwrap_or_default()
        .trim()
        != "native"
    {
        ensure!(
            Instant::now() < deadline,
            "Synthetic startup control timed out"
        );
        std::thread::sleep(Duration::from_millis(20));
    }
    for index in 0..3 {
        rec.set_time(
            "recording",
            re_sdk::TimeCell::from_timestamp_nanos_since_epoch(
                1_792_330_155_551_222_001i64 + index * 33_333_333,
            ),
        );
        rec.log("world/scan", &a::Points3D::new([[index as f32, 0., 0.]]))?;
        rec.flush_blocking()?;
        std::thread::sleep(Duration::from_millis(30));
    }
    std::fs::write(root.join("published"), "native")?;
    while Instant::now() < deadline {
        std::thread::sleep(Duration::from_millis(50));
    }
    Ok(())
}
