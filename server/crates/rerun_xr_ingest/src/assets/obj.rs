use super::*;
use std::{
    cell::RefCell,
    io::{BufReader, Cursor},
};
pub(super) fn load(bytes: &[u8], base: Option<&Path>, budget: &mut Budget<'_>) -> Result<CpuAsset> {
    let text = std::str::from_utf8(bytes).context("OBJ is not UTF-8")?;
    // tobj allocates all temporary face corners before returning. Admit their worst
    // case expanded triangle count before handing input to that parser.
    let mut positions = 0usize;
    let mut corners = 0usize;
    let mut triangles = 0usize;
    let mut partitions = 0usize;
    for line in text.lines() {
        let mut words = line.split_whitespace();
        match words.next() {
            Some("v") => positions = positions.checked_add(1).context("OBJ vertex overflow")?,
            Some("f") => {
                let n = words.take_while(|s| !s.starts_with('#')).count();
                ensure!(n >= 3, "OBJ face has fewer than three corners");
                corners = corners.checked_add(n).context("OBJ corner overflow")?;
                triangles = triangles
                    .checked_add(n - 2)
                    .context("OBJ triangle overflow")?;
            }
            Some("o" | "g" | "usemtl") => partitions += 1,
            _ => {}
        }
    }
    ensure!(
        positions <= budget.limits.vertices
            && corners <= budget.limits.vertices
            && triangles <= budget.limits.triangles
            && partitions <= budget.limits.nodes,
        "OBJ declared geometry/partitions exceed budget before parsing"
    );
    budget.geometry(corners, triangles)?;
    let options = tobj::LoadOptions {
        single_index: true,
        triangulate: true,
        ..Default::default()
    };
    let borrowed = RefCell::new(&mut *budget);
    let failure = RefCell::new(None::<anyhow::Error>);
    let (models, materials) =
        tobj::load_obj_buf(&mut BufReader::new(Cursor::new(bytes)), &options, |path| {
            let parsed = (|| -> Result<_> {
                let uri = path.to_str().context("Non-UTF-8 MTL path")?;
                let bytes = resource(base, uri, &mut borrowed.borrow_mut())?;
                let mut reader = BufReader::new(Cursor::new(&bytes));
                let (mut materials, names) =
                    tobj::load_mtl_buf(&mut reader).context("Malformed OBJ material")?;
                ensure!(
                    materials.len() <= borrowed.borrow().limits.materials,
                    "OBJ material count exceeds budget"
                );
                // Relative MTL texture paths remain relative to the asset base,
                // avoiding a second base-directory prefix for relative bases.
                let decoded_mtl = uri
                    .strip_prefix("file://localhost")
                    .or_else(|| uri.strip_prefix("file://"))
                    .unwrap_or(uri);
                let mtl_path = PathBuf::from(String::from_utf8(percent_decode(decoded_mtl)?)?);
                let material_dir = mtl_path.parent().context("MTL has no parent")?;
                for material in &mut materials {
                    if let Some(texture) = material.diffuse_texture.as_mut()
                        && !texture.starts_with("data:")
                        && !texture.contains("://")
                        && !Path::new(texture).is_absolute()
                    {
                        *texture = material_dir.join(&*texture).to_string_lossy().into_owned();
                    }
                }
                Ok((materials, names))
            })();
            match parsed {
                Ok(value) => Ok(value),
                Err(error) => {
                    *failure.borrow_mut() = Some(error);
                    Err(tobj::LoadError::MaterialParseError)
                }
            }
        })
        .context("Malformed OBJ")?;
    if let Some(error) = failure.into_inner() {
        return Err(error);
    }
    let materials = materials.context("Cannot load OBJ material")?;
    ensure!(
        models.len() <= budget.limits.nodes && materials.len() <= budget.limits.materials,
        "OBJ model/material count exceeds budget"
    );
    let mut asset = CpuAsset::default();
    for model in models {
        let mesh = model.mesh;
        if mesh.indices.is_empty() {
            continue;
        }
        let n = mesh.positions.len() / 3;
        let material = mesh
            .material_id
            .map(|i| materials.get(i).context("OBJ material index out of bounds"))
            .transpose()?;
        let factor = material
            .map(|m| {
                let rgb = m.diffuse.unwrap_or([1.; 3]);
                [rgb[0], rgb[1], rgb[2], m.dissolve.unwrap_or(1.)]
            })
            .unwrap_or([1.; 4]);
        ensure!(
            factor.iter().all(|v| v.is_finite()),
            "Nonfinite OBJ material factor"
        );
        let texture = material
            .and_then(|m| m.diffuse_texture.as_deref())
            .map(|uri| resource(base, uri, budget).and_then(|bytes| super::texture(&bytes, budget)))
            .transpose()?;
        let colours = if mesh.vertex_color.is_empty() {
            vec![[255; 4]; n]
        } else {
            mesh.vertex_color
                .chunks_exact(3)
                .map(|rgb| linear_factor([rgb[0], rgb[1], rgb[2], 1.]))
                .collect()
        };
        let tile = MeshTile {
            positions: mesh
                .positions
                .chunks_exact(3)
                .map(|p| [p[0], p[1], p[2]])
                .collect(),
            indices: mesh.indices,
            colours,
            normals: mesh
                .normals
                .chunks_exact(3)
                .map(|p| [p[0], p[1], p[2]])
                .collect(),
            texcoords: mesh
                .texcoords
                .chunks_exact(2)
                .map(|uv| [uv[0], 1. - uv[1]])
                .collect(),
            albedo_factor: linear_factor(factor),
            texture,
            face_mode: 1,
        };
        validate(&tile)?;
        let mesh_index = asset.meshes.len();
        asset.meshes.push(tile);
        asset.instances.push(AssetInstance {
            mesh_index,
            asset_from_mesh: identity(),
        });
    }
    Ok(asset)
}
