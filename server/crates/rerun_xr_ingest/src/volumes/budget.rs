//! Aggregate immutable-texture admission. Unique source identities are planned
//! once across views; dynamic epochs reserve old/new overlap before conversion.
use super::data;
use anyhow::{Result, ensure};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub struct Candidate {
    pub source_identity: u64,
    pub source_dimensions: [usize; 3],
    pub voxel_size: [f32; 3],
    pub static_data: bool,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Quota {
    pub dimensions: [usize; 3],
    pub voxels: usize,
    pub reserved_bytes: usize,
}
fn count(d: [usize; 3]) -> usize {
    d.into_iter().product()
}
/// Explicit old-only retained resources are subtracted by the caller. Current
/// dynamic candidates reserve two epochs even during paused seeks. Device
/// fallback bytes_per_voxel must be negotiated before source conversion.
pub fn allocate(
    candidates: &[Candidate],
    maximum_voxels: usize,
    max_edge: usize,
    total_texture_bytes: usize,
    bytes_per_voxel: usize,
) -> Result<BTreeMap<u64, Quota>> {
    ensure!(
        bytes_per_voxel == 2 || bytes_per_voxel == 4,
        "Unsupported scalar GPU storage size"
    );
    let mut identities = BTreeSet::new();
    let mut unique = Vec::new();
    for candidate in candidates {
        // Validate all inputs before returning any admitted partial plan.
        data::dimensions(
            candidate.source_dimensions,
            candidate.voxel_size,
            maximum_voxels,
            max_edge,
        )?;
        if identities.insert(candidate.source_identity) {
            unique.push(candidate);
        } else {
            let first = unique
                .iter()
                .find(|c| c.source_identity == candidate.source_identity)
                .unwrap();
            ensure!(
                first.source_dimensions == candidate.source_dimensions
                    && first.voxel_size == candidate.voxel_size
                    && first.static_data == candidate.static_data,
                "Conflicting shared volume source identity"
            );
        }
    }
    unique.sort_by_key(|c| (!c.static_data, c.source_identity));
    let mut remaining = total_texture_bytes;
    let minimum = unique
        .iter()
        .try_fold(0usize, |sum, c| {
            sum.checked_add(bytes_per_voxel * if c.static_data { 1 } else { 2 })
        })
        .ok_or_else(|| anyhow::anyhow!("Volume reservation overflow"))?;
    ensure!(
        remaining >= minimum,
        "Volume GPU budget cannot preserve all visible sources"
    );
    let mut plan = BTreeMap::new();
    let mut pending_minimum = minimum;
    for candidate in unique {
        let epoch_cost = bytes_per_voxel * if candidate.static_data { 1 } else { 2 };
        pending_minimum -= epoch_cost;
        let cap = ((remaining - pending_minimum) / epoch_cost).min(maximum_voxels);
        let dimensions = data::dimensions(
            candidate.source_dimensions,
            candidate.voxel_size,
            cap,
            max_edge,
        )?;
        let voxels = count(dimensions);
        let reserved_bytes = voxels
            .checked_mul(epoch_cost)
            .ok_or_else(|| anyhow::anyhow!("Volume reservation overflow"))?;
        remaining -= reserved_bytes;
        plan.insert(
            candidate.source_identity,
            Quota {
                dimensions,
                voxels,
                reserved_bytes,
            },
        );
    }
    Ok(plan)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn candidate(id: u64, static_data: bool) -> Candidate {
        Candidate {
            source_identity: id,
            source_dimensions: [4; 3],
            voxel_size: [1.; 3],
            static_data,
        }
    }
    #[test]
    fn static_precedence_dynamic_epochs_and_shared_view_identity() {
        let c = [candidate(2, false), candidate(1, true), candidate(2, false)];
        let p = allocate(&c, 64, 256, 160, 2).unwrap();
        assert_eq!(p.len(), 2);
        assert_eq!(p[&1].voxels, 64);
        assert!(p[&2].reserved_bytes <= 32);
        assert_eq!(p[&2].reserved_bytes, p[&2].voxels * 4);
        assert!(p.values().map(|q| q.reserved_bytes).sum::<usize>() <= 160);
    }
    #[test]
    fn impossible_presence_is_transactional() {
        assert!(allocate(&[candidate(1, false), candidate(2, false)], 64, 256, 7, 2).is_err());
    }
    #[test]
    fn explicit_r32_fallback_costs_double_and_axes_follow_device_cap() {
        let p = allocate(&[candidate(1, false)], 64, 2, 512, 4).unwrap();
        assert_eq!(p[&1].dimensions, [2; 3]);
        assert_eq!(p[&1].reserved_bytes, 64);
    }
    #[test]
    fn shared_identity_conflict_is_invalid() {
        let mut c = candidate(1, false);
        c.voxel_size[0] = 2.;
        assert!(allocate(&[candidate(1, false), c], 64, 256, 512, 2).is_err());
    }
    #[test]
    fn full_temporal_mri_preserves_two_epoch_reservation_in_opt_in_budget() {
        let input = Candidate {
            source_identity: 1,
            source_dimensions: [512, 512, 212],
            voxel_size: [1.; 3],
            static_data: false,
        };
        let full = allocate(
            std::slice::from_ref(&input),
            64 * 1024 * 1024,
            2048,
            252 * 1024 * 1024,
            2,
        )
        .unwrap();
        assert_eq!(full[&1].dimensions, [512, 512, 212]);
        assert_eq!(full[&1].reserved_bytes, 222_298_112);
        let ordinary = allocate(&[input], 16 * 1024 * 1024, 2048, 124 * 1024 * 1024, 2).unwrap();
        assert!(ordinary[&1].voxels <= 16 * 1024 * 1024);
    }
}
