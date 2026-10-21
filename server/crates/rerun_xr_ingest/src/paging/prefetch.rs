//! Exact bounded source-time candidates, independent of wall-clock cadence.
use anyhow::{Result, ensure};
use std::collections::BTreeSet;
pub trait UpdateTimes {
    fn empty(&self) -> bool;
    fn forward(&self, lo: i64, hi: i64, limit: usize) -> Vec<i64>;
    fn before(&self, lo: i64, hi: i64, limit: usize) -> Vec<i64>;
    fn has_at_or_before(&self, time: i64) -> bool;
}
macro_rules! update_times {
    ($ty:ty) => {
        impl UpdateTimes for $ty {
            fn empty(&self) -> bool {
                self.is_empty()
            }
            fn forward(&self, lo: i64, hi: i64, limit: usize) -> Vec<i64> {
                self.range(lo..=hi).copied().take(limit).collect()
            }
            fn before(&self, lo: i64, hi: i64, limit: usize) -> Vec<i64> {
                self.range(lo..hi).rev().copied().take(limit).collect()
            }
            fn has_at_or_before(&self, time: i64) -> bool {
                self.range(..=time).next_back().is_some()
            }
        }
    };
}
update_times!(BTreeSet<i64>);
update_times!(crate::source_times::SourceTimes);
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PrefetchMode {
    Paused,
    Playing,
}
#[derive(Debug, Clone, Copy)]
pub struct PrefetchRequest {
    pub cursor: i64,
    pub range: [i64; 2],
    pub temporal: bool,
    pub playback_rate: u32,
    pub cap: u32,
    pub source_hz: f64,
    pub mode: PrefetchMode,
    pub limit: usize,
}
impl PrefetchRequest {
    pub fn window(&self) -> Result<[i64; 2]> {
        ensure!(
            self.range[0] <= self.cursor && self.cursor <= self.range[1],
            "Prefetch cursor outside recording range"
        );
        ensure!(
            (1..=30).contains(&self.cap) && self.playback_rate > 0 && self.playback_rate <= 1000,
            "Invalid prefetch rate"
        );
        ensure!(
            self.source_hz.is_finite() && self.source_hz >= 0. && self.limit <= 256,
            "Invalid prefetch source rate/limit"
        );
        let unit = if self.temporal {
            1_000_000_000_i128
        } else {
            self.playback_rate as i128
        };
        let (lo, hi) = match self.mode {
            PrefetchMode::Paused => (self.cursor as i128 - unit, self.cursor as i128 + unit),
            PrefetchMode::Playing => (self.cursor as i128, self.cursor as i128 + 2 * unit),
        };
        Ok([
            lo.max(self.range[0] as i128) as i64,
            hi.min(self.range[1] as i128) as i64,
        ])
    }
    /// `source_updates` is the complete source index, not currently resident rows.
    /// Low-rate/sparse streams prefetch only real updates; high-rate streams use
    /// the same absolute RateGrid as delivery, preserving content IDs on seeks.
    /// Fractional-rate query cursors use ceil(cell/frequency); the source reader
    /// then selects floor(cell/frequency) exactly once, including negative times.
    pub fn times<T: UpdateTimes>(&self, source_updates: &T) -> Result<Vec<i64>> {
        let [lo, hi] = self.window()?;
        if self.limit == 0 || self.source_hz == 0. || source_updates.empty() {
            return Ok(Vec::new());
        }
        let mut times = BTreeSet::new();
        if self.source_hz <= self.cap as f64 {
            times.extend(
                source_updates
                    .forward(self.cursor, hi, self.limit + 1)
                    .into_iter()
                    .filter(|&t| t != self.cursor)
                    .take(self.limit),
            );
            if self.mode == PrefetchMode::Paused {
                times.extend(source_updates.before(lo, self.cursor, self.limit));
            }
        } else if self.temporal {
            let first = (lo as i128 * self.cap as i128).div_euclid(1_000_000_000);
            let last = (hi as i128 * self.cap as i128).div_euclid(1_000_000_000);
            for cell in first..=last {
                let value = -(-cell * 1_000_000_000).div_euclid(self.cap as i128);
                if value >= lo as i128 && value <= hi as i128 {
                    let time = value as i64;
                    if source_updates.has_at_or_before(time) {
                        times.insert(time);
                    }
                }
            }
        } else {
            let stride = self.playback_rate.div_ceil(self.cap).max(1) as i128;
            for cell in (lo as i128).div_euclid(stride)..=(hi as i128).div_euclid(stride) {
                let value = cell * stride;
                if value >= lo as i128 && value <= hi as i128 {
                    let time = value as i64;
                    if source_updates.has_at_or_before(time) {
                        times.insert(time);
                    }
                }
            }
        }
        times.remove(&self.cursor);
        let mut times = times.into_iter().collect::<Vec<_>>();
        times.sort_by_key(|&time| {
            (
                (time as i128 - self.cursor as i128).abs(),
                time < self.cursor,
                time,
            )
        });
        times.truncate(self.limit);
        Ok(times)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn real_sparse_updates_no_fake_cadence_and_exact_large_timestamps() -> Result<()> {
        let base = 1_800_000_000_000_000_001;
        let source = BTreeSet::from([
            base - 20_000_000_000,
            base - 500_000_003,
            base,
            base + 400_000_007,
            base + 20_000_000_000,
        ]);
        let r = PrefetchRequest {
            cursor: base,
            range: [base - 20_000_000_000, base + 20_000_000_000],
            temporal: true,
            playback_rate: 30,
            cap: 10,
            source_hz: 0.5,
            mode: PrefetchMode::Paused,
            limit: 256,
        };
        assert_eq!(
            r.times(&source)?,
            vec![base + 400_000_007, base - 500_000_003]
        );
        assert_eq!(
            PrefetchRequest {
                mode: PrefetchMode::Playing,
                ..r
            }
            .times(&source)?,
            vec![base + 400_000_007]
        );
        Ok(())
    }
    #[test]
    fn anchored_high_rate_cells_match_delivery_and_boundaries() -> Result<()> {
        for cursor in [
            -1_500_000_001,
            1_800_000_000_000_000_001,
            i64::MAX - 9,
            i64::MIN + 9,
        ] {
            let source = BTreeSet::from([
                cursor.saturating_sub(5_000_000_000),
                cursor,
                cursor.saturating_add(5_000_000_000),
            ]);
            let r = PrefetchRequest {
                cursor,
                range: [i64::MIN, i64::MAX],
                temporal: true,
                playback_rate: 30,
                cap: 7,
                source_hz: 30.,
                mode: PrefetchMode::Paused,
                limit: 8,
            };
            let times = r.times(&source)?;
            assert!(times.len() <= 8);
            for &time in &times {
                assert!(time != cursor);
                assert!((time as i128 - cursor as i128).abs() <= 1_000_000_000);
                let cell = (time as i128 * 7).div_euclid(1_000_000_000);
                let query = -(-cell * 1_000_000_000).div_euclid(7);
                assert_eq!(time as i128, query);
            }
        }
        Ok(())
    }
    #[test]
    fn sequence_ticks_and_static_sources_remain_semantic() -> Result<()> {
        let source: BTreeSet<_> = (0..200).map(i64::from).collect();
        let r = PrefetchRequest {
            cursor: 100,
            range: [0, 199],
            temporal: false,
            playback_rate: 30,
            cap: 10,
            source_hz: 30.,
            mode: PrefetchMode::Playing,
            limit: 4,
        };
        assert_eq!(r.times(&source)?, vec![102, 105, 108, 111]);
        assert!(
            PrefetchRequest { source_hz: 0., ..r }
                .times(&source)?
                .is_empty()
        );
        Ok(())
    }
}
