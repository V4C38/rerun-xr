//! Static documents use the explicit navigation context, never invented source timestamps.
use anyhow::{Context, Result, ensure};
use re_sdk_types::archetypes as a;
use rerun_xr_ingest::{navigation::STATIC_TIMELINE, text_panels::LogFilter};
use serde_json::{Value, json};
use std::{fs, path::PathBuf, process::Command};

#[test]
fn static_text_export_keeps_documents_and_original_untimed_rows() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let retained = std::env::var_os("RERUN_XR_STATIC_TEXT_FIXTURE_OUTPUT").map(PathBuf::from);
    let root = retained.as_deref().unwrap_or(temporary.path());
    if retained.is_some() {
        ensure!(
            root.is_absolute() && !root.exists(),
            "Fresh absolute fixture path required"
        );
        fs::create_dir_all(root)?;
    }
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("prepared_static_text").memory()?;
    rec.log_static(
        "document",
        &a::TextDocument::new("# Static 中文 😀").with_media_type("text/markdown"),
    )?;
    rec.log_static("logs", &a::TextLog::new("Original untimed source log"))?;
    rec.flush_blocking()?;
    let messages = memory.take();
    let source = root.join("source.rrd");
    fs::write(
        &source,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let profile = root.join("profile.json");
    fs::write(
        &profile,
        include_str!("../../../../profiles/pico-replay-v1.json"),
    )?;
    let package = root.join("package");
    let output = Command::new(env!("CARGO_BIN_EXE_rerun-xr-prepare"))
        .arg("export")
        .arg("--file")
        .arg(&source)
        .arg("--profile")
        .arg(&profile)
        .arg("--output")
        .arg(&package)
        .arg("--cache")
        .arg(root.join("cache"))
        .arg("--scratch")
        .arg(root.join("scratch"))
        .args([
            "--timeline",
            STATIC_TIMELINE,
            "--memory-mib",
            "512",
            "--allow-diagnostics",
            "--verify-reference",
        ])
        .output()?;
    ensure!(
        output.status.success(),
        "Static text export failed: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    let manifest: Value = serde_json::from_slice(&fs::read(package.join("manifest.json"))?)?;
    let supported = manifest["required_features"]
        .as_array()
        .unwrap()
        .iter()
        .map(|v| v.as_str().unwrap().to_owned())
        .collect();
    let reader = rerun_xr_package::PackageReader::open(&package, None, &supported)?;
    let directory = reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == "timelines/0000/directory.json")
        .context("Timeline directory")?;
    let directory: rerun_xr_package::timeline::TimelineDirectory =
        reader.read_json(directory.id, 0, directory.length as usize)?;
    let state = rerun_xr_package::timeline::reconstruct(&reader, &directory, 0)?;
    let document = state.scene["entities"]
        .as_array()
        .context("Static scene entities")?
        .iter()
        .find(|e| e["kind"] == "text_document")
        .context("Static document was reduced to a diagnostic")?;
    ensure!(
        document["params"]["document"]["text"] == "# Static 中文 😀",
        "Static document changed"
    );
    ensure!(
        document["params"]["document"]["sample_time"].is_null(),
        "Static document invented a sample timestamp"
    );
    let catalogue: Value = serde_json::from_slice(&fs::read(package.join("queries/texts.json"))?)?;
    let docs: Vec<_> = catalogue["sources"]
        .as_array()
        .unwrap()
        .iter()
        .filter(|s| s["kind"] == "documents")
        .map(|s| {
            (
                s["entity_idx"].as_u64().unwrap() as u32,
                s["entity_path"].as_str().unwrap().to_owned(),
            )
        })
        .collect();
    let logs: Vec<_> = catalogue["sources"]
        .as_array()
        .unwrap()
        .iter()
        .filter(|s| s["kind"] == "logs")
        .map(|s| {
            (
                s["entity_idx"].as_u64().unwrap() as u32,
                s["entity_path"].as_str().unwrap().to_owned(),
            )
        })
        .collect();
    let hub = rerun_xr_ingest::open_rrd(&source)?;
    let store = &reader.manifest.store_id;
    let expected = hub.text_documents_at(store, STATIC_TIMELINE, 0, &docs)?;
    let page = hub.text_log_page(
        store,
        STATIC_TIMELINE,
        &logs,
        [0, 0],
        0,
        None,
        None,
        &LogFilter::default(),
        128,
    )?;
    fs::write(
        root.join("static-reference.json"),
        serde_json::to_vec_pretty(
            &json!({"timeline":STATIC_TIMELINE,"documents":docs.iter().map(|(id,_)|id).collect::<Vec<_>>(),"logs":logs.iter().map(|(id,_)|id).collect::<Vec<_>>(),"expected_documents":expected,"expected_logs":page}),
        )?,
    )?;
    Ok(())
}
