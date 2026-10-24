//! CPU-only bounded Asset3D import. No renderer, graphics device, or network access.
mod dae;
pub mod format_fixture;
#[cfg(test)]
mod format_source_tests;
#[cfg(test)]
mod format_tests;
mod gltf;
mod obj;
mod ply;
mod source;
mod stl;
pub use source::{AssetCache, AssetCacheStats, AssetDraw, AssetEntity};
#[cfg(test)]
mod tests;
use anyhow::{Context, Result, bail, ensure};
use rerun_xr_protocol::{
    images::{FORMAT_RGBA8, ImageTile},
    meshes::MeshTile,
};
use std::{
    io::Read,
    path::{Path, PathBuf},
};
#[derive(Clone, Debug)]
pub struct AssetLimits {
    pub input_bytes: usize,
    pub vertices: usize,
    pub triangles: usize,
    pub texture_pixels: usize,
    pub nodes: usize,
    pub materials: usize,
    pub decoded_bytes: usize,
}
impl Default for AssetLimits {
    fn default() -> Self {
        Self {
            input_bytes: 64 * 1024 * 1024,
            vertices: 1_000_000,
            triangles: 2_000_000,
            texture_pixels: 16_777_216,
            nodes: 4096,
            materials: 4096,
            decoded_bytes: 256 * 1024 * 1024,
        }
    }
}
#[derive(Clone, Debug)]
pub struct AssetInstance {
    pub mesh_index: usize,
    pub asset_from_mesh: [f64; 12],
}
#[derive(Clone, Debug, Default)]
pub struct CpuAsset {
    resources: Vec<ResourceStamp>,
    /// Nonfatal pinned-subset omissions, exposed through existing source diagnostics.
    pub warnings: Vec<String>,
    pub meshes: Vec<MeshTile>,
    pub instances: Vec<AssetInstance>,
}
#[derive(Clone, Debug)]
struct ResourceStamp {
    path: PathBuf,
    len: u64,
    modified: std::time::SystemTime,
}
impl ResourceStamp {
    fn current(&self) -> bool {
        std::fs::metadata(&self.path)
            .is_ok_and(|m| m.len() == self.len && m.modified().ok() == Some(self.modified))
    }
}
struct Budget<'a> {
    resources: Vec<ResourceStamp>,
    limits: &'a AssetLimits,
    input: usize,
    decoded: usize,
    vertices: usize,
    triangles: usize,
    pixels: usize,
}
impl<'a> Budget<'a> {
    fn new(limits: &'a AssetLimits, input: usize) -> Result<Self> {
        ensure!(
            input > 0 && input <= limits.input_bytes,
            "Asset input exceeds byte budget"
        );
        ensure!(
            limits.nodes > 0 && limits.materials > 0 && limits.vertices > 0 && limits.triangles > 0,
            "Invalid asset budgets"
        );
        Ok(Self {
            resources: Vec::new(),
            limits,
            input,
            decoded: 0,
            vertices: 0,
            triangles: 0,
            pixels: 0,
        })
    }
    fn decoded(&mut self, bytes: usize) -> Result<()> {
        self.decoded = self
            .decoded
            .checked_add(bytes)
            .context("Asset decoded byte overflow")?;
        ensure!(
            self.decoded <= self.limits.decoded_bytes,
            "Asset decoded bytes exceed admission budget"
        );
        Ok(())
    }
    fn geometry(&mut self, vertices: usize, triangles: usize) -> Result<()> {
        self.vertices = self
            .vertices
            .checked_add(vertices)
            .context("Asset vertex count overflow")?;
        self.triangles = self
            .triangles
            .checked_add(triangles)
            .context("Asset triangle count overflow")?;
        ensure!(
            self.vertices <= self.limits.vertices && self.triangles <= self.limits.triangles,
            "Asset geometry exceeds admission budget"
        );
        self.decoded(
            vertices
                .checked_mul(36)
                .and_then(|v| triangles.checked_mul(12).and_then(|i| v.checked_add(i)))
                .context("Asset geometry byte overflow")?,
        )
    }
    fn input(&mut self, bytes: usize) -> Result<()> {
        self.input = self
            .input
            .checked_add(bytes)
            .context("Asset resource byte overflow")?;
        ensure!(
            self.input <= self.limits.input_bytes,
            "Asset resources exceed aggregate input budget"
        );
        Ok(())
    }
}
pub fn identity() -> [f64; 12] {
    [1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.]
}
pub fn compose(a: &[f64; 12], b: &[f64; 12]) -> [f64; 12] {
    let mut out = [0.; 12];
    for c in 0..3 {
        for r in 0..3 {
            out[c * 3 + r] = (0..3).map(|k| a[k * 3 + r] * b[c * 3 + k]).sum();
        }
    }
    out[9..].copy_from_slice(&point(a, [b[9], b[10], b[11]]));
    out
}
fn point(m: &[f64; 12], p: [f64; 3]) -> [f64; 3] {
    std::array::from_fn(|r| m[r] * p[0] + m[3 + r] * p[1] + m[6 + r] * p[2] + m[9 + r])
}
impl CpuAsset {
    pub fn baked(
        &self,
        root_from_asset: &[f64; 12],
        max_vertices: usize,
        max_triangles: usize,
        max_bytes: usize,
    ) -> Result<Vec<MeshTile>> {
        ensure!(
            root_from_asset.iter().all(|v| v.is_finite()),
            "Nonfinite asset placement"
        );
        let mut vertices = 0usize;
        let mut triangles = 0usize;
        let mut bytes = 0usize;
        let mut output = Vec::new();
        for instance in &self.instances {
            let source = self
                .meshes
                .get(instance.mesh_index)
                .context("Invalid asset instance mesh index")?;
            vertices = vertices
                .checked_add(source.positions.len())
                .context("Asset instance vertex overflow")?;
            triangles = triangles
                .checked_add(source.indices.len() / 3)
                .context("Asset instance triangle overflow")?;
            ensure!(
                vertices <= max_vertices && triangles <= max_triangles,
                "Baked asset instances exceed geometry budget"
            );
            let part_bytes = source
                .positions
                .len()
                .checked_mul(36)
                .and_then(|n| {
                    source
                        .indices
                        .len()
                        .checked_mul(4)
                        .and_then(|i| n.checked_add(i))
                })
                .and_then(|n| {
                    n.checked_add(source.texture.as_ref().map(|t| t.body.len()).unwrap_or(0))
                })
                .context("Asset draw byte count overflow")?;
            bytes = bytes
                .checked_add(part_bytes)
                .context("Asset draw residency overflow")?;
            ensure!(
                bytes <= max_bytes,
                "Baked asset instances exceed resident byte budget"
            );
            let matrix = compose(root_from_asset, &instance.asset_from_mesh);
            let mut mesh = source.clone();
            mesh.positions = source
                .positions
                .iter()
                .map(|p| point(&matrix, p.map(f64::from)).map(|v| v as f32))
                .collect();
            mesh.normals = source.normals.iter().map(|n| normal(&matrix, *n)).collect();
            let linear = glam::DMat3::from_cols_array(&std::array::from_fn(|i| matrix[i]));
            if linear.determinant() < 0. {
                for triangle in mesh.indices.chunks_exact_mut(3) {
                    triangle.swap(0, 1);
                }
            }
            ensure!(
                mesh.positions.iter().flatten().all(|v| v.is_finite()),
                "Asset placement overflows coordinates"
            );
            output.push(mesh);
        }
        Ok(output)
    }
}
/// Infer only the pinned formats; unsupported assets remain explicit source diagnostics.
pub fn load(
    bytes: &[u8],
    media_type: Option<&str>,
    base_dir: Option<&Path>,
    limits: &AssetLimits,
) -> Result<CpuAsset> {
    let mut budget = Budget::new(limits, bytes.len())?;
    let kind = media_type.unwrap_or("").split(';').next().unwrap_or("");
    let mut asset = match kind {
        "model/vnd.collada+xml" | "model/collada+xml" => dae::load(bytes, &mut budget)?,
        "application/x-ply" | "application/ply" | "model/ply" => ply::load(bytes, &mut budget)?,
        "" if bytes.starts_with(b"ply\n") || bytes.starts_with(b"ply\r\n") => {
            ply::load(bytes, &mut budget)?
        }
        "" if bytes.windows(8).any(|v| v == b"<COLLADA") => dae::load(bytes, &mut budget)?,
        "model/gltf+json" | "model/gltf-binary" => gltf::load(bytes, base_dir, &mut budget)?,
        "model/obj" | "text/plain+obj" | "model/x-wavefront-obj" => {
            obj::load(bytes, base_dir, &mut budget)?
        }
        "model/stl" | "application/sla" | "model/x.stl-ascii" | "model/x.stl-binary" => {
            stl::load(bytes, &mut budget)?
        }
        "" if bytes.starts_with(b"glTF")
            || bytes.iter().copied().find(|b| !b.is_ascii_whitespace()) == Some(b'{') =>
        {
            gltf::load(bytes, base_dir, &mut budget)?
        }
        "" if bytes.starts_with(b"solid ")
            || bytes.len() >= 84
                && 84usize
                    .checked_add(u32::from_le_bytes(bytes[80..84].try_into()?) as usize * 50)
                    == Some(bytes.len()) =>
        {
            stl::load(bytes, &mut budget)?
        }
        "" => obj::load(bytes, base_dir, &mut budget)?,
        _ => bail!(
            "Unsupported CPU Asset3D media type {kind}; supported glTF/GLB, OBJ, STL, DAE and PLY"
        ),
    };
    ensure!(
        !asset.meshes.is_empty() && !asset.instances.is_empty(),
        "Asset has no visible triangle instances"
    );
    asset.resources = budget.resources;
    Ok(asset)
}
fn validate(mesh: &MeshTile) -> Result<()> {
    ensure!(
        !mesh.positions.is_empty()
            && !mesh.indices.is_empty()
            && mesh.indices.len().is_multiple_of(3),
        "Asset has no triangle geometry"
    );
    ensure!(
        mesh.positions.len() == mesh.colours.len()
            && (mesh.normals.is_empty() || mesh.normals.len() == mesh.positions.len())
            && (mesh.texcoords.is_empty() || mesh.texcoords.len() == mesh.positions.len()),
        "Asset vertex channel cardinality mismatch"
    );
    ensure!(
        mesh.positions
            .iter()
            .flatten()
            .chain(mesh.normals.iter().flatten())
            .chain(mesh.texcoords.iter().flatten())
            .all(|v| v.is_finite()),
        "Nonfinite asset vertex channels"
    );
    ensure!(
        mesh.indices
            .iter()
            .all(|v| (*v as usize) < mesh.positions.len()),
        "Asset triangle index out of bounds"
    );
    Ok(())
}
fn resource(base: Option<&Path>, uri: &str, budget: &mut Budget<'_>) -> Result<Vec<u8>> {
    if let Some(data) = uri.strip_prefix("data:") {
        let (header, payload) = data.split_once(',').context("Malformed asset data URI")?;
        let estimate = if header.ends_with(";base64") {
            payload
                .len()
                .div_ceil(4)
                .checked_mul(3)
                .context("Data URI length overflow")?
        } else {
            payload.len()
        };
        ensure!(
            estimate
                <= budget
                    .limits
                    .input_bytes
                    .saturating_sub(budget.input)
                    .saturating_add(2),
            "Asset data URI exceeds input budget before decoding"
        );
        let bytes = if header.ends_with(";base64") {
            use base64::Engine as _;
            base64::engine::general_purpose::STANDARD.decode(payload)?
        } else {
            percent_decode(payload)?
        };
        budget.input(bytes.len())?;
        return Ok(bytes);
    }
    let local = if let Some(file) = uri.strip_prefix("file://") {
        if let Some(path) = file.strip_prefix("localhost/") {
            format!("/{path}")
        } else {
            ensure!(
                file.starts_with('/'),
                "Remote file URI is not a local asset resource"
            );
            file.to_owned()
        }
    } else {
        ensure!(
            !uri.contains("://") && !uri.starts_with("http:") && !uri.starts_with("https:"),
            "Network asset resources are not loaded"
        );
        uri.to_owned()
    };
    let decoded = percent_decode(&local)?;
    ensure!(!decoded.contains(&0), "Asset URI contains NUL");
    let path = PathBuf::from(String::from_utf8(decoded)?);
    let path = if path.is_absolute() {
        path
    } else {
        base.context("Relative asset resource requires local base directory")?
            .join(path)
    };
    let metadata = std::fs::metadata(&path)?;
    let modified = metadata.modified()?;
    let remaining = budget.limits.input_bytes.saturating_sub(budget.input);
    let mut bytes = Vec::new();
    std::fs::File::open(&path)
        .with_context(|| format!("Local asset resource {}", path.display()))?
        .take(remaining as u64 + 1)
        .read_to_end(&mut bytes)?;
    budget.input(bytes.len())?;
    let after = std::fs::metadata(&path)?;
    ensure!(
        metadata.len() == after.len() && after.modified()? == modified,
        "Asset resource changed during read"
    );
    budget.resources.push(ResourceStamp {
        path,
        len: metadata.len(),
        modified,
    });
    Ok(bytes)
}
fn percent_decode(value: &str) -> Result<Vec<u8>> {
    let input = value.as_bytes();
    let mut out = Vec::with_capacity(input.len());
    let mut i = 0;
    while i < input.len() {
        if input[i] == b'%' {
            ensure!(i + 2 < input.len(), "Truncated asset URI escape");
            let hex = std::str::from_utf8(&input[i + 1..i + 3])?;
            out.push(u8::from_str_radix(hex, 16)?);
            i += 3;
        } else {
            out.push(input[i]);
            i += 1;
        }
    }
    Ok(out)
}
fn texture(bytes: &[u8], budget: &mut Budget<'_>) -> Result<ImageTile> {
    let format = image::guess_format(bytes)?;
    let (width, height) =
        image::ImageReader::with_format(std::io::Cursor::new(bytes), format).into_dimensions()?;
    ensure!(
        width > 0 && height > 0 && width <= 4096 && height <= 4096,
        "Asset texture dimensions exceed4096"
    );
    let pixels = (width as usize)
        .checked_mul(height as usize)
        .context("Texture pixel count overflow")?;
    budget.pixels = budget
        .pixels
        .checked_add(pixels)
        .context("Texture aggregate pixel overflow")?;
    ensure!(
        budget.pixels <= budget.limits.texture_pixels,
        "Asset textures exceed pixel budget before decoding"
    );
    budget.decoded(
        pixels
            .checked_mul(4)
            .context("Texture byte count overflow")?,
    )?;
    let mut reader = image::ImageReader::with_format(std::io::Cursor::new(bytes), format);
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(4096);
    limits.max_image_height = Some(4096);
    limits.max_alloc = Some(budget.limits.decoded_bytes as u64);
    reader.limits(limits);
    let rgba = reader.decode()?.to_rgba8();
    Ok(ImageTile {
        width: width as u16,
        height: height as u16,
        format: FORMAT_RGBA8,
        body: rgba.into_raw(),
    })
}
fn linear_factor(value: [f32; 4]) -> [u8; 4] {
    std::array::from_fn(|i| {
        let v = value[i].clamp(0., 1.);
        let v = if i == 3 {
            v
        } else if v <= 0.0031308 {
            v * 12.92
        } else {
            1.055 * v.powf(1. / 2.4) - 0.055
        };
        (v * 255.).round() as u8
    })
}

fn normal(matrix: &[f64; 12], value: [f32; 3]) -> [f32; 3] {
    let m = glam::DMat3::from_cols_array(&std::array::from_fn(|i| matrix[i]));
    if m.determinant() == 0. {
        return [0.; 3];
    }
    let n = m.inverse().transpose() * glam::DVec3::from_array(value.map(f64::from));
    if !n.is_finite() {
        return [0.; 3];
    }
    n.normalize_or_zero().to_array().map(|v| v as f32)
}
