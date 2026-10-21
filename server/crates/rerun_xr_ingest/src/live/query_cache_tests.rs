//! Paused/rare-cursor cache admission and Clear correctness with no new source ingestion.
use super::store::{LiveOptions, LiveRetention};
use crate::StoreHub;
use anyhow::Result;
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath, StoreId};
use re_sdk::SizeBytes;
use re_sdk_types::archetypes as a;
const BASE: i64 = 9_007_199_254_740_993;
fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("live_query_cache_bound").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "calibration",
        &a::Points3D::new((0..64).map(|i| [i as f32, 1., 2.])),
    )?;
    rec.set_time_sequence("frame", BASE);
    rec.log("parent/points", &a::Points3D::new([[1., 2., 3.]]))?;
    rec.flush_blocking()?;
    rec.set_time_sequence("frame", BASE + 10_000);
    rec.log("parent", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    rec.set_time_sequence("frame", BASE + 20_000);
    rec.log(
        "parent/points",
        &a::Points3D::new([[4., 5., 6.], [7., 8., 9.]]),
    )?;
    rec.flush_blocking()?;
    Ok(storage.take())
}
fn id(hub: &StoreHub) -> StoreId {
    hub.recordings
        .keys()
        .find(|id| id.is_recording())
        .unwrap()
        .clone()
}
fn count(hub: &StoreHub, id: &StoreId, path: &str, time: i64) -> Option<usize> {
    let component = a::Points3D::descriptor_positions().component;
    hub.recordings[id]
        .db
        .latest_at(
            &LatestAtQuery::new("frame".into(), time),
            &EntityPath::from(path),
            [component],
        )
        .component_batch_raw(component)
        .map(|array| array.len())
}
fn charge(hub: &StoreHub, id: &StoreId) -> u64 {
    hub.recordings[id]
        .db
        .storage_engine()
        .cache()
        .conservative_heap_size_bytes()
}
#[test]
fn query_cache_full_charge_and_purge_preserve_ancestor_clear_and_static_source() -> Result<()> {
    let mut hub = StoreHub::default();
    for message in fixture()? {
        hub.ingest(&message)?;
    }
    let id = id(&hub);
    let physical = hub.recordings[&id].db.num_physical_chunks();
    // Finite/paged defaults are unchanged: no live cap is enabled by construction.
    for i in 0..2000 {
        assert_eq!(count(&hub, &id, "parent/points", BASE + 11_000 + i), None);
        assert_eq!(count(&hub, &id, "calibration", BASE + 30_000 + i), Some(64));
    }
    let conservative = charge(&hub, &id);
    let upstream_partial = hub.recordings[&id]
        .db
        .storage_engine()
        .cache()
        .heap_size_bytes();
    assert!(
        conservative > upstream_partial + 256 * 1024,
        "The ordinary SDK SizeBytes omits amortized latest-at history"
    );
    assert!(
        hub.live_residency_cache_bytes() >= conservative,
        "Shared process accounting must include all query history"
    );
    assert_eq!(
        hub.live_cache_bytes(),
        0,
        "Finite paging's converted-only accessor must not double-charge its reserved query arena"
    );
    hub.recordings[&id]
        .db
        .storage_engine()
        .cache()
        .purge_results_preserving_clear_knowledge();
    assert!(charge(&hub, &id) < conservative / 4);
    assert_eq!(hub.recordings[&id].db.num_physical_chunks(), physical);
    for (time, expected) in [
        (BASE + 15_000, None),
        (BASE, Some(1)),
        (BASE + 20_000, Some(2)),
        (BASE + 15_000, None),
    ] {
        assert_eq!(count(&hub, &id, "parent/points", time), expected);
        assert_eq!(count(&hub, &id, "calibration", time), Some(64));
    }
    Ok(())
}
#[test]
fn paused_rare_cursor_and_range_queries_are_bounded_without_ingestion() -> Result<()> {
    let mut hub = StoreHub::default();
    let mut retention = LiveRetention::new(LiveOptions::default())?;
    for message in fixture()? {
        hub.ingest_live(&message, &mut retention)?;
    }
    let id = id(&hub);
    let limit = 16 * 1024;
    hub.recordings[&id]
        .db
        .storage_engine()
        .cache()
        .set_results_capacity_bytes(limit);
    let physical = hub.recordings[&id].db.num_physical_chunks();
    for i in 0..5000 {
        assert_eq!(count(&hub, &id, "parent/points", BASE + 11_000 + i), None);
        assert_eq!(count(&hub, &id, "calibration", BASE + 30_000 + i), Some(64));
        if i % 100 == 0 {
            assert!(charge(&hub, &id) <= limit);
        }
    }
    assert_eq!(hub.recordings[&id].db.num_physical_chunks(), physical);
    assert_eq!(count(&hub, &id, "parent/points", BASE), Some(1));
    assert_eq!(count(&hub, &id, "parent/points", BASE + 20_000), Some(2));
    let component = a::Points3D::descriptor_positions().component;
    let query = RangeQuery::new("frame".into(), AbsoluteTimeRange::new(BASE, BASE + 30_000));
    let results = hub.recordings[&id].db.storage_engine().cache().range(
        ChunkTrackingMode::Report,
        &query,
        &EntityPath::from("parent/points"),
        [component],
    );
    // Consume the actual returned range rows, then purge. Returned chunks own their buffers.
    let rows = results
        .get(component)
        .unwrap()
        .iter()
        .flat_map(|chunk| {
            chunk
                .iter_component_indices("frame".into(), component)
                .map(|(time, row)| (time.as_i64(), row))
        })
        .collect::<Vec<_>>();
    assert_eq!(
        rows.iter().map(|row| row.0).collect::<Vec<_>>(),
        [BASE, BASE + 20_000]
    );
    assert!(charge(&hub, &id) <= limit);
    hub.recordings[&id]
        .db
        .storage_engine()
        .cache()
        .purge_results_preserving_clear_knowledge();
    drop(hub);
    let retained_rows = results
        .get(component)
        .unwrap()
        .iter()
        .flat_map(|chunk| {
            chunk
                .iter_component_indices("frame".into(), component)
                .map(|(time, row)| (time.as_i64(), row))
        })
        .collect::<Vec<_>>();
    assert_eq!(
        retained_rows, rows,
        "Purging and disposing source cache must not invalidate returned results"
    );
    Ok(())
}
#[test]
fn query_cache_pressure_is_evicted_before_original_source_history() -> Result<()> {
    let mut hub = StoreHub::default();
    let options = LiveOptions {
        memory_limit: 544 * 1024 * 1024 + 256 * 1024,
        ..Default::default()
    };
    let mut retention = LiveRetention::new(options)?;
    for message in fixture()? {
        hub.ingest_live(&message, &mut retention)?;
    }
    let id = id(&hub);
    let physical = hub.recordings[&id].db.num_physical_chunks();
    hub.recordings[&id]
        .db
        .storage_engine()
        .cache()
        .set_results_capacity_bytes(0);
    for i in 0..2000 {
        assert_eq!(count(&hub, &id, "parent/points", BASE + 11_000 + i), None);
        assert_eq!(count(&hub, &id, "calibration", BASE + 30_000 + i), Some(64));
    }
    let before = hub.live_residency_cache_bytes();
    assert!(before > 256 * 1024);
    // No allocation is fabricated: this is the same maximum incoming-message reservation
    // used before native source admission, with actual retained cache residency present.
    retention.reserve_global(&mut hub, 32 * 1024 * 1024)?;
    assert!(hub.live_residency_cache_bytes() < before / 4);
    assert_eq!(hub.recordings[&id].db.num_physical_chunks(), physical);
    let snapshot = retention.snapshots(&hub);
    assert!(snapshot.iter().all(|store| !store.memory.history_truncated));
    assert!(snapshot[0].memory.total_bytes + 32 * 1024 * 1024 <= retention.options.memory_limit);
    assert_eq!(count(&hub, &id, "parent/points", BASE + 15_000), None);
    assert_eq!(count(&hub, &id, "calibration", BASE), Some(64));
    Ok(())
}
