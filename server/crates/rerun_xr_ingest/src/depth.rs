//! Numeric and encoded depth/pinhole replay. The 3D pose is resolved before the pinhole projection.
mod typed;
use crate::scheduled_forest::TransformForest;
use crate::{
    Recording, StoreHub,
    sampling::{Sample, SamplingQuery, sample},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{archetypes as a, components as c};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::{depth::DepthTile, lines::LineTile};
use serde::Serialize;
use std::collections::BTreeSet;
pub use typed::{DepthPanel, TypedCameraEntity, typed_rate_fixture};
pub(crate) use typed::{camera_path as typed_camera_path, image_affine};

#[derive(Clone, Debug, Serialize)]
pub struct Projection {
    /// fx, fy, cx, cy in delivered image pixels; pixel indices match Rerun (no +0.5).
    pub intrinsics: [f32; 4],
    /// Column-major affine 3x4, mapping canonical right/down/forward to recording root.
    pub root_from_rdf: [f32; 12],
    pub bounds_min: [f32; 3],
    pub bounds_max: [f32; 3],
    pub depth_range: [f32; 2],
    pub colormap: u8,
    pub point_fill_ratio: f32,
    pub point_radius_scale: f32,
    pub camera_path: String,
    pub resolution: [f32; 2],
    /// Logged distance of the frustum rectangle. Zero means this projection is not a frustum.
    #[serde(skip_serializing_if = "zero_distance")]
    pub image_plane_distance: f32,
    /// Source depth size before median block reduction. Zero on a frustum.
    #[serde(skip_serializing_if = "zero_uvec2")]
    pub source_resolution: [u32; 2],
    /// Top-left source anchor. Always zero/omitted for median block reduction.
    #[serde(skip_serializing_if = "zero_uvec2")]
    pub sample_origin: [u32; 2],
    /// Source pixels between delivered samples. Zero on a frustum.
    #[serde(skip_serializing_if = "zero_u32")]
    pub sample_stride: u32,
}
fn zero_distance(distance: &f32) -> bool {
    *distance == 0.
}
fn zero_u32(value: &u32) -> bool {
    *value == 0
}
fn zero_uvec2(value: &[u32; 2]) -> bool {
    *value == [0, 0]
}
pub struct ImagePlane {
    pub camera_path: String,
    pub corners: [[f32; 3]; 4],
}
pub struct DepthCloud {
    pub tile: DepthTile,
    pub projection: Projection,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub source_pixels: usize,
    pub source_format: String,
    pub source_meter: f32,
    pub invalid_samples: usize,
}
pub struct CameraEntity {
    pub path: String,
    pub archetypes: Vec<String>,
    pub depth: Option<DepthCloud>,
    pub frustum: Option<LineTile>,
    pub pinhole: Option<Projection>,
    pub reason: Option<String>,
}

pub(crate) fn camera(forest: &TransformForest, frame: TransformFrameIdHash) -> Result<Projection> {
    let from_frame = forest
        .root_from_frame(frame)
        .context("Depth image has no transform frame")?;
    let info = forest
        .pinhole_tree_root_info(from_frame.root)
        .context("Depth image needs an ancestor Pinhole")?;
    let k = &info.pinhole_projection.image_from_camera;
    let coefficients = k.0.0;
    ensure!(
        coefficients.iter().all(|v| v.is_finite())
            && coefficients[0] > 0.
            && coefficients[4] > 0.
            && coefficients[2] == 0.
            && coefficients[5] == 0.
            && coefficients[8] == 1.,
        "Invalid pinhole intrinsics"
    );
    let (_, resolved) = forest
        .transform_from_to(
            forest.default_target_frame(),
            std::iter::once(info.parent_tree_root),
            &|_| 1.,
        )
        .next()
        .context("Missing camera pose")?;
    ensure!(
        forest
            .pinhole_tree_root_info(info.parent_tree_root)
            .is_none(),
        "Nested pinhole projections are not implemented"
    );
    let matrix =
        (resolved?.target_from_source * info.parent_root_from_pinhole_root).to_cols_array();
    info.pinhole_projection
        .view_coordinates
        .sanity_check()
        .map_err(anyhow::Error::msg)?;
    let axes = info.pinhole_projection.view_coordinates.describe_short();
    let mut root_from_rdf = [0.; 12];
    for rdf_axis in 0..3 {
        for (camera_axis, direction) in axes.chars().enumerate() {
            let (axis, sign) = match direction {
                'R' => (0, 1.),
                'L' => (0, -1.),
                'D' => (1, 1.),
                'U' => (1, -1.),
                'F' => (2, 1.),
                'B' => (2, -1.),
                _ => unreachable!(),
            };
            if axis == rdf_axis {
                for row in 0..3 {
                    root_from_rdf[rdf_axis * 3 + row] =
                        (matrix[camera_axis * 3 + row] * sign) as f32;
                }
            }
        }
    }
    for a in 9..12 {
        root_from_rdf[a] = matrix[a] as f32;
    }
    ensure!(
        root_from_rdf.iter().all(|v| v.is_finite()),
        "Non-finite camera pose"
    );
    Ok(Projection {
        intrinsics: [
            coefficients[0],
            coefficients[4],
            coefficients[6],
            coefficients[7],
        ],
        root_from_rdf,
        bounds_min: [0.; 3],
        bounds_max: [0.; 3],
        depth_range: [0., 10.],
        colormap: 5,
        point_fill_ratio: 1.,
        point_radius_scale: 1.,
        camera_path: String::new(),
        resolution: info
            .pinhole_projection
            .resolution
            .map(|v| v.0.0)
            .unwrap_or([0.; 2]),
        image_plane_distance: 0.,
        source_resolution: [0, 0],
        sample_origin: [0, 0],
        sample_stride: 0,
    })
}
/// Placement/calibration-only query: no depth/image samples or geometry encoding.
#[derive(Clone, Debug)]
pub struct CameraPlacement {
    pub path: String,
    pub projection: Option<Projection>,
    pub reason: Option<String>,
}
impl StoreHub {
    pub fn camera_placements_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &BTreeSet<String>,
    ) -> Result<Vec<CameraPlacement>> {
        ensure!(
            paths.len() <= 65536,
            "Camera placement source bound exceeded"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown camera placement recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown camera placement timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        Ok(paths
            .iter()
            .map(|path| {
                let entity = EntityPath::from(path.as_str());
                let resolved = (|| -> Result<_> {
                    let k = a::Pinhole::descriptor_image_from_camera().component;
                    let camera_query = crate::transform_clock::query_for(&query, &entity);
                    let frame = if recording
                        .db
                        .latest_at(&camera_query, &entity, [k])
                        .component_batch_raw(k)
                        .is_some_and(|value| !value.is_empty())
                    {
                        typed::pinhole_frame(recording, &query, &entity)
                    } else {
                        crate::robotics::source_frame(&recording.db, &query, &entity)
                    };
                    let mut projection = camera(&forest, frame)?;
                    let camera = typed_camera_path(recording, &query, &forest, frame)
                        .context("Missing camera source path")?;
                    projection.camera_path = camera.to_string();
                    if camera == entity {
                        let (w, h, d) = plane_size(recording, &query, &camera)?;
                        projection.resolution = [w, h];
                        projection.image_plane_distance = d;
                    }
                    Ok(projection)
                })();
                match resolved {
                    Ok(projection) => CameraPlacement {
                        path: path.clone(),
                        projection: Some(projection),
                        reason: None,
                    },
                    Err(error) => CameraPlacement {
                        path: path.clone(),
                        projection: None,
                        reason: Some(error.to_string()),
                    },
                }
            })
            .collect())
    }
}
pub(crate) fn world(projection: &Projection, x: f32, y: f32, depth: f32) -> [f32; 3] {
    let [fx, fy, cx, cy] = projection.intrinsics;
    let p = [(x - cx) * depth / fx, (y - cy) * depth / fy, depth];
    std::array::from_fn(|a| {
        projection.root_from_rdf[a] * p[0]
            + projection.root_from_rdf[3 + a] * p[1]
            + projection.root_from_rdf[6 + a] * p[2]
            + projection.root_from_rdf[9 + a]
    })
}
fn rectangle(projection: &Projection, width: f32, height: f32, distance: f32) -> [[f32; 3]; 4] {
    [[0., 0.], [width, 0.], [width, height], [0., height]]
        .map(|pixel| world(projection, pixel[0], pixel[1], distance))
}
fn plane_size(
    recording: &Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Result<(f32, f32, f32)> {
    let query = crate::transform_clock::query_for(query, path);
    let resolution = a::Pinhole::descriptor_resolution().component;
    let distance = a::Pinhole::descriptor_image_plane_distance().component;
    let settings = recording.db.latest_at(&query, path, [resolution, distance]);
    let resolutions = settings
        .component_batch::<c::Resolution>(resolution)
        .context("Pinhole frustum needs resolution")?;
    ensure!(
        resolutions.len() == 1,
        "Pinhole resolution must be singular"
    );
    let [width, height] = resolutions[0].0.0;
    ensure!(
        width.is_finite() && height.is_finite() && width > 0. && height > 0.,
        "Invalid pinhole resolution"
    );
    let distances = settings
        .component_batch::<c::ImagePlaneDistance>(distance)
        .unwrap_or_default();
    ensure!(
        distances.len() <= 1,
        "Image plane distance must be singular"
    );
    let distance = distances.first().map(|value| value.0.0).unwrap_or(0.3);
    ensure!(
        distance.is_finite() && distance > 0.,
        "Invalid image plane distance"
    );
    Ok((width, height, distance))
}
/// Corners of an image on its associated pinhole, including supported image-space affine transforms.
pub fn image_plane(
    recording: &mut Recording,
    name: TimelineName,
    path: &EntityPath,
    cursor: i64,
) -> Result<Option<ImagePlane>> {
    image_plane_with_size(recording, name, path, cursor, None)
}
pub fn image_plane_with_size(
    recording: &mut Recording,
    name: TimelineName,
    path: &EntityPath,
    cursor: i64,
    source_size: Option<[usize; 2]>,
) -> Result<Option<ImagePlane>> {
    recording
        .transforms
        .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
    let query = LatestAtQuery::new(name, cursor);
    let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
    let frame = crate::robotics::source_frame(&recording.db, &query, path);
    let Some(from_frame) = forest.root_from_frame(frame) else {
        return Ok(None);
    };
    if forest.pinhole_tree_root_info(from_frame.root).is_none() {
        return Ok(None);
    }
    let projection = camera(&forest, frame)?;
    let camera_path = typed::camera_path(recording, &query, &forest, frame)
        .context("Image pinhole source entity is unresolved")?;
    let (camera_width, camera_height, distance) = plane_size(recording, &query, &camera_path)?;
    let [width, height] = source_size
        .map(|s| [s[0] as f32, s[1] as f32])
        .unwrap_or([camera_width, camera_height]);
    let m = typed::image_affine(&forest, frame)?;
    let corners = [[0., 0.], [width, 0.], [width, height], [0., height]].map(|[x, y]| {
        world(
            &projection,
            m[0] * x + m[2] * y + m[4],
            m[1] * x + m[3] * y + m[5],
            distance,
        )
    });
    Ok(Some(ImagePlane {
        camera_path: camera_path.to_string(),
        corners,
    }))
}
fn bounds(projection: &mut Projection, positions: impl Iterator<Item = [f32; 3]>) -> Result<()> {
    let mut min = [f32::INFINITY; 3];
    let mut max = [f32::NEG_INFINITY; 3];
    let mut any = false;
    for p in positions {
        ensure!(
            p.iter().all(|v| v.is_finite()),
            "Depth back-projection overflow"
        );
        any = true;
        for a in 0..3 {
            min[a] = min[a].min(p[a]);
            max[a] = max[a].max(p[a]);
        }
    }
    if !any {
        min = projection.root_from_rdf[9..].try_into()?;
        max = min;
    }
    projection.bounds_min = min;
    projection.bounds_max = max;
    Ok(())
}
fn extract(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: Sample,
    max_pixels: usize,
    encoded: bool,
) -> Result<DepthCloud> {
    let query = LatestAtQuery::new(name, sampled.time);
    let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
    let mut projection = camera(&forest, TransformFrameIdHash::from_entity_path(path))?;
    let mut ancestor = Some(path.clone());
    while let Some(current) = ancestor {
        let intrinsics = a::Pinhole::descriptor_image_from_camera().component;
        if recording
            .db
            .latest_at(&query, &current, [intrinsics])
            .component_batch_raw(intrinsics)
            .is_some_and(|v| !v.is_empty())
        {
            projection.camera_path = current.to_string();
            break;
        }
        ancestor = current.parent();
    }
    let (buffer, meter, range, colormap, fill) = if encoded {
        (
            a::EncodedDepthImage::descriptor_blob().component,
            a::EncodedDepthImage::descriptor_meter().component,
            a::EncodedDepthImage::descriptor_depth_range().component,
            a::EncodedDepthImage::descriptor_colormap().component,
            a::EncodedDepthImage::descriptor_point_fill_ratio().component,
        )
    } else {
        (
            a::DepthImage::descriptor_buffer().component,
            a::DepthImage::descriptor_meter().component,
            a::DepthImage::descriptor_depth_range().component,
            a::DepthImage::descriptor_colormap().component,
            a::DepthImage::descriptor_point_fill_ratio().component,
        )
    };
    let format = a::DepthImage::descriptor_format().component;
    let media = a::EncodedDepthImage::descriptor_media_type().component;
    let latest = recording.db.latest_at(
        &query,
        path,
        [buffer, format, media, meter, range, colormap, fill],
    );
    let meters = latest
        .component_batch::<c::DepthMeter>(meter)
        .unwrap_or_default();
    ensure!(meters.len() <= 1, "Depth meter must be singular");
    let source_meter = meters.first().map(|v| v.0.0).unwrap_or(1000.);
    ensure!(
        source_meter.is_finite() && source_meter > 0.,
        "Depth meter must be finite and positive"
    );
    let decoded = if encoded {
        let buffers = latest
            .component_batch::<c::Blob>(buffer)
            .context("Missing encoded depth buffer")?;
        ensure!(buffers.len() == 1, "Encoded depth buffer must be singular");
        let media_types = latest
            .component_batch::<c::MediaType>(media)
            .unwrap_or_default();
        ensure!(media_types.len() <= 1, "Depth media type must be singular");
        crate::depth_decode::encoded(
            &buffers[0].0,
            media_types.first().map(|v| v.0.as_str()),
            source_meter,
        )?
    } else {
        let formats = latest
            .component_batch::<c::ImageFormat>(format)
            .context("Missing depth image format")?;
        ensure!(formats.len() == 1, "Depth image format must be singular");
        let buffers = latest
            .component_batch::<c::ImageBuffer>(buffer)
            .context("Missing depth buffer")?;
        ensure!(buffers.len() == 1, "Depth buffer must be singular");
        crate::depth_decode::raw(&buffers[0].0, &formats[0], source_meter)?
    };
    let (width, height) = (decoded.width, decoded.height);
    ensure!(
        projection.resolution == [0., 0.] || projection.resolution == [width as f32, height as f32],
        "Depth dimensions differ from the logged pinhole resolution"
    );
    let meter = decoded.meter;
    let source = decoded.values;
    ensure!(max_pixels > 0, "Depth pixel budget must be positive");
    let mut stride = ((width * height) as f64 / max_pixels as f64)
        .sqrt()
        .ceil()
        .max(1.) as usize;
    while width.div_ceil(stride) * height.div_ceil(stride) > max_pixels
        || width.div_ceil(stride) > 4096
        || height.div_ceil(stride) > 4096
    {
        stride += 1;
    }
    let (w, h) = (width.div_ceil(stride), height.div_ceil(stride));
    let values = crate::depth_decode::reduce(&source, width, height, stride);
    projection.intrinsics = projection.intrinsics.map(|v| v / stride as f32);
    projection.source_resolution = [width as u32, height as u32];
    projection.sample_origin = [0, 0];
    projection.sample_stride = stride as u32;
    let colors = latest
        .component_batch::<c::Colormap>(colormap)
        .unwrap_or_default();
    ensure!(colors.len() <= 1, "Depth colormap must be singular");
    let color = colors.first().copied().unwrap_or_default();
    ensure!(
        matches!(color, c::Colormap::Turbo | c::Colormap::Grayscale),
        "Only Turbo and Grayscale depth colormaps are implemented"
    );
    projection.colormap = color as u8;
    let fills = latest
        .component_batch::<c::FillRatio>(fill)
        .unwrap_or_default();
    ensure!(fills.len() <= 1, "Depth fill ratio must be singular");
    projection.point_fill_ratio = fills.first().map(|v| v.0.0).unwrap_or(1.);
    ensure!(
        projection.point_fill_ratio.is_finite()
            && projection.point_fill_ratio > 0.
            && projection.point_fill_ratio <= 10.,
        "Depth fill ratio must be in (0,10]"
    );
    let ranges = latest
        .component_batch::<c::ValueRange>(range)
        .unwrap_or_default();
    ensure!(ranges.len() <= 1, "Depth range must be singular");
    projection.depth_range = if let Some(range) = ranges.first() {
        range.0.0.map(|v| v as f32 / source_meter)
    } else {
        let max = source.iter().copied().max().unwrap_or(0) as f32 / meter;
        [0., if max > 0. { max } else { 1. }]
    };
    ensure!(
        projection.depth_range.iter().all(|v| v.is_finite())
            && projection.depth_range[0] < projection.depth_range[1],
        "Invalid depth color range"
    );
    let tile = DepthTile {
        width: w as u16,
        height: h as u16,
        meter,
        values,
    };
    projection.resolution = [w as f32, h as f32];
    tile.encode()?;
    let copy = projection.clone();
    bounds(
        &mut projection,
        tile.values
            .iter()
            .enumerate()
            .filter(|(_, v)| **v > 0)
            .map(|(i, v)| world(&copy, (i % w) as f32, (i / w) as f32, *v as f32 / meter)),
    )?;
    Ok(DepthCloud {
        tile,
        projection,
        sample_time: sampled.time,
        source_hz: sampled.source_hz,
        delivered_hz: sampled.delivered_hz,
        source_pixels: width * height,
        source_format: decoded.format,
        source_meter,
        invalid_samples: decoded.invalid,
    })
}

pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_depth_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static("world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    recording.log_static(
        "world/camera",
        &a::Transform3D::from_translation([0., 0., 1.]),
    )?;
    recording.log_static(
        "world/camera",
        &a::Pinhole::from_focal_length_and_resolution([48., 48.], [64., 48.])
            .with_image_plane_distance(0.4),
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
        let values = (0..64 * 48)
            .map(|i| {
                if i % 7 == 0 {
                    0_u16
                } else {
                    1000 + frame as u16 * 20 + (i % 64) as u16 * 10
                }
            })
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        recording.log(
            "world/camera/depth",
            &a::DepthImage::from_gray16(values, [64, 48])
                .with_meter(1000.)
                .with_depth_range([0., 2500.]),
        )?;
    }
    recording.set_time_sequence("frame", 4);
    recording.log("world/camera/depth", &a::Clear::flat())?;
    recording.flush_blocking()?;
    Ok(storage.take())
}

pub fn rgbd_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    rgbd_fixture_impl(false)
}
pub fn depth_formats_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    rgbd_fixture_impl(true)
}
fn rgbd_fixture_impl(formats: bool) -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_rgbd_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static("world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    recording.log_static(
        "world/camera",
        &a::Transform3D::from_translation([0., 0., 1.]),
    )?;
    recording.log_static(
        "world/camera",
        &a::Pinhole::from_focal_length_and_resolution([48., 48.], [64., 48.])
            .with_image_plane_distance(0.4),
    )?;
    let color = (0..64 * 48)
        .flat_map(|i| {
            if i < 64 * 24 {
                if i % 64 < 32 {
                    [255, 0, 0, 255]
                } else {
                    [0, 255, 0, 255]
                }
            } else if i % 64 < 32 {
                [0, 0, 255, 255]
            } else {
                [255, 255, 255, 255]
            }
        })
        .collect::<Vec<_>>();
    if !formats {
        recording.log_static(
            "world/camera/color",
            &a::Image::from_rgba32(color.clone(), [64, 48]),
        )?;
    }
    for frame in 0..=20_i64 {
        recording.set_time_sequence("frame", frame);
        if formats && frame % 2 == 0 {
            recording.log(
                "world/camera/color",
                &a::Image::from_rgba32(color.clone(), [64, 48]),
            )?;
        }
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
        let values = (0..64 * 48)
            .map(|i| {
                if i % 7 == 0 {
                    0_u16
                } else {
                    1000 + frame as u16 * 20 + (i % 64) as u16 * 10
                }
            })
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        if formats {
            let (bytes, media, meter): (&[u8], &str, f32) = match frame % 5 {
                0 => (
                    include_bytes!("../../../../tests/fixtures/depth-formats/replay.png"),
                    "image/png",
                    1000.,
                ),
                1 => (
                    include_bytes!("../../../../tests/fixtures/depth-formats/replay-u16.tiff"),
                    "image/tiff",
                    1000.,
                ),
                2 => (
                    include_bytes!("../../../../tests/fixtures/depth-formats/replay-f32.tiff"),
                    "image/tiff",
                    1.,
                ),
                3 => (
                    include_bytes!("../../../../tests/fixtures/depth-formats/replay.rvl"),
                    "application/rvl",
                    1000.,
                ),
                _ => (
                    include_bytes!("../../../../tests/fixtures/depth-formats/replay-inverse.rvl"),
                    "application/rvl",
                    1.,
                ),
            };
            recording.log(
                "world/camera/depth",
                &a::EncodedDepthImage::new(bytes.to_vec())
                    .with_media_type(c::MediaType::from(media))
                    .with_meter(meter)
                    .with_depth_range([0., 2.5 * meter as f64]),
            )?;
        } else {
            recording.log(
                "world/camera/depth",
                &a::DepthImage::from_gray16(values, [64, 48])
                    .with_meter(1000.)
                    .with_depth_range([0., 2500.]),
            )?;
        }
    }
    recording.set_time_sequence("frame", 4);
    recording.log("world/camera/depth", &a::Clear::flat())?;
    recording.flush_blocking()?;
    Ok(storage.take())
}

impl StoreHub {
    pub fn cameras_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_pixels: usize,
        excluded: &BTreeSet<String>,
    ) -> Result<Vec<CameraEntity>> {
        ensure!(
            (1..=10).contains(&cap)
                && (1..=rerun_xr_protocol::depth::MAX_DEPTH_PIXELS).contains(&max_pixels),
            "Invalid depth cap or pixel budget"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let request = SamplingQuery {
            rate_class: "depth",
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        let query = LatestAtQuery::new(name, time);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        let buffer = a::DepthImage::descriptor_buffer().component;
        let blob = a::EncodedDepthImage::descriptor_blob().component;
        let intrinsics = a::Pinhole::descriptor_image_from_camera().component;
        let mut entities = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if excluded.contains(&path.to_string()) {
                continue;
            }
            let latest = recording
                .db
                .latest_at(&query, path, [buffer, blob, intrinsics]);
            let is_encoded = latest
                .component_batch_raw(blob)
                .is_some_and(|v| !v.is_empty());
            let is_raw = latest
                .component_batch_raw(buffer)
                .is_some_and(|v| !v.is_empty());
            let is_depth = is_raw || is_encoded;
            let is_pinhole = latest
                .component_batch_raw(intrinsics)
                .is_some_and(|v| !v.is_empty());
            if !is_depth && !is_pinhole {
                continue;
            }
            let mut entity = CameraEntity {
                path: path.to_string(),
                archetypes: Vec::new(),
                depth: None,
                frustum: None,
                pinhole: None,
                reason: None,
            };
            let result = (|| -> Result<()> {
                let archetypes: BTreeSet<String> = recording
                    .source_descriptors(path)
                    .into_iter()
                    .filter(|d| {
                        recording
                            .db
                            .latest_at(&query, path, [d.component])
                            .component_batch_raw(d.component)
                            .is_some_and(|v| !v.is_empty())
                    })
                    .filter_map(|d| d.archetype)
                    .filter(|a| {
                        !matches!(
                            a.as_str(),
                            "rerun.archetypes.Transform3D"
                                | "rerun.archetypes.ViewCoordinates"
                                | "rerun.archetypes.Clear"
                        )
                    })
                    .map(|a| a.to_string())
                    .collect();
                entity.archetypes = archetypes.into_iter().collect();
                let extra = entity.archetypes.iter().any(|a| {
                    !((is_pinhole
                        && !is_depth
                        && matches!(
                            a.as_str(),
                            "rerun.archetypes.Image" | "rerun.archetypes.EncodedImage"
                        ))
                        || matches!(
                            a.as_str(),
                            "rerun.archetypes.DepthImage"
                                | "rerun.archetypes.EncodedDepthImage"
                                | "rerun.archetypes.Pinhole"
                        ))
                });
                ensure!(
                    !extra,
                    "Additional archetypes on a camera/depth entity are not implemented: {}",
                    entity.archetypes.join(", ")
                );
                ensure!(
                    !(is_depth && is_pinhole),
                    "DepthImage and Pinhole on the same entity are not implemented; log depth below its camera"
                );
                ensure!(
                    !(is_raw && is_encoded),
                    "Conflicting raw and encoded depth on the same entity"
                );
                if is_depth {
                    let sampled = sample(
                        recording,
                        &request,
                        path,
                        if is_encoded { blob } else { buffer },
                    )?
                    .context("Depth unavailable at sampled cursor")?;
                    entity.depth = Some(extract(
                        recording, name, path, sampled, max_pixels, is_encoded,
                    )?);
                } else {
                    let mut projection =
                        camera(&forest, TransformFrameIdHash::from_entity_path(path))?;
                    projection.camera_path = path.to_string();
                    let (w, h, d) = plane_size(recording, &query, path)?;
                    projection.resolution = [w, h];
                    projection.image_plane_distance = d;
                    let color = a::Pinhole::descriptor_color().component;
                    let radius = a::Pinhole::descriptor_line_width().component;
                    let settings = recording.db.latest_at(&query, path, [color, radius]);
                    let origin = projection.root_from_rdf[9..].try_into()?;
                    let corners = rectangle(&projection, w, h, d);
                    let strips = (0..4)
                        .flat_map(|i| {
                            [
                                vec![origin, corners[i]],
                                vec![corners[i], corners[(i + 1) % 4]],
                            ]
                        })
                        .collect::<Vec<_>>();
                    let copy = strips.clone();
                    bounds(&mut projection, copy.into_iter().flatten())?;
                    let colors = settings
                        .component_batch::<c::Color>(color)
                        .unwrap_or_default();
                    ensure!(colors.len() <= 1, "Pinhole color must be singular");
                    let color = colors
                        .first()
                        .map(|v| v.0.0.to_be_bytes())
                        .unwrap_or([100, 170, 255, 255]);
                    let (radius, screen_space) = crate::robotics::uniform_radius(
                        &settings
                            .component_batch::<c::Radius>(radius)
                            .unwrap_or_default(),
                    )?;
                    let tile = LineTile {
                        radii: None,
                        strips,
                        colours: vec![color; 8],
                        radius,
                        screen_space,
                    };
                    tile.encode()?;
                    entity.frustum = Some(tile);
                    entity.pinhole = Some(projection);
                }
                Ok(())
            })();
            if let Err(error) = result {
                entity.reason = Some(error.to_string());
            }
            entities.push(entity);
        }
        Ok(entities)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::encodings::ChannelDatatype;
    #[test]
    fn sparse_reduction_keeps_a_valid_ray_and_camera_orientation() -> Result<()> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("depth_sparse").memory()?;
        stream.log_static("camera", &a::Transform3D::from_translation([2., 3., 4.]))?;
        stream.log_static(
            "camera",
            &a::Pinhole::new([[3., 0., 0.], [0., 3., 0.], [1., 1., 1.]])
                .with_resolution([3., 3.])
                .with_camera_xyz(c::ViewCoordinates::RFU),
        )?;
        let raw = [0_u16, 0, 0, 0, 1000, 0, 0, 0, 0]
            .into_iter()
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        stream.log_static(
            "camera/depth",
            &a::DepthImage::from_gray16(raw, [3, 3]).with_meter(1000.),
        )?;
        stream.set_time_sequence("frame", 10);
        stream.log("camera/depth", &a::Clear::flat())?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let scene = hub.cameras_at(&id, "frame", 10, 5, 1, &Default::default())?;
        let cloud = scene.iter().find_map(|e| e.depth.as_ref()).unwrap();
        assert_eq!(cloud.tile.values, [1000]);
        assert_eq!(cloud.tile.width, 1);
        assert_eq!(cloud.tile.height, 1);
        assert_eq!(
            world(&cloud.projection, 0., 0., 1.),
            [2. - 1. / 3., 4., 4. + 1. / 3.]
        );
        assert_eq!(cloud.projection.intrinsics, [1., 1., 1. / 3., 1. / 3.]);
        assert_eq!(
            cloud.source_hz, 0.,
            "Static depth must retain static precedence across temporal clears"
        );
        Ok(())
    }
    #[test]
    fn missing_cameras_and_unsupported_depth_are_visible_diagnostics() -> Result<()> {
        let (stream, storage) =
            re_sdk::RecordingStreamBuilder::new("depth_diagnostics").memory()?;
        stream.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([1., 1.], [1., 1.]),
        )?;
        stream.set_time_sequence("frame", 0);
        stream.log("orphan", &a::DepthImage::from_gray16(vec![232, 3], [1, 1]))?;
        stream.log(
            "camera/float",
            &a::DepthImage::from_data_type_and_bytes(
                1_f32.to_le_bytes().to_vec(),
                [1, 1],
                ChannelDatatype::F64,
            ),
        )?;
        stream.log(
            "camera/mixed",
            &a::DepthImage::from_gray16(vec![232, 3], [1, 1]),
        )?;
        stream.log(
            "camera/mixed",
            &a::TextDocument::new("Unsupported extra data"),
        )?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let scene = hub.cameras_at(&id, "frame", 0, 5, 76800, &Default::default())?;
        for (path, reason) in [
            ("/orphan", "ancestor Pinhole"),
            ("/camera/float", "Unsupported raw depth datatype"),
            ("/camera/mixed", "Additional archetypes"),
        ] {
            let e = scene.iter().find(|e| e.path == path).unwrap();
            assert!(
                e.archetypes
                    .iter()
                    .any(|a| a == "rerun.archetypes.DepthImage")
            );
            assert!(e.depth.is_none());
            assert!(
                e.reason.as_ref().unwrap().contains(reason),
                "{:?}",
                e.reason
            );
        }
        Ok(())
    }
    #[test]
    fn encoded_formats_replay_clear_reverse_and_independent_image_grid() -> Result<()> {
        let mut hub = StoreHub::default();
        for msg in depth_formats_fixture()? {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        for cursor in [0, 3, 4, 5, 11, 20, 3, 0, 20] {
            let entities = hub.cameras_at(&id, "frame", cursor, 5, 768, &Default::default())?;
            assert!(
                entities.iter().all(|e| e.reason.is_none()),
                "{:?}",
                entities.iter().map(|e| &e.reason).collect::<Vec<_>>()
            );
            if cursor == 4 {
                assert!(entities.iter().all(|e| e.depth.is_none()));
                continue;
            }
            let cloud = entities.iter().find_map(|e| e.depth.as_ref()).unwrap();
            assert_eq!(cloud.tile.values.len(), 768);
            assert_eq!(cloud.projection.intrinsics, [24., 24., 16., 12.]);
            assert_eq!(cloud.projection.sample_origin, [0, 0]);
            assert_eq!(cloud.projection.sample_stride, 2);
            assert_eq!(cloud.tile.meter, 1000.);
            assert!(cloud.invalid_samples > 0);
            assert_eq!(cloud.delivered_hz, 5.);
            let images = hub.images_at(&id, "frame", cursor, 10, 921600, &Default::default())?;
            let image = images.iter().find(|e| e.tile.is_some()).unwrap();
            if cursor == 3 {
                assert_eq!(cloud.sample_time, 0);
                assert_eq!(image.sample_time, 3);
            }
            assert_eq!(image.delivered_hz, 10.);
            for (i, value) in cloud
                .tile
                .values
                .iter()
                .enumerate()
                .filter(|(_, v)| **v > 0)
            {
                let anchor = [(i % 32) * 2, (i / 32) * 2];
                let source_projection = Projection {
                    intrinsics: [48., 48., 32., 24.],
                    ..cloud.projection.clone()
                };
                assert_eq!(
                    world(
                        &cloud.projection,
                        (i % 32) as f32,
                        (i / 32) as f32,
                        *value as f32 / 1000.
                    ),
                    world(
                        &source_projection,
                        anchor[0] as f32,
                        anchor[1] as f32,
                        *value as f32 / 1000.
                    )
                );
            }
        }
        Ok(())
    }
    #[test]
    fn mixed_formats_keep_valid_entities_and_report_bad_sources() -> Result<()> {
        let (stream, storage) =
            re_sdk::RecordingStreamBuilder::new("depth_formats_mixed").memory()?;
        stream.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 4.], [2., 2.]),
        )?;
        let png = include_bytes!("../../../../tests/fixtures/depth-formats/u16.png").to_vec();
        stream.set_time_sequence("frame", 0);
        stream.log("camera/png", &a::EncodedDepthImage::new(png.clone()))?;
        stream.log(
            "camera/bad",
            &a::EncodedDepthImage::new(png.clone())
                .with_media_type(c::MediaType::from("image/tiff")),
        )?;
        stream.log(
            "camera/float",
            &a::DepthImage::from_data_type_and_bytes(
                include_bytes!("../../../../tests/fixtures/depth-formats/fractional.f32").to_vec(),
                [2, 2],
                ChannelDatatype::F32,
            )
            .with_meter(1.),
        )?;
        stream.log(
            "camera/u8",
            &a::DepthImage::from_data_type_and_bytes(
                vec![0, 1, 128, 255],
                [2, 2],
                ChannelDatatype::U8,
            ),
        )?;
        stream.log("camera/conflict", &a::EncodedDepthImage::new(png))?;
        stream.log(
            "camera/conflict",
            &a::DepthImage::from_gray16(vec![0; 8], [2, 2]),
        )?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let entities = hub.cameras_at(&id, "frame", 0, 5, 76800, &Default::default())?;
        let cloud = entities
            .iter()
            .find(|e| e.path == "/camera/float")
            .unwrap()
            .depth
            .as_ref()
            .unwrap();
        assert_eq!(cloud.tile.values, [0, 1000, 2501, 0]);
        assert_eq!(
            world(&cloud.projection, 0., 1., 2.501),
            [-1.2505, 0., 2.501]
        );
        assert_eq!(cloud.projection.bounds_max, [0., 0., 2.501]);
        assert_eq!(entities.iter().filter(|e| e.depth.is_some()).count(), 3);
        for name in ["/camera/bad", "/camera/conflict"] {
            assert!(
                entities
                    .iter()
                    .find(|e| e.path == name)
                    .unwrap()
                    .reason
                    .is_some()
            );
        }
        Ok(())
    }
    fn hub() -> Result<(StoreHub, String)> {
        let mut hub = StoreHub::default();
        for msg in fixture()? {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        Ok((hub, id))
    }
    #[test]
    fn depth_rays_use_camera_pose_units_and_exact_downsampled_intrinsics() -> Result<()> {
        let (mut hub, id) = hub()?;
        let entities = hub.cameras_at(&id, "frame", 0, 5, 76800, &Default::default())?;
        for e in &entities {
            assert!(e.reason.is_none(), "{}: {:?}", e.path, e.reason);
        }
        let cloud = entities.iter().find_map(|e| e.depth.as_ref()).unwrap();
        assert_eq!(cloud.tile.values[0], 0);
        assert_eq!(cloud.tile.values[1], 1010);
        assert_eq!(
            cloud.projection.root_from_rdf,
            [1., 0., 0., 0., 1., 0., 0., 0., 1., 10., 20., 31.]
        );
        assert_eq!(cloud.projection.depth_range, [0., 2.5]);
        let p = world(&cloud.projection, 1., 0., 1.01);
        assert!((p[0] - (10. - 31. * 1.01 / 48.)).abs() < 1e-5);
        assert!((p[2] - 32.01).abs() < 1e-5);
        let reduced = hub.cameras_at(&id, "frame", 0, 5, 768, &Default::default())?;
        let reduced = reduced.iter().find_map(|e| e.depth.as_ref()).unwrap();
        assert_eq!((reduced.tile.width, reduced.tile.height), (32, 24));
        assert_eq!(reduced.projection.intrinsics, [24., 24., 16., 12.]);
        assert_eq!(cloud.projection.sample_stride, 1);
        assert_eq!(cloud.projection.source_resolution, [64, 48]);
        assert_eq!(reduced.projection.sample_stride, 2);
        assert_eq!(reduced.projection.sample_origin, [0, 0]);
        assert_eq!(reduced.projection.source_resolution, [64, 48]);
        assert_eq!(
            reduced.projection.sample_origin[0] + reduced.projection.sample_stride,
            2
        );
        assert_eq!(
            world(
                &reduced.projection,
                1.,
                0.,
                reduced.tile.values[1] as f32 / 1000.
            ),
            world(&cloud.projection, 2., 0., 1.02)
        );
        assert_eq!(
            entities
                .iter()
                .filter_map(|e| e.frustum.as_ref())
                .map(|l| l.strips.len())
                .sum::<usize>(),
            8
        );
        Ok(())
    }
    #[test]
    fn five_hz_sampling_does_not_cross_clear_lifetimes() -> Result<()> {
        let (mut hub, id) = hub()?;
        let at3 = hub.cameras_at(&id, "frame", 3, 5, 76800, &Default::default())?;
        assert_eq!(
            at3.iter()
                .find_map(|e| e.depth.as_ref())
                .unwrap()
                .sample_time,
            0
        );
        let at4 = hub.cameras_at(&id, "frame", 4, 5, 76800, &Default::default())?;
        assert!(!at4.iter().any(|e| e.depth.is_some()));
        for cursor in [5, 5, 3, 19, 20, 5] {
            let entities = hub.cameras_at(&id, "frame", cursor, 5, 76800, &Default::default())?;
            let cloud = entities.iter().find_map(|e| e.depth.as_ref()).unwrap();
            assert_eq!(
                cloud.sample_time,
                match cursor {
                    3 => 0,
                    19 => 18,
                    20 => 20,
                    _ => 5,
                }
            );
            assert_eq!(cloud.source_hz, 30.);
            assert_eq!(cloud.delivered_hz, 5.);
        }
        Ok(())
    }
    #[test]
    fn rgbd_color_uses_the_depth_source_pixel() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rgbd_fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let cameras = hub.cameras_at(&id, "frame", 0, 5, 76_800, &Default::default())?;
        let depth = cameras
            .iter()
            .find_map(|entity| entity.depth.as_ref())
            .unwrap();
        assert_eq!(depth.projection.camera_path, "/world/camera");
        assert_eq!(depth.projection.sample_stride, 1);
        assert_eq!(depth.projection.sample_origin, [0, 0]);
        assert_eq!(depth.projection.source_resolution, [64, 48]);
        let images = hub.images_at(&id, "frame", 0, 10, 921_600, &Default::default())?;
        let color = images
            .iter()
            .find(|entity| entity.path == "/world/camera/color")
            .unwrap();
        assert!(
            color.tile.is_some() && color.reason.is_none(),
            "{:?}",
            color.reason
        );
        assert_eq!(color.camera_path.as_deref(), Some("/world/camera"));
        assert!(color.image_plane.is_some());
        let cleared = hub.cameras_at(&id, "frame", 4, 5, 76_800, &Default::default())?;
        assert!(cleared.iter().all(|entity| entity.depth.is_none()));
        let still = hub.images_at(&id, "frame", 4, 10, 921_600, &Default::default())?;
        assert!(
            still
                .iter()
                .any(|entity| entity.path == "/world/camera/color" && entity.tile.is_some())
        );
        Ok(())
    }
}
