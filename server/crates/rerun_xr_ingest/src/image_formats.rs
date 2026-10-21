//! Shared pinned image conversion: original numeric channels, YUV and Bayer.
//! Converted pixels are straight-alpha sRGBA8; original source dimensions and
//! datatype remain metadata. Display normalization intentionally narrows to f32,
//! exactly like the pinned GPU upload path (not arbitrary precision rendering).
use anyhow::{Result, ensure};
use re_sdk_types::{
    components as c,
    encodings::{ChannelDatatype as D, ColorModel},
};
use rerun_xr_protocol::images::{FORMAT_RGBA8, ImageTile, MAX_IMAGE_PIXELS};

pub struct ConvertedImage {
    pub tile: ImageTile,
    pub source_range: [f64; 2],
    pub source_format: String,
    pub density_method: &'static str,
}
/// Pinned-SDK image formats use the already independently checked GridMap
/// converter. This reuses corrected WGSL YUV addressing and fractional Bayer
/// demosaicing instead of the upstream CPU helper's odd-column/row errors.
pub fn color(format: &c::ImageFormat, bytes: &[u8], max_pixels: usize) -> Result<ConvertedImage> {
    ensure!(
        (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
        "Invalid image pixel budget"
    );
    ensure!(
        format.0.width > 0
            && format.0.height > 0
            && format.0.width <= 16384
            && format.0.height <= 16384,
        "Invalid image dimensions"
    );
    ensure!(
        bytes.len() <= rerun_xr_protocol::MAX_PAYLOAD,
        "Image exceeds source byte budget"
    );
    let (mut rgba, range, _, _, _) =
        crate::image_color::rgba_raster(format, bytes, None, max_pixels)?;
    // Wire IMG axes are bounded independently of pixel count (e.g.16384x1).
    if rgba.width > 4096 || rgba.height > 4096 {
        let (width, height) = fit(rgba.width, rgba.height, max_pixels);
        rgba.body = reduce(&rgba.body, rgba.width, rgba.height, width, height, false);
        rgba.width = width;
        rgba.height = height;
    }
    let tile = ImageTile {
        width: rgba.width as u16,
        height: rgba.height as u16,
        format: FORMAT_RGBA8,
        body: rgba.body,
    };
    tile.encode()?;
    Ok(ConvertedImage {
        tile,
        source_range: range,
        source_format: format!(
            "{:?}/{:?}/{:?}",
            format.datatype(),
            format.color_model(),
            format.0.pixel_format
        ),
        density_method: "fractional area premultiplied linear RGBA",
    })
}
/// Class IDs use nearest representative sampling; colors are never averaged
/// across class boundaries. Unknown u16 IDs receive pinned automatic colors;
/// samples beyond the maximum u16 class atlas resolve transparent as upstream.
pub fn segmentation(
    format: &c::ImageFormat,
    bytes: &[u8],
    max_pixels: usize,
    context: Option<&c::AnnotationContext>,
) -> Result<ConvertedImage> {
    ensure!(
        format.0.pixel_format.is_none() && format.color_model() == ColorModel::L,
        "Segmentation requires numeric single-channel ImageFormat"
    );
    let (w, h) = (format.0.width as usize, format.0.height as usize);
    ensure!(
        w > 0 && h > 0 && w <= 16384 && h <= 16384 && (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
        "Invalid segmentation dimensions/budget"
    );
    let size = format.datatype().bits() / 8;
    ensure!(
        w.checked_mul(h).and_then(|n| n.checked_mul(size)) == Some(bytes.len())
            && bytes.len() <= rerun_xr_protocol::MAX_PAYLOAD,
        "Segmentation byte length mismatch"
    );
    let max_class = bytes
        .chunks_exact(size)
        .map(|bytes| scalar(format.datatype(), bytes))
        .fold(f64::NEG_INFINITY, f64::max);
    ensure!(
        max_class >= 0.,
        "Pinned segmentation atlas has no nonnegative class index"
    );
    let (dw, dh) = fit(w, h, max_pixels);
    let mut rgba = Vec::with_capacity(dw * dh * 4);
    let mut cache = std::collections::BTreeMap::new();
    for y in 0..dh {
        for x in 0..dw {
            let sx = ((2 * x + 1) * w / (2 * dw)).min(w - 1);
            let sy = ((2 * y + 1) * h / (2 * dh)).min(h - 1);
            let at = (sy * w + sx) * size;
            let value = scalar(format.datatype(), &bytes[at..at + size]);
            // Original GPU converts the scalar to f32 before rounded atlas lookup.
            // Nonfinite and out-of-u16 classes are deliberately diagnosed by tests,
            // not silently wrapped through a u16 cast.
            let id = (value as f32).round();
            if !id.is_finite() || id > 65535. {
                rgba.extend([0, 0, 0, 0]);
                continue;
            }
            let id = id.max(0.) as u16;
            let color = cache.entry(id).or_insert_with(|| {
                crate::annotations::info(context, id, None)
                    .and_then(|info| info.color)
                    .map(|color| color.to_array())
                    .unwrap_or_else(|| crate::annotations::auto_color(id))
            });
            rgba.extend(*color);
        }
    }
    let tile = ImageTile {
        width: dw as u16,
        height: dh as u16,
        format: FORMAT_RGBA8,
        body: rgba,
    };
    tile.encode()?;
    Ok(ConvertedImage {
        tile,
        source_range: [0., 65535.],
        source_format: format!("segmentation/{:?}", format.datatype()),
        density_method: "nearest source class representative; lossless RGBA/PNG",
    })
}
pub fn fit(w: usize, h: usize, cap: usize) -> (usize, usize) {
    let ratio = (cap as f64 / (w * h) as f64)
        .sqrt()
        .min(1.)
        .min(4096. / w.max(h) as f64);
    let (mut dw, mut dh) = (
        ((w as f64 * ratio).floor() as usize).max(1),
        ((h as f64 * ratio).floor() as usize).max(1),
    );
    while dw * dh > cap {
        if dw >= dh { dw -= 1 } else { dh -= 1 }
    }
    (dw, dh)
}
fn linear(v: f64) -> f64 {
    if v <= 0.04045 {
        v / 12.92
    } else {
        ((v + 0.055) / 1.055).powf(2.4)
    }
}
fn srgb(v: f64) -> f64 {
    if v <= 0.0031308 {
        v * 12.92
    } else {
        1.055 * v.powf(1. / 2.4) - 0.055
    }
}
fn byte(v: f64) -> u8 {
    (v.clamp(0., 1.) * 255.).round() as u8
}
pub fn reduce(
    source: &[u8],
    w: usize,
    h: usize,
    dw: usize,
    dh: usize,
    categorical: bool,
) -> Vec<u8> {
    if w == dw && h == dh {
        return source.to_vec();
    }
    let mut out = Vec::with_capacity(dw * dh * 4);
    for y in 0..dh {
        for x in 0..dw {
            if categorical {
                let sx = ((2 * x + 1) * w / (2 * dw)).min(w - 1);
                let sy = ((2 * y + 1) * h / (2 * dh)).min(h - 1);
                out.extend_from_slice(&source[(sy * w + sx) * 4..(sy * w + sx + 1) * 4]);
                continue;
            }
            let x0 = x as f64 * w as f64 / dw as f64;
            let x1 = (x + 1) as f64 * w as f64 / dw as f64;
            let y0 = y as f64 * h as f64 / dh as f64;
            let y1 = (y + 1) as f64 * h as f64 / dh as f64;
            let mut sum = [0.; 4];
            let mut area = 0.;
            for sy in y0.floor() as usize..(y1.ceil() as usize).min(h) {
                for sx in x0.floor() as usize..(x1.ceil() as usize).min(w) {
                    let weight = (x1.min((sx + 1) as f64) - x0.max(sx as f64))
                        * (y1.min((sy + 1) as f64) - y0.max(sy as f64));
                    let at = (sy * w + sx) * 4;
                    let alpha = source[at + 3] as f64 / 255.;
                    for c in 0..3 {
                        sum[c] += linear(source[at + c] as f64 / 255.) * alpha * weight;
                    }
                    sum[3] += alpha * weight;
                    area += weight;
                }
            }
            for value in &sum[..3] {
                out.push(byte(srgb(if sum[3] > 0. { value / sum[3] } else { 0. })))
            }
            out.push(byte(sum[3] / area));
        }
    }
    out
}
pub fn scalar(kind: D, b: &[u8]) -> f64 {
    match kind {
        D::U8 => b[0] as f64,
        D::I8 => (b[0] as i8) as f64,
        D::U16 => u16::from_le_bytes(b.try_into().unwrap()) as f64,
        D::I16 => i16::from_le_bytes(b.try_into().unwrap()) as f64,
        D::U32 => u32::from_le_bytes(b.try_into().unwrap()) as f64,
        D::I32 => i32::from_le_bytes(b.try_into().unwrap()) as f64,
        D::U64 => u64::from_le_bytes(b.try_into().unwrap()) as f64,
        D::I64 => i64::from_le_bytes(b.try_into().unwrap()) as f64,
        D::F32 => f32::from_le_bytes(b.try_into().unwrap()) as f64,
        D::F64 => f64::from_le_bytes(b.try_into().unwrap()),
        D::F16 => {
            let b = u16::from_le_bytes(b.try_into().unwrap());
            let sign = if b & 0x8000 == 0 { 1. } else { -1. };
            let e = (b >> 10) & 31;
            let f = b & 1023;
            sign * match e {
                0 => f as f64 * 2f64.powi(-24),
                31 => {
                    if f == 0 {
                        f64::INFINITY
                    } else {
                        f64::NAN
                    }
                }
                _ => (1. + f as f64 / 1024.) * 2f64.powi(e as i32 - 15),
            }
        }
    }
}

/// Precise synthetic supplement. Authentic Go2/TUM recordings remain acceptance
/// evidence for real replay; this fixture covers every pinned source encoding.
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    use re_sdk_types::{
        archetypes as a,
        encodings::{ColorModel as C, PixelFormat as P, Rgba32},
    };
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_complete_images").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "camera",
        &a::Pinhole::from_focal_length_and_resolution([64., 64.], [64., 48.])
            .with_image_plane_distance(1.),
    )?;
    rec.log_static(
        "camera/layers",
        &a::Transform3D::from_translation([3., 5., 0.]).with_scale([0.9, 1.1, 1.]),
    )?;
    rec.log_static(
        "/",
        &a::AnnotationContext::new([
            (0, "transparent", Rgba32::from_unmultiplied_rgba(0, 0, 0, 0)),
            (1, "red", Rgba32::from_unmultiplied_rgba(255, 0, 0, 128)),
            (2, "green", Rgba32::from_rgb(0, 255, 0)),
            (3, "blue", Rgba32::from_unmultiplied_rgba(0, 0, 255, 64)),
        ]),
    )?;
    let mut numeric_case = 0i64;
    for kind in [
        D::U8,
        D::I8,
        D::U16,
        D::I16,
        D::U32,
        D::I32,
        D::U64,
        D::I64,
        D::F16,
        D::F32,
        D::F64,
    ] {
        for model in [C::L, C::RGB, C::RGBA, C::BGR, C::BGRA] {
            let values: &[u8] = match model {
                C::L => &[64],
                C::RGB | C::BGR => &[16, 32, 64],
                C::RGBA | C::BGRA => &[16, 32, 64, 64],
            };
            let bytes = values
                .iter()
                .flat_map(|value| fixture_channel(kind, *value))
                .collect::<Vec<_>>();
            rec.set_time_sequence("frame", 90 + numeric_case * 3);
            numeric_case += 1;
            rec.log(
                "formats/numeric",
                &a::Image::new(bytes, c::ImageFormat::from_color_model([1, 1], model, kind)),
            )?;
        }
    }
    let oracle: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../tests/fixtures/image-formats/pinned-pixel-formats.json"
    ))?;
    for (packed_case, pixel) in [
        P::Y_U_V24_FullRange,
        P::Y_U_V24_LimitedRange,
        P::Y_U_V16_FullRange,
        P::Y_U_V16_LimitedRange,
        P::Y_U_V12_FullRange,
        P::Y_U_V12_LimitedRange,
        P::NV12,
        P::YUY2,
        P::Y8_FullRange,
        P::Y8_LimitedRange,
        P::BayerRGGB8,
        P::BayerBGGR8,
        P::BayerGBRG8,
        P::BayerGRBG8,
    ]
    .into_iter()
    .enumerate()
    {
        let case = oracle["cases"]
            .as_array()
            .unwrap()
            .iter()
            .find(|case| case["format"] == format!("{pixel:?}"))
            .unwrap();
        let bytes = case["raw_bytes"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_u64().unwrap() as u8)
            .collect::<Vec<_>>();
        rec.set_time_sequence("frame", 300 + packed_case as i64 * 3);
        rec.log(
            "packed/sample",
            &a::Image::new(bytes, c::ImageFormat::from_pixel_format([4, 4], pixel)),
        )?;
    }
    for frame in 0..=30 {
        rec.set_time_sequence("frame", frame);
        if frame == 12 {
            rec.log("camera/layers/points", &a::Clear::flat())?;
            rec.log(
                "camera/layers",
                &a::AnnotationContext::new(std::iter::empty::<
                    re_sdk_types::encodings::ClassDescriptionMapElem,
                >()),
            )?;
        }
        if frame == 15 {
            rec.log("camera/layers", &a::Clear::flat())?;
        }
        if !(15..18).contains(&frame) {
            let rgba = (0..64 * 48)
                .flat_map(|pixel| {
                    let x = pixel % 64;
                    let y = pixel / 64;
                    if x < 32 && y < 24 {
                        [64, 128, 192, 255]
                    } else if x >= 32 && y < 24 {
                        [192, 64, 128, 255]
                    } else if x < 32 {
                        [128, 192, 64, 255]
                    } else {
                        [32, 64, 128, 255]
                    }
                })
                .collect::<Vec<_>>();
            rec.log(
                "camera/layers",
                &a::Image::new(
                    rgba,
                    c::ImageFormat::from_color_model([64, 48], C::RGBA, D::U8),
                )
                .with_magnification_filter(if frame < 10 {
                    c::MagnificationFilter::Nearest
                } else if frame < 20 {
                    c::MagnificationFilter::Linear
                } else {
                    c::MagnificationFilter::Bicubic
                })
                .with_draw_order(-10.),
            )?;
            {
                use image::ImageEncoder as _;
                let mut png = Vec::new();
                image::codecs::png::PngEncoder::new(&mut png).write_image(
                    &[0, 255, 0, 64].repeat(64 * 48),
                    64,
                    48,
                    image::ExtendedColorType::Rgba8,
                )?;
                rec.log(
                    "camera/layers",
                    &a::EncodedImage::new(png)
                        .with_media_type(c::MediaType::png())
                        .with_draw_order(-5.),
                )?;
            }
            let classes = (0..64 * 48)
                .map(|pixel| {
                    if pixel % 64 < 32 {
                        if pixel / 64 < 24 { 0 } else { 1 }
                    } else if pixel / 64 < 24 {
                        2
                    } else {
                        3
                    }
                })
                .collect::<Vec<u8>>();
            rec.log(
                "camera/layers",
                &a::SegmentationImage::new(
                    classes,
                    c::ImageFormat::from_color_model([64, 48], C::L, D::U8),
                )
                .with_opacity(0.5)
                .with_draw_order(0.),
            )?;
        }
        if frame == 0 || frame == 18 {
            rec.log(
                "camera/layers/points",
                &a::Points2D::new([[8., 8.], [16., 8.]])
                    .with_radii([2.])
                    .with_colors([0xffff00ff_u32])
                    .with_labels(["literal <b>source</b>"])
                    .with_show_labels(true),
            )?;
            rec.log(
                "camera/layers/boxes",
                &a::Boxes2D::from_centers_and_half_sizes([[24., 16.]], [[5., 4.]])
                    .with_colors([0xffff0080_u32]),
            )?;
            rec.log(
                "camera/layers/lines",
                &a::LineStrips2D::new([vec![[4., 32.], [16., 40.], [28., 32.]]])
                    .with_colors([0x00ffffff_u32]),
            )?;
            rec.log(
                "camera/layers/arrows",
                &a::Arrows2D::from_vectors([[18., 10.]])
                    .with_origins([[36., 12.]])
                    .with_radii([1.2])
                    .with_colors([0x00ff00ff_u32]),
            )?;
            rec.log(
                "camera/layers/ellipses",
                &a::Ellipses2D::from_centers_and_half_sizes([[44., 34.]], [[9., 5.]])
                    .with_colors([0xff0000ff_u32]),
            )?;
        }
    }
    rec.flush_blocking()?;
    Ok(storage.take())
}
fn fixture_channel(kind: D, value: u8) -> Vec<u8> {
    match kind {
        D::U8 | D::I8 => vec![value],
        D::U16 => (value as u16).to_le_bytes().to_vec(),
        D::I16 => (value as i16).to_le_bytes().to_vec(),
        D::U32 => (value as u32).to_le_bytes().to_vec(),
        D::I32 => (value as i32).to_le_bytes().to_vec(),
        D::U64 => (value as u64).to_le_bytes().to_vec(),
        D::I64 => (value as i64).to_le_bytes().to_vec(),
        D::F16 => (match value {
            16 => 0x2c00u16,
            32 => 0x3000,
            64 => 0x3400,
            _ => 0,
        })
        .to_le_bytes()
        .to_vec(),
        D::F32 => (value as f32 / 256.).to_le_bytes().to_vec(),
        D::F64 => (value as f64 / 256.).to_le_bytes().to_vec(),
    }
}

#[cfg(test)]
#[path = "image_feature_tests.rs"]
mod feature_tests;
