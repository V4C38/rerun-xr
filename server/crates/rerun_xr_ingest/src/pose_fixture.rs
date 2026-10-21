//! Explicit synthetic SDK regression recording; never authentic demo evidence.
use anyhow::Result;
use base64::Engine as _;
use re_sdk_types::{archetypes as a, components as c, encodings as e};
use std::{io::Cursor, path::Path};
pub const BASE: i64 = 1_700_000_000_000_000_001;
pub const STEP: i64 = 100_000_000;
pub const PATHS: [&str; 8] = [
    "world/mixed",
    "world/lines",
    "world/arrows",
    "world/capsules",
    "world/assets/glb",
    "world/assets/gltf",
    "world/assets/obj",
    "world/assets/stl",
];
fn asset_documents(png: &[u8]) -> Result<(Vec<u8>, Vec<u8>)> {
    let mut bin = Vec::new();
    for v in [
        0f32, 0., 0., 1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 1., 0., 0., 1., 0., 0., 1., 0.,
        0., 1.,
    ] {
        bin.extend(v.to_le_bytes());
    }
    for i in [0u16, 1, 2] {
        bin.extend(i.to_le_bytes());
    }
    let unpadded = bin.len();
    while !bin.len().is_multiple_of(4) {
        bin.push(0);
    }
    let mut doc = serde_json::json!({"asset":{"version":"2.0","generator":"rerun-xr synthetic pose regression"},"buffers":[{"byteLength":unpadded}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36,"target":34962},{"buffer":0,"byteOffset":36,"byteLength":36,"target":34962},{"buffer":0,"byteOffset":72,"byteLength":24,"target":34962},{"buffer":0,"byteOffset":96,"byteLength":6,"target":34963}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"},{"bufferView":3,"componentType":5123,"count":3,"type":"SCALAR"}],"images":[{"uri":format!("data:image/png;base64,{}",base64::engine::general_purpose::STANDARD.encode(png))}],"textures":[{"source":0}],"materials":[{"pbrMetallicRoughness":{"baseColorFactor":[1,1,1,0.8],"baseColorTexture":{"index":0}},"doubleSided":true}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2},"indices":3,"material":0}]}],"nodes":[{"mesh":0,"translation":[-2,0,0],"scale":[0.5,0.5,0.5]},{"mesh":0,"matrix":[-0.5,0,0,0,0.15,0.5,0,0,0,0,0.5,0,0,0,0,1]},{"mesh":0,"matrix":[0.5,0,0,0,0,0.5,0,0,0,0,0,0,2,0,0,1]}],"scenes":[{"nodes":[0,1,2]}],"scene":0});
    let mut json = serde_json::to_vec(&doc)?;
    while !json.len().is_multiple_of(4) {
        json.push(b' ');
    }
    let total = 12 + 8 + json.len() + 8 + bin.len();
    let mut glb = b"glTF".to_vec();
    glb.extend(2u32.to_le_bytes());
    glb.extend((total as u32).to_le_bytes());
    glb.extend((json.len() as u32).to_le_bytes());
    glb.extend(b"JSON");
    glb.extend(json);
    glb.extend((bin.len() as u32).to_le_bytes());
    glb.extend(b"BIN\0");
    glb.extend(&bin);
    doc["buffers"][0]["uri"] = serde_json::json!(format!(
        "data:application/octet-stream;base64,{}",
        base64::engine::general_purpose::STANDARD.encode(bin)
    ));
    Ok((glb, serde_json::to_vec(&doc)?))
}
fn source_poses() -> a::InstancePoses3D {
    a::InstancePoses3D::new()
        .with_translations([[0., 0., 0.], [3., 0., 0.]])
        .with_mat3x3([
            [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]],
            [[0., 0., 1.], [0.25, 1., 0.], [1., 0., 0.]],
        ])
}
fn geometry(
    rec: &re_sdk::RecordingStream,
    root: &Path,
    glb: &[u8],
    gltf: &[u8],
    obj: &[u8],
    stl: &[u8],
) -> Result<()> {
    rec.log(
        "world/mixed",
        &a::Points3D::new([[0., 0., 0.], [0.5, 0., 0.], [0., 0.5, 0.]])
            .with_colors([0xff0000ff_u32, 0x00ff00ff, 0x0000ffff])
            .with_radii([c::Radius::new_scene_units(0.08)])
            .with_labels(["shared cloud"])
            .with_class_ids([7])
            .with_keypoint_ids([10, 11, 12]),
    )?;
    rec.log(
        "world/mixed",
        &a::Mesh3D::new([[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]])
            .with_triangle_indices([[0, 1, 2]])
            .with_vertex_colors([0xffcc00ff_u32]),
    )?;
    rec.log(
        "world/mixed",
        &a::Boxes3D::from_half_sizes([[0.1; 3], [0.2; 3]])
            .with_centers([[0., 0., 0.], [0., 1., 0.], [0., 2., 0.]])
            .with_colors([0xff40ffff_u32, 0x40ffffff])
            .with_labels(["a", "b", "c"])
            .with_fill_mode(c::FillMode::Solid),
    )?;
    rec.log(
        "world/lines",
        &a::LineStrips3D::new([[[0., 0., 0.], [0., 1., 0.]]])
            .with_radii([c::Radius::new_scene_units(0.03)])
            .with_colors([0xff80ffff_u32])
            .with_labels(["first pose only"]),
    )?;
    rec.log(
        "world/arrows",
        &a::Arrows3D::from_vectors([[0., 1., 0.]])
            .with_radii([c::Radius::new_scene_units(0.03)])
            .with_colors([0xffffffff_u32]),
    )?;
    rec.log(
        "world/capsules",
        &a::Capsules3D::from_lengths_and_radii([1., 2.], [0.25])
            .with_translations([[0., 0., 0.], [0., 1., 0.], [0., 2., 0.]])
            .with_colors([0xff8080ff_u32, 0x80ff80ff])
            .with_labels(["capsule"])
            .with_fill_mode(c::FillMode::Solid),
    )?;
    for (path, bytes, media) in [
        (PATHS[4], glb, "model/gltf-binary"),
        (PATHS[5], gltf, "model/gltf+json"),
        (PATHS[6], obj, "model/obj"),
        (PATHS[7], stl, "model/stl"),
    ] {
        rec.log(
            path,
            &a::Asset3D::from_file_contents(bytes.to_vec(), Some(media)),
        )?;
        if media == "model/obj" {
            rec.log(path,&re_sdk_types::AnyValues::default().with_component::<c::Text>(crate::ros::SOURCE_COMPONENT,[serde_json::json!({"source":"synthetic-sdk-fixture","mesh_resolved":root.join("paint.obj").to_string_lossy()}).to_string()]))?;
        }
    }
    for path in PATHS {
        rec.log(path, &source_poses())?;
    }
    Ok(())
}
/// Caller chooses the external SSD fixture directory. Companion files are
/// generated regression inputs; no recorded dataset is altered.
pub fn fixture(resource_root: &Path) -> Result<Vec<re_log_msg::LogMsg>> {
    std::fs::create_dir_all(resource_root)?;
    let mut image = image::RgbaImage::new(2, 2);
    for (x, y, p) in image.enumerate_pixels_mut() {
        *p = image::Rgba(if (x + y) % 2 == 0 {
            [255, 0, 0, 255]
        } else {
            [0, 0, 255, 128]
        });
    }
    let mut encoded = Cursor::new(Vec::new());
    image::DynamicImage::ImageRgba8(image).write_to(&mut encoded, image::ImageFormat::Png)?;
    let png = encoded.into_inner();
    let (glb, gltf) = asset_documents(&png)?;
    let obj=b"mtllib paint.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nvn 0 0 1\nusemtl paint\nf 1/1/1 2/2/1 3/3/1\n";
    let stl=b"solid pose\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid pose\n";
    std::fs::write(resource_root.join("paint.png"), &png)?;
    std::fs::write(
        resource_root.join("paint.mtl"),
        b"newmtl paint\nKd 1 1 1\nd 0.8\nmap_Kd paint.png\n",
    )?;
    std::fs::write(resource_root.join("paint.obj"), obj)?;
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("synthetic_full_pose_geometry_fixture").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "world",
        &a::AnnotationContext::new([e::ClassDescriptionMapElem {
            class_id: e::ClassId(7),
            class_description: e::ClassDescription {
                info: e::AnnotationInfo {
                    id: 7,
                    label: Some("body".into()),
                    color: Some(e::Rgba32(0xff00ffff)),
                },
                keypoint_annotations: vec![],
                keypoint_connections: vec![e::KeypointPair {
                    keypoint0: e::KeypointId(10),
                    keypoint1: e::KeypointId(11),
                }],
            },
        }]),
    )?;
    for (i, path) in PATHS[4..].iter().enumerate() {
        rec.log_static(
            *path,
            &a::Transform3D::from_translation([0., i as f32 * 2.5, 2.]),
        )?;
    }
    for frame in [0, 5, 8, 10, 12, 20, 30] {
        rec.set_time_sequence("frame", frame);
        rec.set_timestamp_nanos_since_epoch("recording", BASE + frame * STEP);
        match frame {
            0 | 30 => {
                rec.log(
                    "world",
                    &a::Transform3D::from_translation_mat3x3(
                        [10., 0., 0.],
                        [[0., 1., 0.], [-1., 0., 0.], [0., 0., 1.]],
                    ),
                )?;
                geometry(&rec, resource_root, &glb, &gltf, obj, stl)?;
            }
            5 => rec.log(
                "world",
                &a::Transform3D::from_translation_mat3x3(
                    [20., 0., 0.],
                    [[1., 0., 0.], [0.5, 1., 0.], [0., 0., 1.]],
                ),
            )?,
            8 => rec.log(
                "world",
                // Pinned tree transforms reject singular TransformMat3x3, while
                // Scale3D permits a single zero axis. This expresses the same
                // singular affine through the upstream-supported source encoding.
                &a::Transform3D::from_translation([10., 0., 0.]).with_scale([0., 1., 1.]),
            )?,
            10 => {
                for path in PATHS {
                    rec.log(
                        path,
                        &a::InstancePoses3D::new()
                            .with_quaternions([e::Quaternion::from_xyzw([0., 0., 0., 1.])]),
                    )?;
                }
            }
            12 => {
                for path in PATHS {
                    rec.log(path, &a::InstancePoses3D::clear_fields())?;
                }
            }
            20 => {
                for path in PATHS {
                    rec.log(path, &a::Clear::recursive())?;
                }
            }
            _ => unreachable!(),
        }
    }
    rec.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exported_fixture_uses_upstream_valid_singular_scale_and_retains_current_world() -> Result<()>
    {
        let temp = tempfile::tempdir()?;
        let messages = fixture(temp.path())?;
        let mut hub = crate::StoreHub::default();
        for msg in &messages {
            hub.ingest(msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let expected = [0., 0., 0., 0., 1., 0., 0., 0., 1., 10., 0., 0.];
        for frame in [8, 10, 12, 8] {
            let (_, points) =
                hub.points_at_with_frame(&id, "recording", BASE + frame * STEP, 10, true)?;
            let cloud = points.iter().find(|p| p.path == "/world/mixed").unwrap();
            assert_eq!(cloud.root_from_geometry, Some(expected));
        }
        Ok(())
    }
}
