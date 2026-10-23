use anyhow::Result;
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter,
    blobs::{BlobDirectory, BlobWriter, lookup, read_blob},
};
use serde_json::Value;
use std::collections::BTreeSet;

#[test]
fn canonical_pack_shares_owners_and_detects_minor_conflicts() -> Result<()> {
    let temporary = tempfile::tempdir()?;
    let root = temporary.path().join("package");
    let mut writer = PackageWriter::create(&root)?;
    let mut blobs = BlobWriter::new(&mut writer);
    let payload = [7; 200];
    let id = rerun_xr_protocol::blob_id(*b"TEST", &payload);
    let mut header = rerun_xr_protocol::Header {
        fourcc: *b"TEST",
        minor: 0,
        flags: 0,
        blob_id: id,
        entity_idx: 7,
        payload_len: payload.len() as u32,
    };
    assert!(blobs.append_sorted(&header.encode(&payload)?)?);
    header.entity_idx = 99;
    assert!(!blobs.append_sorted(&header.encode(&payload)?)?);
    header.minor = 1;
    assert!(blobs.append_sorted(&header.encode(&payload)?).is_err());
    let directory_id = blobs.finish()?;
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
    let directory: BlobDirectory =
        reader.read_json(directory_id, 0, reader.file(directory_id)?.length as usize)?;
    let record = lookup(&reader, &directory, id)?;
    let frame = read_blob(&reader, &record)?;
    assert_eq!(rerun_xr_protocol::Header::decode(&frame)?.entity_idx, 0);
    assert_eq!(&frame[24..], &payload);
    assert!(lookup(&reader, &directory, id ^ 1).is_err());
    Ok(())
}
