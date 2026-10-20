//! Image panels: raw U8 luminance/RGB/RGBA, plus JPEG/PNG EncodedImage pass-through and re-encode.
use crate::{
    Recording, StoreHub,
    sampling::{Sample, SamplingQuery, sample},
};
use anyhow::{Context, Result, bail, ensure};
use image::ImageEncoder;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{
    archetypes as a, components as c,
    encodings::{ChannelDatatype, ColorModel},
};
use rerun_xr_protocol::images::{
    FORMAT_JPEG, FORMAT_PNG, FORMAT_RGBA8, ImageTile, MAX_CONTAINER_BYTES, MAX_IMAGE_PIXELS,
    jpeg_dimensions, png_dimensions,
};
use std::collections::BTreeSet;

const BOX_DENSITY: &str = "integer box average of premultiplied sRGB channels";
const RAW_ARCHETYPES: &[&str] = &[
    "rerun.archetypes.Image",
    "rerun.archetypes.Pinhole",
    "rerun.archetypes.Transform3D",
    "rerun.archetypes.ViewCoordinates",
    "rerun.archetypes.Clear",
    "rerun.archetypes.CoordinateFrame",
    "rerun.archetypes.DepthImage",
    "rerun.archetypes.EncodedDepthImage",
];
const ENCODED_ARCHETYPES: &[&str] = &[
    "rerun.archetypes.EncodedImage",
    "rerun.archetypes.Pinhole",
    "rerun.archetypes.Transform3D",
    "rerun.archetypes.ViewCoordinates",
    "rerun.archetypes.Clear",
    "rerun.archetypes.CoordinateFrame",
    "rerun.archetypes.DepthImage",
    "rerun.archetypes.EncodedDepthImage",
];

pub struct ImageEntity {
    pub path: String,
    pub tile: Option<ImageTile>,
    pub source_resolution: [usize; 2],
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub opacity: f32,
    pub filter: u8,
    pub density_method: String,
    pub camera_path: Option<String>,
    pub image_plane: Option<[[f32; 3]; 4]>,
    pub reason: Option<String>,
}
fn extract(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: Sample,
    max_pixels: usize,
    entity: &mut ImageEntity,
) -> Result<()> {
    let buffer = a::Image::descriptor_buffer().component;
    let format = a::Image::descriptor_format().component;
    let opacity = a::Image::descriptor_opacity().component;
    let filter = a::Image::descriptor_magnification_filter().component;
    let query = LatestAtQuery::new(name, sampled.time);
    let latest = recording
        .db
        .latest_at(&query, path, [buffer, format, opacity, filter]);
    let formats = latest
        .component_batch::<c::ImageFormat>(format)
        .context("Missing image format")?;
    ensure!(formats.len() == 1, "Image format must be singular");
    let format = &formats[0];
    ensure!(
        format.0.pixel_format.is_none() && format.datatype() == ChannelDatatype::U8,
        "Only raw U8 L/RGB/RGBA images are implemented; encoded, YUV/Bayer and other numeric images are pending"
    );
    let channels = match format.color_model() {
        ColorModel::L => 1,
        ColorModel::RGB => 3,
        ColorModel::RGBA => 4,
        _ => anyhow::bail!("Only L/RGB/RGBA image color models are implemented"),
    };
    let (w, h) = (format.0.width as usize, format.0.height as usize);
    ensure!(
        w > 0
            && h > 0
            && w <= 16384
            && h <= 16384
            && w * h * channels <= rerun_xr_protocol::MAX_PAYLOAD,
        "Source image exceeds dimension or 64 MiB limit"
    );
    let buffers = latest
        .component_batch::<c::ImageBuffer>(buffer)
        .context("Missing image buffer")?;
    ensure!(
        buffers.len() == 1 && buffers[0].0.len() == w * h * channels,
        "Image buffer length mismatch"
    );
    let source: &[u8] = &buffers[0].0;
    let (dw, dh) = fit_size(w, h, max_pixels);
    let rgba = box_reduce(source, channels, w, h, dw, dh);
    let opacities = latest
        .component_batch::<c::Opacity>(opacity)
        .unwrap_or_default();
    ensure!(opacities.len() <= 1, "Image opacity must be singular");
    entity.opacity = opacities.first().map(|v| v.0.0).unwrap_or(1.);
    ensure!(
        entity.opacity.is_finite() && (0.0..=1.0).contains(&entity.opacity),
        "Invalid image opacity"
    );
    let filters = latest
        .component_batch::<c::MagnificationFilter>(filter)
        .unwrap_or_default();
    ensure!(
        filters.len() <= 1
            && filters
                .first()
                .is_none_or(|v| matches!(v, c::MagnificationFilter::Nearest)),
        "Only nearest image filtering is implemented"
    );
    entity.filter = filters.first().copied().unwrap_or_default() as u8;
    entity.source_resolution = [w, h];
    entity.sample_time = sampled.time;
    entity.source_hz = sampled.source_hz;
    entity.delivered_hz = sampled.delivered_hz;
    entity.density_method = BOX_DENSITY.into();
    let tile = ImageTile {
        width: dw as u16,
        height: dh as u16,
        format: FORMAT_RGBA8,
        body: rgba,
    };
    tile.encode()?;
    entity.tile = Some(tile);
    Ok(())
}
fn fit_size(w: usize, h: usize, max_pixels: usize) -> (usize, usize) {
    let ratio = (max_pixels as f64 / (w * h) as f64)
        .sqrt()
        .min(1.)
        .min(4096. / w.max(h) as f64);
    let mut dw = ((w as f64 * ratio).floor() as usize).max(1);
    let mut dh = ((h as f64 * ratio).floor() as usize).max(1);
    while dw * dh > max_pixels {
        if dw >= dh {
            dw -= 1;
        } else {
            dh -= 1;
        }
    }
    (dw, dh)
}
fn box_reduce(source: &[u8], channels: usize, w: usize, h: usize, dw: usize, dh: usize) -> Vec<u8> {
    // Each source pixel contributes to one integer box; no edge pixels are dropped.
    // Average premultiplied sRGB channels so transparent colors cannot bleed into opaque ones.
    if dw == w && dh == h && channels == 4 {
        return source.to_vec();
    }
    let mut rgba = Vec::with_capacity(dw * dh * 4);
    for y in 0..dh {
        for x in 0..dw {
            let mut sums = [0_u64; 4];
            let mut count = 0_u64;
            for sy in y * h / dh..(y + 1) * h / dh {
                for sx in x * w / dw..(x + 1) * w / dw {
                    let at = (sy * w + sx) * channels;
                    let alpha = if channels == 4 {
                        source[at + 3] as u64
                    } else {
                        255
                    };
                    for channel in 0..3 {
                        sums[channel] +=
                            source[at + if channels == 1 { 0 } else { channel }] as u64 * alpha;
                    }
                    sums[3] += alpha;
                    count += 1;
                }
            }
            for sum in &sums[..3] {
                rgba.push((sum + sums[3] / 2).checked_div(sums[3]).unwrap_or(0) as u8);
            }
            rgba.push(((sums[3] + count / 2) / count) as u8);
        }
    }
    rgba
}
impl StoreHub {
    pub fn images_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_pixels: usize,
        excluded: &BTreeSet<String>,
    ) -> Result<Vec<ImageEntity>> {
        ensure!(
            (1..=10).contains(&cap) && (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
            "Invalid image cap or pixel budget"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.db.timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        let buffer = a::Image::descriptor_buffer().component;
        let blob = a::EncodedImage::descriptor_blob().component;
        let query = LatestAtQuery::new(name, time);
        let mut entities = Vec::new();
        let paths: Vec<EntityPath> = recording.db.sorted_entity_paths().cloned().collect();
        for path in &paths {
            if excluded.contains(&path.to_string()) {
                continue;
            }
            let image_sample = sample(recording, &request, path, buffer)?;
            let encoded_sample = sample(recording, &request, path, blob)?;
            if image_sample.is_none() && encoded_sample.is_none() {
                continue;
            }
            let both = image_sample.is_some() && encoded_sample.is_some();
            let encoded = encoded_sample.is_some();
            let sampled = image_sample.or(encoded_sample).unwrap();
            let mut entity = ImageEntity {
                path: path.to_string(),
                tile: None,
                source_resolution: [0, 0],
                sample_time: sampled.time,
                source_hz: sampled.source_hz,
                delivered_hz: sampled.delivered_hz,
                opacity: 1.,
                filter: 1,
                density_method: BOX_DENSITY.into(),
                camera_path: None,
                image_plane: None,
                reason: None,
            };
            let result = (|| -> Result<()> {
                if both {
                    bail!("Image and EncodedImage on one entity are not implemented");
                }
                let allowed = if encoded {
                    ENCODED_ARCHETYPES
                } else {
                    RAW_ARCHETYPES
                };
                let extra: BTreeSet<_> = recording
                    .db
                    .storage_engine()
                    .store()
                    .physical_chunks()
                    .filter(|chunk| chunk.entity_path() == path)
                    .flat_map(|chunk| chunk.component_descriptors())
                    .filter(|d| {
                        recording
                            .db
                            .latest_at(&query, path, [d.component])
                            .component_batch_raw(d.component)
                            .is_some_and(|v| !v.is_empty())
                    })
                    .filter_map(|d| d.archetype.as_ref())
                    .map(ToString::to_string)
                    .filter(|s| {
                        !allowed.contains(&s.as_str())
                            && !matches!(
                                s.as_str(),
                                "rerun.archetypes.Points3D"
                                    | "rerun.archetypes.Mesh3D"
                                    | "rerun.archetypes.Asset3D"
                                    | "rerun.archetypes.Boxes3D"
                                    | "rerun.archetypes.Ellipsoids3D"
                                    | "rerun.archetypes.Cylinders3D"
                                    | "rerun.archetypes.Arrows3D"
                                    | "rerun.archetypes.LineStrips3D"
                                    | "rerun.archetypes.InstancePoses3D"
                                    | "rerun.archetypes.AnnotationContext"
                                    | "rerun.archetypes.GridMap"
                                    | "rerun.archetypes.VoxelGridMap"
                            )
                    })
                    .collect();
                ensure!(
                    extra.is_empty(),
                    "Additional archetypes on an image entity are not implemented: {extra:?}"
                );
                if encoded {
                    extract_encoded(recording, name, path, sampled, max_pixels, &mut entity)
                } else {
                    extract(recording, name, path, sampled, max_pixels, &mut entity)
                }
            })();
            if let Err(error) = result {
                entity.tile = None;
                entity.reason = Some(error.to_string());
            } else if entity.tile.is_some() {
                match crate::depth::image_plane_with_size(
                    recording,
                    name,
                    path,
                    time,
                    Some(entity.source_resolution),
                ) {
                    Ok(Some(plane)) => {
                        entity.camera_path = Some(plane.camera_path);
                        entity.image_plane = Some(plane.corners);
                    }
                    Ok(None) => {}
                    Err(error) => {
                        entity.camera_path = None;
                        entity.image_plane = None;
                        entity.reason = Some(match entity.reason.take() {
                            Some(prior) => format!("{prior}; {error}"),
                            None => error.to_string(),
                        });
                    }
                }
            }
            entities.push(entity);
        }
        Ok(entities)
    }
}
fn extract_encoded(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: Sample,
    max_pixels: usize,
    entity: &mut ImageEntity,
) -> Result<()> {
    let blob = a::EncodedImage::descriptor_blob().component;
    let media_type = a::EncodedImage::descriptor_media_type().component;
    let opacity = a::EncodedImage::descriptor_opacity().component;
    let filter = a::EncodedImage::descriptor_magnification_filter().component;
    let draw_order = a::EncodedImage::descriptor_draw_order().component;
    let query = LatestAtQuery::new(name, sampled.time);
    let latest = recording.db.latest_at(
        &query,
        path,
        [blob, media_type, opacity, filter, draw_order],
    );
    let blobs = latest
        .component_batch::<c::Blob>(blob)
        .context("Missing encoded image")?;
    ensure!(blobs.len() == 1, "Encoded image blob must be singular");
    let container: Vec<u8> = blobs[0].iter().copied().collect();
    let medias = latest
        .component_batch::<c::MediaType>(media_type)
        .unwrap_or_default();
    ensure!(
        medias.len() <= 1,
        "Encoded image media type must be singular"
    );
    let format = classify(medias.first().map(|value| value.as_str()), &container)?;
    let (width, height) = if format == FORMAT_JPEG {
        jpeg_dimensions(&container)?
    } else {
        png_dimensions(&container)?
    };
    ensure!(
        (1..=16384).contains(&width) && (1..=16384).contains(&height),
        "Source image exceeds dimension or 64 MiB limit"
    );
    let pixels = width as usize * height as usize;
    ensure!(
        pixels.saturating_mul(4) <= rerun_xr_protocol::MAX_PAYLOAD,
        "Source image exceeds dimension or 64 MiB limit"
    );
    let opacities = latest
        .component_batch::<c::Opacity>(opacity)
        .unwrap_or_default();
    ensure!(opacities.len() <= 1, "Image opacity must be singular");
    entity.opacity = opacities.first().map(|v| v.0.0).unwrap_or(1.);
    ensure!(
        entity.opacity.is_finite() && (0.0..=1.0).contains(&entity.opacity),
        "Invalid image opacity"
    );
    let filters = latest
        .component_batch::<c::MagnificationFilter>(filter)
        .unwrap_or_default();
    ensure!(
        filters.len() <= 1
            && filters
                .first()
                .is_none_or(|v| matches!(v, c::MagnificationFilter::Nearest)),
        "Only nearest image filtering is implemented"
    );
    entity.filter = filters.first().copied().unwrap_or_default() as u8;
    let orders = latest
        .component_batch::<c::DrawOrder>(draw_order)
        .unwrap_or_default();
    ensure!(orders.len() <= 1, "Image draw order must be singular");
    if let Some(order) = orders.first() {
        ensure!(order.0.0.is_finite(), "Invalid image draw order");
        if order.0.0 != 0. {
            entity.reason = Some("draw order is not applied".into());
        }
    }
    entity.source_resolution = [width as usize, height as usize];
    entity.sample_time = sampled.time;
    entity.source_hz = sampled.source_hz;
    entity.delivered_hz = sampled.delivered_hz;
    let pass_through = (1..=4096).contains(&width)
        && (1..=4096).contains(&height)
        && pixels <= max_pixels
        && pixels <= MAX_IMAGE_PIXELS
        && container.len() <= MAX_CONTAINER_BYTES;
    let tile = if pass_through {
        entity.density_method = "encoded pass-through".into();
        ImageTile {
            width,
            height,
            format,
            body: container,
        }
    } else {
        let decoded = image::load_from_memory(&container)?.into_rgba8();
        ensure!(
            decoded.width() == u32::from(width) && decoded.height() == u32::from(height),
            "Decoded image size disagrees with the container"
        );
        let (dw, dh) = fit_size(width as usize, height as usize, max_pixels);
        let reduced = box_reduce(decoded.as_raw(), 4, width as usize, height as usize, dw, dh);
        let opaque = reduced.chunks_exact(4).all(|pixel| pixel[3] == 255);
        let (format, body, name) = if opaque {
            (
                FORMAT_JPEG,
                encode_jpeg(dw as u32, dh as u32, &reduced)?,
                "jpeg",
            )
        } else {
            (
                FORMAT_PNG,
                encode_png(dw as u32, dh as u32, &reduced)?,
                "png",
            )
        };
        entity.density_method = format!("{BOX_DENSITY}, {name}");
        ImageTile {
            width: dw as u16,
            height: dh as u16,
            format,
            body,
        }
    };
    tile.encode()?;
    entity.tile = Some(tile);
    Ok(())
}
fn classify(media: Option<&str>, bytes: &[u8]) -> Result<u8> {
    let jpeg = jpeg_dimensions(bytes).is_ok();
    let png = png_dimensions(bytes).is_ok();
    match (media, jpeg, png) {
        (None, true, false) => Ok(FORMAT_JPEG),
        (None, false, true) => Ok(FORMAT_PNG),
        (None, _, _) => bail!("Encoded image is missing a JPEG or PNG media type"),
        (Some("image/jpeg"), true, _) => Ok(FORMAT_JPEG),
        (Some("image/png"), _, true) => Ok(FORMAT_PNG),
        (Some("image/jpeg" | "image/png"), _, _) => {
            bail!("Encoded image media type disagrees with the container")
        }
        (Some(other), _, _) => bail!("Unsupported encoded image media type: {other}"),
    }
}
fn encode_jpeg(width: u32, height: u32, rgba: &[u8]) -> Result<Vec<u8>> {
    let rgb: Vec<u8> = rgba
        .chunks_exact(4)
        .flat_map(|pixel| [pixel[0], pixel[1], pixel[2]])
        .collect();
    let mut bytes = Vec::new();
    image::codecs::jpeg::JpegEncoder::new_with_quality(&mut bytes, 95).write_image(
        &rgb,
        width,
        height,
        image::ExtendedColorType::Rgb8,
    )?;
    Ok(bytes)
}
fn encode_png(width: u32, height: u32, rgba: &[u8]) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    image::codecs::png::PngEncoder::new(&mut bytes).write_image(
        rgba,
        width,
        height,
        image::ExtendedColorType::Rgba8,
    )?;
    Ok(bytes)
}
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_images_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static(
        "images/gray",
        &a::Image::from_l8(vec![32, 64, 128, 255], [2, 2]),
    )?;
    for frame in 0..=20_i64 {
        recording.set_time_sequence("frame", frame);
        if frame % 10 == 0 {
            for (i, name) in ["a", "b", "c"].iter().enumerate() {
                recording.log(
                    format!("world/{name}"),
                    &a::Points3D::new(
                        (0..(i + 1) * (frame as usize / 10 + 1)).map(|p| [p as f32, i as f32, 0.]),
                    ),
                )?;
            }
        }
        let pixels = (0..64 * 48)
            .flat_map(|i| {
                if i < 64 * 24 {
                    if i % 64 < 32 {
                        [255, frame as u8, 0, 255]
                    } else {
                        [0, 255, frame as u8, 255]
                    }
                } else if i % 64 < 32 {
                    [frame as u8, 0, 255, 255]
                } else {
                    [255, 255, 255, 128]
                }
            })
            .collect::<Vec<_>>();
        recording.log("images/color", &a::Image::from_rgba32(pixels, [64, 48]))?;
    }
    recording.set_time_sequence("frame", 4);
    recording.log("images/color", &a::Clear::flat())?;
    recording.flush_blocking()?;
    Ok(storage.take())
}
pub fn encoded_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_encoded_images_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static(
        "images/png",
        &a::EncodedImage::new(alpha_png()?).with_media_type(c::MediaType::png()),
    )?;
    recording.log_static(
        "images/wide",
        &a::EncodedImage::new(quadrant_jpeg(0)?).with_media_type(c::MediaType::jpeg()),
    )?;
    for frame in 0..=20_i64 {
        recording.set_time_sequence("frame", frame);
        if frame % 10 == 0 {
            for (i, name) in ["a", "b", "c"].iter().enumerate() {
                recording.log(
                    format!("world/{name}"),
                    &a::Points3D::new(
                        (0..(i + 1) * (frame as usize / 10 + 1)).map(|p| [p as f32, i as f32, 0.]),
                    ),
                )?;
            }
        }
        recording.log(
            "images/jpeg",
            &a::EncodedImage::new(flat_jpeg(frame as u8)?).with_media_type(c::MediaType::jpeg()),
        )?;
    }
    recording.set_time_sequence("frame", 4);
    recording.log("images/jpeg", &a::Clear::flat())?;
    recording.set_time_sequence("frame", 0);
    recording.log(
        "images/bad",
        &a::EncodedImage::new(vec![1, 2, 3, 4]).with_media_type(c::MediaType::from("image/webp")),
    )?;
    recording.flush_blocking()?;
    Ok(storage.take())
}
pub fn camera_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    camera_fixture_impl(false)
}
pub fn same_entity_camera_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    camera_fixture_impl(true)
}
fn camera_fixture_impl(same_entity: bool) -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_camera_images_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static("world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    recording.log_static(
        "world/camera",
        &a::Transform3D::from_translation([0., 0., 1.]),
    )?;
    recording.log_static(
        "world/camera",
        &a::Pinhole::from_focal_length_and_resolution([48., 48.], [64., 48.])
            .with_image_plane_distance(4.),
    )?;
    recording.log_static(
        if same_entity {
            "world/camera"
        } else {
            "world/camera/image"
        },
        &a::EncodedImage::new(quadrant_jpeg(0)?).with_media_type(c::MediaType::jpeg()),
    )?;
    for frame in 0..=20_i64 {
        recording.set_time_sequence("frame", frame);
        if frame % 10 == 0 {
            for (i, name) in ["a", "b", "c"].iter().enumerate() {
                recording.log(
                    format!("world/{name}"),
                    &a::Points3D::new(
                        (0..(i + 1) * (frame as usize / 10 + 1))
                            .map(|point| [point as f32, i as f32, 0.]),
                    ),
                )?;
            }
        }
    }
    recording.flush_blocking()?;
    Ok(storage.take())
}
fn alpha_png() -> Result<Vec<u8>> {
    encode_png(
        2,
        2,
        &[
            255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 255, 255, 255, 0,
        ],
    )
}
fn flat_jpeg(frame: u8) -> Result<Vec<u8>> {
    let mut rgba = vec![0; 16 * 16 * 4];
    for pixel in rgba.chunks_exact_mut(4) {
        pixel.copy_from_slice(&[255, frame, 0, 255]);
    }
    encode_jpeg(16, 16, &rgba)
}
fn quadrant_jpeg(frame: u8) -> Result<Vec<u8>> {
    let pixels = (0..64 * 48)
        .flat_map(|i| {
            if i < 64 * 24 {
                if i % 64 < 32 {
                    [255, frame, 0, 255]
                } else {
                    [0, 255, frame, 255]
                }
            } else if i % 64 < 32 {
                [frame, 0, 255, 255]
            } else {
                [255, 255, 255, 255]
            }
        })
        .collect::<Vec<_>>();
    encode_jpeg(64, 48, &pixels)
}
fn crosses_color_clear(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    a: i64,
    b: i64,
) -> bool {
    let component = a::Clear::descriptor_is_recursive().component;
    let query = LatestAtQuery::new(name, a.max(b));
    let mut ancestor = Some(path.clone());
    while let Some(current) = ancestor {
        let latest = recording.db.latest_at(&query, &current, [component]);
        let recursive = latest
            .component_batch::<re_types_core::components::ClearIsRecursive>(component)
            .is_some_and(|values| {
                values
                    .first()
                    .is_some_and(|v| *v == re_types_core::components::ClearIsRecursive(true.into()))
            });
        if (current == *path || recursive)
            && latest
                .get(component)
                .and_then(|chunk| chunk.index(Some(&name)))
                .is_some_and(|(t, _)| {
                    t != re_log_types::TimeInt::STATIC
                        && t.as_i64() > a.min(b)
                        && t.as_i64() <= a.max(b)
                })
        {
            return true;
        }
        ancestor = current.parent();
    }
    false
}
impl StoreHub {
    /// Exact-depth-time association for already registered RGB-D. Sharing an ancestor
    /// alone is insufficient: camera, original pixel dimensions and image affine must
    /// match, and ambiguous color sources are refused.
    #[allow(clippy::too_many_arguments)] // Explicit calibration and timestamp admission inputs.
    pub fn registered_color_at(
        &mut self,
        store: &str,
        timeline: &str,
        depth_time: i64,
        camera_path: &str,
        source_resolution: [u32; 2],
        depth_image_from_pixel: [f32; 6],
        max_pixels: usize,
        max_delta_ns: i64,
    ) -> Result<Option<ImageEntity>> {
        ensure!(
            (1..=MAX_IMAGE_PIXELS).contains(&max_pixels) && max_delta_ns >= 0,
            "Invalid registered image budget or time tolerance"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.db.timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        ensure!(
            definition.typ().is_temporal(),
            "Registered RGB-D pairing requires temporal source timestamps"
        );
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let raw = a::Image::descriptor_buffer().component;
        let blob = a::EncodedImage::descriptor_blob().component;
        let mut result = None;
        for path in recording.db.sorted_entity_paths() {
            let mut candidates = Vec::new();
            for (component, encoded) in [(raw, false), (blob, true)] {
                let times: BTreeSet<i64> = recording
                    .db
                    .storage_engine()
                    .store()
                    .physical_chunks()
                    .filter(|c| c.entity_path() == path)
                    .flat_map(|c| c.iter_component_indices(name, component).map(|(t, _)| t))
                    .filter(|t| *t != re_log_types::TimeInt::STATIC)
                    .map(|t| t.as_i64())
                    .collect();
                if let Some(&t) = times.range(..=depth_time).next_back() {
                    candidates.push((t, encoded, component));
                }
                if let Some(&t) = times.range(depth_time..).next() {
                    candidates.push((t, encoded, component));
                }
            }
            candidates
                .sort_by_key(|(t, _, _)| ((i128::from(*t) - i128::from(depth_time)).abs(), *t));
            candidates.dedup();
            for (t, encoded, component) in candidates {
                if (i128::from(t) - i128::from(depth_time)).abs() > i128::from(max_delta_ns) {
                    continue;
                }
                if crosses_color_clear(recording, name, path, t, depth_time) {
                    continue;
                }
                let query = LatestAtQuery::new(name, t);
                let presence = recording.db.latest_at(&query, path, [raw, blob]);
                if presence
                    .component_batch_raw(raw)
                    .is_some_and(|v| !v.is_empty())
                    && presence
                        .component_batch_raw(blob)
                        .is_some_and(|v| !v.is_empty())
                {
                    return Ok(None);
                }
                if recording
                    .db
                    .latest_at(&query, path, [component])
                    .component_batch_raw(component)
                    .is_none_or(|v| v.is_empty())
                {
                    continue;
                }
                let forest =
                    re_tf::TransformForest::new(&recording.db, &recording.transforms, &query);
                let frame = crate::robotics::source_frame(&recording.db, &query, path);
                if crate::depth::typed_camera_path(recording, &query, &forest, frame)
                    .as_ref()
                    .map(ToString::to_string)
                    .as_deref()
                    != Some(camera_path)
                {
                    continue;
                }
                let affine = crate::depth::image_affine(&forest, frame)?;
                if !affine
                    .iter()
                    .zip(depth_image_from_pixel)
                    .all(|(a, b)| (*a - b).abs() <= 1e-5)
                {
                    continue;
                }
                let mut entity = ImageEntity {
                    path: path.to_string(),
                    tile: None,
                    source_resolution: [0, 0],
                    sample_time: t,
                    source_hz: 0.,
                    delivered_hz: 0.,
                    opacity: 1.,
                    filter: 1,
                    density_method: BOX_DENSITY.into(),
                    camera_path: Some(camera_path.into()),
                    image_plane: None,
                    reason: None,
                };
                let sample = Sample {
                    time: t,
                    source_hz: 0.,
                    delivered_hz: 0.,
                };
                if encoded {
                    extract_encoded(recording, name, path, sample, max_pixels, &mut entity)?;
                } else {
                    extract(recording, name, path, sample, max_pixels, &mut entity)?;
                }
                if entity.source_resolution != source_resolution.map(|v| v as usize) {
                    continue;
                }
                if result.is_some() {
                    return Ok(None);
                }
                result = Some(entity);
                break;
            }
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn hub() -> Result<(StoreHub, String)> {
        let mut h = StoreHub::default();
        for msg in fixture()? {
            h.ingest(&msg)?;
        }
        let id = h.catalog()[0].store_id.clone();
        Ok((h, id))
    }
    #[test]
    fn sampling_clear_reverse_static_and_budgets() -> Result<()> {
        let (mut h, id) = hub()?;
        for time in [20, 0, 4, 5, 20, 4, 5] {
            let images = h.images_at(&id, "frame", time, 10, 768, &BTreeSet::new())?;
            assert_eq!(images.len(), if time == 4 { 1 } else { 2 });
            let gray = images.iter().find(|e| e.path == "/images/gray").unwrap();
            assert!(gray.image_plane.is_none() && gray.camera_path.is_none());
            assert_eq!(gray.source_hz, 0.);
            assert_eq!(gray.tile.as_ref().unwrap().body[0..4], [32, 32, 32, 255]);
            if time != 4 {
                let color = images.iter().find(|e| e.path == "/images/color").unwrap();
                assert_eq!(color.sample_time, if time == 20 { 18 } else { time });
                assert_eq!((color.source_hz, color.delivered_hz), (30., 10.));
                let tile = color.tile.as_ref().unwrap();
                assert_eq!((tile.width, tile.height), (32, 24));
                assert_eq!(&tile.body[..4], &[255, color.sample_time as u8, 0, 255]);
            }
        }
        let images = h.images_at(&id, "frame", 20, 2, 1, &BTreeSet::new())?;
        assert!(
            images
                .iter()
                .all(|e| e.tile.as_ref().unwrap().body.len() == 4)
        );
        assert_eq!(images[0].sample_time, 15);
        Ok(())
    }
    #[test]
    fn diagnostics_and_alpha_reduction() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("images_diagnostics").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "alpha",
            &a::Image::from_rgba32(vec![255, 0, 0, 255, 0, 0, 255, 0], [2, 1]),
        )?;
        rec.log("bad", &a::Image::from_rgb24(vec![1, 2], [2, 1]))?;
        rec.log(
            "rgb",
            &a::Image::from_rgb24(vec![255, 0, 0, 0, 255, 0], [2, 1]),
        )?;
        rec.log("mixed", &a::Image::from_l8(vec![1], [1, 1]))?;
        rec.log("mixed", &a::TextDocument::new("unsupported extra"))?;
        rec.flush_blocking()?;
        let mut h = StoreHub::default();
        for msg in storage.take() {
            h.ingest(&msg)?;
        }
        let images = h.images_at(
            &h.catalog()[0].store_id,
            "frame",
            0,
            10,
            1,
            &BTreeSet::new(),
        )?;
        assert_eq!(images[0].tile.as_ref().unwrap().body, [255, 0, 0, 128]);
        assert!(
            images[1]
                .reason
                .as_ref()
                .unwrap()
                .contains("length mismatch")
        );
        assert!(images[2].reason.as_ref().unwrap().contains("TextDocument"));
        assert_eq!(images[3].tile.as_ref().unwrap().body, [128, 128, 0, 255]);
        Ok(())
    }
    fn encoded_hub() -> Result<(StoreHub, String)> {
        let mut h = StoreHub::default();
        for msg in encoded_fixture()? {
            h.ingest(&msg)?;
        }
        let id = h.catalog()[0].store_id.clone();
        Ok((h, id))
    }
    #[test]
    fn encoded_passthrough_clear_and_reencode() -> Result<()> {
        let (mut h, id) = encoded_hub()?;
        for time in [20, 0, 4, 5, 20] {
            let images = h.images_at(&id, "frame", time, 10, 921_600, &BTreeSet::new())?;
            assert_eq!(images.len(), if time == 4 { 3 } else { 4 });
            let png = images.iter().find(|e| e.path == "/images/png").unwrap();
            assert_eq!(png.density_method, "encoded pass-through");
            assert_eq!(png.tile.as_ref().unwrap().body, alpha_png()?);
            assert_eq!(png.tile.as_ref().unwrap().format, FORMAT_PNG);
            let wide = images.iter().find(|e| e.path == "/images/wide").unwrap();
            assert!(wide.image_plane.is_none() && wide.camera_path.is_none());
            assert_eq!(wide.tile.as_ref().unwrap().body, quadrant_jpeg(0)?);
            assert!(images.iter().any(|e| {
                e.path == "/images/bad"
                    && e.tile.is_none()
                    && e.reason.as_ref().unwrap().contains("image/webp")
            }));
            if time != 4 {
                let jpeg = images.iter().find(|e| e.path == "/images/jpeg").unwrap();
                assert_eq!(jpeg.sample_time, if time == 20 { 18 } else { time });
                assert_eq!((jpeg.source_hz, jpeg.delivered_hz), (30., 10.));
                assert_eq!(jpeg.density_method, "encoded pass-through");
                assert_eq!(
                    jpeg.tile.as_ref().unwrap().body,
                    flat_jpeg(jpeg.sample_time as u8)?
                );
            }
        }
        let reduced = h.images_at(&id, "frame", 20, 10, 256, &BTreeSet::new())?;
        let wide = reduced.iter().find(|e| e.path == "/images/wide").unwrap();
        let tile = wide.tile.as_ref().unwrap();
        assert!(tile.width as usize * tile.height as usize <= 256);
        assert_eq!(tile.format, FORMAT_JPEG);
        assert_eq!(wide.source_resolution, [64, 48]);
        assert!(wide.density_method.starts_with(BOX_DENSITY));
        assert!(wide.density_method.contains("jpeg"));
        let jpeg = reduced.iter().find(|e| e.path == "/images/jpeg").unwrap();
        assert_eq!(jpeg.density_method, "encoded pass-through");
        assert_eq!(jpeg.tile.as_ref().unwrap().format, FORMAT_JPEG);
        Ok(())
    }
    #[test]
    fn encoded_diagnostics_draw_order_and_alpha() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("encoded_diagnostics").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "ordered",
            &a::EncodedImage::new(alpha_png()?)
                .with_media_type(c::MediaType::png())
                .with_draw_order(2.0_f32),
        )?;
        rec.log(
            "filtered",
            &a::EncodedImage::new(alpha_png()?)
                .with_media_type(c::MediaType::png())
                .with_magnification_filter(c::MagnificationFilter::Linear),
        )?;
        rec.log(
            "disagree",
            &a::EncodedImage::new(alpha_png()?).with_media_type(c::MediaType::jpeg()),
        )?;
        rec.log("sniff", &a::EncodedImage::new(flat_jpeg(1)?))?;
        rec.log("both", &a::Image::from_l8(vec![1], [1, 1]))?;
        rec.log(
            "both",
            &a::EncodedImage::new(alpha_png()?).with_media_type(c::MediaType::png()),
        )?;
        rec.log(
            "soft",
            &a::EncodedImage::new(alpha_png()?).with_media_type(c::MediaType::png()),
        )?;
        rec.flush_blocking()?;
        let mut h = StoreHub::default();
        for msg in storage.take() {
            h.ingest(&msg)?;
        }
        let images = h.images_at(
            &h.catalog()[0].store_id,
            "frame",
            0,
            10,
            921_600,
            &BTreeSet::new(),
        )?;
        let ordered = images.iter().find(|e| e.path == "/ordered").unwrap();
        assert!(ordered.tile.is_some() && ordered.reason.as_ref().unwrap().contains("draw order"));
        assert_eq!(ordered.tile.as_ref().unwrap().format, FORMAT_PNG);
        assert_eq!(ordered.density_method, "encoded pass-through");
        assert!(
            images
                .iter()
                .find(|e| e.path == "/filtered")
                .unwrap()
                .reason
                .as_ref()
                .unwrap()
                .contains("nearest")
        );
        assert!(
            images
                .iter()
                .find(|e| e.path == "/disagree")
                .unwrap()
                .reason
                .as_ref()
                .unwrap()
                .contains("disagrees")
        );
        let sniff = images.iter().find(|e| e.path == "/sniff").unwrap();
        assert_eq!(sniff.tile.as_ref().unwrap().format, FORMAT_JPEG);
        assert_eq!(sniff.density_method, "encoded pass-through");
        let both = images
            .iter()
            .filter(|e| e.path == "/both")
            .collect::<Vec<_>>();
        assert_eq!(both.len(), 1);
        assert!(
            both[0].tile.is_none() && both[0].reason.as_ref().unwrap().contains("EncodedImage")
        );
        let reduced = h.images_at(
            &h.catalog()[0].store_id,
            "frame",
            0,
            10,
            1,
            &BTreeSet::new(),
        )?;
        let soft = reduced.iter().find(|e| e.path == "/soft").unwrap();
        assert_eq!(soft.tile.as_ref().unwrap().format, FORMAT_PNG);
        assert!(
            soft.density_method.starts_with(BOX_DENSITY) && soft.density_method.contains("png")
        );
        let decoded = image::load_from_memory(&soft.tile.as_ref().unwrap().body)?.into_rgba8();
        assert!(decoded.pixels().any(|pixel| pixel[3] > 0 && pixel[3] < 255));
        Ok(())
    }
    #[test]
    fn same_entity_camera_images_preserve_calibration_and_clear_lifetimes() -> Result<()> {
        let (recording, storage) =
            re_sdk::RecordingStreamBuilder::new("same_entity_cameras").memory()?;
        recording.log_static("/", &a::ViewCoordinates::RDF())?;
        for path in ["raw", "encoded"] {
            recording.log_static(
                path,
                &a::Pinhole::from_focal_length_and_resolution([48., 48.], [64., 48.])
                    .with_image_plane_distance(4.),
            )?;
            recording.log_static(path, &a::Transform3D::from_translation([10., 20., 30.]))?;
        }
        for frame in 0..=30 {
            recording.set_time_sequence("frame", frame);
            if frame == 5 {
                for path in ["raw", "encoded"] {
                    recording.log(path, &a::Clear::flat())?;
                }
            }
            if !(5..7).contains(&frame) {
                recording.log(
                    "raw",
                    &a::Image::from_rgb24(vec![frame as u8; 64 * 48 * 3], [64, 48]),
                )?;
                recording.log(
                    "encoded",
                    &a::EncodedImage::new(quadrant_jpeg(frame as u8)?)
                        .with_media_type(c::MediaType::jpeg()),
                )?;
            }
        }
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub.catalog()[0].store_id.clone();
        for cursor in [0, 4, 5, 6, 7, 13, 20, 5, 13] {
            let cameras = hub.cameras_at(&id, "frame", cursor, 5, 76_800, &BTreeSet::new())?;
            assert_eq!(cameras.len(), 2);
            assert!(
                cameras
                    .iter()
                    .all(|e| e.pinhole.is_some() && e.frustum.is_some() && e.reason.is_none())
            );
            let images = hub.images_at(&id, "frame", cursor, 10, 921_600, &BTreeSet::new())?;
            if cursor == 5 || cursor == 6 {
                assert!(images.is_empty());
                continue;
            }
            assert_eq!(images.len(), 2);
            for image in images {
                assert!(
                    image.reason.is_none(),
                    "cursor={cursor}, path={}, sample={}: {:?}",
                    image.path,
                    image.sample_time,
                    image.reason
                );
                assert!(image.tile.is_some());
                assert_eq!(image.camera_path.as_deref(), Some(image.path.as_str()));
                let camera = cameras
                    .iter()
                    .find(|c| c.path == image.path)
                    .unwrap()
                    .pinhole
                    .as_ref()
                    .unwrap();
                let corners = image.image_plane.unwrap();
                assert_eq!(corners[0], crate::depth::world(camera, 0., 0., 4.));
                assert_eq!(corners[2], crate::depth::world(camera, 64., 48., 4.));
                assert_eq!(
                    image.sample_time,
                    if cursor == 7 { 7 } else { cursor / 3 * 3 }
                );
            }
        }
        Ok(())
    }

    #[test]
    fn camera_child_plane_matches_pinhole_corners() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in camera_fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub.catalog()[0].store_id.clone();
        let images = hub.images_at(&id, "frame", 0, 10, 921_600, &BTreeSet::new())?;
        let image = images
            .iter()
            .find(|entity| entity.path == "/world/camera/image")
            .unwrap();
        assert!(image.reason.is_none(), "{:?}", image.reason);
        assert!(image.tile.is_some());
        assert_eq!(image.camera_path.as_deref(), Some("/world/camera"));
        let cameras = hub.cameras_at(&id, "frame", 0, 5, 76_800, &BTreeSet::new())?;
        assert!(cameras.iter().all(|entity| entity.depth.is_none()));
        let pinhole = cameras
            .iter()
            .find(|entity| entity.path == "/world/camera")
            .unwrap();
        let projection = pinhole.pinhole.as_ref().unwrap();
        assert_eq!(projection.image_plane_distance, 4.);
        assert_eq!(projection.resolution, [64., 48.]);
        let corners = image.image_plane.unwrap();
        for (index, pixel) in [[0., 0.], [64., 0.], [64., 48.], [0., 48.]]
            .into_iter()
            .enumerate()
        {
            assert_eq!(
                corners[index],
                crate::depth::world(
                    projection,
                    pixel[0],
                    pixel[1],
                    projection.image_plane_distance
                )
            );
        }
        let strips = &pinhole.frustum.as_ref().unwrap().strips;
        assert_eq!(strips[1][0], corners[0]);
        assert_eq!(strips[3][0], corners[1]);
        assert_eq!(strips[5][0], corners[2]);
        assert_eq!(strips[7][0], corners[3]);
        Ok(())
    }
    #[test]
    fn pinned_pinhole_uses_focal_components_and_actual_image_extent() -> Result<()> {
        let (recording, storage) =
            re_sdk::RecordingStreamBuilder::new("rerun_xr_skewed_image").memory()?;
        recording.log_static(
            "camera",
            &a::Pinhole::new([[4., 0.5, 0.], [0., 4., 0.], [2., 2., 1.]]).with_resolution([8., 4.]),
        )?;
        recording.log_static("camera/image", &a::Image::from_l8(vec![9, 8, 7, 6], [2, 2]))?;
        recording.log_static(
            "wide",
            &a::Pinhole::from_focal_length_and_resolution([8., 8.], [8., 4.])
                .with_image_plane_distance(1.),
        )?;
        recording.log_static("wide/image", &a::Image::from_l8(vec![1, 2, 3, 4], [2, 2]))?;
        recording.set_time_sequence("frame", 0);
        recording.log("plain", &a::Image::from_l8(vec![3], [1, 1]))?;
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub.catalog()[0].store_id.clone();
        let images = hub.images_at(&id, "frame", 0, 10, 921_600, &BTreeSet::new())?;
        let skewed = images
            .iter()
            .find(|entity| entity.path == "/camera/image")
            .unwrap();
        assert!(skewed.tile.is_some());
        assert_eq!(skewed.camera_path.as_deref(), Some("/camera"));
        assert!(skewed.reason.is_none());
        // Pinned transform_forest::pinhole3d_from_image_plane uses fx/fy/cx/cy,
        // irrespective of off-diagonal skew, and the image's own 2x2 extent.
        let corners = skewed.image_plane.unwrap();
        assert_eq!(
            corners,
            [
                [-0.15, -0.15, 0.3],
                [0., -0.15, 0.3],
                [0., 0., 0.3],
                [-0.15, 0., 0.3]
            ]
        );
        let plain = images
            .iter()
            .find(|entity| entity.path == "/plain")
            .unwrap();
        assert!(plain.tile.is_some() && plain.image_plane.is_none() && plain.reason.is_none());
        let wide = images
            .iter()
            .find(|entity| entity.path == "/wide/image")
            .unwrap();
        assert!(
            wide.tile.is_some() && wide.reason.is_none(),
            "{:?}",
            wide.reason
        );
        assert_eq!(wide.source_resolution, [2, 2]);
        let cameras = hub.cameras_at(&id, "frame", 0, 5, 76_800, &BTreeSet::new())?;
        let projection = cameras
            .iter()
            .find(|entity| entity.path == "/wide")
            .unwrap()
            .pinhole
            .as_ref()
            .unwrap();
        assert_eq!(projection.resolution, [8., 4.]);
        let corners = wide.image_plane.unwrap();
        for (index, pixel) in [[0., 0.], [2., 0.], [2., 2.], [0., 2.]]
            .into_iter()
            .enumerate()
        {
            assert_eq!(
                corners[index],
                crate::depth::world(projection, pixel[0], pixel[1], 1.)
            );
        }
        Ok(())
    }
    #[test]
    fn registered_color_pairs_original_nearest_rows_and_checks_affine_size_and_clears() -> Result<()>
    {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("registered-pairing").memory()?;
        rec.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
        )?;
        rec.set_time("sensor", std::time::Duration::from_millis(90));
        rec.log(
            "camera/rgb",
            &a::Image::from_rgba32([255, 0, 0, 255].repeat(4), [2, 2]),
        )?;
        rec.set_time("sensor", std::time::Duration::from_millis(110));
        rec.log(
            "camera/rgb",
            &a::Image::from_rgba32([0, 255, 0, 255].repeat(4), [2, 2]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .iter()
            .find(|c| c.recording)
            .unwrap()
            .store_id
            .clone();
        let affine = [1., 0., 0., 1., 0., 0.];
        let paired = hub
            .registered_color_at(
                &id,
                "sensor",
                100_000_000,
                "/camera",
                [2, 2],
                affine,
                4,
                34_000_000,
            )?
            .unwrap();
        assert_eq!(paired.sample_time, 90_000_000);
        assert!(
            hub.registered_color_at(
                &id,
                "sensor",
                100_000_000,
                "/camera",
                [3, 2],
                affine,
                4,
                34_000_000
            )?
            .is_none()
        );
        assert!(
            hub.registered_color_at(
                &id,
                "sensor",
                100_000_000,
                "/camera",
                [2, 2],
                [1., 0., 0., 1., 1., 0.],
                4,
                34_000_000
            )?
            .is_none()
        );
        assert!(
            hub.registered_color_at(
                &id,
                "sensor",
                200_000_000,
                "/camera",
                [2, 2],
                affine,
                4,
                34_000_000
            )?
            .is_none()
        );
        rec.set_time("sensor", std::time::Duration::from_millis(95));
        rec.log("camera/rgb", &a::Clear::flat())?;
        rec.flush_blocking()?;
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let paired = hub
            .registered_color_at(
                &id,
                "sensor",
                100_000_000,
                "/camera",
                [2, 2],
                affine,
                4,
                34_000_000,
            )?
            .unwrap();
        assert_eq!(paired.sample_time, 110_000_000);
        rec.set_time("sensor", std::time::Duration::from_millis(100));
        rec.log(
            "camera/second_rgb",
            &a::Image::from_rgba32([0, 0, 255, 255].repeat(4), [2, 2]),
        )?;
        rec.flush_blocking()?;
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        assert!(
            hub.registered_color_at(
                &id,
                "sensor",
                100_000_000,
                "/camera",
                [2, 2],
                affine,
                4,
                34_000_000
            )?
            .is_none()
        );
        Ok(())
    }
}
