use super::extract::pose;
use anyhow::{Result, ensure};
use glam::{DAffine3, DVec3};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes::GridMap as G, components as c};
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
pub use crate::image_color::{RgbaRaster, rgba_raster};
fn small(width: usize, height: usize) -> bool {
    width <= 4096 && height <= 4096 && width * height <= MAX_IMAGE_PIXELS
}
#[cfg(test)]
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
    use re_sdk_types::encodings::{ChannelDatatype as D, ColorModel};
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
