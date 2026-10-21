use anyhow::{Context, Result};
fn main() -> Result<()> {
    let destination = std::env::args()
        .nth(1)
        .context("usage: export-blueprint-fixture /external/path.rrd")?;
    let messages = if std::env::args().nth(2).as_deref() == Some("--depth") {
        rerun_xr_ingest::blueprint::fixture::messages_with_depth()?
    } else {
        rerun_xr_ingest::blueprint::fixture::messages()?
    };
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(destination, bytes)?;
    Ok(())
}
