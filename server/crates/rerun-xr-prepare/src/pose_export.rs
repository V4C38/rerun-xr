//! Bounded source pose artifact bound to the exact immutable playback package.
use super::{PoseExport, file_by_path, open_package};
use anyhow::{Context, Result, ensure};
use rerun_xr_package::timeline;
use rerun_xr_replay::preparation::ReplayProfile;
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::json;
use std::{fs, io::Write};

pub async fn export(args: PoseExport) -> Result<()> {
    ensure!(
        args.output.is_absolute() && args.cache.is_absolute() && !args.output.exists(),
        "Explicit new output/cache paths required"
    );
    ensure!(
        (512..=16384).contains(&args.memory_mib)
            && (1..=512).contains(&args.chunk_mib)
            && args.maximum_gap_ticks > 0,
        "Invalid pose query admission/gap"
    );
    let package = open_package(&args.package)?;
    package.verify_files()?;
    let identity = rerun_xr_package::sha256(&fs::read(args.package.join("manifest.json"))?);
    let number = package
        .manifest
        .timelines
        .iter()
        .position(|t| t == &args.timeline)
        .context("Timeline is not included in playback")?;
    let directory = timeline::read_directory(
        &package,
        file_by_path(&package, &format!("timelines/{number:04}/directory.json"))?,
    )?;
    let window = directory.validate()?;
    let mut cursor = timeline::TimelineCursor::new(&package, &directory)?;
    let state = cursor.at(window[0])?;
    let entity = state.scene["entities"]
        .as_array()
        .context("Missing prepared scene")?
        .iter()
        .find(|e| e["params"]["entity_path"] == args.entity)
        .context("Pose entity requires an included 3D representation")?;
    let view = state.blueprint["views"]
        .as_array()
        .context("Missing prepared blueprint")?
        .iter()
        .find(|v| {
            v["view_id"] == entity["view_id"]
                && v["class"] == "Spatial3D"
                && v["space_origin"] == "/"
        })
        .context("Pose source must belong to an included recording-root 3D view")?;
    // Root-origin views with omitted context use the portable ViewContext's
    // documented identity default; this is not a calibration inferred from data.
    let view_matrix = entity["params"]
        .get("view_from_root")
        .or_else(|| view.get("view_from_root"))
        .cloned()
        .unwrap_or_else(|| json!([1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.]));
    ensure!(
        view_matrix.as_array().is_some_and(
            |m| m.len() == 12 && m.iter().all(|v| v.as_f64().is_some_and(f64::is_finite))
        ),
        "Invalid source view matrix"
    );
    let profile: ReplayProfile = serde_json::from_value(package.manifest.profile.clone())?;
    let mut source = PreparationSource::open(
        &args.file,
        Some(&package.manifest.store_id),
        profile,
        PreparationOptions {
            cache: args.cache,
            memory_bytes: args.memory_mib * 1024 * 1024,
            chunk_bytes: args.chunk_mib * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    ensure!(
        source.source_sha256().as_deref() == Some(package.manifest.source_sha256.as_str()),
        "Pose source differs from original playback recording"
    );
    let result = source
        .pose_trajectory(&args.timeline, window, &args.entity, args.maximum_gap_ticks)
        .await;
    source.close().await?;
    let mut result = result?;
    result["format"] = json!("rerun-xr-pose-trajectory/1");
    result["binding"] = json!({"source_sha256":package.manifest.source_sha256,"replay_manifest_sha256":identity,"store_id":package.manifest.store_id});
    result["source_view_id"] = entity["view_id"].clone();
    result["view_origin"] = json!("/");
    result["view_from_root"] = view_matrix;
    result["native_sdk_revision"] = json!("da3164fcb09437b5b32375460a8626cd3f960ddd");
    let parent = args
        .output
        .parent()
        .context("Pose output requires parent")?;
    fs::create_dir_all(parent)?;
    let mut temporary = tempfile::NamedTempFile::new_in(parent)?;
    temporary.write_all(&serde_json::to_vec(&result)?)?;
    temporary.as_file().sync_all()?;
    temporary.persist_noclobber(&args.output)?;
    println!(
        "{}",
        json!({"output":args.output,"vertices":result["vertices"].as_array().map(Vec::len),"binding":result["binding"]})
    );
    Ok(())
}
