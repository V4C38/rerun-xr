//! Deterministic synthetic SDK producer for ordinary live-source acceptance.
//! A control file advances bounded stages; no recording/demo provenance is implied.
use anyhow::{Context, Result, ensure};
use re_sdk_types::archetypes as a;
use std::{
    path::PathBuf,
    time::{Duration, Instant},
};
fn main() -> Result<()> {
    let mut args = std::env::args().skip(1);
    let uri = args
        .next()
        .context("Usage: stream-live-fixture URI CONTROL_DIRECTORY")?;
    let root = PathBuf::from(args.next().context("Missing external control directory")?);
    let builds =
        PathBuf::from(std::env::var_os("RERUN_XR_BUILDS").context("Run through scripts/dev")?);
    ensure!(
        root.starts_with(&builds),
        "Control directory must be on configured build storage"
    );
    std::fs::create_dir_all(&root)?;
    let rec = re_sdk::RecordingStreamBuilder::new("synthetic-live-replay-acceptance")
        .connect_grpc_opts(uri)?;
    rec.log_static(
        "world/static",
        &a::Points3D::new([[0., 0., 0.], [0., 1., 0.]]),
    )?;
    let deadline = Instant::now() + Duration::from_secs(300);
    for stage in 0..4 {
        while stage > 0
            && std::fs::read_to_string(root.join("command"))
                .unwrap_or_default()
                .trim()
                .parse::<u32>()
                .unwrap_or(0)
                < stage
        {
            ensure!(
                Instant::now() < deadline,
                "Live fixture control deadline exceeded"
            );
            std::thread::sleep(Duration::from_millis(20));
        }
        let (first, end) = match stage {
            0 => (0, 10),
            1 => (10, 50),
            2 => (50, 60),
            _ => (60, 80),
        };
        for frame in first..end {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world/scan",
                &a::Points3D::new([
                    [frame as f32 * 0.01, 0., 0.],
                    [frame as f32 * 0.01, 0.1, 0.],
                ]),
            )?;
            if stage == 2 {
                rec.log(
                    "world/a-later",
                    &a::Points3D::new([[0., 0., frame as f32 * 0.01]]),
                )?;
            }
            if frame == 65 {
                rec.log("world/a-later", &a::Clear::recursive())?;
            }
            rec.flush_blocking()?;
            std::thread::sleep(Duration::from_millis(25));
        }
        std::fs::write(root.join("published"), (end - 1).to_string())?;
    }
    std::fs::write(
        root.join("complete"),
        "synthetic=true\nauthentic_demo_evidence=false\n",
    )?;
    Ok(())
}
