//! Synthetic scale proof, explicitly supplemental to authentic Go2/TUM evidence.
//! The SDK writes one frame at a time; neither producer nor paged verifier holds
//! the whole source in memory. Expected coordinates come from this independent
//! deterministic generator, never from the server/query output under test.
use anyhow::{Context, Result, ensure};
use re_sdk_types::{archetypes as a, components as c};
use rerun_xr_ingest::{
    paging::{
        budget::{PageBudget, PageGeneration},
        plan::{PageEntity, PagePlan},
        snapshot::PageCache,
        source::{PagedSource, PagingLimits, PagingProgress},
    },
    pose_options::GeometryOptions,
};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeSet,
    path::Path,
    sync::{Arc, Mutex},
};
const BASE: i64 = 1_700_000_000_000_000_001;
const STEP: i64 = 100_000_000;
const POINTS: usize = 160_000;
const FRAMES: usize = 320;
const LIMIT: u64 = 256 * 1024 * 1024;
fn points(frame: usize) -> Vec<[f32; 3]> {
    let mut state = (frame as u64 + 1).wrapping_mul(0x9e3779b97f4a7c15);
    (0..POINTS)
        .map(|_| {
            std::array::from_fn(|_| {
                state ^= state << 13;
                state ^= state >> 7;
                state ^= state << 17;
                f32::from_bits(0x3f800000 | ((state >> 32) as u32 & 0x007fffff)) - 1.
            })
        })
        .collect()
}
fn expected(frame: usize) -> String {
    let mut hash = Sha256::new();
    for point in points(frame) {
        for value in point {
            hash.update(value.to_le_bytes());
        }
    }
    format!("{:x}", hash.finalize())
}
fn export(path: &Path) -> Result<()> {
    ensure!(
        path.is_absolute(),
        "Synthetic source must be on explicit external storage"
    );
    let rec = re_sdk::RecordingStreamBuilder::new("rerun-xr-synthetic-paging-stress").save(path)?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    rec.log_static("world", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "world/static",
        &a::Points3D::new([[0., 0., 0.], [1., 1., 1.]]),
    )?;
    for frame in 0..FRAMES {
        rec.set_timestamp_nanos_since_epoch("recording", BASE + frame as i64 * STEP);
        rec.log(
            "world/points",
            &a::Points3D::new(points(frame))
                .with_colors([0x31a3ffff_u32])
                .with_radii([c::Radius::new_scene_units(0.01)]),
        )?;
        rec.flush_blocking()?;
    }
    drop(rec);
    let provenance = serde_json::json!({"synthetic":true,"purpose":"bounded paging stress; never authentic demo evidence","frames":FRAMES,"points_per_frame":POINTS,"timeline":"recording","base":BASE,"step":STEP,"generator":"xorshift64 source index seed; exact f32 mantissa construction"});
    std::fs::write(
        path.with_extension("provenance.json"),
        serde_json::to_vec_pretty(&provenance)?,
    )?;
    Ok(())
}
#[tokio::main]
async fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(
        args.len() == 3,
        "paging-stress-proof SOURCE.rrd EXTERNAL_CACHE"
    );
    let path = Path::new(&args[1]);
    if !path.exists() {
        export(path)?;
    }
    let source_bytes = std::fs::metadata(path)?.len();
    ensure!(
        source_bytes > LIMIT,
        "Stress recording must exceed admitted process paging budget"
    );
    let budget = PageBudget::new(LIMIT)?;
    let ticket = PageGeneration::default().next();
    let progress = Arc::new(Mutex::new(PagingProgress::default()));
    let source = PagedSource::open(
        path,
        Path::new(&args[2]),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        progress,
    )
    .await?
    .context("SDK stress source has no footer")?;
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .context("No stress recording")?
        .store_id;
    let mut cache = PageCache::new(source.clone(), 48 * 1024 * 1024)?;
    let paths = BTreeSet::from(["/world/points".into(), "/world/static".into()]);
    let options = GeometryOptions {
        visible_paths: Some(paths.clone()),
        ..Default::default()
    };
    let mut evidence = Vec::new();
    for frame in [0, FRAMES - 1, 1, FRAMES / 2, 0, FRAMES - 1] {
        let time = BASE + frame as i64 * STEP;
        let plan = PagePlan {
            store: store.clone(),
            timeline: "recording".into(),
            cursor: time,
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
            class_caps: vec![10],
        }
        .compile(&source, &metadata, &ticket)?;
        let mut snapshot = cache.prepare(&plan, &ticket).await?;
        let actual = snapshot.run(|hub| {
            let (_, entities) =
                hub.points_at_with_options(&store, "recording", time, 10, &options)?;
            let point = entities
                .iter()
                .find(|entity| entity.path == "/world/points")
                .context("Paged source omitted current cloud")?;
            ensure!(
                point.points.len() == POINTS,
                "Paged source cardinality changed"
            );
            let mut hash = Sha256::new();
            for point in &point.points {
                for value in point.position {
                    hash.update(value.to_le_bytes());
                }
            }
            ensure!(
                entities
                    .iter()
                    .any(|entity| entity.path == "/world/static" && entity.points.len() == 2),
                "Paged source lost static presence"
            );
            Ok(format!("{:x}", hash.finalize()))
        })?;
        ensure!(
            actual == expected(frame),
            "Independent source hash mismatch at frame {frame}"
        );
        ensure!(
            snapshot.resident_chunk_bytes() < 48 * 1024 * 1024,
            "Visible source page set exceeds admission"
        );
        evidence.push(serde_json::json!({"frame":frame,"time":time,"chunks":plan.chunks.values().map(|ids|ids.len()).sum::<usize>(),"source_page_bytes":snapshot.resident_chunk_bytes(),"source_hash":actual}));
    }
    let hidden = PagePlan {
        store,
        timeline: "recording".into(),
        cursor: BASE,
        entities: vec![],
        origins: BTreeSet::new(),
        class_caps: vec![10],
    }
    .compile(&source, &metadata, &ticket)?;
    ensure!(
        hidden.chunks.values().all(BTreeSet::is_empty),
        "Hidden view still requests source geometry"
    );
    println!(
        "{}",
        serde_json::json!({"passed":true,"synthetic":true,"source_bytes":source_bytes,"source_sha256":source.source_sha256,"page_budget_bytes":LIMIT,"charged_peak_bytes":budget.peak(),"retained_source_cache_bytes":cache.resident_bytes(),"evidence":evidence})
    );
    Ok(())
}
