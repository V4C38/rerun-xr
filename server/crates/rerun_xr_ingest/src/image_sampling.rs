//! Image/overlay sampling: union of encoded data/style/annotation drivers.
//! Primary presence and shared Clear lifetime behavior remain authoritative.
use crate::Recording;
use anyhow::Result;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::archetypes;
use re_types_core::ComponentIdentifier;

use crate::sampling::{Sample, SamplingQuery};
pub(crate) fn sample_driven(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
    component: ComponentIdentifier,
    drivers: &[(EntityPath, ComponentIdentifier)],
) -> Result<Option<Sample>> {
    let SamplingQuery {
        rate_class: class,
        timeline: name,
        cursor: time,
        cap,
        temporal,
    } = *request;
    let class_cap = cap;
    let cap = crate::sampling::entity_cap(path, cap, class);
    let query = LatestAtQuery::new(name, time);
    let at_cursor = recording.db.latest_at(&query, path, [component]);
    if at_cursor
        .component_batch_raw(component)
        .is_none_or(|array| array.is_empty())
    {
        return Ok(None);
    }
    let mut active_drivers = Vec::new();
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
        active_drivers.push((driver_path.clone(), *driver_component));
    }
    let times = recording.component_times_union(name, &active_drivers)?;
    let static_data = times.is_empty();
    let source_hz = crate::sampling::source_rate(&times, time, temporal, static_data);
    let mut sample_time =
        crate::sampling::sample_time_for(path, time, class_cap, class, source_hz, temporal)?;
    sample_time = crate::sampling::include_recorded_endpoint(
        recording,
        name,
        time,
        sample_time,
        times.last().copied(),
    );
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

#[cfg(test)]
mod live_sampling_tests {
    use super::*;
    #[test]
    fn recorded_image_driver_includes_irregular_endpoint() -> Result<()> {
        let (rec, mem) = re_sdk::RecordingStreamBuilder::new("image-final-source").memory()?;
        for frame in (0..=789).step_by(3).chain(std::iter::once(790)) {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/image",
                &archetypes::Image::from_rgb24(vec![(frame % 256) as u8, 20, 30], [1, 1]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in mem.take() {
            hub.ingest(&message)?;
        }
        let (_, recording) = hub.recordings().find(|(id, _)| id.is_recording()).unwrap();
        let path = EntityPath::from("/image");
        let component = archetypes::Image::descriptor_buffer().component;
        for (cursor, expected) in [(788, 786), (789, 789), (790, 790), (791, 791), (788, 786)] {
            let request = SamplingQuery {
                rate_class: "images",
                timeline: TimelineName::from_static_str("frame"),
                cursor,
                cap: 10,
                temporal: false,
            };
            assert_eq!(
                sample_driven(recording, &request, &path, component, &[])?
                    .unwrap()
                    .time,
                expected
            );
        }
        Ok(())
    }

    #[test]
    fn live_image_driver_scope_selects_latest_and_restores_replay_grid_with_clears() -> Result<()> {
        let (rec, mem) = re_sdk::RecordingStreamBuilder::new("live_image_driver").memory()?;
        for frame in 0..=17 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/image",
                &archetypes::Image::from_rgb24(vec![frame as u8, 20, 30], [1, 1]),
            )?;
        }
        rec.set_time_sequence("frame", 18);
        rec.log("/image", &archetypes::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in mem.take() {
            hub.ingest(&message)?;
        }
        let (_, recording) = hub.recordings().find(|(id, _)| id.is_recording()).unwrap();
        let name = TimelineName::from_static_str("frame");
        let path = EntityPath::from("/image");
        let component = archetypes::Image::descriptor_buffer().component;
        let request = SamplingQuery {
            rate_class: "images",
            timeline: name,
            cursor: 17,
            cap: 5,
            temporal: false,
        };
        assert_eq!(
            sample_driven(recording, &request, &path, component, &[])?
                .unwrap()
                .time,
            12
        );
        let latest = crate::live::with_latest_samples(|| {
            sample_driven(recording, &request, &path, component, &[])
        })?
        .unwrap();
        assert_eq!(latest.time, 17);
        assert_eq!(latest.delivered_hz, 5.);
        assert_eq!(
            sample_driven(recording, &request, &path, component, &[])?
                .unwrap()
                .time,
            12
        );
        let cleared = SamplingQuery {
            cursor: 18,
            ..request
        };
        assert!(
            crate::live::with_latest_samples(|| sample_driven(
                recording,
                &cleared,
                &path,
                component,
                &[]
            ))?
            .is_none()
        );
        Ok(())
    }
}
