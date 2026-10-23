use anyhow::Result;
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter,
    timeline::{TimelineWriter, read_directory, reconstruct},
};
use serde_json::{Value, json};
use std::collections::BTreeSet;

#[test]
fn checkpoint_limits_sparse_gaps_and_reverse_seeks() -> Result<()> {
    let temporary = tempfile::tempdir()?;
    let root = temporary.path().join("recording");
    let mut writer = PackageWriter::create(&root)?;
    let mut timeline = TimelineWriter::new(
        &mut writer,
        0,
        "log_time".into(),
        [i64::MIN, i64::MIN + 10_000],
    )?;
    for i in 0..600 {
        timeline.append(json!({"timeline":"log_time", "t":i64::MIN+i*10,"entities":[{"view_id":1,"entity_idx":2,"kind":"points","params":{"value":i}}]}), json!({"views":[]}), json!({}))?;
        timeline.source_step(i64::MIN + i * 10)?;
    }
    let directory_id = timeline.finish()?;
    let report_id = writer.write("metadata/report.json", b"{}")?;
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let mut manifest: Manifest = serde_json::from_str(fixture["manifest_json"].as_str().unwrap())?;
    manifest.report_file = report_id;
    let identity = writer.finish(manifest)?;
    let reader = PackageReader::open(
        &root,
        Some(&identity),
        &BTreeSet::from(["scene_v1".to_owned()]),
    )?;
    reader.verify_files()?;
    let directory = read_directory(&reader, directory_id)?;
    assert!(
        directory
            .checkpoints
            .iter()
            .map(|page| page.count)
            .sum::<u32>()
            >= 3
    );
    for i in [599, 0, 257, 256, 258, 1, 598, 257, 0, 599] {
        let state = reconstruct(&reader, &directory, i64::MIN + i * 10 + 3)?;
        assert_eq!(
            state.scene["entities"][0]["params"]["value"].as_i64(),
            Some(i)
        );
        assert_eq!(state.t, i64::MIN + i * 10);
    }
    let state = reconstruct(&reader, &directory, i64::MIN + 10_000)?;
    assert_eq!(state.scene["entities"][0]["params"]["value"], 599);
    assert!(reconstruct(&reader, &directory, i64::MIN + 10_001).is_err());
    Ok(())
}
