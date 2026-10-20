use super::*;
pub(super) fn glb() -> Vec<u8> {
    // Independent manually packed glTF triangle: source XY, CCW, one mirrored node.
    let mut bin = Vec::new();
    for value in [0_f32, 0., 0., 1., 0., 0., 0., 1., 0.] {
        bin.extend(value.to_le_bytes());
    }
    for value in [0_u16, 1, 2] {
        bin.extend(value.to_le_bytes());
    }
    while !bin.len().is_multiple_of(4) {
        bin.push(0);
    }
    let doc = serde_json::json!({"asset":{"version":"2.0"},"buffers":[{"byteLength":42}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36,"target":34962},{"buffer":0,"byteOffset":36,"byteLength":6,"target":34963}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}],"materials":[{"pbrMetallicRoughness":{"baseColorFactor":[0.5,1.0,0.0,0.25]}}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],"nodes":[{"mesh":0,"translation":[2,3,4],"scale":[-2,3,1]}],"scenes":[{"nodes":[0]}],"scene":0});
    let mut json = serde_json::to_vec(&doc).unwrap();
    while !json.len().is_multiple_of(4) {
        json.push(b' ');
    }
    let len = 12 + 8 + json.len() + 8 + bin.len();
    let mut out = b"glTF".to_vec();
    out.extend(2u32.to_le_bytes());
    out.extend((len as u32).to_le_bytes());
    out.extend((json.len() as u32).to_le_bytes());
    out.extend(b"JSON");
    out.extend(json);
    out.extend((bin.len() as u32).to_le_bytes());
    out.extend(b"BIN\0");
    out.extend(bin);
    out
}
#[test]
fn glb_preserves_material_and_node_pose_and_mirror() {
    let asset = load(
        &glb(),
        Some("model/gltf-binary"),
        None,
        &AssetLimits::default(),
    )
    .unwrap();
    assert_eq!(asset.meshes.len(), 1);
    assert_eq!(asset.instances.len(), 1);
    assert_eq!(asset.meshes[0].albedo_factor, [188, 255, 0, 64]);
    let meshes = asset.baked(&identity(), 3, 1, 1024).unwrap();
    assert_eq!(
        meshes[0].positions,
        [[2., 3., 4.], [0., 3., 4.], [2., 6., 4.]]
    );
    assert_eq!(meshes[0].indices, [1, 0, 2]);
    assert!(asset.baked(&identity(), 2, 1, 1024).is_err());
    assert!(asset.baked(&identity(), 3, 1, 1).is_err());
}
#[test]
fn obj_material_local_texture_and_uv_are_preserved() {
    let dir = tempfile::tempdir().unwrap();
    let mut png = std::io::Cursor::new(Vec::new());
    image::DynamicImage::ImageRgba8(image::RgbaImage::from_pixel(
        1,
        1,
        image::Rgba([13, 57, 91, 201]),
    ))
    .write_to(&mut png, image::ImageFormat::Png)
    .unwrap();
    std::fs::write(dir.path().join("pixel.png"), png.into_inner()).unwrap();
    std::fs::write(
        dir.path().join("paint.mtl"),
        b"newmtl paint\nKd 0.5 1 0\nd 0.5\nmap_Kd pixel.png\n",
    )
    .unwrap();
    let bytes=b"mtllib paint.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nvn 0 0 1\nusemtl paint\nf 1/1/1 2/2/1 3/3/1\n";
    let asset = load(
        bytes,
        Some("model/obj"),
        Some(dir.path()),
        &AssetLimits::default(),
    )
    .unwrap();
    let mesh = &asset.meshes[0];
    assert_eq!(mesh.albedo_factor, [188, 255, 0, 128]);
    assert_eq!(mesh.texcoords, [[0., 1.], [1., 1.], [0., 0.]]);
    assert_eq!(mesh.normals, [[0., 0., 1.]; 3]);
    assert_eq!(mesh.texture.as_ref().unwrap().body, [13, 57, 91, 201]);
}
#[test]
fn stl_streams_normals_and_rejects_declared_overflow() {
    let mut bytes = vec![0; 80];
    bytes.extend(1u32.to_le_bytes());
    for value in [0_f32, 0., 1., 0., 0., 0., 1., 0., 0., 0., 1., 0.] {
        bytes.extend(value.to_le_bytes());
    }
    bytes.extend(0u16.to_le_bytes());
    let model = load(&bytes, Some("model/stl"), None, &AssetLimits::default()).unwrap();
    assert_eq!(model.meshes[0].indices, [0, 1, 2]);
    assert_eq!(model.meshes[0].normals, [[0., 0., 1.]; 3]);
    let limits = AssetLimits {
        vertices: 2,
        ..Default::default()
    };
    assert!(load(&bytes, Some("model/stl"), None, &limits).is_err());
}
#[test]
fn allocations_and_network_resources_are_admitted_before_parsing() {
    let limits = AssetLimits {
        vertices: 2,
        ..Default::default()
    };
    assert!(load(&glb(), Some("model/gltf-binary"), None, &limits).is_err());
    let obj = b"v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
    assert!(load(obj, Some("model/obj"), None, &limits).is_err());
    let defaults = AssetLimits::default();
    let mut budget = Budget::new(&defaults, 1).unwrap();
    assert!(resource(None, "https://example.com/texture.png", &mut budget).is_err());
    assert!(resource(None, "file://remote/texture.png", &mut budget).is_err());
}
#[test]
fn inverse_transpose_normals_and_singular_fallback_are_finite() {
    let m = [2., 0., 0., 0., 1., 0., 0., 0., 0.5, 0., 0., 0.];
    let n = normal(&m, [1., 1., 0.]);
    assert!((n[0] - 0.4472136).abs() < 1e-6);
    assert!((n[1] - 0.8944272).abs() < 1e-6);
    assert_eq!(normal(&[0.; 12], [1., 0., 0.]), [0.; 3]);
}
