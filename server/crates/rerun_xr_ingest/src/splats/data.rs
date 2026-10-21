//! Deterministic bounded splat admission and spatial tiling. No view-dependent
//! result is cached without its camera/affine key: projected importance changes
//! when the camera moves, while source records remain immutable.
use anyhow::{Result, ensure};
use rerun_xr_protocol::splats::{MAX_TILE_SPLATS, Splat, SplatTile};

pub const MAX_SPLATS: usize = 1_000_000;
/// Camera transform is column-major, object-to-view; view forward is negative Z.
#[derive(Clone, Copy, Debug)]
pub struct ImportanceView {
    pub view_from_object: [f64; 16],
    pub focal: [f64; 2],
    pub tan_half_fov: [f64; 2],
}
#[derive(Clone, Debug)]
pub struct Reduction {
    pub tiles: Vec<Vec<u8>>,
    pub source_indices: Vec<usize>,
    pub source_count: usize,
    pub delivered_count: usize,
    pub degree: u8,
}
fn apply(m: &[f64; 16], p: [f64; 3], w: f64) -> [f64; 3] {
    std::array::from_fn(|r| m[r] * p[0] + m[4 + r] * p[1] + m[8 + r] * p[2] + m[12 + r] * w)
}
fn rotation(q: [f32; 4]) -> [[f64; 3]; 3] {
    let [x, y, z, w] = q.map(f64::from);
    let inv = (x * x + y * y + z * z + w * w).sqrt().recip();
    let (x, y, z, w) = (x * inv, y * inv, z * inv, w * inv);
    [
        [
            1. - 2. * (y * y + z * z),
            2. * (x * y - w * z),
            2. * (x * z + w * y),
        ],
        [
            2. * (x * y + w * z),
            1. - 2. * (x * x + z * z),
            2. * (y * z - w * x),
        ],
        [
            2. * (x * z - w * y),
            2. * (y * z + w * x),
            1. - 2. * (x * x + y * y),
        ],
    ]
}
/// Peak opacity times projected ellipse area. Focal factors cancel for a common
/// camera, but are retained for explicit anisotropic projection semantics. With
/// no camera the documented fallback is opacity times 3D standard-deviation
/// volume; it is never labelled a measured screen-space density.
pub fn importance(s: &Splat, view: Option<&ImportanceView>) -> f64 {
    let opacity = f64::from(s.rgba[3]) / 255.;
    let Some(v) = view else {
        return opacity * s.scale.iter().map(|x| f64::from(*x)).product::<f64>();
    };
    let p = apply(&v.view_from_object, s.center.map(f64::from), 1.);
    let z = -p[2];
    if !z.is_finite() || z <= 0. {
        return 0.;
    }
    let px = (p[0] / z).clamp(-1.3 * v.tan_half_fov[0], 1.3 * v.tan_half_fov[0]) * z;
    let py = (p[1] / z).clamp(-1.3 * v.tan_half_fov[1], 1.3 * v.tan_half_fov[1]) * z;
    let r = rotation(s.quaternion);
    let mut xx = 0.;
    let mut yy = 0.;
    let mut xy = 0.;
    for (axis, scale) in s.scale.iter().enumerate() {
        let a = apply(
            &v.view_from_object,
            std::array::from_fn(|i| r[i][axis] * f64::from(*scale)),
            0.,
        );
        let x = v.focal[0] * (a[0] / z + px * a[2] / (z * z));
        let y = v.focal[1] * (a[1] / z + py * a[2] / (z * z));
        xx += x * x;
        yy += y * y;
        xy += x * y;
    }
    opacity * (xx * yy - xy * xy).max(0.).sqrt()
}
fn valid(s: &Splat, degree: u8) -> bool {
    s.center.iter().all(|x| x.is_finite())
        && s.scale
            .iter()
            .all(|x| x.is_finite() && *x >= 0. && *x <= 65504.)
        && s.quaternion.iter().all(|x| x.is_finite())
        && s.quaternion
            .iter()
            .map(|x| f64::from(*x).powi(2))
            .sum::<f64>()
            > 0.
        && s.sh.len() >= rerun_xr_protocol::splats::coefficients(degree)
        && s.sh[..rerun_xr_protocol::splats::coefficients(degree)]
            .iter()
            .flatten()
            .all(|x| x.is_finite() && x.abs() <= 65504.)
}
fn morton(p: [f32; 3], min: [f32; 3], max: [f32; 3]) -> u64 {
    let q: [u64; 3] = std::array::from_fn(|i| {
        if max[i] > min[i] {
            (((f64::from(p[i]) - f64::from(min[i])) / (f64::from(max[i]) - f64::from(min[i])))
                * 2097151.)
                .clamp(0., 2097151.) as u64
        } else {
            0
        }
    });
    let mut key = 0;
    for bit in 0..21 {
        for (axis, value) in q.iter().enumerate() {
            key |= ((value >> bit) & 1) << (bit * 3 + axis);
        }
    }
    key
}
pub fn reduce(
    source: &[Splat],
    max_splats: usize,
    degree: u8,
    view: Option<&ImportanceView>,
) -> Result<Reduction> {
    reduce_for_views(
        source,
        max_splats,
        degree,
        view.map(std::slice::from_ref).unwrap_or(&[]),
    )
}
pub fn reduce_for_views(
    source: &[Splat],
    max_splats: usize,
    degree: u8,
    views: &[ImportanceView],
) -> Result<Reduction> {
    ensure!(
        max_splats > 0 && max_splats <= MAX_SPLATS,
        "Splat budget must be1..1000000"
    );
    ensure!(degree <= 3, "SH degree must be0..3");
    for v in views {
        ensure!(
            v.view_from_object.iter().all(|x| x.is_finite())
                && v.focal.iter().all(|x| x.is_finite() && *x > 0.)
                && v.tan_half_fov.iter().all(|x| x.is_finite() && *x > 0.),
            "Invalid importance camera"
        );
    }
    // Only scalar importance/index scratch, never clone all SH arrays before reduction.
    let mut candidates: Vec<(f64, usize)> = source
        .iter()
        .enumerate()
        .filter(|(_, s)| valid(s, degree))
        .map(|(i, s)| {
            (
                if views.is_empty() {
                    importance(s, None)
                } else {
                    views.iter().map(|v| importance(s, Some(v))).sum()
                },
                i,
            )
        })
        .collect();
    let compare = |a: &(f64, usize), b: &(f64, usize)| b.0.total_cmp(&a.0).then(a.1.cmp(&b.1));
    if candidates.len() > max_splats {
        candidates.select_nth_unstable_by(max_splats, compare);
        candidates.truncate(max_splats);
    }
    let mut min = [f32::INFINITY; 3];
    let mut max = [f32::NEG_INFINITY; 3];
    for &(_, i) in &candidates {
        for a in 0..3 {
            min[a] = min[a].min(source[i].center[a]);
            max[a] = max[a].max(source[i].center[a]);
        }
    }
    // Spatial Morton tiles reduce center-quantization error. Tie by source index
    // makes IDs stable across repeated/reverse seeks and parallel extraction.
    let mut spatial: Vec<_> = candidates
        .into_iter()
        .map(|(_, i)| (morton(source[i].center, min, max), i))
        .collect();
    spatial.sort_unstable();
    let indices: Vec<_> = spatial.into_iter().map(|(_, i)| i).collect();
    let mut tiles = Vec::with_capacity(indices.len().div_ceil(MAX_TILE_SPLATS));
    for group in indices.chunks(MAX_TILE_SPLATS) {
        let splats: Vec<_> = group
            .iter()
            .map(|&i| {
                let s = &source[i];
                Splat {
                    center: s.center,
                    scale: s.scale,
                    quaternion: s.quaternion,
                    rgba: s.rgba,
                    sh: s.sh[..rerun_xr_protocol::splats::coefficients(degree)].to_vec(),
                }
            })
            .collect();
        tiles.push(SplatTile::encode(&splats, degree)?);
    }
    Ok(Reduction {
        delivered_count: indices.len(),
        source_count: source.len(),
        source_indices: indices,
        tiles,
        degree,
    })
}
#[cfg(test)]
mod tests {
    use super::*;
    fn s(i: usize) -> Splat {
        Splat {
            center: [i as f32, 0., -2.],
            scale: [0.1; 3],
            quaternion: [0., 0., 0., 1.],
            rgba: [255, 128, 0, 128],
            sh: vec![[0.; 3]; 15],
        }
    }
    #[test]
    fn deterministic_reduction_and_spatial_tiles() {
        let source: Vec<_> = (0..70_000).map(s).collect();
        let a = reduce(&source, 66_000, 0, None).unwrap();
        let b = reduce(&source, 66_000, 0, None).unwrap();
        assert_eq!(a.source_indices, b.source_indices);
        assert_eq!(a.tiles, b.tiles);
        assert_eq!(a.tiles.len(), 2);
        assert_eq!(a.delivered_count, 66_000);
        assert!(a.source_indices.iter().all(|i| *i < 66_000));
        for t in a.tiles {
            assert!(SplatTile::decode(&t).unwrap().splats.len() <= 65_536);
        }
    }
    #[test]
    fn projected_importance_respects_depth_opacity_and_full_affine() {
        let view = ImportanceView {
            view_from_object: [
                1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
            ],
            focal: [100., 100.],
            tan_half_fov: [1.; 2],
        };
        let near = s(0);
        let mut far = near.clone();
        far.center[2] = -4.;
        assert!((importance(&near, Some(&view)) / importance(&far, Some(&view)) - 4.).abs() < 1e-8);
        far.rgba[3] = 0;
        assert_eq!(importance(&far, Some(&view)), 0.);
        let mut sheared = view;
        sheared.view_from_object[4] = 2.;
        assert!((importance(&near, Some(&sheared)) - importance(&near, Some(&view))).abs() < 1e-8);
    }
    #[test]
    fn invalid_rows_do_not_hide_valid_siblings_or_allocate_sh() {
        let mut source = vec![s(0), s(1), s(2)];
        source[1].center[0] = f32::NAN;
        source[2].scale[0] = -1.;
        let r = reduce(&source, 1, 3, None).unwrap();
        assert_eq!(r.source_count, 3);
        assert_eq!(r.source_indices, [0]);
        assert_eq!(SplatTile::decode(&r.tiles[0]).unwrap().degree, 3);
        let empty = reduce(&source[1..], 1, 0, None).unwrap();
        assert!(empty.tiles.is_empty());
    }
}
