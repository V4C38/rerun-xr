use super::*;

#[tokio::test]
#[ignore = "requires original URDF via RERUN_XR_URDF_RRD and an external test root"]
async fn original_urdf_paged_snapshots_share_charged_immutable_models() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var("RERUN_XR_URDF_RRD")?);
    let temporary = tempfile::tempdir_in(std::env::var("RERUN_XR_PACKAGE_TEST_ROOT")?)?;
    let profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    let mut source = PreparationSource::open(
        &path,
        None,
        profile,
        PreparationOptions {
            cache: temporary.path().join("index"),
            memory_bytes: 2048 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let paged = source
        .owner
        .source()
        .context("source unexpectedly used eager path")?;
    let budget = paged.budget.clone();
    let weak = Arc::downgrade(&paged);
    let hash = source.source_sha256();
    ensure!(
        hash.as_deref() == Some(std::env::var("RERUN_XR_EXPECTED_SOURCE_SHA256")?.as_str()),
        "original source hash differs from independent corpus receipt"
    );
    let mut initial_geometry = None;
    let mut initial = None;
    let mut moved = false;
    for time in [0, 1_000_000_000, 5_000_000_000, 10_000_000_000, 0] {
        let frame = source.frame("example_time", time).await?;
        let entities = frame.scene["entities"]
            .as_array()
            .context("scene entities missing")?;
        let meshes = entities
            .iter()
            .filter(|e| {
                e["kind"] == "mesh"
                    && e["params"]["entity_path"]
                        .as_str()
                        .is_some_and(|p| p.starts_with("/so_arm100/visual_geometries/"))
            })
            .collect::<Vec<_>>();
        ensure!(meshes.len() == 13, "original visual population differs");
        let poses = meshes
            .iter()
            .map(|e| {
                (
                    (e["params"]["entity_path"].clone()),
                    e["params"]["mesh_draws"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .map(|d| d["root_from_mesh"].clone())
                        .collect::<Vec<_>>(),
                )
            })
            .collect::<Vec<_>>();
        if let Some(first) = &initial {
            if time == 0 {
                ensure!(&poses == first, "reverse source poses differ");
            } else {
                moved |= poses != *first;
            }
        } else {
            initial = Some(poses);
        }
        let blobs = frame.blobs().collect::<std::collections::BTreeMap<_, _>>();
        let geometry = meshes
            .iter()
            .map(|entity| {
                let parts = entity["blob_ids"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .map(|id| {
                        let frame = blobs[&id.as_u64().unwrap()];
                        let (mut tile, texture) =
                            rerun_xr_protocol::meshes::MeshTile::decode_minor1(&frame[24..])?;
                        tile.albedo_factor = [255; 4];
                        tile.encode_minor1(texture)
                    })
                    .collect::<Result<Vec<_>>>()?;
                Ok((entity["params"]["entity_path"].clone(), parts))
            })
            .collect::<Result<Vec<_>>>()?;
        if let Some(original) = &initial_geometry {
            ensure!(
                &geometry == original,
                "original geometry changed across paged snapshots"
            );
        } else {
            initial_geometry = Some(geometry);
        }
        for (_, bytes) in frame.blobs() {
            if &bytes[..4] == b"MESH" {
                rerun_xr_protocol::meshes::MeshTile::decode_minor1(&bytes[24..])?;
            }
        }
        let stats = paged.asset_cache_stats();
        ensure!(
            stats.entries == 13 && stats.loads == 13,
            "paged snapshots reconverted original models: {stats:?}"
        );
        ensure!(
            stats.bytes > 0
                && stats.bytes <= 64 * 1024 * 1024
                && budget.used() >= stats.bytes as u64,
            "shared model allocations are uncharged"
        );
        ensure!(source.source_sha256() == hash, "source identity changed");
        eprintln!(
            "PAGED_URDF cursor={time} models={} loads={} model_bytes={} source_used={}",
            stats.entries,
            stats.loads,
            stats.bytes,
            budget.used()
        );
    }
    ensure!(moved, "original arm poses did not animate");
    drop(paged);
    drop(source);
    for _ in 0..100 {
        if weak.upgrade().is_none() {
            break;
        }
        tokio::time::sleep(std::time::Duration::from_millis(10)).await;
    }
    ensure!(
        weak.upgrade().is_none() && budget.used() == 0,
        "source/model leases survived source release"
    );
    Ok(())
}
