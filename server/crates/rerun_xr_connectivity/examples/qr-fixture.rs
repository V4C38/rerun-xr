use anyhow::{Context, Result, ensure};
use rerun_xr_connectivity::qr;
fn main() -> Result<()> {
    let out = std::env::args()
        .nth(1)
        .context("absolute external output path")?;
    ensure!(
        std::path::Path::new(&out).is_absolute(),
        "external output required"
    );
    let uri = "rerun-xr://127.0.0.1:9880";
    let (width, modules) = qr::modules(&uri)?;
    std::fs::write(
        out,
        serde_json::to_vec_pretty(
            &serde_json::json!({"synthetic":true,"uri":uri,"width":width,"modules":modules}),
        )?,
    )?;
    Ok(())
}
