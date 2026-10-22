use anyhow::{Context, Result};
fn main() -> Result<()> {
    let output = std::env::args()
        .nth(1)
        .context("usage: export-spatial-parity OUTPUT.rrd")?;
    let messages = rerun_xr_ingest::axes::fixture_with_blueprint()?;
    std::fs::write(
        output,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    Ok(())
}
