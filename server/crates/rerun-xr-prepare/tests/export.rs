use anyhow::{Context, Result, ensure};
use rerun_xr_package::{Manifest, PackageReader, json, timeline};
use rerun_xr_replay::provenance::{SceneAnchor, materialize_scene};
use serde_json::{Value, json};
use std::{fs, process::Command};

#[test]
fn actual_rrd_export_is_deterministic_verified_and_published_only_when_finished() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("Explicit external test root")?;
    fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let root = temporary.path();
    let source = root.join("source.rrd");
    {
        let recording = re_sdk::RecordingStreamBuilder::new("export-contract").save(&source)?;
        for t in [0, 10] {
            recording.set_time_sequence("frame", t);
            recording.log(
                "points",
                &re_sdk_types::archetypes::Points3D::new([[t as f32, 0., 0.]]),
            )?;
        }
        for t in [0, 10] {
            recording.set_time_sequence("frame", t);
            recording.log(
                "signal",
                &re_sdk_types::archetypes::Scalars::new([t as f64]),
            )?;
        }
        recording.flush_blocking()?;
    }
    let original = fs::read(&source)?;
    let profile = root.join("profile.json");
    fs::write(
        &profile,
        serde_json::to_vec(
            &json!({"schema":1,"name":"export-test","rates":{},"min_rates":1,"budgets":{"max_points":1000},"max_minor":1,"extensions":["entity_attachments","multi_view","recorded_blueprint","retained_placements","instance_poses","typed_depth","rich_series"],"selected_views":null,"resource_limits":{}}),
        )?,
    )?;
    let binary = env!("CARGO_BIN_EXE_rerun-xr-prepare");
    let run_export =
        |output: &std::path::Path, diagnostics: bool| -> Result<std::process::Output> {
            let mut command = Command::new(binary);
            command
                .arg("export")
                .arg("--file")
                .arg(&source)
                .arg("--profile")
                .arg(&profile)
                .arg("--output")
                .arg(output)
                .arg("--cache")
                .arg(root.join("cache"))
                .arg("--scratch")
                .arg(root.join("scratch"))
                .arg("--timeline")
                .arg("frame")
                .arg("--memory-mib")
                .arg("512");
            if diagnostics {
                command.arg("--allow-diagnostics");
                command.arg("--verify-reference");
            }
            Ok(command.output()?)
        };
    let rejected = root.join("strict");
    assert!(!run_export(&rejected, false)?.status.success());
    assert!(!rejected.exists());
    let first = root.join("first");
    let second = root.join("second");
    for output in [&first, &second] {
        let result = run_export(output, true)?;
        ensure!(
            result.status.success(),
            "Export failed: {}",
            String::from_utf8_lossy(&result.stderr)
        );
    }
    assert_eq!(
        fs::read(first.join("manifest.json"))?,
        fs::read(second.join("manifest.json"))?
    );
    assert_eq!(fs::read(&source)?, original);
    let manifest: Manifest = json::parse(&fs::read(first.join("manifest.json"))?)?;
    assert!(!manifest.complete);
    assert!(
        manifest
            .required_features
            .iter()
            .any(|feature| feature == "component_rows_v1")
    );
    assert!(
        manifest
            .files
            .iter()
            .any(|file| file.path == "queries/plots.json")
    );
    for file in &manifest.files {
        assert_eq!(
            fs::read(first.join(&file.path))?,
            fs::read(second.join(&file.path))?
        );
    }
    assert!(!run_export(&first, true)?.status.success());
    assert!(
        Command::new(binary)
            .arg("verify")
            .arg("--package")
            .arg(&first)
            .arg("--deep")
            .status()?
            .success()
    );
    let inspect = Command::new(binary)
        .arg("inspect")
        .arg("--package")
        .arg(&first)
        .output()?;
    assert!(inspect.status.success());
    let inspection: Value = serde_json::from_slice(&inspect.stdout)?;
    assert_eq!(
        inspection["manifest"]["source_sha256"],
        rerun_xr_package::sha256(&original)
    );
    let reader = PackageReader::open(
        &first,
        None,
        &manifest.required_features.iter().cloned().collect(),
    )?;
    let directory = manifest
        .files
        .iter()
        .find(|f| f.path == "timelines/0000/directory.json")
        .unwrap();
    let directory = timeline::read_directory(&reader, directory.id)?;
    let initial = timeline::reconstruct(&reader, &directory, 0)?;
    let interior = timeline::reconstruct(&reader, &directory, 4)?;
    let anchors: Vec<SceneAnchor> =
        serde_json::from_value(interior.provenance["query_anchors"].clone())?;
    let scene = materialize_scene(&interior.scene, &anchors, 4)?;
    assert_eq!(scene["entities"][0]["params"]["sample_time"], 4);
    assert_eq!(
        scene["entities"][0]["blob_ids"],
        initial.scene["entities"][0]["blob_ids"]
    );
    let last = timeline::reconstruct(&reader, &directory, 10)?;
    assert_ne!(
        last.scene["entities"][0]["blob_ids"],
        initial.scene["entities"][0]["blob_ids"]
    );
    assert_eq!(fs::read_dir(root.join("scratch"))?.count(), 0);
    let mut invalid_profile: Value = serde_json::from_slice(&fs::read(&profile)?)?;
    invalid_profile["budgets"]["max_point"] = json!(12);
    fs::write(&profile, serde_json::to_vec(&invalid_profile)?)?;
    let invalid_output = root.join("invalid-profile");
    let result = run_export(&invalid_output, true)?;
    assert!(!result.status.success());
    assert!(
        String::from_utf8_lossy(&result.stderr).contains("Unknown or network-only frozen budget")
    );
    assert!(!invalid_output.exists());
    // Integrity hashes alone cannot establish the semantics of a source-step index.
    let step = manifest
        .files
        .iter()
        .find(|f| f.path.contains("steps") && f.path.ends_with(".idx"));
    if let Some(step) = step {
        let path = first.join(&step.path);
        let mut bytes = fs::read(&path)?;
        assert!(bytes.len() >= 48);
        let duplicate = bytes[32..40].to_vec();
        bytes[40..48].copy_from_slice(&duplicate);
        fs::write(path, &bytes)?;
        let mut changed = manifest.clone();
        changed
            .files
            .iter_mut()
            .find(|f| f.id == step.id)
            .unwrap()
            .sha256 = rerun_xr_package::sha256(&bytes);
        fs::write(first.join("manifest.json"), serde_json::to_vec(&changed)?)?;
        let result = Command::new(binary)
            .args(["verify", "--package"])
            .arg(&first)
            .arg("--deep")
            .output()?;
        assert!(!result.status.success());
        assert!(
            String::from_utf8_lossy(&result.stderr)
                .contains("Unordered or out-of-range source step")
        );
    } else {
        anyhow::bail!("Export fixture did not emit a source-step index");
    }
    Ok(())
}
