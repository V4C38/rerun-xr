//! Exact source timestamps independent of resident geometry. Paged indices map
//! eight bytes per distinct timestamp rather than allocating BTreeSet nodes.
#[cfg(feature = "paging")]
use std::ops::Bound;
use std::{collections::BTreeSet, ops::RangeBounds, sync::Arc};
pub struct SourceTimes {
    storage: Storage,
    lease: Option<Arc<dyn Send + Sync>>,
    #[cfg(feature = "paging")]
    bytes: u64,
}
enum Storage {
    Physical(BTreeSet<i64>),
    #[cfg(feature = "paging")]
    Mapped(memmap2::Mmap),
}
pub enum TimeIter<'a> {
    Physical(std::collections::btree_set::Iter<'a, i64>),
    Range(std::collections::btree_set::Range<'a, i64>),
    Slice(std::slice::Iter<'a, i64>),
}
impl<'a> Iterator for TimeIter<'a> {
    type Item = &'a i64;
    fn next(&mut self) -> Option<Self::Item> {
        match self {
            Self::Physical(i) => i.next(),
            Self::Range(i) => i.next(),
            Self::Slice(i) => i.next(),
        }
    }
    fn size_hint(&self) -> (usize, Option<usize>) {
        match self {
            Self::Physical(i) => i.size_hint(),
            Self::Range(i) => i.size_hint(),
            Self::Slice(i) => i.size_hint(),
        }
    }
}
impl DoubleEndedIterator for TimeIter<'_> {
    fn next_back(&mut self) -> Option<Self::Item> {
        match self {
            Self::Physical(i) => i.next_back(),
            Self::Range(i) => i.next_back(),
            Self::Slice(i) => i.next_back(),
        }
    }
}
impl SourceTimes {
    pub(crate) fn physical(values: BTreeSet<i64>) -> Self {
        Self {
            storage: Storage::Physical(values),
            lease: None,
            #[cfg(feature = "paging")]
            bytes: 0,
        }
    }
    #[cfg(feature = "paging")]
    pub(crate) fn mapped(
        file: &std::fs::File,
        lease: Arc<dyn Send + Sync>,
        bytes: u64,
    ) -> anyhow::Result<Self> {
        anyhow::ensure!(
            cfg!(target_endian = "little"),
            "Paged time indices require a little-endian host"
        );
        // Cache files are immutable after atomic publication and never resized by
        // this process. Offset0 is page aligned; all i64 bit patterns are valid.
        let map = unsafe { memmap2::MmapOptions::new().map(file)? };
        anyhow::ensure!(
            map.len() % 8 == 0 && map.as_ptr().align_offset(std::mem::align_of::<i64>()) == 0,
            "Unaligned compact time index"
        );
        Ok(Self {
            storage: Storage::Mapped(map),
            lease: Some(lease),
            bytes,
        })
    }
    #[cfg(feature = "paging")]
    pub(crate) fn resident_bytes(&self) -> u64 {
        self.bytes
    }
    pub fn is_paged(&self) -> bool {
        self.lease.is_some()
    }
    #[cfg(feature = "paging")]
    fn mapped_values(map: &memmap2::Mmap) -> &[i64] {
        // Constructor checked alignment, length and native endianness.
        unsafe { std::slice::from_raw_parts(map.as_ptr().cast::<i64>(), map.len() / 8) }
    }
    pub fn len(&self) -> usize {
        match &self.storage {
            Storage::Physical(v) => v.len(),
            #[cfg(feature = "paging")]
            Storage::Mapped(v) => v.len() / 8,
        }
    }
    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }
    pub fn first(&self) -> Option<&i64> {
        match &self.storage {
            Storage::Physical(v) => v.first(),
            #[cfg(feature = "paging")]
            Storage::Mapped(v) => Self::mapped_values(v).first(),
        }
    }
    pub fn last(&self) -> Option<&i64> {
        match &self.storage {
            Storage::Physical(v) => v.last(),
            #[cfg(feature = "paging")]
            Storage::Mapped(v) => Self::mapped_values(v).last(),
        }
    }
    pub fn iter(&self) -> TimeIter<'_> {
        match &self.storage {
            Storage::Physical(v) => TimeIter::Physical(v.iter()),
            #[cfg(feature = "paging")]
            Storage::Mapped(v) => TimeIter::Slice(Self::mapped_values(v).iter()),
        }
    }
    pub fn range<R: RangeBounds<i64>>(&self, range: R) -> TimeIter<'_> {
        match &self.storage {
            Storage::Physical(v) => TimeIter::Range(v.range(range)),
            #[cfg(feature = "paging")]
            Storage::Mapped(map) => {
                let values = Self::mapped_values(map);
                let lo = match range.start_bound() {
                    Bound::Unbounded => 0,
                    Bound::Included(value) => values.partition_point(|v| v < value),
                    Bound::Excluded(value) => values.partition_point(|v| v <= value),
                };
                let hi = match range.end_bound() {
                    Bound::Unbounded => values.len(),
                    Bound::Included(value) => values.partition_point(|v| v <= value),
                    Bound::Excluded(value) => values.partition_point(|v| v < value),
                };
                TimeIter::Slice(values[lo..hi.max(lo)].iter())
            }
        }
    }
}
/// Statistics needed for sampling; recorded mode never copies the full source
/// timestamp array. Live mode asks only its bounded trailing update window.
pub(crate) trait TimeStats {
    fn all_stats(&self) -> (usize, Option<i64>, Option<i64>);
    fn window_stats(&self, lo: i64, hi: i64) -> (usize, Option<i64>, Option<i64>);
}
impl TimeStats for BTreeSet<i64> {
    fn all_stats(&self) -> (usize, Option<i64>, Option<i64>) {
        (self.len(), self.first().copied(), self.last().copied())
    }
    fn window_stats(&self, lo: i64, hi: i64) -> (usize, Option<i64>, Option<i64>) {
        let mut rows = self.range(lo..=hi);
        let first = rows.next().copied();
        let last = rows.next_back().copied().or(first);
        let count = if first.is_none() {
            0
        } else if last == first {
            1
        } else {
            2 + rows.count()
        };
        (count, first, last)
    }
}
impl TimeStats for SourceTimes {
    fn all_stats(&self) -> (usize, Option<i64>, Option<i64>) {
        (self.len(), self.first().copied(), self.last().copied())
    }
    fn window_stats(&self, lo: i64, hi: i64) -> (usize, Option<i64>, Option<i64>) {
        let mut rows = self.range(lo..=hi);
        let first = rows.next().copied();
        let last = rows.next_back().copied().or(first);
        let count = if first.is_none() {
            0
        } else if last == first {
            1
        } else {
            2 + rows.count()
        };
        (count, first, last)
    }
}
impl<T: TimeStats> TimeStats for Arc<T> {
    fn all_stats(&self) -> (usize, Option<i64>, Option<i64>) {
        self.as_ref().all_stats()
    }
    fn window_stats(&self, lo: i64, hi: i64) -> (usize, Option<i64>, Option<i64>) {
        self.as_ref().window_stats(lo, hi)
    }
}
