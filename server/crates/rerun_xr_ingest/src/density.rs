//! Recording-wide density of actual non-static logged rows, independent of view membership.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::ChunkStoreGeneration;
use re_log_types::{TimeInt, TimelineName};
use serde::Serialize;
use std::{
    collections::HashMap,
    sync::{Arc, Mutex},
};

pub const DEFAULT_BINS: usize = 512;
pub const MAX_BINS: usize = 2048;
const MAX_UNIQUE_ROWS: usize = 2_000_000;
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct DensityBin {
    pub t0: i64,
    pub t1: i64,
    pub count: u64,
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct TimelineDensity {
    pub timeline: String,
    pub bins: Vec<DensityBin>,
}
struct Cached {
    generation: ChunkStoreGeneration,
    requested_bins: usize,
    value: Arc<TimelineDensity>,
}
/// At most one bounded snapshot per source timeline; changing requested resolution replaces it.
#[derive(Default, Clone)]
pub(crate) struct DensityCache(Arc<Mutex<HashMap<TimelineName, Cached>>>);

impl DensityCache {
    pub(crate) fn resident_bytes(&self) -> usize {
        self.0
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .values()
            .map(|cached| {
                cached.value.bins.capacity() * std::mem::size_of::<DensityBin>()
                    + cached.value.timeline.capacity()
                    + 128
            })
            .sum()
    }
}

fn empty_bins(range: [i64; 2], requested: usize) -> Result<Vec<DensityBin>> {
    ensure!(
        (1..=MAX_BINS).contains(&requested),
        "Density bin count must be 1..=2048"
    );
    ensure!(range[0] <= range[1], "Reversed density range");
    let span = range[1] as i128 - range[0] as i128 + 1;
    let n = (requested as i128).min(span);
    Ok((0..n)
        .map(|i| DensityBin {
            t0: (range[0] as i128 + span * i / n) as i64,
            t1: (range[0] as i128 + span * (i + 1) / n - 1) as i64,
            count: 0,
        })
        .collect())
}
fn add(bins: &mut [DensityBin], time: i64) -> Result<()> {
    let lo = bins[0].t0;
    let hi = bins.last().unwrap().t1;
    ensure!(
        (lo..=hi).contains(&time),
        "Density timestamp lies outside its recording range"
    );
    let span = hi as i128 - lo as i128 + 1;
    let index = (((time as i128 - lo as i128 + 1) * bins.len() as i128 - 1) / span) as usize;
    bins[index].count = bins[index]
        .count
        .checked_add(1)
        .context("Density count overflow")?;
    Ok(())
}
impl StoreHub {
    pub fn timeline_density(
        &self,
        store: &str,
        timeline: &str,
        requested_bins: usize,
    ) -> Result<Arc<TimelineDensity>> {
        ensure!(
            (1..=MAX_BINS).contains(&requested_bins),
            "Density bin count must be 1..=2048"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        // Density counts recorded rows; a query-only static navigation token has none.
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown density timeline")?;
        let generation = recording.db.generation();
        #[cfg(feature = "paging")]
        let generation = if crate::paging::context::current(store).is_some() {
            ChunkStoreGeneration::default()
        } else {
            generation
        };
        let mut cache = recording
            .density_cache
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Density cache lock poisoned"))?;
        if let Some(cached) = cache.get(&name)
            && cached.generation == generation
            && cached.requested_bins == requested_bins
        {
            return Ok(Arc::clone(&cached.value));
        }
        let range = recording
            .db
            .time_range_for(&name)
            .context("Density timeline has no recorded rows")?;
        let mut bins = empty_bins([range.min().as_i64(), range.max().as_i64()], requested_bins)?;
        // Count globally unique recorded RowIds, not component cells or unique times.
        // Projected chunks may repeat the same row across component columns; those
        // references contribute once. Distinct RowIds at the same timestamp each count.
        #[cfg(feature = "paging")]
        let indexed = if let Some(scope) = crate::paging::context::current(store) {
            scope.index.rows(
                &crate::paging::index::TimeKey::rows(store, timeline),
                &scope.ticket,
                |row| add(&mut bins, row.time),
            )?;
            true
        } else {
            false
        };
        #[cfg(not(feature = "paging"))]
        let indexed = false;
        if !indexed {
            let mut seen = HashMap::new();
            for chunk in recording.db.storage_engine().store().physical_chunks() {
                for (time, row) in chunk.iter_indices(&name) {
                    if time == TimeInt::STATIC {
                        continue;
                    }
                    if let Some(previous) = seen.get(&row) {
                        ensure!(
                            *previous == time.as_i64(),
                            "Projected density row has inconsistent timestamps"
                        );
                    } else {
                        ensure!(
                            seen.len() < MAX_UNIQUE_ROWS,
                            "Density metadata exceeds the bounded two-million-row index"
                        );
                        seen.insert(row, time.as_i64());
                        add(&mut bins, time.as_i64())?;
                    }
                }
            }
        }
        let value = Arc::new(TimelineDensity {
            timeline: timeline.to_owned(),
            bins,
        });
        cache.insert(
            name,
            Cached {
                generation,
                requested_bins,
                value: Arc::clone(&value),
            },
        );
        Ok(value)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_integer_edges_extremes_and_empty_gaps() -> Result<()> {
        let mut bins = empty_bins([i64::MIN + 1, i64::MAX], 3)?;
        assert_eq!(bins.first().unwrap().t0, i64::MIN + 1);
        assert_eq!(bins.last().unwrap().t1, i64::MAX);
        for pair in bins.windows(2) {
            assert_eq!(pair[0].t1 as i128 + 1, pair[1].t0 as i128);
        }
        for index in 0..bins.len() {
            let t = bins[index].t0;
            add(&mut bins, t)?;
        }
        assert_eq!(bins.iter().map(|b| b.count).collect::<Vec<_>>(), [1, 1, 1]);
        let mut bins = empty_bins([0, 9], 3)?;
        for t in [0, 2, 3, 5, 6, 9] {
            add(&mut bins, t)?;
        }
        assert_eq!(bins.iter().map(|b| b.count).collect::<Vec<_>>(), [2, 2, 2]);
        assert_eq!(empty_bins([7, 7], 512)?.len(), 1);
        assert!(empty_bins([0, 1], 0).is_err());
        assert!(empty_bins([1, 0], 2).is_err());
        Ok(())
    }
    #[test]
    fn all_logged_rows_count_and_cache_is_shared_across_queries() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::series::fixture("density_rows")? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let first = hub.timeline_density(&store, "frame", 4)?;
        let second = hub.timeline_density(&store, "frame", 4)?;
        assert!(Arc::ptr_eq(&first, &second));
        assert_eq!(
            first.bins.iter().map(|b| b.count).collect::<Vec<_>>(),
            [2, 0, 2, 2]
        );
        let recording = hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .unwrap()
            .1;
        assert_eq!(
            first.bins.iter().map(|b| b.count).sum::<u64>(),
            recording
                .db
                .num_temporal_rows_on_timeline(&TimelineName::from_static_str("frame"))
        );
        assert!(hub.timeline_density(&store, "missing", 4).is_err());
        Ok(())
    }
    #[test]
    fn projected_components_count_one_row_and_distinct_rowids_still_count() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::series::fixture("density_projected")? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let recording = hub
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store)
            .unwrap()
            .1;
        let row = re_chunk::RowId::new();
        let point = re_log_types::TimePoint::from_iter([(
            re_log_types::Timeline::new_sequence("frame"),
            10,
        )]);
        for chunk in [
            re_chunk::Chunk::builder("projection")
                .with_archetype(
                    row,
                    point.clone(),
                    &re_sdk_types::archetypes::Scalars::new([5.]),
                )
                .build()?,
            re_chunk::Chunk::builder("projection")
                .with_archetype(
                    row,
                    point,
                    &re_sdk_types::archetypes::Points3D::new([[1., 2., 3.]]),
                )
                .build()?,
        ] {
            recording.db.add_chunk(&Arc::new(chunk))?;
        }
        let naive = recording
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .map(|c| {
                c.iter_indices(&TimelineName::from_static_str("frame"))
                    .filter(|(t, _)| *t != TimeInt::STATIC)
                    .count()
            })
            .sum::<usize>();
        let density = hub.timeline_density(&store, "frame", 4)?;
        assert_eq!(
            density.bins.iter().map(|b| b.count).sum::<u64>(),
            7,
            "Six known fixture rows plus one projected record"
        );
        assert!(
            naive > 7,
            "Regression fixture must contain overlapping physical row references"
        );
        Ok(())
    }
    #[test]
    fn repeated_timestamps_and_appends_invalidate_only_cached_snapshot() -> Result<()> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("density_append").memory()?;
        stream.set_time_sequence("frame", 10);
        stream.log("a", &re_sdk_types::archetypes::Scalars::new([1.]))?;
        stream.log("b", &re_sdk_types::archetypes::Scalars::new([2.]))?;
        stream.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let first = hub.timeline_density(&store, "frame", 512)?;
        assert_eq!(first.bins[0].count, 2);
        stream.set_time_sequence("frame", 20);
        stream.log("a", &re_sdk_types::archetypes::Scalars::new([3.]))?;
        stream.flush_blocking()?;
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let grown = hub.timeline_density(&store, "frame", 512)?;
        assert!(!Arc::ptr_eq(&first, &grown));
        assert_eq!(grown.bins.iter().map(|b| b.count).sum::<u64>(), 3);
        assert_eq!(grown.bins.last().unwrap().t1, 20);
        assert_eq!(first.bins[0].count, 2);
        Ok(())
    }
}

#[cfg(test)]
mod real_recording_tests {
    use super::*;
    #[test]
    #[ignore = "requires authentic Go2 recording on external SSD"]
    fn authentic_go2_all_source_density() -> Result<()> {
        let path = "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd";
        let hub = crate::open_rrd(std::path::Path::new(path))?;
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let recording = hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .unwrap()
            .1;
        let mut snapshots = Vec::new();
        for timeline in hub.timeline_info(&store)? {
            let density = hub.timeline_density(&store, &timeline.name, DEFAULT_BINS)?;
            let total = density.bins.iter().map(|b| b.count).sum::<u64>();
            let physical = recording
                .db
                .num_temporal_rows_on_timeline(&TimelineName::try_new(&timeline.name)?);
            assert!(
                total > 2078,
                "Histogram unexpectedly contains only camera frames or fewer rows"
            );
            assert!(total <= physical, "Density duplicated source row records");
            assert_eq!(
                [density.bins[0].t0, density.bins.last().unwrap().t1],
                timeline.range
            );
            assert!(Arc::ptr_eq(
                &density,
                &hub.timeline_density(&store, &timeline.name, DEFAULT_BINS)?
            ));
            eprintln!(
                "AUTHENTIC DENSITY {}: {} unique row records / {} physical references, {} bins, {} nonempty",
                timeline.name,
                total,
                physical,
                density.bins.len(),
                density.bins.iter().filter(|b| b.count > 0).count()
            );
            snapshots.push((*density).clone());
        }
        let root = std::env::var("RERUN_XR_BUILDS")
            .context("Run real-recording evidence through scripts/dev")?;
        let directory = std::path::Path::new(&root).join("m3");
        std::fs::create_dir_all(&directory)?;
        std::fs::write(
            directory.join("go2-timeline-density.json"),
            serde_json::to_vec_pretty(
                &serde_json::json!({"source":path,"count_definition":"unique non-static RowIds across all source entities","timelines":snapshots}),
            )?,
        )?;
        Ok(())
    }
}
