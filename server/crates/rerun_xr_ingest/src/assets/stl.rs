use super::*;
pub(super) fn load(bytes: &[u8], budget: &mut Budget<'_>) -> Result<CpuAsset> {
    // Binary STL declares its triangle count before any iterator allocation.
    if bytes.len() >= 84 {
        let count = u32::from_le_bytes(bytes[80..84].try_into()?) as usize;
        if 84usize.checked_add(count.checked_mul(50).context("STL byte overflow")?)
            == Some(bytes.len())
        {
            ensure!(
                count <= budget.limits.triangles
                    && count
                        .checked_mul(3)
                        .is_some_and(|n| n <= budget.limits.vertices),
                "STL declared geometry exceeds budget"
            );
        }
    }
    let mut cursor = std::io::Cursor::new(bytes);
    let reader = stl_io::create_stl_reader(&mut cursor).context("Malformed STL")?;
    let mut tile = MeshTile::default();
    for triangle in reader {
        let triangle = triangle.context("Malformed STL triangle")?;
        budget.geometry(3, 1)?;
        let first = u32::try_from(tile.positions.len()).context("STL index overflow")?;
        tile.positions.extend(triangle.vertices.iter().map(|v| v.0));
        tile.normals.extend([triangle.normal.0; 3]);
        tile.colours.extend([[255; 4]; 3]);
        tile.indices.extend([first, first + 1, first + 2]);
    }
    validate(&tile)?;
    Ok(CpuAsset {
        resources: Vec::new(),
        warnings: Vec::new(),
        meshes: vec![tile],
        instances: vec![AssetInstance {
            mesh_index: 0,
            asset_from_mesh: identity(),
        }],
    })
}
