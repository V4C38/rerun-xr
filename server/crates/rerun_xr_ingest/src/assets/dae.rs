//! Bounded CPU adaptation of pinned re_renderer/importer/dae.rs.
//! Original MIT/Apache source/provenance is recorded in UPSTREAM-DAE-PLY.json.
use super::*;
use dae_parser::{
    Document, Effect, Geometry, Instance, Material, Node, Shader, Transform, VisualScene,
    geom::{Importer, VertexImporter, VertexLoad},
    source::{ST, SourceReader, XYZ},
};
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::OnceLock,
};

pub(super) fn load(bytes: &[u8], budget: &mut Budget<'_>) -> Result<CpuAsset> {
    let text = std::str::from_utf8(bytes).context("DAE must be UTF8 XML")?;
    ensure!(
        !text.contains("<!DOCTYPE") && !text.contains("<!ENTITY"),
        "DAE external/entity declarations are not admitted"
    );
    let tags = text.bytes().filter(|v| *v == b'<').count();
    ensure!(
        tags <= budget.limits.nodes.saturating_mul(32),
        "DAE XML node count exceeds admission before parsing"
    );
    // DOM/string/numeric temporaries are admitted before dae-parser allocates.
    // This intentionally rejects oversized XML rather than optimistically parsing.
    budget.decoded(
        bytes
            .len()
            .checked_mul(16)
            .and_then(|v| tags.checked_mul(512).and_then(|t| v.checked_add(t)))
            .context("DAE parser admission overflow")?,
    )?;
    admit_xml_depth(text)?;
    static COUNTS: OnceLock<regex_lite::Regex> = OnceLock::new();
    for value in COUNTS
        .get_or_init(|| regex_lite::Regex::new(r#"\bcount\s*=\s*["']([0-9]+)["']"#).unwrap())
        .captures_iter(text)
    {
        let count: usize = value[1].parse().context("DAE declared count overflows")?;
        ensure!(
            count <= bytes.len(),
            "DAE declared count exceeds bounded source payload before parsing"
        );
    }
    let mut warnings = Vec::new();
    let sanitized = sanitize_ids(text, budget.limits.nodes.saturating_mul(16), &mut warnings)?;
    // The pinned parser's SourceReader/identifier tables can panic on malformed
    // source indices. An invalid user asset must become its own source diagnostic.
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        inner(sanitized.as_bytes(), budget, warnings)
    }))
    .map_err(|_| {
        anyhow::anyhow!("DAE parser rejected malformed identifiers, source arrays or indices")
    })?
}

fn admit_xml_depth(text: &str) -> Result<()> {
    let bytes = text.as_bytes();
    let mut offset = 0;
    let mut depth = 0usize;
    while let Some(relative) = bytes[offset..].iter().position(|v| *v == b'<') {
        let start = offset + relative;
        if bytes[start..].starts_with(b"<!--") {
            offset = start
                + 4
                + bytes[start + 4..]
                    .windows(3)
                    .position(|v| v == b"-->")
                    .context("Truncated DAE XML comment")?
                + 3;
            continue;
        }
        if bytes[start..].starts_with(b"<![CDATA[") {
            offset = start
                + 9
                + bytes[start + 9..]
                    .windows(3)
                    .position(|v| v == b"]]>")
                    .context("Truncated DAE CDATA")?
                + 3;
            continue;
        }
        let mut quote = None;
        let mut end = start + 1;
        while end < bytes.len() {
            let ch = bytes[end];
            if let Some(q) = quote {
                if ch == q {
                    quote = None;
                }
            } else if ch == b'\'' || ch == b'"' {
                quote = Some(ch);
            } else if ch == b'>' {
                break;
            }
            end += 1;
        }
        ensure!(end < bytes.len(), "Truncated DAE XML tag");
        let tag = text[start + 1..end].trim();
        if tag.starts_with('/') {
            depth = depth.saturating_sub(1);
        } else if !tag.starts_with('?') && !tag.starts_with('!') && !tag.ends_with('/') {
            depth += 1;
            ensure!(
                depth <= 128,
                "DAE XML nesting exceeds128 before recursive parsing"
            );
        }
        offset = end + 1;
    }
    Ok(())
}

fn sanitize_ids(text: &str, max_ids: usize, warnings: &mut Vec<String>) -> Result<String> {
    static IDS: OnceLock<regex_lite::Regex> = OnceLock::new();
    let ids = IDS.get_or_init(|| regex_lite::Regex::new(r#"\bid=(["'])([^"']+)["']"#).unwrap());
    let mut seen = BTreeSet::new();
    let mut count = 0;
    for cap in ids.captures_iter(text) {
        count += 1;
        ensure!(
            count <= max_ids && cap[2].len() <= 512,
            "DAE identifier count/length exceeds admission"
        );
    }
    let mut duplicate = false;
    let result = ids
        .replace_all(text, |cap: &regex_lite::Captures<'_>| {
            let id = cap[2].to_owned();
            if seen.insert(id.clone()) {
                cap[0].to_owned()
            } else {
                duplicate = true;
                let mut ordinal = 1;
                let replacement = loop {
                    let v = format!("{id}_dup{ordinal}");
                    if seen.insert(v.clone()) {
                        break v;
                    }
                    ordinal += 1;
                };
                format!("id={q}{replacement}{q}", q = &cap[1])
            }
        })
        .into_owned();
    if duplicate {
        warnings.push(
            "DAE duplicate IDs were uniquely renamed; references retain the first source ID".into(),
        );
    }
    Ok(result)
}

fn inner(bytes: &[u8], budget: &mut Budget<'_>, warnings: Vec<String>) -> Result<CpuAsset> {
    let document = Document::from_reader(bytes)
        .map_err(|e| anyhow::anyhow!("Malformed COLLADA document: {e:?}"))?;
    let maps = document.local_maps();
    let mut asset = CpuAsset {
        warnings,
        ..Default::default()
    };
    if document.iter::<dae_parser::Image>().next().is_some() {
        asset.warnings.push(
            "Pinned DAE subset ignores texture images; diffuse material factors are retained"
                .into(),
        );
    }
    if document.asset.unit.meter != 1. {
        asset.warnings.push(
            "Pinned DAE importer ignores authored unit scale; numeric geometry is preserved".into(),
        );
    }
    let mut meshes = BTreeMap::<String, Vec<usize>>::new();
    for geometry in document.iter::<Geometry>() {
        ensure!(
            meshes.len() < budget.limits.nodes,
            "DAE geometry count exceeds admission"
        );
        let Some(mesh) = geometry.element.as_mesh() else {
            asset
                .warnings
                .push("DAE non-mesh geometry is not rendered".into());
            continue;
        };
        let vertices = mesh.vertices.as_ref().context("DAE mesh has no vertices")?;
        let mut groups = Vec::new();
        for primitive in &mesh.elements {
            let Some(triangles) = primitive.as_triangles() else {
                asset.warnings.push(
                    "Pinned DAE subset supports triangles only; another primitive was ignored"
                        .into(),
                );
                continue;
            };
            ensure!(
                asset.meshes.len() < budget.limits.materials,
                "DAE material partitions exceed admission"
            );
            let count = triangles
                .count
                .checked_mul(3)
                .context("DAE triangle count overflow")?;
            if count == 0 {
                continue;
            }
            budget.geometry(count, triangles.count)?;
            let vertex_importer: VertexImporter<'_> = vertices
                .importer(&maps)
                .map_err(|e| anyhow::anyhow!("DAE vertex importer: {e:?}"))?;
            let importer: Importer<'_> = triangles
                .importer(&maps, vertex_importer)
                .map_err(|e| anyhow::anyhow!("DAE triangle importer: {e:?}"))?;
            let data = triangles
                .data
                .as_deref()
                .context("DAE triangles lack index data")?;
            let mut tile = MeshTile::default();
            tile.positions.try_reserve_exact(count)?;
            tile.normals.try_reserve_exact(count)?;
            tile.texcoords.try_reserve_exact(count)?;
            tile.colours.try_reserve_exact(count)?;
            tile.indices.try_reserve_exact(count)?;
            for v in importer.read::<(), Vertex>(&(), data) {
                ensure!(
                    tile.positions.len() < count,
                    "DAE triangle source exceeds declared count"
                );
                tile.indices.push(u32::try_from(tile.positions.len())?);
                tile.positions.push(v.position);
                tile.normals.push(v.normal);
                tile.texcoords.push(v.texcoord);
                tile.colours.push([255; 4]);
            }
            ensure!(
                tile.positions.len() == count,
                "DAE triangle count disagrees with source indices"
            );
            tile.albedo_factor = triangles
                .material
                .as_deref()
                .and_then(|symbol| color(symbol, &maps))
                .map(linear_factor)
                .unwrap_or([255; 4]);
            validate(&tile)?;
            groups.push(asset.meshes.len());
            asset.meshes.push(tile);
        }
        let id = geometry
            .id
            .as_deref()
            .or(geometry.name.as_deref())
            .unwrap_or("<unnamed geometry>");
        meshes.insert(id.to_owned(), groups);
    }
    let correction = up_axis(document.asset.up_axis);
    let mut scenes = 0;
    let mut nodes = 0;
    for scene in document.iter::<VisualScene>() {
        scenes += 1;
        let scene_basis = scene
            .asset
            .as_deref()
            .map_or(correction, |a| up_axis(a.up_axis));
        for root in &scene.nodes {
            let basis = root
                .asset
                .as_deref()
                .map_or(scene_basis, |a| up_axis(a.up_axis));
            gather(
                &mut asset,
                root,
                glam::Affine3A::IDENTITY,
                glam::Affine3A::IDENTITY,
                basis,
                &meshes,
                budget,
                &mut nodes,
                0,
            )?;
        }
    }
    ensure!(scenes > 0, "DAE has no visual_scene");
    asset.warnings.sort();
    asset.warnings.dedup();
    asset.warnings.truncate(32);
    Ok(asset)
}

fn color(symbol: &str, maps: &dae_parser::LocalMaps<'_>) -> Option<[f32; 4]> {
    let material = maps.get_str::<Material>(symbol)?;
    let dae_parser::Url::Fragment(fragment) = &material.instance_effect.url.val else {
        return None;
    };
    let effect = maps.get_str::<Effect>(fragment.trim_start_matches('#'))?;
    let shader = effect
        .get_common_profile()?
        .technique
        .data
        .shaders
        .first()?;
    let value = match shader {
        Shader::Blinn(v) => v.diffuse.as_ref()?.as_color(),
        Shader::Phong(v) => v.diffuse.as_ref()?.as_color(),
        Shader::Lambert(v) => v.diffuse.as_ref()?.as_color(),
        Shader::Constant(v) => v.emission.as_ref()?.as_color(),
    }?;
    Some([value[0], value[1], value[2], value[3]])
}

fn up_axis(axis: dae_parser::UpAxis) -> glam::Affine3A {
    match axis {
        dae_parser::UpAxis::ZUp => glam::Affine3A::IDENTITY,
        dae_parser::UpAxis::YUp => {
            glam::Affine3A::from_mat3(glam::Mat3::from_rotation_x(std::f32::consts::FRAC_PI_2))
        }
        dae_parser::UpAxis::XUp => glam::Affine3A::from_mat3(glam::Mat3::from_cols(
            glam::vec3(0., 0., 1.),
            glam::vec3(-1., 0., 0.),
            glam::vec3(0., -1., 0.),
        )),
    }
}

#[allow(clippy::too_many_arguments)]
fn gather(
    asset: &mut CpuAsset,
    node: &Node,
    parent: glam::Affine3A,
    parent_basis: glam::Affine3A,
    basis: glam::Affine3A,
    meshes: &BTreeMap<String, Vec<usize>>,
    budget: &mut Budget<'_>,
    nodes: &mut usize,
    depth: usize,
) -> Result<()> {
    *nodes += 1;
    ensure!(
        *nodes <= budget.limits.nodes && depth <= 128,
        "DAE node count/depth exceeds admission"
    );
    let mut local = glam::Mat4::IDENTITY;
    for transform in &node.transforms {
        local *= match transform {
            Transform::Matrix(v) => glam::Mat4::from_cols_array(&v.0).transpose(),
            Transform::Translate(v) => glam::Mat4::from_translation(glam::Vec3::from_array(*v.0)),
            Transform::Scale(v) => glam::Mat4::from_scale(glam::Vec3::from_array(*v.0)),
            Transform::Rotate(v) => {
                let axis = glam::Vec3::from_slice(&v.0[..3]);
                ensure!(
                    axis.is_finite()
                        && (axis.length_squared() - 1.).abs() < 1e-3
                        && v.0[3].is_finite(),
                    "DAE rotate axis/angle is invalid"
                );
                glam::Mat4::from_quat(glam::Quat::from_axis_angle(axis, v.0[3].to_radians()))
            }
            _ => {
                asset
                    .warnings
                    .push("Pinned DAE subset ignores lookat/skew transforms".into());
                continue;
            }
        };
    }
    let a = local.to_cols_array();
    ensure!(
        local.is_finite() && a[3] == 0. && a[7] == 0. && a[11] == 0. && a[15] == 1.,
        "DAE node transform must be finite affine"
    );
    let world = parent * parent_basis.inverse() * basis * glam::Affine3A::from_mat4(local);
    ensure!(
        world.is_finite(),
        "DAE composed node transform is nonfinite"
    );
    if !node.instance_node.is_empty() || !node.instance_controller.is_empty() {
        asset
            .warnings
            .push("Pinned DAE subset does not render instance_node/controllers".into());
    }
    for Instance::<Geometry> { url, .. } in &node.instance_geometry {
        let dae_parser::Url::Fragment(fragment) = &url.val else {
            asset
                .warnings
                .push("DAE external geometry references are not loaded".into());
            continue;
        };
        let Some(indices) = meshes.get(fragment.trim_start_matches('#')) else {
            asset
                .warnings
                .push("DAE geometry reference is missing".into());
            continue;
        };
        for &mesh_index in indices {
            ensure!(
                asset.instances.len() < budget.limits.nodes,
                "DAE material/node draws exceed admission"
            );
            budget.decoded(104)?;
            asset.instances.push(AssetInstance {
                mesh_index,
                asset_from_mesh: world.to_cols_array().map(f64::from),
            });
        }
    }
    for child in &node.children {
        let child_basis = child.asset.as_deref().map_or(basis, |a| up_axis(a.up_axis));
        gather(
            asset,
            child,
            world,
            basis,
            child_basis,
            meshes,
            budget,
            nodes,
            depth + 1,
        )?;
    }
    Ok(())
}

#[derive(Clone, Default)]
struct Vertex {
    position: [f32; 3],
    normal: [f32; 3],
    texcoord: [f32; 2],
}
impl<'a> VertexLoad<'a> for Vertex {
    fn position((): &(), reader: &SourceReader<'a, XYZ>, i: u32) -> Self {
        Self {
            position: reader.get(i as usize),
            ..Default::default()
        }
    }
    fn add_normal(&mut self, (): &(), reader: &SourceReader<'a, XYZ>, i: u32) {
        self.normal = reader.get(i as usize);
    }
    fn add_texcoord(&mut self, (): &(), reader: &SourceReader<'a, ST>, i: u32, _set: Option<u32>) {
        self.texcoord = reader.get(i as usize);
    }
}
