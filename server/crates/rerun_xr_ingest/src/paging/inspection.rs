//! Exact offered-cursor source inspection without replacing an active scene.
use super::{budget::PageTicket, plan::CompiledPage, source::PagedSource};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery};
use re_log_types::EntityPath;
use std::collections::{BTreeMap, BTreeSet};
impl PagedSource {
    /// Raw source inspection queries the selected entity's components at the
    /// offered sample time. It must not apply a geometry delivery grid or use
    /// current playback residency as the source of historical values.
    pub fn inspection_page_plan(
        &self,
        metadata: &StoreHub,
        store_id: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        ticket: &PageTicket,
    ) -> Result<CompiledPage> {
        self.validate_source()?;
        ticket.check()?;
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store_id)
            .map(|(_, recording)| recording)
            .context("Unknown inspection recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown inspection timeline")?;
        let path = EntityPath::parse_forgiving(path);
        ensure!(
            recording.db.is_known_entity(&path),
            "Unknown inspection source entity"
        );
        let engine = recording.db.storage_engine();
        let source = engine.store();
        let components = source
            .schema()
            .all_components_for_entity(&path)
            .into_iter()
            .flatten()
            .copied()
            .collect::<Vec<_>>();
        ensure!(
            components.len() <= 65536,
            "Inspection component count exceeds source admission"
        );
        let result = source.latest_at_relevant_chunks_for_components(
            ChunkTrackingMode::Report,
            &LatestAtQuery::new(name, cursor),
            &path,
            &components,
        );
        let mut chunks = result.missing_virtual.into_iter().collect::<BTreeSet<_>>();
        chunks.extend(result.chunks.into_iter().map(|chunk| chunk.id()));
        ensure!(
            chunks.len() <= 65536,
            "Inspection source page exceeds chunk admission"
        );
        ticket.check()?;
        Ok(CompiledPage {
            store: store_id.into(),
            timeline: timeline.into(),
            cursor,
            chunks: BTreeMap::from([(store_id.into(), chunks)]),
            visible_paths: BTreeSet::from([path.to_string()]),
            dependency_paths: BTreeSet::new(),
        })
    }
}

#[cfg(all(test, feature = "ros"))]
mod tests {
    use super::*;
    use crate::paging::{
        budget::{PageBudget, PageGeneration},
        snapshot::PageCache,
        source::{PagingLimits, PagingProgress},
    };
    use std::sync::{Arc, Mutex};
    fn translation(hub: &StoreHub, store: &str, cursor: i64) -> Result<String> {
        let recording = hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, recording)| recording)
            .context("Missing inspection source")?;
        let component = re_sdk_types::archetypes::Transform3D::descriptor_translation().component;
        let latest = recording.db.latest_at(
            &LatestAtQuery::new(
                re_log_types::TimelineName::from_static_str("recording"),
                cursor,
            ),
            &EntityPath::parse_forgiving("/world"),
            [component],
        );
        Ok(format!(
            "{:?}",
            latest
                .component_batch_raw(component)
                .context("Missing exact inspected translation")?
        ))
    }
    #[tokio::test]
    async fn offered_old_source_rows_do_not_replace_or_cancel_current_playback_pages() -> Result<()>
    {
        let temp = tempfile::tempdir()?;
        let messages = crate::pose_fixture::fixture(&temp.path().join("assets"))?;
        let file = temp.path().join("inspection.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let lifetime = PageGeneration::default();
        let ticket = lifetime.next();
        let budget = PageBudget::new(128 * 1024 * 1024)?;
        let source = PagedSource::open(
            &file,
            &temp.path().join("index"),
            budget.clone(),
            PagingLimits::default(),
            &ticket,
            Arc::new(Mutex::new(PagingProgress::default())),
        )
        .await?
        .context("No paged source")?;
        let metadata = source.metadata()?;
        let store = metadata
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .context("No source recording")?
            .store_id;
        let before = crate::pose_fixture::BASE;
        let current = before + 5 * crate::pose_fixture::STEP;
        let current_plan = source.inspection_page_plan(
            &metadata,
            &store,
            "recording",
            current,
            "/world",
            &ticket,
        )?;
        let mut active_cache = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
        let mut active = active_cache.prepare(&current_plan, &ticket).await?;
        let current_value = active.run(|hub| translation(hub, &store, current))?;
        let inspection_generation = PageGeneration::default();
        let inspection_ticket = inspection_generation.next();
        let offered = source.inspection_page_plan(
            &metadata,
            &store,
            "recording",
            before,
            "/world",
            &inspection_ticket,
        )?;
        let mut inspection_cache = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
        let mut inspection = inspection_cache
            .prepare(&offered, &inspection_ticket)
            .await?;
        let old_value = inspection.run(|hub| translation(hub, &store, before))?;
        assert_ne!(old_value, current_value);
        let mut eager = StoreHub::default();
        for message in &messages {
            eager.ingest(message)?;
        }
        assert_eq!(old_value, translation(&eager, &store, before)?);
        assert_eq!(
            active.run(|hub| translation(hub, &store, current))?,
            current_value
        );
        inspection_generation.cancel();
        assert!(inspection.run(|_| Ok(())).is_err());
        assert_eq!(
            active.run(|hub| translation(hub, &store, current))?,
            current_value
        );
        ticket.check()?;
        assert!(budget.peak() <= budget.limit());
        Ok(())
    }
}
