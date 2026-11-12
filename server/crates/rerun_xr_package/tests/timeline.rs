use anyhow::Result;
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter,
    timeline::{TimelineCursor, TimelineWriter, read_directory, reconstruct},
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
            >= 300
    );
    let mut boundaries = std::collections::BTreeMap::new();
    for (pages, kind, checkpoint) in [
        (
            &directory.checkpoints,
            rerun_xr_package::index::Kind::Checkpoints,
            true,
        ),
        (
            &directory.transitions,
            rerun_xr_package::index::Kind::Transitions,
            false,
        ),
    ] {
        for page in pages {
            let bytes = reader.read(
                page.file_id,
                0,
                reader.file(page.file_id)?.length.try_into()?,
            )?;
            for record in rerun_xr_package::index::decode(&bytes, kind)?.chunks_exact(32) {
                let time = rerun_xr_package::index::StateRecord::read(record)?.time;
                assert!(boundaries.insert(time, checkpoint).is_none());
            }
        }
    }
    let mut chain = 0;
    for checkpoint in boundaries.values() {
        chain = if *checkpoint { 0 } else { chain + 1 };
        assert!(
            chain <= 1,
            "Headset random access must apply at most one delta"
        );
    }
    for i in [599, 0, 257, 256, 258, 1, 598, 257, 0, 599] {
        let state = reconstruct(&reader, &directory, i64::MIN + i * 10 + 3)?;
        assert_eq!(
            state.scene["entities"][0]["params"]["value"].as_i64(),
            Some(i)
        );
        assert_eq!(state.t, i64::MIN + i * 10);
    }
    let mut cursor = TimelineCursor::new(&reader, &directory)?;
    for i in 0..600 {
        for offset in [0, 1, 3, 9] {
            let target = i64::MIN + i * 10 + offset;
            assert_eq!(
                serde_json::to_value(cursor.at(target)?)?,
                serde_json::to_value(reconstruct(&reader, &directory, target)?)?
            );
        }
    }
    let transitions = directory
        .transitions
        .iter()
        .map(|page| u64::from(page.count))
        .sum::<u64>();
    assert_eq!(
        cursor.applied_transitions(),
        transitions,
        "ordered duplicate/interior probes must apply each delta only once"
    );
    for i in [599, 0, 257, 256, 258, 1, 598, 257, 0, 599] {
        let target = i64::MIN + i * 10 + 3;
        assert_eq!(
            serde_json::to_value(cursor.at(target)?)?,
            serde_json::to_value(reconstruct(&reader, &directory, target)?)?
        );
    }
    assert!(cursor.at(i64::MIN + 10_001).is_err());
    // Preserve the current deep-verifier's exact checkpoint-then-transition visit
    // order while ensuring it also applies each transition only once.
    let mut deep = TimelineCursor::new(&reader, &directory)?;
    for (pages, kind) in [
        (
            &directory.checkpoints,
            rerun_xr_package::index::Kind::Checkpoints,
        ),
        (
            &directory.transitions,
            rerun_xr_package::index::Kind::Transitions,
        ),
    ] {
        for page in pages {
            let file = reader.file(page.file_id)?;
            let bytes = reader.read(file.id, 0, file.length as usize)?;
            for raw in rerun_xr_package::index::decode(&bytes, kind)?.chunks_exact(32) {
                let record = rerun_xr_package::index::StateRecord::read(raw)?;
                let state = deep.at(record.time)?;
                assert_eq!(state.t, record.time);
                assert_eq!(
                    state.next_ordinal,
                    if kind == rerun_xr_package::index::Kind::Checkpoints {
                        record.ordinal
                    } else {
                        record.ordinal + 1
                    }
                );
            }
        }
    }
    assert_eq!(deep.applied_transitions(), transitions);
    let state = reconstruct(&reader, &directory, i64::MIN + 10_000)?;
    assert_eq!(state.scene["entities"][0]["params"]["value"], 599);
    assert!(reconstruct(&reader, &directory, i64::MIN + 10_001).is_err());
    let dense = temporary.path().join("dense");
    let dense_identity = rerun_xr_package::recheckpoint::recheckpoint(&root, &dense)?;
    let copy = PackageReader::open(
        &dense,
        Some(&dense_identity),
        &BTreeSet::from(["scene_v1".to_owned()]),
    )?;
    copy.verify_files()?;
    assert_eq!(reader.manifest.source_sha256, copy.manifest.source_sha256);
    assert_eq!(
        reader.read(reader.manifest.report_file, 0, 2)?,
        copy.read(copy.manifest.report_file, 0, 2)?
    );
    Ok(())
}

#[test]
fn incremental_cursor_rejects_malformed_indexes_payloads_and_chain_limits() -> Result<()> {
    use rerun_xr_package::{
        index::{self, Kind, StateRecord},
        json_bytes,
        state::{Checkpoint, Delta},
    };
    for case in [
        "ordinal",
        "timeline",
        "payload_time",
        "checkpoint",
        "overlap",
        "order",
        "count",
        "range",
        "chain_count",
        "chain_bytes",
    ] {
        let temporary = tempfile::tempdir_in(std::env::var("RERUN_XR_PACKAGE_TEST_ROOT")?)?;
        let root = temporary.path().join("package");
        let mut writer = PackageWriter::create(&root)?;
        let checkpoint = Checkpoint {
            timeline_id: "clock".into(),
            t: 0,
            next_ordinal: if case == "checkpoint" { 1 } else { 0 },
            scene: json!({"timeline":"clock","t":0,"entities":[]}),
            blueprint: json!({}),
            provenance: json!({}),
        };
        let bytes = json_bytes(&checkpoint)?;
        let cp_id = writer.write("state/checkpoint.json", &bytes)?;
        let mut cp = Vec::new();
        StateRecord {
            time: 0,
            ordinal: 0,
            file_id: cp_id,
            length: bytes.len() as u32,
            offset: 0,
        }
        .write(&mut cp);
        let cp_index = writer.write(
            "state/checkpoints.idx",
            &index::encode(Kind::Checkpoints, &cp)?,
        )?;
        let count = if case == "chain_count" {
            257
        } else if case == "chain_bytes" {
            3
        } else {
            2
        };
        let mut tx = Vec::new();
        for i in 1..=count {
            let delta = Delta {
                timeline_id: if case == "timeline" { "wrong" } else { "clock" }.into(),
                t: if case == "payload_time" { i + 1 } else { i },
                ordinal: if case == "ordinal" {
                    i as u64
                } else {
                    (i - 1) as u64
                },
                replace_entities: vec![],
                remove_keys: vec![],
                pinholes: None,
                blueprint: None,
                decimated: None,
                provenance_updates: if case == "chain_bytes" {
                    json!({"pad":"x".repeat(1_500_000)})
                } else {
                    json!({})
                },
            };
            let bytes = json_bytes(&delta)?;
            let id = writer.write(&format!("state/delta-{i}.json"), &bytes)?;
            StateRecord {
                time: if case == "overlap" {
                    i - 1
                } else if case == "order" {
                    count - i + 1
                } else {
                    i
                },
                ordinal: (i - 1) as u64,
                file_id: id,
                length: bytes.len() as u32,
                offset: 0,
            }
            .write(&mut tx);
        }
        let tx_index = writer.write(
            "state/transitions.idx",
            &index::encode(Kind::Transitions, &tx)?,
        )?;
        let report = writer.write("metadata/report.json", b"{}")?;
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/package-v1.json"))?;
        let mut manifest: Manifest =
            serde_json::from_str(fixture["manifest_json"].as_str().unwrap())?;
        manifest.timelines = vec!["clock".into()];
        manifest.default_timeline = "clock".into();
        manifest.report_file = report;
        let identity = writer.finish(manifest)?;
        let reader =
            PackageReader::open(&root, Some(&identity), &BTreeSet::from(["scene_v1".into()]))?;
        reader.verify_files()?;
        let directory = rerun_xr_package::timeline::TimelineDirectory {
            timeline_id: "clock".into(),
            range: ["0".into(), count.to_string()],
            checkpoints: vec![rerun_xr_package::timeline::Page {
                file_id: cp_index,
                first: "0".into(),
                last: "0".into(),
                count: 1,
            }],
            transitions: vec![rerun_xr_package::timeline::Page {
                file_id: tx_index,
                first: if case == "overlap" {
                    "0".into()
                } else {
                    "1".into()
                },
                last: if case == "overlap" {
                    (count - 1).to_string()
                } else {
                    count.to_string()
                },
                count: if case == "count" {
                    (count + 1) as u32
                } else {
                    count as u32
                },
            }],
            steps: vec![],
        };
        let result = (|| -> Result<()> {
            let mut cursor = TimelineCursor::new(&reader, &directory)?;
            for target in 0..=count {
                cursor.at(if case == "range" { count + 1 } else { target })?;
            }
            Ok(())
        })();
        assert!(result.is_err(), "{case} unexpectedly accepted");
    }
    Ok(())
}
