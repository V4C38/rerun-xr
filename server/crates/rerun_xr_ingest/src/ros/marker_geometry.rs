//! Standard SDK archetypes plus lossless marker presentation metadata. Custom
//! fields have no archetype, so they never create extra unsupported entities.
use super::{
    markers::{Marker, MarkerTimes},
    tf::{self, TfBuffer},
};
use anyhow::{Context, Result, bail, ensure};
use re_sdk_types::{AnyValues, archetypes as a, components as c};
use serde_json::{Value, json};
use std::path::{Path, PathBuf};
pub const MARKER_COMPONENT: &str = "rerunxr.ros_marker";
pub const LABEL_COMPONENT: &str = "rerunxr.ros_label";
pub const LINE_COLORS_COMPONENT: &str = "rerunxr.ros_line_vertex_colors";

pub fn rgba(color: [f32; 4]) -> [u8; 4] {
    color.map(|v| (v.clamp(0., 1.) * 255.).round() as u8)
}
fn packed(color: [f32; 4]) -> u32 {
    u32::from_be_bytes(rgba(color))
}
fn f32point(value: [f64; 3]) -> Result<[f32; 3]> {
    let value = value.map(|v| v as f32);
    ensure!(
        value.iter().all(|v| v.is_finite()),
        "Marker coordinates exceed render precision"
    );
    Ok(value)
}
fn quaternion(matrix: &[f64; 12]) -> [f32; 4] {
    let m = matrix;
    let trace = m[0] + m[4] + m[8];
    let q = if trace > 0. {
        let s = (trace + 1.).sqrt() * 2.;
        [
            (m[5] - m[7]) / s,
            (m[6] - m[2]) / s,
            (m[1] - m[3]) / s,
            0.25 * s,
        ]
    } else if m[0] > m[4] && m[0] > m[8] {
        let s = (1. + m[0] - m[4] - m[8]).sqrt() * 2.;
        [
            0.25 * s,
            (m[3] + m[1]) / s,
            (m[6] + m[2]) / s,
            (m[5] - m[7]) / s,
        ]
    } else if m[4] > m[8] {
        let s = (1. + m[4] - m[0] - m[8]).sqrt() * 2.;
        [
            (m[3] + m[1]) / s,
            0.25 * s,
            (m[7] + m[5]) / s,
            (m[6] - m[2]) / s,
        ]
    } else {
        let s = (1. + m[8] - m[0] - m[4]).sqrt() * 2.;
        [
            (m[6] + m[2]) / s,
            (m[7] + m[5]) / s,
            0.25 * s,
            (m[1] - m[3]) / s,
        ]
    };
    let norm = q.iter().map(|v| v * v).sum::<f64>().sqrt();
    q.map(|v| (v / norm) as f32)
}
struct Frame {
    name: String,
    matrix: [f64; 12],
}
fn frame(marker: &Marker, times: MarkerTimes, buffer: &TfBuffer) -> Result<Frame> {
    ensure!(
        !marker.header.frame_id.is_empty(),
        "Marker ADD has no coordinate frame"
    );
    let mut rotation = marker.pose.rotation;
    // RViz treats an unset quaternion as identity. Preserve the condition in metadata.
    if rotation == [0.; 4] {
        rotation[3] = 1.;
    }
    let pose = tf::rigid(marker.pose.translation, rotation)?;
    if marker.frame_locked {
        Ok(Frame {
            name: buffer
                .frame_name(&marker.header.frame_id)
                .unwrap_or(&marker.header.frame_id)
                .to_owned(),
            matrix: pose,
        })
    } else {
        let stamp = if marker.header.stamp_ns == 0 {
            times.log_time
        } else {
            marker.header.stamp_ns
        };
        let resolved = buffer
            .root_from_frame(&marker.header.frame_id, stamp)?
            .context("No recorded transform for unlocked marker at its source timestamp")?;
        Ok(Frame {
            name: resolved.root,
            matrix: tf::compose(&resolved.root_from_frame, &pose),
        })
    }
}
fn metadata(
    rec: &re_sdk::RecordingStream,
    path: &str,
    component: &'static str,
    value: Value,
) -> Result<()> {
    rec.log(
        path,
        &AnyValues::default().with_component::<c::Text>(component, [value.to_string()]),
    )?;
    Ok(())
}
fn color_values(marker: &Marker, count: usize) -> Vec<u32> {
    (0..count)
        .map(|i| packed(marker.colors.get(i).copied().unwrap_or(marker.color)))
        .collect()
}

pub fn log_marker(
    rec: &re_sdk::RecordingStream,
    path: &str,
    marker: &Marker,
    times: MarkerTimes,
    buffer: &TfBuffer,
    resource_root: Option<&Path>,
) -> Result<()> {
    let frame = frame(marker, times, buffer)?;
    let center = f32point(tf::point(&frame.matrix, [0.; 3]))?;
    let rotation = re_sdk_types::encodings::Quaternion::from_xyzw(quaternion(&frame.matrix));
    f32point(marker.scale)?;
    let sizes = f32point(marker.scale.map(|v| v * 0.5))?;
    let points = marker
        .points
        .iter()
        .map(|&point| f32point(tf::point(&frame.matrix, point)))
        .collect::<Result<Vec<_>>>()?;
    let mut meta = json!({"source":"rerun-xr-lens","marker_type":marker.kind,"namespace":marker.namespace,"id":marker.id,"frame_locked":marker.frame_locked,"original_frame":marker.header.frame_id,"reference_frame":frame.name,"source_stamp":marker.header.stamp_ns,"log_time":times.log_time,"scale":marker.scale,"unset_quaternion":marker.pose.rotation==[0.;4]});
    rec.log(path, &a::CoordinateFrame::new(frame.name.clone()))?;
    match marker.kind {
        0 => {
            ensure!(
                points.is_empty() || points.len() == 2,
                "Arrow needs zero or two source points"
            );
            let (origin, end, shaft_radius, head_radius, head_length, basis) = if points.len() == 2
            {
                let length = marker.points[0]
                    .iter()
                    .zip(marker.points[1])
                    .map(|(a, b)| (b - a).powi(2))
                    .sum::<f64>()
                    .sqrt();
                let head = if marker.scale[2] == 0. {
                    length * 0.23
                } else {
                    marker.scale[2].clamp(0., length)
                };
                (
                    points[0],
                    points[1],
                    [marker.scale[0] * 0.5; 2],
                    [marker.scale[1] * 0.5; 2],
                    head,
                    None,
                )
            } else {
                let end = f32point(tf::point(&frame.matrix, [marker.scale[0], 0., 0.]))?;
                let basis = vec![
                    [frame.matrix[3], frame.matrix[4], frame.matrix[5]],
                    [frame.matrix[6], frame.matrix[7], frame.matrix[8]],
                ];
                (
                    center,
                    end,
                    [marker.scale[1] * 0.5, marker.scale[2] * 0.5],
                    [marker.scale[1], marker.scale[2]],
                    marker.scale[0].abs() * 0.23,
                    Some(basis),
                )
            };
            let vector = std::array::from_fn::<_, 3, _>(|i| end[i] - origin[i]);
            rec.log(
                path,
                &a::Arrows3D::from_vectors([vector])
                    .with_origins([origin])
                    .with_colors([packed(marker.color)])
                    .with_radii([c::Radius::new_scene_units(shaft_radius[0].abs() as f32)]),
            )?;
            meta["arrow"] = json!({"shaft_radius":shaft_radius,"head_radius":head_radius,"head_length":head_length,"radial_basis":basis});
        }
        1 => rec.log(
            path,
            &a::Boxes3D::from_half_sizes([sizes])
                .with_centers([center])
                .with_quaternions([rotation])
                .with_colors([packed(marker.color)])
                .with_fill_mode(c::FillMode::Solid),
        )?,
        2 => rec.log(
            path,
            &a::Ellipsoids3D::from_half_sizes([sizes])
                .with_centers([center])
                .with_quaternions([rotation])
                .with_colors([packed(marker.color)])
                .with_fill_mode(c::FillMode::Solid),
        )?,
        3 => {
            rec.log(
                path,
                &a::Cylinders3D::from_lengths_and_radii([marker.scale[2] as f32], [sizes[0].abs()])
                    .with_centers([center])
                    .with_quaternions([rotation])
                    .with_colors([packed(marker.color)])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            meta["cylinder_radii"] = json!([marker.scale[0] * 0.5, marker.scale[1] * 0.5]);
        }
        4 | 5 => {
            ensure!(
                marker.kind != 5 || points.len() % 2 == 0,
                "Line-list point count is not even"
            );
            if points.len() >= 2 {
                let strips = if marker.kind == 4 {
                    vec![points.clone()]
                } else {
                    points.chunks_exact(2).map(|pair| pair.to_vec()).collect()
                };
                let colors = if marker.colors.is_empty() {
                    vec![packed(marker.color); strips.len()]
                } else if marker.kind == 4 {
                    vec![packed(marker.colors[0])]
                } else {
                    marker
                        .colors
                        .chunks_exact(2)
                        .map(|pair| packed(pair[0]))
                        .collect()
                };
                rec.log(
                    path,
                    &a::LineStrips3D::new(strips)
                        .with_colors(colors)
                        .with_radii([c::Radius::new_scene_units(
                            marker.scale[0].abs() as f32 * 0.5,
                        )]),
                )?;
                // SDK colors are per strip; retain original endpoint colors for the XR line mesh.
                if !marker.colors.is_empty() {
                    rec.log(
                        path,
                        &AnyValues::default().with_component::<c::Color>(
                            LINE_COLORS_COMPONENT,
                            marker.colors.iter().copied().map(packed),
                        ),
                    )?;
                    meta["line_vertex_colors_component"] = json!(LINE_COLORS_COMPONENT);
                    meta["line_vertex_count"] = json!(marker.colors.len());
                }
            }
        }
        6 => {
            if !points.is_empty() {
                rec.log(
                    path,
                    &a::Boxes3D::from_half_sizes(std::iter::repeat_n(sizes, points.len()))
                        .with_centers(points.clone())
                        .with_quaternions([rotation])
                        .with_colors(color_values(marker, points.len()))
                        .with_fill_mode(c::FillMode::Solid),
                )?;
            }
        }
        7 => {
            if !points.is_empty() {
                rec.log(
                    path,
                    &a::Ellipsoids3D::from_half_sizes(std::iter::repeat_n(sizes, points.len()))
                        .with_centers(points.clone())
                        .with_quaternions([rotation])
                        .with_colors(color_values(marker, points.len()))
                        .with_fill_mode(c::FillMode::Solid),
                )?;
            }
        }
        8 => {
            if !points.is_empty() {
                rec.log(
                    path,
                    &a::Points3D::new(points.clone())
                        .with_colors(color_values(marker, points.len()))
                        .with_radii([c::Radius::new_scene_units(
                            marker.scale[0].abs() as f32 * 0.5,
                        )]),
                )?;
                meta["point_dimensions"] = json!([marker.scale[0], marker.scale[1]]);
            }
        }
        9 => {
            metadata(
                rec,
                path,
                LABEL_COMPONENT,
                json!({"source":"rerun-xr-lens","text":marker.text,"position":center,"reference_frame":frame.name,"color":rgba(marker.color),"height_world":marker.scale[2],"billboard":true}),
            )?;
        }
        10 => {
            let (bytes, name) = if marker.mesh_resource.starts_with("embedded://") {
                ensure!(
                    !marker.mesh_data.is_empty(),
                    "Embedded marker mesh has no bytes"
                );
                (marker.mesh_data.clone(), marker.mesh_filename.clone())
            } else {
                let resolved = resolve_resource(&marker.mesh_resource, resource_root)?;
                let length = std::fs::metadata(&resolved)?.len();
                ensure!(
                    length <= 64 * 1024 * 1024,
                    "Local marker mesh exceeds 64MiB"
                );
                (
                    std::fs::read(&resolved)?,
                    resolved.to_string_lossy().into_owned(),
                )
            };
            let asset_frame = format!("rerun-xr-marker:{path}");
            let mat3 =
                std::array::from_fn::<_, 9, _>(|i| (frame.matrix[i] * marker.scale[i / 3]) as f32);
            ensure!(
                mat3.iter().all(|v| v.is_finite()),
                "Marker asset affine exceeds render precision"
            );
            rec.log(
                format!("{path}/_pose"),
                &a::Transform3D::from_mat3x3(mat3)
                    .with_translation(center)
                    .with_parent_frame(frame.name.clone())
                    .with_child_frame(asset_frame.clone()),
            )?;
            rec.log(path, &a::CoordinateFrame::new(asset_frame))?;
            let mut asset =
                a::Asset3D::from_file_contents(bytes, c::MediaType::guess_from_path(&name));
            if !marker.mesh_use_embedded_materials || marker.color != [0.; 4] {
                asset = asset.with_albedo_factor(packed(marker.color));
            }
            rec.log(path, &asset)?;
            meta["mesh_resource"] = json!(marker.mesh_resource);
            meta["mesh_resolved"] = json!(name);
            meta["mesh_use_embedded_materials"] = json!(marker.mesh_use_embedded_materials);
        }
        11 => {
            ensure!(
                points.len() % 3 == 0,
                "Triangle-list point count is not divisible by three"
            );
            if !points.is_empty() {
                let indices = (0..points.len() / 3)
                    .map(|i| [(3 * i) as u32, (3 * i + 1) as u32, (3 * i + 2) as u32]);
                let mut normals = Vec::with_capacity(points.len());
                for triangle in points.chunks_exact(3) {
                    let a = std::array::from_fn::<_, 3, _>(|i| triangle[1][i] - triangle[0][i]);
                    let b = std::array::from_fn::<_, 3, _>(|i| triangle[2][i] - triangle[0][i]);
                    let n = [
                        a[1] * b[2] - a[2] * b[1],
                        a[2] * b[0] - a[0] * b[2],
                        a[0] * b[1] - a[1] * b[0],
                    ];
                    let length = n.iter().map(|v| v * v).sum::<f32>().sqrt();
                    let n = if length > 0. {
                        n.map(|v| v / length)
                    } else {
                        [0.; 3]
                    };
                    normals.extend(std::iter::repeat_n(n, 3));
                }
                let mut mesh = a::Mesh3D::new(points.clone())
                    .with_triangle_indices(indices)
                    .with_vertex_normals(normals)
                    .with_vertex_colors(color_values(marker, points.len()))
                    .with_face_rendering(c::MeshFaceRendering::DoubleSided);
                if !marker.texture_resource.is_empty() || !marker.texture_data.is_empty() {
                    ensure!(
                        marker.uv.len() == points.len(),
                        "Textured triangle marker UV count must match vertex count"
                    );
                    let (size, pixels) = texture(marker, resource_root)?;
                    mesh = mesh
                        .with_vertex_texcoords(marker.uv.clone())
                        .with_albedo_texture_format(c::ImageFormat::rgba8(size))
                        .with_albedo_texture_buffer(pixels);
                    meta["texture_resource"] = json!(marker.texture_resource);
                }
                rec.log(path, &mesh)?;
            }
        }
        value => bail!("ROS marker type {value} is not supported"),
    }
    metadata(rec, path, MARKER_COMPONENT, meta)?;
    Ok(())
}
fn decoded_uri(value: &str) -> Result<String> {
    let bytes = value.as_bytes();
    let mut output = Vec::new();
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' {
            ensure!(i + 2 < bytes.len(), "Truncated local resource URI escape");
            output.push(u8::from_str_radix(
                std::str::from_utf8(&bytes[i + 1..i + 3])?,
                16,
            )?);
            i += 3;
        } else {
            output.push(bytes[i]);
            i += 1;
        }
    }
    Ok(String::from_utf8(output)?)
}
fn resolve_local_resource(uri: &str, resource_root: Option<&Path>) -> Result<PathBuf> {
    let mut candidates = Vec::new();
    if let Some(path) = uri.strip_prefix("file://") {
        let path = decoded_uri(path)?;
        let path = path.strip_prefix("localhost").unwrap_or(&path);
        ensure!(
            path.starts_with('/'),
            "Only local file resource URIs are supported"
        );
        candidates.push(PathBuf::from(path));
    } else if let Some(path) = uri.strip_prefix("package://") {
        let path = decoded_uri(path)?;
        ensure!(
            !path.split('/').any(|part| part == ".."),
            "Package resource cannot escape its package"
        );
        if let Some(root) = resource_root {
            candidates.push(root.join(&path));
            candidates.push(root.join("share").join(&path));
        }
        for name in ["AMENT_PREFIX_PATH", "CMAKE_PREFIX_PATH"] {
            if let Some(paths) = std::env::var_os(name) {
                for root in std::env::split_paths(&paths) {
                    candidates.push(root.join("share").join(&path));
                }
            }
        }
        if let Some(paths) = std::env::var_os("ROS_PACKAGE_PATH") {
            for root in std::env::split_paths(&paths) {
                candidates.push(root.join(&path));
            }
        }
    } else if uri.contains("://") {
        bail!("Only recorded local file/package mesh resources are supported");
    } else {
        let path = PathBuf::from(decoded_uri(uri)?);
        if path.is_absolute() {
            candidates.push(path);
        } else if let Some(root) = resource_root {
            candidates.push(root.join(path));
        }
    }
    let path = candidates
        .into_iter()
        .find(|path| path.is_file())
        .context("Local ROS mesh resource was not found")?
        .canonicalize()?;
    Ok(path)
}
pub fn resolve_resource(uri: &str, resource_root: Option<&Path>) -> Result<PathBuf> {
    let path = resolve_local_resource(uri, resource_root)?;
    ensure!(
        matches!(
            path.extension()
                .and_then(|v| v.to_str())
                .map(str::to_ascii_lowercase)
                .as_deref(),
            Some("glb" | "gltf" | "obj" | "stl" | "dae" | "ply")
        ),
        "Unsupported local marker mesh extension"
    );
    Ok(path)
}

fn texture(marker: &Marker, root: Option<&Path>) -> Result<([u32; 2], Vec<u8>)> {
    ensure!(
        marker.texture_data.len() <= 16 * 1024 * 1024,
        "Marker texture exceeds 16MiB compressed budget"
    );
    let bytes = if !marker.texture_data.is_empty() {
        marker.texture_data.clone()
    } else {
        ensure!(
            !marker.texture_resource.starts_with("embedded://"),
            "Embedded marker texture has no bytes"
        );
        let path = resolve_local_resource(&marker.texture_resource, root)?;
        ensure!(
            std::fs::metadata(&path)?.len() <= 16 * 1024 * 1024,
            "Marker texture exceeds 16MiB compressed budget"
        );
        std::fs::read(path)?
    };
    ensure!(
        bytes.len() <= 16 * 1024 * 1024,
        "Marker texture exceeds 16MiB compressed budget"
    );
    let mut reader = image::ImageReader::new(std::io::Cursor::new(bytes)).with_guessed_format()?;
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(4096);
    limits.max_image_height = Some(4096);
    limits.max_alloc = Some(64 * 1024 * 1024);
    reader.limits(limits);
    let image = reader.decode()?.to_rgba8();
    Ok(([image.width(), image.height()], image.into_raw()))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn marker() -> Marker {
        Marker {
            header: super::super::cdr::Header {
                stamp_ns: 100,
                frame_id: "sensor".into(),
            },
            namespace: "ns".into(),
            id: 1,
            kind: 11,
            action: 0,
            pose: super::super::cdr::Pose {
                translation: [1., 2., 3.],
                rotation: [0., 0., 0., 1.],
            },
            scale: [1.; 3],
            color: [1.; 4],
            lifetime_ns: 0,
            frame_locked: false,
            points: vec![],
            colors: vec![],
            text: String::new(),
            mesh_resource: String::new(),
            mesh_filename: String::new(),
            mesh_data: vec![],
            mesh_use_embedded_materials: false,
            texture_resource: String::new(),
            texture_format: String::new(),
            texture_data: vec![],
            uv: vec![],
        }
    }
    #[test]
    fn frozen_and_locked_frames_preserve_source_pose_and_recorded_alias() {
        let mut tf = TfBuffer::default();
        tf.supplement_static(
            "/world",
            "/sensor",
            tf::rigid([10., 20., 30.], [0., 0., 0., 1.]).unwrap(),
        )
        .unwrap();
        let mut source = marker();
        let times = MarkerTimes {
            log_time: 200,
            publish_time: 201,
            header_stamp: 100,
        };
        let frozen = frame(&source, times, &tf).unwrap();
        assert_eq!(frozen.name, "/world");
        assert_eq!(tf::point(&frozen.matrix, [0.; 3]), [11., 22., 33.]);
        source.frame_locked = true;
        let locked = frame(&source, times, &tf).unwrap();
        assert_eq!(locked.name, "/sensor");
        assert_eq!(tf::point(&locked.matrix, [0.; 3]), [1., 2., 3.]);
        source.pose.rotation = [0.; 4];
        assert!(frame(&source, times, &tf).is_ok());
        source.header.frame_id = "missing".into();
        source.frame_locked = false;
        assert!(frame(&source, times, &tf).is_err());
    }
    #[test]
    fn texture_decode_retains_rgba_and_refuses_invalid_or_oversized_payload() {
        use image::ImageEncoder as _;
        let mut source = marker();
        source.texture_resource = "embedded://actual.png".into();
        image::codecs::png::PngEncoder::new(&mut source.texture_data)
            .write_image(
                &[255, 1, 2, 3, 4, 5, 6, 255],
                2,
                1,
                image::ExtendedColorType::Rgba8,
            )
            .unwrap();
        let (size, pixels) = texture(&source, None).unwrap();
        assert_eq!(size, [2, 1]);
        assert_eq!(pixels, [255, 1, 2, 3, 4, 5, 6, 255]);
        source.texture_data = b"invalid image".to_vec();
        assert!(texture(&source, None).is_err());
        source.texture_data = vec![0; 16 * 1024 * 1024 + 1];
        assert!(texture(&source, None).is_err());
        assert!(resolve_resource("https://example.org/model.glb", None).is_err());
        assert!(resolve_resource("package://package/../escape.glb", None).is_err());
        assert!(decoded_uri("file%2").is_err());
        assert_eq!(decoded_uri("space%20name.glb").unwrap(), "space name.glb");
    }
}
