//! Image/overlay sampling: union of encoded data/style/annotation drivers.
//! Primary presence and shared Clear lifetime behavior remain authoritative.
use crate::Recording;
use anyhow::Result;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::archetypes;
use re_types_core::ComponentIdentifier;
use std::collections::BTreeSet;

use crate::sampling::{Sample, SamplingQuery};
pub(crate) fn sample_driven(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
    component: ComponentIdentifier,
    drivers: &[(EntityPath, ComponentIdentifier)],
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
    let mut times = BTreeSet::new();
    for (driver_path, driver_component) in drivers
        .iter()
        .chain(std::iter::once(&(path.clone(), component)))
    {
        let latest = recording
            .db
            .latest_at(&query, driver_path, [*driver_component]);
        if latest
            .get(*driver_component)
            .and_then(|chunk| chunk.index(Some(&name)))
            .is_some_and(|(time, _)| time == TimeInt::STATIC)
        {
            continue;
        }
        for chunk in recording
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.entity_path() == driver_path)
        {
            times.extend(
                chunk
                    .iter_component_indices(name, *driver_component)
                    .map(|(time, _)| time)
                    .filter(|time| *time != TimeInt::STATIC)
                    .map(|time| time.as_i64()),
            );
        }
    }
    let static_data = times.is_empty();
    let source_hz = if static_data || times.len() < 2 {
        0.0
    } else {
        let duration = (*times.last().unwrap() as i128 - *times.first().unwrap() as i128) as f64;
        (times.len() - 1) as f64 / duration * if temporal { 1e9 } else { 30.0 }
    };
    let mut sample_time = if temporal {
        rerun_xr_scene::temporal_sample(time, cap, source_hz)?
    } else if source_hz > cap as f64 {
        rerun_xr_scene::sequence_sample(time, cap, 30)?
    } else {
        time
    };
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

/// Nearest context can change across sampled time. Include ancestor drivers up
/// to a static shadow, including known future rows before their first value.
pub(crate) fn annotation_drivers(
    recording: &Recording,
    query: &LatestAtQuery,
    name: TimelineName,
    path: &EntityPath,
    drivers: &mut Vec<(EntityPath, ComponentIdentifier)>,
) {
    let component = archetypes::AnnotationContext::descriptor_context().component;
    let mut ancestor = Some(path.clone());
    while let Some(path) = ancestor {
        drivers.push((path.clone(), component));
        if recording
            .db
            .latest_at(query, &path, [component])
            .get(component)
            .and_then(|chunk| chunk.index(Some(&name)))
            .is_some_and(|(time, _)| time == TimeInt::STATIC)
        {
            break;
        }
        ancestor = path.parent();
    }
}
