//! Authentic MRI enters through the ordinary pinned SDK/recording path.
#[cfg(feature = "volumes")]
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    let manifest = std::env::args_os().nth(1).context(
        "Usage: export-volume-corpus /external/prepared/manifest.json /external/mri.rrd",
    )?;
    let output = std::env::args_os()
        .nth(2)
        .context("Missing output RRD path")?;
    rerun_xr_ingest::volumes::export::prepared(
        std::path::Path::new(&manifest),
        std::path::Path::new(&output),
    )
}
#[cfg(not(feature = "volumes"))]
fn main() -> anyhow::Result<()> {
    anyhow::bail!("export-volume-corpus requires --features volumes")
}
