//! Explicit opt-in source query options. Legacy queries never apply these options.
use anyhow::{Result, ensure};
use std::collections::BTreeMap;
pub type Affine = [f64; 12];
pub const IDENTITY: Affine = [1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.];
#[derive(Clone, Debug)]
pub struct GeometryOptions {
    pub canonical_meshes: bool,
    /// Keep LINE/INST geometry local; source poses remain baked, tree W is metadata.
    pub canonical_placements: bool,
    pub world_arrows: bool,
    /// Optional class-specific memberships on entities combining Mesh3D with procedural parts.
    pub mesh_paths: Option<std::collections::BTreeSet<String>>,
    pub primitive_paths: Option<std::collections::BTreeSet<String>>,
    pub visible_paths: Option<std::collections::BTreeSet<String>>,
    pub capsule_dimensions: bool,
    pub poses: BTreeMap<String, Vec<Affine>>,
    pub max_instances: usize,
    pub max_mesh_triangles: usize,
}
impl Default for GeometryOptions {
    fn default() -> Self {
        Self {
            canonical_meshes: false,
            canonical_placements: false,
            world_arrows: false,
            visible_paths: None,
            mesh_paths: None,
            primitive_paths: None,
            capsule_dimensions: false,
            poses: BTreeMap::new(),
            max_instances: 32768,
            max_mesh_triangles: 2_000_000,
        }
    }
}
impl GeometryOptions {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            (1..=2_000_000).contains(&self.max_mesh_triangles),
            "Invalid mesh triangle budget"
        );
        ensure!(
            (1..=32768).contains(&self.max_instances),
            "Invalid primitive instance limit"
        );
        ensure!(
            self.poses.is_empty() || self.canonical_meshes,
            "Pose-bearing queries require canonical meshes"
        );
        for values in self.poses.values() {
            ensure!(
                values.len() <= 32768,
                "Pose count exceeds negotiated admission"
            );
            ensure!(
                values.iter().flatten().all(|v| v.is_finite()),
                "Nonfinite source pose"
            );
        }
        Ok(())
    }
    /// Pinned TransformInfo always has one identity when overrides are absent/cleared.
    pub fn instances(&self, path: &str) -> &[Affine] {
        self.poses
            .get(path)
            .filter(|v| !v.is_empty())
            .map(Vec::as_slice)
            .unwrap_or(std::slice::from_ref(&IDENTITY))
    }
    pub fn first(&self, path: &str) -> &Affine {
        &self.instances(path)[0]
    }
}
pub fn compose(a: &Affine, b: &Affine) -> Affine {
    std::array::from_fn(|i| {
        let col = i / 3;
        let row = i % 3;
        if col == 3 {
            a[row] * b[9] + a[3 + row] * b[10] + a[6 + row] * b[11] + a[9 + row]
        } else {
            a[row] * b[col * 3] + a[3 + row] * b[col * 3 + 1] + a[6 + row] * b[col * 3 + 2]
        }
    })
}
/// Rendered copies consume view budgets even though immutable geometry is resident once.
pub fn rendered_triangles(triangles: usize, poses: usize, nodes: usize) -> Result<usize> {
    triangles
        .checked_mul(poses.max(1))
        .and_then(|n| n.checked_mul(nodes))
        .ok_or_else(|| anyhow::anyhow!("Rendered triangle count overflow"))
}
/// Stable source-order admission. A zero budget decision suppresses that entity;
/// it must never be reinterpreted as a cleared pose (which means identity).
#[derive(Debug, PartialEq, Eq)]
pub struct PoseAdmission {
    pub path: String,
    pub source_count: usize,
    pub keep: usize,
    pub suppressed: bool,
}
pub fn admit_poses(
    values: impl IntoIterator<Item = (String, usize)>,
    per_entity: usize,
    total: usize,
) -> Result<Vec<PoseAdmission>> {
    ensure!(
        (1..=32768).contains(&per_entity) && (1..=32768).contains(&total),
        "Invalid pose budget"
    );
    let mut remaining = total;
    let mut result = Vec::new();
    for (path, source_count) in values {
        let required = source_count.max(1);
        let keep = required.min(per_entity).min(remaining);
        remaining -= keep;
        result.push(PoseAdmission {
            path,
            source_count,
            keep,
            suppressed: keep == 0,
        });
    }
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn cleared_identity_singular_composition_and_copy_admission() -> Result<()> {
        let mut options = GeometryOptions::default();
        options.poses.insert("/p".into(), vec![]);
        assert_eq!(options.first("/p"), &IDENTITY);
        let world = [0., 0., 0., 0.5, 2., 0., 0., 0., 3., 10., 20., 30.];
        let mut p = IDENTITY;
        p[9] = 2.;
        p[10] = 4.;
        let expected = [0., 0., 0., 0.5, 2., 0., 0., 0., 3., 12., 28., 30.];
        assert_eq!(compose(&world, &p), expected); // singular world never inverted
        assert_eq!(rendered_triangles(7, 3, 2)?, 42);
        assert!(rendered_triangles(usize::MAX, 2, 1).is_err());
        let admitted = admit_poses(
            [("a".into(), 300), ("b".into(), 2), ("c".into(), 0)],
            256,
            257,
        )?;
        assert_eq!(
            admitted.iter().map(|a| a.keep).collect::<Vec<_>>(),
            [256, 1, 0]
        );
        assert!(admitted[2].suppressed); // not an identity source pose

        Ok(())
    }
}
