//! Lossless desktop re-encoding of existing v1 packages for bounded headset seeks.
use crate::{
    PackageReader, PackageWriter,
    index::{self, Kind},
    timeline::{self, TimelineCursor, TimelineWriter},
};
use anyhow::{Context, Result, ensure};
use std::{collections::BTreeSet, path::Path};

pub fn recheckpoint(source: &Path, destination: &Path) -> Result<String> {
    ensure!(!destination.exists(), "Destination already exists");
    let staging = destination.with_extension(format!("recheckpoint-{}", std::process::id()));
    ensure!(!staging.exists(), "Re-encoding staging already exists");
    match recheckpoint_inner(source, &staging) {
        Ok(identity) => {
            std::fs::rename(&staging, destination)?;
            Ok(identity)
        }
        Err(error) => {
            let _ = std::fs::remove_dir_all(&staging);
            Err(error)
        }
    }
}

fn recheckpoint_inner(source: &Path, destination: &Path) -> Result<String> {
    let metadata: crate::Manifest =
        crate::json::parse(&std::fs::read(source.join("manifest.json"))?)?;
    let supported = metadata.required_features.iter().cloned().collect();
    let reader = PackageReader::open(source, None, &supported)?;
    reader.verify_files()?;
    let mut writer = PackageWriter::create(destination)?;
    // Preserve resource IDs: blob indexes and optional original-row files refer to them.
    for file in &reader.manifest.files {
        if file.path.starts_with("timelines/") {
            continue;
        }
        let target = destination.join(&file.path);
        std::fs::create_dir_all(target.parent().context("Missing parent")?)?;
        std::fs::copy(source.join(&file.path), target)?;
        writer.files.push(file.clone());
    }
    for (number, name) in reader.manifest.timelines.iter().enumerate() {
        let path = format!("timelines/{number:04}/directory.json");
        let file = reader
            .manifest
            .files
            .iter()
            .find(|f| f.path == path)
            .context("Missing timeline directory")?;
        let directory = timeline::read_directory(&reader, file.id)?;
        let mut times = BTreeSet::new();
        for (pages, kind) in [
            (&directory.checkpoints, Kind::Checkpoints),
            (&directory.transitions, Kind::Transitions),
        ] {
            for page in pages {
                for record in timeline::page_records(&reader, page, kind)? {
                    times.insert(record.time);
                    ensure!(
                        times.len() <= 1_000_000,
                        "Re-encoding exceeds desktop state admission"
                    );
                }
            }
        }
        let mut cursor = TimelineCursor::new(&reader, &directory)?;
        let mut output = TimelineWriter::new(
            &mut writer,
            number.try_into()?,
            name.clone(),
            directory.validate()?,
        )?;
        for time in times {
            let state = cursor.at(time)?;
            output.append(
                state.scene.clone(),
                state.blueprint.clone(),
                state.provenance.clone(),
            )?;
        }
        for page in &directory.steps {
            let bytes = reader.read(
                page.file_id,
                0,
                reader.file(page.file_id)?.length.try_into()?,
            )?;
            for record in index::decode(&bytes, Kind::Steps)?.chunks_exact(8) {
                output.source_step(i64::from_le_bytes(record.try_into()?))?;
            }
        }
        output.finish()?;
    }
    let identity = writer.finish(reader.manifest.clone())?;
    let result = PackageReader::open(destination, Some(&identity), &supported)?;
    result.verify_files()?;
    // Compare every original boundary and adjacent timestamp against the original reader.
    for number in 0..reader.manifest.timelines.len() {
        let path = format!("timelines/{number:04}/directory.json");
        let dir = |r: &PackageReader| -> Result<_> {
            timeline::read_directory(
                r,
                r.manifest
                    .files
                    .iter()
                    .find(|f| f.path == path)
                    .context("Missing directory")?
                    .id,
            )
        };
        let before = dir(&reader)?;
        let after = dir(&result)?;
        let mut times = BTreeSet::new();
        for (pages, kind) in [
            (&before.checkpoints, Kind::Checkpoints),
            (&before.transitions, Kind::Transitions),
        ] {
            for page in pages {
                for record in timeline::page_records(&reader, page, kind)? {
                    times.insert(record.time);
                }
            }
        }
        let end = before.validate()?[1];
        let mut a = TimelineCursor::new(&reader, &before)?;
        let mut b = TimelineCursor::new(&result, &after)?;
        for time in times
            .into_iter()
            .flat_map(|t| [t, t.saturating_add(1).min(end)])
        {
            let x = a.at(time)?;
            let y = b.at(time)?;
            ensure!(
                x.t == y.t
                    && x.scene == y.scene
                    && x.blueprint == y.blueprint
                    && x.provenance == y.provenance,
                "Re-encoded state differs at {time}"
            );
        }
        ensure!(
            before.steps.len() == after.steps.len(),
            "Original sensor-step page count differs"
        );
        for (x, y) in before.steps.iter().zip(&after.steps) {
            let read = |r: &PackageReader, id| r.read(id, 0, r.file(id)?.length.try_into()?);
            ensure!(
                x.first == y.first
                    && x.last == y.last
                    && x.count == y.count
                    && read(&reader, x.file_id)? == read(&result, y.file_id)?,
                "Original sensor-step index differs"
            );
        }
    }
    Ok(identity)
}
