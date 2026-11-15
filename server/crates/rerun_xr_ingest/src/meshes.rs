use anyhow::{Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::encodings::{ChannelDatatype, ColorModel};
use re_sdk_types::{archetypes::Mesh3D as M, components as c};
use rerun_xr_protocol::{
    images::{FORMAT_RGBA8, ImageTile},
    meshes::MeshTile,
};

pub(crate) fn extract(
    db: &EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
    matrix: &[f64; 12],
) -> Result<Option<MeshTile>> {
    let positions = M::descriptor_vertex_positions().component;
    let indices = M::descriptor_triangle_indices().component;
    let colours = M::descriptor_vertex_colors().component;
    let factor = M::descriptor_albedo_factor().component;
    let faces = M::descriptor_face_rendering().component;
    let classes = M::descriptor_class_ids().component;
    let uv = M::descriptor_vertex_texcoords().component;
    let normals = M::descriptor_vertex_normals().component;
    let texture_buffer = M::descriptor_albedo_texture_buffer().component;
    let texture_format = M::descriptor_albedo_texture_format().component;
    let latest = db.latest_at(
        query,
        path,
        [
            positions,
            indices,
            colours,
            factor,
            faces,
            uv,
            normals,
            texture_buffer,
            texture_format,
            classes,
        ],
    );
    let Some(values) = latest
        .component_batch::<c::Position3D>(positions)
        .filter(|v| !v.is_empty())
    else {
        return Ok(None);
    };
    let class_values = latest
        .component_batch::<c::ClassId>(classes)
        .unwrap_or_default();
    ensure!(
        class_values.is_empty() || class_values.len() == 1 || class_values.len() == values.len(),
        "Mesh class cardinality mismatch"
    );
    let context = crate::annotations::inherited(db, query, path);
    let texcoords = latest
        .component_batch::<c::Texcoord2D>(uv)
        .unwrap_or_default();
    ensure!(
        texcoords.is_empty() || texcoords.len() == values.len(),
        "Mesh UV cardinality mismatch"
    );
    let normals = latest
        .component_batch::<c::Vector3D>(normals)
        .unwrap_or_default();
    ensure!(
        normals.is_empty() || normals.len() == 1 || normals.len() == values.len(),
        "Mesh normal cardinality mismatch"
    );
    ensure!(
        normals
            .iter()
            .all(|normal| normal.0.0.iter().all(|v| v.is_finite())),
        "Nonfinite source mesh normal"
    );
    let face_values = latest
        .component_batch::<c::MeshFaceRendering>(faces)
        .unwrap_or_default();
    ensure!(
        face_values.len() <= 1,
        "Mesh face rendering must be uniform"
    );
    let face_mode = face_values.first().copied().unwrap_or_default() as u8;
    let formats = latest
        .component_batch::<c::ImageFormat>(texture_format)
        .unwrap_or_default();
    let buffers = latest
        .component_batch::<c::ImageBuffer>(texture_buffer)
        .unwrap_or_default();
    ensure!(
        formats.len() <= 1 && buffers.len() <= 1 && formats.is_empty() == buffers.is_empty(),
        "Mesh texture requires one buffer and format"
    );
    let texture = if let (Some(format), Some(buffer)) = (formats.first(), buffers.first()) {
        ensure!(!texcoords.is_empty(), "Mesh texture requires vertex UVs");
        ensure!(
            format.0.pixel_format.is_none() && format.datatype() == ChannelDatatype::U8,
            "Unsupported mesh texture pixel format"
        );
        let channels = match format.color_model() {
            ColorModel::L => 1,
            ColorModel::RGB => 3,
            ColorModel::RGBA => 4,
            _ => anyhow::bail!("Unsupported mesh texture color model"),
        };
        let (w, h) = (format.0.width as usize, format.0.height as usize);
        ensure!(
            w > 0
                && h > 0
                && w <= 4096
                && h <= 4096
                && w * h <= rerun_xr_protocol::images::MAX_TEXTURE_PIXELS
                && buffer.0.len() == w * h * channels,
            "Invalid mesh texture dimensions or buffer"
        );
        let mut body = Vec::with_capacity(w * h * 4);
        for pixel in buffer.0.chunks_exact(channels) {
            body.extend(match channels {
                1 => [pixel[0], pixel[0], pixel[0], 255],
                3 => [pixel[0], pixel[1], pixel[2], 255],
                _ => [pixel[0], pixel[1], pixel[2], pixel[3]],
            });
        }
        Some(ImageTile {
            width: w as u16,
            height: h as u16,
            format: FORMAT_RGBA8,
            body,
        })
    } else {
        None
    };
    let indices = match latest
        .component_batch::<c::TriangleIndices>(indices)
        .filter(|v| !v.is_empty())
    {
        Some(values) => values.iter().flat_map(|v| v.0.0).collect(),
        None => {
            ensure!(
                values.len().is_multiple_of(3),
                "Non-indexed mesh must contain complete triangles"
            );
            (0..values.len() as u32).collect()
        }
    };
    let colours = latest
        .component_batch::<c::Color>(colours)
        .unwrap_or_default();
    let factors = latest
        .component_batch::<c::AlbedoFactor>(factor)
        .unwrap_or_default();
    ensure!(
        colours.is_empty() || colours.len() == 1 || colours.len() == values.len(),
        "Mesh colour cardinality mismatch"
    );
    ensure!(factors.len() <= 1, "Mesh albedo factor must be uniform");
    let factor = factors
        .first()
        .map(|v| v.0.0.to_be_bytes())
        .unwrap_or([255; 4]);
    let tile = MeshTile {
        texcoords: texcoords.iter().map(|v| v.0.0).collect(),
        normals: if normals.is_empty() {
            Vec::new()
        } else {
            (0..values.len())
                .map(|i| transform_normal(matrix, normals.get(i).unwrap_or(&normals[0]).0.0))
                .collect()
        },
        texture,
        face_mode,
        albedo_factor: [255; 4],
        positions: values
            .iter()
            .map(|p| crate::robotics::transform(matrix, p.0.0))
            .collect(),
        colours: (0..values.len())
            .map(|i| {
                let color = colours
                    .get(i)
                    .or_else(|| colours.first())
                    .map(|v| v.0.0.to_be_bytes())
                    .or_else(|| {
                        class_values
                            .get(i)
                            .or_else(|| class_values.first())
                            .and_then(|class| {
                                crate::annotations::info(context.as_ref(), class.0.0, None)
                            })
                            .and_then(|info| info.color)
                            .map(|v| v.0.to_be_bytes())
                    })
                    .unwrap_or([255; 4]);
                std::array::from_fn(|a| {
                    if a == 3 {
                        ((color[a] as u32 * factor[a] as u32 + 127) / 255) as u8
                    } else {
                        multiply_srgb(color[a], factor[a])
                    }
                })
            })
            .collect(),
        indices,
    };
    tile.encode_minor1(u64::from(tile.texture.is_some()))?;
    Ok(Some(tile))
}
// Inverse transpose preserves normals under nonuniform scale/shear.
fn transform_normal(m: &[f64; 12], n: [f32; 3]) -> [f32; 3] {
    let a = [[m[0], m[3], m[6]], [m[1], m[4], m[7]], [m[2], m[5], m[8]]];
    let c = |r: usize| {
        let u = a[(r + 1) % 3];
        let v = a[(r + 2) % 3];
        [
            u[1] * v[2] - u[2] * v[1],
            u[2] * v[0] - u[0] * v[2],
            u[0] * v[1] - u[1] * v[0],
        ]
    };
    let det = a[0].iter().zip(c(0)).map(|(x, y)| x * y).sum::<f64>();
    // Normalize the cofactor product before applying determinant orientation.
    // Dividing by det is unnecessary for a unit normal and yields NaN at a
    // singular pose. Rank-two transforms still have a useful surface normal;
    // fully collapsed normals and source zero vectors remain finite zero.
    let p: [f64; 3] = std::array::from_fn(|i| {
        c(i).iter()
            .zip(n)
            .map(|(x, y)| x * f64::from(y))
            .sum::<f64>()
    });
    let magnitude = p.iter().map(|v| v.abs()).fold(0.0, f64::max);
    if magnitude == 0.0 || !magnitude.is_finite() || !p.iter().all(|v| v.is_finite()) {
        return [0.0; 3];
    }
    let scaled = p.map(|v| v / magnitude);
    let length = scaled.iter().map(|v| v * v).sum::<f64>().sqrt();
    let orientation = if det < 0.0 { -1.0 } else { 1.0 };
    scaled.map(|v| (v / length * orientation) as f32)
}
fn multiply_srgb(a: u8, b: u8) -> u8 {
    let linear = |v: u8| {
        let v = v as f32 / 255.;
        if v <= 0.04045 {
            v / 12.92
        } else {
            ((v + 0.055) / 1.055).powf(2.4)
        }
    };
    let product = linear(a) * linear(b);
    let encoded = if product <= 0.0031308 {
        product * 12.92
    } else {
        1.055 * product.powf(1. / 2.4) - 0.055
    };
    (encoded * 255.).round() as u8
}

pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_mesh_fixture").memory()?;
    recording.log_static(
        "world",
        &re_sdk_types::archetypes::Transform3D::from_translation([10., 20., 30.]),
    )?;
    for frame in [0, 10, 20] {
        recording.set_time_sequence("frame", frame);
        for (i, name) in ["a", "b", "c"].iter().enumerate() {
            recording.log(
                format!("world/{name}"),
                &re_sdk_types::archetypes::Points3D::new(
                    (0..(i + 1) * (frame as usize / 10 + 1)).map(|p| [p as f32, i as f32, 0.]),
                ),
            )?;
        }
        recording.log(
            "world/costmap",
            &M::new([
                [0., 0., 0.],
                [4., 0., 0.],
                [4., 0., 4. + frame as f32 / 20.],
                [0., 0., 4.],
            ])
            .with_triangle_indices([[0, 1, 2], [0, 2, 3]])
            .with_vertex_colors([0x00ff00ff_u32, 0xffff00ff, 0xff0000ff, 0x00ffffff]),
        )?;
        recording.log(
            "world/nonindexed",
            &M::new([[0., 1., 0.], [1., 1., 0.], [0., 1., 1.]]).with_albedo_factor(0x40a0ffff_u32),
        )?;
        if frame == 0 {
            recording.set_time_sequence("frame", 5);
            recording.log("world/costmap", &re_sdk_types::archetypes::Clear::flat())?;
        }
    }
    recording.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::StoreHub;
    #[test]
    fn zero_and_singular_mesh_normals_stay_finite() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("mesh_normal_robustness").memory()?;
        rec.set_time_sequence("frame", 0);
        let triangle = [[0., 0., 1.], [1., 0., 1.], [0., 1., 1.]];
        rec.log(
            "zero",
            &M::new(triangle).with_vertex_normals([[0., 0., 0.]; 3]),
        )?;
        rec.log(
            "flat",
            &re_sdk_types::archetypes::Transform3D::from_mat3x3([
                2., 0., 0., 0., 3., 0., 0., 0., 0.,
            ]),
        )?;
        rec.log(
            "flat/surface",
            &M::new(triangle).with_vertex_normals([[0., 0., 1.]; 3]),
        )?;
        rec.log(
            "flat/collapsed_normal",
            &M::new(triangle).with_vertex_normals([[1., 0., 0.]; 3]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .0
            .to_string();
        let entities = hub.auxiliary_at(&store, "frame", 0, &Default::default())?;
        for (path, expected) in [
            ("/zero", [0.; 3]),
            ("/flat/surface", [0., 0., 1.]),
            ("/flat/collapsed_normal", [0.; 3]),
        ] {
            let entity = entities.iter().find(|e| e.path == path).unwrap();
            if let Some(mesh) = entity.mesh.as_ref() {
                if path == "/zero" {
                    assert_eq!(mesh.normals, [expected; 3]);
                }
                assert!(mesh.normals.iter().flatten().all(|v| v.is_finite()));
                mesh.encode_minor1(0)?;
            } else {
                ensure!(
                    entity.reason.is_some(),
                    "Singular transform must produce a diagnostic if unresolved"
                );
            }
        }
        // Exercise the extraction path with an explicit rank-two affine too;
        // the upstream forest may reject a singular edge before mesh extraction.
        let recording = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .1;
        let timeline = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == "frame")
            .unwrap();
        let query = LatestAtQuery::new(timeline, 0);
        let singular = [2., 0., 0., 0., 3., 0., 0., 0., 0., 0., 0., 0.];
        for (path, normal) in [
            ("flat/surface", [0., 0., 1.]),
            ("flat/collapsed_normal", [0.; 3]),
        ] {
            let mesh = extract(&recording.db, &query, &EntityPath::from(path), &singular)?.unwrap();
            assert_eq!(mesh.normals, [normal; 3]);
            mesh.encode_minor1(0)?;
        }
        // Reflection sign must still match inverse transpose for invertible poses.
        assert_eq!(
            transform_normal(
                &[-2., 0., 0., 0., 3., 0., 0., 0., 1., 0., 0., 0.],
                [1., 0., 0.]
            ),
            [-1., 0., 0.]
        );
        Ok(())
    }
    #[test]
    #[ignore = "requires the authentic external-SSD Go2 recording"]
    fn authentic_go2_costmap_source_geometry_and_texture() -> Result<()> {
        let path = std::env::var("RERUN_XR_GO2_RECORDING").unwrap_or_else(|_| {
            "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd".into()
        });
        let mut hub = crate::open_rrd(std::path::Path::new(&path))?;
        let entry = hub.catalog().into_iter().find(|e| e.recording).unwrap();
        eprintln!("Go2 timelines {:?}", entry.timelines);
        for timeline in &entry.timelines {
            let aux = hub.auxiliary_at(&entry.store_id, timeline, i64::MAX, &Default::default())?;
            if let Some(entity) = aux.iter().find(|e| e.path == "/world/global_costmap") {
                let mesh = entity.mesh.as_ref().ok_or_else(|| {
                    anyhow::anyhow!("Costmap extraction failed: {:?}", entity.reason)
                })?;
                let texture = mesh.texture.as_ref().expect("recorded source texture");
                eprintln!(
                    "Go2 costmap timeline={timeline} vertices={:?} UV={:?} texture={}x{} bytes={} face={} corners={:?}",
                    mesh.positions,
                    mesh.texcoords,
                    texture.width,
                    texture.height,
                    texture.body.len(),
                    mesh.face_mode,
                    [&texture.body[..4], &texture.body[texture.body.len() - 4..]]
                );
                assert_eq!(mesh.indices.len(), 6);
                assert_eq!(mesh.texcoords.len(), 4);
                assert_eq!(
                    texture.body.len(),
                    texture.width as usize * texture.height as usize * 4
                );
                assert_eq!((texture.width, texture.height), (265, 184));
                assert_eq!(mesh.texcoords, [[0., 1.], [1., 1.], [1., 0.], [0., 0.]]);
                assert!((mesh.positions[0][0] + 3.475).abs() < 1e-5);
                assert_eq!(&texture.body[..4], &[0, 0, 0, 255]);
                assert!(
                    texture.body.chunks_exact(4).all(|p| p[3] == 255),
                    "recorded source is opaque RGB, unlike synthetic alpha regression"
                );
                let encoded = mesh.encode_minor1(42)?;
                let (decoded, id) = MeshTile::decode_minor1(&encoded)?;
                assert_eq!(id, 42);
                assert_eq!(decoded.positions, mesh.positions);
                assert_eq!(decoded.texcoords, mesh.texcoords);
                return Ok(());
            }
        }
        anyhow::bail!("No costmap found on any recorded timeline")
    }
    #[test]
    fn textured_updates_clears_reverse_and_normals() -> Result<()> {
        let (recording, storage) = re_sdk::RecordingStreamBuilder::new("textured_mesh").memory()?;
        recording.set_time_sequence("frame", 0);
        let pixels = vec![
            255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0, 255, 255, 0, 255,
        ];
        recording.log(
            "mesh",
            &M::new([[0., 0., 0.], [2., 0., 0.], [2., 2., 0.], [0., 2., 0.]])
                .with_triangle_indices([[0, 1, 2], [0, 2, 3]])
                .with_vertex_texcoords([[0., 0.], [1., 0.], [1., 1.], [0., 1.]])
                .with_vertex_normals([[0., 0., 1.]])
                .with_face_rendering(c::MeshFaceRendering::Front)
                .with_albedo_texture_format(c::ImageFormat::rgba8([2, 2]))
                .with_albedo_texture_buffer(pixels.clone()),
        )?;
        recording.set_time_sequence("frame", 5);
        recording.log("mesh", &re_sdk_types::archetypes::Clear::flat())?;
        recording.set_time_sequence("frame", 10);
        recording.log(
            "mesh",
            &M::new([[0., 0., 0.], [2., 0., 0.], [2., 2., 0.], [0., 2., 0.]])
                .with_triangle_indices([[0, 1, 2], [0, 2, 3]])
                .with_vertex_texcoords([[0., 0.], [1., 0.], [1., 1.], [0., 1.]])
                .with_albedo_texture_format(c::ImageFormat::rgba8([2, 2]))
                .with_albedo_texture_buffer(vec![17_u8; 16]),
        )?;
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id;
        for time in [0, 10, 5, 0] {
            let aux = hub.auxiliary_at(&id, "frame", time, &Default::default())?;
            if time == 5 {
                assert!(aux.is_empty());
                continue;
            }
            let mesh = aux[0].mesh.as_ref().unwrap();
            assert_eq!(
                mesh.texture.as_ref().unwrap().body,
                if time == 0 {
                    pixels.clone()
                } else {
                    vec![17; 16]
                }
            );
            assert_eq!(mesh.texcoords, [[0., 0.], [1., 0.], [1., 1.], [0., 1.]]);
            if time == 0 {
                assert_eq!(mesh.face_mode, 2);
                assert_eq!(mesh.normals, [[0., 0., 1.]; 4]);
            }
        }
        let normal = transform_normal(
            &[2., 0., 0., 0., 3., 0., 0., 0., 4., 0., 0., 0.],
            [1., 1., 0.],
        );
        assert!((normal[0] - 0.8320503).abs() < 1e-6 && (normal[1] - 0.5547002).abs() < 1e-6);
        Ok(())
    }
    #[test]
    fn indexed_and_nonindexed_meshes_follow_transforms_and_clears() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let aux = hub.auxiliary_at(&id, "frame", 0, &Default::default())?;
        let mesh = aux
            .iter()
            .find(|e| e.path == "/world/costmap")
            .unwrap()
            .mesh
            .as_ref()
            .unwrap();
        assert_eq!(mesh.positions[2], [14., 20., 34.]);
        assert_eq!(mesh.indices, [0, 1, 2, 0, 2, 3]);
        let mesh = aux
            .iter()
            .find(|e| e.path == "/world/nonindexed")
            .unwrap()
            .mesh
            .as_ref()
            .unwrap();
        assert_eq!(mesh.indices, [0, 1, 2]);
        assert_eq!(mesh.colours, [[64, 160, 255, 255]; 3]);
        let cleared = hub.auxiliary_at(&id, "frame", 5, &Default::default())?;
        assert!(!cleared.iter().any(|e| e.path == "/world/costmap"));
        let restored = hub.auxiliary_at(&id, "frame", 19, &Default::default())?;
        assert_eq!(
            restored
                .iter()
                .find(|e| e.path == "/world/costmap")
                .unwrap()
                .mesh
                .as_ref()
                .unwrap()
                .positions[2],
            [14., 20., 34.5]
        );
        assert_eq!(
            restored
                .iter()
                .find(|e| e.path == "/world/costmap")
                .unwrap()
                .sample_time,
            15
        );
        let endpoint = hub.auxiliary_at(&id, "frame", 20, &Default::default())?;
        let mesh = endpoint
            .iter()
            .find(|e| e.path == "/world/costmap")
            .unwrap();
        assert_eq!(mesh.sample_time, 20);
        assert_eq!(mesh.mesh.as_ref().unwrap().positions[2], [14., 20., 35.]);
        let last = hub.auxiliary_at(&id, "frame", 30, &Default::default())?;
        assert_eq!(
            last.iter()
                .find(|e| e.path == "/world/costmap")
                .unwrap()
                .mesh
                .as_ref()
                .unwrap()
                .positions[2],
            [14., 20., 35.]
        );
        assert!(
            hub.auxiliary_at(&id, "frame", 0, &Default::default())?
                .iter()
                .any(|e| e.path == "/world/costmap" && e.mesh.is_some())
        );
        Ok(())
    }
    #[test]
    fn partial_uv_updates_are_supported_at_their_actual_time() -> Result<()> {
        let (recording, storage) =
            re_sdk::RecordingStreamBuilder::new("mesh_diagnostics").memory()?;
        recording.set_time_sequence("frame", 0);
        recording.log("mesh", &M::new([[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]]))?;
        recording.set_time_sequence("frame", 10);
        recording.log(
            "mesh",
            &M::update_fields().with_vertex_texcoords([[0., 0.], [1., 0.], [0., 1.]]),
        )?;
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let before = hub.auxiliary_at(&id, "frame", 0, &Default::default())?;
        assert!(before[0].mesh.is_some());
        let after = hub.auxiliary_at(&id, "frame", 10, &Default::default())?;
        assert_eq!(
            after[0].mesh.as_ref().unwrap().texcoords,
            [[0., 0.], [1., 0.], [0., 1.]]
        );
        Ok(())
    }
}
