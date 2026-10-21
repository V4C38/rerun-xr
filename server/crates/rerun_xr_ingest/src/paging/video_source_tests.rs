//! Ordinary file/virtual-manifest proof. All data here is explicitly synthetic
//! SDK regression evidence; original authentic recordings are tested separately.
use super::{
    budget::{PageBudget, PageGeneration},
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::{PagedSource, PagingLimits, PagingProgress},
    video_index::tests::{BASE, fixture},
};
use crate::{
    StoreHub,
    video::{EncodedVideoSample, VideoBatch, VideoEntity},
};
use anyhow::{Context, Result, ensure};
use std::{
    collections::BTreeSet,
    sync::{Arc, Mutex},
};
fn compare_samples(a: &[EncodedVideoSample], b: &[EncodedVideoSample]) {
    assert_eq!(a.len(), b.len());
    for (a, b) in a.iter().zip(b) {
        assert_eq!(
            (a.pts, a.dts, a.keyframe, &a.data),
            (b.pts, b.dts, b.keyframe, &b.data)
        );
    }
}
fn compare_batches(a: &VideoBatch, b: &VideoBatch) {
    assert_eq!(
        (
            &a.path,
            &a.source_path,
            &a.kind,
            &a.source_identity,
            a.codec,
            &a.codec_string,
            &a.config,
            &a.csd0,
            &a.csd1
        ),
        (
            &b.path,
            &b.source_path,
            &b.kind,
            &b.source_identity,
            b.codec,
            &b.codec_string,
            &b.config,
            &b.csd0,
            &b.csd1
        )
    );
    assert_eq!(
        (
            a.width,
            a.height,
            a.timescale,
            a.target_pts,
            a.max_reorder_frames
        ),
        (
            b.width,
            b.height,
            b.timescale,
            b.target_pts,
            b.max_reorder_frames
        )
    );
    assert_eq!(
        (
            a.start_sample_index,
            a.next_sample_index,
            a.source_sample_count,
            a.eof
        ),
        (
            b.start_sample_index,
            b.next_sample_index,
            b.source_sample_count,
            b.eof
        )
    );
    compare_samples(&a.samples, &b.samples);
}
fn compare_entities(a: &VideoEntity, b: &VideoEntity) {
    assert_eq!(
        (
            &a.path,
            &a.source_path,
            &a.kind,
            a.codec,
            a.width,
            a.height,
            a.timescale,
            a.target_pts,
            &a.source_identity,
            a.source_sample_count,
            a.sample_time,
            &a.reason
        ),
        (
            &b.path,
            &b.source_path,
            &b.kind,
            b.codec,
            b.width,
            b.height,
            b.timescale,
            b.target_pts,
            &b.source_identity,
            b.source_sample_count,
            b.sample_time,
            &b.reason
        )
    );
    assert!((a.source_hz - b.source_hz).abs() < 1e-9);
}
fn with_asset(mut messages: Vec<re_log_msg::LogMsg>) -> Result<Vec<re_log_msg::LogMsg>> {
    // One ordinary SDK-created immutable asset is appended to the same synthetic
    // source recording. The packet/row IDs remain those emitted by the SDK.
    let store = messages
        .iter()
        .find_map(|m| {
            if let re_log_msg::LogMsg::ArrowMsg(id, _) = m {
                Some(id.clone())
            } else {
                None
            }
        })
        .context("No fixture recording")?;
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("synthetic-asset-supplement").memory()?;
    rec.log_static(
        "assets/movie",
        &re_sdk_types::archetypes::AssetVideo::new(
            include_bytes!("../../../../tests/fixtures/video/bframes-h264.mp4").to_vec(),
        )
        .with_media_type("video/mp4"),
    )?;
    rec.flush_blocking()?;
    for message in memory.take() {
        if let re_log_msg::LogMsg::ArrowMsg(_, chunk) = message {
            messages.push(re_log_msg::LogMsg::ArrowMsg(store.clone(), chunk));
        }
    }
    Ok(messages)
}
#[tokio::test]
async fn ordinary_rrd_sparse_video_seek_continuation_clear_reverse_and_reference_asset_match_eager()
-> Result<()> {
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("ordinary-sdk-video.rrd");
    let messages = with_asset(fixture()?)?;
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
    let source = PagedSource::open(
        &file,
        &temp.path().join("index"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .context("Ordinary RRD did not use LazyStore")?;
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .context("No source recording")?
        .store_id;
    let mut cache = PageCache::new(source.clone(), 16 * 1024 * 1024)?;
    let source_chunks = source.stores[&store]
        .lazy
        .provider()
        .manifest()
        .col_chunk_ids()
        .len();
    let mut first_identity = None;
    for frame in [55, 10, 85, 100, 92, 55] {
        let cursor = BASE + frame * 33_333_333 + 1_000_000;
        let plan = PagePlan {
            store: store.clone(),
            timeline: "recording".into(),
            cursor,
            entities: vec![PageEntity {
                path: "/video/main".into(),
                spatial: false,
                range: None,
                sample_times: vec![],
            }],
            origins: BTreeSet::new(),
            class_caps: vec![30, 5],
        }
        .compile(&source, &metadata, &ticket)?;
        let wanted = plan.chunks[&store].len();
        assert!(
            wanted < source_chunks / 2,
            "Video plan still admitted full packet history: {wanted}/{source_chunks}"
        );
        let mut page = cache.prepare(&plan, &ticket).await?;
        let entity = page
            .run(|hub| hub.videos_at(&store, "recording", cursor, &BTreeSet::new()))?
            .into_iter()
            .find(|e| e.path == "/video/main")
            .context("No sparse video descriptor")?;
        let expected = eager
            .videos_at(&store, "recording", cursor, &BTreeSet::new())?
            .into_iter()
            .find(|e| e.path == "/video/main")
            .context("No eager descriptor")?;
        compare_entities(&entity, &expected);
        let opaque_cache = page.run(|hub| {
            Ok(hub
                .recordings
                .values()
                .map(|r| r.video_cache.resident_bytes())
                .sum::<usize>())
        })?;
        assert_eq!(
            opaque_cache, 0,
            "Paged stream extraction recreated the eager full-history index/cache"
        );
        assert_eq!(entity.target_pts, BASE + frame * 33_333_333);
        assert!(entity.reason.is_none());
        if frame < 90 {
            if let Some(old) = &first_identity {
                assert_eq!(&entity.source_identity, old)
            } else {
                first_identity = Some(entity.source_identity.clone())
            }
        } else {
            assert_ne!(Some(&entity.source_identity), first_identity.as_ref());
        }
        let batch = page.run(|hub| {
            hub.video_seek(
                &store,
                "recording",
                "/video/main",
                cursor,
                32,
                8 * 1024 * 1024 - 4096,
            )
        })?;
        let expected = eager.video_seek(
            &store,
            "recording",
            "/video/main",
            cursor,
            32,
            8 * 1024 * 1024 - 4096,
        )?;
        compare_batches(&batch, &expected);
        assert_eq!(batch.source_sample_count, if frame < 90 { 90 } else { 30 });
        let mut next = batch.next_sample_index;
        while next < batch.source_sample_count {
            let plan = source
                .video_page_plan(
                    &metadata,
                    cursor,
                    &store,
                    "recording",
                    "/video/main",
                    cursor,
                    Some(next),
                    false,
                    &ticket,
                )?
                .context("No native continuation plan")?;
            assert!(plan.chunks[&store].len() < source_chunks / 2);
            let mut continuation = cache.prepare(&plan, &ticket).await?;
            let actual = continuation.run(|hub| {
                hub.video_continue(
                    &store,
                    "recording",
                    "/video/main",
                    cursor,
                    next,
                    32,
                    8 * 1024 * 1024 - 4096,
                )
            })?;
            let expected = eager.video_continue(
                &store,
                "recording",
                "/video/main",
                cursor,
                next,
                32,
                8 * 1024 * 1024 - 4096,
            )?;
            compare_batches(&actual, &expected);
            ensure!(
                actual.next_sample_index > next,
                "Continuation made no progress"
            );
            next = actual.next_sample_index;
        }
        // JPEG preparation needs its actual5Hz sample clock, then a separate
        // bounded GOP+lookahead lease; no decoder/FFmpeg process is required.
        let sampled = page.run(|hub| {
            hub.video_frame_source_time(&store, "recording", "/video/main", cursor, 5)
        })?;
        let plan = source
            .video_page_plan(
                &metadata,
                cursor,
                &store,
                "recording",
                "/video/main",
                sampled,
                None,
                true,
                &ticket,
            )?
            .context("No fallback GOP plan")?;
        let mut jpeg_page = cache.prepare(&plan, &ticket).await?;
        let actual = jpeg_page.run(|hub| {
            hub.video_decode_job(
                &store,
                "recording",
                "/video/main",
                cursor,
                5,
                19200,
                4096,
                64 * 1024 * 1024,
            )
        })?;
        let expected = eager.video_decode_job(
            &store,
            "recording",
            "/video/main",
            cursor,
            5,
            19200,
            4096,
            64 * 1024 * 1024,
        )?;
        assert_eq!(
            (
                &actual.cache_key,
                actual.target_pts,
                actual.sample_time,
                &actual.source_identity
            ),
            (
                &expected.cache_key,
                expected.target_pts,
                expected.sample_time,
                &expected.source_identity
            )
        );
        assert_eq!(actual.encoded_bytes(), expected.encoded_bytes());
    }
    let hidden = PagePlan {
        store: store.clone(),
        timeline: "recording".into(),
        cursor: BASE,
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![5],
    }
    .compile(&source, &metadata, &ticket)?;
    assert!(
        hidden.chunks.values().all(BTreeSet::is_empty),
        "Hidden video views still page packet history"
    );
    // The static VideoFrameReference explicitly pages the original immutable
    // asset although the asset path is not a visible view member.
    let cursor = BASE;
    let plan = PagePlan {
        store: store.clone(),
        timeline: "recording".into(),
        cursor,
        entities: vec![PageEntity {
            path: "/panel/reference".into(),
            spatial: false,
            range: None,
            sample_times: vec![],
        }],
        origins: BTreeSet::new(),
        class_caps: vec![5],
    }
    .compile(&source, &metadata, &ticket)?;
    let manifest = source.stores[&store].lazy.provider().manifest();
    let asset_chunks = manifest
        .col_chunk_entity_path_iter()
        .zip(manifest.col_chunk_ids())
        .filter(|(path, _)| path.to_string() == "/assets/movie")
        .map(|(_, id)| *id)
        .collect::<BTreeSet<_>>();
    assert!(!asset_chunks.is_empty() && asset_chunks.is_subset(&plan.chunks[&store]));
    assert!(!plan.visible_paths.contains("/assets/movie"));
    let mut page = cache.prepare(&plan, &ticket).await?;
    let actual = page.run(|hub| {
        hub.video_seek(
            &store,
            "recording",
            "/panel/reference",
            cursor,
            32,
            8 * 1024 * 1024,
        )
    })?;
    let expected = eager.video_seek(
        &store,
        "recording",
        "/panel/reference",
        cursor,
        32,
        8 * 1024 * 1024,
    )?;
    compare_batches(&actual, &expected);
    assert!(budget.peak() <= budget.limit());
    generation.cancel();
    assert!(page.run(|_| Ok(())).is_err());
    Ok(())
}
