use super::{
    extract::{palette, pose},
    palettes,
};
use anyhow::{Result, ensure};
use glam::{DAffine3, DVec3};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{
    archetypes::GridMap as G,
    components as c,
    encodings::{ChannelDatatype as D, ColorModel},
};
use rerun_xr_protocol::images::{FORMAT_RGBA8, ImageTile, MAX_IMAGE_PIXELS, MAX_TEXTURE_PIXELS};
#[derive(Clone, Debug)]
pub struct GridRaster {
    pub tiles: Vec<GridRasterTile>,
    pub allocated_pixels: usize,
    pub delivered_resolution: [u32; 2],
    pub quad: [[f64; 3]; 4],
    pub opacity: f32,
    pub draw_order: f32,
    pub filter_min: u8,
    pub filter_mag: u8,
    pub source_resolution: [u32; 2],
    pub source_pixels: usize,
    pub delivered_pixels: usize,
    pub density_method: String,
    /// Pixel reservation including old/new epochs; filled by aggregate allocation.
    pub reserved_pixels: usize,
    pub temporal_overlap: bool,
    pub reduction_stride: usize,
    pub colormap: u8,
    pub source_range: [f64; 2],
    pub warning: Option<String>,
}
#[derive(Clone, Debug)]
pub struct GridRasterTile {
    pub texture: ImageTile,
    pub quad: [[f64; 3]; 4],
    pub uv_rect: [f32; 4],
}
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
pub(super) fn allocated_pixels_bounded(width: usize, height: usize, halo: bool) -> usize {
    let pixels = if width <= 4096
        && height <= 4096
        && width.saturating_mul(height) <= MAX_IMAGE_PIXELS
        || !halo
    {
        width.saturating_mul(height)
    } else {
        width
            .saturating_add(2usize.saturating_mul(width.div_ceil(1278).saturating_sub(1)))
            .saturating_mul(
                height
                    .saturating_add(2usize.saturating_mul(height.div_ceil(718).saturating_sub(1))),
            )
    };
    pixels.clamp(1, MAX_TEXTURE_PIXELS)
}
fn texture_tiles(image: RgbaRaster, quad: [[f64; 3]; 4], halo: bool) -> Vec<GridRasterTile> {
    let width = image.width;
    let height = image.height;
    if small(width, height) {
        return vec![GridRasterTile {
            texture: ImageTile {
                width: width as u16,
                height: height as u16,
                format: FORMAT_RGBA8,
                body: image.body,
            },
            quad,
            uv_rect: [0., 0., 1., 1.],
        }];
    }
    let edge = usize::from(halo);
    let interior_w = 1280 - edge * 2;
    let interior_h = 720 - edge * 2;
    let mut tiles = Vec::new();
    for y in (0..height).step_by(interior_h) {
        for x in (0..width).step_by(interior_w) {
            let right = (x + interior_w).min(width);
            let bottom = (y + interior_h).min(height);
            let left = x.saturating_sub(edge);
            let top = y.saturating_sub(edge);
            let end_x = (right + edge).min(width);
            let end_y = (bottom + edge).min(height);
            let (tw, th) = (end_x - left, end_y - top);
            let mut body = Vec::with_capacity(tw * th * 4);
            for row in top..end_y {
                body.extend_from_slice(
                    &image.body[(row * width + left) * 4..(row * width + end_x) * 4],
                );
            }
            let at = |u: f64, v: f64| {
                std::array::from_fn(|axis| {
                    quad[0][axis]
                        + u * (quad[1][axis] - quad[0][axis])
                        + v * (quad[3][axis] - quad[0][axis])
                })
            };
            let tile_quad = [
                at(x as f64 / width as f64, y as f64 / height as f64),
                at(right as f64 / width as f64, y as f64 / height as f64),
                at(right as f64 / width as f64, bottom as f64 / height as f64),
                at(x as f64 / width as f64, bottom as f64 / height as f64),
            ];
            tiles.push(GridRasterTile {
                texture: ImageTile {
                    width: tw as u16,
                    height: th as u16,
                    format: FORMAT_RGBA8,
                    body,
                },
                quad: tile_quad,
                uv_rect: [
                    (x - left) as f32 / tw as f32,
                    (y - top) as f32 / th as f32,
                    (right - x) as f32 / tw as f32,
                    (bottom - y) as f32 / th as f32,
                ],
            });
        }
    }
    tiles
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
pub(crate) fn extract_raster(
    db: &EntityDb,
    data: &LatestAtQuery,
    current: &LatestAtQuery,
    path: &EntityPath,
    root_from_entity: [f64; 12],
    max_pixels: usize,
) -> Result<Option<GridRaster>> {
    let raw = G::descriptor_data().component;
    let format = G::descriptor_format().component;
    let map = G::descriptor_colormap().component;
    let result = db.latest_at(data, path, [raw, format, map]);
    let buffers = result
        .component_batch::<c::ImageBuffer>(raw)
        .unwrap_or_default();
    let formats = result
        .component_batch::<c::ImageFormat>(format)
        .unwrap_or_default();
    let maps = result
        .component_batch::<c::Colormap>(map)
        .unwrap_or_default();
    if buffers.is_empty() {
        return Ok(None);
    }
    ensure!(
        buffers.len() == 1 && formats.len() == 1 && maps.len() <= 1,
        "GridMap requires one raster buffer/format and uniform palette"
    );
    let format = &formats[0];
    let source_resolution = [format.0.width, format.0.height];
    let colormap = maps.first().copied().unwrap_or_default();
    let (texture, source_range, reduction_stride, semantic, warning) =
        rgba_raster(format, &buffers[0].0, Some(colormap), max_pixels)?;
    let cell = G::descriptor_cell_size().component;
    let translation = G::descriptor_translation().component;
    let quaternion = G::descriptor_quaternion().component;
    let axis = G::descriptor_rotation_axis_angle().component;
    let opacity = G::descriptor_opacity().component;
    let order = G::descriptor_draw_order().component;
    let result = db.latest_at(
        current,
        path,
        [cell, translation, quaternion, axis, opacity, order],
    );
    let sizes = result
        .component_batch::<c::CellSize>(cell)
        .unwrap_or_default();
    let translations = result
        .component_batch::<c::Translation3D>(translation)
        .unwrap_or_default();
    let rotations = result
        .component_batch::<c::RotationQuat>(quaternion)
        .unwrap_or_default();
    let axes = result
        .component_batch::<c::RotationAxisAngle>(axis)
        .unwrap_or_default();
    let opacities = result
        .component_batch::<c::Opacity>(opacity)
        .unwrap_or_default();
    let orders = result
        .component_batch::<c::DrawOrder>(order)
        .unwrap_or_default();
    ensure!(
        [
            sizes.len(),
            translations.len(),
            rotations.len(),
            axes.len(),
            opacities.len(),
            orders.len()
        ]
        .iter()
        .all(|count| *count <= 1),
        "GridMap pose/material fields must be uniform"
    );
    let cell = f64::from(sizes.first().map(|value| value.0.0).unwrap_or(0.01));
    let opacity = opacities.first().map(|value| value.0.0).unwrap_or(1.);
    let draw_order = orders.first().map(|value| value.0.0).unwrap_or(-10.);
    ensure!(
        cell.is_finite() && cell > 0. && opacity.is_finite() && draw_order.is_finite(),
        "Invalid GridMap cell size/opacity/draw order"
    );
    let transform = DAffine3::from_cols_array(&root_from_entity)
        * pose(
            translations.first().map(|value| value.0.0),
            rotations.first().map(|value| value.0.xyzw()),
            axes.first().copied(),
        )?;
    let (w, h) = (
        f64::from(source_resolution[0]) * cell,
        f64::from(source_resolution[1]) * cell,
    );
    let quad = [[0., h, 0.], [w, h, 0.], [w, 0., 0.], [0., 0., 0.]].map(|point| {
        transform
            .transform_point3(DVec3::from_array(point))
            .to_array()
    });
    ensure!(
        quad.iter()
            .flatten()
            .all(|value| value.is_finite() && value.abs() <= f64::from(f32::MAX)),
        "GridMap transformed corners exceed renderer coordinate range"
    );
    let delivered_resolution = [texture.width as u32, texture.height as u32];
    let delivered_pixels = texture.width * texture.height;
    let tiles = texture_tiles(texture, quad, !semantic);
    let allocated_pixels = tiles
        .iter()
        .map(|tile| usize::from(tile.texture.width) * usize::from(tile.texture.height))
        .sum();
    Ok(Some(GridRaster {
        tiles,
        allocated_pixels,
        delivered_resolution,
        quad,
        opacity: opacity.clamp(0., 1.),
        draw_order,
        filter_min: if semantic { 1 } else { 2 },
        filter_mag: 1,
        source_resolution,
        source_pixels: source_resolution[0] as usize * source_resolution[1] as usize,
        delivered_pixels,
        density_method: if semantic {
            "nearest representative categorical cell"
        } else {
            "fractional area average of premultiplied linear RGBA"
        }
        .into(),
        reserved_pixels: allocated_pixels,
        temporal_overlap: false,
        reduction_stride,
        colormap: colormap as u8,
        source_range,
        warning,
    }))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn small_and_wide_rasters_preserve_single_texture_contract() {
        for (width, height) in [(1280, 720), (4096, 1), (1, 4096)] {
            let body = vec![0; width * height * 4];
            let tiles = texture_tiles(
                RgbaRaster {
                    width,
                    height,
                    body,
                },
                [[0.; 3]; 4],
                true,
            );
            assert_eq!(tiles.len(), 1);
            assert_eq!(tiles[0].uv_rect, [0., 0., 1., 1.]);
            assert_eq!(
                usize::from(tiles[0].texture.width) * usize::from(tiles[0].texture.height),
                width * height
            );
        }
    }
    #[test]
    fn large_raster_halos_are_exact_neighbor_pixels_and_quad_edges_match() {
        let (width, height) = (1300, 720);
        let body: Vec<u8> = (0..width * height)
            .flat_map(|index| [(index % 251) as u8, 0, 0, 255])
            .collect();
        let quad = [[0., 0., 0.], [13., 0., 0.], [13., -7.2, 0.], [0., -7.2, 0.]];
        let tiles = texture_tiles(
            RgbaRaster {
                width,
                height,
                body: body.clone(),
            },
            quad,
            true,
        );
        assert_eq!(tiles.len(), 4);
        assert!(tiles.iter().all(|tile| usize::from(tile.texture.width)
            * usize::from(tile.texture.height)
            <= MAX_IMAGE_PIXELS));
        assert_eq!(
            tiles
                .iter()
                .map(|tile| usize::from(tile.texture.width) * usize::from(tile.texture.height))
                .sum::<usize>(),
            allocated_pixels(width, height, true)
        );
        assert_eq!(tiles[0].quad[1], tiles[1].quad[0]);
        assert_eq!(tiles[0].quad[2], tiles[1].quad[3]);
        let first = &tiles[0].texture;
        let next = &tiles[1].texture;
        assert_eq!(
            &first.body[(usize::from(first.width) - 2) * 4..usize::from(first.width) * 4],
            &next.body[..8]
        );
        assert_eq!(tiles[0].quad[3], tiles[2].quad[0]);
    }
    #[test]
    fn high_aspect_and_halo_budget_fit_keep_full_extent_without_integer_stride_overreduction()
    -> Result<()> {
        let format = c::ImageFormat::from_color_model([1300, 720], ColorModel::L, D::U8);
        let source = vec![127; 1300 * 720];
        let (image, _, _, _, _) =
            rgba_raster(&format, &source, Some(c::Colormap::Grayscale), 1300 * 720)?;
        assert!(image.width > 1200 && image.height > 700);
        assert!(allocated_pixels(image.width, image.height, true) <= 1300 * 720);
        let format = c::ImageFormat::from_color_model([10000, 1], ColorModel::L, D::U8);
        let (image, _, _, _, _) = rgba_raster(&format, &vec![0; 10000], None, 1000)?;
        assert_eq!((image.width, image.height), (1000, 1));
        Ok(())
    }
    #[test]
    fn malformed_huge_image_format_returns_error_before_sdk_length_overflow() {
        let format =
            c::ImageFormat::from_color_model([u32::MAX, u32::MAX], ColorModel::RGBA, D::F64);
        assert!(rgba_raster(&format, &[], None, 100).is_err());
    }
}
