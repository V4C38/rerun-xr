//! Same encoder for intentional local terminal/status QR and independent tests.
use anyhow::{Result, ensure};
use qrcode::{
    Color, QrCode,
    render::{svg, unicode},
};
pub fn modules(text: &str) -> Result<(usize, Vec<bool>)> {
    ensure!(
        !text.is_empty() && text.len() <= 2048,
        "QR connect code exceeds bound"
    );
    let code = QrCode::new(text.as_bytes())?;
    let width = code.width();
    ensure!(width <= 177, "QR module count exceeds bound");
    Ok((
        width,
        code.to_colors()
            .into_iter()
            .map(|color| color == Color::Dark)
            .collect(),
    ))
}
pub fn svg(text: &str) -> Result<String> {
    ensure!(
        !text.is_empty() && text.len() <= 2048,
        "QR connect code exceeds bound"
    );
    Ok(QrCode::new(text.as_bytes())?
        .render::<svg::Color>()
        .quiet_zone(true)
        .min_dimensions(512, 512)
        .build())
}
pub fn terminal(text: &str) -> Result<String> {
    ensure!(
        !text.is_empty() && text.len() <= 2048,
        "QR connect code exceeds bound"
    );
    Ok(QrCode::new(text.as_bytes())?
        .render::<unicode::Dense1x2>()
        .quiet_zone(true)
        .build())
}
