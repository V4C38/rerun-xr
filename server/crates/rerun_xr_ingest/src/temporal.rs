//! Recorded update navigation; cached once per recording/timeline by the session.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath, TimeInt};
use re_sdk_types::archetypes;
use serde::Serialize;
use std::collections::BTreeSet;
#[derive(Debug, Serialize)]
pub struct ImageActivity {
    pub path: String,
    pub ranges: Vec<[i64; 2]>,
    pub sample_count: usize,
}
/// Split on gaps longer than one second (or 30 sequence ticks); endpoints are exact source times.
fn activity_ranges(times: &[i64], gap: i64) -> Vec<[i64; 2]> {
    let mut result: Vec<[i64; 2]> = Vec::new();
    for &time in times {
        if let Some(last) = result.last_mut()
            && time as i128 - last[1] as i128 <= gap as i128
        {
            last[1] = time;
            continue;
        }
        result.push([time, time]);
    }
    result
}
impl StoreHub {
    pub fn image_timestamps(&self, store: &str, timeline: &str, path: &str) -> Result<Vec<i64>> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(store) {
            let keys = [
                archetypes::Image::descriptor_buffer().component,
                archetypes::EncodedImage::descriptor_blob().component,
            ]
            .into_iter()
            .map(|component| crate::paging::index::TimeKey {
                store: store.into(),
                entity: path.into(),
                timeline: timeline.into(),
                component: format!("{}#nonempty", component),
            })
            .collect::<Vec<_>>();
            return match scope.index.union(&keys, &scope.ticket)? {
                Some(times) => {
                    ensure!(
                        times.len() <= 2_000_000,
                        "Image timestamp cache limit exceeded"
                    );
                    Ok(times.iter().copied().collect())
                }
                None => Ok(Vec::new()),
            };
        }
        let query = RangeQuery::new(name, AbsoluteTimeRange::EVERYTHING);
        let engine = recording.db.storage_engine();
        let mut times = BTreeSet::new();
        for component in [
            archetypes::Image::descriptor_buffer().component,
            archetypes::EncodedImage::descriptor_blob().component,
        ] {
            for chunk in engine
                .store()
                .range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &query,
                    &EntityPath::from(path),
                    component,
                )
                .chunks
            {
                for ((time, _), span) in chunk
                    .iter_component_indices(name, component)
                    .zip(chunk.iter_component_offsets(component))
                {
                    if time != TimeInt::STATIC && !span.is_empty() {
                        times.insert(time.as_i64());
                        ensure!(
                            times.len() <= 2_000_000,
                            "Image timestamp cache limit exceeded"
                        );
                    }
                }
            }
        }
        Ok(times.into_iter().collect())
    }
    pub fn image_activity(&self, store: &str, timeline: &str) -> Result<Vec<ImageActivity>> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let info = self
            .timeline_info(store)?
            .into_iter()
            .find(|t| t.name == timeline)
            .context("Unknown timeline")?;
        let mut activity = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            let times = self.image_timestamps(store, timeline, &path.to_string())?;
            if !times.is_empty() {
                activity.push(ImageActivity {
                    path: path.to_string(),
                    ranges: activity_ranges(
                        &times,
                        if info.time_type == "temporal" {
                            1_000_000_000
                        } else {
                            30
                        },
                    ),
                    sample_count: times.len(),
                });
            }
        }
        Ok(activity)
    }

    /// Strict previous/next source update, including sparse timelines, through upstream index semantics.
    pub fn step_recorded(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        direction: i32,
    ) -> Result<Option<i64>> {
        ensure!(
            direction == -1 || direction == 1,
            "Step direction must be -1 or 1"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(store) {
            return scope.index.neighbor(
                &crate::paging::index::TimeKey::timeline(store, timeline),
                cursor,
                direction,
                &scope.ticket,
            );
        }

        Ok(if direction < 0 {
            recording
                .db
                .prev_time_on_timeline(&name, TimeInt::new_temporal(cursor))
        } else {
            recording
                .db
                .next_time_on_timeline(&name, TimeInt::new_temporal(cursor))
        }
        .map(|t| t.as_i64()))
    }
    /// Build bounded deduplicated navigation markers once, never on every playback frame.
    pub fn recorded_times(&self, store: &str, timeline: &str, limit: usize) -> Result<Vec<i64>> {
        ensure!(
            (1..=2_000_000).contains(&limit),
            "Recorded time cache limit invalid"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(store) {
            let key = crate::paging::index::TimeKey::rows(store, timeline);
            let mut times = Vec::new();
            scope.index.rows(&key, &scope.ticket, |row| {
                if times.last() != Some(&row.time) {
                    ensure!(
                        times.len() < limit,
                        "Recorded time cache exceeds limit; use indexed step navigation"
                    );
                    times.push(row.time);
                }
                Ok(())
            })?;
            return Ok(times);
        }
        let mut times = BTreeSet::new();
        for chunk in recording.db.storage_engine().store().physical_chunks() {
            for (time, _) in chunk.iter_indices(&name) {
                if time != TimeInt::STATIC {
                    times.insert(time.as_i64());
                    ensure!(
                        times.len() <= limit,
                        "Recorded time cache exceeds limit; use indexed step navigation"
                    );
                }
            }
        }
        Ok(times.into_iter().collect())
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn image_activity_clusters_preserve_large_i64_gaps() {
        let t = 1_800_000_000_000_000_001;
        assert_eq!(
            activity_ranges(
                &[t, t + 1, t + 5_000_000_000, t + 5_000_000_001],
                1_000_000_000
            ),
            vec![[t, t + 1], [t + 5_000_000_000, t + 5_000_000_001]]
        );
        assert!(activity_ranges(&[], 1).is_empty());
    }
    #[test]
    #[ignore = "requires authentic external Go2 recording"]
    fn actual_go2_camera_activity() -> Result<()> {
        let mut hub = crate::open_rrd(std::path::Path::new(
            "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd",
        ))?;
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let info = hub
            .timeline_info(&store)?
            .into_iter()
            .find(|t| t.name == "log_time")
            .unwrap();
        let times = hub.image_timestamps(&store, "log_time", "/world/color_image")?;
        let interval = [
            info.range[1] - 45_000_000_000,
            info.range[1] - 15_000_000_000,
        ];
        let count = times
            .iter()
            .filter(|t| **t >= interval[0] && **t <= interval[1])
            .count();
        eprintln!(
            "AUTHENTIC CAMERA requested interval {interval:?}: {count} source frames; total={} first={:?} last={:?}",
            times.len(),
            times.first(),
            times.last()
        );
        let activity = hub.image_activity(&store, "log_time")?;
        eprintln!("ACTIVITY {}", serde_json::to_string(&activity)?);
        let mut best = (0, 0, 0);
        let mut start = 0;
        for end in 0..times.len() {
            while times[end] as i128 - times[start] as i128 > 30_000_000_000 {
                start += 1;
            }
            if end - start + 1 > best.0 {
                best = (end - start + 1, times[start], times[end]);
            }
        }
        eprintln!("DENSE 30s {:?}", best);
        let images = hub.images_at(
            &store,
            "log_time",
            *times.last().unwrap(),
            10,
            921600,
            &Default::default(),
        )?;
        for image in images {
            if image.path == "/world/color_image" {
                eprintln!(
                    "CAMERA DIMENSIONS {:?} sample_time={}",
                    image.source_resolution, image.sample_time
                );
            }
        }
        assert_eq!(
            count, 0,
            "The late recording interval must remain an explicit source camera gap"
        );
        assert_eq!(best, (433, 1792330141198356000, 1792330171198033000));
        Ok(())
    }
    #[test]
    fn source_updates_are_strict_sorted_and_deduplicated() -> Result<()> {
        let mut hub = StoreHub::default();
        for msg in crate::deterministic_fixture()? {
            hub.ingest(&msg)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        assert_eq!(hub.recorded_times(&store, "frame", 100)?, vec![0, 10, 20]);
        assert_eq!(hub.step_recorded(&store, "frame", 0, 1)?, Some(10));
        assert_eq!(hub.step_recorded(&store, "frame", 19, -1)?, Some(10));
        assert_eq!(hub.step_recorded(&store, "frame", 20, 1)?, None);
        assert!(hub.recorded_times(&store, "frame", 2).is_err());
        Ok(())
    }
}
