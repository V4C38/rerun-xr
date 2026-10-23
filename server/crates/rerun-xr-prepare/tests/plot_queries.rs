//! SDK-authored query corpus compared with the original host query engine.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::{
    rich_panels_fixture::{BASE, fixture_with_long_logs},
    rich_series::SeriesRegistry,
};
use rerun_xr_replay::preparation::ReplayProfile;
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::{Value, json};
use std::{fs, path::PathBuf, process::Command};

#[tokio::test]
async fn exported_normalized_plot_queries_match_host_reference_windows() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    // Set only for the cross-language verification driver; ordinary tests leave no packages behind.
    let retained = std::env::var_os("RERUN_XR_PLOT_FIXTURE_OUTPUT").map(PathBuf::from);
    let root = retained.as_deref().unwrap_or(temporary.path());
    if retained.is_some() {
        ensure!(
            root.is_absolute() && !root.exists(),
            "Fixture output must be a fresh absolute directory"
        );
        fs::create_dir_all(root)?;
    }
    let path = root.join("source.rrd");
    let messages = fixture_with_long_logs()?;
    fs::write(
        &path,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    let profile_path = root.join("profile.json");
    fs::write(&profile_path, serde_json::to_vec(&profile)?)?;
    let source = PreparationSource::open(
        &path,
        None,
        profile,
        PreparationOptions {
            cache: root.join("cache"),
            memory_bytes: 512 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let sources = source.plot_sources()?;
    let text_sources = source.text_sources()?;
    let store = source.recording()["store_id"]
        .as_str()
        .context("Original store")?
        .to_owned();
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
            "--memory-mib",
            "512",
            "--allow-diagnostics",
            "--verify-reference",
        ])
        .output()?;
    ensure!(
        output.status.success(),
        "Export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let hub = rerun_xr_ingest::open_rrd(&path)?;
    let mut registry = SeriesRegistry::default();
    let mut cases = Vec::new();
    let step = 10_000_003;
    let windows = [
        [BASE, BASE + 159 * step],
        [BASE + 10 * step, BASE + 10 * step],
        [BASE + 10 * step + 1, BASE + 10 * step + 2],
        [BASE + 70 * step, BASE + 100 * step],
        [BASE + 90 * step, BASE + 110 * step],
        [BASE, BASE + 159 * step],
    ];
    for window in windows {
        let result =
            hub.rich_series_window(&store, "recording", &sources, window, 16, 9, &mut registry)?;
        let series=result.tile.series.iter().map(|s|json!({"id":s.series_idx,"times":s.times.iter().map(i64::to_string).collect::<Vec<_>>(),"values":s.values,"min":s.min,"max":s.max,"band":s.band,"breaks":s.breaks})).collect::<Vec<_>>();
        cases.push(json!({"window":window.map(|t|t.to_string()),"pixels":16,"view_id":9,"entities":sources.iter().map(|s|s.entity_idx).collect::<Vec<_>>(),"channels":result.channels,"series":series,"diagnostics":result.diagnostics}));
    }
    fs::write(
        root.join("reference.json"),
        serde_json::to_vec_pretty(&json!({"cases":cases}))?,
    )?;
    use rerun_xr_ingest::{normalized_text::TextKind, text_panels::LogFilter};
    let logs: Vec<_> = text_sources
        .iter()
        .filter(|s| s.kind == TextKind::Logs)
        .map(|s| (s.entity_idx, s.path.clone()))
        .collect();
    let documents: Vec<_> = text_sources
        .iter()
        .filter(|s| s.kind == TextKind::Documents)
        .map(|s| (s.entity_idx, s.path.clone()))
        .collect();
    let window = [BASE, BASE + 159 * step];
    let initial = hub.text_log_page(
        &store,
        "recording",
        &logs,
        window,
        BASE,
        None,
        None,
        &LogFilter::default(),
        14,
    )?;
    let after = initial
        .rows
        .last()
        .context("Expected first log page")?
        .cursor
        .clone();
    let next = hub.text_log_page(
        &store,
        "recording",
        &logs,
        window,
        BASE,
        None,
        Some(&after),
        &LogFilter::default(),
        14,
    )?;
    let before = next
        .rows
        .first()
        .context("Expected second log page")?
        .cursor
        .clone();
    let filters = [
        LogFilter::default(),
        LogFilter::default(),
        LogFilter::default(),
        LogFilter {
            levels: ["ERROR".to_owned()].into(),
            ..Default::default()
        },
        LogFilter {
            text: "SECOND REAL".into(),
            ..Default::default()
        },
        LogFilter {
            text: "missing 中文 Σ".into(),
            ..Default::default()
        },
        LogFilter {
            levels: ["SSERROR".to_owned()].into(),
            text: "İΣ SOURCE_AFTER_TRUNCATION".into(),
            ..Default::default()
        },
    ];
    let mut log_cases = vec![];
    for (i, filter) in filters.iter().enumerate() {
        let (before, after) = match i {
            1 => (None, Some(&after)),
            2 => (Some(&before), None),
            _ => (None, None),
        };
        let page = hub.text_log_page(
            &store,
            "recording",
            &logs,
            window,
            BASE,
            before,
            after,
            filter,
            14,
        )?;
        log_cases.push(json!({"window":window.map(|t|t.to_string()),"cursor":BASE.to_string(),"limit":14,"before":before,"after":after,"levels":filter.levels,"input_levels":if i==6 {vec!["ßerror".to_owned()]}else{filter.levels.iter().cloned().collect::<Vec<_>>()},"text":filter.text,"paths":filter.paths,"expected":page}));
    }
    let mut document_cases = vec![];
    for cursor in [
        BASE,
        BASE + 10 * step,
        BASE + 100 * step,
        BASE + 120 * step,
        BASE + 159 * step,
    ] {
        document_cases.push(json!({"cursor":cursor.to_string(),"expected":hub.text_documents_at(&store,"recording",cursor,&documents)?}));
    }
    fs::write(
        root.join("text-reference.json"),
        serde_json::to_vec_pretty(
            &json!({"logs":logs.iter().map(|(id,_)|id).collect::<Vec<_>>(),"documents":documents.iter().map(|(id,_)|id).collect::<Vec<_>>(),"log_cases":log_cases,"document_cases":document_cases}),
        )?,
    )?;
    let manifest: Value = serde_json::from_slice(&fs::read(package.join("manifest.json"))?)?;
    ensure!(
        manifest["required_features"]
            .as_array()
            .unwrap()
            .iter()
            .any(|v| v == "component_rows_v1"),
        "Missing normalized rows feature"
    );
    // A valid checksum cannot make a relabelled original text source acceptable.
    let invalid = root.join("invalid-text-catalogue");
    fs::create_dir(&invalid)?;
    let mut changed_manifest = manifest.clone();
    for file in manifest["files"].as_array().unwrap() {
        let name = file["path"].as_str().unwrap();
        let target = invalid.join(name);
        fs::create_dir_all(target.parent().unwrap())?;
        fs::copy(package.join(name), target)?;
    }
    let text_path = "queries/texts.json";
    let mut text_catalogue: Value = serde_json::from_slice(&fs::read(package.join(text_path))?)?;
    text_catalogue["sources"][0]["entity_path"] = json!("/changed-original-source");
    let changed = serde_json::to_vec(&text_catalogue)?;
    fs::write(invalid.join(text_path), &changed)?;
    let file = changed_manifest["files"]
        .as_array_mut()
        .unwrap()
        .iter_mut()
        .find(|f| f["path"] == text_path)
        .unwrap();
    file["length"] = json!(changed.len());
    file["sha256"] = json!(rerun_xr_package::sha256(&changed));
    fs::write(
        invalid.join("manifest.json"),
        serde_json::to_vec(&changed_manifest)?,
    )?;
    let rejected = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("verify")
        .arg("--package")
        .arg(&invalid)
        .arg("--deep")
        .output()?;
    ensure!(
        !rejected.status.success()
            && String::from_utf8_lossy(&rejected.stderr).contains("original text source"),
        "Deep verification accepted a checksum-valid relabelled source: {}",
        String::from_utf8_lossy(&rejected.stderr)
    );
    fs::remove_dir_all(invalid)?;
    ensure!(
        fs::read_dir(root.join("scratch"))?.count() == 0,
        "Export scratch leaked"
    );
    Ok(())
}
