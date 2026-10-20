use super::*;
use std::{
    borrow::Cow,
    collections::{BTreeMap, BTreeSet},
};
pub(super) fn load(bytes: &[u8], base: Option<&Path>, budget: &mut Budget<'_>) -> Result<CpuAsset> {
    preflight(bytes, budget.limits)?;
    let parsed = ::gltf::Gltf::from_slice(bytes).context(
        "Malformed/unsupported glTF; Draco/meshopt-compressed assets require uncompressed export",
    )?;
    ensure!(
        parsed.nodes().len() <= budget.limits.nodes
            && parsed.materials().len() <= budget.limits.materials,
        "glTF nodes/materials exceed admission budget"
    );
    let mut buffers = Vec::<Cow<'_, [u8]>>::new();
    for buffer in parsed.buffers() {
        ensure!(
            buffer.length() <= budget.limits.input_bytes,
            "glTF declared buffer exceeds source budget"
        );
        let data = match buffer.source() {
            ::gltf::buffer::Source::Bin => Cow::Borrowed(
                parsed
                    .blob
                    .as_deref()
                    .context("GLB binary buffer is missing")?,
            ),
            ::gltf::buffer::Source::Uri(uri) => Cow::Owned(resource(base, uri, budget)?),
        };
        ensure!(data.len() >= buffer.length(), "Truncated glTF buffer");
        budget.decoded(data.len())?;
        buffers.push(data);
    }
    let mut asset = CpuAsset::default();
    let mut meshes = vec![Vec::<usize>::new(); parsed.meshes().len()];
    let mut images = BTreeMap::<usize, ImageTile>::new();
    let mut primitives = 0usize;
    for mesh in parsed.meshes() {
        for primitive in mesh.primitives() {
            primitives += 1;
            ensure!(
                primitives <= budget.limits.materials,
                "glTF primitive/material partitions exceed budget"
            );
            ensure!(
                primitive.mode() == ::gltf::mesh::Mode::Triangles,
                "Asset glTF primitive is not triangles"
            );
            let position = primitive
                .get(&::gltf::Semantic::Positions)
                .context("glTF primitive has no positions")?;
            let vertices = position.count();
            let index_count = primitive
                .indices()
                .context("Pinned Asset3D requires indexed glTF triangles")?
                .count();
            ensure!(
                vertices > 0 && index_count > 0 && index_count.is_multiple_of(3),
                "Invalid glTF triangle counts"
            );
            budget.geometry(vertices, index_count / 3)?;
            let reader =
                primitive.reader(|buffer| buffers.get(buffer.index()).map(|data| data.as_ref()));
            let positions = reader
                .read_positions()
                .context("Cannot read glTF positions")?
                .collect::<Vec<_>>();
            let indices = reader
                .read_indices()
                .context("Cannot read glTF triangle indices")?
                .into_u32()
                .collect::<Vec<_>>();
            let colours = reader
                .read_colors(0)
                .map(|c| c.into_rgba_u8().collect::<Vec<_>>())
                .unwrap_or_else(|| vec![[255; 4]; vertices]);
            let normals = reader
                .read_normals()
                .map(|n| n.collect::<Vec<_>>())
                .unwrap_or_default();
            let mut texcoords = reader
                .read_tex_coords(0)
                .map(|uv| uv.into_f32().collect::<Vec<_>>())
                .unwrap_or_default();
            let material = primitive.material();
            let pbr = material.pbr_metallic_roughness();
            let factor = pbr.base_color_factor();
            ensure!(
                factor.iter().all(|v| v.is_finite()),
                "Nonfinite glTF albedo factor"
            );
            let texture = if let Some(info) = pbr.base_color_texture() {
                ensure!(
                    info.tex_coord() == 0,
                    "Pinned Asset3D supports only TEXCOORD_0 albedo textures"
                );
                let image = info.texture().source();
                let index = image.index();
                if let std::collections::btree_map::Entry::Vacant(entry) = images.entry(index) {
                    let encoded = match image.source() {
                        ::gltf::image::Source::Uri { uri, .. } => {
                            Cow::Owned(resource(base, uri, budget)?)
                        }
                        ::gltf::image::Source::View { view, .. } => {
                            let data = buffers
                                .get(view.buffer().index())
                                .context("Missing glTF image buffer")?;
                            let end = view
                                .offset()
                                .checked_add(view.length())
                                .context("glTF image range overflow")?;
                            Cow::Borrowed(
                                data.get(view.offset()..end)
                                    .context("Truncated glTF image view")?,
                            )
                        }
                    };
                    entry.insert(super::texture(&encoded, budget)?);
                }
                let texture = images.get(&index).unwrap();
                budget.decoded(texture.body.len())?;
                if texcoords.is_empty() {
                    texcoords.resize(vertices, [0.; 2]);
                }
                Some(texture.clone())
            } else {
                None
            };
            let tile = MeshTile {
                positions,
                colours,
                indices,
                normals,
                texcoords,
                texture,
                albedo_factor: linear_factor(factor),
                face_mode: 1,
            };
            validate(&tile)?;
            meshes[mesh.index()].push(asset.meshes.len());
            asset.meshes.push(tile);
        }
    }
    let mut visits = 0usize;
    let mut active = BTreeSet::new();
    for scene in parsed.scenes() {
        for node in scene.nodes() {
            gather(
                node,
                &identity(),
                &meshes,
                &mut asset,
                &mut active,
                &mut visits,
                budget.limits.nodes,
            )?;
        }
    }
    Ok(asset)
}
fn gather(
    node: ::gltf::Node<'_>,
    parent: &[f64; 12],
    meshes: &[Vec<usize>],
    asset: &mut CpuAsset,
    active: &mut BTreeSet<usize>,
    visits: &mut usize,
    max: usize,
) -> Result<()> {
    *visits += 1;
    ensure!(
        *visits <= max && active.len() < 128,
        "glTF scene traversal exceeds instance/depth budget"
    );
    ensure!(
        active.insert(node.index()),
        "glTF node graph contains a cycle"
    );
    let matrix = node.transform().matrix();
    ensure!(
        matrix.iter().flatten().all(|v| v.is_finite())
            && matrix[0][3] == 0.
            && matrix[1][3] == 0.
            && matrix[2][3] == 0.
            && matrix[3][3] == 1.,
        "Non-affine/nonfinite glTF node transform"
    );
    let local = [
        matrix[0][0],
        matrix[0][1],
        matrix[0][2],
        matrix[1][0],
        matrix[1][1],
        matrix[1][2],
        matrix[2][0],
        matrix[2][1],
        matrix[2][2],
        matrix[3][0],
        matrix[3][1],
        matrix[3][2],
    ]
    .map(f64::from);
    let transform = compose(parent, &local);
    if let Some(mesh) = node.mesh() {
        for &mesh_index in &meshes[mesh.index()] {
            ensure!(
                asset.instances.len() < max,
                "glTF mesh instances exceed admission budget"
            );
            asset.instances.push(AssetInstance {
                mesh_index,
                asset_from_mesh: transform,
            });
        }
    }
    for child in node.children() {
        gather(child, &transform, meshes, asset, active, visits, max)?;
    }
    active.remove(&node.index());
    Ok(())
}

fn preflight(bytes: &[u8], limits: &AssetLimits) -> Result<()> {
    let json = if bytes.starts_with(b"glTF") {
        ensure!(bytes.len() >= 20, "Truncated GLB header");
        ensure!(
            u32::from_le_bytes(bytes[4..8].try_into()?) == 2,
            "Unsupported GLB version"
        );
        let length = u32::from_le_bytes(bytes[12..16].try_into()?) as usize;
        ensure!(&bytes[16..20] == b"JSON", "GLB first chunk is not JSON");
        bytes
            .get(
                20..20usize
                    .checked_add(length)
                    .context("GLB JSON size overflow")?,
            )
            .context("Truncated GLB JSON")?
    } else {
        bytes
    };
    let object_limit = limits
        .nodes
        .checked_add(limits.materials)
        .and_then(|v| v.checked_mul(8))
        .and_then(|v| v.checked_add(1024))
        .context("Asset metadata budget overflow")?;
    let mut objects = 0usize;
    let mut depth = 0usize;
    let mut string = false;
    let mut escape = false;
    for &byte in json {
        if string {
            if escape {
                escape = false;
            } else if byte == b'\\' {
                escape = true;
            } else if byte == b'"' {
                string = false;
            }
            continue;
        }
        match byte {
            b'"' => string = true,
            b'{' => {
                objects += 1;
                depth += 1;
                ensure!(
                    objects <= object_limit && depth <= 128,
                    "glTF JSON object/depth budget exceeded before parser allocation"
                );
            }
            b'[' => {
                depth += 1;
                ensure!(depth <= 128, "glTF JSON depth budget exceeded");
            }
            b'}' | b']' => {
                ensure!(depth > 0, "Unbalanced glTF JSON");
                depth -= 1;
            }
            _ => {}
        }
    }
    ensure!(!string && depth == 0, "Truncated glTF JSON");
    Ok(())
}
