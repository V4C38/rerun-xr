//! Pinned left-edge/width bar geometry and bounded per-pixel extrema admission.
pub(crate) mod source;
use anyhow::{Result, ensure};
use serde::Serialize;
pub use source::{BarStyleOverride, Chart};
pub const MAX_SOURCE_BARS: usize = 1_000_000;
pub const MAX_PIXELS: usize = 1024;
#[derive(Clone, Copy, Debug, Serialize, PartialEq)]
pub struct Bar {
    pub source_index: u32,
    pub left: f64,
    pub width: f64,
    pub value: f64,
}
impl Bar {
    pub fn center(self) -> f64 {
        self.left + self.width * 0.5
    }
    pub fn bounds(self) -> [f64; 2] {
        [
            self.left.min(self.left + self.width),
            self.left.max(self.left + self.width),
        ]
    }
    pub fn valid(self) -> bool {
        self.left.is_finite()
            && self.width.is_finite()
            && self.value.is_finite()
            && self.center().is_finite()
            && (self.left + self.width).is_finite()
    }
}
#[derive(Clone, Debug, Serialize)]
pub struct Bucket {
    pub pixel: u32,
    pub minimum: u32,
    pub maximum: u32,
    pub source_bars: u32,
}
#[derive(Clone, Debug, Serialize)]
pub struct ReducedBars {
    pub bars: Vec<Bar>,
    pub buckets: Vec<Bucket>,
    pub source_count: usize,
    pub invalid_count: usize,
    pub pixel_budget: usize,
    pub density_method: &'static str,
}
#[derive(Clone, Copy, Default)]
struct Extrema {
    min: Option<Bar>,
    max: Option<Bar>,
    count: u32,
}
impl Extrema {
    fn include(&mut self, bar: Bar) {
        self.count += 1;
        if self.min.is_none_or(|value| {
            bar.value < value.value
                || bar.value == value.value && bar.source_index < value.source_index
        }) {
            self.min = Some(bar);
        }
        if self.max.is_none_or(|value| {
            bar.value > value.value
                || bar.value == value.value && bar.source_index < value.source_index
        }) {
            self.max = Some(bar);
        }
    }
    fn combine(&mut self, other: Self) {
        self.count += other.count;
        for value in [other.min, other.max].into_iter().flatten() {
            if self.min.is_none_or(|old| {
                value.value < old.value
                    || value.value == old.value && value.source_index < old.source_index
            }) {
                self.min = Some(value);
            }
            if self.max.is_none_or(|old| {
                value.value > old.value
                    || value.value == old.value && value.source_index < old.source_index
            }) {
                self.max = Some(value);
            }
        }
    }
}
fn update(
    tree: &mut [Extrema],
    node: usize,
    lo: usize,
    hi: usize,
    start: usize,
    end: usize,
    bar: Bar,
) {
    if start <= lo && hi <= end {
        tree[node].include(bar);
        return;
    }
    let mid = (lo + hi) / 2;
    if start <= mid {
        update(tree, node * 2, lo, mid, start, end, bar);
    }
    if end > mid {
        update(tree, node * 2 + 1, mid + 1, hi, start, end, bar);
    }
}
fn leaves(
    tree: &[Extrema],
    node: usize,
    lo: usize,
    hi: usize,
    mut inherited: Extrema,
    out: &mut [Extrema],
) {
    inherited.combine(tree[node]);
    if lo == hi {
        out[lo] = inherited;
        return;
    }
    let mid = (lo + hi) / 2;
    leaves(tree, node * 2, lo, mid, inherited, out);
    leaves(tree, node * 2 + 1, mid + 1, hi, inherited, out);
}
/// Streaming range updates avoid O(source-bars * pixels) work for overlapping
/// wide bins. No complete converted vector is allocated for a large tensor.
pub fn reduce(
    source: impl IntoIterator<Item = Bar>,
    source_count: usize,
    window: [f64; 2],
    pixels: usize,
) -> Result<ReducedBars> {
    ensure!(
        source_count <= MAX_SOURCE_BARS,
        "Bar source exceeds bounded vector limit"
    );
    ensure!(
        (1..=MAX_PIXELS).contains(&pixels),
        "Bar pixel bound exceeded"
    );
    ensure!(
        window.iter().all(|v| v.is_finite())
            && window[0] < window[1]
            && (window[1] - window[0]).is_finite(),
        "Invalid bar X window"
    );
    let keep_original = source_count <= MAX_PIXELS && source_count <= pixels * 2;
    let mut result = ReducedBars {
        bars: Vec::new(),
        buckets: Vec::new(),
        source_count,
        invalid_count: 0,
        pixel_budget: pixels,
        density_method: if keep_original {
            "all original bars"
        } else {
            "visible pixel minimum/maximum"
        },
    };
    let mut count = 0usize;
    let mut tree = vec![Extrema::default(); pixels * 4];
    for bar in source {
        ensure!(
            count < source_count,
            "Bar iterator exceeds declared source length"
        );
        ensure!(
            bar.source_index as usize == count,
            "Bar source index must preserve original vector order"
        );
        count += 1;
        if !bar.valid() {
            result.invalid_count += 1;
            continue;
        }
        let [left, right] = bar.bounds();
        if right < window[0] || left > window[1] {
            continue;
        }
        if keep_original {
            result.bars.push(bar);
            continue;
        }
        let pixel = |value: f64| {
            (((value - window[0]) / (window[1] - window[0]) * pixels as f64)
                .floor()
                .clamp(0., (pixels - 1) as f64)) as usize
        };
        update(
            &mut tree,
            1,
            0,
            pixels - 1,
            pixel(left.max(window[0])),
            pixel(right.min(window[1])),
            bar,
        );
    }
    ensure!(
        count == source_count,
        "Bar vector cardinality differs from declared source"
    );
    if keep_original {
        return Ok(result);
    }
    let mut output = vec![Extrema::default(); pixels];
    leaves(&tree, 1, 0, pixels - 1, Extrema::default(), &mut output);
    let mut records = std::collections::BTreeMap::new();
    for (pixel, bucket) in output.into_iter().enumerate() {
        if let (Some(minimum), Some(maximum)) = (bucket.min, bucket.max) {
            records.insert(minimum.source_index, minimum);
            records.insert(maximum.source_index, maximum);
            result.buckets.push(Bucket {
                pixel: pixel as u32,
                minimum: minimum.source_index,
                maximum: maximum.source_index,
                source_bars: bucket.count,
            });
        }
    }
    result.bars = records.into_values().collect();
    Ok(result)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn source_left_edges_widths_negative_values_and_invalid_entries_are_preserved() -> Result<()> {
        let values = [
            Bar {
                source_index: 0,
                left: 10.,
                width: 2.,
                value: -3.,
            },
            Bar {
                source_index: 1,
                left: 0.,
                width: -1.,
                value: 4.,
            },
            Bar {
                source_index: 2,
                left: 1.,
                width: 1.,
                value: f64::NAN,
            },
        ];
        let got = reduce(values, 3, [-2., 20.], 100)?;
        assert_eq!(got.bars, values[..2]);
        assert_eq!(got.bars[0].center(), 11.);
        assert_eq!(got.invalid_count, 1);
        Ok(())
    }
    #[test]
    fn overlapping_million_source_bins_are_bounded_and_extrema_keep_original_indices() -> Result<()>
    {
        let values = (0..MAX_SOURCE_BARS).map(|i| Bar {
            source_index: i as u32,
            left: -1.,
            width: 4.,
            value: i as f64 - 500_000.,
        });
        let got = reduce(values, MAX_SOURCE_BARS, [0., 1.], 1024)?;
        assert_eq!(got.bars.len(), 2);
        assert_eq!(got.buckets.len(), 1024);
        assert!(
            got.buckets.iter().all(|bin| bin.minimum == 0
                && bin.maximum == 999_999
                && bin.source_bars == 1_000_000)
        );
        Ok(())
    }
    #[test]
    fn arbitrary_order_and_pixel_extrema_match_independent_small_reference() -> Result<()> {
        let values = (0..2050u32)
            .map(|i| Bar {
                source_index: i,
                left: ((i * 37) % 100) as f64 / 10.,
                width: 0.1 + (i % 3) as f64 / 10.,
                value: ((i * 13) % 71) as f64 - 35.,
            })
            .collect::<Vec<_>>();
        let got = reduce(values.iter().copied(), values.len(), [0., 10.], 100)?;
        for bin in &got.buckets {
            let expected = values
                .iter()
                .filter(|bar| {
                    let b = bar.bounds();
                    let a = ((b[0] / 10. * 100.).floor().clamp(0., 99.)) as u32;
                    let z = ((b[1] / 10. * 100.).floor().clamp(0., 99.)) as u32;
                    a <= bin.pixel && bin.pixel <= z
                })
                .collect::<Vec<_>>();
            let minimum = expected
                .iter()
                .min_by(|a, b| {
                    a.value
                        .total_cmp(&b.value)
                        .then(a.source_index.cmp(&b.source_index))
                })
                .unwrap();
            let maximum = expected
                .iter()
                .max_by(|a, b| {
                    a.value
                        .total_cmp(&b.value)
                        .then(b.source_index.cmp(&a.source_index))
                })
                .unwrap();
            assert_eq!(
                (bin.minimum, bin.maximum, bin.source_bars),
                (
                    minimum.source_index,
                    maximum.source_index,
                    expected.len() as u32
                )
            );
        }
        Ok(())
    }
    #[test]
    fn joint_copy_allowance_reduces_even_small_charts_without_losing_extrema() -> Result<()> {
        let values = (0..100u32).map(|i| Bar {
            source_index: i,
            left: 0.0,
            width: 1.0,
            value: i as f64 - 50.0,
        });
        let reduced = reduce(values, 100, [0.0, 1.0], 4)?;
        assert!(reduced.bars.len() <= 8);
        assert_eq!(reduced.pixel_budget, 4);
        assert!(
            reduced
                .buckets
                .iter()
                .all(|b| b.minimum == 0 && b.maximum == 99 && b.source_bars == 100)
        );
        assert_ne!(reduced.density_method, "source");
        Ok(())
    }
}
