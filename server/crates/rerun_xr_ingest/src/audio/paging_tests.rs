//! Ordinary SDK RRD supplies genuine source rows; PCM extent never enters the source index.
use super::*;
use crate::paging::{
    budget::{PageBudget, PageGeneration},
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::{PagedSource, PagingLimits, PagingProgress},
};
use std::{
    collections::BTreeSet,
    sync::{Arc, Mutex},
};
#[tokio::test]
async fn ordinary_audio_asset_latest_row_clear_reverse_and_source_clock_match_eager() -> Result<()>
{
    let temp = tempfile::tempdir()?;
    let file = temp.path().join("synthetic-audio.rrd");
    let rows = fixture()?;
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(rows.iter().map(Ok))?,
    )?;
    let mut eager = crate::StoreHub::default();
    for row in &rows {
        eager.ingest(row)?;
    }
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let budget = PageBudget::new(64 * 1024 * 1024)?;
    let source = PagedSource::open(
        &file,
        &temp.path().join("index"),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        Arc::new(Mutex::new(PagingProgress::default())),
    )
    .await?
    .context("Expected ordinary RRD paging")?;
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|v| v.recording)
        .unwrap()
        .store_id;
    let native = metadata.timeline_info(&store)?;
    let mut cache = PageCache::new(source.clone(), 8 * 1024 * 1024)?;
    let base = 1_700_000_000_000_000_001;
    let paths = vec![(3, "/audio/source".to_owned())];
    let mut first = None;
    for cursor in [
        base + 1,
        base + 4_000_000_000,
        base + 5_500_000_000,
        base + 1,
    ] {
        let plan = PagePlan {
            store: store.clone(),
            timeline: "recording".into(),
            cursor,
            entities: vec![PageEntity {
                path: "/audio/source".into(),
                spatial: false,
                range: None,
                sample_times: vec![],
            }],
            origins: BTreeSet::new(),
            class_caps: vec![1],
        }
        .compile(&source, &metadata, &ticket)?;
        let mut snapshot = cache.prepare(&plan, &ticket).await?;
        let actual =
            snapshot.run(|hub| hub.audio_assets_at(&store, "recording", cursor, &paths))?;
        let expected = eager.audio_assets_at(&store, "recording", cursor, &paths)?;
        assert_eq!(actual.len(), expected.len());
        for (a, b) in actual.iter().zip(expected) {
            assert_eq!(
                (&a.identity, &a.source_row_id, a.sample_time, &a.reason),
                (&b.identity, &b.source_row_id, b.sample_time, &b.reason)
            );
            assert_eq!(
                a.blob.as_ref().map(|v| &v.0[..]),
                b.blob.as_ref().map(|v| &v.0[..])
            );
            if cursor == base + 1 {
                if let Some(id) = &first {
                    assert_eq!(&a.identity, id);
                } else {
                    first = Some(a.identity.clone());
                }
            }
        }
        assert_eq!(
            serde_json::to_value(metadata.timeline_info(&store)?)?,
            serde_json::to_value(&native)?,
            "Derived PCM extent leaked into immutable source index"
        );
    }
    let hidden = PagePlan {
        store: store.clone(),
        timeline: "recording".into(),
        cursor: base + 1,
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![1],
    }
    .compile(&source, &metadata, &ticket)?;
    assert!(
        hidden.chunks.values().all(|v| v.is_empty()),
        "Hidden audio still pages source encoded bytes"
    );
    assert!(budget.used() <= budget.limit());
    Ok(())
}
