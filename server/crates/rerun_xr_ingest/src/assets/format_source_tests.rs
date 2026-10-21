//! Native SDK→source query regressions, separate from direct parser fixtures.
use super::*;
use crate::StoreHub;
use std::collections::BTreeSet;

#[test]
fn original_asset_formats_sdk_clear_reverse_hidden_and_current_affine_placement() -> Result<()> {
    let messages = format_fixture::fixture()?;
    let mut hub = StoreHub::default();
    for msg in &messages {
        hub.ingest(msg)?;
    }
    let store = hub
        .recordings
        .keys()
        .find(|id| id.is_recording())
        .unwrap()
        .to_string();
    let empty = BTreeSet::new();
    assert!(
        hub.assets_at_with_frame(
            &store,
            "asset_time",
            format_fixture::BASE,
            Some(&empty),
            2,
            4096,
            true
        )?
        .is_empty()
    );
    assert!(
        hub.recordings
            .values()
            .all(|r| r.asset_cache.resident_bytes() == 0),
        "Hidden asset query decoded source models"
    );
    let initial = hub.assets_at_with_frame(
        &store,
        "asset_time",
        format_fixture::BASE,
        None,
        2,
        4096,
        true,
    )?;
    assert_eq!(initial.len(), 3);
    let expected = initial
        .iter()
        .map(|a| (a.path.clone(), a.meshes.clone()))
        .collect::<std::collections::BTreeMap<_, _>>();
    assert_eq!(
        expected["/assets/box"]
            .iter()
            .map(|m| m.indices.len() / 3)
            .sum::<usize>(),
        12
    );
    assert_eq!(expected["/assets/groups"].len(), 2);
    assert_eq!(expected["/assets/ply"][0].positions.len(), 4);
    let warning = initial.iter().find(|a| a.path == "/assets/ply").unwrap();
    assert!(
        warning
            .reason
            .as_deref()
            .is_some_and(|v| v.contains("temperature"))
            && !warning.meshes.is_empty(),
        "Pinned subset warnings must retain valid source triangles"
    );
    for frame in [1, 2, 3, 0, 4, 2, 3, 1, 0] {
        let cursor = format_fixture::BASE + frame * format_fixture::STEP;
        let data = hub.assets_at_with_frame(&store, "asset_time", cursor, None, 2, 4096, true)?;
        if frame == 2 {
            assert!(
                data.is_empty(),
                "Recursive parent Clear retained old asset geometry"
            );
            continue;
        }
        assert_eq!(data.len(), 3);
        for asset in &data {
            assert_eq!(asset.meshes, expected[&asset.path]);
        }
        let box_asset = data.iter().find(|a| a.path == "/assets/box").unwrap();
        let root = box_asset
            .root_from_asset
            .context("Canonical query lacks source root")?;
        assert_eq!(root[0], if frame == 0 { 1. } else { -1. });
        assert_eq!(root[3], if frame == 0 { 0. } else { 0.25 });
        assert_eq!(&root[9..], &[-1.5, 0., -2.]);
        let expected_min = if frame == 0 {
            [-1.75, -0.25, -0.25]
        } else {
            [-1.8125, -0.25, -0.25]
        };
        let min = box_asset.bounds_min.context("Missing source bounds")?;
        for axis in 0..3 {
            assert!((f64::from(min[axis]) - expected_min[axis]).abs() < 2e-6);
        }
        // sample_time is the delivery query cutoff, not an invented source row.
        // This low-rate source is below its cap, so every query uses the cursor.
        assert!(data.iter().all(|asset| asset.sample_time == cursor));
        let name = re_log_types::TimelineName::from_static_str("asset_time");
        let component = re_sdk_types::archetypes::Asset3D::descriptor_blob().component;
        let recording = hub.recordings.values().next().unwrap();
        for asset in &data {
            let path = re_log_types::EntityPath::from(asset.path.as_str());
            let latest = recording.db.latest_at(
                &re_chunk_store::LatestAtQuery::new(name, cursor),
                &path,
                [component],
            );
            let (source_time, _) = latest.get(component).unwrap().index(Some(&name)).unwrap();
            assert_eq!(
                source_time.as_i64(),
                format_fixture::BASE
                    + if frame >= 3 {
                        3 * format_fixture::STEP
                    } else {
                        0
                    },
                "Original geometry row changed on a transform-only update"
            );
        }
    }
    assert!(
        hub.assets_at_with_frame(&store, "asset_time", format_fixture::BASE, None, 2, 1, true)
            .is_err(),
        "Impossible cube topology quota must not silently drop triangles"
    );
    assert_eq!(
        hub.assets_at_with_frame(
            &store,
            "asset_time",
            format_fixture::BASE,
            None,
            2,
            4096,
            true
        )?
        .iter()
        .map(|a| a.meshes.iter().map(|m| m.indices.len() / 3).sum::<usize>())
        .sum::<usize>(),
        27
    );
    Ok(())
}
