use anyhow::{Context, Result};
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter,
    components::{ComponentWriter, Directory, Encoding, RowKey, RowRecord},
    index::{self, Kind},
    json,
};
use serde_json::Value;

fn hex(text: &str) -> Vec<u8> {
    text.as_bytes()
        .chunks_exact(2)
        .map(|b| u8::from_str_radix(std::str::from_utf8(b).unwrap(), 16).unwrap())
        .collect()
}
#[test]
fn independent_original_row_ids_and_float_bits() -> Result<()> {
    let fixture: Value = serde_json::from_str(include_str!(
        "../../../../tests/fixtures/component-rows.json"
    ))?;
    for row in fixture["rows"].as_array().unwrap() {
        let bytes = hex(row["record_hex"].as_str().unwrap());
        let record = RowRecord::read(&bytes)?;
        let key: rerun_xr_package::components::Key = serde_json::from_value(row["key"].clone())?;
        assert_eq!(record.key, key.read()?);
        let mut encoded = vec![];
        record.write(&mut encoded);
        assert_eq!(bytes, encoded);
        Encoding::F64.validate(&hex(row["payload_hex"].as_str().unwrap()))?;
    }
    for stream in fixture["streams"].as_array().unwrap() {
        let encoding: Encoding = serde_json::from_value(stream["encoding"].clone())?;
        encoding.validate(&hex(stream["payload_hex"].as_str().unwrap()))?;
    }
    let payload = hex(fixture["rows"][0]["payload_hex"].as_str().unwrap());
    assert_eq!(
        u64::from_le_bytes(payload[4..12].try_into()?),
        0x8000000000000000
    );
    assert_eq!(
        u64::from_le_bytes(payload[12..20].try_into()?),
        0x7ff8000000000042
    );
    assert!(Encoding::Bool.validate(&[1, 0, 0, 0, 2]).is_err());
    assert!(
        Encoding::Utf8
            .validate(&[1, 0, 0, 0, 1, 0, 0, 0, 0xff])
            .is_err()
    );
    assert!(Encoding::Utf8.validate(&[0, 0, 0, 0, 0]).is_err());
    Ok(())
}
#[test]
fn streaming_components_bound_indexes_and_preserve_every_same_time_row() -> Result<()> {
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root required")?;
    std::fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let root = temporary.path().join("package");
    let mut package = PackageWriter::create(&root)?;
    let mut writer = ComponentWriter::new(
        &mut package,
        0,
        "frame".into(),
        42,
        "Scalars:scalars".into(),
        Encoding::F64,
    )?;
    let mut payload = 1u32.to_le_bytes().to_vec();
    payload.extend(1.25f64.to_le_bytes());
    for row_id in 0..30000 {
        writer.append(RowKey { time: -5, row_id }, &payload)?;
    }
    let directory = writer.finish()?;
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let mut manifest: Manifest = serde_json::from_str(fixture["manifest_json"].as_str().unwrap())?;
    manifest.report_file = directory;
    manifest.required_features = vec!["component_rows_v1".into()];
    let identity = package.finish(manifest)?;
    let package = PackageReader::open(
        &root,
        Some(&identity),
        &["component_rows_v1".into()].into_iter().collect(),
    )?;
    package.verify_files()?;
    let file = package.file(directory)?;
    let dir: Directory = json::parse(&package.read(file.id, 0, file.length as usize)?)?;
    dir.validate()?;
    assert_eq!(dir.row_count, 30000);
    assert_eq!(dir.pages.len(), 2);
    let mut expected = 0u128;
    for page in &dir.pages {
        let file = package.file(page.file_id)?;
        let bytes = package.read(file.id, 0, file.length as usize)?;
        for raw in index::decode(&bytes, Kind::ComponentRows)?.chunks_exact(40) {
            let record = RowRecord::read(raw)?;
            assert_eq!(
                record.key,
                RowKey {
                    time: -5,
                    row_id: expected
                }
            );
            assert_eq!(
                package.read(record.file_id, record.offset, record.length as usize)?,
                payload
            );
            expected += 1;
        }
    }
    assert_eq!(expected, 30000);
    let bad_root = temporary.path().join("bad");
    let mut bad = PackageWriter::create(&bad_root)?;
    let mut writer = ComponentWriter::new(
        &mut bad,
        0,
        "frame".into(),
        42,
        "Scalars:scalars".into(),
        Encoding::F64,
    )?;
    writer.append(RowKey { time: 0, row_id: 1 }, &payload)?;
    assert!(
        writer
            .append(RowKey { time: 0, row_id: 1 }, &payload)
            .is_err()
    );
    assert!(writer.finish().is_err());
    Ok(())
}
