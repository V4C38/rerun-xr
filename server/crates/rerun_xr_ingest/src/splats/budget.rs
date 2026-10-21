//! Whole-class transactional admission. Minimum source presence includes every
//! pose/view copy, immutable tile directories and both affine upload epochs.
use super::data::MAX_SPLATS;
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;
#[derive(Clone, Debug)]
pub struct Candidate {
    pub path: String,
    pub source_count: usize,
    pub copies: usize,
    pub degree: u8,
    pub static_data: bool,
    pub overlap_gpu_bytes: usize,
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Plan {
    pub quotas: BTreeMap<String, usize>,
    pub rendered_splats: usize,
    pub resident_bytes: usize,
    pub reduced: bool,
}
/// Includes immutable source records, SH, per-tile prefix/directory, two uint2
/// sort arenas, GPU block scans, and double-buffered full affine matrices.
pub fn resource_bytes(n: usize, copies: usize, degree: u8) -> Result<usize> {
    if n == 0 {
        return Ok(0);
    }
    let stride = 24 + 6 * ((degree as usize + 1).pow(2) - 1);
    let rendered = n.checked_mul(copies).context("Rendered count overflow")?;
    let records = n.checked_mul(stride).context("Source bytes overflow")?;
    let tiles = n.div_ceil(65536);
    let payload_pad = if degree == 1 || degree == 3 { 2 } else { 0 };
    let directory = tiles
        .checked_mul(120 + payload_pad)
        .context("Directory overflow")?;
    let sort = rendered
        .checked_mul(16)
        .and_then(|v| v.checked_add(rendered.div_ceil(256) * 8 + 12 * copies))
        .context("Sort bytes overflow")?;
    let affine = copies.checked_mul(256).context("Affine bytes overflow")?;
    records
        .checked_add(directory)
        .and_then(|v| v.checked_add(sort))
        .and_then(|v| v.checked_add(affine))
        .context("Splat residency overflow")
}
fn totals(candidates: &[Candidate], quotas: &[usize]) -> Result<(usize, usize)> {
    let mut count = 0usize;
    let mut bytes = 0usize;
    for (c, &n) in candidates.iter().zip(quotas) {
        count = count
            .checked_add(n.checked_mul(c.copies).context("Splat count overflow")?)
            .context("Splat count overflow")?;
        bytes = bytes
            .checked_add(resource_bytes(n, c.copies, c.degree)?)
            .and_then(|v| v.checked_add(c.overlap_gpu_bytes))
            .context("Splat bytes overflow")?;
    }
    Ok((count, bytes))
}
pub fn plan(candidates: &[Candidate], max_splats: usize, max_gpu_bytes: usize) -> Result<Plan> {
    ensure!(
        (1..=MAX_SPLATS).contains(&max_splats) && max_gpu_bytes >= 40,
        "Invalid splat aggregate budget"
    );
    let mut paths = std::collections::BTreeSet::new();
    for c in candidates {
        ensure!(paths.insert(&c.path), "Duplicate splat candidate path");
        ensure!(
            c.copies > 0 && c.copies <= 8 * 32768 && c.degree <= 3,
            "Invalid splat copy/SH metadata"
        );
    }
    let mut quotas: Vec<_> = candidates
        .iter()
        .map(|c| usize::from(c.source_count > 0))
        .collect();
    let (count, bytes) = totals(candidates, &quotas)?;
    ensure!(
        count <= max_splats && bytes <= max_gpu_bytes,
        "Splat budget cannot preserve minimum presence and staging overlap"
    );
    let fits = |q: &[usize]| -> Result<bool> {
        let (n, b) = totals(candidates, q)?;
        Ok(n <= max_splats && b <= max_gpu_bytes)
    };
    let mut order: Vec<_> = (0..candidates.len()).collect();
    order.sort_by(|&a, &b| {
        candidates[b]
            .static_data
            .cmp(&candidates[a].static_data)
            .then(candidates[a].path.cmp(&candidates[b].path))
    });
    for &i in order.iter().filter(|&&i| candidates[i].static_data) {
        let old = quotas[i];
        let mut lo = 0;
        let mut hi = candidates[i]
            .source_count
            .saturating_sub(old)
            .min(MAX_SPLATS);
        while lo < hi {
            let mid = lo + (hi - lo).div_ceil(2);
            quotas[i] = old + mid;
            if fits(&quotas)? {
                lo = mid;
            } else {
                hi = mid - 1;
            }
        }
        quotas[i] = old + lo;
    }
    let dynamic: Vec<_> = order
        .into_iter()
        .filter(|&i| !candidates[i].static_data)
        .collect();
    loop {
        let active: Vec<_> = dynamic
            .iter()
            .copied()
            .filter(|&i| quotas[i] < candidates[i].source_count)
            .collect();
        if active.is_empty() {
            break;
        }
        let old = quotas.clone();
        let mut lo = 0;
        let mut hi = active
            .iter()
            .map(|&i| candidates[i].source_count - old[i])
            .max()
            .unwrap()
            .min(MAX_SPLATS);
        while lo < hi {
            let mid = lo + (hi - lo).div_ceil(2);
            for &i in &active {
                quotas[i] = old[i] + mid.min(candidates[i].source_count - old[i]);
            }
            if fits(&quotas)? {
                lo = mid;
            } else {
                hi = mid - 1;
            }
        }
        for &i in &active {
            quotas[i] = old[i] + lo.min(candidates[i].source_count - old[i]);
        }
        if lo == 0 {
            let mut changed = false;
            for &i in &active {
                quotas[i] += 1;
                if fits(&quotas)? {
                    changed = true;
                } else {
                    quotas[i] -= 1;
                }
            }
            if !changed {
                break;
            }
        }
    }
    let (count, bytes) = totals(candidates, &quotas)?;
    Ok(Plan {
        reduced: candidates
            .iter()
            .enumerate()
            .any(|(i, c)| quotas[i] < c.source_count),
        quotas: candidates
            .iter()
            .enumerate()
            .map(|(i, c)| (c.path.clone(), quotas[i]))
            .collect(),
        rendered_splats: count,
        resident_bytes: bytes,
    })
}
#[cfg(test)]
mod tests {
    use super::*;
    fn c(path: &str, n: usize, copies: usize, static_data: bool) -> Candidate {
        Candidate {
            path: path.into(),
            source_count: n,
            copies,
            degree: 0,
            static_data,
            overlap_gpu_bytes: 0,
        }
    }
    #[test]
    fn class_cap_charges_views_poses_and_reserves_all_sources() {
        let p = plan(
            &[c("/static", 100, 2, true), c("/dynamic", 100, 3, false)],
            205,
            100000,
        )
        .unwrap();
        assert_eq!(p.quotas["/static"], 100);
        assert_eq!(p.quotas["/dynamic"], 1);
        assert_eq!(p.rendered_splats, 203);
        assert!(p.reduced);
        assert!(plan(&[c("/a", 10, 2, false), c("/b", 10, 3, false)], 4, 10000).is_err());
    }
    #[test]
    fn dynamic_fairness_overlap_and_empty_clears() {
        let mut a = c("/a", 100, 1, false);
        a.overlap_gpu_bytes = resource_bytes(10, 1, 0).unwrap();
        let limit = 2 * resource_bytes(5, 1, 0).unwrap() + a.overlap_gpu_bytes;
        let p = plan(&[a, c("/b", 100, 1, false)], 10, limit).unwrap();
        assert_eq!(p.quotas["/a"], 5);
        assert_eq!(p.quotas["/b"], 5);
        assert_eq!(p.resident_bytes, limit);
        let p = plan(&[c("/cleared", 0, 3, false)], 1, 40).unwrap();
        assert_eq!(p.rendered_splats, 0);
        assert_eq!(p.resident_bytes, 0);
    }
    #[test]
    fn impossible_memory_is_transactional() {
        assert!(
            plan(
                &[c("/a", 1, 1, false), c("/b", 1, 1, false)],
                100,
                2 * resource_bytes(1, 1, 0).unwrap() - 1
            )
            .is_err()
        );
        let mut a = c("/a", 5, 1, true);
        a.degree = 3;
        assert!(plan(&[a], 100, resource_bytes(1, 1, 3).unwrap() - 1).is_err());
    }
}
