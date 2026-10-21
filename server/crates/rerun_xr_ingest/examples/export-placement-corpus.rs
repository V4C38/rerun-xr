//! Authored SDK regression corpus, separate from authentic Go2 acceptance.
//! Every moving owner is exactly x=frame/100, and source geometry changes only
//! at frames0 and15. At class geometry1Hz and transforms3Hz, cursor19 must use
//! source geometry0 with owner frame10. No reconstructed/inverse-W oracle.
use anyhow::{Context, Result};
use re_sdk_types::{archetypes as a, components as c, encodings as e};
fn main() -> Result<()> {
    let output = std::env::args_os()
        .nth(1)
        .context("Usage: export-placement-corpus /external/placement.rrd")?;
    let rec = re_sdk::RecordingStreamBuilder::new("retained-placement-regression").save(&output)?;
    rec.disable_timeline("log_time");
    rec.disable_timeline("log_tick");
    rec.log_static(
        "world",
        &a::AnnotationContext::new([e::ClassDescriptionMapElem {
            class_id: e::ClassId(7),
            class_description: e::ClassDescription {
                info: e::AnnotationInfo {
                    id: 7,
                    label: Some("body".into()),
                    color: Some(e::Rgba32(0xff0000ff)),
                },
                keypoint_annotations: vec![],
                keypoint_connections: vec![e::KeypointPair {
                    keypoint0: e::KeypointId(10),
                    keypoint1: e::KeypointId(11),
                }],
            },
        }]),
    )?;
    for frame in 0..30i64 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "world",
            &a::Transform3D::from_translation([frame as f32 / 100., 0., 0.]),
        )?;
        rec.log(
            "world/camera/overlay",
            &a::Transform3D::from_translation([frame as f32 / 10., 0., 0.]),
        )?;
        if frame == 0 || frame == 15 {
            let x = if frame == 0 { -0.3 } else { 0.4 };
            rec.log(
                "world/points",
                &a::Points3D::new([[x, 0., 2.]])
                    .with_radii([0.02])
                    .with_labels([if frame == 0 { "original" } else { "newer" }])
                    .with_show_labels(true),
            )?;
            rec.log(
                "world/lines",
                &a::LineStrips3D::new([vec![[-0.3, 0.2, 2.], [0.3, 0.2, 2.]]])
                    .with_radii([0.01])
                    .with_colors([0x00ff00ff]),
            )?;
            rec.log(
                "world/mesh",
                &a::Mesh3D::new([[-0.2, -0.3, 2.], [0.2, -0.3, 2.], [0., 0., 2.]])
                    .with_triangle_indices([[0, 1, 2]])
                    .with_vertex_colors([0x0000ffff]),
            )?;
            rec.log(
                "world/instances",
                &a::Ellipsoids3D::from_half_sizes([[0.06, 0.06, 0.06]])
                    .with_centers([[0.3, 0.3, 2.]])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            rec.log(
                "world/skeleton",
                &a::Points3D::new([[-0.2, 0.4, 2.], [0.2, 0.4, 2.]])
                    .with_class_ids([7])
                    .with_keypoint_ids([10, 11]),
            )?;
            rec.log(
                "world/voxels",
                &a::Boxes3D::from_half_sizes([[0.04, 0.04, 0.04]; 2])
                    .with_centers([[-0.04, -0.5, 2.], [0.04, -0.5, 2.]])
                    .with_colors([0xffff00ff])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            rec.log(
                "world/camera",
                &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
            )?;
            rec.log(
                "world/camera/image",
                &a::Image::from_rgba32(vec![if frame == 0 { 255u8 } else { 32u8 }; 16], [2, 2]),
            )?;
            rec.log(
                "world/camera/depth",
                &a::DepthImage::from_gray16(
                    [1000u16; 4]
                        .into_iter()
                        .flat_map(u16::to_le_bytes)
                        .collect::<Vec<_>>(),
                    [2, 2],
                )
                .with_meter(1000.),
            )?;
            rec.log(
                "world/camera/overlay",
                &a::Points2D::new([[1., 1.]])
                    .with_radii([0.05])
                    .with_colors([0xff00ffff])
                    .with_labels(["overlay original"]),
            )?;
        }
    }
    rec.flush_blocking()?;
    let source = serde_json::json!({"synthetic":true,"source":"Pinned public SDK authored regression; genuine Go2 remains separate acceptance","timeline":"frame","geometry_rows":[0,15],"owner_formula":"translation.x=frame/100","overlay_formula":"translation.x=frame/10","geometry_cap":1,"transform_cap":3,"checks":[{"cursor":19,"geometry_sample":0,"world_sample":10,"world_x":0.1,"overlay_x":1.0},{"cursor":8,"geometry_sample":0,"world_sample":0,"world_x":0.0,"overlay_x":0.0},{"cursor":19,"geometry_sample":0,"world_sample":10,"world_x":0.1,"overlay_x":1.0}]});
    std::fs::write(
        std::path::Path::new(&output).with_extension("oracle.json"),
        serde_json::to_vec_pretty(&source)?,
    )?;
    Ok(())
}
