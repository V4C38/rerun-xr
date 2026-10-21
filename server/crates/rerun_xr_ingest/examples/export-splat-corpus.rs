fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    let source = std::env::args_os()
        .nth(1)
        .context("Usage: export-splat-corpus original.ply external.rrd")?;
    let output = std::env::args_os().nth(2).context("Missing output")?;
    rerun_xr_ingest::splats::export::ply(
        std::path::Path::new(&source),
        std::path::Path::new(&output),
    )
}
