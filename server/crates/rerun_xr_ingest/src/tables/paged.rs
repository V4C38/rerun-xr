//! Sparse source-index row clocks; never maps a full history or borrows playback residency.
use super::{Direction, Request, Settings};
use crate::paging::{
    budget::PageTicket,
    context::SourceIndexScope,
    index::{IndexEntry, TimeIndex},
    plan::CompiledPage,
    source::PagedSource,
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::{
    ChunkTrackingMode, ColumnDescriptor, LatestAtQuery, QueryExpression, StaticColumnSelection,
};
use re_dataframe::QueryEngine;
use re_log_types::{EntityPath, TimelineName};
use std::{
    cmp::Reverse,
    collections::{BTreeMap, BTreeSet, BinaryHeap},
};
const MAX_KEYS: usize = 8192;
fn entries<'a>(
    index: &'a TimeIndex,
    store: &str,
    name: TimelineName,
    schema: &[ColumnDescriptor],
    settings: &Settings,
) -> Result<Vec<&'a IndexEntry>> {
    let mut result = Vec::new();
    let mut hashes = BTreeSet::new();
    let mut ancestors = BTreeSet::new();
    for column in schema {
        if let ColumnDescriptor::Component(c) = column {
            let eligible = settings.not_null.as_ref().is_none_or(|v| {
                EntityPath::parse_forgiving(&v.entity_path) == c.entity_path
                    && v.component == c.component.as_str()
            });
            if !eligible {
                continue;
            }
            let path = c.entity_path.to_string();
            let key = crate::paging::index::TimeKey {
                store: store.into(),
                entity: path,
                timeline: name.to_string(),
                component: c.component.to_string(),
            };
            if let Some(entry) = index.entry(&key)
                && entry.records > 0
                && hashes.insert(entry.sha256.as_str())
            {
                result.push(entry);
                ensure!(
                    result.len() <= MAX_KEYS,
                    "Table source clock key budget is8192"
                );
            }
            let mut parent = Some(c.entity_path.clone());
            while let Some(path) = parent {
                parent = path.parent();
                ancestors.insert(path);
                ensure!(
                    ancestors.len() <= MAX_KEYS,
                    "Table ancestor clock budget is8192"
                );
            }
        }
    }
    let component = re_sdk_types::archetypes::Clear::descriptor_is_recursive().component;
    for path in ancestors {
        let key = crate::paging::index::TimeKey {
            store: store.into(),
            entity: path.to_string(),
            timeline: name.to_string(),
            component: component.to_string(),
        };
        if let Some(entry) = index.entry(&key)
            && entry.records > 0
            && hashes.insert(entry.sha256.as_str())
        {
            result.push(entry);
            ensure!(
                result.len() <= MAX_KEYS,
                "Table source clock key budget is8192"
            );
        }
    }
    Ok(result)
}
fn initial(
    index: &TimeIndex,
    entry: &IndexEntry,
    settings: &Settings,
    request: &Request,
    ticket: &PageTicket,
) -> Result<Option<i64>> {
    let range = settings.range.unwrap_or([i64::MIN, i64::MAX]);
    let value = match (request.direction, request.anchor) {
        (Direction::After, Some(anchor)) => {
            if anchor < range[0] {
                if entry.first >= range[0] {
                    Some(entry.first)
                } else {
                    index.neighbor(&entry.key, range[0] - 1, 1, ticket)?
                }
            } else {
                index.neighbor(&entry.key, anchor, 1, ticket)?
            }
        }
        (Direction::Before, Some(anchor)) => {
            if anchor > range[1] {
                if entry.last <= range[1] {
                    Some(entry.last)
                } else {
                    index.neighbor(&entry.key, range[1] + 1, -1, ticket)?
                }
            } else {
                index.neighbor(&entry.key, anchor, -1, ticket)?
            }
        }
        (Direction::After, None) => {
            if entry.first >= range[0] {
                Some(entry.first)
            } else {
                index.neighbor(&entry.key, range[0] - 1, 1, ticket)?
            }
        }
        (Direction::Before, None) => {
            if entry.last <= range[1] {
                Some(entry.last)
            } else {
                index.neighbor(&entry.key, range[1] + 1, -1, ticket)?
            }
        }
    };
    Ok(value.filter(|t| *t >= range[0] && *t <= range[1]))
}
pub(super) fn window(
    scope: &SourceIndexScope,
    store: &str,
    name: TimelineName,
    schema: &[ColumnDescriptor],
    settings: &Settings,
    request: &Request,
) -> Result<BTreeSet<i64>> {
    scope.ticket.check()?;
    let _scratch = scope.index.reserve_scratch(4 * 1024 * 1024)?;
    let keys = entries(&scope.index, store, name, schema, settings)?;
    let mut heap = BinaryHeap::with_capacity(keys.len());
    let order = |t: i64| {
        if request.direction == Direction::After {
            t as i128
        } else {
            -(t as i128)
        }
    };
    for (i, key) in keys.iter().enumerate() {
        if let Some(t) = initial(&scope.index, key, settings, request, &scope.ticket)? {
            heap.push(Reverse((order(t), i, t)));
        }
    }
    let mut output = BTreeSet::new();
    let range = settings.range.unwrap_or([i64::MIN, i64::MAX]);
    while let Some(Reverse((_, i, t))) = heap.pop() {
        scope.ticket.check()?;
        output.insert(t);
        if output.len() > request.rows {
            break;
        }
        if let Some(next) = scope.index.neighbor(
            &keys[i].key,
            t,
            if request.direction == Direction::After {
                1
            } else {
                -1
            },
            &scope.ticket,
        )? && next >= range[0]
            && next <= range[1]
        {
            heap.push(Reverse((order(next), i, next)));
        }
    }
    Ok(output)
}
pub struct PlannedTablePage {
    pub page: CompiledPage,
    /// Exact pre-filter source clocks, including clear-only scan candidates.
    pub candidates: Vec<i64>,
    _metadata: std::sync::Arc<crate::paging::budget::PageCharge>,
}
impl std::ops::Deref for PlannedTablePage {
    type Target = CompiledPage;
    fn deref(&self) -> &Self::Target {
        &self.page
    }
}
impl PagedSource {
    /// Admission for an independent table request. Caller keeps the returned snapshot lease;
    /// it never submits/replaces/cancels the active playback Worker generation.
    #[allow(clippy::too_many_arguments)]
    pub fn table_page_plan(
        &self,
        metadata: &crate::StoreHub,
        store: &str,
        default_timeline: &str,
        paths: &[(u32, String)],
        settings: &Settings,
        request: &Request,
        ticket: &PageTicket,
    ) -> Result<PlannedTablePage> {
        self.validate_source()?;
        let _scratch = self.index.reserve_scratch(4 * 1024 * 1024)?;
        settings.validate()?;
        request.validate()?;
        ensure!(
            paths.len() <= super::MAX_VIEW_PATHS,
            "Table membership budget exceeded"
        );
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, r)| r)
            .context("Unknown table recording")?;
        let timeline = settings.timeline.as_deref().unwrap_or(default_timeline);
        let timeless = recording.db.timelines().is_empty();
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown table timeline")?;
        let engine = QueryEngine {
            engine: recording.db.storage_engine_arc(),
        };
        let schema = engine
            .schema_for_query(&QueryExpression {
                view_contents: Some(
                    paths
                        .iter()
                        .map(|(_, p)| (EntityPath::parse_forgiving(p), None))
                        .collect(),
                ),
                filtered_index: (!timeless).then_some(name),
                include_semantically_empty_columns: false,
                include_tombstone_columns: false,
                include_static_columns: StaticColumnSelection::Both,
                ..Default::default()
            })
            .indices_and_components();
        ensure!(
            schema.len() <= super::MAX_SCHEMA_COLUMNS,
            "Table schema budget exceeded"
        );
        let scope = SourceIndexScope {
            index: self.index.clone(),
            stores: std::sync::Arc::new(BTreeSet::from([store.into()])),
            ticket: ticket.clone(),
            uniform: self.uniform.clone(),
            video: self.videos.clone(),
        };
        let times = if timeless {
            BTreeSet::from([0])
        } else {
            window(&scope, store, name, &schema, settings, request)?
        };
        let paged = self
            .stores
            .get(store)
            .context("Unknown table paged store")?;
        let metadata_engine = recording.db.storage_engine();
        let metadata_store = metadata_engine.store();
        let mut chunks = BTreeSet::new();
        let mut queries = 0usize;
        let mut dependencies = BTreeSet::new();
        for (_, path) in paths {
            let mut entity = Some(EntityPath::parse_forgiving(path));
            while let Some(path) = entity {
                entity = path.parent();
                dependencies.insert(path);
                ensure!(
                    dependencies.len() <= MAX_KEYS,
                    "Table dependency path budget exceeded"
                );
            }
        }
        let mut add = |result: re_chunk_store::QueryResults| -> Result<()> {
            queries += 1;
            ensure!(queries <= 65536, "Table dependency work budget exceeded");
            chunks.extend(result.missing_virtual);
            chunks.extend(result.chunks.into_iter().map(|c| c.id()));
            ensure!(chunks.len() <= 65536, "Table chunk admission exceeded");
            Ok(())
        };
        for &time in &times {
            for (_, path) in paths {
                ticket.check()?;
                add(paged.lazy.latest_at_relevant_chunks_for_all_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(name, time),
                    &EntityPath::parse_forgiving(path),
                    true,
                ))?;
            }
            for path in &dependencies {
                ticket.check()?;
                add(metadata_store.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(name, time),
                    path,
                    &[re_sdk_types::archetypes::Clear::descriptor_is_recursive().component],
                ))?;
            }
        }
        let bytes = paths.iter().map(|(_, p)| p.len() as u64 + 96).sum::<u64>()
            + dependencies
                .iter()
                .map(|p| p.to_string().len() as u64 + 96)
                .sum::<u64>()
            + chunks.len() as u64 * 64
            + 4096;
        let metadata_charge = self.budget.reserve(bytes)?;
        Ok(PlannedTablePage {
            candidates: times.iter().copied().collect(),
            page: CompiledPage {
                store: store.into(),
                timeline: timeline.into(),
                cursor: request.anchor.unwrap_or(0),
                chunks: BTreeMap::from([(store.into(), chunks)]),
                visible_paths: paths.iter().map(|(_, p)| p.clone()).collect(),
                dependency_paths: dependencies.iter().map(ToString::to_string).collect(),
            },
            _metadata: metadata_charge,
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
    async fn timeless_source_page_preserves_static_identity_and_original_rowid() -> Result<()> {
        let temp = tempfile::tempdir()?;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("static_paged_table").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "static",
            &re_sdk_types::archetypes::TextDocument::new("authored static text"),
        )?;
        rec.flush_blocking()?;
        let messages = memory.take();
        let file = temp.path().join("static.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let mut eager = crate::StoreHub::default();
        for msg in &messages {
            eager.ingest(msg)?;
        }
        let store = eager.catalog()[0].store_id.clone();
        let paths = vec![(1, "/static".into())];
        let settings = Settings::default();
        let request = Request::default();
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let budget = PageBudget::new(128 * 1024 * 1024)?;
        let source = PagedSource::open(
            &file,
            &temp.path().join("index"),
            budget,
            PagingLimits::default(),
            &ticket,
            Arc::new(Mutex::new(PagingProgress::default())),
        )
        .await?
        .context("RRD footer missing")?;
        let mut metadata = source.metadata()?;
        let compiled = source.with_metadata(&mut metadata, &ticket, |hub| {
            source.table_page_plan(
                hub,
                &store,
                crate::navigation::STATIC_TIMELINE,
                &paths,
                &settings,
                &request,
                &ticket,
            )
        })?;
        let mut cache = PageCache::new(source, 64 * 1024 * 1024)?;
        let mut snapshot = cache.prepare(&compiled, &ticket).await?;
        let expected = eager.table_page(
            &store,
            crate::navigation::STATIC_TIMELINE,
            &paths,
            &settings,
            &request,
        )?;
        let actual = snapshot.run(|hub| {
            hub.table_page(
                &store,
                crate::navigation::STATIC_TIMELINE,
                &paths,
                &settings,
                &request,
            )
        })?;
        assert_eq!(
            serde_json::to_value(&expected)?,
            serde_json::to_value(&actual)?
        );
        assert_eq!(actual.rows[0].time, None);
        assert!(actual.rows[0].cells[0].source_row_id.is_some());
        assert_eq!(actual.rows[0].cells[0].source_time, None);
        assert!(
            metadata
                .recordings
                .values()
                .all(|r| r.db.timelines().is_empty())
        );
        Ok(())
    }
    #[tokio::test]
    async fn ordinary_rrd_exact_keysets_sparse_latest_clear_reverse_without_history_residency()
    -> Result<()> {
        let temp = tempfile::tempdir()?;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("paged_table").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "group/static",
            &re_sdk_types::archetypes::TextDocument::new("actual static row"),
        )?;
        for frame in 0..96 {
            rec.set_time_sequence("frame", frame);
            if frame == 45 {
                rec.log("group", &re_sdk_types::archetypes::Clear::recursive())?;
            } else {
                rec.log(
                    "group/a",
                    &re_sdk_types::archetypes::Scalars::new([frame as f64 + 0.25]),
                )?;
                if frame % 3 == 0 {
                    rec.log(
                        "group/b",
                        &re_sdk_types::archetypes::Scalars::new([100. + frame as f64]),
                    )?;
                }
            }
            rec.flush_blocking()?;
        }
        let messages = memory.take();
        let file = temp.path().join("table.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let mut eager = crate::StoreHub::default();
        for m in &messages {
            eager.ingest(m)?;
        }
        let store = eager.catalog()[0].store_id.clone();
        let paths = vec![
            (1, "/group/a".into()),
            (2, "/group/b".into()),
            (3, "/group/static".into()),
        ];
        let lifetime = PageGeneration::default();
        let ticket = lifetime.next();
        let budget = PageBudget::new(256 * 1024 * 1024)?;
        let source = PagedSource::open(
            &file,
            &temp.path().join("index"),
            budget.clone(),
            PagingLimits::default(),
            &ticket,
            Arc::new(Mutex::new(PagingProgress::default())),
        )
        .await?
        .context("Ordinary RRD footer missing")?;
        let mut cache = PageCache::new(source.clone(), 64 * 1024 * 1024)?;
        for latest in [false, true] {
            for (anchor, direction) in [
                (None, Direction::After),
                (Some(80), Direction::Before),
                (Some(45), Direction::After),
                (Some(95), Direction::Before),
                (Some(3), Direction::After),
                (Some(80), Direction::Before),
            ] {
                let settings = Settings {
                    latest_at: latest,
                    ..Default::default()
                };
                let request = Request {
                    anchor,
                    direction,
                    rows: 5,
                    columns: 8,
                    ..Default::default()
                };
                let expected = eager.table_page(&store, "frame", &paths, &settings, &request)?;
                let mut metadata = source.metadata()?;
                let compiled = source.with_metadata(&mut metadata, &ticket, |hub| {
                    source
                        .table_page_plan(hub, &store, "frame", &paths, &settings, &request, &ticket)
                })?;
                assert!(
                    compiled.chunks[&store].len() < messages.len() / 2,
                    "A small table page loaded the entire recorded history"
                );
                let mut snapshot = cache.prepare(&compiled, &ticket).await?;
                let actual = snapshot
                    .run(|hub| hub.table_page(&store, "frame", &paths, &settings, &request))?;
                assert_eq!(
                    serde_json::to_value(&expected)?,
                    serde_json::to_value(&actual)?,
                    "paged table differs at {anchor:?}/{direction:?}/{latest}"
                );
            }
        }
        let mut metadata = source.metadata()?;
        let all = BTreeSet::from([store.clone()]);
        let scope = SourceIndexScope {
            index: source.index.clone(),
            stores: Arc::new(all),
            ticket: ticket.clone(),
            uniform: source.uniform.clone(),
            video: source.videos.clone(),
        };
        let before = budget.used();
        let _scratch = scope.index.reserve_scratch(4 * 1024 * 1024)?;
        assert!(budget.used() >= before + 1024 * 1024);
        drop(_scratch);
        let cancelled = lifetime.next();
        drop(cancelled);
        assert!(scope.ticket.check().is_err());
        let _ = &mut metadata;
        Ok(())
    }
}
