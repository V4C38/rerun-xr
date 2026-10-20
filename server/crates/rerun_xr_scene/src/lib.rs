//! Server-owned rate scheduling and deterministic spatial point tiling.
mod meshes;
use anyhow::{Result, ensure};
pub use meshes::{MeshBudgetError, simplify_mesh};
use rerun_xr_protocol::{MAX_TILE_POINTS, Point};

/// Allocate fairly under a global cap, preserving at least one point per nonempty entity.
pub fn density_quotas(counts: &[usize], budget: usize) -> Result<Vec<usize>> {
    let active = counts.iter().filter(|&&n| n > 0).count();
    ensure!(
        budget >= active,
        "Point budget cannot preserve every entity"
    );
    let total: usize = counts.iter().sum();
    if total <= budget {
        return Ok(counts.to_vec());
    }
    let remaining = budget - active;
    let weight = total - active;
    let mut quotas: Vec<_> = counts
        .iter()
        .map(|&n| {
            if n == 0 {
                0
            } else {
                1 + ((n - 1) as u128 * remaining as u128 / weight as u128) as usize
            }
        })
        .collect();
    let mut spare = budget - quotas.iter().sum::<usize>();
    for (quota, &count) in quotas.iter_mut().zip(counts) {
        if spare > 0 && *quota < count {
            *quota += 1;
            spare -= 1;
        }
    }
    Ok(quotas)
}

pub fn reduce_points(points: &[Point], count: usize) -> Vec<Point> {
    // Fixed indices make reduction deterministic and independent of the time cursor.
    (0..count.min(points.len()))
        .map(|i| points[i * points.len() / count])
        .collect()
}

pub fn temporal_sample(time_ns: i64, cap_hz: u32, source_hz: f64) -> Result<i64> {
    ensure!((1..=1000).contains(&cap_hz), "Rate cap must be 1..=1000 Hz");
    ensure!(
        source_hz.is_finite() && source_hz >= 0.0,
        "Invalid source rate"
    );
    if source_hz <= cap_hz as f64 {
        return Ok(time_ns);
    }
    let grid = (time_ns as i128 * cap_hz as i128).div_euclid(1_000_000_000);
    i64::try_from((grid * 1_000_000_000).div_euclid(cap_hz as i128)).map_err(Into::into)
}

pub fn sequence_sample(time: i64, cap_hz: u32, playback_hz: u32) -> Result<i64> {
    ensure!(
        (1..=1000).contains(&cap_hz) && playback_hz > 0,
        "Invalid sequence rate"
    );
    let stride = playback_hz.div_ceil(cap_hz).max(1) as i64;
    time.div_euclid(stride)
        .checked_mul(stride)
        .ok_or_else(|| anyhow::anyhow!("Sequence grid overflow"))
}

/// Octree leaves preserve spatial locality. Equal positions split by index at the depth limit.
pub fn point_tiles(points: &[Point]) -> Result<Vec<Vec<Point>>> {
    ensure!(
        points
            .iter()
            .all(|p| p.position.iter().all(|v| v.is_finite())),
        "Non-finite point coordinate"
    );
    fn split(points: Vec<Point>, depth: usize, output: &mut Vec<Vec<Point>>) {
        if points.len() <= MAX_TILE_POINTS || depth >= 24 {
            for chunk in points.chunks(MAX_TILE_POINTS) {
                let mut leaf = chunk.to_vec();
                // Fixed SplitMix64 Fisher–Yates: every replay receives the same prefix ordering.
                let mut state = 0x9e3779b97f4a7c15_u64;
                for i in (1..leaf.len()).rev() {
                    state = state.wrapping_add(0x9e3779b97f4a7c15);
                    let mut z = state;
                    z = (z ^ (z >> 30)).wrapping_mul(0xbf58476d1ce4e5b9);
                    z = (z ^ (z >> 27)).wrapping_mul(0x94d049bb133111eb);
                    z ^= z >> 31;
                    leaf.swap(i, z as usize % (i + 1));
                }
                output.push(leaf);
            }
            return;
        }
        let min: [f32; 3] = std::array::from_fn(|a| {
            points
                .iter()
                .map(|p| p.position[a])
                .fold(f32::INFINITY, f32::min)
        });
        let max: [f32; 3] = std::array::from_fn(|a| {
            points
                .iter()
                .map(|p| p.position[a])
                .fold(f32::NEG_INFINITY, f32::max)
        });
        let middle: [f64; 3] = std::array::from_fn(|a| (min[a] as f64 + max[a] as f64) * 0.5);
        let mut bins: [Vec<Point>; 8] = std::array::from_fn(|_| Vec::new());
        for point in points {
            let mut bin = 0;
            for (axis, center) in middle.iter().enumerate() {
                if point.position[axis] as f64 >= *center {
                    bin |= 1 << axis;
                }
            }
            bins[bin].push(point);
        }
        for bin in bins {
            if !bin.is_empty() {
                split(bin, depth + 1, output);
            }
        }
    }
    let mut output = Vec::new();
    split(points.to_vec(), 0, &mut output);
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn density_never_drops_entities_or_exceeds_budget() -> Result<()> {
        for budget in 3..100 {
            let quotas = density_quotas(&[100, 200, 1, 0], budget)?;
            assert_eq!(quotas.iter().sum::<usize>(), budget);
            assert!(quotas[..3].iter().all(|&n| n > 0));
            assert_eq!(quotas[3], 0);
        }
        assert!(density_quotas(&[1, 1, 1], 2).is_err());
        Ok(())
    }
    #[test]
    fn grid_is_stable_and_uses_euclidean_negative_time() -> Result<()> {
        assert_eq!(temporal_sample(199_999_999, 10, 30.0)?, 100_000_000);
        assert_eq!(temporal_sample(-1, 10, 30.0)?, -100_000_000);
        assert_eq!(temporal_sample(123, 10, 5.0)?, 123);
        assert_eq!(sequence_sample(8, 10, 30)?, 6);
        assert_eq!(sequence_sample(-1, 10, 30)?, -3);
        assert!(temporal_sample(1, 0, 30.0).is_err());
        Ok(())
    }
    #[test]
    fn tiling_is_bounded_deterministic_and_retains_every_point() -> Result<()> {
        let points: Vec<_> = (0..40_000)
            .map(|i| Point {
                position: [(i % 100) as f32, (i / 100) as f32, 0.0],
                rgba: [255; 4],
            })
            .collect();
        let tiles = point_tiles(&points)?;
        assert_eq!(tiles, point_tiles(&points)?);
        assert!(tiles.iter().all(|t| t.len() <= MAX_TILE_POINTS));
        let mut indices: Vec<_> = tiles
            .iter()
            .flatten()
            .map(|p| p.position[1] as usize * 100 + p.position[0] as usize)
            .collect();
        indices.sort_unstable();
        assert_eq!(indices, (0..40_000).collect::<Vec<_>>());
        assert!(
            point_tiles(&vec![points[0]; 20_000])?
                .iter()
                .all(|t| t.len() <= MAX_TILE_POINTS)
        );
        Ok(())
    }
}
