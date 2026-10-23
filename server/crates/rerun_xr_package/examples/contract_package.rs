//! Synthetic cross-language verification package; not a recording exporter.
use anyhow::{Context, Result};
use rerun_xr_package::{
    Manifest, PackageWriter, blobs::BlobWriter, sha256, timeline::TimelineWriter,
};
use serde_json::{Value, json};

fn main() -> Result<()> {
    let root = std::env::args_os()
        .nth(1)
        .context("Pass a new output directory")?;
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let points: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/points.json"))?;
    let hex = points["frame_hex"].as_str().unwrap();
    let mut frame = hex
        .as_bytes()
        .chunks_exact(2)
        .map(|b| u8::from_str_radix(std::str::from_utf8(b).unwrap(), 16).unwrap())
        .collect::<Vec<_>>();
    let id = rerun_xr_protocol::blob_id(*b"PNTS", &frame[24..]);
    frame[8..16].copy_from_slice(&id.to_le_bytes());
    let mut writer = PackageWriter::create(std::path::Path::new(&root))?;
    let mut assets = BlobWriter::new(&mut writer);
    assert!(assets.append_sorted(&frame)?);
    frame[16..20].copy_from_slice(&999_u32.to_le_bytes());
    assert!(!assets.append_sorted(&frame)?);
    assets.finish()?;
    let mut timeline = TimelineWriter::new(
        &mut writer,
        0,
        "log_time".into(),
        [i64::MIN, i64::MIN + 10_000],
    )?;
    for i in 0..600 {
        timeline.append(
            json!({"timeline":"log_time","t":i64::MIN+i*10,"entities":[
                {"view_id":1,"entity_idx":2,"kind":"points","blob_ids":[id],"params":{"value":i}},
                {"view_id":2,"entity_idx":3,"kind":"points","blob_ids":[id],"params":{"value":i}}
            ]}),
            json!({"views":[]}),
            json!({"synthetic":true}),
        )?;
        timeline.source_step(i64::MIN + i * 10)?;
    }
    timeline.finish()?;
    let report = writer.write(
        "metadata/report.json",
        b"{\"hardware_verified\":false,\"synthetic\":true}",
    )?;
    let mut manifest: Manifest = serde_json::from_str(fixture["manifest_json"].as_str().unwrap())?;
    manifest.report_file = report;
    manifest.source_sha256 = sha256(&frame);
    manifest.source_bytes = frame.len() as u64;
    let identity = writer.finish(manifest)?;
    println!("{identity}");
    Ok(())
}
