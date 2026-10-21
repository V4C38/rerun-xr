//! Reproducible authentic MRI conversion through pinned SDK logging. Input
//! manifest is emitted by scripts/prepare-volume-corpus.py; samples are genuine
//! NIfTI values narrowed to the only supported Volume3D SDK datatype (f16).
use anyhow::{Context, Result, ensure};
use re_sdk_types::{
    archetypes as a,
    components::Colormap,
    encodings::{TensorBuffer, TensorData},
};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::path::Path;
#[derive(Deserialize)]
struct Manifest {
    authentic: bool,
    synthetic: bool,
    entries: Vec<Entry>,
}
#[derive(Deserialize)]
struct Entry {
    path: String,
    root_from_entity: [f64; 12],
    tensor_dimensions: [u64; 3],
    voxel_size: [f32; 3],
    valuerange: [f64; 2],
    gamma: f32,
    optical_density: f32,
    colormap: u8,
    frames: Vec<Frame>,
}
#[derive(Deserialize)]
struct Frame {
    file: String,
    time_ns: i64,
    sha256: String,
    bytes: usize,
}
pub fn prepared(manifest_path: &Path, output: &Path) -> Result<()> {
    let manifest_bytes = std::fs::read(manifest_path)?;
    let manifest: Manifest = serde_json::from_slice(&manifest_bytes)?;
    ensure!(
        manifest.authentic && !manifest.synthetic,
        "Authentic MRI manifest required"
    );
    let parent = manifest_path
        .parent()
        .context("Manifest has no parent directory")?;
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("rerun_xr_authentic_mri").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RFU())?;
    for entry in manifest.entries {
        let root = entry.root_from_entity;
        ensure!(
            root.iter().all(|v| v.is_finite()),
            "Nonfinite original MRI calibration"
        );
        let basis = [
            [root[0] as f32, root[1] as f32, root[2] as f32],
            [root[3] as f32, root[4] as f32, root[5] as f32],
            [root[6] as f32, root[7] as f32, root[8] as f32],
        ];
        rec.log_static(
            entry.path.as_str(),
            &a::Transform3D::from_translation_mat3x3(
                [root[9] as f32, root[10] as f32, root[11] as f32],
                basis,
            ),
        )?;
        let static_data = entry.frames.len() == 1;
        for frame in entry.frames {
            let file = Path::new(&frame.file);
            ensure!(
                file.components().count() == 1,
                "Prepared MRI frame must stay in manifest directory"
            );
            let bytes = std::fs::read(parent.join(file))?;
            ensure!(
                bytes.len() == frame.bytes
                    && bytes.len() % 2 == 0
                    && format!("{:x}", Sha256::digest(&bytes)) == frame.sha256,
                "Prepared MRI frame hash/length mismatch"
            );
            let count = entry
                .tensor_dimensions
                .into_iter()
                .try_fold(1usize, |n, v| {
                    usize::try_from(v).ok().and_then(|v| n.checked_mul(v))
                })
                .context("MRI dimensions overflow")?;
            ensure!(count == bytes.len() / 2, "MRI tensor shape mismatch");
            let values = bytes
                .chunks_exact(2)
                .map(|p| half::f16::from_bits(u16::from_le_bytes([p[0], p[1]])))
                .collect::<Vec<_>>();
            let tensor = TensorData::new(
                entry.tensor_dimensions.to_vec(),
                TensorBuffer::F16(values.into()),
            );
            let palette = match entry.colormap {
                1 => Colormap::Grayscale,
                2 => Colormap::Inferno,
                3 => Colormap::Magma,
                4 => Colormap::Plasma,
                5 => Colormap::Turbo,
                6 => Colormap::Viridis,
                7 => Colormap::CyanToYellow,
                8 => Colormap::Spectral,
                9 => Colormap::Twilight,
                10 => Colormap::RvizMap,
                11 => Colormap::RvizCostmap,
                12 => Colormap::Costmap,
                _ => anyhow::bail!("Invalid MRI palette"),
            };
            let volume = a::Volume3D::new(tensor)
                .with_voxel_size(entry.voxel_size)
                .with_value_range(entry.valuerange)
                .with_gamma(entry.gamma)
                .with_optical_density(entry.optical_density)
                .with_colormap(palette);
            if static_data {
                rec.log_static(entry.path.as_str(), &volume)?;
            } else {
                rec.set_time(
                    "capture",
                    re_log_types::TimeCell::from_duration_nanos(frame.time_ns),
                );
                rec.log(entry.path.as_str(), &volume)?;
            }
        }
    }
    rec.flush_blocking()?;
    let messages = storage.take();
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::create_dir_all(output.parent().context("Output has no parent directory")?)?;
    std::fs::write(output, &bytes)?;
    let provenance = serde_json::json!({"authentic":true,"synthetic":false,"generator":"volumes::export::prepared","sdk":"0.39.0-da3164f","manifest_sha256":format!("{:x}",Sha256::digest(manifest_bytes)),"rrd_sha256":format!("{:x}",Sha256::digest(&bytes)),"bytes":bytes.len(),"original_manifest":serde_json::from_slice::<serde_json::Value>(&std::fs::read(manifest_path)?)?});
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(&provenance)?,
    )?;
    Ok(())
}
