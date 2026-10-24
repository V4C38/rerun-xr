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
        bp.log_static(
            format!("{view}/DataframeQuery"),
            &b::DataframeQuery::new()
                .with_apply_latest_at(latest)
                .with_auto_scroll(false),
        )?;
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
