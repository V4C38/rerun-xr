//! Indexed, bounded history admission. Geometry values are read only after temporal and
//! aggregate sample admission; transforms/annotations remain at the current view cursor.
use crate::{StoreHub, geometry::PointEntity};
use anyhow::{Context, Result, ensure};
use re_chunk::RowId;
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath, TimeInt};
use re_sdk_types::archetypes as a;
use re_types_core::ComponentIdentifier;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub struct HistorySample {
    pub time: i64,
    pub row_id: RowId,
    pub source_instances: usize,
}
#[derive(Clone, Debug)]
pub struct HistoryPlan {
    pub samples: Vec<HistorySample>,
    pub source_rows: usize,
    pub source_instances: usize,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub static_data: bool,
    pub reason: Option<String>,
}
pub struct AuxiliaryHistory {
    pub frames: Vec<crate::robotics::AuxiliaryEntity>,
    pub plan: HistoryPlan,
}
pub struct PointHistory {
    pub frames: Vec<PointEntity>,
    pub source_points: usize,
    pub selected_rows: usize,
    pub plan: HistoryPlan,
}
impl StoreHub {
    /// Schema-only membership for future/history-only rows; does not decode hidden geometry.
    pub fn indexed_point_paths(
        &self,
        store: &str,
        visible: &BTreeSet<String>,
    ) -> Result<BTreeSet<String>> {
        let (_, rec) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown point history recording")?;
        let engine = rec.db.storage_engine();
        let indexed = engine.store().schema();
        Ok(indexed
            .all_column_metadata()
            .filter_map(|(path, meta)| {
                let path = path.to_string();
                (visible.contains(&path)
                    && meta.descriptor.component == a::Points3D::descriptor_positions().component)
                    .then_some(path)
            })
            .collect())
    }

    pub fn indexed_depth_paths(
        &self,
        store: &str,
        visible: &BTreeSet<String>,
    ) -> Result<BTreeSet<String>> {
        let (_, rec) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown depth history recording")?;
        let engine = rec.db.storage_engine();
        let schema = engine.store().schema();
        let raw = a::DepthImage::descriptor_buffer().component;
        let encoded = a::EncodedDepthImage::descriptor_blob().component;
        Ok(schema
            .all_column_metadata()
            .filter_map(|(path, meta)| {
                let path = path.to_string();
                (visible.contains(&path)
                    && (meta.descriptor.component == raw || meta.descriptor.component == encoded))
                    .then_some(path)
            })
            .collect())
    }
    /// Schema-only class discovery includes sources whose last row is outside latest-at.
    pub fn indexed_auxiliary_archetypes(
        &self,
        store: &str,
        visible: &BTreeSet<String>,
    ) -> Result<BTreeMap<String, Vec<String>>> {
        let (_, rec) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown geometry history recording")?;
        let engine = rec.db.storage_engine();
        let schema = engine.store().schema();
        let mut out = BTreeMap::<String, BTreeSet<String>>::new();
        let classes = [
            (
                "rerun.archetypes.Mesh3D",
                a::Mesh3D::descriptor_vertex_positions().component,
            ),
            (
                "rerun.archetypes.LineStrips3D",
                a::LineStrips3D::descriptor_strips().component,
            ),
            (
                "rerun.archetypes.Arrows3D",
                a::Arrows3D::descriptor_vectors().component,
            ),
            (
                "rerun.archetypes.Boxes3D",
                a::Boxes3D::descriptor_half_sizes().component,
            ),
            (
                "rerun.archetypes.Ellipsoids3D",
                a::Ellipsoids3D::descriptor_half_sizes().component,
            ),
            (
                "rerun.archetypes.Cylinders3D",
                a::Cylinders3D::descriptor_lengths().component,
            ),
            (
                "rerun.archetypes.Capsules3D",
                a::Capsules3D::descriptor_lengths().component,
            ),
        ];
        for (path, meta) in schema.all_column_metadata() {
            let path = path.to_string();
            if visible.contains(&path) {
                for (class, component) in &classes {
                    if meta.descriptor.component == *component {
                        out.entry(path.clone())
                            .or_default()
                            .insert((*class).to_owned());
                    }
                }
            }
        }
        Ok(out
            .into_iter()
            .map(|(path, classes)| (path, classes.into_iter().collect()))
            .collect())
    }

    #[allow(clippy::too_many_arguments)]
    pub fn point_history_plan(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        window: [i64; 2],
        cap: u32,
        maximum: usize,
    ) -> Result<HistoryPlan> {
        self.history_plan(
            store,
            timeline,
            cursor,
            path,
            a::Points3D::descriptor_positions().component,
            window,
            cap,
            maximum,
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn history_plan(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        component: ComponentIdentifier,
        window: [i64; 2],
        cap: u32,
        maximum: usize,
    ) -> Result<HistoryPlan> {
        ensure!(
            window[0] <= window[1] && (1..=30).contains(&cap) && (1..=4096).contains(&maximum),
            "Invalid bounded visible-history request"
        );
        let (_, rec) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown history recording")?;
        let timelines = rec.db.timelines();
        let (&name, timeline) = timelines
            .iter()
            .find(|(name, _)| name.as_str() == timeline)
            .context("Unknown history timeline")?;
        let temporal = timeline.typ().is_temporal();
        let path = EntityPath::from(path);
        let latest = rec
            .db
            .latest_at(&LatestAtQuery::new(name, cursor), &path, [component]);
        if let Some((time, row)) = latest
            .get(component)
            .and_then(|chunk| chunk.index(Some(&name)))
            && time == TimeInt::STATIC
        {
            let count = latest
                .component_batch_raw(component)
                .map_or(0, |values| values.len());
            return Ok(HistoryPlan {
                samples: if count == 0 {
                    vec![]
                } else {
                    vec![HistorySample {
                        time: cursor,
                        row_id: row,
                        source_instances: count,
                    }]
                },
                source_rows: usize::from(count > 0),
                source_instances: count,
                source_hz: 0.,
                delivered_hz: 0.,
                static_data: true,
                reason: None,
            });
        }
        // Current-cursor clears end the previous lifetime even if the range still covers it.
        let clear_component = a::Clear::descriptor_is_recursive().component;
        let mut ancestor = Some(path.clone());
        let mut cutoff = None;
        while let Some(current) = ancestor {
            let clear = rec.db.latest_at(
                &LatestAtQuery::new(name, cursor),
                &current,
                [clear_component],
            );
            let recursive = clear
                .component_batch::<re_types_core::components::ClearIsRecursive>(clear_component)
                .is_some_and(|values| values.first().is_some_and(|value| bool::from(value.0)));
            if (current == path || recursive)
                && let Some((time, row)) = clear
                    .get(clear_component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                && time != TimeInt::STATIC
            {
                let index = (time.as_i64(), row);
                cutoff = Some(cutoff.map_or(index, |old: (i64, RowId)| old.max(index)));
            }
            ancestor = current.parent();
        }
        let query = RangeQuery::new(name, AbsoluteTimeRange::new(window[0], window[1]));
        let engine = rec.db.storage_engine();
        let chunks = engine
            .store()
            .range_relevant_chunks(ChunkTrackingMode::Report, &query, &path, component)
            .chunks;
        ensure!(
            chunks.len() <= 8192,
            "Visible history exceeds8192indexedchunks; narrow recorded range"
        );
        let mut buckets = BTreeMap::<i128, HistorySample>::new();
        let mut rows = BTreeSet::new();
        let mut source_instances = 0usize;
        let mut first = None::<i64>;
        let mut last = None::<i64>;
        let scale = if temporal { 1_000_000_000i128 } else { 30 };
        for chunk in chunks {
            let chunk = chunk.range(&query, component);
            for ((time, row), span) in chunk
                .iter_component_indices(name, component)
                .zip(chunk.iter_component_offsets(component))
            {
                if time == TimeInt::STATIC || span.len == 0 {
                    continue;
                }
                let time = time.as_i64();
                if cutoff.is_some_and(|cutoff| (time, row) <= cutoff) || !rows.insert(row) {
                    continue;
                }
                ensure!(
                    rows.len() <= 1_000_000,
                    "Visible history exceeds one million source rows"
                );
                source_instances = source_instances
                    .checked_add(span.len)
                    .context("History source density overflow")?;
                first = Some(first.map_or(time, |old| old.min(time)));
                last = Some(last.map_or(time, |old| old.max(time)));
                // Right grid edges match latest-at sampling; partial end cells preserve presence.
                let numerator = i128::from(time) * i128::from(cap);
                let bucket = -(-numerator).div_euclid(scale);
                let sample = HistorySample {
                    time,
                    row_id: row,
                    source_instances: span.len,
                };
                if buckets
                    .get(&bucket)
                    .is_none_or(|old| (sample.time, sample.row_id) > (old.time, old.row_id))
                {
                    buckets.insert(bucket, sample);
                }
                ensure!(
                    buckets.len() <= maximum + 1,
                    "Visible history exceeds{maximum}sampledframes; narrow recorded range"
                );
            }
        }
        let completed = buckets
            .iter()
            .filter(|(bucket, _)| **bucket * scale / i128::from(cap) <= i128::from(window[1]))
            .map(|(bucket, _)| *bucket)
            .collect::<BTreeSet<_>>();
        if !completed.is_empty() {
            buckets.retain(|bucket, _| completed.contains(bucket));
        }
        ensure!(
            buckets.len() <= maximum,
            "Visible history exceeds{maximum}sampledframes; narrow recorded range"
        );
        let duration = first
            .zip(last)
            .map_or(0, |(first, last)| i128::from(last) - i128::from(first));
        let source_hz = if rows.len() < 2 || duration <= 0 {
            0.
        } else {
            (rows.len() - 1) as f64 / duration as f64 * scale as f64
        };
        let samples = buckets.into_values().collect::<Vec<_>>();
        let reason=(samples.len()<rows.len()).then(||format!("Visible history sampled at{cap}Hz: {}of{}source rows; last row per grid cell, original source timestamps retained",samples.len(),rows.len()));
        Ok(HistoryPlan {
            samples,
            source_rows: rows.len(),
            source_instances,
            source_hz,
            delivered_hz: source_hz.min(f64::from(cap)),
            static_data: false,
            reason,
        })
    }
    #[allow(clippy::too_many_arguments)]
    pub fn auxiliary_history(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        archetype: &str,
        window: [i64; 2],
        cap: u32,
        maximum: usize,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<AuxiliaryHistory> {
        let component = match archetype {
            "rerun.archetypes.Mesh3D" => {
                ensure!(cap <= 2, "Historical mesh rate exceeds2Hz");
                a::Mesh3D::descriptor_vertex_positions().component
            }
            "rerun.archetypes.LineStrips3D" => a::LineStrips3D::descriptor_strips().component,
            "rerun.archetypes.Arrows3D" => a::Arrows3D::descriptor_vectors().component,
            "rerun.archetypes.Boxes3D" => a::Boxes3D::descriptor_half_sizes().component,
            "rerun.archetypes.Ellipsoids3D" => a::Ellipsoids3D::descriptor_half_sizes().component,
            "rerun.archetypes.Cylinders3D" => a::Cylinders3D::descriptor_lengths().component,
            "rerun.archetypes.Capsules3D" => a::Capsules3D::descriptor_lengths().component,
            _ => anyhow::bail!("Unsupported auxiliary history class {archetype}"),
        };
        ensure!(cap <= 10, "Historical geometry rate exceeds10Hz");
        let plan = self.history_plan(
            store, timeline, cursor, path, component, window, cap, maximum,
        )?;
        let mut options = options.clone();
        options.visible_paths = Some(BTreeSet::from([path.to_owned()]));
        let mut frames = Vec::new();
        let mut admitted_bytes = 0usize;
        for sample in &plan.samples {
            for mut frame in self.auxiliary_at_exact_sample(
                store,
                timeline,
                cursor,
                archetype,
                sample.time,
                &options,
            )? {
                if !frame.archetypes.iter().any(|name| name == archetype) {
                    continue;
                }
                frame.source_hz = plan.source_hz;
                frame.delivered_hz = plan.delivered_hz;
                admitted_bytes = admitted_bytes
                    .checked_add(auxiliary_bytes(&frame)?)
                    .context("Auxiliary history residency overflow")?;
                ensure!(
                    admitted_bytes <= 64 * 1024 * 1024,
                    "Auxiliary visible history exceeds64MiBCPU admission; narrow visible range"
                );
                frames.push(frame);
            }
        }
        Ok(AuxiliaryHistory { frames, plan })
    }
    #[allow(clippy::too_many_arguments)]
    pub fn point_history(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        window: [i64; 2],
        cap: u32,
        max_points: usize,
    ) -> Result<PointHistory> {
        ensure!(
            max_points > 0 && max_points <= 8_000_000,
            "Invalid historical point budget"
        );
        let plan = self.history_plan(
            store,
            timeline,
            cursor,
            path,
            a::Points3D::descriptor_positions().component,
            window,
            cap,
            4096.min(max_points),
        )?;
        let selected_rows = plan.samples.len();
        let selected_instances = plan.samples.iter().try_fold(0usize, |total, sample| {
            total
                .checked_add(sample.source_instances)
                .context("Selected history point demand overflow")
        })?;
        let mut frames = Vec::new();
        let visible = BTreeSet::from([path.to_owned()]);
        for (ordinal, sample) in plan.samples.iter().enumerate() {
            let quota =
                max_points / selected_rows + usize::from(ordinal < max_points % selected_rows);
            let (_, entities) = self.points_at_exact_sample(
                store,
                timeline,
                cursor,
                sample.time,
                true,
                Some(&visible),
            )?;
            for mut entity in entities {
                if entity.path != path {
                    continue;
                }
                entity.source_hz = plan.source_hz;
                entity.delivered_hz = plan.delivered_hz;
                let original = entity.points.len();
                // An admitted full window must retain each original row, even
                // when row sizes differ. Equal-row caps otherwise change a
                // shared sample's payload as the surrounding window advances.
                if selected_instances > max_points && original > quota {
                    let indices = (0..quota).map(|i| i * original / quota).collect::<Vec<_>>();
                    entity.points = indices.iter().map(|&i| entity.points[i]).collect();
                    entity.radii = indices.iter().map(|&i| entity.radii[i]).collect();
                    entity.labels = indices.iter().map(|&i| entity.labels[i].clone()).collect();
                    entity.reason = Some(format!(
                        "Visible-history point admission:{quota}of{original}points in source row"
                    ));
                }
                frames.push(entity);
            }
        }
        Ok(PointHistory {
            source_points: plan.source_instances,
            selected_rows,
            frames,
            plan,
        })
    }
}

/// Conservative owned CPU geometry bytes, excluding shared source Arrow chunks.
pub fn auxiliary_bytes(frame: &crate::robotics::AuxiliaryEntity) -> Result<usize> {
    let lines = frame.lines.as_ref().map_or(0, |tile| {
        tile.strips
            .iter()
            .map(Vec::len)
            .sum::<usize>()
            .saturating_mul(16)
    });
    let meshes = frame.mesh.as_ref().map_or(0, |tile| {
        tile.positions
            .len()
            .saturating_mul(48)
            .saturating_add(tile.indices.len().saturating_mul(4))
            .saturating_add(
                tile.texture
                    .as_ref()
                    .map_or(0, |texture| texture.body.len()),
            )
    });
    let instances = frame
        .instances
        .iter()
        .map(|tile| tile.instances.len())
        .sum::<usize>()
        .saturating_mul(256);
    let capsules = frame
        .capsules
        .as_ref()
        .map_or(0, |tile| tile.0.len().saturating_mul(256));
    let bytes = lines
        .checked_add(meshes)
        .and_then(|v| v.checked_add(instances))
        .and_then(|v| v.checked_add(capsules))
        .context("Auxiliary history memory estimate overflow")?;
    ensure!(
        bytes <= 64 * 1024 * 1024,
        "One auxiliary history sample exceeds64MiB admission"
    );
    Ok(bytes)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn history_grid_is_bounded_uses_original_rows_and_current_cursor_transforms() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in super::super::fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        for cursor in [15, 4, 15] {
            let window = [(cursor - 6).max(0), cursor];
            let history =
                hub.point_history(&store, "frame", cursor, "/world/shared", window, 10, 4)?;
            let expected = if cursor == 15 {
                vec![9, 12, 15]
            } else {
                vec![0, 3]
            };
            assert_eq!(
                history
                    .plan
                    .samples
                    .iter()
                    .map(|sample| sample.time)
                    .collect::<Vec<_>>(),
                expected
            );
            assert_eq!(history.frames.len(), expected.len());
            assert_eq!(
                history
                    .frames
                    .iter()
                    .map(|frame| frame.points.len())
                    .sum::<usize>(),
                4
            );
            assert_eq!(
                history.source_points,
                (window[1] - window[0] + 1) as usize * 3
            );
            for frame in &history.frames {
                assert_eq!(frame.radii.len(), frame.points.len());
                assert_eq!(frame.labels.len(), frame.points.len());
                let matrix = frame.root_from_geometry.unwrap();
                assert!((matrix[9] - (10. + cursor as f64 * 0.1)).abs() < 1e-5);
                assert!(
                    (frame.points[0].position[0] - (1. + frame.sample_time as f32 * 0.01)).abs()
                        < 1e-5
                );
            }
        }
        assert!(
            hub.history_plan(
                &store,
                "frame",
                20,
                "/world/shared",
                a::Points3D::descriptor_positions().component,
                [0, 20],
                30,
                2
            )
            .is_err()
        );
        assert!(
            hub.point_history(&store, "frame", 15, "/world/shared", [0, 15], 10, 1)
                .is_err()
        );
        Ok(())
    }
    #[test]
    fn scalar_history_keeps_original_rows_and_lossless_values_on_reverse_seeks() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::depth::typed_rate_fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|recording| recording.recording)
            .context("Missing synthetic RGBD fixture")?
            .store_id;
        let base = 1_700_000_000_000_000_001i64;
        let step = 33_333_333i64;
        let paths = BTreeSet::from(["/camera/depth".to_owned()]);
        let indexed = hub.indexed_depth_paths(&store, &paths)?;
        let path = indexed
            .iter()
            .next()
            .context("Depth fixture path changed")?;
        let mut repeated = None;
        for frame in [45, 30, 45] {
            let cursor = base + frame * step;
            let history = hub.depth_history(
                &store,
                "recording",
                cursor,
                path,
                [cursor - 500_000_000, cursor],
                5,
                4,
                4096,
            )?;
            assert!(history.reasons.is_empty());
            assert!(history.panels.len() >= 2);
            let mut signature = Vec::new();
            for panel in history.panels {
                assert!(panel.sample_time <= cursor);
                let source_frame = (panel.sample_time - base) / step;
                assert_eq!((panel.sample_time - base) % step, 0);
                assert_eq!(
                    u16::from_le_bytes(panel.tile.values[..2].try_into()?),
                    1000 + source_frame as u16
                );
                assert!(panel.projection.is_some());
                signature.push((panel.sample_time, panel.tile.values));
            }
            if frame == 45 {
                if let Some(previous) = &repeated {
                    assert_eq!(previous, &signature);
                } else {
                    repeated = Some(signature);
                }
            }
        }
        Ok(())
    }
}
