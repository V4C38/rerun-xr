//! State-only page dependencies: window bounds, next transition, stable shape and recursive clears.
use crate::{
    StoreHub,
    paging::{budget::PageTicket, index::TimeKey, plan::CompiledPage, source::PagedSource},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath};
use re_sdk_types::{Archetype as _, archetypes as a};
use std::collections::{BTreeMap, BTreeSet};
impl PagedSource {
    #[allow(clippy::too_many_arguments)]
    pub fn state_timeline_page_plan(
        &self,
        metadata: &StoreHub,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        binding: Option<&str>,
        window: [i64; 2],
        ticket: &PageTicket,
    ) -> Result<CompiledPage> {
        self.validate_source()?;
        ticket.check()?;
        ensure!(window[0] <= window[1], "Reversed state page window");
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, r)| r)
            .context("Unknown state page recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown state page timeline")?;
        let key = EntityPath::from(path);
        let component = if let Some(binding) = binding {
            recording
                .source_descriptors(&key)
                .into_iter()
                .find(|d| d.component == binding)
                .context("Unknown state component binding")?
                .component
        } else {
            a::StateChange::descriptor_state().component
        };
        let engine = recording.db.storage_engine();
        let source = engine.store();
        let mut ids = BTreeSet::new();
        let mut dependencies = BTreeSet::new();
        let mut add = |result: re_chunk_store::QueryResults| -> Result<()> {
            ids.extend(result.missing_virtual);
            ids.extend(result.chunks.into_iter().map(|c| c.id()));
            ensure!(ids.len() <= 65536, "State page dependency bound exceeded");
            Ok(())
        };
        let query = RangeQuery::new(name, AbsoluteTimeRange::new(window[0], window[1]))
            .include_extended_bounds(true);
        let time_key = TimeKey {
            store: store.into(),
            entity: key.to_string(),
            timeline: timeline.into(),
            component: component.to_string(),
        };
        ensure!(
            self.index.range_count(&time_key, window, ticket)? <= super::MAX_EVENTS as u64,
            "State window exceeds event admission; narrow window"
        );
        add(source.range_relevant_chunks(ChunkTrackingMode::Report, &query, &key, component))?;
        let mut samples = BTreeSet::from([window[0]]);
        if let Some(entry) = self.index.entry(&time_key) {
            samples.insert(entry.first);
        }
        if let Some(after) = self.index.neighbor(&time_key, window[1], 1, ticket)? {
            samples.insert(after);
        }
        for time in samples {
            add(source.latest_at_relevant_chunks_for_components(
                ChunkTrackingMode::Report,
                &LatestAtQuery::new(name, time),
                &key,
                &[component],
            ))?;
        }
        let configs = a::StateConfiguration::all_components()
            .iter()
            .map(|d| d.component)
            .collect::<Vec<_>>();
        add(source.latest_at_relevant_chunks_for_components(
            ChunkTrackingMode::Report,
            &LatestAtQuery::new(name, cursor),
            &key,
            &configs,
        ))?;
        let clear = a::Clear::descriptor_is_recursive().component;
        let mut ancestor = Some(key.clone());
        while let Some(current) = ancestor {
            dependencies.insert(current.to_string());
            add(source.range_relevant_chunks(ChunkTrackingMode::Report, &query, &current, clear))?;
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
        ticket.check()?;
        Ok(CompiledPage {
            store: store.into(),
            timeline: timeline.into(),
            cursor,
            chunks: BTreeMap::from([(store.into(), ids)]),
            visible_paths: BTreeSet::from([path.into()]),
            dependency_paths: dependencies,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::paging::{
        budget::{PageBudget, PageGeneration},
        snapshot::PageCache,
        source::{PagingLimits, PagingProgress},
    };
    use std::sync::{Arc, Mutex};
    #[tokio::test]
    async fn indexed_state_window_matches_eager_bootstrap_future_clear_and_stable_shape()
    -> Result<()> {
        let temp = tempfile::tempdir()?;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("categorical_paged").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "state",
            &a::StateConfiguration::new()
                .with_values(["idle", "run"])
                .with_colors([[50, 100, 150, 128], [200, 100, 40, 255]]),
        )?;
        for (time, values) in [
            (0, vec![Some("idle"), Some("ready")]),
            (5, vec![Some("run"), None]),
            (20, vec![Some("idle"), Some("done")]),
        ] {
            rec.set_time_sequence("frame", time);
            rec.log("state", &a::StateChange::new().with_state_opt(values))?;
        }
        rec.set_time_sequence("frame", 10);
        rec.log("state", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let messages = memory.take();
        let mut eager = StoreHub::default();
        for msg in &messages {
            eager.ingest(msg)?;
        }
        let file = temp.path().join("states.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let budget = PageBudget::new(128 * 1024 * 1024)?;
        let paged = PagedSource::open(
            &file,
            &temp.path().join("index"),
            budget.clone(),
            PagingLimits::default(),
            &ticket,
            Arc::new(Mutex::new(PagingProgress::default())),
        )
        .await?
        .unwrap();
        let metadata = paged.metadata()?;
        let store = metadata
            .catalog()
            .into_iter()
            .find(|c| c.recording)
            .unwrap()
            .store_id;
        let paths = vec![(9, "state".into(), None)];
        let mut cache = PageCache::new(paged.clone(), 32 * 1024 * 1024)?;
        for window in [[2, 7], [7, 12], [-30, -20], [12, 19], [19, 24], [2, 7]] {
            let plan = paged.state_timeline_page_plan(
                &metadata, &store, "frame", 9, "state", None, window, &ticket,
            )?;
            let mut snapshot = cache.prepare(&plan, &ticket).await?;
            let actual = snapshot.run(|hub| {
                Ok(serde_json::to_value(hub.state_timeline_window(
                    &store, "frame", 9, &paths, window, 0, 8,
                )?)?)
            })?;
            let expected = serde_json::to_value(
                eager.state_timeline_window(&store, "frame", 9, &paths, window, 0, 8)?,
            )?;
            assert_eq!(actual, expected, "window {window:?}");
        }
        assert!(budget.peak() <= budget.limit());
        Ok(())
    }
}
