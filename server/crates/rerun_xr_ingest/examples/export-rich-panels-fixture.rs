//! Explicit synthetic source export for ordinary file replay acceptance.
#[cfg(any(feature = "ros", feature = "grids"))]
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    use sha2::{Digest as _, Sha256};
    let output = std::path::PathBuf::from(
        std::env::args_os()
            .nth(1)
            .context("Usage: export-rich-panels-fixture /external/path/panels.rrd")?,
    );
    std::fs::create_dir_all(output.parent().context("Output requires a parent")?)?;
    let messages = rerun_xr_ingest::rich_panels_fixture::fixture()?;
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(&output, &bytes)?;
    let manifest = serde_json::json!({"schema":1,"synthetic":true,"authentic_demo_evidence":false,"generator":"rerun_xr_ingest::rich_panels_fixture::fixture","pinned_sdk":"0.39.0-da3164f","source":output,"source_sha256":format!("{:x}",Sha256::digest(&bytes)),"timeline":"recording","base":rerun_xr_ingest::rich_panels_fixture::BASE,"step":10_000_003,"frames":160,"features":["multicolumnScalars","SeriesLines","SeriesPoints","MeasurementsVarianceUnits","dynamicStyles","nonfiniteGap","clear","sameTimestampTextLogs","severity","TextDocumentPlainMarkdown","CJKEmoji"]});
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(&manifest)?,
    )?;
    println!("{}", output.display());
    Ok(())
}
#[cfg(not(any(feature = "ros", feature = "grids")))]
fn main() -> anyhow::Result<()> {
    anyhow::bail!("Exporter requires ros or grids feature for SHA256 provenance")
}
