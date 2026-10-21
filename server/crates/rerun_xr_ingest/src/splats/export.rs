//! Authentic PLY conversion uses the pinned SDK's own 3DGS importer. No custom
//! color/scale/SH interpretation and no generated splats enter acceptance data.
use anyhow::{Context, Result, ensure};
use re_sdk_types::archetypes as a;
use sha2::{Digest, Sha256};
use std::path::Path;
pub fn ply(input: &Path, output: &Path) -> Result<()> {
    let bytes = std::fs::read(input)?;
    let sha = format!("{:x}", Sha256::digest(&bytes));
    let splats = a::GaussianSplats3D::from_ply_file_contents(&bytes, Some(input))?;
    let count = splats
        .centers
        .as_ref()
        .context("PLY contains no splat centers")?
        .array
        .len();
    ensure!(count > 0, "Empty splat corpus");
    drop(bytes);
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_authentic_gaussian_splats").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static("/cactus", &splats)?;
    rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
    rec.log("/corpus/info",&a::TextDocument::new(format!("Authentic CC0 Steam Studio cactus: {count} original splats, pinned SDK PLY importer. No synthetic count expansion.")))?;
    rec.flush_blocking()?;
    let messages = storage.take();
    let encoded = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::create_dir_all(output.parent().context("No output parent")?)?;
    std::fs::write(output, &encoded)?;
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"authentic":true,"synthetic":false,"source_ply":input,"source_ply_sha256":sha,"original_splat_count":count,"rrd_sha256":format!("{:x}",Sha256::digest(&encoded)),"rrd_bytes":encoded.len(),"sdk_revision":"da3164fcb09437b5b32375460a8626cd3f960ddd","conversion":"GaussianSplats3D::from_ply_file_contents; log_static; unchanged source count","generator":"splats::export::ply","source_license":"CC0; original creator provenance retained beside source PLY"}),
        )?,
    )?;
    Ok(())
}
