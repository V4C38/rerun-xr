//! Shared source pixel conversion. Planar/subsampled addressing follows the
//! pinned GPU yuv_converter.wgsl, not its CPU helper's odd-column/row bugs.
use anyhow::{Context as _, Result, ensure};
use re_sdk_types::{encodings::PixelFormat as P, image::YuvMatrixCoefficients};
/// Exact source byte count used by the pinned renderer, rather than SDK builder
/// estimates. In particular PixelFormat::num_bytes mistakenly reports four
/// planes for planar444; YuvPixelLayout and the original shader require three.
pub fn image_byte_length(format: &re_sdk_types::components::ImageFormat) -> Result<usize> {
    let width = format.0.width as usize;
    let height = format.0.height as usize;
    let pixels = width
        .checked_mul(height)
        .context("Image dimensions overflow byte accounting")?;
    pixels
        .checked_mul(64)
        .context("Image format overflows byte accounting")?;
    if matches!(
        format.0.pixel_format,
        Some(P::Y_U_V24_FullRange | P::Y_U_V24_LimitedRange)
    ) {
        pixels
            .checked_mul(3)
            .context("Planar444 byte accounting overflow")
    } else {
        Ok(format.num_bytes())
    }
}
/// Decode one packed/planar YUV pixel into unmultiplied, clamped sRGB floats.
/// The caller can preserve float precision or quantize once for an RGBA8 tile.
pub fn decode_yuv_srgb(
    format: P,
    bytes: &[u8],
    [width, height]: [u32; 2],
    [x, y]: [u32; 2],
) -> Result<[f32; 3]> {
    let (w, h, x, y) = (width as usize, height as usize, x as usize, y as usize);
    ensure!(
        w > 0 && h > 0 && x < w && y < h,
        "YUV pixel outside image bounds"
    );
    let n = w
        .checked_mul(h)
        .and_then(|n| n.checked_mul(4))
        .context("YUV image byte accounting overflow")?
        / 4;
    let at = |index| {
        bytes
            .get(index)
            .copied()
            .context("Truncated YUV image plane")
    };
    let (luma, u, v) = match format {
        P::Y8_FullRange | P::Y8_LimitedRange => (at(y * w + x)?, 128, 128),
        P::Y_U_V24_FullRange | P::Y_U_V24_LimitedRange => {
            (at(y * w + x)?, at(n + y * w + x)?, at(2 * n + y * w + x)?)
        }
        P::Y_U_V16_FullRange | P::Y_U_V16_LimitedRange => {
            ensure!(w % 2 == 0, "Planar YUV422 requires even width");
            let uv = y * (w / 2) + x / 2;
            (at(y * w + x)?, at(n + uv)?, at(n + n / 2 + uv)?)
        }
        P::Y_U_V12_FullRange | P::Y_U_V12_LimitedRange => {
            ensure!(
                w % 2 == 0 && h % 2 == 0,
                "Planar YUV420 requires even dimensions"
            );
            let uv = (y / 2) * (w / 2) + x / 2;
            // Preserve pinned viewer's packed-texture row arithmetic, including
            // its V-plane offset when height is2 modulo4 (no fabricated padding).
            let uv_col = x / 2 + ((y / 2) % 2) * (w / 2);
            let uv_row = y / 4;
            (
                at(y * w + x)?,
                at(n + uv)?,
                at((h + h / 4) * w + uv_row * w + uv_col)?,
            )
        }
        P::NV12 => {
            ensure!(w % 2 == 0 && h % 2 == 0, "NV12 requires even dimensions");
            let uv = n + (y / 2) * w + (x / 2) * 2;
            (at(y * w + x)?, at(uv)?, at(uv + 1)?)
        }
        P::YUY2 => {
            ensure!(w % 2 == 0, "YUY2 requires even width");
            let pair = y * w * 2 + (x / 2) * 4;
            (at(y * w * 2 + x * 2)?, at(pair + 1)?, at(pair + 3)?)
        }
        _ => anyhow::bail!("Pixel format is Bayer rather than YUV"),
    };
    let (y, u, v) = if format.is_limited_yuv_range() {
        (
            (f32::from(luma) - 16.) / 219.,
            (f32::from(u) - 128.) / 224.,
            (f32::from(v) - 128.) / 224.,
        )
    } else {
        (
            f32::from(luma) / 255.,
            (f32::from(u) - 128.) / 255.,
            (f32::from(v) - 128.) / 255.,
        )
    };
    let rgb = match format.yuv_matrix_coefficients() {
        YuvMatrixCoefficients::Bt601 => [y + 1.402 * v, y - 0.344 * u - 0.714 * v, y + 1.772 * u],
        YuvMatrixCoefficients::Bt709 => [y + 1.575 * v, y - 0.187 * u - 0.468 * v, y + 1.856 * u],
    };
    Ok(rgb.map(|value| value.clamp(0., 1.)))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn nv12_chroma_pairs_include_odd_columns_and_last_pixel() -> Result<()> {
        let mut bytes = vec![128; 16];
        bytes.extend([96, 32, 160, 220, 96, 32, 160, 220]);
        for y in 0..4 {
            for x in 0..4 {
                let actual = decode_yuv_srgb(P::NV12, &bytes, [4, 4], [x, y])?;
                let same = decode_yuv_srgb(P::NV12, &bytes, [4, 4], [x / 2 * 2, y / 2 * 2])?;
                assert_eq!(actual, same);
            }
        }
        assert_ne!(
            decode_yuv_srgb(P::NV12, &bytes, [4, 4], [0, 0])?,
            decode_yuv_srgb(P::NV12, &bytes, [4, 4], [3, 3])?
        );
        assert!(decode_yuv_srgb(P::NV12, &bytes[..23], [4, 4], [3, 3]).is_err());
        Ok(())
    }
    #[test]
    fn i420_chroma_uses_half_resolution_rows_not_half_byte_rows() -> Result<()> {
        let mut bytes = vec![128; 16];
        bytes.extend([20, 40, 180, 200, 80, 100, 120, 140]);
        for x in 0..4 {
            assert_eq!(
                decode_yuv_srgb(P::Y_U_V12_FullRange, &bytes, [4, 4], [x, 0])?,
                decode_yuv_srgb(P::Y_U_V12_FullRange, &bytes, [4, 4], [x, 1])?
            );
        }
        assert_ne!(
            decode_yuv_srgb(P::Y_U_V12_FullRange, &bytes, [4, 4], [0, 0])?,
            decode_yuv_srgb(P::Y_U_V12_FullRange, &bytes, [4, 4], [0, 3])?
        );
        Ok(())
    }
}
