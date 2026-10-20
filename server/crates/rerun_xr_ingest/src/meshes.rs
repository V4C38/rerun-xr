use anyhow::{Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes::Mesh3D as M, components as c};
use rerun_xr_protocol::meshes::MeshTile;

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
    let unsupported = [
        M::descriptor_albedo_texture_buffer().component,
        M::descriptor_albedo_texture_format().component,
        M::descriptor_vertex_texcoords().component,
        M::descriptor_class_ids().component,
    ];
    let latest = db.latest_at(
        query,
        path,
        [positions, indices, colours, factor, faces]
            .into_iter()
            .chain(unsupported),
    );
    let Some(values) = latest
        .component_batch::<c::Position3D>(positions)
        .filter(|v| !v.is_empty())
    else {
        return Ok(None);
    };
    ensure!(
        unsupported.iter().all(|name| latest
            .component_batch_raw(*name)
            .is_none_or(|v| v.is_empty())),
        "Textured, UV-mapped and class-colored meshes are not implemented"
    );
    ensure!(
        latest
            .component_batch::<c::MeshFaceRendering>(faces)
            .unwrap_or_default()
            .iter()
            .all(|v| *v == c::MeshFaceRendering::DoubleSided),
        "Single-sided mesh rendering is not implemented"
    );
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
                    .unwrap_or(if factors.is_empty() {
                        [180, 210, 255, 255]
                    } else {
                        [255; 4]
                    });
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
    tile.encode()?;
    Ok(Some(tile))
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
        let restored = hub.auxiliary_at(&id, "frame", 20, &Default::default())?;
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
    fn unsupported_mesh_attributes_are_diagnostics_at_their_actual_time() -> Result<()> {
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
        assert!(after[0].mesh.is_none());
        assert!(after[0].reason.as_ref().unwrap().contains("Textured"));
        Ok(())
    }
}
