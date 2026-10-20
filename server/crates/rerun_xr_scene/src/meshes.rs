//! Topology/attribute-aware mesh reduction. A failed cap never becomes triangle deletion.
use anyhow::{Context, Result, ensure};
use rerun_xr_protocol::meshes::MeshTile;
use std::collections::HashMap;
/// A candidate cap cannot be met while retaining the source topology/partitions.
#[derive(Debug)]
pub struct MeshBudgetError {
    pub requested_triangles: usize,
    pub retained_triangles: usize,
}
impl std::fmt::Display for MeshBudgetError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "Topology/attribute constraints retain {} triangles; requested budget is {}",
            self.retained_triangles, self.requested_triangles
        )
    }
}
impl std::error::Error for MeshBudgetError {}
/// Simplify one immutable material partition, preserving UV/normal/color seams and open borders.
/// Meshopt may refuse a target constrained by topology; callers must reject that admission,
/// rather than punch holes or remove a material partition to force the requested count.
pub fn simplify_mesh(source: &MeshTile, max_triangles: usize) -> Result<MeshTile> {
    let n = source.positions.len();
    let source_triangles = source.indices.len() / 3;
    ensure!(
        max_triangles > 0
            && n > 0
            && n <= 1_000_000
            && source_triangles > 0
            && source_triangles <= 2_000_000
            && source.indices.len().is_multiple_of(3),
        "Invalid mesh simplification counts/budget"
    );
    ensure!(
        source.colours.len() == n
            && (source.texcoords.is_empty() || source.texcoords.len() == n)
            && (source.normals.is_empty() || source.normals.len() == n),
        "Mesh simplification channel cardinality mismatch"
    );
    ensure!(
        source
            .positions
            .iter()
            .flatten()
            .chain(source.normals.iter().flatten())
            .chain(source.texcoords.iter().flatten())
            .all(|v| v.is_finite())
            && source.indices.iter().all(|&i| (i as usize) < n),
        "Invalid mesh simplification coordinates/indices"
    );
    if max_triangles >= source_triangles {
        return Ok(source.clone());
    }
    let width = 4
        + usize::from(!source.normals.is_empty()) * 3
        + usize::from(!source.texcoords.is_empty()) * 2;
    let mut attributes = Vec::with_capacity(n * width);
    for i in 0..n {
        attributes.extend(source.colours[i].map(|v| v as f32 / 255.));
        if !source.normals.is_empty() {
            attributes.extend(source.normals[i]);
        }
        if !source.texcoords.is_empty() {
            attributes.extend(source.texcoords[i]);
        }
    }
    // Equal positions with differing per-vertex attributes define a seam. Lock both
    // sides explicitly: there is no permissive seam welding or disconnected-part pruning.
    let position_key =
        |index: usize| source.positions[index].map(|v| if v == 0. { 0 } else { v.to_bits() });
    let mut positions = HashMap::<[u32; 3], (usize, bool)>::with_capacity(n);
    for i in 0..n {
        positions
            .entry(position_key(i))
            .and_modify(|(first, seam)| {
                *seam |= attributes[*first * width..(*first + 1) * width]
                    != attributes[i * width..(i + 1) * width];
            })
            .or_insert((i, false));
    }
    let locks = (0..n)
        .map(|i| positions[&position_key(i)].1)
        .collect::<Vec<_>>();
    drop(positions);
    let weights = vec![1.; width];
    let indices = meshopt::simplify_with_attributes_and_locks_decoder(
        &source.indices,
        &source.positions,
        &attributes,
        &weights,
        width * std::mem::size_of::<f32>(),
        &locks,
        max_triangles * 3,
        1.,
        meshopt::SimplifyOptions::LockBorder,
        None,
    );
    ensure!(
        !indices.is_empty() && indices.len().is_multiple_of(3),
        "Meshopt returned empty/malformed mesh"
    );
    if indices.len() / 3 > max_triangles {
        return Err(MeshBudgetError {
            requested_triangles: max_triangles,
            retained_triangles: indices.len() / 3,
        }
        .into());
    }
    let mut output = MeshTile {
        albedo_factor: source.albedo_factor,
        face_mode: source.face_mode,
        texture: source.texture.clone(),
        ..Default::default()
    };
    let mut remap = HashMap::<u32, u32>::new();
    for index in indices {
        ensure!((index as usize) < n, "Meshopt produced out-of-bounds index");
        let next = u32::try_from(remap.len()).context("Simplified mesh vertex overflow")?;
        let mapped = *remap.entry(index).or_insert_with(|| {
            let i = index as usize;
            output.positions.push(source.positions[i]);
            output.colours.push(source.colours[i]);
            if !source.normals.is_empty() {
                output.normals.push(source.normals[i]);
            }
            if !source.texcoords.is_empty() {
                output.texcoords.push(source.texcoords[i]);
            }
            next
        });
        output.indices.push(mapped);
    }
    Ok(output)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn grid(size: usize) -> MeshTile {
        let mut mesh = MeshTile::default();
        for y in 0..=size {
            for x in 0..=size {
                mesh.positions.push([x as f32, y as f32, 0.]);
                mesh.normals.push([0., 0., 1.]);
                mesh.texcoords
                    .push([x as f32 / size as f32, y as f32 / size as f32]);
                mesh.colours.push([37, 98, 169, 211]);
            }
        }
        for y in 0..size {
            for x in 0..size {
                let a = (y * (size + 1) + x) as u32;
                let b = a + 1;
                let c = a + (size + 1) as u32;
                mesh.indices.extend([a, b, c, b, c + 1, c]);
            }
        }
        mesh
    }
    fn signed_area(mesh: &MeshTile) -> f32 {
        mesh.indices
            .chunks_exact(3)
            .map(|t| {
                let a = mesh.positions[t[0] as usize];
                let b = mesh.positions[t[1] as usize];
                let c = mesh.positions[t[2] as usize];
                ((b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])) * 0.5
            })
            .sum()
    }
    #[test]
    fn simplification_retriangulates_without_holes_and_preserves_channels_deterministically()
    -> Result<()> {
        let source = grid(8);
        let a = simplify_mesh(&source, 64)?;
        let b = simplify_mesh(&source, 64)?;
        assert!(a.indices.len() / 3 <= 64);
        assert!(a.indices.len() < source.indices.len());
        assert_eq!(a, b);
        assert!((signed_area(&a) - 64.).abs() < 1e-5);
        for (i, p) in a.positions.iter().enumerate() {
            let old = source.positions.iter().position(|v| v == p).unwrap();
            assert_eq!(a.texcoords[i], source.texcoords[old]);
            assert_eq!(a.normals[i], source.normals[old]);
            assert_eq!(a.colours[i], source.colours[old]);
        }
        Ok(())
    }
    #[test]
    fn impossible_topology_cap_is_explicit_and_never_drops_triangles_arbitrarily() {
        let source = grid(1);
        assert!(simplify_mesh(&source, 1).is_err());
        assert_eq!(source.indices.len(), 6);
    }
    #[test]
    fn duplicated_uv_normal_color_seam_vertices_survive() -> Result<()> {
        let mut source = grid(8);
        let mut right = grid(8);
        for p in &mut right.positions {
            p[0] += 8.;
        }
        for uv in &mut right.texcoords {
            uv[0] += 2.;
        }
        right.normals.fill([0., 0.6, 0.8]);
        right.colours.fill([241, 38, 17, 127]);
        let offset = source.positions.len() as u32;
        source.positions.extend(right.positions);
        source.colours.extend(right.colours);
        source.normals.extend(right.normals);
        source.texcoords.extend(right.texcoords);
        source
            .indices
            .extend(right.indices.into_iter().map(|i| i + offset));
        let output = simplify_mesh(&source, 128)?;
        assert!((signed_area(&output) - 128.).abs() < 1e-5);
        for y in 0..=8 {
            let seam = output
                .positions
                .iter()
                .enumerate()
                .filter(|(_, p)| **p == [8., y as f32, 0.])
                .map(|(i, _)| (output.texcoords[i], output.colours[i], output.normals[i]))
                .collect::<Vec<_>>();
            assert_eq!(seam.len(), 2);
            assert!(
                seam.iter()
                    .any(|v| v.0[0] == 1. && v.1 == [37, 98, 169, 211])
            );
            assert!(
                seam.iter()
                    .any(|v| v.0[0] == 2. && v.1 == [241, 38, 17, 127])
            );
        }
        Ok(())
    }
    #[test]
    fn malformed_and_oversized_meshes_reject_before_native_simplifier() {
        let mut source = grid(1);
        source.indices[0] = u32::MAX;
        assert!(simplify_mesh(&source, 1).is_err());
        source.indices[0] = 0;
        source.texcoords.pop();
        assert!(simplify_mesh(&source, 1).is_err());
        source.texcoords.clear();
        source.positions[0][0] = f32::NAN;
        assert!(simplify_mesh(&source, 1).is_err());
    }
}
