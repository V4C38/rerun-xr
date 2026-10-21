//! Genuine prepared MRI samples logged as ordinary Tensor with original SDK Tensor blueprint.
#[cfg(feature = "volumes")]
fn main() -> anyhow::Result<()> {
    use anyhow::{Context, ensure};
    use re_log_types::EntityPath;
    use re_sdk_types::{
        archetypes as a,
        blueprint::{archetypes as b, components as bc},
        components as c, encodings as e,
    };
    use sha2::{Digest, Sha256};
    use std::path::Path;
    let manifest = std::env::args_os().nth(1).context(
        "Usage: export-tensor-corpus /external/prepared/manifest.json /external/tensors.rrd",
    )?;
    let output = std::env::args_os().nth(2).context("Missing output RRD")?;
    let output = Path::new(&output);
    let manifest = Path::new(&manifest);
    let input = std::fs::read(manifest)?;
    let model: serde_json::Value = serde_json::from_slice(&input)?;
    ensure!(
        model["authentic"] == true && model["synthetic"] == false,
        "Authentic MRI required"
    );
    let parent = manifest.parent().context("Missing manifest directory")?;
    let app = "rerun_xr_authentic_tensor_mri";
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new(app).memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    let entries = model["entries"]
        .as_array()
        .context("Missing original MRI entries")?;
    for entry in entries {
        let path = entry["path"].as_str().context("Missing MRI source path")?;
        let dimensions: Vec<u64> = serde_json::from_value(entry["tensor_dimensions"].clone())?;
        let range: [f64; 2] = serde_json::from_value(entry["valuerange"].clone())?;
        let frames = entry["frames"].as_array().context("Missing MRI frames")?;
        for frame in frames {
            let filename = Path::new(frame["file"].as_str().context("Missing MRI source file")?);
            ensure!(
                filename.components().count() == 1,
                "MRI file outside manifest directory"
            );
            let bytes = std::fs::read(parent.join(filename))?;
            ensure!(
                bytes.len() == frame["bytes"].as_u64().context("Missing MRI byte count")? as usize
                    && format!("{:x}", Sha256::digest(&bytes)) == frame["sha256"],
                "MRI source checksum mismatch"
            );
            let count = dimensions
                .iter()
                .try_fold(1usize, |n, &size| n.checked_mul(size.try_into().ok()?))
                .context("MRI dimensions overflow")?;
            ensure!(count * 2 == bytes.len(), "MRI source dimensions disagree");
            let values = bytes
                .chunks_exact(2)
                .map(|b| half::f16::from_bits(u16::from_le_bytes([b[0], b[1]])))
                .collect::<Vec<_>>();
            let mut tensor =
                e::TensorData::new(dimensions.clone(), e::TensorBuffer::F16(values.into()));
            tensor.names = Some(
                ["superior/inferior", "posterior/anterior", "left/right"]
                    .into_iter()
                    .map(Into::into)
                    .collect(),
            );
            let tensor = a::Tensor::new(tensor).with_value_range(range);
            if frames.len() == 1 {
                rec.log_static(path, &tensor)?;
            } else {
                rec.set_time(
                    "capture",
                    re_log_types::TimeCell::from_duration_nanos(
                        frame["time_ns"]
                            .as_i64()
                            .context("Missing MRI source time")?,
                    ),
                );
                rec.log(path, &tensor)?;
            }
        }
    }
    let (bp, bpmemory) = re_sdk::RecordingStreamBuilder::new(app)
        .blueprint()
        .memory()?;
    let configs = [
        ("T1 axial", "/mri/t1", 2, 1, 0),
        ("T1 coronal", "/mri/t1", 2, 0, 1),
        ("T1 sagittal", "/mri/t1", 1, 0, 2),
        ("Recorded BOLD", "/mri/bold", 2, 1, 0),
    ];
    let mut views = Vec::new();
    for (i, (title, path, width, height, index)) in configs.into_iter().enumerate() {
        let view = EntityPath::from(format!("/view/00000000-0000-4000-8000-{:012}", i + 1));
        let entry = entries
            .iter()
            .find(|e| e["path"] == path)
            .context("Missing original MRI entry")?;
        let shape: Vec<u64> = serde_json::from_value(entry["tensor_dimensions"].clone())?;
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Tensor")
                .with_display_name(title)
                .with_space_origin(path),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new([format!("+ {path}")]),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("TensorSliceSelection")),
            &b::TensorSliceSelection::new()
                .with_width(c::TensorWidthDimension(e::TensorDimensionSelection {
                    dimension: width,
                    invert: false,
                }))
                .with_height(c::TensorHeightDimension(e::TensorDimensionSelection {
                    dimension: height,
                    invert: true,
                }))
                .with_indices([c::TensorDimensionIndexSelection::new(
                    index,
                    shape[index as usize] / 2,
                )])
                .with_slider([bc::TensorDimensionIndexSlider::new(index)]),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("TensorScalarMapping")),
            &b::TensorScalarMapping::new()
                .with_mag_filter(c::MagnificationFilter::Linear)
                .with_colormap(if i == 3 {
                    c::Colormap::Viridis
                } else {
                    c::Colormap::Grayscale
                })
                .with_gamma(1.),
        )?;
        let range: [f64; 2] = serde_json::from_value(entry["valuerange"].clone())?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents/overrides"))
                .join(&EntityPath::from(path))
                .join(&EntityPath::from("visualizers")),
            &a::Tensor::update_fields().with_value_range(range),
        )?;
        views.push(view);
    }
    let container = EntityPath::from("/container/00000000-0000-4000-8000-000000000010");
    bp.log_static(
        container,
        &b::ContainerBlueprint::new(bc::ContainerKind::Grid)
            .with_contents(views.iter())
            .with_grid_columns(2),
    )?;
    let mut uuid = [0u8; 16];
    uuid[6] = 0x40;
    uuid[8] = 0x80;
    uuid[15] = 0x10;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(e::Uuid { bytes: uuid })
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let messages = bpmemory.take();
    let id = messages[0].store_id().clone();
    rec.send_blueprint(
        messages,
        re_log_msg::BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    );
    rec.flush_blocking()?;
    let messages = memory.take();
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::create_dir_all(output.parent().context("Missing output directory")?)?;
    std::fs::write(output, &bytes)?;
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"authentic":true,"synthetic":false,"generator":"export-tensor-corpus","sdk":"0.39.0-da3164f","manifest_sha256":format!("{:x}",Sha256::digest(&input)),"rrd_sha256":format!("{:x}",Sha256::digest(&bytes)),"bytes":bytes.len(),"conversion":"Reuse prepared SDK f16 values derived from original NIfTI; original narrowing precision documented in manifest","original_manifest":model}),
        )?,
    )?;
    Ok(())
}
#[cfg(not(feature = "volumes"))]
fn main() -> anyhow::Result<()> {
    anyhow::bail!("export-tensor-corpus requires volumes feature for f16 support")
}
