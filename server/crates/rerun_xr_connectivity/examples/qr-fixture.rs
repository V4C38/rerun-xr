use anyhow::{Context, Result, ensure};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use rerun_xr_connectivity::qr;
fn main() -> Result<()> {
    let out = std::env::args()
        .nth(1)
        .context("absolute external output path")?;
    ensure!(
        std::path::Path::new(&out).is_absolute(),
        "external output required"
    );
    let mut uri = format!(
        "rerun-xr://127.0.0.1:9880?token={}&fp={}&server={}&source={}",
        "a".repeat(64),
        "45".repeat(32),
        "01".repeat(16),
        "23".repeat(32)
    );
    if std::env::args().nth(2).as_deref() == Some("--compact") {
        uri = format!(
            "rerun-xr://127.0.0.1:9880/q?c={}&fp={}",
            URL_SAFE_NO_PAD.encode([0xaa; 16]),
            URL_SAFE_NO_PAD.encode([0x45; 32])
        );
    }
    let (width, modules) = qr::modules(&uri)?;
    std::fs::write(
        out,
        serde_json::to_vec_pretty(
            &serde_json::json!({"synthetic":true,"uri":uri,"width":width,"modules":modules}),
        )?,
    )?;
    Ok(())
}
