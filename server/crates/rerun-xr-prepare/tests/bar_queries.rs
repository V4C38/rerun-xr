//! Complete SDK vectors, native reference windows and original source provenance.
use anyhow::{Context, Result, ensure};
use re_sdk_types::{
    archetypes as a,
    encodings::{TensorBuffer, TensorData},
};
use rerun_xr_replay::preparation::ReplayProfile;
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::{Value, json};
use std::{fs, path::PathBuf, process::Command};
const BASE: i64 = 1_800_000_000_000_000_001;
fn tensor(values: Vec<f64>) -> TensorData {
    TensorData::new(vec![values.len() as u64], TensorBuffer::F64(values.into()))
}
#[tokio::test]
async fn original_bar_vectors_support_arbitrary_native_windows() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let retained = std::env::var_os("RERUN_XR_BAR_FIXTURE_OUTPUT").map(PathBuf::from);
    let root = retained.as_deref().unwrap_or(temporary.path());
    if retained.is_some() {
        ensure!(
            root.is_absolute() && !root.exists(),
            "Fresh absolute output required"
        );
        fs::create_dir_all(root)?;
    }
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("prepared_bars").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "static",
        &a::BarChart::new(tensor(vec![-1., 4., 0., f64::INFINITY])).with_widths([2., -1.]),
    )?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE);
    rec.log("static", &a::BarChart::new(tensor(vec![99., 100.])))?;
    rec.log(
        "bars/dense",
        &a::BarChart::new(tensor(
            (0..3000)
                .map(|i| {
                    if i % 97 == 0 {
                        f64::NAN
                    } else {
                        (i % 37) as f64 - 19.
                    }
                })
                .collect(),
        ))
        .with_abscissa(tensor((0..2900).map(|i| (i * 17 % 2900) as f64).collect()))
        .with_widths([0., -3., 1.])
        .with_color([11, 220, 180, 220]),
    )?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE + 10_000_000_000);
    rec.log(
        "bars/dense",
        &a::BarChart::update_fields().with_widths([5000.]),
    )?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE + 20_000_000_000);
    rec.log("bars", &a::Clear::recursive())?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE + 25_000_000_000);
    rec.log(
        "bars/dense",
        &a::BarChart::new(tensor((0..1025).map(|i| i as f64 - 500.).collect())),
    )?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE + 30_000_000_000);
    rec.log(
        "bars/dense",
        &a::BarChart::update_fields().with_abscissa(tensor(vec![])),
    )?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE + 40_000_000_000);
    rec.log(
        "bars/dense",
        &a::BarChart::clear_fields().with_values(tensor(vec![7., -2., 9.])),
    )?;
    rec.flush_blocking()?;
    let messages = memory.take();
    let file = root.join("source.rrd");
    fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let mut profile: ReplayProfile =
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))?;
    profile.extensions.retain(|f| {
        !["component_mappings", "table_panels", "state_timelines"].contains(&f.as_str())
    });
    fs::write(root.join("profile.json"), serde_json::to_vec(&profile)?)?;
    let options = || PreparationOptions {
        cache: root.join("cache"),
        memory_bytes: 512 * 1024 * 1024,
        chunk_bytes: 64 * 1024 * 1024,
        allow_eager: false,
    };
    let mut source = PreparationSource::open(&file, None, profile, options()).await?;
    ensure!(
        source.bar_sources()?.len() == 2,
        "Missing original bar sources"
    );
    let store = source.recording()["store_id"]
        .as_str()
        .context("Original source identity")?
        .to_owned();
    let hub = rerun_xr_ingest::open_rrd(&file)?;
    let mut cases = vec![];
    for delta in [0, 10, 20, 25, 30, 40] {
        let cursor = BASE + delta * 1_000_000_000;
        let frame = source.frame("recording", cursor).await?;
        for entity in frame.scene["entities"]
            .as_array()
            .context("Source scene")?
            .iter()
            .filter(|e| e["kind"] == "bars")
        {
            let seed = &entity["params"]["categorical"];
            let paths = seed["charts"]
                .as_array()
                .unwrap()
                .iter()
                .map(|c| {
                    Ok((
                        c["entity_idx"].as_u64().context("Bar identity")? as u32,
                        c["entity_path"].as_str().context("Bar path")?.to_owned(),
                    ))
                })
                .collect::<Result<Vec<_>>>()?;
            for x in [
                None,
                Some([-1., 12.]),
                Some([1024., 2049.]),
                Some([-100., 5000.]),
            ] {
                let mut expected = seed.clone();
                let pixels = seed["charts"]
                    .as_array()
                    .unwrap()
                    .first()
                    .and_then(|c| c["reduced"]["pixel_budget"].as_u64())
                    .unwrap_or(1024) as usize;
                expected["charts"] = serde_json::to_value(hub.bar_charts_at(
                    &store,
                    "recording",
                    cursor,
                    &paths,
                    x,
                    pixels,
                )?)?;
                expected["x_range"] = json!(x);
                expected["y_range"] = Value::Null;
                expected["legend"] = json!(false);
                cases.push(json!({"cursor":cursor.to_string(),"view_id":entity["view_id"],"owner":entity["entity_idx"],"seed":seed,"controls":{"x_range":x,"legend":false,"fit":true},"expected":expected}));
            }
        }
    }
    source.close().await?;
    ensure!(!cases.is_empty(), "No real bar cases");
    fs::write(
        root.join("bar-reference.json"),
        serde_json::to_vec_pretty(&json!({"cases":cases}))?,
    )?;
    let output = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("export")
        .arg("--file")
        .arg(&file)
        .arg("--profile")
        .arg(root.join("profile.json"))
        .arg("--output")
        .arg(root.join("package"))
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
        "Bar export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let manifest: Value = serde_json::from_slice(&fs::read(root.join("package/manifest.json"))?)?;
    ensure!(
        manifest["required_features"]
            .as_array()
            .unwrap()
            .iter()
            .any(|f| f == "bar_rows_v1"),
        "Bar source vectors were not exported"
    );
    for variant in ["path", "stream"] {
        let invalid = root.join(format!("invalid-bar-{variant}"));
        fs::create_dir(&invalid)?;
        let mut changed_manifest = manifest.clone();
        for entry in manifest["files"].as_array().unwrap() {
            let name = entry["path"].as_str().unwrap();
            let target = invalid.join(name);
            fs::create_dir_all(target.parent().unwrap())?;
            fs::copy(root.join("package").join(name), target)?;
        }
        let path = "queries/bars.json";
        let mut catalogue: Value = serde_json::from_slice(&fs::read(invalid.join(path))?)?;
        if variant == "path" {
            catalogue["sources"][0]["entity_path"] = json!("/changed-source");
        } else {
            catalogue["streams"].as_array_mut().unwrap().remove(0);
        }
        let bytes = serde_json::to_vec(&catalogue)?;
        fs::write(invalid.join(path), &bytes)?;
        let entry = changed_manifest["files"]
            .as_array_mut()
            .unwrap()
            .iter_mut()
            .find(|f| f["path"] == path)
            .unwrap();
        entry["length"] = json!(bytes.len());
        entry["sha256"] = json!(rerun_xr_package::sha256(&bytes));
        fs::write(
            invalid.join("manifest.json"),
            serde_json::to_vec(&changed_manifest)?,
        )?;
        let rejected = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
            .args(["verify", "--package"])
            .arg(&invalid)
            .arg("--deep")
            .output()?;
        ensure!(
            !rejected.status.success(),
            "Checksum-valid bar catalogue corruption was accepted: {variant}"
        );
        fs::remove_dir_all(invalid)?;
    }
    fs::write(
        root.join("bar-validation.json"),
        serde_json::to_vec_pretty(
            &json!({"source_identity_poison_rejected":true,"missing_stream_rejected":true}),
        )?,
    )?;
    Ok(())
}
