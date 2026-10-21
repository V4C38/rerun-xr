//! Read-only authentic-recording clock inventory. No generated source data.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::StoreHub;
use serde_json::json;
use std::collections::BTreeSet;
fn pinned_oracle(
    hub: &StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    paths: &BTreeSet<String>,
) -> Result<Vec<serde_json::Value>> {
    use re_chunk_store::LatestAtQuery;
    use re_log_types::EntityPath;
    use re_sdk_types::{archetypes as a, components as c};
    use re_tf::{TransformForest, TransformFrameIdHash, TransformResolutionCache};
    let (_, rec) = hub
        .recordings()
        .find(|(id, _)| id.to_string() == store)
        .context("Missing oracle recording")?;
    let name = rec
        .db
        .timelines()
        .into_keys()
        .find(|name| name.as_str() == timeline)
        .context("Missing oracle timeline")?;
    let mut cache = TransformResolutionCache::new(&rec.db);
    cache.ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
    let query = LatestAtQuery::new(name, cursor);
    let forest = TransformForest::new(&rec.db, &cache, &query);
    let root = TransformFrameIdHash::from_entity_path(&EntityPath::root());
    Ok(paths
        .iter()
        .map(|path| {
            let entity = EntityPath::from(path.as_str());
            let component = a::CoordinateFrame::descriptor_frame().component;
            let source = rec
                .db
                .latest_at(&query, &entity, [component])
                .component_batch::<c::TransformFrameId>(component)
                .and_then(|values| values.first().map(TransformFrameIdHash::new))
                .unwrap_or_else(|| TransformFrameIdHash::from_entity_path(&entity));
            let matrix = forest
                .transform_from_to(root, std::iter::once(source), &|_| 1.)
                .next()
                .context("Original pinned source absent")
                .and_then(|(_, value)| Ok(value?.target_from_source.to_cols_array()));
            match matrix {
                Ok(matrix) => json!({"path":path,"root_from_geometry":matrix}),
                Err(error) => json!({"path":path,"reason":error.to_string()}),
            }
        })
        .collect())
}
fn main() -> Result<()> {
    let mut args = std::env::args().skip(1);
    let source = args
        .next()
        .context("Usage: inspect-placement-recording recording.rrd output.json cursor...")?;
    let output = args.next().context("Missing output")?;
    let cursors = args
        .map(|s| s.parse::<i64>())
        .collect::<std::result::Result<Vec<_>, _>>()?;
    ensure!(
        !cursors.is_empty(),
        "Need explicit independently selected source cursors"
    );
    let mut hub: StoreHub = rerun_xr_ingest::open_rrd(std::path::Path::new(&source))?;
    let catalog = hub.catalog();
    let store = &catalog
        .iter()
        .find(|entry| entry.recording)
        .context("Missing recording")?
        .store_id;
    let timelines = hub.timeline_info(store)?;
    let timeline = timelines
        .iter()
        .find(|entry| entry.name == "log_time")
        .or_else(|| timelines.first())
        .context("Missing timeline")?
        .name
        .clone();
    let mut samples = Vec::new();
    for cursor in cursors {
        let full = hub.transform_clock_plan(store, &timeline, cursor, 30)?;
        let reduced = hub.transform_clock_plan(store, &timeline, cursor, 3)?;
        let mut paths = full
            .sources()
            .map(|source| source.path.clone())
            .collect::<BTreeSet<_>>();
        paths.insert("/world/lidar".into());
        let oracle = pinned_oracle(&hub, store, &timeline, cursor, &paths)?;
        let uncapped = hub.spatial_placements_at(store, &timeline, cursor, &paths)?;
        for actual in &uncapped {
            let expected = oracle.iter().find(|p| p["path"] == actual.path).unwrap();
            if let Some(matrix) = actual.root_from_geometry {
                let values = expected["root_from_geometry"]
                    .as_array()
                    .context("Pinned/source transform validity disagrees")?;
                ensure!(
                    matrix
                        .iter()
                        .zip(values)
                        .all(|(a, b)| (*a - b.as_f64().unwrap()).abs() < 1e-9),
                    "Pinned transform oracle mismatch at {}",
                    actual.path
                );
            } else {
                ensure!(
                    expected["reason"].is_string(),
                    "Pinned/source transform validity disagrees"
                );
            }
        }
        let normal = full.run(|| hub.spatial_placements_at(store, &timeline, cursor, &paths))?;
        let held = reduced.run(|| hub.spatial_placements_at(store, &timeline, cursor, &paths))?;
        samples.push(json!({"cursor":cursor,"pinned_original_transform_oracle":oracle,"full":full.sources().collect::<Vec<_>>(),"reduced":reduced.sources().collect::<Vec<_>>(),"full_placements":normal.iter().map(|p|json!({"path":p.path,"sources":p.sources,"root_from_geometry":p.root_from_geometry,"reason":p.reason})).collect::<Vec<_>>(),"reduced_placements":held.iter().map(|p|json!({"path":p.path,"sources":p.sources,"root_from_geometry":p.root_from_geometry,"reason":p.reason})).collect::<Vec<_>>()}));
    }
    std::fs::write(
        output,
        serde_json::to_vec_pretty(
            &json!({"authentic":true,"source":source,"timeline":timeline,"store_id":store,"samples":samples}),
        )?,
    )?;
    Ok(())
}
