//! Explicit synthetic SDK regression through the ordinary recording load path.
#[cfg(any(feature = "ros", feature = "grids"))]
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    use sha2::{Digest as _, Sha256};
    let output = std::path::PathBuf::from(
        std::env::args_os()
            .nth(1)
            .context("Usage: export-image-formats-fixture /external/path/images.rrd")?,
    );
    std::fs::create_dir_all(output.parent().context("Output needs a parent directory")?)?;
    let messages = rerun_xr_ingest::image_formats::fixture()?;
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(&output, &bytes)?;
    let mut hub = rerun_xr_ingest::StoreHub::default();
    for message in &messages {
        hub.ingest(message)?;
    }
    let provenance = serde_json::json!({"schema":1,"synthetic":true,"authentic_demo_evidence":false,"generator":"rerun_xr_ingest::image_formats::fixture","pinned_sdk":"0.39.0-da3164f","bytes":bytes.len(),"sha256":format!("{:x}",Sha256::digest(&bytes)),"fixture_source_sha256":format!("{:x}",Sha256::digest(include_bytes!("../src/image_formats.rs"))),"timeline":"frame","inventory":hub.inventory()});
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(&provenance)?,
    )?;
    println!("{}", output.display());
    Ok(())
}
#[cfg(not(any(feature = "ros", feature = "grids")))]
fn main() -> anyhow::Result<()> {
    anyhow::bail!("export-image-formats-fixture requires --features grids or ros")
}
