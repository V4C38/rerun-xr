//! Exact inverse sampling boundaries. Static sentinels must be filtered by the caller.
use anyhow::{Result, ensure};

fn ceil_div(value: i128, divisor: i128) -> i128 {
    value.div_euclid(divisor) + i128::from(value.rem_euclid(divisor) != 0)
}

/// Earliest integer cursor whose nested-floor temporal grid includes `source`.
/// None means the boundary is above the representable source clock range.
pub fn temporal_boundary(source: i64, hz: u32) -> Result<Option<i64>> {
    ensure!(hz > 0 && hz <= 1_000_000_000, "Invalid temporal rate cap");
    let h = i128::from(hz);
    let boundary = ceil_div(
        ceil_div(i128::from(source) * h, 1_000_000_000) * 1_000_000_000,
        h,
    );
    Ok(i64::try_from(boundary).ok())
}

/// Sequence sampling uses ceil(playback_hz / cap_hz) original sequence ticks.
pub fn sequence_boundary(source: i64, stride: u64) -> Result<Option<i64>> {
    ensure!(stride > 0, "Invalid sequence sampling stride");
    let stride = i128::from(stride);
    Ok(i64::try_from(ceil_div(i128::from(source), stride) * stride).ok())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inverse_grid_is_minimal_including_negative_times() -> Result<()> {
        // Independent forward evaluation of both nested floors, with small units.
        for units in 1_i128..=35 {
            for h in 1_i128..=35 {
                for source in -35_i128..=35 {
                    let candidate = ceil_div(ceil_div(source * h, units) * units, h);
                    let sample = |t: i128| {
                        (t * h)
                            .div_euclid(units)
                            .checked_mul(units)
                            .unwrap()
                            .div_euclid(h)
                    };
                    assert!(sample(candidate) >= source);
                    assert!(sample(candidate - 1) < source);
                }
            }
        }
        assert_eq!(temporal_boundary(333_333_333, 3)?, Some(333_333_334));
        assert_eq!(temporal_boundary(-333_333_333, 3)?, Some(0));
        assert_eq!(temporal_boundary(i64::MAX, 3)?, None);
        assert_eq!(temporal_boundary(i64::MIN, 1_000_000_000)?, Some(i64::MIN));
        assert_eq!(sequence_boundary(-5, 3)?, Some(-3));
        assert_eq!(sequence_boundary(i64::MAX, 2)?, None);
        assert!(temporal_boundary(0, 0).is_err());
        assert!(sequence_boundary(0, 0).is_err());
        Ok(())
    }
}
