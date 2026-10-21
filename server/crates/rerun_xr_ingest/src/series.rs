//! Visible-window scalar extraction through the upstream indexed range path.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath, TimeInt};
use re_sdk_types::archetypes;
use rerun_xr_protocol::series::{Series, SeriesTile};
use std::collections::BTreeMap;

impl StoreHub {
    /// Indexed scalar source extent, independent from unrelated entities and long recording gaps.
    pub fn series_time_range(
        &self,
        store: &str,
        timeline: &str,
        paths: &[(u32, String)],
    ) -> Result<Option<[i64; 2]>> {
        ensure!(paths.len() <= 64, "Too many plot paths");
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let query = RangeQuery::new(name, AbsoluteTimeRange::EVERYTHING);
        let component = archetypes::Scalars::descriptor_scalars().component;
        let engine = recording.db.storage_engine();
        let mut result: Option<[i64; 2]> = None;
        for (_, path) in paths {
            for chunk in engine
                .store()
                .range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &query,
                    &EntityPath::from(path.as_str()),
                    component,
                )
                .chunks
            {
                if let Some(column) = chunk.timelines().get(&name)
                    && let Some(range) = column
                        .time_range_per_component(chunk.components())
                        .get(&component)
                {
                    let lo = range.min().as_i64();
                    let hi = range.max().as_i64();
                    result = Some(result.map_or([lo, hi], |r| [r[0].min(lo), r[1].max(hi)]));
                }
            }
        }
        Ok(result)
    }

    pub fn series_window(
        &self,
        store: &str,
        timeline: &str,
        paths: &[(u32, String)],
        window: [i64; 2],
        pixels: u32,
        view_id: u32,
    ) -> Result<SeriesTile> {
        ensure!(window[0] <= window[1], "Reversed plot window");
        ensure!(
            (1..=4096).contains(&pixels) && paths.len() <= 64,
            "Plot allocation limit exceeded"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown plot timeline")?;
        let query = RangeQuery::new(name, AbsoluteTimeRange::new(window[0], window[1]));
        let component = archetypes::Scalars::descriptor_scalars().component;
        let engine = recording.db.storage_engine();
        let mut series = Vec::with_capacity(paths.len());
        for (id, path) in paths {
            // Upstream selects only intersecting indexed chunks and enforces static precedence.
            let result = engine.store().range_relevant_chunks(
                ChunkTrackingMode::Report,
                &query,
                &EntityPath::from(path.as_str()),
                component,
            );
            let mut rows = BTreeMap::new();
            for chunk in result.chunks {
                let chunk = chunk.range(&query, component);
                for ((time, row), values) in chunk
                    .iter_component_indices(name, component)
                    .zip(chunk.iter_slices::<f64>(component))
                {
                    // Multiple rows at an identical timestamp use the greatest upstream RowId.
                    let t = if time == TimeInt::STATIC {
                        window[0]
                    } else {
                        time.as_i64()
                    };
                    if rows.get(&t).is_none_or(|(previous, _)| row > *previous) {
                        ensure!(
                            rows.len() < 1_000_000 || rows.contains_key(&t),
                            "Visible plot window exceeds scalar limit"
                        );
                        rows.insert(
                            t,
                            (
                                row,
                                values
                                    .first()
                                    .copied()
                                    .filter(|v| v.is_finite() && (*v as f32).is_finite()),
                            ),
                        );
                    }
                }
            }
            ensure!(
                rows.len() <= 1_000_000,
                "Visible plot source window exceeds one million scalar rows"
            );
            // Clear events live on the entity or any recursively cleared ancestor.
            let clear_component = archetypes::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(EntityPath::from(path.as_str()));
            while let Some(current) = ancestor {
                let clears = engine.store().range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &query,
                    &current,
                    clear_component,
                );
                for chunk in clears.chunks {
                    let chunk = chunk.range(&query, clear_component);
                    for ((time, row), recursive) in chunk
                        .iter_component_indices(name, clear_component)
                        .zip(chunk.iter_slices::<bool>(clear_component))
                    {
                        if time != TimeInt::STATIC
                            && (current == EntityPath::from(path.as_str())
                                || recursive.iter().next() == Some(true))
                        {
                            let t = time.as_i64();
                            if rows.get(&t).is_none_or(|(previous, _)| row > *previous) {
                                rows.insert(t, (row, None));
                            }
                        }
                    }
                }
                ancestor = current.parent();
            }
            let samples = rows.into_iter().map(|(t, (_, v))| (t, v));
            series.push(reduce(*id, samples, window, pixels));
        }
        let tile = SeriesTile { view_id, series };
        tile.encode()?; // Validate the replacement transaction before publishing it.
        Ok(tile)
    }
}

/// At most one finite min/max envelope per occupied pixel. Empty/nonfinite rows break traces.
pub fn reduce(
    id: u32,
    samples: impl IntoIterator<Item = (i64, Option<f64>)>,
    window: [i64; 2],
    pixels: u32,
) -> Series {
    let mut out = Series {
        series_idx: id,
        values: None,
        times: vec![],
        min: vec![],
        max: vec![],
        band: None,
        breaks: Some(vec![]),
    };
    let span = (window[1] as i128 - window[0] as i128).max(1);
    let mut previous_bucket = None;
    let mut broken = true;
    for (time, value) in samples {
        if time < window[0] || time > window[1] {
            continue;
        }
        let Some(value) = value.filter(|v| v.is_finite() && (*v as f32).is_finite()) else {
            broken = true;
            continue;
        };
        let bucket =
            (((time as i128 - window[0] as i128) * pixels as i128 / span) as u32).min(pixels - 1);
        if previous_bucket == Some(bucket) {
            let last = out.min.len() - 1;
            if bucket == pixels - 1 {
                out.times[last] = time;
            }
            out.min[last] = out.min[last].min(value as f32);
            out.max[last] = out.max[last].max(value as f32);
            // A gap inside one pixel cannot be resolved; draw its envelope without joining peers.
            if broken {
                out.breaks.as_mut().unwrap()[last] = true;
            }
        } else {
            out.times.push(time);
            out.min.push(value as f32);
            out.max.push(value as f32);
            out.breaks.as_mut().unwrap().push(broken);
        }
        previous_bucket = Some(bucket);
        broken = false;
    }
    out
}

/// Synthetic scalar recording for protocol/session regressions; never demo evidence.
pub fn fixture(label: &str) -> Result<Vec<re_log_msg::LogMsg>> {
    let (stream, storage) =
        re_sdk::RecordingStreamBuilder::new(re_log_types::ApplicationId::try_new(label)?)
            .memory()?;
    for time in [0, 10, 20] {
        stream.set_time_sequence("frame", time);
        stream.log("plots/odom/x", &archetypes::Scalars::new([time as f64]))?;
        stream.log(
            "world/points",
            &archetypes::Points3D::new([[time as f32, 0., 0.]]),
        )?;
    }
    stream.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reduction_retains_extrema_precision_and_gaps() {
        let t = 1_800_000_000_000_000_000i64;
        let s = reduce(
            7,
            [
                (t, Some(3.)),
                (t + 1, Some(-9.)),
                (t + 2, Some(50.)),
                (t + 3, None),
                (t + 8, Some(2.)),
                (t + 10, Some(7.)),
            ],
            [t, t + 10],
            5,
        );
        assert_eq!(s.times, vec![t, t + 2, t + 10]);
        assert_eq!(s.min, vec![-9., 50., 2.]);
        assert_eq!(s.breaks, Some(vec![true, false, true]));
        assert!(s.times.len() <= 5);
    }
    #[test]
    fn no_nonfinite_samples_and_empty_window() {
        let s = reduce(1, [(0, Some(f64::NAN)), (1, None)], [0, 1], 2);
        assert!(s.times.is_empty());
    }
    #[test]
    fn upstream_repeated_rows_clear_and_static_precedence() -> Result<()> {
        let (stream, storage) = re_sdk::RecordingStreamBuilder::new("series_rows").memory()?;
        stream.set_time_sequence("frame", 0);
        stream.log("plots/x", &archetypes::Scalars::new([1.]))?;
        stream.set_time_sequence("frame", 1);
        stream.log("plots/x", &archetypes::Scalars::new([3.]))?;
        stream.log("plots/x", &archetypes::Scalars::new([9.]))?;
        stream.set_time_sequence("frame", 2);
        stream.log("plots", &archetypes::Clear::recursive())?;
        stream.set_time_sequence("frame", 3);
        stream.log("plots/x", &archetypes::Scalars::new([5.]))?;
        stream.log_static("static/x", &archetypes::Scalars::new([42.]))?;
        stream.log("static/x", &archetypes::Scalars::new([-10.]))?;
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
        let paths = vec![(7, "plots/x".into()), (8, "static/x".into())];
        let tile = hub.series_window(&store, "frame", &paths, [0, 3], 4, 1)?;
        assert_eq!(
            hub.series_time_range(&store, "frame", &paths[..1])?,
            Some([0, 3])
        );
        assert_eq!(tile.series[0].min, vec![1., 9., 5.]);
        assert_eq!(tile.series[0].breaks, Some(vec![true, false, true]));
        assert_eq!(tile.series[1].min, vec![42.]);
        let reverse = hub.series_window(&store, "frame", &paths, [0, 1], 4, 1)?;
        assert_eq!(reverse.series[0].min, vec![1., 9.]);
        assert!(
            hub.series_window(&store, "frame", &paths, [1, 0], 4, 1)
                .is_err()
        );
        Ok(())
    }
    #[test]
    #[ignore = "requires external authentic Go2 recording"]
    fn real_go2_all_four_channels_early_middle_late() -> Result<()> {
        let (hub, _) = crate::source::load(
            "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd",
            std::time::Duration::from_secs(120),
            false,
        )?;
        let catalog = hub.catalog();
        let store = &catalog.iter().find(|s| s.recording).unwrap().store_id;
        let info = hub.timeline_info(store)?;
        let timeline = info.iter().find(|t| t.name == "log_time").unwrap();
        let paths: Vec<_> = [
            "/plots/odom/x",
            "/plots/odom/y",
            "/plots/cmd_vel/linear_x",
            "/plots/cmd_vel/angular_z",
        ]
        .iter()
        .enumerate()
        .map(|(i, p)| (i as u32, p.to_string()))
        .collect();
        let full = hub.series_window(store, &timeline.name, &paths, timeline.range, 1024, 4)?;
        for s in &full.series {
            assert!(
                !s.times.is_empty(),
                "missing recorded channel {}",
                s.series_idx
            );
        }
        // Independent physical source inventory verifies extrema without the range/reducer path.
        let (_, recording) = hub
            .recordings()
            .find(|(id, _)| id.to_string() == *store)
            .unwrap();
        let component = archetypes::Scalars::descriptor_scalars().component;
        for (index, path) in &paths {
            let mut low = f32::INFINITY;
            let mut high = f32::NEG_INFINITY;
            let mut count = 0;
            for chunk in recording
                .db
                .storage_engine()
                .store()
                .physical_chunks()
                .filter(|c| c.entity_path() == &EntityPath::from(path.as_str()))
            {
                for values in chunk.iter_slices::<f64>(component) {
                    for value in values {
                        if value.is_finite() {
                            low = low.min(*value as f32);
                            high = high.max(*value as f32);
                            count += 1;
                        }
                    }
                }
            }
            let delivered = &full.series[*index as usize];
            assert_eq!(
                delivered.min.iter().copied().fold(f32::INFINITY, f32::min),
                low
            );
            assert_eq!(
                delivered
                    .max
                    .iter()
                    .copied()
                    .fold(f32::NEG_INFINITY, f32::max),
                high
            );
            eprintln!(
                "recorded {path}: {count} source scalars, range [{low},{high}], {} displayed envelopes",
                delivered.times.len()
            );
        }
        for fraction in [0i128, 1, 2] {
            let span = timeline.range[1] as i128 - timeline.range[0] as i128;
            let start = timeline.range[0] as i128 + span * fraction / 3;
            let end = (start + span / 3).min(timeline.range[1] as i128);
            let tile = hub.series_window(
                store,
                &timeline.name,
                &paths,
                [start as i64, end as i64],
                512,
                4,
            )?;
            for s in tile.series {
                assert!(s.times.len() <= 512);
                assert!(
                    s.times
                        .iter()
                        .all(|t| *t >= start as i64 && *t <= end as i64)
                );
            }
        }
        Ok(())
    }
}
