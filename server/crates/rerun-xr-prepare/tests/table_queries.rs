//! Prepared dataframe cells are compared with the original pinned query engine.
use anyhow::{Context, Result, ensure};
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    encodings as e,
};
use rerun_xr_ingest::tables::{self, Settings};
use rerun_xr_replay::preparation::ReplayProfile;
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::{Value, json};
use std::{fs, path::PathBuf, process::Command};
const BASE: i64 = 1_800_000_000_000_000_001;
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}

#[tokio::test]
async fn native_prepared_dataframe_lanes_match_source_queries() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let retained = std::env::var_os("RERUN_XR_TABLE_FIXTURE_OUTPUT").map(PathBuf::from);
    let root = retained.as_deref().unwrap_or(temporary.path());
    if retained.is_some() {
        ensure!(
            root.is_absolute() && !root.exists(),
            "Fresh absolute fixture output required"
        );
        fs::create_dir_all(root)?;
    }
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("prepared_tables").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("metadata", &a::TextDocument::new("Original 静态 table 🦾"))?;
    for frame in 0..42i64 {
        rec.set_time_sequence("frame", frame);
        rec.set_timestamp_nanos_since_epoch("recording", BASE + frame * 10_000_003);
        for channel in 0..6 {
            if frame % (channel + 1) == 0 {
                rec.log(
                    format!("sensor/channel{channel}"),
                    &a::Scalars::new([frame as f64 + channel as f64 / 8.]),
                )?;
            }
        }
        if frame == 12 {
            rec.log("sensor", &a::Clear::recursive())?;
        }
        if frame == 20 {
            rec.log("sensor/channel1", &a::Scalars::new(Vec::<f64>::new()))?;
        }
        if frame == 25 {
            rec.log(
                "metadata",
                &a::TextDocument::new("temporal should lose to static"),
            )?;
        }
    }
    rec.disable_timeline("recording");
    rec.set_time_sequence("frame", 13);
    rec.log("sensor/only_frame", &a::Scalars::new([1234.25]))?;
    rec.flush_blocking()?;
    let mut messages = memory.take();
    let (bp, bpm) = re_sdk::RecordingStreamBuilder::new("prepared_tables")
        .blueprint()
        .memory()?;
    let mut views = Vec::new();
    for (n, latest) in [(1, false), (2, true)] {
        let view = format!("/view/{}", uuid(n));
        bp.log_static(
            view.as_str(),
            &b::ViewBlueprint::new("Dataframe")
                .with_display_name(format!("Prepared table {n}"))
                .with_space_origin("/"),
        )?;
        bp.log_static(
            format!("{view}/ViewContents"),
            &b::ViewContents::new(["+ /sensor/**", "+ /metadata"]),
        )?;
        let query = b::DataframeQuery::new()
            .with_apply_latest_at(latest)
            .with_auto_scroll(false);
        let query = if n == 2 {
            query.with_filter_is_not_null(re_sdk_types::blueprint::encodings::FilterIsNotNull {
                active: true.into(),
                column: re_sdk_types::blueprint::encodings::ComponentColumnSelector {
                    entity_path: "/sensor/channel0".into(),
                    component: "Scalars:missing".into(),
                },
            })
        } else {
            query
        };
        bp.log_static(format!("{view}/DataframeQuery"), &query)?;
        views.push(view);
    }
    bp.log_static(
        format!("/container/{}", uuid(10)),
        &b::ContainerBlueprint::new(bc::ContainerKind::Vertical).with_contents(views.clone()),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let blueprints = bpm.take();
    let blueprint_id = blueprints[0].store_id().clone();
    messages.extend(blueprints);
    messages.push(re_log_msg::LogMsg::BlueprintActivationCommand(
        re_log_msg::BlueprintActivationCommand {
            blueprint_id,
            make_active: true,
            make_default: true,
        },
    ));
    let path = root.join("source.rrd");
    fs::write(
        &path,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    let profile_path = root.join("profile.json");
    fs::write(&profile_path, serde_json::to_vec(&profile)?)?;
    let mut source = PreparationSource::open(
        &path,
        None,
        profile,
        PreparationOptions {
            cache: root.join("cache"),
            memory_bytes: 768 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let table_views = source.table_views()?;
    ensure!(table_views.len() == 2, "Expected two original table views");
    let store = source.recording()["store_id"]
        .as_str()
        .context("Missing store")?
        .to_owned();
    let mut descriptors = std::collections::BTreeMap::new();
    for timeline in ["recording", "frame"] {
        let cursor = if timeline == "frame" { 0 } else { BASE };
        let frame = source.frame(timeline, cursor).await?;
        for entity in frame.scene["entities"]
            .as_array()
            .context("Missing entities")?
        {
            if entity["kind"] == "table" {
                let view = entity["view_id"].as_u64().context("Missing view")? as u32;
                descriptors.insert(
                    (timeline.to_owned(), view),
                    (
                        entity["entity_idx"].clone(),
                        entity["params"]["table"].clone(),
                    ),
                );
            }
        }
    }
    source.close().await?;
    let package = root.join("package");
    let output = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("export")
        .arg("--file")
        .arg(&path)
        .arg("--profile")
        .arg(&profile_path)
        .arg("--output")
        .arg(&package)
        .arg("--cache")
        .arg(root.join("cache"))
        .arg("--scratch")
        .arg(root.join("scratch"))
        .args([
            "--timeline",
            "recording",
            "--timeline",
            "frame",
            "--memory-mib",
            "768",
            "--allow-diagnostics",
            "--verify-reference",
        ])
        .output()?;
    ensure!(
        output.status.success(),
        "Table export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let hub = rerun_xr_ingest::open_rrd(&path)?;
    let mut cases = Vec::new();
    for view in &table_views {
        for timeline in ["recording", "frame"] {
            let start = if timeline == "frame" { 0 } else { BASE };
            let end = if timeline == "frame" {
                41
            } else {
                BASE + 41 * 10_000_003
            };
            let (owner, descriptor) = descriptors
                .get(&(timeline.to_owned(), view.view_id))
                .context("Missing table descriptor")?;
            for selector in [
                Some(tables::ComponentSelection {
                    entity_path: "/sensor/only_frame".into(),
                    component: "Scalars:scalars".into(),
                }),
                view.settings.not_null.clone(),
            ]
            .into_iter()
            .flatten()
            {
                let settings = Settings {
                    timeline: Some(timeline.into()),
                    range: Some([start, end]),
                    not_null: Some(selector),
                    ..view.settings.clone()
                };
                let window = tables::Request {
                    rows: 12,
                    columns: 5,
                    ..Default::default()
                };
                let expected = hub.table_page(&store, timeline, &view.paths, &settings, &window)?;
                cases.push(json!({"viewer_timeline":timeline,"viewer_cursor":start.to_string(),"view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":window,"controls":settings,"expected":expected}));
            }
            for latest in [false, true] {
                for filtered in [false, true] {
                    for direction in [tables::Direction::After, tables::Direction::Before] {
                        let settings = Settings {
                            timeline: Some(timeline.into()),
                            range: Some([start, end]),
                            not_null: filtered.then(|| tables::ComponentSelection {
                                entity_path: "/sensor/channel1".into(),
                                component: "Scalars:scalars".into(),
                            }),
                            latest_at: latest,
                            ..view.settings.clone()
                        };
                        let request = tables::Request {
                            direction,
                            rows: 12,
                            columns: 5,
                            ..Default::default()
                        };
                        let expected =
                            hub.table_page(&store, timeline, &view.paths, &settings, &request)?;
                        cases.push(json!({"viewer_timeline":timeline,"viewer_cursor":start.to_string(),"view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":request,"controls":settings,"expected":expected}));
                        let step = if timeline == "frame" { 1 } else { 10_000_003 };
                        let mut narrow = settings.clone();
                        narrow.range = Some([start + 10 * step, start + 20 * step]);
                        let expected_narrow =
                            hub.table_page(&store, timeline, &view.paths, &narrow, &request)?;
                        cases.push(json!({"viewer_timeline":timeline,"viewer_cursor":start.to_string(),"view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":request,"controls":narrow,"expected":expected_narrow}));
                        for anchor in [expected.next, expected.previous].into_iter().flatten() {
                            let request = tables::Request {
                                anchor: Some(anchor),
                                column_offset: 3,
                                ..request.clone()
                            };
                            let expected =
                                hub.table_page(&store, timeline, &view.paths, &settings, &request)?;
                            cases.push(json!({"viewer_timeline":timeline,"viewer_cursor":start.to_string(),"view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":request,"controls":settings,"expected":expected}));
                        }
                    }
                }
            }
        }
    }
    fs::write(
        root.join("table-reference.json"),
        serde_json::to_vec_pretty(&json!({"cases":cases}))?,
    )?;
    let verify = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .args(["verify", "--deep", "--package"])
        .arg(&package)
        .output()?;
    ensure!(
        verify.status.success(),
        "Table verification failed: {}",
        String::from_utf8_lossy(&verify.stderr)
    );
    verify_checksum_valid_catalogue_corruption(&package, &root.join("scratch"))?;
    let manifest: Value = serde_json::from_slice(&fs::read(package.join("manifest.json"))?)?;
    ensure!(
        manifest["required_features"]
            .as_array()
            .context("Features")?
            .contains(&json!("table_rows_v1")),
        "Table feature not declared"
    );
    Ok(())
}

#[tokio::test]
async fn static_dataframe_preserves_original_rows_without_fabricated_clock() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let retained = std::env::var_os("RERUN_XR_TABLE_STATIC_FIXTURE_OUTPUT").map(PathBuf::from);
    let root = retained.as_deref().unwrap_or(temporary.path());
    if retained.is_some() {
        ensure!(
            root.is_absolute() && !root.exists(),
            "Fresh absolute static fixture root required"
        );
        fs::create_dir_all(root)?;
    }
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("prepared_static_tables").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("sensor/values", &a::Scalars::new([0., -0., f64::INFINITY]))?;
    rec.log_static("metadata", &a::TextDocument::new("无时钟 🦾".repeat(300)))?;
    rec.flush_blocking()?;
    let mut messages = memory.take();
    let (bp, bpm) = re_sdk::RecordingStreamBuilder::new("prepared_static_tables")
        .blueprint()
        .memory()?;
    let view = format!("/view/{}", uuid(1));
    bp.log_static(
        view.as_str(),
        &b::ViewBlueprint::new("Dataframe")
            .with_display_name("Original static rows")
            .with_space_origin("/"),
    )?;
    bp.log_static(
        format!("{view}/ViewContents"),
        &b::ViewContents::new(["+ /sensor/**", "+ /metadata"]),
    )?;
    bp.log_static(
        format!("/container/{}", uuid(10)),
        &b::ContainerBlueprint::new(bc::ContainerKind::Vertical).with_contents([view]),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let blueprint = bpm.take();
    let blueprint_id = blueprint[0].store_id().clone();
    messages.extend(blueprint);
    messages.push(re_log_msg::LogMsg::BlueprintActivationCommand(
        re_log_msg::BlueprintActivationCommand {
            blueprint_id,
            make_active: true,
            make_default: true,
        },
    ));
    let path = root.join("source.rrd");
    fs::write(
        &path,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    let profile_path = root.join("profile.json");
    fs::write(&profile_path, serde_json::to_vec(&profile)?)?;
    let mut source = PreparationSource::open(
        &path,
        None,
        profile,
        PreparationOptions {
            cache: root.join("cache"),
            memory_bytes: 768 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let views = source.table_views()?;
    ensure!(views.len() == 1, "Static table missing");
    let view = &views[0];
    let store = source.recording()["store_id"]
        .as_str()
        .context("Missing store")?
        .to_owned();
    let frame = source.frame("@static_navigation", 0).await?;
    let entity = frame.scene["entities"]
        .as_array()
        .context("Missing scene")?
        .iter()
        .find(|entity| entity["kind"] == "table")
        .context("Static descriptor")?;
    let descriptor = entity["params"]["table"].clone();
    let owner = entity["entity_idx"].clone();
    source.close().await?;
    let package = root.join("package");
    let output = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("export")
        .arg("--file")
        .arg(&path)
        .arg("--profile")
        .arg(&profile_path)
        .arg("--output")
        .arg(&package)
        .arg("--cache")
        .arg(root.join("cache"))
        .arg("--scratch")
        .arg(root.join("scratch"))
        .args([
            "--timeline",
            "@static_navigation",
            "--memory-mib",
            "768",
            "--allow-diagnostics",
            "--verify-reference",
        ])
        .output()?;
    ensure!(
        output.status.success(),
        "Static table export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let hub = rerun_xr_ingest::open_rrd(&path)?;
    let mut cases = Vec::new();
    for latest in [false, true] {
        let settings = Settings {
            latest_at: latest,
            ..view.settings.clone()
        };
        let window = tables::Request::default();
        let expected = hub.table_page(
            &store,
            "@static_navigation",
            &view.paths,
            &settings,
            &window,
        )?;
        ensure!(
            expected.rows.len() == 1 && expected.rows[0].time.is_none(),
            "Static table invented time"
        );
        for (column, cell) in expected.columns.iter().zip(&expected.rows[0].cells) {
            if column.entity_idx.is_some() && !cell.null {
                ensure!(
                    cell.source_time.is_none() && cell.source_row_id.is_some(),
                    "Original static provenance lost"
                );
            }
        }
        cases.push(json!({"viewer_timeline":"@static_navigation","viewer_cursor":"0","view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":window,"controls":settings,"expected":expected}));
    }
    fs::write(
        root.join("table-reference.json"),
        serde_json::to_vec_pretty(&json!({"cases":cases}))?,
    )?;
    Ok(())
}

#[tokio::test]
#[ignore = "Requires retained original Go2 table corpus and independent source oracle"]
async fn authentic_go2_table_slice_preserves_original_source_values() -> Result<()> {
    let root = PathBuf::from(
        std::env::var_os("RERUN_XR_TABLE_AUTHENTIC_OUTPUT")
            .context("Fresh external authentic output required")?,
    );
    ensure!(
        root.is_absolute() && !root.exists(),
        "Fresh absolute authentic output required"
    );
    fs::create_dir_all(&root)?;
    let source_root = PathBuf::from(
        std::env::var_os("RERUN_XR_TABLE_AUTHENTIC_SOURCE")
            .unwrap_or_else(|| "/Volumes/M2_EXT_1/Development/Builds/table-next".into()),
    );
    let path = source_root.join("go2-source-tables.rrd");
    let oracle: Value =
        serde_json::from_slice(&fs::read(source_root.join("source-reference.json"))?)?;
    ensure!(
        rerun_xr_package::sha256(&fs::read(&path)?) == oracle["recording_sha256"],
        "Authentic source checksum changed"
    );
    let timeline = oracle["timeline"].as_str().context("Oracle timeline")?;
    let samples = oracle["samples"][timeline]
        .as_array()
        .context("Original source samples")?;
    let start = samples
        .iter()
        .filter_map(|s| s["time"].as_i64())
        .min()
        .context("Original first sample")?;
    let last = samples
        .iter()
        .filter_map(|s| s["time"].as_i64())
        .max()
        .context("Original last sample")?;
    let end = (start + 2_000_000_000).min(last);
    let profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    let profile_path = root.join("profile.json");
    fs::write(&profile_path, serde_json::to_vec(&profile)?)?;
    let mut source = PreparationSource::open(
        &path,
        None,
        profile,
        PreparationOptions {
            cache: root.join("cache"),
            memory_bytes: 768 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let views = source.table_views()?;
    ensure!(views.len() == 2, "Expected original two-table blueprint");
    let store = source.recording()["store_id"]
        .as_str()
        .context("Original store")?
        .to_owned();
    let frame = source.frame(timeline, start).await?;
    let mut descriptors = std::collections::BTreeMap::new();
    for entity in frame.scene["entities"]
        .as_array()
        .context("Original scene")?
    {
        if entity["kind"] == "table" {
            descriptors.insert(
                entity["view_id"].as_u64().context("View ID")? as u32,
                (
                    entity["entity_idx"].clone(),
                    entity["params"]["table"].clone(),
                ),
            );
        }
    }
    source.close().await?;
    let package = root.join("package");
    let output = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("export")
        .arg("--file")
        .arg(&path)
        .arg("--profile")
        .arg(&profile_path)
        .arg("--output")
        .arg(&package)
        .arg("--cache")
        .arg(root.join("cache"))
        .arg("--scratch")
        .arg(root.join("scratch"))
        .arg("--timeline")
        .arg(timeline)
        .arg("--start")
        .arg(start.to_string())
        .arg("--end")
        .arg(end.to_string())
        .args([
            "--memory-mib",
            "768",
            "--allow-diagnostics",
            "--verify-reference",
        ])
        .output()?;
    ensure!(
        output.status.success(),
        "Authentic export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let hub = rerun_xr_ingest::open_rrd(&path)?;
    let mut cases = Vec::new();
    let mut probes = 0;
    for view in &views {
        let (owner, descriptor) = descriptors
            .get(&view.view_id)
            .context("Original descriptor")?;
        for latest in [false, true] {
            for direction in [tables::Direction::After, tables::Direction::Before] {
                for offset in [0, 2] {
                    let settings = Settings {
                        timeline: Some(timeline.into()),
                        range: Some([start, end]),
                        latest_at: latest,
                        ..view.settings.clone()
                    };
                    let window = tables::Request {
                        rows: 12,
                        columns: 3,
                        column_offset: offset,
                        direction,
                        ..Default::default()
                    };
                    let expected =
                        hub.table_page(&store, timeline, &view.paths, &settings, &window)?;
                    for row in &expected.rows {
                        for (column, cell) in expected.columns.iter().zip(&row.cells) {
                            if column.component.as_deref() == Some("Scalars:scalars") && !cell.null
                            {
                                let sample = samples
                                    .iter()
                                    .find(|sample| {
                                        sample["path"].as_str() == column.entity_path.as_deref()
                                            && sample["time"].as_i64() == cell.source_time
                                            && sample["row_id"].as_str()
                                                == cell.source_row_id.as_deref()
                                    })
                                    .context("Cell not in independent original source oracle")?;
                                let values: Vec<f64> = serde_json::from_str(&cell.text)?;
                                ensure!(
                                    values.len()
                                        == sample["values"]
                                            .as_array()
                                            .context("Original values")?
                                            .len(),
                                    "Original scalar arity changed"
                                );
                                for (value, original) in
                                    values.iter().zip(sample["values"].as_array().unwrap())
                                {
                                    ensure!(
                                        format!("{:016x}", value.to_bits()) == original["bits"],
                                        "Original scalar bits changed"
                                    );
                                    probes += 1;
                                }
                            }
                        }
                    }
                    cases.push(json!({"viewer_timeline":timeline,"viewer_cursor":start.to_string(),"view_id":view.view_id,"owner":owner,"descriptor":descriptor,"window":window,"controls":settings,"expected":expected}));
                }
            }
        }
    }
    ensure!(probes > 0, "No original values verified");
    fs::write(
        root.join("table-reference.json"),
        serde_json::to_vec_pretty(
            &json!({"source":oracle["source"],"source_sha256":oracle["source_sha256"],"license":oracle["license"],"recording":path,"range":[start.to_string(),end.to_string()],"original_scalar_bit_probes":probes,"cases":cases}),
        )?,
    )?;
    Ok(())
}

fn verify_checksum_valid_catalogue_corruption(
    package: &std::path::Path,
    scratch: &std::path::Path,
) -> Result<()> {
    let temporary = tempfile::tempdir_in(scratch)?;
    let copy = temporary.path();
    let original_manifest: Value =
        serde_json::from_slice(&fs::read(package.join("manifest.json"))?)?;
    for file in original_manifest["files"]
        .as_array()
        .context("Manifest files")?
    {
        let relative = file["path"].as_str().context("Manifest path")?;
        let destination = copy.join(relative);
        fs::create_dir_all(destination.parent().context("Parent")?)?;
        fs::copy(package.join(relative), destination)?;
    }
    let catalogue_path = copy.join("queries/tables.json");
    let original = fs::read(&catalogue_path)?;
    for mutation in [0, 1, 2] {
        let mut catalogue: Value = serde_json::from_slice(&original)?;
        match mutation {
            0 => catalogue["views"][0]["source_ids"][0] = json!(u32::MAX),
            1 => {
                catalogue["views"][0]["contexts"][0]["sparse"]["cells"][0] =
                    catalogue["views"][0]["contexts"][0]["latest_at"]["cells"][0].clone()
            }
            _ => catalogue["views"][0]["contexts"][0]["filters"][0]["candidates"] = json!(u32::MAX),
        }
        let bytes = rerun_xr_package::json_bytes(&catalogue)?;
        fs::write(&catalogue_path, &bytes)?;
        let mut manifest = original_manifest.clone();
        let file = manifest["files"]
            .as_array_mut()
            .context("Files")?
            .iter_mut()
            .find(|file| file["path"] == "queries/tables.json")
            .context("Table catalogue file")?;
        file["sha256"] = json!(rerun_xr_package::sha256(&bytes));
        file["length"] = json!(bytes.len());
        fs::write(copy.join("manifest.json"), serde_json::to_vec(&manifest)?)?;
        let shallow = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
            .args(["verify", "--package"])
            .arg(copy)
            .output()?;
        ensure!(
            shallow.status.success(),
            "Malformed test did not preserve checksums: {}",
            String::from_utf8_lossy(&shallow.stderr)
        );
        let verification = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
            .args(["verify", "--deep", "--package"])
            .arg(copy)
            .output()?;
        ensure!(
            !verification.status.success(),
            "Checksum-valid malformed table catalogue accepted ({mutation})"
        );
    }
    Ok(())
}
