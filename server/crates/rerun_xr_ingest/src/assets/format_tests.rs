use super::*;
const BOX: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/box.dae"
));
const GROUPS: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/multi_triangle_groups.dae"
));
const PLY: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/upstream_colors_faces.ply"
));

#[test]
fn original_pinned_dae_box_and_all_material_groups_keep_local_geometry_and_nodes() -> Result<()> {
    let model = load(
        BOX,
        Some("model/vnd.collada+xml"),
        None,
        &AssetLimits::default(),
    )?;
    assert_eq!((model.meshes.len(), model.instances.len()), (1, 1));
    let mesh = &model.meshes[0];
    assert_eq!((mesh.positions.len(), mesh.indices.len()), (36, 36));
    assert_eq!(mesh.albedo_factor, [231, 0, 0, 255]);
    assert_eq!(mesh.positions[0], [-0.25, -0.25, 0.25]);
    assert_eq!(mesh.normals.len(), 36);
    assert_eq!(mesh.texcoords.len(), 36);
    let placed = point(&model.instances[0].asset_from_mesh, [0., 0., 0.]);
    assert!((placed[2] - 2.).abs() < 2e-6 && placed[0].abs() < 2e-6 && placed[1].abs() < 2e-6);
    let model = load(GROUPS, None, None, &AssetLimits::default())?;
    assert_eq!((model.meshes.len(), model.instances.len()), (2, 2));
    assert_eq!(
        model
            .meshes
            .iter()
            .map(|m| m.indices.len() / 3)
            .collect::<Vec<_>>(),
        [4, 8]
    );
    assert_eq!(model.meshes[0].albedo_factor, [231, 0, 0, 255]);
    assert_eq!(model.meshes[1].albedo_factor, [0, 0, 231, 255]);
    assert!(
        model
            .instances
            .iter()
            .all(|i| i.asset_from_mesh == identity())
    );
    Ok(())
}

#[test]
fn pinned_ply_normals_vertex_colors_face_alias_and_polygon_fans_are_preserved() -> Result<()> {
    let model = load(
        PLY,
        Some("application/x-ply"),
        None,
        &AssetLimits::default(),
    )?;
    let mesh = &model.meshes[0];
    assert_eq!(
        mesh.positions,
        [[0., 0., 0.], [1., 0., 0.], [1., 1., 0.], [0., 1., 0.]]
    );
    assert_eq!(mesh.normals, [[0., 0., 1.]; 4]);
    assert_eq!(
        mesh.colours,
        [
            [255, 0, 0, 255],
            [0, 255, 0, 255],
            [0, 0, 255, 255],
            [255, 255, 0, 255]
        ]
    );
    assert_eq!(mesh.indices, [0, 1, 2, 0, 2, 3, 0, 3, 1]);
    assert!(
        model
            .warnings
            .iter()
            .any(|v| v.contains("temperature") && v.contains("material_index"))
    );
    let alias = std::str::from_utf8(PLY)?.replace("vertex_indices", "vertex_index");
    let alternate = load(alias.as_bytes(), None, None, &AssetLimits::default())?;
    assert_eq!(alternate.meshes, model.meshes);
    Ok(())
}

fn binary(little: bool) -> Vec<u8> {
    let mut bytes=format!("ply\nformat {} 1.0\nelement vertex 3\nproperty double x\nproperty double y\nproperty float red\nproperty float green\nproperty float blue\nelement face 1\nproperty list uchar uint vertex_indices\nend_header\n",if little{"binary_little_endian"}else{"binary_big_endian"}).into_bytes();
    for (x, y, color) in [
        (0_f64, 0_f64, [1_f32, 0., 0.]),
        (1., 0., [0., 1., 0.]),
        (0., 1., [0., 0., 1.]),
    ] {
        for v in [x, y] {
            bytes.extend(if little {
                v.to_le_bytes()
            } else {
                v.to_be_bytes()
            });
        }
        for v in color {
            bytes.extend(if little {
                v.to_le_bytes()
            } else {
                v.to_be_bytes()
            });
        }
    }
    bytes.push(3);
    for v in [0_u32, 1, 2] {
        bytes.extend(if little {
            v.to_le_bytes()
        } else {
            v.to_be_bytes()
        });
    }
    bytes
}
#[test]
fn independent_le_be_ply_scalar_bytes_missing_z_and_float_color_semantics() -> Result<()> {
    for little in [false, true] {
        let model = load(
            &binary(little),
            Some("application/x-ply"),
            None,
            &AssetLimits::default(),
        )?;
        assert_eq!(
            model.meshes[0].positions,
            [[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]]
        );
        assert_eq!(
            model.meshes[0].colours,
            [[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255]]
        );
        assert_eq!(model.meshes[0].indices, [0, 1, 2]);
    }
    Ok(())
}

#[test]
fn malicious_counts_lists_xml_depth_and_indices_fail_before_unbounded_allocation() {
    let limits = AssetLimits {
        vertices: 3,
        ..AssetLimits::default()
    };
    assert!(
        load(PLY, None, None, &limits)
            .unwrap_err()
            .to_string()
            .contains("before allocation")
    );
    let text = std::str::from_utf8(PLY).unwrap();
    for invalid in [
        text.replace("3 0 1 2 7", "4294967295 0 1 2 7"),
        text.replace("3 0 1 2 7", "3 0 1 99 7"),
        text.replace("3 0 1 2 7", "3 0 -1 2 7"),
    ] {
        assert!(load(invalid.as_bytes(), None, None, &AssetLimits::default()).is_err());
    }
    let xml = std::str::from_utf8(GROUPS).unwrap();
    let oversized = xml.replace("count=\"4\" material", "count=\"999999999\" material");
    assert!(load(oversized.as_bytes(), None, None, &AssetLimits::default()).is_err());
    assert!(
        load(
            b"<!DOCTYPE COLLADA [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><COLLADA/>",
            Some("model/vnd.collada+xml"),
            None,
            &AssetLimits::default()
        )
        .is_err()
    );
    let nested = format!("{}{}", "<node>".repeat(129), "</node>".repeat(129));
    assert!(
        load(
            nested.as_bytes(),
            Some("model/vnd.collada+xml"),
            None,
            &AssetLimits::default()
        )
        .unwrap_err()
        .to_string()
        .contains("nesting")
    );
}

#[test]
fn dae_nonfatal_subset_warnings_and_repeated_nodes_keep_shared_meshes() -> Result<()> {
    let xml = std::str::from_utf8(GROUPS)?;
    let node = "<node id=\"Second\"><matrix>-1 .25 0 2 0 1 0 0 0 0 1 0 0 0 0 1</matrix><instance_geometry url=\"#MultiGroupBox\"/></node>";
    let repeated = xml.replace("</visual_scene>", &format!("{node}</visual_scene>"));
    let model = load(repeated.as_bytes(), None, None, &AssetLimits::default())?;
    assert_eq!((model.meshes.len(), model.instances.len()), (2, 4));
    assert_eq!(
        model.instances[2].asset_from_mesh,
        [-1., 0., 0., 0.25, 1., 0., 0., 0., 1., 2., 0., 0.]
    );
    assert_eq!(model.instances[2].mesh_index, model.instances[0].mesh_index);
    let unsupported=xml.replace("</library_geometries>","</library_geometries><library_images><image id=\"local_image\"><init_from>https://untrusted.invalid/ignored.png</init_from></image></library_images>");
    let model = load(unsupported.as_bytes(), None, None, &AssetLimits::default())?;
    assert!(!model.meshes.is_empty());
    assert!(model.warnings.iter().any(|w| w.contains("texture")));
    Ok(())
}
