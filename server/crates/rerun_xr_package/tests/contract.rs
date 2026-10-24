use anyhow::Result;
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter, canonical_blob,
    index::{self, Kind, StateRecord},
    json_bytes, sha256,
    state::{Checkpoint, Delta},
};
use serde_json::Value;
use std::{collections::BTreeSet, fs};

#[test]
fn sha256_dispatch_retains_standard_digest_vectors() {
    for (input, expected) in [
        (
            b"".as_slice(),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        ),
        (
            b"abc".as_slice(),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
        ),
        (
            b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq".as_slice(),
            "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1",
        ),
    ] {
        assert_eq!(sha256(input), expected);
    }
    assert_eq!(
        sha256(&vec![b'a'; 1_000_000]),
        "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0"
    );
}

#[test]
fn original_rate_metadata_survives_json_without_a_one_ulp_change() -> Result<()> {
    let rate = 0.9873003555268579_f64; // Original Go2 transform source-rate diagnostic.
    let original = serde_json::json!({"rate":rate,"cursor":i64::MAX});
    let parsed: Value = rerun_xr_package::json::parse(&json_bytes(&original)?)?;
    assert_eq!(parsed["rate"].as_f64().unwrap().to_bits(), rate.to_bits());
    assert_eq!(parsed["cursor"].as_i64(), Some(i64::MAX));
    Ok(())
}

fn unhex(value: &str) -> Vec<u8> {
    value
        .as_bytes()
        .chunks_exact(2)
        .map(|b| u8::from_str_radix(std::str::from_utf8(b).unwrap(), 16).unwrap())
        .collect()
}

#[test]
fn independent_contract_and_immutable_installation() -> Result<()> {
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let manifest_bytes = fixture["manifest_json"].as_str().unwrap().as_bytes();
    assert_eq!(
        sha256(manifest_bytes),
        fixture["manifest_sha256"].as_str().unwrap()
    );
    let manifest: Manifest = serde_json::from_slice(manifest_bytes)?;
    let supported = BTreeSet::from(["scene_v1".to_owned()]);
    manifest.validate(&supported)?;
    assert!(manifest.validate(&BTreeSet::new()).is_err());
    assert_eq!(json_bytes(&manifest)?, manifest_bytes);

    let mut state: Checkpoint = serde_json::from_str(fixture["checkpoint_json"].as_str().unwrap())?;
    let delta: Delta = serde_json::from_str(fixture["delta_json"].as_str().unwrap())?;
    state.validate()?;
    state.apply(&delta)?;
    assert_eq!(state.t, i64::MIN + 1);
    assert!(state.scene["entities"][0].get("attachments").is_none());
    let bytes = unhex(fixture["checkpoint_index_hex"].as_str().unwrap());
    let record = StateRecord::read(index::decode(&bytes, Kind::Checkpoints)?)?;
    assert_eq!(record.time, i64::MIN);

    let temporary = tempfile::tempdir()?;
    let root = temporary.path().join("package");
    let mut writer = PackageWriter::create(&root)?;
    for file in fixture["files"].as_array().unwrap() {
        writer.write(
            file["path"].as_str().unwrap(),
            &unhex(file["hex"].as_str().unwrap()),
        )?;
    }
    let identity = writer.finish(manifest)?;
    assert_eq!(identity, fixture["manifest_sha256"].as_str().unwrap());
    let reader = PackageReader::open(&root, Some(&identity), &supported)?;
    reader.verify_files()?;
    assert!(reader.read(0, u64::MAX, 2).is_err());
    assert!(reader.read(999, 0, 1).is_err());
    let checkpoint: Checkpoint =
        reader.read_json(record.file_id, record.offset, record.length as usize)?;
    assert_eq!(checkpoint.t, i64::MIN);
    let directory = rerun_xr_package::timeline::read_directory(
        &reader,
        fixture["timeline_directory_file"].as_u64().unwrap() as u32,
    )?;
    let later = rerun_xr_package::timeline::reconstruct(&reader, &directory, i64::MIN + 10)?;
    assert_eq!(later.t, i64::MIN + 1);
    assert!(later.scene["entities"][0].get("attachments").is_none());
    let file = &reader.manifest.files[0];
    let mut corrupt = fs::read(root.join(&file.path))?;
    corrupt[0] ^= 1;
    fs::write(root.join(&file.path), corrupt)?;
    assert!(reader.verify_files().is_err());
    assert!(PackageWriter::create(&root).is_err());
    Ok(())
}

#[test]
fn canonical_identity_ignores_only_header_owner() -> Result<()> {
    let payload = b"independent content";
    let header = rerun_xr_protocol::Header {
        fourcc: *b"TEST",
        minor: 1,
        flags: 0,
        blob_id: rerun_xr_protocol::blob_id(*b"TEST", payload),
        entity_idx: 7,
        payload_len: payload.len() as u32,
    };
    let mut first = header.encode(payload)?;
    let canonical = canonical_blob(&first)?;
    first[16..20].copy_from_slice(&999_u32.to_le_bytes());
    assert_eq!(canonical_blob(&first)?, canonical);
    assert_eq!(&canonical[16..20], &[0; 4]);
    first[24] ^= 1;
    assert!(canonical_blob(&first).is_err());
    Ok(())
}

#[test]
fn paths_and_symlinks_cannot_escape_package() -> Result<()> {
    assert!(rerun_xr_package::json::parse::<Value>(br#"{"x":1,"x":2}"#).is_err());
    assert!(rerun_xr_package::json::parse::<Value>(b"{}{}").is_err());
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let mut delta: Value = serde_json::from_str(fixture["delta_json"].as_str().unwrap())?;
    delta["pinholes"] = Value::Null;
    assert!(rerun_xr_package::json::parse::<Delta>(&serde_json::to_vec(&delta)?).is_err());
    for path in [
        "/tmp/x", "../x", "a/../x", "a//x", "C:/x", "a\\x", "./x", "a/", "",
    ] {
        assert!(rerun_xr_package::validate_path(path).is_err(), "{path}");
    }
    #[cfg(unix)]
    {
        let temporary = tempfile::tempdir()?;
        fs::write(temporary.path().join("target"), b"x")?;
        std::os::unix::fs::symlink(
            temporary.path().join("target"),
            temporary.path().join("link"),
        )?;
        assert!(rerun_xr_package::resolve_file(temporary.path(), "link").is_err());
    }
    Ok(())
}

#[test]
fn large_volume_files_require_explicit_feature_and_pack_path() -> Result<()> {
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
    let mut manifest: Manifest = serde_json::from_str(fixture["manifest_json"].as_str().unwrap())?;
    manifest.files[0].path = "blobs/data-0000.pack".into();
    manifest.files[0].length = (rerun_xr_package::MAX_FRAME + 1) as u64;
    let old_supported = BTreeSet::from(["scene_v1".to_owned()]);
    assert!(manifest.validate(&old_supported).is_err());
    manifest.payload_minor = 1;
    manifest.required_features.extend([
        "volumes".into(),
        "volume_f16".into(),
        "large_volume_f16".into(),
    ]);
    let supported = manifest.required_features.iter().cloned().collect();
    manifest.validate(&supported)?;
    assert!(manifest.validate(&old_supported).is_err());
    manifest.files[0].path = "metadata/not-volume.bin".into();
    assert!(manifest.validate(&supported).is_err());
    manifest.files[0].path = "blobs/data-0000.pack".into();
    manifest.files[0].length = rerun_xr_package::MAX_LARGE_VOLUME_FRAME as u64 + 1;
    assert!(manifest.validate(&supported).is_err());
    Ok(())
}
