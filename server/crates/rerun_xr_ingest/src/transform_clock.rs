//! Independent recorded grids for direct transform sources, shared by all spatial providers.
//! The scope owns only bounded queries/diagnostics, never geometry or Arrow arrays.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{archetypes as a, components as c};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Debug, serde::Serialize)]
pub struct TransformSourceClock {
    pub path: String,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub cap_hz: u32,
    pub static_data: bool,
}
#[derive(Clone)]
struct Clock {
    timeline: re_log_types::TimelineName,
    sources: BTreeMap<String, TransformSourceClock>,
}
/// Immutable preparation result. Paging can load each source row at `sample_time` before
/// running the same plan; it must retain its source generation/ticket through that operation.
#[derive(Clone)]
pub struct TransformClockPlan {
    clock: Clock,
}
impl TransformClockPlan {
    pub fn sources(&self) -> impl Iterator<Item = &TransformSourceClock> {
        self.clock.sources.values()
    }
    pub fn run<T>(&self, operation: impl FnOnce() -> Result<T>) -> Result<T> {
        struct Restore(Option<Clock>);
        impl Drop for Restore {
            fn drop(&mut self) {
                CLOCK.with(|slot| *slot.borrow_mut() = self.0.take());
            }
        }
        let _restore = Restore(CLOCK.with(|slot| slot.replace(Some(self.clock.clone()))));
        operation()
    }
}
thread_local! { static CLOCK:std::cell::RefCell<Option<Clock>>=const { std::cell::RefCell::new(None) }; }

/// Actual direct edge source and CoordinateFrame source clocks. An enclosing geometry sampler's
/// cursor is deliberately ignored: placement belongs to the authoritative transform cursor.
pub(crate) fn query_for(query: &LatestAtQuery, path: &EntityPath) -> LatestAtQuery {
    CLOCK.with(|slot| {
        let slot = slot.borrow();
        let Some(clock) = slot
            .as_ref()
            .filter(|clock| Some(clock.timeline) == query.timeline())
        else {
            return query.clone();
        };
        clock.sources.get(&path.to_string()).map_or_else(
            || query.clone(),
            |source| LatestAtQuery::new(clock.timeline, source.sample_time),
        )
    })
}
pub fn active_sources() -> Vec<TransformSourceClock> {
    CLOCK.with(|slot| {
        slot.borrow()
            .as_ref()
            .map(|clock| clock.sources.values().cloned().collect())
            .unwrap_or_default()
    })
}
impl StoreHub {
    /// Atomic synchronous source scope. Nested/error/unwind restores the previous clock; ordinary
    /// source extraction remains unchanged outside it. `cap` is the effective transforms class cap.
    pub fn with_transform_clock<T>(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
        operation: impl FnOnce(&mut Self) -> Result<T>,
    ) -> Result<T> {
        let plan = self.transform_clock_plan(store, timeline, cursor, cap)?;
        plan.run(|| operation(self))
    }
    pub fn transform_clock_plan(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
    ) -> Result<TransformClockPlan> {
        ensure!((1..=30).contains(&cap), "Invalid transform class cap");
        let temporal = self
            .timeline_info(store)?
            .into_iter()
            .find(|entry| entry.name == timeline)
            .context("Unknown transform timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown transform recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown transform timeline")?;
        // Match pinned re_tf atomic tree/projection dependencies, plus the two
        // viewer calibration settings used by camera axes/plane placement. Styling
        // (color, axis length, line width) must not shift a placement source grid.
        let components = [
            a::Transform3D::descriptor_parent_frame().component,
            a::Transform3D::descriptor_child_frame().component,
            a::Transform3D::descriptor_relation().component,
            a::Transform3D::descriptor_translation().component,
            a::Transform3D::descriptor_rotation_axis_angle().component,
            a::Transform3D::descriptor_quaternion().component,
            a::Transform3D::descriptor_scale().component,
            a::Transform3D::descriptor_mat3x3().component,
            a::Pinhole::descriptor_parent_frame().component,
            a::Pinhole::descriptor_child_frame().component,
            a::Pinhole::descriptor_image_from_camera().component,
            a::Pinhole::descriptor_resolution().component,
            a::Pinhole::descriptor_camera_xyz().component,
            a::Pinhole::descriptor_image_plane_distance().component,
            a::CoordinateFrame::descriptor_frame().component,
        ]
        .into_iter()
        .collect::<BTreeSet<_>>();
        let paths = recording
            .db
            .sorted_entity_paths()
            .filter_map(|path| {
                let drivers = recording
                    .source_descriptors(path)
                    .into_iter()
                    .filter(|descriptor| components.contains(&descriptor.component))
                    .map(|descriptor| (path.clone(), descriptor.component))
                    .collect::<Vec<_>>();
                (!drivers.is_empty()).then(|| (path.clone(), drivers))
            })
            .collect::<Vec<_>>();
        ensure!(
            paths.len() <= 65536,
            "Transform source inventory exceeds bound"
        );
        let current = LatestAtQuery::new(name, cursor);
        let mut sources = BTreeMap::new();
        for (entity, drivers) in paths {
            // The paging scope supplies full source indices, independent of resident pages;
            // eager sources use the identical authoritative timestamp API.
            let times = recording.component_times_union(name, &drivers)?;
            let path = entity.to_string();
            let static_data = times.is_empty();
            let source_hz = crate::sampling::source_rate(&times, cursor, temporal, static_data);
            let cap_hz = crate::sampling::entity_cap(&entity, cap, "transforms");
            let mut sample_time = crate::sampling::sample_time_for(
                &entity,
                cursor,
                cap,
                "transforms",
                source_hz,
                temporal,
            )?;
            if let Some(&first) = times
                .first()
                .filter(|&&first| first > sample_time && first <= cursor)
            {
                sample_time = first;
            }
            // Clears end lifetimes immediately, independently of the reduced transform grid.
            // Querying that barrier preserves upstream cache identity/disconnection semantics.
            let clear = a::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(entity.clone());
            let mut barrier = None::<i64>;
            while let Some(path) = ancestor {
                let value = recording.db.latest_at(&current, &path, [clear]);
                let recursive = value
                    .component_batch::<c::ClearIsRecursive>(clear)
                    .and_then(|values| values.first().cloned())
                    .is_some_and(|value| *value.0);
                if (path == entity || recursive)
                    && let Some((time, _)) =
                        value.get(clear).and_then(|chunk| chunk.index(Some(&name)))
                    && time != TimeInt::STATIC
                    && time.as_i64() > sample_time
                {
                    barrier = Some(barrier.map_or(time.as_i64(), |prior| prior.max(time.as_i64())));
                }
                ancestor = path.parent();
            }
            if let Some(barrier) = barrier {
                sample_time = times
                    .range(barrier..=cursor)
                    .next()
                    .copied()
                    .unwrap_or(barrier);
            }
            sources.insert(
                path.clone(),
                TransformSourceClock {
                    path,
                    sample_time,
                    source_hz,
                    delivered_hz: source_hz.min(f64::from(cap_hz)),
                    cap_hz,
                    static_data,
                },
            );
        }
        Ok(TransformClockPlan {
            clock: Clock {
                timeline: name,
                sources,
            },
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> Result<(StoreHub, String)> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("independent_tree_transform_clocks").memory()?;
        rec.log_static("world/child/points", &a::Points3D::new([[1., 2., 3.]]))?;
        for frame in 0..30i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
            rec.log(
                "world/child",
                &a::Transform3D::from_translation([0., frame as f32 * 100., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        Ok((hub, store))
    }
    #[test]
    fn ancestor_links_have_independent_source_caps_and_reverse_queries() -> Result<()> {
        let (mut hub, store) = fixture()?;
        let caps = BTreeMap::from([
            (("/world".into(), "transforms".into()), 3),
            (("/world/child".into(), "transforms".into()), 10),
        ]);
        let paths = BTreeSet::from(["/world/child/points".into()]);
        crate::with_entity_rate_overrides(&caps, || {
            for (cursor, x, y) in [(19, 10., 1800.), (8, 0., 600.), (19, 10., 1800.)] {
                hub.with_transform_clock(&store, "frame", cursor, 30, |hub| {
                    let p = hub
                        .spatial_placements_at(&store, "frame", cursor, &paths)?
                        .remove(0)
                        .root_from_geometry
                        .unwrap();
                    assert_eq!([p[9], p[10]], [x, y]);
                    let (_, entities) =
                        hub.points_at_with_frame(&store, "frame", cursor, 1, true)?;
                    let points = entities
                        .iter()
                        .find(|entity| entity.path == "/world/child/points")
                        .unwrap();
                    assert_eq!(points.points[0].position, [1., 2., 3.]);
                    assert_eq!(points.root_from_geometry.unwrap()[9], x);
                    assert_eq!(points.root_from_geometry.unwrap()[10], y);
                    Ok(())
                })?;
            }
            Ok(())
        })?;
        assert!(active_sources().is_empty());
        Ok(())
    }
    #[test]
    fn transform_scope_restores_on_error_and_preserves_current_cursor_without_scope() -> Result<()>
    {
        let (mut hub, store) = fixture()?;
        let paths = BTreeSet::from(["/world/child/points".into()]);
        let failed = hub.with_transform_clock(&store, "frame", 19, 3, |_| -> Result<()> {
            anyhow::bail!("expected rejection")
        });
        assert!(failed.is_err());
        assert!(active_sources().is_empty());
        let p = hub
            .spatial_placements_at(&store, "frame", 19, &paths)?
            .remove(0)
            .root_from_geometry
            .unwrap();
        assert_eq!([p[9], p[10]], [19., 1900.]);
        Ok(())
    }
    #[test]
    fn singular_parent_placement_never_requires_inverse_old_world() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("singular_tree_clock").memory()?;
        rec.log_static("world/p", &a::Points3D::new([[1., 2., 3.]]))?;
        for frame in 0..30i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]).with_scale([1., 1., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let paths = BTreeSet::from(["/world/p".into()]);
        hub.with_transform_clock(&store, "frame", 19, 3, |hub| {
            let p = hub
                .spatial_placements_at(&store, "frame", 19, &paths)?
                .remove(0)
                .root_from_geometry
                .unwrap();
            assert_eq!([p[0], p[4], p[8], p[9]], [1., 1., 0., 10.]);
            Ok(())
        })
    }
    #[test]
    fn recursive_clear_is_immediate_and_new_lifetime_presence_is_not_delayed() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("transform_clear_grid").memory()?;
        rec.log_static("world/p", &a::Points3D::new([[1., 0., 0.]]))?;
        for frame in 0..10i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.set_time_sequence("frame", 15);
        rec.log("world", &a::Clear::recursive())?;
        rec.set_time_sequence("frame", 17);
        rec.log("world", &a::Transform3D::from_translation([100., 0., 0.]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let paths = BTreeSet::from(["/world".into()]);
        for (cursor, expected) in [(14, 0.), (16, 0.), (18, 100.), (14, 0.)] {
            hub.with_transform_clock(&store, "frame", cursor, 1, |hub| {
                let matrix = hub
                    .spatial_placements_at(&store, "frame", cursor, &paths)?
                    .remove(0)
                    .root_from_geometry
                    .unwrap();
                assert_eq!(matrix[9], expected);
                Ok(())
            })?;
        }
        Ok(())
    }

    #[test]
    fn canonical_lines_keep_bytes_while_tree_placement_changes() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("canonical_retained_lines").memory()?;
        rec.log_static(
            "world/line",
            &a::LineStrips3D::new([vec![[1., 2., 0.], [3., 4., 0.]]]).with_radii([0.01]),
        )?;
        for frame in 0..30i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let options = crate::pose_options::GeometryOptions {
            canonical_meshes: true,
            canonical_placements: true,
            ..Default::default()
        };
        let mut original = None;
        for cursor in [19, 8, 19] {
            hub.with_transform_clock(&store, "frame", cursor, 30, |hub| {
                let values = hub.auxiliary_at_with_options(
                    &store,
                    "frame",
                    cursor,
                    &BTreeSet::new(),
                    10,
                    2,
                    &options,
                )?;
                let entity = values
                    .iter()
                    .find(|entity| entity.path == "/world/line" && entity.lines.is_some())
                    .unwrap();
                assert_eq!(entity.root_from_geometry.unwrap()[9], cursor as f64);
                let line = entity.lines.as_ref().unwrap();
                assert_eq!(line.strips[0][0], [1., 2., 0.]);
                let bytes = line.encode()?;
                if let Some(original) = &original {
                    assert_eq!(original, &bytes);
                } else {
                    original = Some(bytes);
                }
                Ok(())
            })?;
        }
        Ok(())
    }

    #[test]
    fn retained_labels_keep_exact_source_content_and_anchor_rows_while_tree_moves() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("retained_label_clock").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "world/point",
            &a::Points3D::new([[1., 2., 3.]])
                .with_labels(["original"])
                .with_show_labels(true),
        )?;
        rec.set_time_sequence("frame", 5);
        rec.log(
            "world/point",
            &a::Points3D::new([[100., 200., 300.]])
                .with_labels(["newer"])
                .with_show_labels(true),
        )?;
        rec.set_time_sequence("frame", 15);
        rec.log("world/point", &a::Clear::flat())?;
        rec.set_time_sequence("frame", 20);
        rec.log(
            "world/point",
            &a::Points3D::new([[9., 9., 9.]])
                .with_labels(["new lifetime"])
                .with_show_labels(true),
        )?;
        for frame in 0..30i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let request = crate::labels::LabelSampleRequest {
            path: "/world/point".into(),
            source_kind: "Points3D".into(),
            sample_time: 0,
            content_sample_time: 0,
        };
        for cursor in [10, 3, 10] {
            hub.with_transform_clock(&store, "frame", cursor, 30, |hub| {
                let labels = hub.labels_at_sample(
                    &store,
                    "frame",
                    cursor,
                    &request,
                    200,
                    &Default::default(),
                )?;
                let entity = &labels.entities[0];
                assert_eq!(entity.sample_time, 0);
                assert_eq!(entity.content_sample_time, 0);
                assert_eq!(entity.labels[0].text, "original");
                assert_eq!(entity.labels[0].anchor, [cursor as f32 + 1., 2., 3.]);
                Ok(())
            })?;
        }
        for cursor in [16, 24] {
            hub.with_transform_clock(&store, "frame", cursor, 30, |hub| {
                assert!(
                    hub.labels_at_sample(
                        &store,
                        "frame",
                        cursor,
                        &request,
                        200,
                        &Default::default()
                    )?
                    .entities
                    .is_empty()
                );
                Ok(())
            })?;
        }
        Ok(())
    }
    #[test]
    fn metadata_only_image_overlay_camera_queries_follow_current_tree_and_calibration() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("retained_image_calibration_clock").memory()?;
        rec.log_static(
            "world/camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
        )?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "world/camera/image",
            &a::Image::from_rgba32(vec![255u8; 16], [2, 2]),
        )?;
        rec.log("world/camera/overlay", &a::Points2D::new([[1., 1.]]))?;
        rec.log(
            "world/camera/overlay",
            &a::Transform3D::from_translation([0., 0., 0.]),
        )?;
        rec.set_time_sequence("frame", 5);
        rec.log(
            "world/camera/overlay",
            &a::Transform3D::from_translation([4., 0., 0.]),
        )?;
        rec.log(
            "world/camera/image",
            &a::Image::from_rgba32(vec![0u8; 16], [2, 2]),
        )?;
        // Coexisting static and temporal calibration follows pinned re_tf cache semantics.
        rec.log(
            "world/camera",
            &a::Pinhole::from_focal_length_and_resolution([4., 4.], [2., 2.]),
        )?;
        for frame in 0..30i64 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let request = crate::images::ImagePlacementRequest {
            path: "/world/camera/image".into(),
            source_resolution: [2, 2],
            first_pose: crate::pose_options::IDENTITY,
            apply_pose: false,
        };
        for cursor in [10, 3, 10] {
            hub.with_transform_clock(&store, "frame", cursor, 30, |hub| {
                let image = hub
                    .image_placements_at(&store, "frame", cursor, std::slice::from_ref(&request))?
                    .remove(0);
                assert_eq!(image.image_from_pixel, Some([1., 0., 0., 1., 0., 0.]));
                let plane = image.image_plane.unwrap();
                let fx = if cursor >= 5 { 4. } else { 2. };
                assert!(
                    (plane[0][0] - (cursor as f32 - 0.3 / fx)).abs() < 1e-5,
                    "cursor={cursor} plane={plane:?}"
                );
                let overlay = hub
                    .overlay_placements_at(
                        &store,
                        "frame",
                        cursor,
                        &BTreeSet::from(["/world/camera/overlay".into()]),
                    )?
                    .remove(0);
                assert_eq!(
                    overlay.image_from_pixel.unwrap()[4],
                    if cursor >= 5 { 4. } else { 0. }
                );
                let camera = hub
                    .camera_placements_at(
                        &store,
                        "frame",
                        cursor,
                        &BTreeSet::from(["/world/camera".into()]),
                    )?
                    .remove(0)
                    .projection
                    .unwrap();
                assert_eq!(camera.intrinsics[0], fx);
                assert_eq!(camera.root_from_rdf[9], cursor as f32);
                assert_eq!(camera.image_plane_distance, 0.3);
                Ok(())
            })?;
        }
        Ok(())
    }
}
