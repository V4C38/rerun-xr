//! Original upstream mesh assets with explicitly derived replay clocks/placements.
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    use sha2::{Digest as _, Sha256};
    let output = std::path::PathBuf::from(
        std::env::args_os()
            .nth(1)
            .context("Usage: export-asset-formats-fixture /external/path/assets.rrd")?,
    );
    std::fs::create_dir_all(
        output
            .parent()
            .context("Output requires parent directory")?,
    )?;
    let messages = rerun_xr_ingest::assets::format_fixture::fixture()?;
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(&output, &bytes)?;
    let sources=[("box.dae",rerun_xr_ingest::assets::format_fixture::BOX),("multi_triangle_groups.dae",rerun_xr_ingest::assets::format_fixture::GROUPS),("upstream_colors_faces.ply",rerun_xr_ingest::assets::format_fixture::PLY)].into_iter().map(|(name,b)|serde_json::json!({"name":name,"sha256":format!("{:x}",Sha256::digest(b)),"bytes":b.len()})).collect::<Vec<_>>();
    std::fs::write(
        output.with_extension("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"generator":"rerun_xr_ingest::assets::format_fixture::fixture","source_repository":"https://github.com/rerun-io/rerun","source_revision":"da3164fcb09437b5b32375460a8626cd3f960ddd","sources":sources,"rrd_sha256":format!("{:x}",Sha256::digest(&bytes)),"license":"MIT OR Apache-2.0","original_assets_unchanged":true,"derived_replay_clocks_rowids_transforms_poses":true,"physical_robot_recording":false,"timeline":"asset_time","base":rerun_xr_ingest::assets::format_fixture::BASE,"step":rerun_xr_ingest::assets::format_fixture::STEP,"frames":[0,1,2,3,4],"clear_frame":2,"pose_reset_frame":4}),
        )?,
    )?;
    println!("{}", output.display());
    Ok(())
}
