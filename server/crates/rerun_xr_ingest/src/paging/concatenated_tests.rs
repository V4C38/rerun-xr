//! Exact original-stream concatenation regression; no re-encoding/repacking under test.
use super::{
    budget::{PageBudget, PageGeneration},
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::{PagedSource, PagingLimits, PagingProgress},
};
use anyhow::{Context as _, Result};
use std::{
    collections::{BTreeMap, BTreeSet},
    path::Path,
    sync::{Arc, Mutex},
};
fn fixture(app: &'static str) -> Result<Vec<u8>> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new(app).memory()?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    for frame in [0, 10, 20] {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "/points",
            &re_sdk_types::archetypes::Points3D::new([[frame as f32, 1., 2.]]),
        )?;
        rec.flush_blocking()?;
    }
    let messages = memory.take();
    Ok(re_log_encoding::rrd::Encoder::encode(
        messages.iter().map(Ok),
    )?)
}
async fn open(path: &Path, index: &Path, budget: Arc<PageBudget>) -> Result<Arc<PagedSource>> {
    PagedSource::open(
        path,
        index,
        budget,
        PagingLimits::default(),
        &PageGeneration::default().next(),
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .context("indexed stream")
}
async fn compare(path: &Path, index: &Path, point_queries: bool) -> Result<()> {
    let bytes = std::fs::read(path)?;
    let mut eager = crate::decode_rrd(std::io::Cursor::new(&bytes))?;
    let mut original = BTreeMap::new();
    for message in re_log_encoding::rrd::Decoder::<re_log_msg::LogMsg>::decode_eager(
        std::io::Cursor::new(&bytes),
    )? {
        if let re_log_msg::LogMsg::ArrowMsg(store, msg) = message? {
            let chunk = re_chunk::Chunk::from_arrow_msg(&msg)?;
            original.insert((store.to_string(), chunk.id()), chunk);
        }
    }
    let budget = PageBudget::new(256 * 1024 * 1024)?;
    let source = open(path, index, budget.clone()).await?;
    let ticket = PageGeneration::default().next();
    let mut metadata = source.metadata()?;
    let stores = metadata
        .catalog()
        .into_iter()
        .filter(|e| e.recording)
        .map(|e| e.store_id)
        .collect::<BTreeSet<_>>();
    assert_eq!(
        stores,
        eager
            .catalog()
            .into_iter()
            .filter(|e| e.recording)
            .map(|e| e.store_id)
            .collect()
    );
    for ((store, id), chunk) in original {
        let held = source.load_chunk(&store, id, &ticket).await?;
        assert_eq!(held.chunk.row_ids_slice(), chunk.row_ids_slice());
        assert_eq!(held.chunk.to_record_batch()?, chunk.to_record_batch()?);
    }
    if point_queries {
        let mut cache = PageCache::new(source.clone(), 16 * 1024 * 1024)?;
        for frame in [20, 0, 19, 10, 20, 0, 10, 19] {
            for store in &stores {
                let plan = PagePlan {
                    store: store.clone(),
                    timeline: "frame".into(),
                    cursor: frame,
                    entities: vec![PageEntity {
                        path: "/points".into(),
                        spatial: true,
                        range: None,
                        sample_times: vec![],
                    }],
                    origins: BTreeSet::new(),
                    class_caps: vec![10],
                }
                .compile(&source, &metadata, &ticket)?;
                let mut page = cache.prepare(&plan, &ticket).await?;
                let query = |hub: &mut crate::StoreHub| -> Result<serde_json::Value> {
                    let (_, values) = hub.points_at(store, "frame", frame, 10)?;
                    Ok(serde_json::json!(
                        values
                            .into_iter()
                            .filter(|e| e.path == "/points")
                            .map(|e| e
                                .points
                                .iter()
                                .map(|p| (p.position, p.rgba))
                                .collect::<Vec<_>>())
                            .collect::<Vec<_>>()
                    ))
                };
                assert_eq!(page.run(query)?, query(&mut eager)?);
                assert_eq!(
                    source.with_metadata(&mut metadata, &ticket, |hub| hub
                        .step_recorded(store, "frame", frame, 1))?,
                    eager.step_recorded(store, "frame", frame, 1)?
                );
            }
        }
        assert!(budget.used() <= budget.limit());
        drop(cache);
    }
    if !point_queries {
        let mut cache = PageCache::new(source.clone(), 16 * 1024 * 1024)?;
        for entry in metadata.catalog().into_iter().filter(|e| e.recording) {
            let timeline = entry
                .timelines
                .iter()
                .find(|t| t.as_str() == "frame")
                .or_else(|| entry.timelines.first())
                .context("original timeline")?;
            let paths = entry
                .entities
                .iter()
                .filter(|path| {
                    eager
                        .selection_at(&entry.store_id, timeline, 19, path, None)
                        .is_ok()
                })
                .cloned()
                .collect::<Vec<_>>();
            assert!(!paths.is_empty());
            for cursor in [0, 19, 25, 0, 50, 19] {
                let plan = PagePlan {
                    store: entry.store_id.clone(),
                    timeline: timeline.clone(),
                    cursor,
                    entities: paths
                        .iter()
                        .map(|path| PageEntity {
                            path: path.clone(),
                            spatial: true,
                            range: None,
                            sample_times: vec![],
                        })
                        .collect(),
                    origins: BTreeSet::new(),
                    class_caps: vec![30],
                }
                .compile(&source, &metadata, &ticket)?;
                let mut page = cache.prepare(&plan, &ticket).await?;
                for path in &paths {
                    assert_eq!(
                        page.run(|hub| hub.selection_at(
                            &entry.store_id,
                            timeline,
                            cursor,
                            path,
                            None
                        ))?,
                        eager.selection_at(&entry.store_id, timeline, cursor, path, None)?,
                        "original store {} path {} cursor {}",
                        entry.store_id,
                        path,
                        cursor
                    );
                }
                assert_eq!(
                    source.with_metadata(&mut metadata, &ticket, |hub| hub.step_recorded(
                        &entry.store_id,
                        timeline,
                        cursor,
                        1
                    ))?,
                    eager.step_recorded(&entry.store_id, timeline, cursor, 1)?
                );
            }
        }
    }
    println!(
        "CONCATENATED_PAGING_PROOF stores={:?} source_sha={} peak_bytes={}",
        stores,
        source.source_sha256,
        budget.peak()
    );
    drop(metadata);
    drop(source);
    assert_eq!(budget.used(), 0);
    Ok(())
}
#[tokio::test]
async fn concatenated_native_streams_keep_original_ids_rows_clocks_and_reverse_pages() -> Result<()>
{
    let temp = tempfile::tempdir()?;
    let path = temp.path().join("concat.rrd");
    let mut bytes = fixture("original-first")?;
    bytes.extend(fixture("original-second")?);
    std::fs::write(&path, bytes)?;
    compare(&path, &temp.path().join("index"), true).await
}
#[tokio::test]
async fn concatenated_repeated_store_streams_keep_exact_chunks() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let path = temp.path().join("same.rrd");
    let bytes = fixture("repeated-original")?;
    std::fs::write(&path, [bytes.as_slice(), bytes.as_slice()].concat())?;
    compare(&path, &temp.path().join("index"), true).await
}
#[test]
fn concatenated_malformed_boundaries_crc_and_lengths_are_rejected() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let a = fixture("a")?;
    let b = fixture("b")?;
    let valid = [a.as_slice(), b.as_slice()].concat();
    let path = temp.path().join("malformed.rrd");
    let mut cases = Vec::new();
    let mut corrupt = valid.clone();
    corrupt[a.len()] = 0;
    cases.push(corrupt);
    let mut corrupt = valid.clone();
    corrupt[a.len() - 1] ^= 1;
    cases.push(corrupt);
    let mut corrupt = valid.clone();
    corrupt[a.len() - 40] ^= 1;
    cases.push(corrupt);
    let mut corrupt = valid.clone();
    corrupt.extend(b"junk");
    cases.push(corrupt);
    for n in [1, 8, 16, 31] {
        cases.push(valid[..valid.len() - n].to_vec());
    }
    for bytes in cases {
        std::fs::write(&path, bytes)?;
        let budget = PageBudget::new(256 * 1024 * 1024)?;
        assert!(
            super::footer::read(
                &path,
                &budget,
                &PageGeneration::default().next(),
                16 * 1024 * 1024
            )
            .is_err()
        );
        assert_eq!(budget.used(), 0);
    }
    Ok(())
}
#[tokio::test]
#[ignore = "requires original external browser corpus"]
async fn original_browser_concatenation_eager_paged_all_chunk_bytes() -> Result<()> {
    let root = std::env::var("RERUN_XR_BUILDS")?;
    let path = Path::new(&root).join("recording-browser-next/source/two-recordings.rrd");
    let temp = tempfile::tempdir()?;
    compare(&path, &temp.path().join("index"), false).await
}
#[test]
fn concatenated_metadata_is_aggregate_bounded_cancelable_and_releases_on_error() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let path = temp.path().join("limits.rrd");
    let bytes = fixture("budget-original")?;
    std::fs::write(&path, [bytes.as_slice(), bytes.as_slice()].concat())?;
    let budget = PageBudget::new(64 * 1024 * 1024)?;
    let life = PageGeneration::default();
    let ticket = life.next();
    assert!(super::footer::read(&path, &budget, &ticket, 1).is_err());
    assert_eq!(budget.used(), 0);
    let stale = life.next();
    let _new = life.next();
    assert!(super::footer::read(&path, &budget, &stale, 16 * 1024 * 1024).is_err());
    assert_eq!(budget.used(), 0);
    std::fs::write(&path, bytes.repeat(129))?;
    assert!(super::footer::read(&path, &budget, &life.next(), 16 * 1024 * 1024).is_err());
    assert_eq!(budget.used(), 0);
    // A valid footerless recording retains the established explicit eager compatibility path.
    let spans = super::streams::scan(&temp.path().join("limits.rrd"), &life.next());
    assert!(spans.is_err());
    let complete = temp.path().join("complete.rrd");
    std::fs::write(&complete, &bytes)?;
    let span = super::streams::scan(&complete, &life.next())?.unwrap()[0];
    std::fs::write(&path, &bytes[..span.end_message as usize])?;
    assert!(super::footer::read(&path, &budget, &life.next(), 16 * 1024 * 1024)?.is_none());
    assert_eq!(budget.used(), 0);
    Ok(())
}

#[tokio::test]
async fn concatenated_empty_valid_container_keeps_following_stream() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let path = temp.path().join("empty-prefix.rrd");
    let empty = re_log_encoding::rrd::Encoder::encode(std::iter::empty::<
        re_chunk::ChunkResult<&re_log_msg::LogMsg>,
    >())?;
    let native = fixture("after-empty-container")?;
    std::fs::write(
        &path,
        [empty.as_slice(), native.as_slice(), empty.as_slice()].concat(),
    )?;
    compare(&path, &temp.path().join("index"), true).await
}
#[tokio::test]
async fn concatenated_same_store_independent_chunks_and_schemas() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let path = temp.path().join("append-same-store.rrd");
    let mut bytes = Vec::new();
    for start in [0, 20] {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("same-original-store")
            .recording_id("same-recording-id")
            .memory()?;
        rec.disable_timeline("log_time");
        rec.disable_timeline("log_tick");
        for frame in [start, start + 10] {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "/points",
                &re_sdk_types::archetypes::Points3D::new([[frame as f32, 1., 2.]]),
            )?;
        }
        if start == 20 {
            rec.log_static(
                "/extra",
                &re_sdk_types::archetypes::TextDocument::new("schema extension"),
            )?;
        }
        rec.flush_blocking()?;
        let messages = memory.take();
        bytes.extend(re_log_encoding::rrd::Encoder::encode(
            messages.iter().map(Ok),
        )?);
    }
    std::fs::write(&path, bytes)?;
    compare(&path, &temp.path().join("index"), true).await
}
