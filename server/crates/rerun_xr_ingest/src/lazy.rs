use anyhow::{Context, Result, ensure};
use re_chunk_index::ChunkProvider;
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, LazyStore};
use re_entity_db::EntityDb;
use re_log_encoding::rrd::RrdChunkProvider;
use re_log_types::EntityPath;
use re_sdk_types::archetypes::Points3D;
use serde::Serialize;
use std::{path::Path, sync::Arc};

#[derive(Debug, Serialize)]
pub struct LazySample {
    pub store_id: String,
    pub entity: String,
    pub timeline: String,
    pub time: i64,
    pub manifest_chunks: usize,
    pub loaded_chunks: u64,
    pub loaded_entity_paths: Vec<String>,
    pub point_count: Option<usize>,
}

/// Read footer metadata first, then materialize only one entity's latest-at chunks.
pub async fn sample(
    path: &Path,
    timeline: &str,
    time: i64,
    entity: &EntityPath,
) -> Result<LazySample> {
    let file = std::fs::File::open(path)?;
    let footer = re_log_encoding::read_rrd_footer(&file)
        .await?
        .context("RRD has no footer manifest; selective paging is unavailable")?;
    let mut recordings = footer
        .manifests
        .into_iter()
        .filter(|(id, _)| id.is_recording());
    let (id, raw) = recordings
        .next()
        .context("Manifest contains no recording")?;
    ensure!(
        recordings.next().is_none(),
        "This spike requires one recording per file"
    );
    let provider = Arc::new(RrdChunkProvider::from_reader(
        file,
        path.display().to_string(),
        Arc::new(raw),
    )?);
    let manifest_chunks = provider.manifest().col_chunk_ids().len();
    let lazy = LazyStore::new(provider);
    let timeline_name = lazy
        .timeline_ranges()
        .values()
        .flat_map(|ranges| ranges.keys())
        .find(|name| name.as_str() == timeline)
        .copied()
        .with_context(|| format!("Timeline {timeline:?} is absent from manifest"))?;
    let query = LatestAtQuery::new(timeline_name, time);
    let selected = lazy.latest_at_relevant_chunks_for_all_components(
        ChunkTrackingMode::Report,
        &query,
        entity,
        true,
    );
    let ids: Vec<_> = selected.missing_virtual.into_iter().collect();
    ensure!(
        !ids.is_empty(),
        "Manifest has no data for entity {entity} at time {time}"
    );
    let chunks = lazy.load_chunks(&ids).await?;
    let mut loaded_entity_paths: Vec<_> = chunks
        .iter()
        .map(|chunk| chunk.entity_path().to_string())
        .collect();
    loaded_entity_paths.sort();
    loaded_entity_paths.dedup();
    let mut db = EntityDb::new(id.clone());
    for chunk in chunks {
        db.add_chunk(&chunk)?;
    }
    let component = Points3D::descriptor_positions().component;
    let point_count = db
        .latest_at(&query, entity, [component])
        .component_batch_raw(component)
        .map(|array| array.len());
    Ok(LazySample {
        store_id: id.to_string(),
        entity: entity.to_string(),
        timeline: timeline.to_owned(),
        time,
        manifest_chunks,
        loaded_chunks: lazy.chunks_loaded(),
        loaded_entity_paths,
        point_count,
    })
}
