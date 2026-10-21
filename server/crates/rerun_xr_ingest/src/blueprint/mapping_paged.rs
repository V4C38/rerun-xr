//! Bounded original-component dependencies for instruction-scoped categorical queries.
use super::mappings::{Binding, Instruction};
use crate::{
    StoreHub,
    paging::{budget::PageTicket, index::TimeKey, plan::CompiledPage, source::PagedSource},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath};
#[cfg(test)]
use re_sdk_types::Archetype as _;
use re_sdk_types::archetypes as a;
use std::collections::{BTreeMap, BTreeSet};
impl PagedSource {
    /// Blueprint defaults/overrides are metadata, never fabricated recording rows.
    /// A state range includes original clears even when its values are blueprint-only.
    #[allow(clippy::too_many_arguments)]
    pub fn component_mapping_page_plan(
        &self,
        metadata: &StoreHub,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        instruction: &Instruction,
        targets: &BTreeSet<String>,
        state_window: Option<[i64; 2]>,
        ticket: &PageTicket,
    ) -> Result<CompiledPage> {
        self.validate_source()?;
        ticket.check()?;
        ensure!(
            targets.len() <= 1024,
            "Mapped page target allowance exceeded"
        );
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, r)| r)
            .context("Unknown mapped page recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown mapped page timeline")?;
        let entity = EntityPath::from(path);
        let dependencies = instruction.recording_dependencies(targets);
        let components = dependencies
            .iter()
            .map(re_types_core::ComponentIdentifier::try_new)
            .collect::<std::result::Result<Vec<_>, _>>()?;
        let engine = recording.db.storage_engine();
        let source = engine.store();
        let mut ids = BTreeSet::new();
        let mut paths = BTreeSet::new();
        let mut add = |result: re_chunk_store::QueryResults| -> Result<()> {
            ids.extend(result.missing_virtual);
            ids.extend(result.chunks.into_iter().map(|c| c.id()));
            ensure!(ids.len() <= 65536, "Mapped page chunk allowance exceeded");
            Ok(())
        };
        add(source.latest_at_relevant_chunks_for_components(
            ChunkTrackingMode::Report,
            &LatestAtQuery::new(name, cursor),
            &entity,
            &components,
        ))?;
        if let Some(window) = state_window {
            ensure!(window[0] <= window[1], "Reversed mapped state window");
            let range = RangeQuery::new(name, AbsoluteTimeRange::new(window[0], window[1]))
                .include_extended_bounds(true);
            let state = a::StateChange::descriptor_state().component;
            let value = match instruction.mappings.get(state.as_str()) {
                Some(Binding::SourceComponent { component, .. }) => {
                    Some(re_types_core::ComponentIdentifier::try_new(component)?)
                }
                Some(_) => None,
                None => Some(state),
            };
            if let Some(component) = value {
                let key = TimeKey {
                    store: store.into(),
                    entity: entity.to_string(),
                    timeline: timeline.into(),
                    component: component.to_string(),
                };
                ensure!(
                    self.index.range_count(&key, window, ticket)?
                        <= crate::state_timeline::MAX_EVENTS as u64,
                    "Mapped state window exceeds event allowance; narrow window"
                );
                add(source.range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &range,
                    &entity,
                    component,
                ))?;
                let mut times = BTreeSet::from([window[0]]);
                if let Some(entry) = self.index.entry(&key) {
                    times.insert(entry.first);
                }
                if let Some(after) = self.index.neighbor(&key, window[1], 1, ticket)? {
                    times.insert(after);
                }
                for time in times {
                    add(source.latest_at_relevant_chunks_for_components(
                        ChunkTrackingMode::Report,
                        &LatestAtQuery::new(name, time),
                        &entity,
                        &[component],
                    ))?;
                }
            }
            let clear = a::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(entity.clone());
            while let Some(current) = ancestor {
                paths.insert(current.to_string());
                add(source.range_relevant_chunks(
                    ChunkTrackingMode::Report,
                    &range,
                    &current,
                    clear,
                ))?;
                add(source.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(name, window[0]),
                    &current,
                    &[clear],
                ))?;
                add(source.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(name, cursor),
                    &current,
                    &[clear],
                ))?;
                ancestor = current.parent();
            }
        } else {
            let clear = a::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(entity.clone());
            while let Some(current) = ancestor {
                paths.insert(current.to_string());
                add(source.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(name, cursor),
                    &current,
                    &[clear],
                ))?;
                ancestor = current.parent();
            }
        }
        ticket.check()?;
        Ok(CompiledPage {
            store: store.into(),
            timeline: timeline.into(),
            cursor,
            chunks: BTreeMap::from([(store.into(), ids)]),
            visible_paths: BTreeSet::new(),
            dependency_paths: paths,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        blueprint::mapping_query::MappedSource,
        paging::{
            budget::{PageBudget, PageGeneration},
            snapshot::PageCache,
            source::{PagingLimits, PagingProgress},
        },
    };
    use std::sync::{Arc, Mutex};
    #[tokio::test]
    async fn mapping_original_rrd_pages_match_eager_defaults_clear_reverse_and_row_ids()
    -> Result<()> {
        let temp = tempfile::tempdir()?;
        let messages = crate::blueprint::mapping_fixture::messages()?;
        let file = temp.path().join("synthetic-original-mapping.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let mut eager = StoreHub::default();
        for message in &messages {
            eager.ingest(message)?;
        }
        let store = eager
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .context("recording")?
            .store_id;
        let blueprint = eager.recorded_blueprint(&store)?.context("blueprint")?;
        let view = Arc::new(
            blueprint
                .views
                .values()
                .find(|v| v.class_identifier == "StateTimeline")
                .context("state view")?
                .clone(),
        );
        let life = PageGeneration::default();
        let ticket = life.next();
        let budget = PageBudget::new(256 * 1024 * 1024)?;
        let paged = PagedSource::open(
            &file,
            &temp.path().join("index"),
            budget.clone(),
            PagingLimits::default(),
            &ticket,
            Arc::new(Mutex::new(PagingProgress::default())),
        )
        .await?
        .context("paged source")?;
        let metadata = paged.metadata()?;
        let key = TimeKey {
            store: store.clone(),
            entity: "/sensors/points".into(),
            timeline: "frame".into(),
            component: "sensor:axes".into(),
        };
        for (window, count) in [
            ([i64::MIN, i64::MAX], 3),
            ([0, 5], 2),
            ([6, 14], 0),
            ([15, i64::MAX], 1),
            ([i64::MIN, -1], 0),
        ] {
            assert_eq!(paged.index.range_count(&key, window, &ticket)?, count);
        }
        assert!(paged.index.range_count(&key, [5, 0], &ticket).is_err());
        let mut cache = PageCache::new(paged.clone(), 32 * 1024 * 1024)?;
        let targets = a::StateConfiguration::all_components()
            .iter()
            .chain(a::StateChange::all_components().iter())
            .map(|d| d.component.to_string())
            .collect();
        for window in [[-1, 7], [7, 12], [12, 20], [-1, 20], [-1, 7]] {
            for slot in view.mapping_instructions(&"/sensors/points".into())? {
                let instruction = slot.instruction.context("instruction")?;
                let mapped = MappedSource {
                    blueprint: blueprint.clone(),
                    view_id: view.id,
                    instruction: instruction.clone(),
                };
                let plan = paged.component_mapping_page_plan(
                    &metadata,
                    &store,
                    "frame",
                    15,
                    "/sensors/points",
                    &instruction,
                    &targets,
                    Some(window),
                    &ticket,
                )?;
                assert!(
                    plan.visible_paths.is_empty(),
                    "Dependencies must not alter visible membership"
                );
                let mappings = BTreeMap::from([("/sensors/points".into(), mapped)]);
                let query = |hub: &StoreHub| -> Result<serde_json::Value> {
                    Ok(serde_json::to_value(
                        hub.state_timeline_window_with_mappings(
                            &store,
                            "frame",
                            15,
                            &[(7, "/sensors/points".into(), None)],
                            window,
                            0,
                            8,
                            &BTreeMap::new(),
                            &BTreeMap::new(),
                            &mappings,
                        )?,
                    )?)
                };
                let expected = query(&eager)?;
                let mut snapshot = cache.prepare(&plan, &ticket).await?;
                let actual = snapshot.run(|hub| query(hub))?;
                assert_eq!(
                    actual, expected,
                    "window {window:?}, instruction {}",
                    instruction.id
                );
            }
        }
        assert!(budget.peak() <= budget.limit());
        Ok(())
    }
}
