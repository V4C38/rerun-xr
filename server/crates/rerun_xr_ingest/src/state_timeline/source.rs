//! Indexed source queries; exact temporal boundaries and null state instances survive extraction.
use super::{
    Configuration, Lane, MAX_EVENTS, MAX_LABEL_BYTES, MAX_LANES, MAX_TEXT_BYTES, StateRow,
};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk::external::arrow::{array::*, datatypes::DataType};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath, TimeInt};
use re_sdk_types::{Archetype as _, archetypes as a, components as c};
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug, Serialize)]
pub struct StateGroup {
    pub entity_idx: u32,
    pub entity_path: String,
    pub component: String,
    pub static_data: bool,
    pub source_instance_count: usize,
    pub lanes: Vec<Lane>,
}
#[derive(Clone, Debug, Serialize)]
pub struct StatePanel {
    pub window: [i64; 2],
    pub groups: Vec<StateGroup>,
    pub lane_offset: usize,
    pub total_lanes: usize,
}
#[derive(Clone, Debug, Default)]
pub struct StateStyleOverride {
    pub values: Option<Vec<String>>,
    pub labels: Option<Vec<String>>,
    pub rgba: Option<Vec<[u8; 4]>>,
    pub visible: Option<Vec<bool>>,
    /// A view-level default fills absent source components; per-entity overrides replace them.
    pub fallback: bool,
}
fn scalar_label(value: f64) -> String {
    if value.is_finite() && value.fract() == 0.0 && value.abs() < 1e16 {
        format!("{}", value as i64)
    } else {
        format!("{value}")
    }
}
/// Match the pinned polymorphic state slot: numerics cast to f64 before labels.
fn labels(array: &dyn Array) -> Result<Vec<Option<String>>> {
    ensure!(
        array.len() <= MAX_LANES,
        "State source array exceeds lane bound"
    );
    let mut bytes = 0usize;
    (0..array.len())
        .map(|i| {
            if array.is_null(i) {
                return Ok(None);
            }
            macro_rules! numeric {
                ($ty:ty) => {
                    scalar_label(
                        array
                            .as_any()
                            .downcast_ref::<$ty>()
                            .context("State numeric array mismatch")?
                            .value(i) as f64,
                    )
                };
            }
            let value = match array.data_type() {
                DataType::Utf8 => array
                    .as_any()
                    .downcast_ref::<StringArray>()
                    .context("State string array mismatch")?
                    .value(i)
                    .to_owned(),
                DataType::LargeUtf8 => array
                    .as_any()
                    .downcast_ref::<LargeStringArray>()
                    .context("State string array mismatch")?
                    .value(i)
                    .to_owned(),
                DataType::Boolean => array
                    .as_any()
                    .downcast_ref::<BooleanArray>()
                    .context("State bool array mismatch")?
                    .value(i)
                    .to_string(),
                DataType::UInt8 => numeric!(UInt8Array),
                DataType::UInt16 => numeric!(UInt16Array),
                DataType::UInt32 => numeric!(UInt32Array),
                DataType::UInt64 => numeric!(UInt64Array),
                DataType::Int8 => numeric!(Int8Array),
                DataType::Int16 => numeric!(Int16Array),
                DataType::Int32 => numeric!(Int32Array),
                DataType::Int64 => numeric!(Int64Array),
                DataType::Float16 => scalar_label(
                    array
                        .as_any()
                        .downcast_ref::<Float16Array>()
                        .context("State f16 array mismatch")?
                        .value(i)
                        .to_f64(),
                ),
                DataType::Float32 => numeric!(Float32Array),
                DataType::Float64 => numeric!(Float64Array),
                _ => anyhow::bail!(
                    "Unsupported state component datatype {:?}",
                    array.data_type()
                ),
            };
            ensure!(
                value.len() <= MAX_LABEL_BYTES,
                "State source label exceeds bound"
            );
            bytes = bytes
                .checked_add(value.len())
                .context("State source text overflow")?;
            ensure!(bytes <= MAX_TEXT_BYTES, "State row text exceeds bound");
            Ok(Some(value))
        })
        .collect()
}
impl StoreHub {
    /// Schema-only admission: invalid recorded mappings need diagnostics, not physical page requests.
    pub fn state_timeline_source_available(
        &self,
        store: &str,
        path: &str,
        binding: Option<&str>,
    ) -> Result<bool> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown state recording")?;
        let native = a::StateChange::descriptor_state().component;
        Ok(recording
            .source_descriptors(&EntityPath::from(path))
            .iter()
            .any(|d| binding.map_or(d.component == native, |b| d.component == b)))
    }

    pub fn state_timeline_extent(
        &self,
        store: &str,
        timeline: &str,
        paths: &[(u32, String, Option<String>)],
    ) -> Result<Option<[i64; 2]>> {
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
        let mut range: Option<[i64; 2]> = None;
        for (_, path, binding) in paths {
            let key = EntityPath::from(path.as_str());
            let component = if let Some(binding) = binding {
                recording
                    .source_descriptors(&key)
                    .into_iter()
                    .find(|d| d.component.to_string() == *binding)
                    .context("Unknown state binding")?
                    .component
            } else {
                a::StateChange::descriptor_state().component
            };
            if let Some(r) = recording.component_extent(name, &key, component)? {
                range = Some(range.map_or(r, |old| [old[0].min(r[0]), old[1].max(r[1])]))
            }
        }
        Ok(range)
    }
    /// `component` optionally binds a recorded visualizer to another compatible raw component.
    /// Configuration is selected at cursor; panning the window does not move its clock.
    #[allow(clippy::too_many_arguments)]
    pub fn state_timeline_window(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String, Option<String>)],
        window: [i64; 2],
        lane_offset: usize,
        lane_limit: usize,
    ) -> Result<StatePanel> {
        self.state_timeline_window_with_ranges(
            store,
            timeline,
            cursor,
            paths,
            window,
            lane_offset,
            lane_limit,
            &BTreeMap::new(),
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn state_timeline_window_with_ranges(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String, Option<String>)],
        window: [i64; 2],
        lane_offset: usize,
        lane_limit: usize,
        visible_ranges: &BTreeMap<String, [i64; 2]>,
    ) -> Result<StatePanel> {
        self.state_timeline_window_with_settings(
            store,
            timeline,
            cursor,
            paths,
            window,
            lane_offset,
            lane_limit,
            visible_ranges,
            &BTreeMap::new(),
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn state_timeline_window_with_settings(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String, Option<String>)],
        window: [i64; 2],
        lane_offset: usize,
        lane_limit: usize,
        visible_ranges: &BTreeMap<String, [i64; 2]>,
        styles: &BTreeMap<String, StateStyleOverride>,
    ) -> Result<StatePanel> {
        ensure!(
            window[0] <= window[1] && paths.len() <= 64 && (1..=MAX_LANES).contains(&lane_limit),
            "Invalid state panel request"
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
        let engine = recording.db.storage_engine();
        let mut groups = Vec::new();
        let mut total_lanes = 0usize;
        let mut remaining = lane_limit;
        let mut text_bytes = 0usize;
        let mut total_events = 0usize;
        for (id, path, binding) in paths {
            let entity = EntityPath::from(path.as_str());
            let query_window = visible_ranges
                .get(path)
                .map_or(window, |r| [window[0].max(r[0]), window[1].min(r[1])]);
            let suppressed = query_window[0] > query_window[1];
            let query = RangeQuery::new(
                name,
                AbsoluteTimeRange::new(query_window[0], query_window[1].max(query_window[0])),
            )
            .include_extended_bounds(true);

            let component = if let Some(binding) = binding {
                recording
                    .source_descriptors(&entity)
                    .into_iter()
                    .find(|d| d.component.to_string() == *binding)
                    .context("Unknown bound state source component")?
                    .component
            } else {
                a::StateChange::descriptor_state().component
            };
            let mut chunks = if suppressed {
                vec![]
            } else {
                engine
                    .store()
                    .range_relevant_chunks(ChunkTrackingMode::Report, &query, &entity, component)
                    .chunks
                    .into_iter()
                    .map(|c| c.range(&query, component))
                    .collect::<Vec<_>>()
            };
            let bootstrap = LatestAtQuery::new(name, query_window[0]);
            if !suppressed {
                chunks.extend(
                    engine
                        .store()
                        .latest_at_relevant_chunks(
                            ChunkTrackingMode::Report,
                            &bootstrap,
                            &entity,
                            component,
                        )
                        .chunks
                        .into_iter()
                        .filter_map(|c| c.latest_at(&bootstrap, component))
                        .map(|c| (*c).clone()),
                );
            }
            let mut rows = BTreeMap::new();
            let mut element_types = BTreeSet::new();
            let mut static_data = false;
            for chunk in chunks {
                let Some(array) = chunk.components().get_array(component) else {
                    continue;
                };
                element_types.insert(match array.value_type() {
                    DataType::Utf8 => "string",
                    DataType::LargeUtf8 => "large_string",
                    DataType::Boolean => "bool",
                    _ => "scalar",
                });
                for ((time, row), span) in chunk
                    .iter_component_indices(name, component)
                    .zip(chunk.iter_component_offsets(component))
                {
                    if rows.contains_key(&(time, row)) {
                        continue;
                    }
                    ensure!(
                        total_events < MAX_EVENTS,
                        "State window exceeds aggregate event budget; narrow window"
                    );
                    let values = array.values().slice(span.start, span.len);
                    let labels = labels(values.as_ref())?;
                    text_bytes = text_bytes
                        .checked_add(labels.iter().flatten().map(String::len).sum::<usize>())
                        .context("State text overflow")?;
                    ensure!(
                        text_bytes <= MAX_TEXT_BYTES,
                        "State panel source text budget exceeded"
                    );
                    total_events += 1;
                    static_data |= time == TimeInt::STATIC;
                    rows.insert(
                        (time, row),
                        StateRow {
                            time: if time == TimeInt::STATIC {
                                query_window[0]
                            } else {
                                time.as_i64()
                            },
                            row_id: row.as_u128(),
                            labels,
                        },
                    );
                }
            }
            ensure!(
                element_types.len() <= 1,
                "State component type changed over time"
            );
            let rows = rows.into_values().collect::<Vec<_>>();
            let mut probed_count = None;
            // Stable lane shape outside the requested data range, using authoritative source index.
            if rows.is_empty() {
                let probe_time = recording
                    .component_times(name, &entity, component)?
                    .first()
                    .copied()
                    .unwrap_or(cursor);
                {
                    let probe = LatestAtQuery::new(name, probe_time);
                    let result = engine.store().latest_at_relevant_chunks(
                        ChunkTrackingMode::Report,
                        &probe,
                        &entity,
                        component,
                    );
                    for chunk in result.chunks {
                        let Some(chunk) = chunk.latest_at(&probe, component) else {
                            continue;
                        };
                        static_data |= chunk.is_static();
                        if chunk.components().get_array(component).is_some()
                            && let Some(span) = chunk.iter_component_offsets(component).next()
                        {
                            ensure!(
                                span.len <= MAX_LANES,
                                "State source array exceeds lane bound"
                            );
                            // Only shape is probed; no invented visible state row.
                            probed_count = Some(span.len);
                        }
                    }
                }
            }
            let instance_count = rows
                .iter()
                .map(|r| r.labels.len())
                .max()
                .or(probed_count)
                .unwrap_or(1)
                .max(1);
            let config_query = recording.db.latest_at(
                &LatestAtQuery::new(name, cursor),
                &entity,
                a::StateConfiguration::all_components()
                    .iter()
                    .map(|d| d.component),
            );
            for descriptor in a::StateConfiguration::all_components().iter() {
                if let Some(array) = config_query.component_batch_raw(descriptor.component) {
                    ensure!(
                        array.len() <= 1024,
                        "State configuration raw array exceeds1024 entries"
                    );
                }
            }
            let values = config_query
                .component_batch::<c::Text>(a::StateConfiguration::descriptor_values().component)
                .unwrap_or_default();
            let custom_labels = config_query
                .component_batch::<c::Text>(a::StateConfiguration::descriptor_labels().component)
                .unwrap_or_default();
            let colors = config_query
                .component_batch::<c::Color>(a::StateConfiguration::descriptor_colors().component)
                .unwrap_or_default();
            let visible = config_query
                .component_batch::<c::Visible>(
                    a::StateConfiguration::descriptor_visible().component,
                )
                .unwrap_or_default();
            let mut values = values.iter().map(|v| v.0.to_string()).collect::<Vec<_>>();
            let mut custom_labels = custom_labels
                .iter()
                .map(|v| v.0.to_string())
                .collect::<Vec<_>>();
            let mut colors = colors
                .iter()
                .map(|v| v.0.0.to_be_bytes())
                .collect::<Vec<_>>();
            let mut visible = visible.iter().map(|v| v.0.0).collect::<Vec<_>>();
            if let Some(style) = styles.get(path) {
                for (replacement, current, component) in [
                    (
                        &style.values,
                        &mut values,
                        a::StateConfiguration::descriptor_values().component,
                    ),
                    (
                        &style.labels,
                        &mut custom_labels,
                        a::StateConfiguration::descriptor_labels().component,
                    ),
                ] {
                    if let Some(replacement) = replacement
                        && (!style.fallback
                            || config_query.component_batch_raw(component).is_none())
                    {
                        ensure!(
                            replacement.len() <= 1024,
                            "State style override exceeds bound"
                        );
                        *current = replacement.clone();
                    }
                }
                if let Some(replacement) = &style.rgba
                    && (!style.fallback
                        || config_query
                            .component_batch_raw(
                                a::StateConfiguration::descriptor_colors().component,
                            )
                            .is_none())
                {
                    ensure!(replacement.len() <= 1024, "State color style exceeds bound");
                    colors = replacement.clone();
                }
                if let Some(replacement) = &style.visible
                    && (!style.fallback
                        || config_query
                            .component_batch_raw(
                                a::StateConfiguration::descriptor_visible().component,
                            )
                            .is_none())
                {
                    ensure!(
                        replacement.len() <= 1024,
                        "State visibility style exceeds bound"
                    );
                    visible = replacement.clone();
                }
            }
            ensure!(values.len() <= 1024, "State configuration exceeds bound");
            let configuration = values
                .into_iter()
                .enumerate()
                .map(|(i, value)| Configuration {
                    value,
                    label: custom_labels.get(i).cloned(),
                    rgba: colors.get(i).copied(),
                    visible: visible.get(i).copied().unwrap_or(true),
                })
                .collect::<Vec<_>>();
            let clear_component = a::Clear::descriptor_is_recursive().component;
            let mut clears = BTreeSet::new();
            let mut ancestor = Some(entity.clone());
            while let Some(current) = ancestor.filter(|_| !suppressed) {
                let mut chunks = engine
                    .store()
                    .range_relevant_chunks(
                        ChunkTrackingMode::Report,
                        &query,
                        &current,
                        clear_component,
                    )
                    .chunks
                    .into_iter()
                    .map(|c| c.range(&query, clear_component))
                    .collect::<Vec<_>>();
                chunks.extend(
                    engine
                        .store()
                        .latest_at_relevant_chunks(
                            ChunkTrackingMode::Report,
                            &bootstrap,
                            &current,
                            clear_component,
                        )
                        .chunks
                        .into_iter()
                        .filter_map(|c| c.latest_at(&bootstrap, clear_component))
                        .map(|c| (*c).clone()),
                );
                for chunk in chunks {
                    for ((time, row), recursive) in chunk
                        .iter_component_indices(name, clear_component)
                        .zip(chunk.iter_slices::<bool>(clear_component))
                    {
                        if time != TimeInt::STATIC
                            && (current == entity || recursive.iter().next() == Some(true))
                        {
                            ensure!(
                                total_events + clears.len() < MAX_EVENTS,
                                "State clear budget exceeded"
                            );
                            clears.insert((time.as_i64(), row.as_u128()));
                        }
                    }
                }
                ancestor = current.parent();
            }
            total_events += clears.len();
            let start = lane_offset.saturating_sub(total_lanes).min(instance_count);
            let take = remaining.min(instance_count - start);
            if take > 0 {
                let mut extracted = if suppressed {
                    (0..instance_count)
                        .map(|i| Lane {
                            source_instance: i as u32,
                            phases: vec![],
                        })
                        .collect()
                } else {
                    super::lanes(
                        &rows,
                        &clears.into_iter().collect::<Vec<_>>(),
                        &configuration,
                        instance_count,
                        query_window,
                    )?
                };
                let mut lanes = extracted.drain(start..start + take).collect::<Vec<_>>();
                if static_data {
                    for lane in &mut lanes {
                        for phase in &mut lane.phases {
                            if phase.source_start == Some(query_window[0])
                                && phase.content.is_some()
                            {
                                phase.source_start = None;
                            }
                        }
                    }
                }
                remaining -= take;
                groups.push(StateGroup {
                    entity_idx: *id,
                    entity_path: path.clone(),
                    component: component.to_string(),
                    static_data,
                    source_instance_count: instance_count,
                    lanes,
                });
            }
            total_lanes = total_lanes
                .checked_add(instance_count)
                .context("State lane count overflow")?;
        }
        Ok(StatePanel {
            window,
            groups,
            lane_offset,
            total_lanes,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pinned_polymorphic_labels_nulls_and_float_precision_are_explicit() -> Result<()> {
        assert_eq!(
            labels(&StringArray::from(vec![Some(""), None, Some("go")]))?,
            vec![Some("".into()), None, Some("go".into())]
        );
        assert_eq!(
            labels(&BooleanArray::from(vec![Some(true), None, Some(false)]))?,
            vec![Some("true".into()), None, Some("false".into())]
        );
        assert_eq!(
            labels(&Float64Array::from(vec![
                1.0,
                -0.0,
                f64::NAN,
                f64::INFINITY
            ]))?,
            vec![
                Some("1".into()),
                Some("0".into()),
                Some("NaN".into()),
                Some("inf".into())
            ]
        );
        let large = u64::MAX;
        assert_eq!(
            labels(&UInt64Array::from(vec![large]))?[0],
            Some(format!("{}", large as f64))
        );
        Ok(())
    }
    #[test]
    fn actual_sdk_bootstrap_next_boundary_clears_and_reverse() -> Result<()> {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("states_source").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "machine",
            &a::StateConfiguration::new()
                .with_values(["idle", "moving"])
                .with_labels(["Idle", "Moving"])
                .with_colors([[11, 22, 33, 128], [44, 55, 66, 255]]),
        )?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "machine",
            &a::StateChange::new().with_state_opt([Some("idle"), Some("ready")]),
        )?;
        rec.set_time_sequence("frame", 5);
        rec.log(
            "machine",
            &a::StateChange::new().with_state_opt([Some("moving"), None]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("machine", &a::Clear::recursive())?;
        rec.set_time_sequence("frame", 20);
        rec.log("machine", &a::StateChange::single("idle"))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in memory.take() {
            hub.ingest(&msg)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let paths = vec![(7, "machine".into(), None)];
        let panel = hub.state_timeline_window(&store, "frame", 9, &paths, [2, 12], 0, 8)?;
        assert_eq!(panel.total_lanes, 2);
        let first = &panel.groups[0].lanes[0];
        assert_eq!(first.phases[0].start, 2);
        assert_eq!(first.phases[0].source_start, Some(0));
        assert_eq!(first.phases[0].source_end, Some(5));
        assert_eq!(
            first.phases[0].content.as_ref().unwrap().rgba,
            [11, 22, 33, 128]
        );
        assert_eq!(first.phases[1].start, 5);
        assert_eq!(first.phases[1].source_end, Some(10));
        assert!(first.phases[2].content.is_none());
        assert_eq!(first.phases[2].source_end, Some(20));
        let ranges = BTreeMap::from([("machine".to_owned(), [4, 6])]);
        let clipped = hub.state_timeline_window_with_ranges(
            &store,
            "frame",
            9,
            &paths,
            [2, 12],
            0,
            8,
            &ranges,
        )?;
        assert_eq!(clipped.window, [2, 12]);
        assert_eq!(clipped.groups[0].lanes[0].phases[0].start, 4);
        assert_eq!(clipped.groups[0].lanes[0].phases[1].end, 6);
        let ranges = BTreeMap::from([("machine".to_owned(), [40, 60])]);
        let excluded = hub.state_timeline_window_with_ranges(
            &store,
            "frame",
            9,
            &paths,
            [2, 12],
            0,
            8,
            &ranges,
        )?;
        assert_eq!(excluded.total_lanes, 2);
        assert!(excluded.groups[0].lanes.iter().all(|l| l.phases.is_empty()));
        let styles = BTreeMap::from([(
            "machine".to_owned(),
            StateStyleOverride {
                values: Some(vec!["idle".into(), "moving".into()]),
                labels: Some(vec!["Override idle".into()]),
                visible: Some(vec![false, true]),
                fallback: false,
                ..Default::default()
            },
        )]);
        let styled = hub.state_timeline_window_with_settings(
            &store,
            "frame",
            9,
            &paths,
            [2, 12],
            0,
            8,
            &BTreeMap::new(),
            &styles,
        )?;
        assert!(styled.groups[0].lanes[0].phases[0].content.is_none());
        assert_eq!(
            styled.groups[0].lanes[0].phases[1]
                .content
                .as_ref()
                .unwrap()
                .label,
            "moving"
        );
        let empty = hub.state_timeline_window(&store, "frame", 9, &paths, [-30, -20], 0, 8)?;
        assert_eq!(empty.total_lanes, 2);
        assert_eq!(
            serde_json::to_value(panel)?,
            serde_json::to_value(hub.state_timeline_window(
                &store,
                "frame",
                9,
                &paths,
                [2, 12],
                0,
                8
            )?)?
        );
        Ok(())
    }
}
