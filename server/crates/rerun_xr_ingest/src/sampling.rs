//! Shared deterministic sampling, including presence and Clear lifetime boundaries.
use crate::Recording;
use anyhow::Result;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::archetypes;
use re_types_core::ComponentIdentifier;
#[cfg(test)]
use std::collections::BTreeSet;

thread_local! {static ENTITY_CAPS:std::cell::RefCell<std::collections::BTreeMap<(String,String),u32>>=const {std::cell::RefCell::new(std::collections::BTreeMap::new())};}
thread_local! {static LIVE_LATEST:std::cell::Cell<bool>=const {std::cell::Cell::new(false)};}
thread_local! {static RETAINED_ROWS:std::cell::RefCell<std::collections::BTreeMap<(String,String),i64>>=const {std::cell::RefCell::new(std::collections::BTreeMap::new())};}
/// Temporary source-row loans for reapplying current local poses to an immutable
/// retained geometry epoch. The transform clock remains independently scoped.
impl crate::StoreHub {
    pub fn with_retained_source_rows<T>(
        &mut self,
        rows: &std::collections::BTreeMap<(String, String), i64>,
        operation: impl FnOnce(&mut Self) -> Result<T>,
    ) -> Result<T> {
        anyhow::ensure!(
            rows.len() <= 65536
                && rows.keys().all(|(path, class)| path.starts_with('/')
                    && path.len() <= 4096
                    && matches!(class.as_str(), "points" | "meshes")),
            "Invalid retained source row scope"
        );
        struct Restore(std::collections::BTreeMap<(String, String), i64>);
        impl Drop for Restore {
            fn drop(&mut self) {
                RETAINED_ROWS.with(|slot| *slot.borrow_mut() = std::mem::take(&mut self.0));
            }
        }
        let _restore = Restore(RETAINED_ROWS.with(|slot| slot.replace(rows.clone())));
        operation(self)
    }
}
fn retained_time(path: &EntityPath, class: &str) -> Option<i64> {
    RETAINED_ROWS.with(|slot| {
        slot.borrow()
            .get(&(path.to_string(), class.to_owned()))
            .copied()
    })
}
/// Synchronous source query scope; nested scopes and unwind restore prior state.
/// Main supplies overrides for exactly the class being extracted, clamped again
/// here by each sampler's current class cap. Static rows retain full precedence.
pub fn with_entity_rate_overrides<T>(
    caps: &std::collections::BTreeMap<(String, String), u32>,
    operation: impl FnOnce() -> Result<T>,
) -> Result<T> {
    anyhow::ensure!(
        caps.iter().all(|((path, class), cap)| path.starts_with('/')
            && path.len() <= 4096
            && valid_class(class)
            && (1..=30).contains(cap)),
        "Invalid entity sampling override"
    );
    struct Restore(std::collections::BTreeMap<(String, String), u32>);
    impl Drop for Restore {
        fn drop(&mut self) {
            ENTITY_CAPS.with(|slot| *slot.borrow_mut() = std::mem::take(&mut self.0));
        }
    }
    let _restore = Restore(ENTITY_CAPS.with(|slot| slot.replace(caps.clone())));
    operation()
}
pub(crate) fn valid_class(class: &str) -> bool {
    matches!(
        class,
        "points"
            | "meshes"
            | "images"
            | "depth"
            | "transforms"
            | "video_transcoded"
            | "splats"
            | "volumes"
            | "graphs"
            | "geo"
    )
}
pub(crate) fn entity_cap(path: &EntityPath, class_cap: u32, class: &str) -> u32 {
    ENTITY_CAPS.with(|slot| {
        slot.borrow()
            .get(&(path.to_string(), class.to_owned()))
            .copied()
            .unwrap_or(class_cap)
            .min(class_cap)
            .max(1)
    })
}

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

pub(crate) fn sample_time_for(
    path: &EntityPath,
    cursor: i64,
    class_cap: u32,
    class: &str,
    source_hz: f64,
    temporal: bool,
) -> Result<i64> {
    let cap = entity_cap(path, class_cap, class);
    // Class-level follow-live delivers newest data on its scheduler. A binding
    // per-source override still needs a stable source grid within that class.
    if is_latest() && cap < class_cap {
        struct Restore(bool);
        impl Drop for Restore {
            fn drop(&mut self) {
                LIVE_LATEST.set(self.0);
            }
        }
        let _restore = Restore(LIVE_LATEST.replace(false));
        sample_time(cursor, cap, source_hz, temporal)
    } else {
        sample_time(cursor, cap, source_hz, temporal)
    }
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

/// Recorded playback closes a final, potentially partial data rate-grid cell.
/// An independent owner ending later cannot retime this component or driver.
/// Live scheduling retains its own latest/override semantics as the store grows.
pub(crate) fn include_recorded_endpoint(
    recording: &Recording,
    timeline: TimelineName,
    cursor: i64,
    sampled: i64,
    last_source: Option<i64>,
) -> i64 {
    if !is_latest()
        && recording.db.time_range_for(&timeline).is_some_and(|range| {
            last_source == Some(range.max().as_i64()) && cursor >= range.max().as_i64()
        })
    {
        cursor
    } else {
        sampled
    }
}

/// Recorded diagnostics describe the full source; live diagnostics use the trailing two seconds.
pub(crate) fn source_rate(
    times: &impl crate::source_times::TimeStats,
    cursor: i64,
    temporal: bool,
    static_data: bool,
) -> f64 {
    if static_data {
        return 0.0;
    }
    let window = if temporal { 2_000_000_000 } else { 60 };
    let (count, first, last) = if is_latest() {
        times.window_stats(cursor.saturating_sub(window), cursor)
    } else {
        times.all_stats()
    };
    if count < 2 {
        return 0.0;
    }
    let duration = (last.expect("multiple timestamps") as i128
        - first.expect("multiple timestamps") as i128) as f64;
    (count - 1) as f64 / duration * if temporal { 1e9 } else { 30.0 }
}

pub(crate) struct SamplingQuery {
    pub rate_class: &'static str,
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
        rate_class: class,
        timeline: name,
        cursor: time,
        cap,
        temporal,
    } = *request;
    if let Some(selected) = retained_time(path, class) {
        anyhow::ensure!(
            selected <= time,
            "Retained geometry cannot come from a future cursor"
        );
        let query = LatestAtQuery::new(name, selected);
        if recording
            .db
            .latest_at(&query, path, [component])
            .component_batch_raw(component)
            .is_none_or(|array| array.is_empty())
        {
            return Ok(None);
        }
        let clear = archetypes::Clear::descriptor_is_recursive().component;
        let mut ancestor = Some(path.clone());
        let current = LatestAtQuery::new(name, time);
        while let Some(parent) = ancestor {
            let value = recording.db.latest_at(&current, &parent, [clear]);
            let recursive = value
                .component_batch::<re_types_core::components::ClearIsRecursive>(clear)
                .is_some_and(|values| values.first().is_some_and(|value| *value.0));
            if (parent == *path || recursive)
                && value
                    .get(clear)
                    .and_then(|chunk| chunk.index(Some(&name)))
                    .is_some_and(|(time, _)| !time.is_static() && time.as_i64() > selected)
            {
                return Ok(None);
            }
            ancestor = parent.parent();
        }
        return Ok(Some(Sample {
            time: selected,
            source_hz: 0.,
            delivered_hz: 0.,
        }));
    }
    let class_cap = cap;
    let cap = entity_cap(path, cap, class);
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
    let times = recording.component_times(name, path, component)?;
    let source_hz = source_rate(&times, time, temporal, static_data);
    let mut sample_time = sample_time_for(path, time, class_cap, class, source_hz, temporal)?;
    sample_time =
        include_recorded_endpoint(recording, name, time, sample_time, times.last().copied());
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
    fn rate_grid_flushes_irregular_final_source_row_and_zero_depth() -> Result<()> {
        let (rec, sink) = re_sdk::RecordingStreamBuilder::new("irregular-final-source").memory()?;
        rec.log_static("/static", &archetypes::Points3D::new([[999., 0., 0.]]))?;
        rec.log_static(
            "/camera",
            &archetypes::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
        )?;
        for frame in (0..=789).step_by(3).chain(std::iter::once(790)) {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/points",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
            let value = if frame == 790 { 0_u16 } else { 1000_u16 };
            rec.log(
                "/camera/depth",
                &archetypes::DepthImage::from_gray16(value.to_le_bytes().repeat(4), [2, 2])
                    .with_meter(1000.),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in sink.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        for (cursor, expected) in [
            (788, 786.),
            (789, 789.),
            (790, 790.),
            (791, 790.),
            (788, 786.),
        ] {
            let (_, points) = hub.points_at(&store, "frame", cursor, 10)?;
            assert_eq!(
                points.iter().find(|p| p.path == "/points").unwrap().points[0].position[0],
                expected
            );
            assert_eq!(
                points.iter().find(|p| p.path == "/static").unwrap().points[0].position[0],
                999.
            );
        }
        for (cursor, positive) in [(789, true), (790, false), (791, false), (789, true)] {
            let cameras =
                hub.cameras_at(&store, "frame", cursor, 10, 76800, &Default::default())?;
            let depth = cameras
                .iter()
                .find_map(|camera| camera.depth.as_ref())
                .expect("zero endpoint remains a valid depth sample");
            assert_eq!(depth.tile.values.iter().any(|&v| v > 0), positive);
        }
        Ok(())
    }

    #[test]
    fn unrelated_owner_endpoint_does_not_resample_the_child_source_clock() -> Result<()> {
        let (rec, sink) = re_sdk::RecordingStreamBuilder::new("independent-owner-tail").memory()?;
        for frame in [0, 15] {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/world/points",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        for frame in 0..30 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/world",
                &archetypes::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        for frame in [0, 29] {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/world/ending",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in sink.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let (_, points) = hub.points_at(&store, "frame", 29, 1)?;
        assert_eq!(
            points
                .iter()
                .find(|p| p.path == "/world/points")
                .unwrap()
                .sample_time,
            0,
            "The independent transform tail must not retime child data"
        );
        assert_eq!(
            points
                .iter()
                .find(|p| p.path == "/world/ending")
                .unwrap()
                .sample_time,
            29
        );
        let retained = std::collections::BTreeMap::from([(
            ("/world/ending".to_owned(), "points".to_owned()),
            0,
        )]);
        hub.with_retained_source_rows(&retained, |hub| {
            let (_, points) = hub.points_at(&store, "frame", 29, 1)?;
            assert_eq!(
                points
                    .iter()
                    .find(|p| p.path == "/world/ending")
                    .unwrap()
                    .sample_time,
                0,
                "A terminal row must not override an explicitly retained geometry epoch"
            );
            Ok(())
        })?;
        Ok(())
    }

    #[test]
    fn growing_live_source_keeps_its_entity_rate_grid_at_each_current_tail() -> Result<()> {
        let (rec, sink) = re_sdk::RecordingStreamBuilder::new("growing-live-source").memory()?;
        let mut hub = crate::StoreHub::default();
        let caps =
            std::collections::BTreeMap::from([(("/points".to_owned(), "points".to_owned()), 2)]);
        for frame in 0..=31_i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/points",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
            rec.flush_blocking()?;
            for message in sink.take() {
                hub.ingest(&message)?;
            }
            let store = hub
                .catalog()
                .into_iter()
                .find(|s| s.recording)
                .unwrap()
                .store_id;
            let (_, points) = with_entity_rate_overrides(&caps, || {
                with_latest(|| hub.points_at(&store, "frame", frame, 10))
            })?;
            assert_eq!(
                points[0].points[0].position[0],
                (frame / 15 * 15) as f32,
                "A growing source tail must not bypass its live per-entity cap"
            );
        }
        Ok(())
    }

    #[test]
    fn temporal_rate_grid_flushes_final_row_without_advancing_earlier_cursors() -> Result<()> {
        let (rec, sink) = re_sdk::RecordingStreamBuilder::new("temporal-final-source").memory()?;
        for frame in 0..=31_u64 {
            rec.set_time(
                "sensor",
                std::time::Duration::from_nanos(frame * 10_000_000),
            );
            rec.log(
                "/points",
                &archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in sink.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        for (cursor, expected) in [
            (309_000_000, 30.),
            (310_000_000, 31.),
            (320_000_000, 31.),
            (309_000_000, 30.),
        ] {
            let (_, points) = hub.points_at(&store, "sensor", cursor, 10)?;
            assert_eq!(points[0].points[0].position[0], expected);
        }
        Ok(())
    }

    #[test]
    fn live_rate_uses_trailing_two_seconds_and_excludes_future_rows() -> Result<()> {
        let times: BTreeSet<i64> = [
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

#[cfg(test)]
mod entity_override_tests {
    use super::*;
    #[test]
    fn nested_entity_scopes_restore_and_clamp_class_cap() {
        let path = EntityPath::from("/points");
        let caps =
            std::collections::BTreeMap::from([(("/points".to_owned(), "points".to_owned()), 7)]);
        assert_eq!(entity_cap(&path, 30, "points"), 30);
        with_entity_rate_overrides(&caps, || {
            assert_eq!(entity_cap(&path, 30, "points"), 7);
            assert_eq!(entity_cap(&path, 3, "points"), 3);
            with_entity_rate_overrides(&std::collections::BTreeMap::new(), || {
                assert_eq!(entity_cap(&path, 30, "points"), 30);
                Ok(())
            })?;
            assert_eq!(entity_cap(&path, 30, "points"), 7);
            Ok(())
        })
        .unwrap();
        assert_eq!(entity_cap(&path, 30, "points"), 30);
    }
    #[test]
    fn actual_sdk_rates_preserve_siblings_static_precedence_and_clear() {
        let (rec, sink) = re_sdk::RecordingStreamBuilder::new("entity-rate-grid")
            .memory()
            .unwrap();
        rec.log_static("/static", &archetypes::Points3D::new([[999., 0., 0.]]))
            .unwrap();
        for frame in 0..30 {
            rec.set_time_sequence("frame", frame);
            for path in ["/a", "/b"] {
                rec.log(path, &archetypes::Points3D::new([[frame as f32, 0., 0.]]))
                    .unwrap();
            }
        }
        rec.set_time_sequence("frame", 15);
        rec.log("/a", &archetypes::Clear::recursive()).unwrap();
        rec.flush_blocking().unwrap();
        let mut hub = crate::StoreHub::default();
        for message in sink.take() {
            hub.ingest(&message).unwrap();
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let caps = std::collections::BTreeMap::from([
            (("/a".to_owned(), "points".to_owned()), 2),
            (("/static".to_owned(), "points".to_owned()), 1),
        ]);
        with_entity_rate_overrides(&caps, || {
            let (_, points) = hub.points_at(&store, "frame", 14, 10)?;
            let a = points.iter().find(|p| p.path == "/a").unwrap();
            let b = points.iter().find(|p| p.path == "/b").unwrap();
            let static_data = points.iter().find(|p| p.path == "/static").unwrap();
            assert_eq!(a.points[0].position[0], 0.);
            assert_eq!(b.points[0].position[0], 12.);
            assert_eq!(a.delivered_hz, 2.);
            assert_eq!(b.delivered_hz, 10.);
            assert_eq!(static_data.points[0].position[0], 999.);
            assert_eq!(static_data.delivered_hz, 0.);
            let (_, cleared) = hub.points_at(&store, "frame", 15, 10)?;
            assert!(!cleared.iter().any(|p| p.path == "/a"));
            Ok(())
        })
        .unwrap();
    }
    #[test]
    fn live_class_latest_and_binding_entity_grid_are_distinct() {
        let path = EntityPath::from("/mixed");
        let caps =
            std::collections::BTreeMap::from([(("/mixed".to_owned(), "points".to_owned()), 2)]);
        with_entity_rate_overrides(&caps, || {
            with_latest(|| {
                assert_eq!(
                    sample_time_for(&path, 240_000_000, 10, "points", 30., true)?,
                    0
                );
                assert_eq!(
                    sample_time_for(&path, 240_000_000, 10, "images", 30., true)?,
                    240_000_000
                );
                assert_eq!(
                    sample_time_for(&path, 240_000_000, 1, "points", 30., true)?,
                    240_000_000
                );
                assert_eq!(
                    sample_time_for(&path, 240_000_000, 10, "points", 0., true)?,
                    240_000_000
                );
                Ok(())
            })
        })
        .unwrap();
    }
    #[test]
    fn failing_and_panicking_queries_cannot_leak_overrides() {
        let path = EntityPath::from("/points");
        let caps =
            std::collections::BTreeMap::from([(("/points".to_owned(), "points".to_owned()), 2)]);
        let result: Result<()> = with_entity_rate_overrides(&caps, || anyhow::bail!("failure"));
        assert!(result.is_err());
        assert_eq!(entity_cap(&path, 30, "points"), 30);
        let _ = std::panic::catch_unwind(|| {
            let _: Result<()> = with_entity_rate_overrides(&caps, || panic!("test unwind"));
        });
        assert_eq!(entity_cap(&path, 30, "points"), 30);
    }
}
