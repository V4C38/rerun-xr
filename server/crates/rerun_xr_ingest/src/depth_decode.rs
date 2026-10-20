//! Bounded server-side depth decoding. DPTH remains integer-only.
mod scalar;
use anyhow::{Context, Result, bail, ensure};
use re_sdk_types::encodings::{ChannelDatatype, ColorModel};
pub use scalar::{ScalarDecoded, encoded_scalar, raw_scalar};
use std::io::Cursor;

const LIMIT: usize = rerun_xr_protocol::MAX_PAYLOAD;
pub struct Decoded {
    pub width: usize,
    pub height: usize,
    pub values: Vec<u16>,
    pub meter: f32,
    pub format: String,
    pub invalid: usize,
}
pub fn dimensions(w: u32, h: u32, bytes: usize) -> Result<usize> {
    ensure!(
        w > 0 && h > 0 && w <= 16384 && h <= 16384,
        "Invalid source depth dimensions"
    );
    let count = (w as usize)
        .checked_mul(h as usize)
        .context("Depth dimensions overflow")?;
    ensure!(
        count.checked_mul(bytes.max(2)).is_some_and(|n| n <= LIMIT),
        "Decoded depth source exceeds 64 MiB"
    );
    Ok(count)
}
fn finish(w: u32, h: u32, values: Vec<u16>, meter: f32, format: &str) -> Result<Decoded> {
    ensure!(
        meter.is_finite() && meter > 0.,
        "Depth meter must be finite and positive"
    );
    ensure!(
        values.len() == dimensions(w, h, 2)?,
        "Decoded depth size mismatch"
    );
    Ok(Decoded {
        width: w as usize,
        height: h as usize,
        invalid: values.iter().filter(|v| **v == 0).count(),
        values,
        meter,
        format: format.into(),
    })
}
fn floats(values: impl IntoIterator<Item = f32>, meter: f32) -> Result<Vec<u16>> {
    ensure!(
        meter.is_finite() && meter > 0.,
        "Depth meter must be finite and positive"
    );
    values
        .into_iter()
        .map(|v| {
            if !v.is_finite() || v <= 0. {
                return Ok(0);
            }
            let mm = (f64::from(v) / f64::from(meter) * 1000.).round();
            ensure!(
                (1. ..=65535.).contains(&mm),
                "Positive depth cannot round into U16 millimeters (1–65535)"
            );
            Ok(mm as u16)
        })
        .collect()
}
pub fn raw(
    bytes: &[u8],
    format: &re_sdk_types::components::ImageFormat,
    meter: f32,
) -> Result<Decoded> {
    ensure!(bytes.len() <= LIMIT, "Depth source exceeds 64 MiB");
    ensure!(
        format.0.pixel_format.is_none() && format.color_model() == ColorModel::L,
        "Depth requires grayscale numeric samples"
    );
    let (w, h) = (format.0.width, format.0.height);
    let (size, name) = match format.datatype() {
        ChannelDatatype::U8 => (1, "raw-u8"),
        ChannelDatatype::U16 => (2, "raw-u16"),
        ChannelDatatype::F32 => (4, "raw-f32"),
        _ => bail!("Unsupported raw depth datatype; expected U8, U16 or F32"),
    };
    ensure!(
        bytes.len() == dimensions(w, h, size)? * size,
        "Depth buffer length mismatch"
    );
    let values = match size {
        1 => bytes.iter().map(|v| u16::from(*v)).collect(),
        2 => bytes
            .chunks_exact(2)
            .map(|v| u16::from_le_bytes(v.try_into().unwrap()))
            .collect(),
        _ => floats(
            bytes
                .chunks_exact(4)
                .map(|v| f32::from_le_bytes(v.try_into().unwrap())),
            meter,
        )?,
    };
    finish(w, h, values, if size == 4 { 1000. } else { meter }, name)
}
pub fn encoded(bytes: &[u8], media: Option<&str>, meter: f32) -> Result<Decoded> {
    ensure!(bytes.len() <= LIMIT, "Encoded depth source exceeds 64 MiB");
    ensure!(
        meter.is_finite() && meter > 0.,
        "Depth meter must be finite and positive"
    );
    let sniff = if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
        Some("image/png")
    } else if bytes.starts_with(b"II\x2a\0")
        || bytes.starts_with(b"MM\0\x2a")
        || bytes.starts_with(b"II\x2b\0")
        || bytes.starts_with(b"MM\0\x2b")
    {
        Some("image/tiff")
    } else {
        None
    };
    if let (Some(declared), Some(actual)) = (media, sniff) {
        ensure!(
            declared == actual,
            "Depth media type conflicts with container signature"
        );
    }
    match media
        .or(sniff)
        .context("Unknown encoded depth; RVL requires explicit application/rvl media type")?
    {
        "image/png" => {
            let mut decoder =
                png::Decoder::new_with_limits(Cursor::new(bytes), png::Limits { bytes: LIMIT });
            let header = decoder.read_header_info()?;
            ensure!(
                header.color_type == png::ColorType::Grayscale
                    && matches!(
                        header.bit_depth,
                        png::BitDepth::Eight | png::BitDepth::Sixteen
                    ),
                "Depth PNG must be grayscale U8 or U16"
            );
            dimensions(
                header.width,
                header.height,
                if header.bit_depth == png::BitDepth::Sixteen {
                    2
                } else {
                    1
                },
            )?;
            let mut reader = decoder.read_info()?;
            let info = reader.info();
            let (w, h, bits) = (info.width, info.height, info.bit_depth);
            ensure!(
                info.color_type == png::ColorType::Grayscale
                    && matches!(bits, png::BitDepth::Eight | png::BitDepth::Sixteen),
                "Depth PNG must be grayscale U8 or U16"
            );
            ensure!(
                info.animation_control.is_none(),
                "Animated depth PNG is unsupported"
            );
            dimensions(w, h, if bits == png::BitDepth::Eight { 1 } else { 2 })?;
            let size = reader
                .output_buffer_size()
                .context("PNG depth decoded size overflow")?;
            ensure!(size <= LIMIT, "Decoded depth source exceeds 64 MiB");
            let mut decoded = vec![0; size];
            reader.next_frame(&mut decoded)?;
            reader.finish()?; // Includes trailing chunks/IEND, detecting truncated containers.
            let values = if bits == png::BitDepth::Eight {
                decoded.into_iter().map(u16::from).collect()
            } else {
                decoded
                    .chunks_exact(2)
                    .map(|v| u16::from_be_bytes(v.try_into().unwrap()))
                    .collect()
            };
            finish(
                w,
                h,
                values,
                meter,
                if bits == png::BitDepth::Eight {
                    "png-u8"
                } else {
                    "png-u16"
                },
            )
        }
        "image/tiff" => {
            use tiff::decoder::{Decoder, DecodingResult, Limits};
            let mut limits = Limits::default();
            limits.decoding_buffer_size = LIMIT;
            limits.intermediate_buffer_size = LIMIT; // IFD parsing in Decoder::new retains its stricter 1 MiB default.
            let mut decoder = Decoder::new(Cursor::new(bytes))?.with_limits(limits);
            let (w, h) = decoder.dimensions()?;
            let color = decoder.colortype()?;
            ensure!(
                decoder
                    .find_tag_unsigned::<u32>(tiff::tags::Tag::Orientation)?
                    .unwrap_or(1)
                    == 1,
                "Unsupported TIFF orientation; expected top-left"
            );
            ensure!(
                decoder.get_tag_u32(tiff::tags::Tag::PhotometricInterpretation)? == 1,
                "Unsupported TIFF photometric layout; expected BlackIsZero grayscale"
            );
            let size = match color {
                tiff::ColorType::Gray(8) => 1,
                tiff::ColorType::Gray(16) => 2,
                tiff::ColorType::Gray(32) => 4,
                _ => bail!("Unsupported TIFF layout; expected single grayscale U8/U16/F32 image"),
            };
            dimensions(w, h, size)?;
            let samples = decoder
                .find_tag_unsigned_vec::<u16>(tiff::tags::Tag::SampleFormat)?
                .unwrap_or_else(|| vec![1]);
            ensure!(
                samples.len() == 1 && matches!((size, samples[0]), (1 | 2, 1) | (4, 3)),
                "Unsupported TIFF sample type; expected U8/U16/F32"
            );
            ensure!(
                !decoder.more_images(),
                "Multiple TIFF images are unsupported"
            );
            let result = decoder.read_image()?;
            let (values, output_meter, name) = match result {
                DecodingResult::U8(v) => (v.into_iter().map(u16::from).collect(), meter, "tiff-u8"),
                DecodingResult::U16(v) => (v, meter, "tiff-u16"),
                DecodingResult::F32(v) => (floats(v, meter)?, 1000., "tiff-f32"),
                _ => bail!("Unsupported TIFF sample type; expected U8/U16/F32"),
            };
            finish(w, h, values, output_meter, name)
        }
        "application/rvl" => {
            let metadata = re_rvl::RosRvlMetadata::parse(bytes)?;
            dimensions(metadata.width, metadata.height, 4)?;
            ensure!(
                metadata.depth_quant_a.is_finite()
                    && metadata.depth_quant_b.is_finite()
                    && metadata.depth_quant_a >= 0.,
                "Invalid RVL quantization parameters"
            );
            let values = re_rvl::decode_rvl_with_quantization(bytes, &metadata)?;
            let (values, output_meter, name) = if metadata.has_quantization() {
                (floats(values, meter)?, 1000., "rvl-inverse-f32")
            } else {
                (
                    values.into_iter().map(|v| v as u16).collect(),
                    meter,
                    "rvl-u16",
                )
            };
            finish(metadata.width, metadata.height, values, output_meter, name)
        }
        other => bail!("Unsupported depth media type: {other}"),
    }
}

pub fn reduce(source: &[u16], width: usize, height: usize, stride: usize) -> Vec<u16> {
    if stride == 1 {
        return source.to_vec();
    }
    let mut output = Vec::with_capacity(width.div_ceil(stride) * height.div_ceil(stride));
    let mut block = Vec::new();
    for y in (0..height).step_by(stride) {
        for x in (0..width).step_by(stride) {
            block.clear();
            for row in y..(y + stride).min(height) {
                block.extend(
                    source[row * width + x..row * width + (x + stride).min(width)]
                        .iter()
                        .copied()
                        .filter(|v| *v > 0),
                );
            }
            let value = if block.is_empty() {
                0
            } else {
                let median = (block.len() - 1) / 2;
                *block.select_nth_unstable(median).1
            };
            output.push(value);
        }
    }
    output
}

#[cfg(test)]
mod tests {
    use super::*;
    const PNG: &[u8] = include_bytes!("../../../../tests/fixtures/depth-formats/u16.png");
    const TIFF: &[u8] = include_bytes!("../../../../tests/fixtures/depth-formats/u16.tiff");
    const RVL: &[u8] = include_bytes!("../../../../tests/fixtures/depth-formats/u16.rvl");
    #[test]
    fn independent_containers_preserve_integer_values_and_dpth_bytes() -> Result<()> {
        for (bytes, media) in [(PNG, None), (TIFF, None), (RVL, Some("application/rvl"))] {
            let d = encoded(bytes, media, 500.)?;
            assert_eq!(d.values, [0, 1000, 2500, 65535]);
            assert_eq!(d.meter, 500.);
            assert_eq!(d.invalid, 1);
            let tile = rerun_xr_protocol::depth::DepthTile {
                width: 2,
                height: 2,
                meter: d.meter,
                values: d.values,
            };
            let payload = tile.encode()?;
            assert_eq!(
                &payload[payload.len() - 8..],
                &[0, 0, 232, 3, 196, 9, 255, 255]
            );
        }
        for bytes in [
            include_bytes!("../../../../tests/fixtures/depth-formats/u8.png").as_slice(),
            include_bytes!("../../../../tests/fixtures/depth-formats/u8.tiff").as_slice(),
        ] {
            assert_eq!(encoded(bytes, None, 1000.)?.values, [0, 1, 128, 255]);
        }
        Ok(())
    }
    #[test]
    fn fractional_and_inverse_samples_quantize_after_source_units() -> Result<()> {
        let d = encoded(
            include_bytes!("../../../../tests/fixtures/depth-formats/f32.tiff"),
            None,
            1.,
        )?;
        assert_eq!(d.values, [0, 1000, 2501, 0]);
        assert_eq!(d.meter, 1000.);
        assert_eq!(d.invalid, 2);
        let inverse = include_bytes!("../../../../tests/fixtures/depth-formats/inverse.rvl");
        assert_eq!(
            encoded(inverse, Some("application/rvl"), 1.)?.values,
            [0, 1000, 2000, 4000]
        );
        assert_eq!(
            encoded(inverse, Some("application/rvl"), 2.)?.values,
            [0, 500, 1000, 2000]
        );
        let format = re_sdk_types::components::ImageFormat::depth([2, 2], ChannelDatatype::F32);
        let d = raw(
            include_bytes!("../../../../tests/fixtures/depth-formats/fractional.f32"),
            &format,
            1.,
        )?;
        assert_eq!(d.values, [0, 1000, 2501, 0]);
        for (input, output) in [(1.0004, 1000), (2.5006, 2501), (65.5354, 65535)] {
            let actual = floats([input], 1.)?[0];
            assert_eq!(actual, output);
            assert!((f64::from(actual) / 1000. - f64::from(input)).abs() <= 0.0005);
        }
        Ok(())
    }
    #[test]
    fn malformed_mismatched_and_oversized_sources_are_rejected() {
        for bytes in [PNG, TIFF, RVL] {
            for length in [0, 1, 8, bytes.len() / 2] {
                assert!(
                    encoded(
                        &bytes[..length],
                        Some(if bytes == RVL {
                            "application/rvl"
                        } else if bytes == PNG {
                            "image/png"
                        } else {
                            "image/tiff"
                        }),
                        1000.
                    )
                    .is_err()
                );
            }
        }
        assert!(encoded(&PNG[..PNG.len() - 1], None, 1000.).is_err());
        assert!(encoded(PNG, Some("image/tiff"), 1000.).is_err());
        assert!(encoded(TIFF, Some("application/rvl"), 1000.).is_err());
        assert!(encoded(RVL, None, 1000.).is_err());
        assert!(encoded(PNG, Some("image/jpeg"), 1000.).is_err());
        for meter in [0., -1., f32::NAN, f32::INFINITY] {
            assert!(encoded(PNG, None, meter).is_err());
            assert!(floats([1.], meter).is_err());
        }
        for value in [0.0001, 65.536, 100000.] {
            assert!(floats([value], 1.).is_err());
        }
        assert_eq!(
            floats([f32::NAN, f32::INFINITY, -1., 0.], 1.).unwrap(),
            [0, 0, 0, 0]
        );
        for bytes in [
            include_bytes!("../../../../tests/fixtures/depth-formats/oversized.png").as_slice(),
            include_bytes!("../../../../tests/fixtures/depth-formats/rgb.tiff").as_slice(),
            include_bytes!("../../../../tests/fixtures/depth-formats/multipage.tiff").as_slice(),
            include_bytes!("../../../../tests/fixtures/depth-formats/signed.tiff").as_slice(),
        ] {
            assert!(encoded(bytes, None, 1000.).is_err());
        }
        assert!(dimensions(16384, 16384, 2).is_err());
        let mut huge = RVL.to_vec();
        huge[12..16].copy_from_slice(&16384_u32.to_le_bytes());
        huge[16..20].copy_from_slice(&16384_u32.to_le_bytes());
        assert!(encoded(&huge, Some("application/rvl"), 1000.).is_err());
        let mut huge = TIFF.to_vec();
        huge[18..22].copy_from_slice(&16384_u32.to_le_bytes());
        huge[30..34].copy_from_slice(&16384_u32.to_le_bytes());
        assert!(encoded(&huge, None, 1000.).is_err());
    }
    #[test]
    fn blocks_include_holes_outliers_lower_even_median_and_partial_edges() {
        assert_eq!(reduce(&[0, 100, 2, 65535, 3, 4], 3, 2, 2), [100, 2]);
        assert_eq!(reduce(&[1, 2, 3, 4], 2, 2, 2), [2]);
        assert_eq!(reduce(&[0; 9], 3, 3, 2), [0; 4]);
        assert_eq!(reduce(&[0, 0, 0, 0, 123, 0, 0, 0, 0], 3, 3, 3), [123]);
        let values = [0, 1, 2, 3, 4, 5, 6, 7, 8];
        assert_eq!(reduce(&values, 3, 3, 1), values);
        assert_eq!(reduce(&values, 3, 3, 2), [3, 2, 6, 8]);
    }
}
