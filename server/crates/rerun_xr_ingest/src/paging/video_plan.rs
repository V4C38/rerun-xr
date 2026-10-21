//! Additional leased packet pages for decoder-credit continuation and JPEG seeks.
use super::{budget::PageTicket, plan::CompiledPage, source::PagedSource};
use anyhow::{Result, ensure};
use std::collections::{BTreeMap, BTreeSet};
impl PagedSource {
    /// `None` means this path uses an immutable AssetVideo already held by the
    /// authoritative scene. Native stream reads preserve lifetime-global offsets.
    #[allow(clippy::too_many_arguments)]
    pub fn video_page_plan(
        &self,
        metadata: &crate::StoreHub,
        control_cursor: i64,
        store: &str,
        timeline: &str,
        path: &str,
        cursor: i64,
        from: Option<usize>,
        fallback: bool,
        ticket: &PageTicket,
    ) -> Result<Option<CompiledPage>> {
        self.validate_source()?;
        ticket.check()?;
        let Some(selection) = self
            .videos
            .select(store, timeline, path, cursor, None, ticket)?
        else {
            return Ok(None);
        };
        let (samples, bytes) = if fallback {
            let start = selection.seek_start()?;
            let end = selection
                .len()
                .min(selection.target_index.saturating_add(65));
            let samples = end.saturating_sub(start);
            ensure!(
                (1..=4096).contains(&samples),
                "JPEG preceding-keyframe GOP exceeds4096-sample decode budget"
            );
            let mut bytes = 0u64;
            for index in start..end {
                ticket.check()?;
                bytes = bytes
                    .checked_add(selection.row(index)?.bytes)
                    .filter(|bytes| *bytes <= 64 * 1024 * 1024)
                    .ok_or_else(|| {
                        anyhow::anyhow!("JPEG preceding-keyframe GOP exceeds64MiB decode budget")
                    })?;
            }
            (samples, 64 * 1024 * 1024)
        } else {
            (32, 8 * 1024 * 1024 - 4096)
        };
        let mut chunks = selection.dependencies(from, samples, bytes, ticket)?;
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, r)| r)
            .ok_or_else(|| anyhow::anyhow!("Unknown video metadata source"))?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .ok_or_else(|| anyhow::anyhow!("Unknown video timeline"))?;
        let path_key = re_log_types::EntityPath::parse_forgiving(path);
        let engine = recording.db.storage_engine();
        // The source packet's own chunk is not always the complete latest-at
        // dependency set. Overlapping virtual chunk ranges must be resolved at
        // each future packet cursor before the pinned query engine can return
        // that original row (including ACK pages beyond the displayed cursor).
        let sample_component = re_sdk_types::archetypes::VideoStream::descriptor_sample().component;
        let first = from.map(Ok).unwrap_or_else(|| selection.seek_start())?;
        let mut admitted_bytes = 0usize;
        for ordinal in first..selection.len().min(first.saturating_add(samples)) {
            ticket.check()?;
            let packet = selection.row(ordinal)?;
            let needed = usize::try_from(packet.bytes)?.saturating_add(16);
            if needed > bytes.saturating_sub(admitted_bytes) {
                break;
            }
            admitted_bytes += needed;
            let relevant = engine.store().latest_at_relevant_chunks_for_components(
                re_chunk_store::ChunkTrackingMode::Report,
                &re_chunk_store::LatestAtQuery::new(name, packet.time),
                &path_key,
                &[sample_component],
            );
            chunks.extend(relevant.missing_virtual);
            chunks.extend(relevant.chunks.into_iter().map(|chunk| chunk.id()));
        }
        let schema = engine.store().schema();
        let components = schema
            .all_components_for_entity(&path_key)
            .into_iter()
            .flatten()
            .copied()
            .filter(|component| {
                schema
                    .entity_component_descriptor(&path_key, *component)
                    .and_then(|d| d.archetype)
                    .is_some_and(|a| {
                        matches!(
                            a.as_str(),
                            "rerun.archetypes.VideoStream"
                                | "rerun.archetypes.VideoFrameReference"
                                | "rerun.archetypes.AssetVideo"
                                | "rerun.archetypes.Clear"
                        )
                    })
            })
            .collect::<Vec<_>>();
        let result = engine.store().latest_at_relevant_chunks_for_components(
            re_chunk_store::ChunkTrackingMode::Report,
            &re_chunk_store::LatestAtQuery::new(name, control_cursor),
            &path_key,
            &components,
        );
        chunks.extend(result.missing_virtual);
        chunks.extend(result.chunks.into_iter().map(|chunk| chunk.id()));
        let mut ancestor = Some(path_key);
        let clear = re_sdk_types::archetypes::Clear::descriptor_is_recursive().component;
        while let Some(path) = ancestor {
            let result = engine.store().latest_at_relevant_chunks_for_components(
                re_chunk_store::ChunkTrackingMode::Report,
                &re_chunk_store::LatestAtQuery::new(name, control_cursor),
                &path,
                &[clear],
            );
            chunks.extend(result.missing_virtual);
            chunks.extend(result.chunks.into_iter().map(|chunk| chunk.id()));
            ancestor = path.parent();
        }
        ensure!(
            chunks.len() <= 65536,
            "Video dependency page exceeds chunk admission"
        );
        Ok(Some(CompiledPage {
            store: store.into(),
            timeline: timeline.into(),
            cursor,
            chunks: BTreeMap::from([(store.into(), chunks)]),
            visible_paths: BTreeSet::from([path.into()]),
            dependency_paths: BTreeSet::new(),
        }))
    }
}
