//! Lossless desktop re-encoding of existing v1 packages for bounded headset seeks.
use crate::{
    PackageReader, PackageWriter,
    index::{self, Kind},
    timeline::{self, TimelineCursor, TimelineWriter},
};
use anyhow::{Context, Result, ensure};
use std::{collections::BTreeSet, path::Path};

pub fn recheckpoint(source: &Path, destination: &Path) -> Result<String> {
    recheckpoint_with_verification(source, destination, true)
}

/// Deferred mode emits the same immutable package bytes without claiming state equivalence.
/// Call `verify_recheckpoint` later to qualify those exact bytes independently.
pub fn recheckpoint_with_verification(
    source: &Path,
    destination: &Path,
    verify_source: bool,
) -> Result<String> {
    recheckpoint_with_options(source, destination, verify_source, 0)
}

/// Optional physical-copy reserve; ordinary library callers retain a zero reserve.
pub fn recheckpoint_with_options(
    source: &Path,
    destination: &Path,
    verify_source: bool,
    copy_reserve_bytes: u64,
) -> Result<String> {
    ensure!(!destination.exists(), "Destination already exists");
    let staging = destination.with_extension(format!("recheckpoint-{}", std::process::id()));
    ensure!(!staging.exists(), "Re-encoding staging already exists");
    match recheckpoint_inner(source, &staging, verify_source, copy_reserve_bytes) {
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

/// APFS clones keep immutable resources in distinct inodes without a second physical copy.
/// Other filesystems may copy only when the caller's reserve survives the whole file.
fn copy_resource(source: &Path, target: &Path, reserve: u64) -> Result<()> {
    ensure!(
        !target.exists(),
        "Recheckpoint resource destination already exists"
    );
    #[cfg(target_os = "macos")]
    {
        let cloned = std::process::Command::new("/bin/cp")
            .arg("-c")
            .arg(source)
            .arg(target)
            .output();
        if cloned.is_ok_and(|output| output.status.success()) {
            return Ok(());
        }
        // A failed clone may leave only this new staging file partially created.
        if std::fs::symlink_metadata(target).is_ok() {
            std::fs::remove_file(target)?;
        }
    }
    if reserve > 0 {
        let required = std::fs::metadata(source)?
            .len()
            .checked_add(reserve)
            .context("Copy budget overflow")?;
        let free = filesystem_free_bytes(
            target
                .parent()
                .context("Resource destination needs parent")?,
        )?;
        ensure!(
            free >= required,
            "Recheckpoint physical copy would violate reserve: free={free}, required={required}; enable APFS cloning or free obsolete build outputs"
        );
    }
    std::fs::copy(source, target)?;
    Ok(())
}

fn filesystem_free_bytes(path: &Path) -> Result<u64> {
    let output = std::process::Command::new("/bin/df")
        .arg("-Pk")
        .arg(path)
        .env("LC_ALL", "C")
        .output()
        .context("Cannot inspect destination filesystem copy budget")?;
    ensure!(
        output.status.success(),
        "Cannot inspect destination filesystem copy budget"
    );
    let text = std::str::from_utf8(&output.stdout)?;
    let fields = text
        .lines()
        .last()
        .context("Missing filesystem space row")?
        .split_whitespace()
        .collect::<Vec<_>>();
    // Locate Capacity after three numeric columns, allowing spaces in mount names.
    for (index, field) in fields.iter().enumerate().skip(4) {
        if field
            .strip_suffix('%')
            .is_some_and(|value| value.parse::<u64>().is_ok())
            && fields[index - 3..index]
                .iter()
                .all(|value| value.parse::<u64>().is_ok())
        {
            return fields[index - 1]
                .parse::<u64>()?
                .checked_mul(1024)
                .context("Filesystem space overflow");
        }
    }
    anyhow::bail!("Invalid filesystem space row")
}

fn recheckpoint_inner(
    source: &Path,
    destination: &Path,
    verify_source: bool,
    copy_reserve_bytes: u64,
) -> Result<String> {
    let reader = open_reader(source)?;
    let supported = reader.manifest.required_features.iter().cloned().collect();
    reader.verify_files()?;
    let mut writer = PackageWriter::create(destination)?;
    // Preserve resource IDs: blob indexes and optional original-row files refer to them.
    for file in &reader.manifest.files {
        if file.path.starts_with("timelines/") {
            continue;
        }
        let target = destination.join(&file.path);
        std::fs::create_dir_all(target.parent().context("Missing parent")?)?;
        copy_resource(&source.join(&file.path), &target, copy_reserve_bytes)?;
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
    if verify_source {
        verify_readers(&reader, &result)?;
    }
    Ok(identity)
}

fn open_reader(path: &Path) -> Result<PackageReader> {
    let manifest = crate::resolve_file(path, "manifest.json")?;
    ensure!(
        std::fs::metadata(&manifest)?.len() <= crate::MAX_JSON as u64,
        "Manifest exceeds bound"
    );
    let metadata: crate::Manifest = crate::json::parse(&std::fs::read(manifest)?)?;
    let supported = metadata.required_features.iter().cloned().collect();
    PackageReader::open(path, None, &supported)
}

/// Independently compare complete immutable packages; never rewrite either input.
/// Returns the number of checked source/output boundary timestamps.
pub fn verify_recheckpoint(source: &Path, destination: &Path) -> Result<u64> {
    let before = open_reader(source)?;
    let after = open_reader(destination)?;
    before.verify_files()?;
    after.verify_files()?;
    verify_readers(&before, &after)
}

fn verify_readers(reader: &PackageReader, result: &PackageReader) -> Result<u64> {
    let mut original_metadata = serde_json::to_value(&reader.manifest)?;
    let mut bounded_metadata = serde_json::to_value(&result.manifest)?;
    original_metadata
        .as_object_mut()
        .context("Missing original manifest object")?
        .remove("files");
    bounded_metadata
        .as_object_mut()
        .context("Missing bounded manifest object")?
        .remove("files");
    ensure!(
        original_metadata == bounded_metadata,
        "Recheckpoint changed source/profile/manifest metadata"
    );
    let unchanged = |package: &PackageReader| {
        package
            .manifest
            .files
            .iter()
            .filter(|file| !file.path.starts_with("timelines/"))
            .map(|file| {
                (
                    file.id,
                    (file.path.clone(), file.length, file.sha256.clone()),
                )
            })
            .collect::<std::collections::BTreeMap<_, _>>()
    };
    ensure!(
        unchanged(reader) == unchanged(result),
        "Recheckpoint changed a non-timeline resource"
    );
    let mut checked = 0;
    // Check both readers' boundaries and adjacent timestamps, including unexpected output states.
    for number in 0..reader.manifest.timelines.len() {
        let path = format!("timelines/{number:04}/directory.json");
        let dir = |r: &PackageReader| -> Result<_> {
            timeline::read_directory(
                r,
                r.manifest
                    .files
                    .iter()
                    .find(|file| file.path == path)
                    .context("Missing directory")?
                    .id,
            )
        };
        let before = dir(reader)?;
        let after = dir(result)?;
        let range = before.validate()?;
        ensure!(
            range == after.validate()? && before.timeline_id == after.timeline_id,
            "Recheckpoint timeline identity/range differs"
        );
        let mut times = BTreeSet::from(range);
        for (package, directory) in [(reader, &before), (result, &after)] {
            for (pages, kind) in [
                (&directory.checkpoints, Kind::Checkpoints),
                (&directory.transitions, Kind::Transitions),
            ] {
                for page in pages {
                    for record in timeline::page_records(package, page, kind)? {
                        times.insert(record.time);
                        ensure!(
                            times.len() <= 1_000_000,
                            "Recheckpoint verification exceeds desktop state admission"
                        );
                    }
                }
            }
        }
        let mut a = TimelineCursor::new(reader, &before)?;
        let mut b = TimelineCursor::new(result, &after)?;
        for time in times
            .into_iter()
            .flat_map(|time| [time.checked_sub(1), Some(time), time.checked_add(1)])
            .flatten()
            .filter(|time| *time >= range[0] && *time <= range[1])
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
            checked += 1;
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
                    && read(reader, x.file_id)? == read(result, y.file_id)?,
                "Original sensor-step index differs"
            );
        }
    }
    Ok(checked)
}
