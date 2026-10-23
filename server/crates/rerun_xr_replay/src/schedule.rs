//! Streaming conservative event schedules. Each mapping is monotone, so a small merge replaces
//! a recording-wide candidate set or a dense timer grid across source gaps.
use crate::temporal::{sequence_boundary, temporal_boundary};
use anyhow::{Result, ensure};
use std::collections::BTreeSet;

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
pub enum Sampling {
    Temporal(u32),
    Sequence(u64),
}
impl Sampling {
    fn boundary(self, source: i64) -> Result<Option<i64>> {
        match self {
            Self::Temporal(hz) => temporal_boundary(source, hz),
            Self::Sequence(stride) => sequence_boundary(source, stride),
        }
    }
}

struct Stream<I> {
    source: I,
    sampling: Option<Sampling>,
    previous: Option<i64>,
    next: Option<i64>,
    exhausted: bool,
}

/// The factory must open independent iterators over the same immutable, sorted source union.
/// A paged index or a temporary i64 file can supply it without materializing source times.
/// Include every applicable cap, even when a particular source falls below it; raw source
/// candidates preserve uncapped/first-appearance/current-cursor behavior.
pub fn candidates<I: Iterator<Item = Result<i64>>>(
    range: [i64; 2],
    sampling: impl IntoIterator<Item = Sampling>,
    mut open: impl FnMut() -> Result<I>,
) -> Result<Candidates<I>> {
    ensure!(range[0] <= range[1], "Invalid candidate range");
    let sampling: BTreeSet<_> = sampling.into_iter().collect();
    ensure!(sampling.len() <= 64, "Too many sampling families");
    for policy in &sampling {
        policy.boundary(0)?;
    }
    let mut streams = Vec::with_capacity(sampling.len() + 1);
    for policy in std::iter::once(None).chain(sampling.into_iter().map(Some)) {
        streams.push(Stream {
            source: open()?,
            sampling: policy,
            previous: None,
            next: None,
            exhausted: false,
        });
    }
    Ok(Candidates {
        streams,
        range,
        last: None,
        failed: false,
    })
}

pub struct Candidates<I> {
    streams: Vec<Stream<I>>,
    range: [i64; 2],
    last: Option<i64>,
    failed: bool,
}
impl<I: Iterator<Item = Result<i64>>> Candidates<I> {
    fn advance(&mut self) -> Result<Option<i64>> {
        for stream in &mut self.streams {
            while stream.next.is_none() && !stream.exhausted {
                let Some(time) = stream.source.next() else {
                    stream.exhausted = true;
                    break;
                };
                let time = time?;
                ensure!(
                    stream.previous.is_none_or(|p| p <= time),
                    "Unsorted source union"
                );
                stream.previous = Some(time);
                if time == i64::MIN {
                    continue;
                } // Upstream static sentinel is not a clock event.
                let time = match stream.sampling {
                    Some(policy) => policy.boundary(time)?,
                    None => Some(time),
                };
                if let Some(time) = time
                    && time >= self.range[0]
                    && time <= self.range[1]
                    && self.last.is_none_or(|last| time > last)
                {
                    stream.next = Some(time);
                }
            }
        }
        let next = self
            .streams
            .iter()
            .filter_map(|s| s.next)
            .chain(
                self.range
                    .into_iter()
                    .filter(|t| self.last.is_none_or(|last| *t > last)),
            )
            .min();
        if let Some(next) = next {
            for stream in &mut self.streams {
                if stream.next == Some(next) {
                    stream.next = None;
                }
            }
            self.last = Some(next);
        }
        Ok(next)
    }
}
impl<I: Iterator<Item = Result<i64>>> Iterator for Candidates<I> {
    type Item = Result<i64>;
    fn next(&mut self) -> Option<Self::Item> {
        if self.failed {
            return None;
        }
        match self.advance() {
            Ok(time) => time.map(Ok),
            Err(error) => {
                self.failed = true;
                Some(Err(error))
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn collect(range: [i64; 2], source: &[i64], sampling: &[Sampling]) -> Result<Vec<i64>> {
        candidates(range, sampling.iter().copied(), || {
            Ok(source.iter().copied().map(Ok))
        })?
        .collect()
    }

    #[test]
    fn sparse_full_clock_range_has_no_dense_ticks() -> Result<()> {
        let source = [i64::MIN, -333_333_333, 0, 333_333_333, i64::MAX];
        assert_eq!(
            collect([i64::MIN, i64::MAX], &source, &[Sampling::Temporal(3)])?,
            [
                i64::MIN,
                -333_333_333,
                0,
                333_333_333,
                333_333_334,
                i64::MAX
            ]
        );
        assert_eq!(collect([0, 7], &[], &[])?, [0, 7]);
        assert_eq!(collect([5, 5], &[], &[])?, [5]);
        Ok(())
    }

    #[test]
    fn candidates_cover_independent_forward_sampling_and_current_cursor_changes() -> Result<()> {
        // Every change of latest-at(q(t)), presence(t), or latest-at(t) must be a candidate.
        for bits in 0_u32..256 {
            let source: Vec<i64> = (0..8)
                .filter(|i| bits & (1 << i) != 0)
                .map(|i| i - 4)
                .collect();
            for stride in 1..=7 {
                let times = collect([-10, 10], &source, &[Sampling::Sequence(stride)])?;
                let latest = |t| source.iter().copied().rfind(|s| *s <= t);
                let state = |t: i64| {
                    (
                        latest(t),
                        latest(t.div_euclid(stride as i64) * stride as i64),
                    )
                };
                for t in -9..=10 {
                    if state(t) != state(t - 1) {
                        assert!(times.contains(&t), "{source:?} {stride} {t}");
                    }
                }
            }
        }
        // A pre-range source row may first become sampled inside the exported interval.
        assert_eq!(
            collect([4, 10], &[3, 3, 9], &[Sampling::Sequence(5)])?,
            [4, 5, 9, 10]
        );
        Ok(())
    }

    #[test]
    fn invalid_source_or_policy_fails_and_terminates() -> Result<()> {
        assert!(collect([2, 1], &[], &[]).is_err());
        assert!(collect([0, 10], &[], &[Sampling::Temporal(0)]).is_err());
        let mut stream = candidates([0, 10], [], || Ok([Ok(2), Ok(1)].into_iter()))?;
        assert_eq!(stream.next().unwrap()?, 0);
        assert_eq!(stream.next().unwrap()?, 2);
        assert!(stream.next().unwrap().is_err());
        assert!(stream.next().is_none());
        Ok(())
    }
}
