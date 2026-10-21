//! Export synthetic recorded SDK geometry for the ordinary --file replay path.
#[cfg(feature = "ros")]
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    use sha2::{Digest as _, Sha256};
    let output = std::path::PathBuf::from(
        std::env::args_os()
            .nth(1)
            .context("Usage: export-pose-fixture /external/path/pose.rrd")?,
    );
    let directory = output
        .parent()
        .context("Output requires a parent directory")?;
    std::fs::create_dir_all(directory)?;
    let assets = directory.join("pose-assets");
    let messages = rerun_xr_ingest::pose_fixture::fixture(&assets)?;
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(&output, &bytes)?;
    let mut hub = rerun_xr_ingest::StoreHub::default();
    for msg in &messages {
        hub.ingest(msg)?;
    }
    let mut files = serde_json::Map::new();
    for file in std::iter::once(output.clone()).chain(
        std::fs::read_dir(&assets)?
            .map(|entry| entry.map(|e| e.path()))
            .collect::<std::io::Result<Vec<_>>>()?,
    ) {
        let bytes = std::fs::read(&file)?;
        files.insert(file.file_name().unwrap().to_string_lossy().into_owned(),serde_json::json!({"bytes":bytes.len(),"sha256":format!("{:x}",Sha256::digest(&bytes))}));
    }
    let manifest = serde_json::json!({"schema":1,"synthetic":true,"authentic_demo_evidence":false,"generator":"rerun_xr_ingest::pose_fixture::fixture","pinned_sdk":"0.39.0-da3164f","timeline":"recording","base":rerun_xr_ingest::pose_fixture::BASE,"step":rerun_xr_ingest::pose_fixture::STEP,"events":[{"frame":0,"kind":"noncommutingW,mixedSourceGeometry,twoAffinePoses"},{"frame":5,"kind":"currentWshear"},{"frame":8,"kind":"singularW"},{"frame":10,"kind":"wholePoseResetQuaternionOnly"},{"frame":12,"kind":"clearPoseOnlyGeometryPersists"},{"frame":20,"kind":"clearGeometry"},{"frame":30,"kind":"restoreSameSourceIdentity"}],"files":files,"inventory":hub.inventory()});
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(&manifest)?,
    )?;
    println!("{}", output.display());
    Ok(())
}
#[cfg(not(feature = "ros"))]
fn main() -> anyhow::Result<()> {
    anyhow::bail!("export-pose-fixture requires --features ros")
}
