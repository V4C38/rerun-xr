//! Shared deterministic sampling, including presence and Clear lifetime boundaries.
use crate::Recording;
use anyhow::Result;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::archetypes;
use re_types_core::ComponentIdentifier;
use std::collections::BTreeSet;

thread_local! {static LIVE_LATEST:std::cell::Cell<bool>=const {std::cell::Cell::new(false)};}
/// Synchronous only. An RAII guard restores recorded sampling on success, error and panic.
pub(crate) fn with_latest<T>(operation: impl FnOnce() -> anyhow::Result<T>) -> anyhow::Result<T> {
    struct Restore(bool);
    impl Drop for Restore {
        fn drop(&mut self) {
            LIVE_LATEST.set(self.0);
        }
    }
    let _restore = Restore(LIVE_LATEST.replace(true));
    operation()
}

/// Shared by data/style-driven image and per-instance pose samplers too.
pub(crate) fn is_latest() -> bool {
    LIVE_LATEST.get()
}
pub(crate) fn sample_time(cursor: i64, cap: u32, source_hz: f64, temporal: bool) -> Result<i64> {
    anyhow::ensure!((1..=30).contains(&cap), "Sampling cap must be1..30Hz");
    if is_latest() {
        Ok(cursor)
    } else if temporal {
        rerun_xr_scene::temporal_sample(cursor, cap, source_hz)
    } else if source_hz > cap as f64 {
        rerun_xr_scene::sequence_sample(cursor, cap, 30)
    } else {
        Ok(cursor)
    }
}

/// Recorded diagnostics describe the full source; live diagnostics use the trailing two seconds.
pub(crate) fn source_rate(
    times: &BTreeSet<i64>,
    cursor: i64,
    temporal: bool,
    static_data: bool,
) -> f64 {
    if static_data {
        return 0.0;
    }
    let window = if temporal { 2_000_000_000 } else { 60 };
    let recent = if is_latest() {
        times
            .range(cursor.saturating_sub(window)..=cursor)
            .copied()
            .collect::<Vec<_>>()
    } else {
        times.iter().copied().collect::<Vec<_>>()
    };
    if recent.len() < 2 {
        return 0.0;
    }
    let duration = (recent[recent.len() - 1] as i128 - recent[0] as i128) as f64;
    (recent.len() - 1) as f64 / duration * if temporal { 1e9 } else { 30.0 }
}

pub(crate) struct SamplingQuery {
    pub timeline: TimelineName,
    pub cursor: i64,
    pub cap: u32,
    pub temporal: bool,
}
pub(crate) struct Sample {
    pub time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
}
pub(crate) fn sample(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
    component: ComponentIdentifier,
) -> Result<Option<Sample>> {
    let SamplingQuery {
        timeline: name,
        cursor: time,
        cap,
        temporal,
    } = *request;
    let query = LatestAtQuery::new(name, time);
    let at_cursor = recording.db.latest_at(&query, path, [component]);
    if at_cursor
        .component_batch_raw(component)
        .is_none_or(|array| array.is_empty())
    {
        return Ok(None);
    }
    let static_data = at_cursor
        .get(component)
        .and_then(|chunk| chunk.index(Some(&name)))
        .is_some_and(|(t, _)| t == TimeInt::STATIC);
    let times: BTreeSet<i64> = recording
        .db
        .storage_engine()
        .store()
        .physical_chunks()
        .filter(|chunk| chunk.entity_path() == path)
        .flat_map(|chunk| {
            chunk
                .iter_component_indices(name, component)
                .map(|(t, _)| t)
        })
        .filter(|t| *t != TimeInt::STATIC)
        .map(|t| t.as_i64())
        .collect();
    let source_hz = source_rate(&times, time, temporal, static_data);
    let mut sample_time = sample_time(time, cap, source_hz, temporal)?;
    if let Some(&first) = times
        .first()
        .filter(|&&first| first > sample_time && first <= time)
    {
        // Presence starts at the first row, even before the first complete rate-grid cell.
        sample_time = first;
    }
    if sample_time < time {
        let cursor_query = LatestAtQuery::new(name, time);
        // Rerun applies clears in its query cache. Sampling an older time must not bypass
        // a clear at the real cursor or reuse a sample from the previous entity lifetime.
        let clear_component = archetypes::Clear::descriptor_is_recursive().component;
        let mut ancestor = Some(path.clone());
        let mut clear_time = None::<i64>;
        while let Some(current) = ancestor {
            let clear = recording
                .db
                .latest_at(&cursor_query, &current, [clear_component]);
            let recursive = clear
                .component_batch::<re_types_core::components::ClearIsRecursive>(clear_component)
                .is_some_and(|values| {
                    values.first().is_some_and(|v| {
                        *v == re_types_core::components::ClearIsRecursive(true.into())
                    })
                });
            if (current == *path || recursive)
                && let Some((t, _)) = clear
                    .get(clear_component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                && t != TimeInt::STATIC
                && t.as_i64() > sample_time
            {
                clear_time = Some(clear_time.map_or(t.as_i64(), |old| old.max(t.as_i64())));
            }
            ancestor = current.parent();
        }
        if let Some(cleared_at) = clear_time {
            let first_after_clear = times.range(cleared_at..=time).find(|&&candidate| {
                recording
                    .db
                    .latest_at(&LatestAtQuery::new(name, candidate), path, [component])
                    .component_batch_raw(component)
                    .is_some_and(|array| !array.is_empty())
            });
            let Some(&first_after_clear) = first_after_clear else {
                return Ok(None);
            };
            sample_time = first_after_clear;
        }
    }
    if sample_time < time
        && recording
            .db
            .latest_at(&LatestAtQuery::new(name, sample_time), path, [component])
            .component_batch_raw(component)
            .is_none_or(|values| values.is_empty())
    {
        // A clear can precede the grid boundary while its restart follows it.
        // Actual-cursor presence is already known; start this lifetime at its first
        // available component row instead of querying an empty grid cell.
        let Some(&first_visible) = times.range(sample_time..=time).find(|&&candidate| {
            recording
                .db
                .latest_at(&LatestAtQuery::new(name, candidate), path, [component])
                .component_batch_raw(component)
                .is_some_and(|values| !values.is_empty())
        }) else {
            return Ok(None);
        };
        sample_time = first_visible;
    }
    Ok(Some(Sample {
        time: sample_time,
        source_hz,
        delivered_hz: source_hz.min(cap as f64),
    }))
}

#[cfg(test)]
mod rate_tests {
    use super::*;
    #[test]
    fn live_rate_uses_trailing_two_seconds_and_excludes_future_rows() -> Result<()> {
        let times = [
            0,
            1_000_000_000,
            8_000_000_000,
            8_250_000_000,
            8_500_000_000,
            8_750_000_000,
            9_000_000_000,
            20_000_000_000,
        ]
        .into_iter()
        .collect();
        assert_eq!(
            with_latest(|| Ok(source_rate(&times, 9_000_000_000, true, false)))?,
            4.0
        );
        assert_eq!(
            with_latest(|| Ok(source_rate(&times, 19_000_000_000, true, false)))?,
            0.0
        );
        assert_eq!(source_rate(&times, 9_000_000_000, true, false), 0.35);
        assert_eq!(
            with_latest(|| Ok(source_rate(&times, 9_000_000_000, true, true)))?,
            0.0
        );
        Ok(())
    }
}
