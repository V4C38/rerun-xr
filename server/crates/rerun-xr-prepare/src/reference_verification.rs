//! Original-source checks are reusable after export without changing immutable package bytes.
use super::{
    RecheckpointVerification, ReferenceVerification, Times, file_by_path, open_package, verify,
    verify_target,
};
use anyhow::{Context, Result, ensure};
use rerun_xr_package::{PackageReader, json_bytes, timeline};
use rerun_xr_replay::{
    preparation::ReplayProfile,
    schedule::{self, Sampling},
};
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::{Value, json};
use std::{
    collections::BTreeSet,
    fs,
    io::{BufWriter, Write},
    path::Path,
    time::Instant,
};

pub(crate) fn sampling_policies(scene: &Value, temporal: bool) -> Result<Vec<Sampling>> {
    let caps = scene["class_rates"]
        .as_object()
        .context("Missing fixed caps")?
        .values()
        .map(|value| {
            Ok(u32::try_from(
                value.as_u64().context("Invalid sampling cap")?,
            )?)
        })
        .collect::<Result<BTreeSet<_>>>()?;
    Ok(caps
        .into_iter()
        .map(|cap| {
            if temporal {
                Sampling::Temporal(cap)
            } else {
                Sampling::Sequence(u64::from(30_u32.div_ceil(cap.max(1)).max(1)))
            }
        })
        .collect())
}

/// Both export-time and detached checks use this exact boundary/random probe policy.
pub(crate) struct ReferenceChecks {
    random: u64,
    random_probes: u32,
    pub(crate) targets: u64,
    started: Instant,
}
impl ReferenceChecks {
    pub(crate) fn new(random_probes: u32, seed: u64) -> Result<Self> {
        ensure!(
            random_probes <= 4096,
            "Random reference probes exceed bound"
        );
        Ok(Self {
            random: seed,
            random_probes,
            targets: 0,
            started: Instant::now(),
        })
    }
    pub(crate) async fn timeline(
        &mut self,
        source: &mut PreparationSource,
        package: &PackageReader,
        directory: &timeline::TimelineDirectory,
        boundaries: impl Iterator<Item = Result<i64>>,
    ) -> Result<u64> {
        let bounds = directory.validate()?;
        let mut cursor = timeline::TimelineCursor::new(package, directory)?;
        let mut candidates = 0;
        for boundary in boundaries {
            let boundary = boundary?;
            ensure!(
                (bounds[0]..=bounds[1]).contains(&boundary),
                "Reference candidate outside playback bounds"
            );
            candidates += 1;
            for target in [
                boundary.checked_sub(1),
                Some(boundary),
                boundary.checked_add(1),
            ]
            .into_iter()
            .flatten()
            .filter(|time| *time >= bounds[0] && *time <= bounds[1])
            {
                verify_target(source, &mut cursor, directory, target).await?;
                self.targets += 1;
                if self.targets.is_multiple_of(256) {
                    eprintln!(
                        "Verified {} original-source targets; elapsed={:.1}s",
                        self.targets,
                        self.started.elapsed().as_secs_f64()
                    );
                }
            }
        }
        for _ in 0..self.random_probes {
            self.random = self
                .random
                .wrapping_mul(6364136223846793005)
                .wrapping_add(1442695040888963407);
            let span = (i128::from(bounds[1]) - i128::from(bounds[0])) as u128 + 1;
            let offset = (u128::from(self.random) * span) >> 64;
            let target = i64::try_from(i128::from(bounds[0]) + i128::try_from(offset)?)?;
            verify_target(source, &mut cursor, directory, target).await?;
            self.targets += 1;
        }
        Ok(candidates)
    }
}

fn external_directory(path: &Path, packages: &[&Path]) -> Result<()> {
    ensure!(
        path.is_absolute() && path.is_dir(),
        "Explicit existing external directory required: {}",
        path.display()
    );
    let resolved = path.canonicalize()?;
    for package in packages {
        ensure!(
            !resolved.starts_with(package.canonicalize()?),
            "Verification output/cache must be outside immutable packages"
        );
    }
    Ok(())
}
fn receipt_path(path: &Path, packages: &[&Path]) -> Result<()> {
    ensure!(
        path.is_absolute() && !path.exists() && path.file_name().is_some(),
        "Explicit new external receipt path required"
    );
    external_directory(path.parent().context("Receipt needs parent")?, packages)
}
fn tool_sha256() -> Result<String> {
    let executable = std::env::current_exe()?;
    ensure!(
        fs::metadata(&executable)?.len() <= 512 * 1024 * 1024,
        "Verification executable exceeds hash admission"
    );
    Ok(rerun_xr_package::sha256(&fs::read(executable)?))
}
fn publish_receipt(path: &Path, receipt: &Value) -> Result<()> {
    let mut temporary =
        tempfile::NamedTempFile::new_in(path.parent().context("Receipt needs parent")?)?;
    temporary.write_all(&json_bytes(receipt)?)?;
    temporary.as_file().sync_all()?;
    temporary.persist_noclobber(path)?;
    println!("{}", serde_json::to_string_pretty(receipt)?);
    Ok(())
}

pub(crate) async fn verify_reference(args: ReferenceVerification) -> Result<()> {
    let started = Instant::now();
    ensure!(
        args.file.is_absolute() && args.package.is_absolute(),
        "Explicit absolute source/package paths required"
    );
    ensure!(
        (512..=16384).contains(&args.memory_mib)
            && (1..=512).contains(&args.chunk_mib)
            && args.chunk_mib <= args.memory_mib,
        "Invalid reference verification memory/chunk allowance"
    );
    let mut checks = ReferenceChecks::new(args.random_probes, args.verification_seed)?;
    let package = open_package(&args.package)?;
    receipt_path(&args.receipt, &[&args.package])?;
    external_directory(&args.cache, &[&args.package])?;
    external_directory(&args.scratch, &[&args.package])?;
    let tool = tool_sha256()?;
    let frozen_profile: ReplayProfile = serde_json::from_value(package.manifest.profile.clone())?;
    frozen_profile.validate()?;
    let profile = if let Some(path) = &args.profile {
        ensure!(
            fs::metadata(path)?.len() <= rerun_xr_package::MAX_JSON as u64,
            "Profile exceeds bound"
        );
        rerun_xr_package::json::parse(&fs::read(path)?)?
    } else {
        frozen_profile
    };
    let profile_sha256 = rerun_xr_package::sha256(&json_bytes(&package.manifest.profile)?);
    verify(&package, true)?;
    let source_metadata = fs::metadata(&args.file)?;
    ensure!(
        source_metadata.len() == package.manifest.source_bytes,
        "Reference source length differs from playback manifest"
    );
    let mut source = PreparationSource::open(
        &args.file,
        Some(&package.manifest.store_id),
        profile,
        PreparationOptions {
            cache: args.cache,
            memory_bytes: args.memory_mib * 1024 * 1024,
            chunk_bytes: args.chunk_mib * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let result: Result<Vec<Value>> = async {
        ensure!(source.source_sha256().as_deref() == Some(package.manifest.source_sha256.as_str()), "Reference source hash differs from playback manifest");
        ensure!(serde_json::to_value(source.resolved_profile())? == package.manifest.profile, "Resolved reference profile differs from playback manifest");
        let recording = source.recording().clone();
        ensure!(recording["store_id"].as_str() == Some(package.manifest.store_id.as_str()) && recording["application_id"].as_str() == Some(package.manifest.application_id.as_str()), "Reference source store/application differs");
        let definitions = recording["timelines"].as_array().context("Missing original source timelines")?;
        let mut timelines = Vec::new();
        for (number, name) in package.manifest.timelines.iter().enumerate() {
            let definition = definitions.iter().find(|value| value["name"].as_str() == Some(name)).context("Playback timeline missing from original source")?;
            let original = [definition["range"][0].as_i64().context("Missing original timeline start")?, definition["range"][1].as_i64().context("Missing original timeline end")?];
            let directory = timeline::read_directory(&package, file_by_path(&package, &format!("timelines/{number:04}/directory.json"))?)?;
            ensure!(directory.timeline_id == *name, "Playback timeline identity differs");
            let bounds = directory.validate()?;
            ensure!(bounds[0] >= original[0] && bounds[1] <= original[1], "Playback interval outside original timeline");
            let times = tempfile::NamedTempFile::new_in(&args.scratch)?;
            let mut output = BufWriter::new(times.as_file());
            source.visit_source_times(name, |time| { output.write_all(&time.to_le_bytes())?; Ok(()) })?;
            output.flush()?;
            drop(output);
            let first = source.frame(name, bounds[0]).await?;
            let policies = sampling_policies(&first.scene, definition["time_type"] == "temporal")?;
            drop(first);
            let before = checks.targets;
            let candidates = schedule::candidates(bounds, policies, || Times::open(times.path()))?;
            let count = checks.timeline(&mut source, &package, &directory, candidates).await?;
            timelines.push(json!({"timeline":name,"range":bounds.map(|value|value.to_string()),"source_candidates":count,"checked_source_targets":checks.targets-before}));
        }
        Ok(timelines)
    }.await;
    let closed = source.close().await;
    let timelines = result?;
    closed?;
    // Check again after extraction; an external writer must not invalidate the receipt's package identity.
    package.verify_files()?;
    let final_source_metadata = fs::metadata(&args.file)?;
    ensure!(
        final_source_metadata.len() == source_metadata.len()
            && final_source_metadata.modified()? == source_metadata.modified()?,
        "Original source changed during verification"
    );
    ensure!(
        open_package(&args.package)?.identity == package.identity,
        "Playback manifest changed during verification"
    );
    let generation_report: Value = package.read_json(
        package.manifest.report_file,
        0,
        package
            .file(package.manifest.report_file)?
            .length
            .try_into()?,
    )?;
    publish_receipt(
        &args.receipt,
        &json!({
            "schema":1,"result":"passed","kind":"rerun-xr-source-reference/1",
            "source_sha256":package.manifest.source_sha256,"native_manifest_sha256":package.identity,
            "store_id":package.manifest.store_id,"profile_sha256":profile_sha256,"native_tool_sha256":tool,
            "checked_source_targets":checks.targets,"timelines":timelines,
            "reference_policy":{"candidate_boundaries":"t-1,t,t+1","random_probes_per_timeline":args.random_probes,"seed":args.verification_seed},
            "generation_reference_verified":generation_report["reference_verified"],"package_mutated":false,
            "seconds":started.elapsed().as_secs_f64()
        }),
    )
}

pub(crate) fn verify_recheckpoint(args: RecheckpointVerification) -> Result<()> {
    receipt_path(&args.receipt, &[&args.source, &args.package])?;
    let tool = tool_sha256()?;
    let source = open_package(&args.source)?;
    let package = open_package(&args.package)?;
    let checked = rerun_xr_package::recheckpoint::verify_recheckpoint(&args.source, &args.package)?;
    ensure!(
        open_package(&args.source)?.identity == source.identity
            && open_package(&args.package)?.identity == package.identity,
        "Recheckpoint manifest changed during verification"
    );
    publish_receipt(
        &args.receipt,
        &json!({
            "schema":1,"result":"passed","kind":"rerun-xr-recheckpoint-equivalence/1",
            "source_sha256":source.manifest.source_sha256,"native_manifest_sha256":source.identity,
            "replay_manifest_sha256":package.identity,"store_id":source.manifest.store_id,
            "profile_sha256":rerun_xr_package::sha256(&json_bytes(&source.manifest.profile)?),
            "recheckpoint_tool_sha256":tool,"checked_boundaries":checked,"package_mutated":false
        }),
    )
}
