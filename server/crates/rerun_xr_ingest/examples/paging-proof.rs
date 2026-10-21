use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::{
    StoreHub,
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
fn signature(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    t: i64,
    paths: &BTreeSet<String>,
) -> Result<serde_json::Value> {
    let options = GeometryOptions {
        visible_paths: Some(paths.clone()),
        ..Default::default()
    };
    let (_, points) = hub.points_at_with_options(store, timeline, t, 10, &options)?;
    let images =
        hub.images_at_with_options(store, timeline, t, 10, 921600, &BTreeSet::new(), &options)?;
    let mut parts = Vec::new();
    for point in points {
        let mut hash = Sha256::new();
        for value in &point.points {
            for x in value.position {
                hash.update(x.to_le_bytes());
            }
            hash.update(value.rgba);
        }
        parts.push(serde_json::json!({"kind":"points","path":point.path,"t":point.sample_time,"hz":point.source_hz,"n":point.points.len(),"reason":point.reason,"sha":format!("{:x}",hash.finalize())}));
    }
    for image in images {
        let encoded = image.tile.map(|tile| tile.encode()).transpose()?;
        parts.push(serde_json::json!({"kind":"image","path":image.path,"t":image.sample_time,"hz":image.source_hz,"reason":image.reason,"sha":encoded.map(|v|format!("{:x}",Sha256::digest(v)))}));
    }
    let excluded = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.store_id == store)
        .map(|entry| {
            entry
                .entities
                .into_iter()
                .filter(|path| !paths.contains(path))
                .collect::<BTreeSet<_>>()
        })
        .unwrap_or_default();
    for camera in hub.cameras_at_typed(store, timeline, t, 5, 76800, &excluded)? {
        if let Some(panel) = camera.panel {
            let color = if let Some(path) = &panel.registration_camera_path {
                hub.registered_color_at(
                    store,
                    timeline,
                    panel.sample_time,
                    path,
                    panel.source_resolution,
                    panel.registration_image_from_pixel,
                    640 * 480,
                    100_000_000,
                )?
            } else {
                None
            };
            parts.push(serde_json::json!({"kind":"depth","path":camera.path,"t":panel.sample_time,"hz":panel.source_hz,"sha":format!("{:x}",Sha256::digest(panel.tile.encode()?)),"projection":panel.projection,"color":color.map(|image|serde_json::json!({"path":image.path,"t":image.sample_time,"sha":image.tile.map(|tile|tile.encode().map(|bytes|format!("{:x}",Sha256::digest(bytes)))).transpose().unwrap()}))}));
        }
    }
    parts.sort_by_key(|part| part["path"].as_str().unwrap_or_default().to_owned());
    Ok(serde_json::json!(parts))
}
#[tokio::main]
async fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(
        args.len() >= 6,
        "paging-proof RRD CACHE TIMELINE TIME PATH..."
    );
    let path = Path::new(&args[1]);
    let budget = PageBudget::new(512 * 1024 * 1024)?;
    let ticket = PageGeneration::default().next();
    let status = Arc::new(Mutex::new(PagingProgress::default()));
    let source = PagedSource::open(
        path,
        Path::new(&args[2]),
        budget.clone(),
        PagingLimits::default(),
        &ticket,
        status.clone(),
    )
    .await?
    .context("Source has no footer")?;
    let metadata = source.metadata()?;
    let store = metadata
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .context("No recording")?
        .store_id;
    let cursor = args[4].parse::<i64>()?;
    let paths = args[5..].iter().cloned().collect::<BTreeSet<_>>();
    let mut cache = PageCache::new(source.clone(), 256 * 1024 * 1024)?;
    let mut eager = rerun_xr_ingest::open_rrd(path)?;
    let mut evidence = Vec::new();
    for time in [cursor, cursor + 500_000_000, cursor - 500_000_000, cursor] {
        let plan = PagePlan {
            store: store.clone(),
            timeline: args[3].clone(),
            cursor: time,
            entities: paths
                .iter()
                .map(|path| PageEntity {
                    path: path.clone(),
                    spatial: true,
                    range: None,
                    sample_times: Vec::new(),
                })
                .collect(),
            origins: BTreeSet::new(),
            class_caps: vec![10, 5],
        }
        .compile(&source, &metadata, &ticket)?;
        let mut page = cache.prepare(&plan, &ticket).await?;
        let actual = page.run(|hub| signature(hub, &store, &args[3], time, &paths))?;
        let expected = signature(&mut eager, &store, &args[3], time, &paths)?;
        ensure!(
            actual == expected,
            "Paged/eager mismatch at {time}:\nactual={actual}\nexpected={expected}"
        );
        evidence.push(serde_json::json!({"t":time,"chunks":plan.chunks.values().map(|ids|ids.len()).sum::<usize>(),"bytes":page.resident_chunk_bytes(),"parts":actual}));
    }
    println!(
        "{}",
        serde_json::json!({"passed":true,"source_sha256":source.source_sha256,"peak":budget.peak(),"progress":*status.lock().unwrap(),"evidence":evidence})
    );
    Ok(())
}
