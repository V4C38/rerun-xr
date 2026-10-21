//! Original pinned assets, wrapped in newly authored SDK replay clocks/placements.
//! These are original upstream mesh fixtures, not a physical robot recording.
use anyhow::Result;
use re_sdk_types::archetypes as a;
pub const BASE: i64 = 1_800_000_000_000_000_001;
pub const STEP: i64 = 1_000_000_000;
pub const PATHS: [&str; 3] = ["assets/box", "assets/groups", "assets/ply"];
pub const BOX: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/box.dae"
));
pub const GROUPS: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/multi_triangle_groups.dae"
));
pub const PLY: &[u8] = include_bytes!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../../tests/fixtures/assets/upstream_colors_faces.ply"
));
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("original_asset_formats_replay").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RFU())?;
    for frame in 0..=4 {
        rec.set_timestamp_nanos_since_epoch("asset_time", BASE + frame * STEP);
        rec.set_time_sequence("frame", frame);
        if frame == 2 {
            rec.log("assets", &a::Clear::recursive())?;
            rec.flush_blocking()?;
            continue;
        }
        if frame == 0 || frame == 3 {
            for (path, bytes, media) in [
                (PATHS[0], BOX, "model/vnd.collada+xml"),
                (PATHS[1], GROUPS, "model/vnd.collada+xml"),
                (PATHS[2], PLY, "application/x-ply"),
            ] {
                rec.log(
                    path,
                    &a::Asset3D::from_file_contents(bytes.to_vec(), Some(media)),
                )?;
            }
            rec.log(
                PATHS[1],
                &a::InstancePoses3D::new()
                    .with_translations([[0., 0., 0.], [0., 1.5, 0.]])
                    .with_mat3x3([
                        [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]],
                        [[1., 0., 0.], [0.3, 1., 0.], [0., 0., 1.]],
                    ]),
            )?;
        }
        let box_basis = if frame == 0 {
            [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]]
        } else {
            [[-1., 0., 0.], [0.25, 1., 0.], [0., 0., 1.]]
        };
        rec.log(
            PATHS[0],
            &a::Transform3D::from_translation_mat3x3([-1.5, 0., -2.], box_basis),
        )?;
        rec.log(PATHS[1], &a::Transform3D::from_translation([0., 0., 0.]))?;
        rec.log(PATHS[2], &a::Transform3D::from_translation([1.5, -0.5, 0.]))?;
        if frame == 4 {
            rec.log(PATHS[1], &a::InstancePoses3D::clear_fields())?;
        }
        rec.flush_blocking()?;
    }
    Ok(storage.take())
}
