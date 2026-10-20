//! Write native pinned GridMap/VoxelGridMap archetypes from authentic DimOS replay.
//! Run derive-dimos-grids.py first; all source samples and derived arrays stay SSD.
use anyhow::{Context as _, Result, ensure};
use re_sdk_types::{
    archetypes as a, components as c,
    encodings::{ChannelDatatype, ColorModel},
};
use serde::Deserialize;
use sha2::{Digest as _, Sha256};
use std::collections::BTreeMap;
use std::{
    fs,
    path::{Path, PathBuf},
};

#[derive(Deserialize)]
struct Manifest {
    schema: u32,
    derivation: Derivation,
    snapshots: Vec<Snapshot>,
    files: BTreeMap<String, FileInfo>,
}
#[derive(Deserialize)]
struct FileInfo {
    bytes: usize,
    sha256: String,
}
#[derive(Deserialize)]
struct Derivation {
    voxel_size: f32,
}
#[derive(Deserialize)]
struct Snapshot {
    time_ns: i64,
    voxel_count: usize,
    indices: String,
    values: String,
    grid: String,
    grid_size: [u32; 2],
    grid_resolution: f32,
    grid_origin: [f32; 3],
}
fn read(
    root: &Path,
    files: &BTreeMap<String, FileInfo>,
    name: &str,
    expected: usize,
) -> Result<Vec<u8>> {
    let path = root.join(name).canonicalize()?;
    ensure!(
        path.starts_with(root),
        "Input array escapes manifest directory"
    );
    let info = files
        .get(name)
        .context("Input array absent from source manifest checksums")?;
    ensure!(
        info.bytes == expected,
        "Manifest array size mismatch: {name}"
    );
    let bytes = fs::read(path)?;
    ensure!(bytes.len() == expected, "Array length mismatch: {name}");
    ensure!(
        format!("{:x}", Sha256::digest(&bytes)) == info.sha256,
        "Source array checksum mismatch: {name}"
    );
    Ok(bytes)
}
fn file_sha256(path: &Path) -> Result<String> {
    use std::io::Read as _;
    let mut source = fs::File::open(path)?;
    let mut hash = Sha256::new();
    let mut buffer = [0u8; 65536];
    loop {
        let count = source.read(&mut buffer)?;
        if count == 0 {
            break;
        }
        hash.update(&buffer[..count]);
    }
    Ok(format!("{:x}", hash.finalize()))
}
fn main() -> Result<()> {
    let mut args = std::env::args_os().skip(1);
    let source = PathBuf::from(
        args.next()
            .context("Usage: export-dimos-grids MANIFEST OUTPUT.rrd")?,
    );
    let output = PathBuf::from(args.next().context("Missing output path")?);
    ensure!(args.next().is_none(), "Unexpected arguments");
    ensure!(!output.exists(), "Refusing to replace existing recording");
    let datasets =
        PathBuf::from(std::env::var_os("RERUN_XR_DATASETS").context("Use scripts/dev run")?)
            .canonicalize()?;
    let parent = output
        .parent()
        .context("Missing output parent")?
        .canonicalize()?;
    ensure!(
        parent.starts_with(&datasets),
        "Output must remain on external dataset volume"
    );
    let root = source
        .parent()
        .context("Missing manifest parent")?
        .canonicalize()?;
    ensure!(
        root.starts_with(&datasets),
        "Input must remain on external dataset volume"
    );
    let manifest: Manifest = serde_json::from_slice(&fs::read(&source)?)?;
    ensure!(
        manifest.schema == 1 && !manifest.snapshots.is_empty(),
        "Unknown/empty source manifest"
    );
    let size = manifest.derivation.voxel_size;
    ensure!(size.is_finite() && size > 0., "Invalid voxel size");
    let rec = re_sdk::RecordingStreamBuilder::new("dimos-authentic-derived-grids").save(&output)?;
    rec.log_static("/", &a::ViewCoordinates::FLU())?;
    rec.log_static("/", &a::CoordinateFrame::new("world"))?;
    let mut previous = i64::MIN;
    for snapshot in &manifest.snapshots {
        ensure!(
            snapshot.time_ns > previous,
            "Derived snapshots must be time ordered"
        );
        previous = snapshot.time_ns;
        let index_bytes = read(
            &root,
            &manifest.files,
            &snapshot.indices,
            snapshot
                .voxel_count
                .checked_mul(12)
                .context("Index size overflow")?,
        )?;
        let indices: Vec<[i32; 3]> = index_bytes
            .chunks_exact(12)
            .map(|v| {
                [
                    i32::from_le_bytes(v[0..4].try_into().unwrap()),
                    i32::from_le_bytes(v[4..8].try_into().unwrap()),
                    i32::from_le_bytes(v[8..12].try_into().unwrap()),
                ]
            })
            .collect();
        let values = read(
            &root,
            &manifest.files,
            &snapshot.values,
            snapshot
                .voxel_count
                .checked_mul(4)
                .context("Value size overflow")?,
        )?;
        let values: Vec<f32> = values
            .chunks_exact(4)
            .map(|v| f32::from_le_bytes(v.try_into().unwrap()))
            .collect();
        ensure!(
            values.iter().all(|v| v.is_finite()),
            "Nonfinite derived height"
        );
        let pixels = (snapshot.grid_size[0] as usize)
            .checked_mul(snapshot.grid_size[1] as usize)
            .context("Grid overflow")?;
        let grid = read(&root, &manifest.files, &snapshot.grid, pixels)?;
        rec.set_timestamp_nanos_since_epoch("recording", snapshot.time_ns);
        rec.log(
            "/derived/voxel_grid",
            &a::VoxelGridMap::new(indices.iter().copied(), [size; 3])
                .with_values(values)
                .with_value_range([-0.5, 2.0])
                .with_colormap(c::Colormap::Turbo),
        )?;
        // Independent source representation of the exact same derived lattice.
        // This exercises strict uniform-Boxes classification without fabricated cells.
        let centers = indices
            .iter()
            .map(|index| index.map(|v| (v as f32 + 0.5) * size));
        rec.log(
            "/derived/uniform_boxes",
            &a::Boxes3D::from_half_sizes([[size * 0.5; 3]])
                .with_fill_mode(c::FillMode::Solid)
                .with_centers(centers)
                .with_colors([0x50b3ffffu32]),
        )?;
        rec.log(
            "/derived/occupancy_grid",
            &a::GridMap::new(
                grid,
                c::ImageFormat::from_color_model(
                    snapshot.grid_size,
                    ColorModel::L,
                    ChannelDatatype::U8,
                ),
                snapshot.grid_resolution,
            )
            .with_translation(snapshot.grid_origin)
            .with_colormap(c::Colormap::RvizMap),
        )?;
    }
    rec.flush_blocking()?;
    drop(rec);
    let mut report: serde_json::Value = serde_json::from_slice(&fs::read(source)?)?;
    report["output_sha256"] = file_sha256(&output)?.into();
    report["exporter_source_sha256"] = format!(
        "{:x}",
        Sha256::digest(include_bytes!("export-dimos-grids.rs"))
    )
    .into();
    report["output"] = output.to_string_lossy().to_string().into();
    report["exporter"] =
        "Pinned Rust re_sdk: GridMap, VoxelGridMap, uniform Boxes3D; no synthetic events".into();
    report["rerun_revision"] = "da3164fcb09437b5b32375460a8626cd3f960ddd".into();
    fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_string_pretty(&report)? + "\n",
    )?;
    println!(
        "Wrote {} authentic derived snapshots: {}",
        manifest.snapshots.len(),
        output.display()
    );
    Ok(())
}
