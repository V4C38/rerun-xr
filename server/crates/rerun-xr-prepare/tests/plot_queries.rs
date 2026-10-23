//! SDK-authored query corpus compared with the original host query engine.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::{
    rich_panels_fixture::{BASE, fixture},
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
    let messages = fixture()?;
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
    let manifest: Value = serde_json::from_slice(&fs::read(package.join("manifest.json"))?)?;
    ensure!(
        manifest["required_features"]
            .as_array()
            .unwrap()
            .iter()
            .any(|v| v == "component_rows_v1"),
        "Missing normalized rows feature"
    );
    ensure!(
        fs::read_dir(root.join("scratch"))?.count() == 0,
        "Export scratch leaked"
    );
    Ok(())
}
