//! Shared source image display conversion. Used by ordinary images and GridMap.
//! Numeric narrowing/YUV addressing/Bayer demosaic behavior is checked against
//! the independently executed original pinned GPU shaders.
use crate::palettes;
use anyhow::{Result, ensure};
use re_sdk_types::{
    components as c,
    encodings::{ChannelDatatype as D, ColorModel},
};
use rerun_xr_protocol::images::{MAX_IMAGE_PIXELS, MAX_TEXTURE_PIXELS};
#[derive(Clone, Debug)]
pub struct RgbaRaster {
    pub width: usize,
    pub height: usize,
    pub body: Vec<u8>,
}
fn small(width: usize, height: usize) -> bool {
    width <= 4096 && height <= 4096 && width * height <= MAX_IMAGE_PIXELS
}
fn allocated_pixels(width: usize, height: usize, halo: bool) -> usize {
    if small(width, height) || !halo {
        return width * height;
    }
    (width + 2 * (width.div_ceil(1278) - 1)) * (height + 2 * (height.div_ceil(718) - 1))
}
pub(crate) fn palette(id: u8) -> Result<palettes::Colormap> {
    use palettes::Colormap::*;
    Ok(match id {
        1 => Grayscale,
        2 => Inferno,
        3 => Magma,
        4 => Plasma,
        5 => Turbo,
        6 => Viridis,
        7 => CyanToYellow,
        8 => Spectral,
        9 => Twilight,
        10 => RvizMap,
        11 => RvizCostmap,
        12 => Costmap,
        _ => anyhow::bail!("Unsupported grid colormap"),
    })
}
fn half(bits: u16) -> f64 {
    let sign = if bits & 0x8000 == 0 { 1. } else { -1. };
    let exponent = (bits >> 10) & 31;
    let fraction = bits & 1023;
    sign * match exponent {
        0 => f64::from(fraction) * 2f64.powi(-24),
        31 => {
            if fraction == 0 {
                f64::INFINITY
            } else {
                f64::NAN
            }
        }
        _ => (1. + f64::from(fraction) / 1024.) * 2f64.powi(i32::from(exponent) - 15),
    }
}
fn scalar(kind: D, bytes: &[u8]) -> f64 {
    match kind {
        D::U8 => f64::from(bytes[0]),
        D::I8 => f64::from(bytes[0] as i8),
        D::U16 => f64::from(u16::from_le_bytes(bytes.try_into().unwrap())),
        D::I16 => f64::from(i16::from_le_bytes(bytes.try_into().unwrap())),
        D::U32 => f64::from(u32::from_le_bytes(bytes.try_into().unwrap())),
        D::I32 => f64::from(i32::from_le_bytes(bytes.try_into().unwrap())),
        D::U64 => u64::from_le_bytes(bytes.try_into().unwrap()) as f64,
        D::I64 => i64::from_le_bytes(bytes.try_into().unwrap()) as f64,
        D::F16 => half(u16::from_le_bytes(bytes.try_into().unwrap())),
        D::F32 => f64::from(f32::from_le_bytes(bytes.try_into().unwrap())),
        D::F64 => f64::from_le_bytes(bytes.try_into().unwrap()),
    }
}
fn gpu_scalar(kind: D, bytes: &[u8]) -> f32 {
    match kind {
        D::U64 => u64::from_le_bytes(bytes.try_into().unwrap()) as f32,
        D::I64 => i64::from_le_bytes(bytes.try_into().unwrap()) as f32,
        _ => scalar(kind, bytes) as f32,
    }
}
fn range_heuristic(min: f64, max: f64, float: bool) -> [f64; 2] {
    if !min.is_finite() || !max.is_finite() || (float && min >= 0. && max <= 1.) {
        [0., 1.]
    } else if min >= 0. && max <= 255. {
        [0., 255.]
    } else if min == max {
        [min - 1., max + 1.]
    } else {
        [min, max]
    }
}
fn linear(value: f64) -> f64 {
    if value <= 0.04045 {
        value / 12.92
    } else {
        ((value + 0.055) / 1.055).powf(2.4)
    }
}
fn srgb(value: f64) -> f64 {
    if value <= 0.0031308 {
        12.92 * value
    } else {
        1.055 * value.powf(1. / 2.4) - 0.055
    }
}
fn byte(value: f64) -> u8 {
    (value.clamp(0., 1.) * 255.).round() as u8
}
/// Decode every image pixel format exposed by the pinned SDK, keeping semantic maps discrete.
/// The raster intentionally becomes RGBA8, as required by the GridMap M2 payload contract.
pub type RasterConversion = (RgbaRaster, [f64; 2], usize, bool, Option<String>);
pub fn rgba_raster(
    format: &c::ImageFormat,
    buffer: &[u8],
    map: Option<c::Colormap>,
    max_pixels: usize,
) -> Result<RasterConversion> {
    let (width, height) = (format.0.width as usize, format.0.height as usize);
    ensure!(
        width > 0 && height > 0 && max_pixels > 0 && max_pixels <= MAX_TEXTURE_PIXELS,
        "Invalid grid raster dimensions/budget"
    );
    ensure!(
        width
            .checked_mul(height)
            .and_then(|pixels| pixels.checked_mul(64))
            .is_some(),
        "Grid raster dimensions overflow byte accounting"
    );
    ensure!(
        buffer.len() == crate::image_pixels::image_byte_length(format)?,
        "Grid raster byte length does not match pinned ImageFormat"
    );
    let discrete = format.0.pixel_format.is_none()
        && format.color_model() == ColorModel::L
        && format.datatype() == D::U8
        && map.is_some_and(|value| (value as u8) >= 10);
    let (mut dw, mut dh) = (width, height);
    if allocated_pixels(width, height, !discrete) > max_pixels {
        let (mut lo, mut hi) = (0f64, 1f64);
        for _ in 0..64 {
            let mid = (lo + hi) * 0.5;
            let w = ((width as f64 * mid).floor() as usize).max(1);
            let h = ((height as f64 * mid).floor() as usize).max(1);
            if allocated_pixels(w, h, !discrete) <= max_pixels {
                lo = mid;
                dw = w;
                dh = h;
            } else {
                hi = mid;
            }
        }
    }
    let stride = ((width as f64 / dw as f64).max(height as f64 / dh as f64)).ceil() as usize;
    let kind = format.datatype();
    let channels = match format.color_model() {
        ColorModel::L => 1,
        ColorModel::RGB | ColorModel::BGR => 3,
        ColorModel::RGBA | ColorModel::BGRA => 4,
    };
    let size = kind.bits() / 8;
    let mut min = f64::INFINITY;
    let mut max = f64::NEG_INFINITY;
    if format.0.pixel_format.is_none() {
        for bytes in buffer.chunks_exact(size) {
            let value = scalar(kind, bytes);
            if value.is_finite() {
                min = min.min(value);
                max = max.max(value);
            }
        }
    }
    let range = range_heuristic(min, max, kind.is_float());
    let srgb_input = min >= 0. && max <= 255.;
    let map = if format.0.pixel_format.is_none() && channels == 1 {
        map
    } else {
        None
    };
    let semantic = map.is_some_and(|map| (map as u8) >= 10) && kind == D::U8;
    let ignored = map.is_some_and(|map| (map as u8) >= 10) && kind != D::U8;
    let effective = if ignored { None } else { map };
    let palette = effective.map(|map| palette(map as u8)).transpose()?;
    let mapping_range = if semantic { [0., 255.] } else { range };
    let decode = |x: usize, y: usize| -> Result<[u8; 4]> {
        if let Some(pixel) = format.0.pixel_format {
            if let Some(pattern) = pixel.bayer_pattern() {
                // Keep the original WGSL's fractional linear demosaic values until sRGB encoding.
                let own = pattern.channel_at([x as u32, y as u32]);
                let mut sums = [0.; 3];
                let mut counts = [0u32; 3];
                for sy in y.saturating_sub(1)..=(y + 1).min(height - 1) {
                    for sx in x.saturating_sub(1)..=(x + 1).min(width - 1) {
                        let channel = pattern.channel_at([sx as u32, sy as u32]);
                        if channel != own {
                            sums[channel] += f64::from(buffer[sy * width + sx]);
                            counts[channel] += 1;
                        }
                    }
                }
                let mut rgb = std::array::from_fn::<_, 3, _>(|channel| {
                    sums[channel] / f64::from(counts[channel].max(1))
                });
                rgb[own] = f64::from(buffer[y * width + x]);
                return Ok([
                    byte(srgb(rgb[0] / 255.)),
                    byte(srgb(rgb[1] / 255.)),
                    byte(srgb(rgb[2] / 255.)),
                    255,
                ]);
            }
            let rgb = crate::image_pixels::decode_yuv_srgb(
                pixel,
                buffer,
                [width as u32, height as u32],
                [x as u32, y as u32],
            )?;
            return Ok([
                byte(f64::from(rgb[0])),
                byte(f64::from(rgb[1])),
                byte(f64::from(rgb[2])),
                255,
            ]);
        }
        let offset = (y * width + x) * channels * size;
        let component = |channel: usize| {
            gpu_scalar(
                kind,
                &buffer[offset + channel * size..offset + (channel + 1) * size],
            )
        };
        if channels == 1 {
            let value = component(0);
            let t = (value - mapping_range[0] as f32)
                / (mapping_range[1] as f32 - mapping_range[0] as f32);
            return Ok(if let Some(palette) = palette {
                palettes::colormap_srgba(palette, if t.is_nan() { 0. } else { t.clamp(0., 1.) })
            } else {
                // Original decode_color emits ERROR_RGBA for invalid sRGB,
                // then OffGrayscale repeats its red channel (white).
                if srgb_input && !(0.0..=1.0).contains(&t) {
                    return Ok([255, 255, 255, 255]);
                }
                let g = byte(f64::from(t));
                [g, g, g, 255]
            });
        }
        let normalized = |channel: usize| {
            f64::from((component(channel) - range[0] as f32) / (range[1] as f32 - range[0] as f32))
        };
        let (mut r, g, mut b) = (normalized(0), normalized(1), normalized(2));
        if matches!(format.color_model(), ColorModel::BGR | ColorModel::BGRA) {
            std::mem::swap(&mut r, &mut b);
        }
        if srgb_input && ![r, g, b].iter().all(|value| (0.0..=1.).contains(value)) {
            return Ok([255, 0, 255, 255]);
        }
        let convert = |value| byte(if srgb_input { value } else { srgb(value) });
        Ok([
            convert(r),
            convert(g),
            convert(b),
            if channels == 4 {
                byte(normalized(3))
            } else {
                255
            },
        ])
    };
    let mut rgba = Vec::with_capacity(dw * dh * 4);
    for y in 0..dh {
        for x in 0..dw {
            if semantic || (dw == width && dh == height) {
                let sx = ((2 * x + 1) * width / (2 * dw)).min(width - 1);
                let sy = ((2 * y + 1) * height / (2 * dh)).min(height - 1);
                rgba.extend(decode(sx, sy)?);
            } else {
                let x0 = x as f64 * width as f64 / dw as f64;
                let x1 = (x + 1) as f64 * width as f64 / dw as f64;
                let y0 = y as f64 * height as f64 / dh as f64;
                let y1 = (y + 1) as f64 * height as f64 / dh as f64;
                let mut sum = [0.; 4];
                let mut area = 0.;
                for sy in y0.floor() as usize..(y1.ceil() as usize).min(height) {
                    for sx in x0.floor() as usize..(x1.ceil() as usize).min(width) {
                        let weight = (x1.min((sx + 1) as f64) - x0.max(sx as f64))
                            * (y1.min((sy + 1) as f64) - y0.max(sy as f64));
                        let color = decode(sx, sy)?;
                        let alpha = f64::from(color[3]) / 255.;
                        for channel in 0..3 {
                            sum[channel] +=
                                linear(f64::from(color[channel]) / 255.) * alpha * weight;
                        }
                        sum[3] += alpha * weight;
                        area += weight;
                    }
                }
                rgba.extend([
                    byte(srgb(if sum[3] > 0. { sum[0] / sum[3] } else { 0. })),
                    byte(srgb(if sum[3] > 0. { sum[1] / sum[3] } else { 0. })),
                    byte(srgb(if sum[3] > 0. { sum[2] / sum[3] } else { 0. })),
                    byte(sum[3] / area),
                ]);
            }
        }
    }
    Ok((
        RgbaRaster {
            width: dw,
            height: dh,
            body: rgba,
        },
        mapping_range,
        stride,
        semantic,
        ignored.then(|| {
            "Discrete occupancy colormaps require L/U8; original grayscale shown".to_owned()
        }),
    ))
}
