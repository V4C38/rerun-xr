use super::{
    budget::{PageBudget, PageGeneration},
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::{PagedSource, PagingLimits, PagingProgress},
};
use crate::{StoreHub, pose_options::GeometryOptions};
use anyhow::Result;
use std::{
    collections::BTreeSet,
    sync::{Arc, Mutex},
};
fn point_snapshot(hub: &mut StoreHub, store: &str, t: i64) -> Result<serde_json::Value> {
    let (_, entities) = hub.points_at_with_options(
        store,
        "recording",
        t,
        10,
        &GeometryOptions {
            canonical_meshes: true,
            visible_paths: Some(BTreeSet::from(["/world/mixed".into()])),
            ..Default::default()
        },
    )?;
    Ok(serde_json::json!(entities.into_iter().map(|entity|serde_json::json!({"path":entity.path,"points":entity.points.iter().map(|point|(point.position,point.rgba)).collect::<Vec<_>>(),"labels":entity.labels,"matrix":entity.root_from_geometry,"sample":entity.sample_time,"rate":entity.source_hz,"reason":entity.reason})).collect::<Vec<_>>()))
}
#[tokio::test]
async fn sdk_static_transforms_annotations_clear_reverse_hidden_and_cancelled_snapshots()
-> Result<()> {
    let temp = tempfile::tempdir()?;
    let messages = crate::pose_fixture::fixture(&temp.path().join("assets"))?;
    let file = temp.path().join("synthetic-pose.rrd");
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let mut eager = StoreHub::default();
    for message in &messages {
        eager.ingest(message)?;
    }
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let budget = PageBudget::new(128 * 1024 * 1024)?;
    let progress = Arc::new(Mutex::new(PagingProgress::default()));
    let source = PagedSource::open(
        &file,
        &temp.path().join("index"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        progress,
    )
    .await?
    .unwrap();
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut cache = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
    for frame in [0, 5, 20, 30, 8, 12, 0, 30, 20, 0] {
        let time = crate::pose_fixture::BASE + frame * crate::pose_fixture::STEP;
        let plan = PagePlan {
            store: store.clone(),
            timeline: "recording".into(),
            cursor: time,
            entities: vec![PageEntity {
                path: "/world/mixed".into(),
                spatial: true,
                range: None,
                sample_times: vec![],
            }],
            origins: BTreeSet::new(),
            class_caps: vec![10],
        }
        .compile(&source, &metadata, &ticket)?;
        let mut page = cache.prepare(&plan, &ticket).await?;
        assert_eq!(
            page.run(|hub| point_snapshot(hub, &store, time))?,
            point_snapshot(&mut eager, &store, time)?,
            "frame{frame}"
        );
        let step = source.with_metadata(&mut source.metadata()?, &ticket, |hub| {
            hub.step_recorded(&store, "recording", time, 1)
        })?;
        assert_eq!(step, eager.step_recorded(&store, "recording", time, 1)?);
    }
    let time = crate::pose_fixture::BASE;
    let plan = PagePlan {
        store: store.clone(),
        timeline: "recording".into(),
        cursor: time,
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![10],
    }
    .compile(&source, &metadata, &ticket)?;
    assert!(plan.chunks.values().all(BTreeSet::is_empty));
    let mut hidden = cache.prepare(&plan, &ticket).await?;
    assert_eq!(hidden.resident_chunk_bytes(), 0);
    // A cache can be below its local limit yet block a global conversion
    // arena. Reclaim historical pages rather than reject valid playback.
    let cached = cache.resident_bytes();
    assert!(cached > 0);
    let arena = cache.reserve_working(
        budget.limit() - budget.used() + cached / 2 - super::snapshot::QUERY_HEADROOM,
        &ticket,
    )?;
    assert!(cache.resident_bytes() < cached);
    assert!(budget.limit() - budget.used() >= super::snapshot::QUERY_HEADROOM);
    let control = budget.reserve(65536)?;
    drop(control);
    drop(arena);
    let full = budget.reserve(budget.limit() - budget.used())?;
    assert!(
        source
            .videos
            .select(&store, "recording", "/not-a-video", time, None, &ticket)?
            .is_none()
    );
    drop(full);
    let pinned_plan = PagePlan {
        store: store.clone(),
        timeline: "recording".into(),
        cursor: time,
        entities: vec![PageEntity {
            path: "/world/mixed".into(),
            spatial: true,
            range: None,
            sample_times: vec![],
        }],
        origins: BTreeSet::new(),
        class_caps: vec![10],
    }
    .compile(&source, &metadata, &ticket)?;
    let mut pinned = cache.prepare(&pinned_plan, &ticket).await?;
    let held = pinned.resident_chunk_bytes();
    assert!(held > 0);
    // A failed arena cannot steal chunks from a still extracting query.
    assert!(cache.reserve_working(budget.limit(), &ticket).is_err());
    assert_eq!(pinned.resident_chunk_bytes(), held);
    assert_eq!(
        pinned.run(|hub| point_snapshot(hub, &store, time))?,
        point_snapshot(&mut eager, &store, time)?
    );
    assert_eq!(hidden.resident_chunk_bytes(), 0);
    generation.cancel();
    assert!(hidden.run(|_| Ok(())).is_err());
    assert!(budget.peak() <= budget.limit());
    Ok(())
}

#[tokio::test]
async fn finite_source_replacement_rejects_even_resident_cache_hits() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let messages = crate::deterministic_fixture()?;
    let file = temp.path().join("finite.rrd");
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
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
    .unwrap();
    let metadata = source.metadata()?;
    let catalog = metadata.catalog();
    let recording = catalog.iter().find(|entry| entry.recording).unwrap();
    let timeline = metadata
        .timeline_info(&recording.store_id)?
        .into_iter()
        .next()
        .unwrap();
    let plan = PagePlan {
        store: recording.store_id.clone(),
        timeline: timeline.name,
        cursor: timeline.range[0],
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![10],
    }
    .compile(&source, &metadata, &ticket)?;
    let mut cache = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
    let mut before = cache.prepare(&plan, &ticket).await?;
    let replacement = temp.path().join("replacement.rrd");
    std::fs::copy(&file, &replacement)?;
    std::fs::rename(replacement, &file)?;
    assert!(source.validate_source().is_err());
    assert!(
        before.run(|_| Ok(())).is_err(),
        "Old selected snapshot published after same-size source replacement"
    );
    assert!(
        cache.prepare(&plan, &ticket).await.is_err(),
        "All-resident/empty query bypassed finite source identity check"
    );
    Ok(())
}

#[tokio::test]
async fn recorded_blueprint_selection_and_virtual_membership_survive_paging() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let messages = crate::blueprint::fixture::messages_with_entity_overrides()?;
    let file = temp.path().join("recorded-layout.rrd");
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let mut eager = StoreHub::default();
    for message in &messages {
        eager.ingest(message)?;
    }
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let budget = PageBudget::new(512 * 1024 * 1024)?;
    let source = PagedSource::open(
        &file,
        &temp.path().join("index"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .unwrap();
    let mut metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let expected = eager.recorded_blueprint(&store)?.unwrap();
    let actual = source
        .with_metadata(&mut metadata, &ticket, |hub| hub.recorded_blueprint(&store))?
        .unwrap();
    assert_eq!(actual.store_id, expected.store_id);
    assert_eq!(actual.application_id, expected.application_id);
    assert_eq!(actual.root, expected.root);
    assert_eq!(actual.raw, expected.raw);
    let expected_inventory = eager.inventory();
    let actual_inventory = metadata.inventory();
    for expected_store in expected_inventory.as_array().unwrap() {
        let actual_store = actual_inventory
            .as_array()
            .unwrap()
            .iter()
            .find(|value| value["store_id"] == expected_store["store_id"])
            .unwrap();
        for (path, descriptors) in expected_store["entities"].as_object().unwrap() {
            assert_eq!(
                &actual_store["entities"][path], descriptors,
                "Virtual descriptor mismatch at {path}"
            );
        }
        for (path, descriptors) in actual_store["entities"].as_object().unwrap() {
            if expected_store["entities"].get(path).is_none() {
                assert_eq!(
                    descriptors.as_array().unwrap().len(),
                    0,
                    "Virtual source invented components at {path}"
                );
            }
        }
    }
    let timeline = metadata
        .timeline_info(&store)?
        .into_iter()
        .find(|timeline| timeline.name == "frame")
        .unwrap();
    let plan = PagePlan {
        store: store.clone(),
        timeline: timeline.name,
        cursor: timeline.range[0],
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![10],
    }
    .compile(&source, &metadata, &ticket)?;
    let mut cache = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
    let mut hidden = cache.prepare(&plan, &ticket).await?;
    assert_eq!(
        hidden.resident_chunk_bytes(),
        0,
        "Recorded layout metadata cannot force hidden geometry to load"
    );
    let snapshot = hidden.run(|hub| hub.recorded_blueprint(&store))?.unwrap();
    assert_eq!(snapshot.raw, expected.raw);
    assert!(budget.peak() <= budget.limit());
    Ok(())
}

/// A valid single SDK point row can exceed64MiB before any view reduction.
/// Explicit scale gate; source admission only, not GPU throughput evidence.
#[tokio::test]
#[ignore = "explicit 8M-point single-row source admission gate"]
async fn eight_million_point_row_uses_bounded_decoder_admission() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("single-row-eight-million.rrd");
    {
        let rec = re_sdk::RecordingStreamBuilder::new("synthetic-large-source-row").save(&file)?;
        rec.disable_timeline("log_time");
        rec.disable_timeline("log_tick");
        rec.set_timestamp_nanos_since_epoch("recording", 1_700_000_000_000_000_001i64);
        rec.log(
            "/points",
            &re_sdk_types::archetypes::Points3D::new(vec![[1.0f32, 2.0, 3.0]; 8_000_000]),
        )?;
        rec.flush_blocking()?;
    }
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let budget = PageBudget::new(2 * 1024 * 1024 * 1024)?;
    let source = PagedSource::open(
        &file,
        &temp.path().join("index"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .unwrap();
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let paged = &source.stores[&store];
    let manifest = paged.lazy.provider().manifest();
    let id = manifest
        .col_chunk_entity_path_iter()
        .zip(manifest.col_chunk_ids())
        .find(|(path, _)| path.to_string() == "/points")
        .unwrap()
        .1;
    let held = source.load_chunk(&store, *id, &ticket).await?;
    assert!(
        held.bytes > 64 * 1024 * 1024,
        "SDK fixture did not exercise large source input"
    );
    let positions = held
        .chunk
        .iter_component::<re_sdk_types::components::Position3D>(
            re_sdk_types::archetypes::Points3D::descriptor_positions().component,
        )
        .next()
        .unwrap();
    assert_eq!(positions.len(), 8_000_000);
    assert_eq!(positions.first().unwrap().0.0, [1.0, 2.0, 3.0]);
    assert!(budget.peak() <= budget.limit());
    Ok(())
}

#[tokio::test]
async fn uniform_lattice_seeds_preserve_future_anchor_phases_clear_and_reverse_without_history_pages()
-> Result<()> {
    use re_sdk_types::{archetypes as a, components as c};
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("lattice-generations.rrd");
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("synthetic-paged-lattice").memory()?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    for frame in 0..96i64 {
        rec.set_time_sequence("frame", frame);
        if frame == 45 {
            rec.log("/boxes", &a::Clear::flat())?;
            continue;
        }
        // A single cell precedes the first qualifying multi-cell row; its
        // origin must come from that future row, even on a reverse-first seek.
        let phase = if frame >= 64 { 0.25 } else { 0.0 };
        let centers = if frame % 32 == 0 {
            vec![[11.5 + phase, 0.5, 0.5]]
        } else {
            vec![[10.5 + phase, 0.5, 0.5], [11.5 + phase, 0.5, 0.5]]
        };
        rec.log(
            "/boxes",
            &a::Boxes3D::from_half_sizes([[0.5, 0.5, 0.5]])
                .with_fill_mode(c::FillMode::Solid)
                .with_centers(centers),
        )?;
        rec.flush_blocking()?;
    }
    rec.flush_blocking()?;
    let messages = storage.take();
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let mut eager = StoreHub::default();
    for message in &messages {
        eager.ingest(message)?;
    }
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let budget = PageBudget::new(256 * 1024 * 1024)?;
    let source = PagedSource::open(
        &file,
        &temp.path().join("cache"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .unwrap();
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut pages = PageCache::new(source.clone(), 32 * 1024 * 1024)?;
    fn value(hub: &mut StoreHub, store: &str, time: i64) -> Result<serde_json::Value> {
        let rows = hub.grids_at(
            &crate::grids::GridRequest {
                store,
                timeline: "frame",
                time,
                mesh_hz: 2,
                max_triangles: 10000,
                voxel_triangle_quotas: None,
                max_texture_pixels: 0,
                raster_quotas: None,
                visible_paths: Some(&BTreeSet::from(["/boxes".into()])),
            },
            &mut crate::grids::GridCache::new(0),
        )?;
        Ok(serde_json::json!(rows.into_iter().map(|entity|match entity.payload{Some(crate::grids::GridPayload::Voxels(voxels))=>serde_json::json!({"matrix":voxels.root_from_grid,"size":voxels.voxel_size,"draws":voxels.meshes.draws.iter().map(|draw|serde_json::json!({"brick":draw.coordinate,"positions":draw.mesh.positions,"indices":draw.mesh.indices})).collect::<Vec<_>>()}),_=>serde_json::json!({"reason":entity.reason})}).collect::<Vec<_>>()))
    }
    assert_eq!(
        source.uniform.seed_count(&store, "frame"),
        2,
        "Expected exact source-wide lattice phases"
    );
    let total = source.stores[&store].lazy.num_chunks();
    assert!(
        total > 32,
        "Fixture must create independently page-able source history"
    );
    for time in [95, 0, 32, 64, 45, 46, 65, 0, 95] {
        let plan = PagePlan {
            store: store.clone(),
            timeline: "frame".into(),
            cursor: time,
            entities: vec![PageEntity {
                path: "/boxes".into(),
                spatial: false,
                range: None,
                sample_times: vec![],
            }],
            origins: BTreeSet::new(),
            class_caps: vec![2],
        }
        .compile(&source, &metadata, &ticket)?;
        assert!(
            plan.chunks.values().map(BTreeSet::len).sum::<usize>() < total / 2,
            "A current lattice query admitted full history"
        );
        let mut snapshot = pages.prepare(&plan, &ticket).await?;
        let path = re_log_types::EntityPath::parse_forgiving("/boxes");
        let rec = snapshot
            .hub
            .recordings
            .values()
            .find(|rec| rec.db.store_id().is_recording())
            .unwrap();
        let engine = rec.db.storage_engine();
        assert!(
            engine
                .store()
                .physical_chunks()
                .all(|chunk| source.stores[&store]
                    .lazy
                    .provider()
                    .manifest()
                    .chunk_row(chunk.id())
                    .is_some()),
            "Sparse snapshot synthesized uncharged compacted chunks"
        );
        drop(engine);
        let timeline = rec
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == "frame")
            .unwrap();
        if time != 45 {
            let (current, centers) = crate::grids::uniform::candidate(
                &rec.db,
                &re_chunk_store::LatestAtQuery::new(timeline, time),
                &path,
            )?
            .unwrap_or_else(|| {
                panic!(
                    "Current Box source candidate missing: {:?}",
                    rec.db.latest_at(
                        &re_chunk_store::LatestAtQuery::new(timeline, time),
                        &path,
                        [
                            re_sdk_types::archetypes::Boxes3D::descriptor_centers().component,
                            re_sdk_types::archetypes::Boxes3D::descriptor_half_sizes().component,
                            re_sdk_types::archetypes::Boxes3D::descriptor_fill_mode().component,
                            re_sdk_types::archetypes::Clear::descriptor_is_recursive().component
                        ]
                    )
                )
            });
            assert!(
                source
                    .uniform
                    .find(&store, "frame", "/boxes", &current, centers[0].0.0)?
                    .is_some(),
                "Source seed lookup missing at {time}"
            );
        }
        assert_eq!(
            snapshot.run(|hub| value(hub, &store, time))?,
            value(&mut eager, &store, time)?,
            "Lattice origin changed at {time}"
        );
    }
    let directory = std::fs::read_dir(temp.path().join("cache"))?
        .filter_map(|entry| entry.ok())
        .find(|entry| entry.path().is_dir())
        .unwrap()
        .path();
    let seed_file = directory.join("uniform-lattices-v1.json");
    let original = std::fs::read(&seed_file)?;
    let reused = PagedSource::open(
        &file,
        &temp.path().join("cache"),
        PageBudget::new(256 * 1024 * 1024)?,
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .unwrap();
    assert_eq!(reused.uniform.seed_count(&store, "frame"), 2);
    assert_eq!(
        std::fs::read(&seed_file)?,
        original,
        "A valid compact lattice cache was needlessly rewritten"
    );
    let mut corrupt: serde_json::Value = serde_json::from_slice(&original)?;
    corrupt["checksum"] = serde_json::json!("corrupt");
    std::fs::write(&seed_file, serde_json::to_vec(&corrupt)?)?;
    let repaired = PagedSource::open(
        &file,
        &temp.path().join("cache"),
        PageBudget::new(256 * 1024 * 1024)?,
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .unwrap();
    assert_eq!(
        repaired.uniform.seed_count(&store, "frame"),
        2,
        "Corrupt cached anchor replaced source truth"
    );
    assert_eq!(
        std::fs::read(&seed_file)?,
        original,
        "Rebuilt lattice catalog changed deterministic source seeds"
    );
    assert!(budget.peak() <= budget.limit());
    Ok(())
}
