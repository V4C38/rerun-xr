//! Pixel-bounded reduction of a single already-styled source run.
//! Matches pinned re_view_time_series aggregation.rs: timeline-anchored buckets,
//! variance follows winning extrema; Average pools variances; MinMaxAverage is
//! the midpoint of extrema (not the arithmetic mean of the observations).
use anyhow::{Result, ensure};
use rerun_xr_protocol::series::Series;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum Aggregation {
    Off = 1,
    Average = 2,
    Max = 3,
    Min = 4,
    MinMax = 5,
    MinMaxAverage = 6,
}
impl TryFrom<u8> for Aggregation {
    type Error = anyhow::Error;
    fn try_from(value: u8) -> Result<Self> {
        Ok(match value {
            1 => Self::Off,
            2 => Self::Average,
            3 => Self::Max,
            4 => Self::Min,
            5 => Self::MinMax,
            6 => Self::MinMaxAverage,
            _ => anyhow::bail!("Unknown plot aggregation policy"),
        })
    }
}
#[derive(Clone, Copy, Debug)]
pub struct Sample {
    pub time: i64,
    pub value: f64,
    pub variance: Option<f64>,
    pub break_before: bool,
}

/// Output retains a min/max envelope and a distinct aggregate trace. Only finite
/// source values reach SERS; NaN/Inf/clears break adjacent trace connections.
/// Hard byte/sample admission fails atomically rather than changing authored Off.
pub fn reduce(
    id: u32,
    samples: &[Sample],
    window: [i64; 2],
    pixels: u32,
    policy: Aggregation,
) -> Result<Series> {
    ensure!(
        window[0] <= window[1] && (1..=4096).contains(&pixels),
        "Invalid plot window"
    );
    ensure!(
        samples.len() <= 1_000_000 && samples.windows(2).all(|s| s[0].time <= s[1].time),
        "Invalid or excessive plot source rows"
    );
    let mut out = Series {
        series_idx: id,
        times: vec![],
        values: Some(vec![]),
        min: vec![],
        max: vec![],
        band: None,
        breaks: Some(vec![]),
    };
    let has_band = samples.iter().any(|s| s.variance.is_some());
    if has_band {
        out.band = Some((vec![], vec![]));
    }
    let span = window[1] as i128 - window[0] as i128;
    let width = ((span + pixels as i128 - 1) / pixels as i128).max(1);
    let mut begin = 0;
    let mut broken = true;
    while begin < samples.len() {
        let first = samples[begin];
        if first.time < window[0] || first.time > window[1] {
            begin += 1;
            continue;
        }
        if !finite(first) {
            broken = true;
            begin += 1;
            continue;
        }
        let bucket = (first.time as i128).div_euclid(width);
        let mut end = begin + 1;
        if policy != Aggregation::Off {
            while end < samples.len() {
                let sample = samples[end];
                if sample.time > window[1]
                    || sample.break_before
                    || !finite(sample)
                    || (sample.time as i128).div_euclid(width) != bucket
                {
                    break;
                }
                end += 1;
            }
        }
        let run = &samples[begin..end];
        let mut min = first;
        let mut max = first;
        let mut mean = 0.;
        let mut variance = 0.;
        for sample in run {
            if sample.value < min.value {
                min = *sample;
            }
            if sample.value > max.value {
                max = *sample;
            }
            // Online averaging avoids overflowing when finite source values have
            // large magnitude; rendering has a separately explicit f32 boundary.
            mean += sample.value / run.len() as f64;
            variance += valid_variance(*sample) / run.len() as f64;
        }
        let gap = broken || first.break_before;
        match policy {
            Aggregation::Off => push(
                &mut out,
                first.time,
                first.value,
                first.value,
                first.value,
                valid_variance(first),
                gap,
            )?,
            Aggregation::Average => push(
                &mut out, first.time, mean, min.value, max.value, variance, gap,
            )?,
            Aggregation::Min => push(
                &mut out,
                first.time,
                min.value,
                min.value,
                max.value,
                valid_variance(min),
                gap,
            )?,
            Aggregation::Max => push(
                &mut out,
                first.time,
                max.value,
                min.value,
                max.value,
                valid_variance(max),
                gap,
            )?,
            Aggregation::MinMax => {
                push(
                    &mut out,
                    first.time,
                    min.value,
                    min.value,
                    max.value,
                    valid_variance(min),
                    gap,
                )?;
                if run.len() > 1 {
                    push(
                        &mut out,
                        first.time,
                        max.value,
                        min.value,
                        max.value,
                        valid_variance(max),
                        false,
                    )?;
                }
            }
            Aggregation::MinMaxAverage => push(
                &mut out,
                first.time,
                min.value / 2. + max.value / 2.,
                min.value,
                max.value,
                valid_variance(min) / 2. + valid_variance(max) / 2.,
                gap,
            )?,
        }
        broken = false;
        begin = end;
    }
    if let Some(first) = out.times.first_mut() {
        *first = samples
            .iter()
            .find(|s| s.time >= window[0] && s.time <= window[1] && finite(**s))
            .unwrap()
            .time;
    }
    if let Some(last) = out.times.last_mut() {
        *last = samples
            .iter()
            .rev()
            .find(|s| s.time >= window[0] && s.time <= window[1] && finite(**s))
            .unwrap()
            .time;
    }
    ensure!(
        out.times.len() <= 65_536,
        "Authored plot policy exceeds 65536 visible samples; narrow the window"
    );
    Ok(out)
}
fn finite(sample: Sample) -> bool {
    sample.value.is_finite() && (sample.value as f32).is_finite()
}
fn valid_variance(sample: Sample) -> f64 {
    sample
        .variance
        .filter(|v| v.is_finite() && *v >= 0.)
        .unwrap_or(0.)
}
fn push(
    out: &mut Series,
    t: i64,
    value: f64,
    min: f64,
    max: f64,
    variance: f64,
    gap: bool,
) -> Result<()> {
    ensure!(
        out.times.len() < 65_536,
        "Authored plot policy exceeds 65536 visible samples; narrow the window"
    );
    let values = [value, min, max];
    ensure!(
        values
            .iter()
            .all(|v| v.is_finite() && (*v as f32).is_finite()),
        "Plot aggregate is outside finite display range"
    );
    let sigma = variance.sqrt();
    let low = value - sigma;
    let high = value + sigma;
    if out.band.is_some() {
        ensure!(
            low.is_finite()
                && high.is_finite()
                && (low as f32).is_finite()
                && (high as f32).is_finite(),
            "Measurement uncertainty exceeds finite display range"
        );
    }
    out.times.push(t);
    out.values.as_mut().unwrap().push(value as f32);
    out.min.push(min as f32);
    out.max.push(max as f32);
    out.breaks.as_mut().unwrap().push(gap);
    if let Some((lo, hi)) = &mut out.band {
        lo.push(low as f32);
        hi.push(high as f32);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample(t: i64, v: f64, var: f64) -> Sample {
        Sample {
            time: t,
            value: v,
            variance: Some(var),
            break_before: false,
        }
    }
    #[test]
    fn variance_pools_before_square_root_and_midpoint_is_extrema_not_mean() -> Result<()> {
        let samples = [sample(0, 0., 4.), sample(1, 10., 16.), sample(2, 10., 100.)];
        let average = reduce(1, &samples, [0, 100], 1, Aggregation::Average)?;
        assert!((average.values.unwrap()[0] - 20. / 3.).abs() < 1e-6);
        let mean = 20_f64 / 3.;
        let sigma = 40_f64.sqrt();
        let band = average.band.unwrap();
        assert!((band.0[0] as f64 - (mean - sigma)).abs() < 1e-5);
        let midpoint = reduce(1, &samples, [0, 100], 1, Aggregation::MinMaxAverage)?;
        assert_eq!(midpoint.values, Some(vec![5.]));
        assert_eq!(midpoint.min, vec![0.]);
        assert_eq!(midpoint.max, vec![10.]);
        let band = midpoint.band.unwrap();
        assert!((band.0[0] - (5. - 10_f32.sqrt())).abs() < 1e-6);
        Ok(())
    }
    #[test]
    fn exact_nanosecond_buckets_negative_time_and_pan_stability() -> Result<()> {
        let t = 1_800_000_000_000_000_000;
        let rows = [
            sample(t, 1., 0.),
            sample(t + 1, 7., 0.),
            sample(t + 4, -2., 0.),
            sample(t + 5, 4., 0.),
        ];
        let a = reduce(1, &rows, [t, t + 8], 4, Aggregation::MinMaxAverage)?;
        let b = reduce(1, &rows, [t - 2, t + 6], 4, Aggregation::MinMaxAverage)?;
        assert_eq!(a.values, b.values);
        assert_eq!(a.values, Some(vec![4., 1.]));
        let negative = reduce(
            2,
            &[sample(-2, 1., 0.), sample(-1, 3., 0.), sample(0, 9., 0.)],
            [-2, 2],
            2,
            Aggregation::Average,
        )?;
        assert_eq!(negative.values, Some(vec![2., 9.]));
        Ok(())
    }
    #[test]
    fn gaps_break_inside_bucket_and_off_never_silently_aggregates() -> Result<()> {
        let mut rows = [
            sample(0, 1., 0.),
            sample(1, f64::NAN, 0.),
            sample(2, 3., 0.),
            sample(3, 4., 0.),
        ];
        rows[3].break_before = true;
        let result = reduce(1, &rows, [0, 10], 1, Aggregation::Average)?;
        assert_eq!(result.values, Some(vec![1., 3., 4.]));
        assert_eq!(result.breaks, Some(vec![true, true, true]));
        let off = reduce(
            1,
            &[sample(0, 1., 0.), sample(1, 3., 0.)],
            [0, 10],
            1,
            Aggregation::Off,
        )?;
        assert_eq!(off.values, Some(vec![1., 3.]));
        Ok(())
    }
}
