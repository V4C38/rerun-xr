//! Desktop preparation only. This binary never starts the host or creates a socket.
mod bar_export;
mod plot_export;
mod pose_export;
mod reference_verification;
mod semantic_job;
mod table_export;
mod text_export;
use anyhow::{Context, Result, ensure};
use clap::{Parser, Subcommand};
use rerun_xr_package::{
    Manifest, PackageReader, PackageWriter, blobs,
    index::{self, BlobRecord, Kind, StateRecord},
    json, json_bytes,
    spool::BlobSpool,
    timeline::{self, TimelineWriter},
};
use rerun_xr_replay::{
    preparation::ReplayProfile,
    provenance::{self, SceneAnchor},
    schedule,
};
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::{Value, json};
use std::{
    collections::BTreeSet,
    fs::{self, File},
    io::{BufReader, BufWriter, Read, Write},
    path::{Path, PathBuf},
    time::Instant,
};

#[derive(Parser)]
#[command(about = "Prepare and inspect immutable offline XR recordings")]
struct Args {
    #[command(subcommand)]
    command: Command,
}
#[derive(Subcommand)]
enum Command {
    Export(Box<Export>),
    /// Verify an existing immutable package against its original source, writing external evidence.
    VerifyReference(Box<ReferenceVerification>),
    /// Verify a recheckpointed package against its immutable native input.
    VerifyRecheckpoint(RecheckpointVerification),
    /// Losslessly bound reconstruction work in an existing prepared recording.
    Recheckpoint {
        #[arg(long)]
        package: PathBuf,
        #[arg(long)]
        output: PathBuf,
        /// Generate identical bounded bytes; defer full state equivalence to verify-recheckpoint.
        #[arg(long)]
        defer_verification: bool,
        /// Free MiB to preserve if APFS cloning needs a physical-copy fallback.
        #[arg(long, default_value_t = 0)]
        copy_reserve_mib: u64,
    },
    PoseTrajectory(Box<PoseExport>),
    Inspect {
        #[arg(long)]
        package: PathBuf,
    },
    Verify {
        #[arg(long)]
        package: PathBuf,
        #[arg(long)]
        deep: bool,
    },
}
#[derive(clap::Args)]
struct ReferenceVerification {
    #[arg(long)]
    file: PathBuf,
    #[arg(long)]
    package: PathBuf,
    /// Optional original profile; its resolved effective value must match the frozen manifest.
    #[arg(long)]
    profile: Option<PathBuf>,
    #[arg(long)]
    cache: PathBuf,
    #[arg(long)]
    scratch: PathBuf,
    #[arg(long)]
    receipt: PathBuf,
    #[arg(long, default_value_t = 2048)]
    memory_mib: u64,
    #[arg(long, default_value_t = 64)]
    chunk_mib: u64,
    #[arg(long, default_value_t = 32)]
    random_probes: u32,
    #[arg(long, default_value_t = 17)]
    verification_seed: u64,
}
#[derive(clap::Args)]
struct RecheckpointVerification {
    #[arg(long)]
    source: PathBuf,
    #[arg(long)]
    package: PathBuf,
    #[arg(long)]
    receipt: PathBuf,
}
#[derive(clap::Args)]
struct PoseExport {
    #[arg(long)]
    file: PathBuf,
    #[arg(long)]
    package: PathBuf,
    #[arg(long)]
    output: PathBuf,
    #[arg(long)]
    cache: PathBuf,
    #[arg(long)]
    entity: String,
    #[arg(long)]
    timeline: String,
    #[arg(long)]
    maximum_gap_ticks: i64,
    #[arg(long, default_value_t = 512)]
    memory_mib: u64,
    #[arg(long, default_value_t = 64)]
    chunk_mib: u64,
}
#[derive(clap::Args)]
struct Export {
    #[arg(long)]
    file: PathBuf,
    #[arg(long)]
    profile: PathBuf,
    #[arg(long)]
    output: PathBuf,
    #[arg(long)]
    cache: PathBuf,
    #[arg(long)]
    scratch: PathBuf,
    #[arg(long)]
    store: Option<String>,
    #[arg(long, required = true)]
    timeline: Vec<String>,
    /// Original cursor bounds for an explicitly selected small vertical slice.
    #[arg(long, allow_hyphen_values = true)]
    start: Option<i64>,
    #[arg(long, allow_hyphen_values = true)]
    end: Option<i64>,
    #[arg(long, default_value_t = 2048)]
    memory_mib: u64,
    /// Maximum decoded source chunk, charged to the same shared source memory budget.
    #[arg(long, default_value_t = 64)]
    chunk_mib: u64,
    #[arg(long)]
    allow_eager: bool,
    /// Current exporter lacks normalized interactive/media providers; output is marked incomplete.
    #[arg(long)]
    allow_diagnostics: bool,
    /// Compare the package with original extraction at candidate boundaries and random interiors.
    #[arg(long)]
    verify_reference: bool,
    #[arg(long, default_value_t = 32)]
    random_probes: u32,
    #[arg(long, default_value_t = 17)]
    verification_seed: u64,
}

struct Times(BufReader<File>);
impl Times {
    fn open(path: &Path) -> Result<Self> {
        Ok(Self(BufReader::new(File::open(path)?)))
    }
}
impl Iterator for Times {
    type Item = Result<i64>;
    fn next(&mut self) -> Option<Self::Item> {
        let mut bytes = [0; 8];
        match self.0.read(&mut bytes[..1]) {
            Ok(0) => None,
            Ok(_) => Some(
                self.0
                    .read_exact(&mut bytes[1..])
                    .map(|_| i64::from_le_bytes(bytes))
                    .map_err(Into::into),
            ),
            Err(error) => Some(Err(error.into())),
        }
    }
}

fn open_package(root: &Path) -> Result<PackageReader> {
    // Inspection/structural verification can describe future requirements without activating them.
    // Actual replay consumers must pass their own supported-feature inventory to PackageReader.
    let path = rerun_xr_package::resolve_file(root, "manifest.json")?;
    ensure!(
        fs::metadata(&path)?.len() <= rerun_xr_package::MAX_JSON as u64,
        "Manifest exceeds bound"
    );
    let manifest: Manifest = json::parse(&fs::read(path)?)?;
    let supported = manifest.required_features.iter().cloned().collect();
    PackageReader::open(root, None, &supported)
}

fn file_by_path(reader: &PackageReader, path: &str) -> Result<u32> {
    Ok(reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == path)
        .context("Missing package metadata file")?
        .id)
}
fn directory(reader: &PackageReader, id: u32) -> Result<Value> {
    let file = reader.file(id)?;
    ensure!(
        file.length <= rerun_xr_package::MAX_JSON as u64,
        "Directory exceeds bound"
    );
    reader.read_json(id, 0, file.length as usize)
}

/// All file hashes, every indexed blob and every retained state transaction, bounded page by page.
fn verify(reader: &PackageReader, deep: bool) -> Result<()> {
    reader.verify_files()?;
    if !deep {
        return Ok(());
    }
    plot_export::verify(reader)?;
    table_export::verify(reader)?;
    let blob_directory: blobs::BlobDirectory = serde_json::from_value(directory(
        reader,
        file_by_path(reader, "blobs/directory.json")?,
    )?)?;
    for page in &blob_directory.pages {
        let file = reader.file(page.file_id)?;
        ensure!(
            file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
            "Blob index exceeds bound"
        );
        let bytes = reader.read(file.id, 0, file.length as usize)?;
        for raw in index::decode(&bytes, Kind::Blobs)?.chunks_exact(64) {
            let record = BlobRecord::read(raw)?;
            let found = blobs::lookup(reader, &blob_directory, record.id)?;
            ensure!(
                found.sha256 == record.sha256
                    && found.offset == record.offset
                    && found.file_id == record.file_id,
                "Blob index disagreement"
            );
            blobs::read_blob(reader, &record)?;
        }
    }
    for (number, name) in reader.manifest.timelines.iter().enumerate() {
        let dir = timeline::read_directory(
            reader,
            file_by_path(reader, &format!("timelines/{number:04}/directory.json"))?,
        )?;
        ensure!(&dir.timeline_id == name, "Timeline identity mismatch");
        let range = dir.validate()?;
        let mut previous_step = None;
        for page in &dir.steps {
            let file = reader.file(page.file_id)?;
            ensure!(
                file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
                "Source-step index exceeds bound"
            );
            let bytes = reader.read(file.id, 0, file.length as usize)?;
            let records = index::decode(&bytes, Kind::Steps)?;
            ensure!(
                records.len() / 8 == page.count as usize,
                "Source-step count mismatch"
            );
            let mut first = None;
            for raw in records.chunks_exact(8) {
                let time = i64::from_le_bytes(raw.try_into()?);
                ensure!(
                    time >= range[0]
                        && time <= range[1]
                        && previous_step.is_none_or(|previous| previous < time),
                    "Unordered or out-of-range source step"
                );
                first.get_or_insert(time);
                previous_step = Some(time);
            }
            ensure!(
                first == Some(page.first.parse()?) && previous_step == Some(page.last.parse()?),
                "Source-step page bounds mismatch"
            );
        }
        let mut cursor = timeline::TimelineCursor::new(reader, &dir)?;
        for (pages, kind) in [
            (&dir.checkpoints, Kind::Checkpoints),
            (&dir.transitions, Kind::Transitions),
        ] {
            for page in pages {
                let file = reader.file(page.file_id)?;
                ensure!(
                    file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
                    "State index exceeds bound"
                );
                let bytes = reader.read(file.id, 0, file.length as usize)?;
                for raw in index::decode(&bytes, kind)?.chunks_exact(32) {
                    let record = StateRecord::read(raw)?;
                    let state = cursor.at(record.time)?;
                    let anchors: Vec<SceneAnchor> = serde_json::from_value(
                        state
                            .provenance
                            .get("query_anchors")
                            .cloned()
                            .unwrap_or(json!([])),
                    )?;
                    let scene = provenance::materialize_scene(&state.scene, &anchors, record.time)?;
                    for id in scene_references(&scene)? {
                        blobs::lookup(reader, &blob_directory, id)?;
                    }
                }
            }
        }
    }
    Ok(())
}
fn scene_references(scene: &Value) -> Result<BTreeSet<u64>> {
    let mut ids = BTreeSet::new();
    for entity in scene["entities"].as_array().context("Missing entities")? {
        for part in
            std::iter::once(entity).chain(entity["attachments"].as_array().into_iter().flatten())
        {
            for field in ["blob_ids", "resource_blob_ids"] {
                for id in part[field].as_array().into_iter().flatten() {
                    ids.insert(id.as_u64().context("Invalid resource ID")?);
                }
            }
        }
    }
    Ok(ids)
}

fn difference(reference: &Value, actual: &Value, path: &str) -> Option<String> {
    if reference == actual {
        return None;
    }
    match (reference, actual) {
        (Value::Object(left), Value::Object(right)) => {
            for key in left.keys().chain(right.keys()).collect::<BTreeSet<_>>() {
                if let Some(field) = difference(
                    left.get(key).unwrap_or(&Value::Null),
                    right.get(key).unwrap_or(&Value::Null),
                    &format!("{path}/{key}"),
                ) {
                    return Some(field);
                }
            }
        }
        (Value::Array(left), Value::Array(right)) if left.len() == right.len() => {
            for (i, (left, right)) in left.iter().zip(right).enumerate() {
                if let Some(field) = difference(left, right, &format!("{path}/{i}")) {
                    return Some(field);
                }
            }
        }
        _ => {}
    }
    Some(format!(
        "{path}: reference={}, package={}",
        reference.to_string().chars().take(256).collect::<String>(),
        actual.to_string().chars().take(256).collect::<String>()
    ))
}

async fn verify_target(
    source: &mut PreparationSource,
    cursor: &mut timeline::TimelineCursor<'_>,
    dir: &timeline::TimelineDirectory,
    target: i64,
) -> Result<()> {
    let state = cursor.at(target)?;
    let anchors: Vec<SceneAnchor> =
        serde_json::from_value(state.provenance["query_anchors"].clone())?;
    let scene = provenance::materialize_scene(&state.scene, &anchors, target)?;
    let reference = source.frame(&dir.timeline_id, target).await?;
    if let Some(field) = difference(&reference.scene, &scene, "scene")
        .or_else(|| difference(&reference.blueprint, &state.blueprint, "blueprint"))
    {
        anyhow::bail!(
            "Source/package mismatch: timeline={}, target={target}, {field}",
            dir.timeline_id
        );
    }
    Ok(())
}

async fn export(args: Export) -> Result<()> {
    ensure!(
        args.random_probes <= 4096,
        "Random reference probes exceed bound"
    );
    ensure!(
        args.allow_diagnostics,
        "Strict export is not ready: normalized interactive and media providers remain to be implemented. --allow-diagnostics produces an explicitly incomplete development package"
    );
    ensure!(
        args.output.is_absolute() && args.cache.is_absolute() && args.scratch.is_absolute(),
        "Output, cache and scratch must be explicit absolute paths"
    );
    ensure!(!args.output.exists(), "Refusing to replace existing output");
    ensure!(
        (512..=16384).contains(&args.memory_mib),
        "Memory must be512..16384MiB"
    );
    ensure!(
        (1..=512).contains(&args.chunk_mib),
        "Chunk allowance must be1..512MiB"
    );
    ensure!(
        args.chunk_mib <= args.memory_mib,
        "Chunk allowance exceeds shared source memory"
    );
    ensure!(
        (args.start.is_none() && args.end.is_none()) || args.timeline.len() == 1,
        "Interval bounds require exactly one timeline"
    );
    ensure!(
        args.timeline.iter().collect::<BTreeSet<_>>().len() == args.timeline.len(),
        "Duplicate timeline selection"
    );
    ensure!(
        fs::metadata(&args.profile)?.len() <= rerun_xr_package::MAX_JSON as u64,
        "Profile exceeds bound"
    );
    let profile: ReplayProfile = json::parse(&fs::read(&args.profile)?)?;
    let started = Instant::now();
    let mut source = PreparationSource::open(
        &args.file,
        args.store.as_deref(),
        profile,
        PreparationOptions {
            cache: args.cache.clone(),
            memory_bytes: args.memory_mib * 1024 * 1024,
            chunk_bytes: args.chunk_mib * 1024 * 1024,
            allow_eager: args.allow_eager,
        },
    )
    .await?;
    let source_hash = source
        .source_sha256()
        .context("Indexed source hash required; eager export is not yet supported")?;
    let recording = source.recording().clone();
    let definitions = recording["timelines"]
        .as_array()
        .context("Missing source timelines")?;
    let parent = args
        .output
        .parent()
        .context("Output needs parent directory")?;
    fs::create_dir_all(parent)?;
    fs::create_dir_all(&args.scratch)?;
    // RAII staging removes partial exports. No manifest becomes visible at the destination.
    let staging = tempfile::Builder::new()
        .prefix(".replay-export-")
        .tempdir_in(parent)?;
    let root = staging.path().join("package");
    let mut writer = PackageWriter::create(&root)?;
    let mut spool = BlobSpool::create(&args.scratch)?;
    writer.write("metadata/recording.json", &json_bytes(&recording)?)?;
    let mut exports = Vec::new();
    let mut selections = Vec::new();
    let mut reference_paths = Vec::new();
    let mut maxima = 0;
    for (number, name) in args.timeline.iter().enumerate() {
        let definition = definitions
            .iter()
            .find(|d| d["name"].as_str() == Some(name))
            .context("Unknown selected timeline")?;
        let temporal = definition["time_type"] == "temporal";
        let original = [
            definition["range"][0]
                .as_i64()
                .context("Missing timeline start")?,
            definition["range"][1]
                .as_i64()
                .context("Missing timeline end")?,
        ];
        let range = [
            args.start.unwrap_or(original[0]),
            args.end.unwrap_or(original[1]),
        ];
        ensure!(
            range[0] >= original[0] && range[1] <= original[1] && range[0] <= range[1],
            "Export interval outside original timeline"
        );
        selections.push((name.clone(), range));
        let times = tempfile::NamedTempFile::new_in(&args.scratch)?;
        let mut output = BufWriter::new(times.as_file());
        source.visit_source_times(name, |t| {
            output.write_all(&t.to_le_bytes())?;
            Ok(())
        })?;
        output.flush()?;
        drop(output);
        let mut timeline = TimelineWriter::new(&mut writer, number as u32, name.clone(), range)?;
        for time in Times::open(times.path())? {
            let time = time?;
            if (range[0]..=range[1]).contains(&time) {
                timeline.source_step(time)?;
            }
        }
        let first = source.frame(name, range[0]).await?;
        let policies = reference_verification::sampling_policies(&first.scene, temporal)?;
        drop(first);
        let mut count = 0_u64;
        let mut probes = tempfile::NamedTempFile::new_in(&args.scratch)?;
        let mut probe_output = BufWriter::new(probes.as_file_mut());
        for target in schedule::candidates(range, policies, || Times::open(times.path()))? {
            let target = target?;
            if args.verify_reference {
                probe_output.write_all(&target.to_le_bytes())?;
            }
            let frame = source.frame(name, target).await?;
            maxima = maxima.max(frame.framed_bytes());
            for (_, bytes) in frame.blobs() {
                spool.append(bytes)?;
            }
            let (scene, anchors) = provenance::normalize_scene(&frame.scene, temporal)?;
            ensure!(
                provenance::materialize_scene(&scene, &anchors, target)? == frame.scene,
                "Query anchor roundtrip differs from reference"
            );
            timeline.append(
                scene,
                frame.blueprint,
                json!({"query_anchors":anchors,"auxiliary":frame.auxiliary}),
            )?;
            count += 1;
            if count.is_multiple_of(256) {
                eprintln!(
                    "Prepared {name}: {count} candidates; cursor={target}; elapsed={:.1}s",
                    started.elapsed().as_secs_f64()
                );
            }
        }
        eprintln!("Prepared {name}: {count} candidates; staging package indexes");
        timeline.finish()?;
        probe_output.flush()?;
        drop(probe_output);
        reference_paths.push(probes.into_temp_path());
        exports.push(json!({"timeline":name,"original_range":original.map(|t|t.to_string()),"range":range.map(|t|t.to_string()),"candidates":count}));
    }
    spool.finish(&mut writer)?;
    let fixed_profile = source.resolved_profile().clone();
    let mut source_peak = source.peak_source_bytes().unwrap_or(0);
    let has_plots = !source.plot_sources()?.is_empty();
    let has_text = !source.text_sources()?.is_empty();
    let has_bars = !source.bar_sources()?.is_empty();
    let has_tables = !source.table_views()?.is_empty();
    ensure!(
        !has_tables || fixed_profile.extensions.iter().any(|f| f == "table_panels"),
        "Prepared tables require table_panels in the fixed profile"
    );
    let mut table_summary = json!({"views":0,"streams":0,"rows":0});
    ensure!(
        !has_bars || fixed_profile.extensions.iter().any(|f| f == "bar_charts"),
        "Normalized bars require bar_charts in the fixed profile"
    );
    let mut bar_summary = json!({"sources":0,"streams":0,"rows":0});
    let mut text_summary = json!({"sources":0,"streams":0,"rows":0});
    ensure!(
        !has_plots
            || fixed_profile
                .extensions
                .iter()
                .any(|feature| feature == "rich_series"),
        "Normalized plot preparation requires rich_series in the fixed profile"
    );
    let query_summary = if has_plots || has_text || has_bars || has_tables {
        // Phases use one source-memory budget at a time. Never retain the scene cache during raw export.
        source.close().await?;
        let mut queries = PreparationSource::open(
            &args.file,
            recording["store_id"].as_str(),
            fixed_profile.clone(),
            PreparationOptions {
                cache: args.cache.clone(),
                memory_bytes: args.memory_mib * 1024 * 1024,
                chunk_bytes: args.chunk_mib * 1024 * 1024,
                allow_eager: false,
            },
        )
        .await?;
        ensure!(
            queries.source_sha256().as_deref() == Some(source_hash.as_str()),
            "Source changed between preparation phases"
        );
        let summary = if has_plots {
            plot_export::export(&mut queries, &mut writer, &args.scratch, &selections).await?
        } else {
            json!({"sources":0,"streams":0,"rows":0})
        };
        if has_text {
            text_summary =
                text_export::export(&mut queries, &mut writer, &args.scratch, &selections).await?;
        }
        if has_bars {
            bar_summary =
                bar_export::export(&mut queries, &mut writer, &args.scratch, &selections).await?;
        }
        if has_tables {
            table_summary =
                table_export::export(&mut queries, &mut writer, &args.scratch, &selections).await?;
        }
        source_peak = source_peak.max(queries.peak_source_bytes().unwrap_or(0));
        queries.close().await?;
        source = PreparationSource::open(
            &args.file,
            recording["store_id"].as_str(),
            fixed_profile.clone(),
            PreparationOptions {
                cache: args.cache.clone(),
                memory_bytes: args.memory_mib * 1024 * 1024,
                chunk_bytes: args.chunk_mib * 1024 * 1024,
                allow_eager: false,
            },
        )
        .await?;
        ensure!(
            source.source_sha256().as_deref() == Some(source_hash.as_str()),
            "Source changed before reference verification"
        );
        summary
    } else {
        json!({"sources":0,"streams":0,"rows":0})
    };
    let omissions = vec!["Normalized interactive queries, inspection, native media/fallback providers, packaged map coverage and device acceptance are pending".to_owned()];
    let excluded = definitions
        .iter()
        .filter_map(|d| d["name"].as_str())
        .filter(|name| !args.timeline.iter().any(|t| t == name))
        .collect::<Vec<_>>();
    let report = writer.write("metadata/report.json", &json_bytes(&json!({"complete":false,"hardware_verified":false,"reference_verified":args.verify_reference,"normalized_plots":query_summary,"normalized_text":text_summary,"normalized_bars":bar_summary,"normalized_tables":table_summary,"reference_policy":{"candidate_boundaries":"t-1,t,t+1","random_probes_per_timeline":args.random_probes,"seed":args.verification_seed},"timelines":exports,"excluded_timelines":excluded,"omissions":omissions,"peak_required_framed_bytes":maxima}))?)?;
    let profile = source.resolved_profile();
    let mut features = vec!["query_anchors_v1".to_owned()];
    features.extend(profile.extensions.clone());
    if has_bars {
        features.push("bar_rows_v1".to_owned());
    }
    if has_tables {
        features.push("table_rows_v1".to_owned());
    }
    if has_text {
        features.push("text_rows_v1".to_owned());
    }
    if has_plots || has_text || has_bars || has_tables {
        features.push("component_rows_v1".to_owned());
    }
    let manifest = Manifest {
        format: rerun_xr_package::FORMAT.into(),
        major: 1,
        minor: 0,
        exporter_revision: option_env!("RERUN_XR_GIT_REVISION")
            .unwrap_or("development")
            .into(),
        upstream_revision: "da3164fcb09437b5b32375460a8626cd3f960ddd".into(),
        source_sha256: source_hash,
        source_bytes: fs::metadata(&args.file)?.len(),
        store_id: recording["store_id"]
            .as_str()
            .context("Missing source store")?
            .into(),
        application_id: recording["application_id"]
            .as_str()
            .context("Missing application identity")?
            .into(),
        default_timeline: args.timeline[0].clone(),
        timelines: args.timeline,
        profile: serde_json::to_value(profile)?,
        required_features: features,
        payload_minor: profile.max_minor,
        extensions: profile.extensions.clone(),
        resource_maxima: json!({"required_framed_bytes":maxima}),
        provenance: json!({"source_read_only":true}),
        omissions,
        complete: false,
        report_file: report,
        files: vec![],
    };
    let identity = writer.finish(manifest)?;
    let package = open_package(&root)?;
    verify(&package, true)?;
    let mut reference_targets = 0_u64;
    if args.verify_reference {
        eprintln!("Checking original-source candidate boundaries and random interiors");
        let mut checks = reference_verification::ReferenceChecks::new(
            args.random_probes,
            args.verification_seed,
        )?;
        for (number, path) in reference_paths.iter().enumerate() {
            let dir = timeline::read_directory(
                &package,
                file_by_path(&package, &format!("timelines/{number:04}/directory.json"))?,
            )?;
            checks
                .timeline(&mut source, &package, &dir, Times::open(path)?)
                .await?;
        }
        reference_targets = checks.targets;
    }

    fs::rename(&root, &args.output)?;
    let semantic_job = semantic_job::enqueue(
        &args.output,
        &args.file,
        &identity,
        &package.manifest.source_sha256,
        &package.manifest.store_id,
    )?;
    println!(
        "{}",
        serde_json::to_string_pretty(
            &json!({"package":args.output,"identity":identity,"semantic_status":"pending_worker","semantic_job":semantic_job,"complete":false,"hardware_verified":false,"reference_targets":reference_targets,"seconds":started.elapsed().as_secs_f64(),"normalized_plots":query_summary,"normalized_text":text_summary,"normalized_bars":bar_summary,"peak_source_bytes":source_peak.max(source.peak_source_bytes().unwrap_or(0))})
        )?
    );
    Ok(())
}

#[tokio::main]
async fn main() -> Result<()> {
    match Args::parse().command {
        Command::Export(args) => export(*args).await,
        Command::VerifyReference(args) => reference_verification::verify_reference(*args).await,
        Command::VerifyRecheckpoint(args) => reference_verification::verify_recheckpoint(args),
        Command::Recheckpoint {
            package,
            output,
            defer_verification,
            copy_reserve_mib,
        } => {
            println!(
                "{}",
                rerun_xr_package::recheckpoint::recheckpoint_with_options(
                    &package,
                    &output,
                    !defer_verification,
                    copy_reserve_mib
                        .checked_mul(1024 * 1024)
                        .context("Copy reserve overflow")?
                )?
            );
            Ok(())
        }
        Command::PoseTrajectory(args) => pose_export::export(*args).await,
        Command::Inspect { package } => {
            let reader = open_package(&package)?;
            println!(
                "{}",
                serde_json::to_string_pretty(
                    &json!({"identity":reader.identity,"manifest":reader.manifest})
                )?
            );
            Ok(())
        }
        Command::Verify { package, deep } => {
            let reader = open_package(&package)?;
            verify(&reader, deep)?;
            println!(
                "{}",
                json!({"package_integrity_verified":true,"all_retained_states_checked":deep,"reference_verified":false,"hardware_verified":false,"identity":reader.identity})
            );
            Ok(())
        }
    }
}
