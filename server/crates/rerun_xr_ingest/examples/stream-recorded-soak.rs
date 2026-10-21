//! Native pinned SDK replay of genuine Go2-derived values. The clock and all logged RowIds are NEW.
use anyhow::{Context, Result, ensure};
use re_sdk_types::archetypes as a;
use rerun_xr_ingest::{pose_options::GeometryOptions, source};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeSet,
    path::PathBuf,
    time::{Duration, Instant},
};
fn main() -> Result<()> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    ensure!(
        args.len() == 4,
        "URI SOURCE_RRD OUTPUT_DIR DURATION_SECONDS"
    );
    let root = PathBuf::from(&args[2]);
    std::fs::create_dir_all(&root)?;
    let seconds: u64 = args[3].parse()?;
    ensure!((1..=90000).contains(&seconds), "duration bound");
    let source_path = &args[1];
    let source_sha = format!("{:x}", Sha256::digest(std::fs::read(source_path)?));
    let (mut hub, _) = source::load(source_path, Duration::from_secs(180), false)?;
    let entry = hub
        .catalog()
        .into_iter()
        .find(|v| v.recording)
        .context("no recording")?;
    let store = entry.store_id;
    let timeline = hub
        .timeline_info(&store)?
        .into_iter()
        .find(|v| v.name == "log_time")
        .context("recording timeline")?;
    let source_coordinates = hub.view_coordinates(&store, "log_time", timeline.range[1])?;
    let paths = BTreeSet::from(["/world/global_map".to_owned()]);
    let options = GeometryOptions {
        visible_paths: Some(paths),
        ..Default::default()
    };
    let (_, points) =
        hub.points_at_with_options(&store, "log_time", timeline.range[1], 10, &options)?;
    let points = points
        .into_iter()
        .find(|p| p.path == "/world/global_map")
        .context("authentic global map absent")?;
    ensure!(
        points.points.len() >= 4096,
        "not enough genuine map vertices"
    );
    let original_count = points.points.len();
    let original_point_time = points.sample_time;
    let selected = (0..4096)
        .map(|i| points.points[i * original_count / 4096])
        .collect::<Vec<_>>();
    drop(points);
    let mut hash = Sha256::new();
    for p in &selected {
        for v in p.position {
            hash.update(v.to_le_bytes());
        }
        hash.update(p.rgba);
    }
    let point_hash = format!("{:x}", hash.finalize());
    let times = hub.image_timestamps(&store, "log_time", "/world/color_image")?;
    ensure!(times.len() >= 8, "genuine camera sample count");
    let image_options = GeometryOptions {
        visible_paths: Some(BTreeSet::from(["/world/color_image".to_owned()])),
        ..Default::default()
    };
    let mut images = Vec::new();
    let mut image_provenance = Vec::new();
    for i in 0..8 {
        let time = times[i * times.len() / 8];
        let image = hub
            .images_at_with_options(
                &store,
                "log_time",
                time,
                10,
                320 * 180,
                &BTreeSet::new(),
                &image_options,
            )?
            .into_iter()
            .find(|v| v.path == "/world/color_image")
            .context("camera sample missing")?;
        let sample_time = image.sample_time;
        let tile = image.tile.context("camera unavailable")?;
        image_provenance.push(serde_json::json!({"original_query_time":time,"original_sample_time":sample_time,"original_resolution":image.source_resolution,"delivered_resolution":[tile.width,tile.height],"encoding":tile.format,"sha256":format!("{:x}",Sha256::digest(&tile.body))}));
        images.push(tile);
    }
    drop(hub);
    std::fs::write(
        root.join("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"source":source_path,"source_sha256":source_sha,"original_store":store,"original_clock":"log_time","source_coordinates":source_coordinates,"map_path":"/world/global_map","original_map_sample_time":original_point_time,"original_map_vertices":original_count,"selected_map_vertices":selected.len(),"selection":"4096 deterministic evenly indexed original world-space map vertices; repeat values as a temporal pressure source, not genuine scans","point_samples":selected.iter().enumerate().filter(|(i,_)| i%513==0).map(|(i,p)|serde_json::json!({"index":i,"position":p.position,"rgba":p.rgba})).collect::<Vec<_>>(),"selected_world_point_rgba_sha256":point_hash,"images":image_provenance,"derived_clock":"soak_clock nanoseconds; monotonic 500ms rows, NOT original recording clock","new_sdk_row_ids":true,"physical_live_go2":false,"authentic_values_but_replayed":true}),
        )?,
    )?;
    let rec = re_sdk::RecordingStreamBuilder::new("Go2-recorded-values-local-soak")
        .connect_grpc_opts(&args[0])?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/",
        &a::ViewCoordinates::new(
            source_coordinates
                .parse::<re_sdk_types::components::ViewCoordinates>()
                .map_err(anyhow::Error::msg)?,
        ),
    )?;
    rec.log_static(
        "source/static_map",
        &a::Points3D::new(selected.iter().take(32).map(|p| p.position))
            .with_colors(selected.iter().take(32).map(|p| p.rgba)),
    )?;
    let started = Instant::now();
    let base = 1_800_000_000_000_000_001i64;
    let mut frame = 0u64;
    let mut reconnects = 0;
    while started.elapsed() < Duration::from_secs(seconds) {
        let target = Duration::from_millis(frame * 500);
        if let Some(wait) = target.checked_sub(started.elapsed()) {
            std::thread::sleep(wait);
        }
        rec.set_time(
            "soak_clock",
            re_sdk::TimeCell::from_timestamp_nanos_since_epoch(base + frame as i64 * 500_000_000),
        );
        rec.log(
            "source/replayed_map",
            &a::Points3D::new(selected.iter().map(|p| p.position))
                .with_colors(selected.iter().map(|p| p.rgba)),
        )?;
        if frame.is_multiple_of(2) {
            let tile = &images[(frame as usize / 2) % images.len()];
            match tile.format {
                1 | 2 => rec.log(
                    "source/camera",
                    &a::EncodedImage::from_file_contents(tile.body.clone()),
                )?,
                4 => rec.log(
                    "source/camera",
                    &a::Image::from_rgba32(
                        tile.body.clone(),
                        [tile.width as u32, tile.height as u32],
                    ),
                )?,
                _ => anyhow::bail!("unsupported extracted image format"),
            };
        }
        // This secondary lifecycle probe is explicitly synthetic; genuine map/camera values stay unchanged.
        if frame.is_multiple_of(120) {
            rec.log("synthetic/lifecycle", &a::Points3D::new([[1., 2., 3.]]))?;
        } else if frame % 120 == 60 {
            rec.log("synthetic/lifecycle", &a::Clear::recursive())?;
        }
        rec.flush_blocking()?;
        frame += 1;
        if frame.is_multiple_of(600)
            && started.elapsed() + Duration::from_secs(2) < Duration::from_secs(seconds)
        {
            rec.disconnect();
            std::thread::sleep(Duration::from_secs(1));
            rec.connect_grpc_opts(&args[0])?;
            reconnects += 1;
        }
        if frame.is_multiple_of(10) {
            std::fs::write(
                root.join("producer-progress.next"),
                serde_json::to_vec(
                    &serde_json::json!({"frames":frame,"elapsed_seconds":started.elapsed().as_secs_f64(),"publisher_reconnects":reconnects,"last_derived_time":base+(frame-1)as i64*500_000_000}),
                )?,
            )?;
            std::fs::rename(
                root.join("producer-progress.next"),
                root.join("producer-progress.json"),
            )?;
        }
    }
    rec.flush_blocking()?;
    rec.disconnect();
    std::fs::write(
        root.join("producer-complete.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"frames":frame,"elapsed_seconds":started.elapsed().as_secs_f64(),"publisher_reconnects":reconnects,"source_sha256":source_sha,"result":"passed"}),
        )?,
    )?;
    Ok(())
}
