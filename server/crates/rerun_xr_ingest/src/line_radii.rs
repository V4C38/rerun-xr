//! Native SDK line-radius fixtures. Values are explicitly synthetic regression data.
use anyhow::Result;
use re_sdk_types::{archetypes as a, components as c};
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun-xr-synthetic-line-radii").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    rec.log_static(
        "/scaled",
        &a::Transform3D::from_translation_scale([2., 3., 4.], [2., 3., 4.]),
    )?;
    rec.log_static(
        "/scaled/line",
        &a::LineStrips3D::new([
            vec![[0., 0., 0.], [1., 0., 0.]],
            vec![[0., 1., 0.], [1., 1., 0.]],
        ])
        .with_radii([0.1, 0.2]),
    )?;
    for frame in [0, 5, 15] {
        rec.set_time_sequence("frame", frame);
        let factor = if frame == 0 {
            1.
        } else if frame == 5 {
            2.
        } else {
            3.
        };
        let strips = vec![
            vec![[-1., 0., 2.], [0., 0., 2.], [1., 0., 2.]],
            vec![[-1., 1., 2.], [1., 1., 2.]],
        ];
        rec.log(
            "/world/lines/world",
            &a::LineStrips3D::new(strips.clone())
                .with_radii([
                    c::Radius::new_scene_units(0.02 * factor),
                    c::Radius::new_scene_units(0.1 * factor),
                ])
                .with_colors([0xff2850ffu32, 0x28b4dcff]),
        )?;
        rec.log(
            "/world/lines/mixed",
            &a::LineStrips3D::new(strips.clone()).with_radii([
                c::Radius::new_scene_units(0.03 * factor),
                c::Radius::new_ui_points(6. * factor),
            ]),
        )?;
        rec.log(
            "/world/lines/zero",
            &a::LineStrips3D::new(strips.clone())
                .with_radii([c::Radius::ZERO, c::Radius::new_ui_points(0.)]),
        )?;
        let mut three = strips.clone();
        three.push(vec![[-1., 2., 2.], [1., 2., 2.]]);
        rec.log(
            "/world/lines/clamp",
            &a::LineStrips3D::new(three).with_radii([
                c::Radius::new_scene_units(0.01),
                c::Radius::new_scene_units(0.05),
            ]),
        )?;
        rec.log(
            "/world/arrows/mixed",
            &a::Arrows3D::from_vectors([[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]])
                .with_origins([[0., 0., 2.], [1., 0., 2.]])
                .with_radii([
                    c::Radius::new_scene_units(0.03 * factor),
                    c::Radius::new_ui_points(4. * factor),
                ])
                .with_colors([0xff2850ffu32, 0x28b4dcff]),
        )?;
        // An SDK radius array is per strip even when its length equals the point count.
        rec.log(
            "/world/lines/excess",
            &a::LineStrips3D::new(strips).with_radii([0.01, 0.02, 0.03, 0.04, 0.05]),
        )?;
    }
    rec.set_time_sequence("frame", 10);
    rec.log("/world/lines", &a::Clear::recursive())?;
    rec.log("/world/arrows", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    Ok(storage.take())
}
/// Two original SDK view IDs share immutable geometry, never synthetic source entities.
pub fn fixture_with_views() -> Result<Vec<re_log_msg::LogMsg>> {
    use re_sdk_types::{
        blueprint::{archetypes as b, components as bc},
        encodings::Uuid,
    };
    let mut messages = fixture()?;
    let (bp, memory) = re_sdk::RecordingStreamBuilder::new("rerun-xr-synthetic-line-radii")
        .blueprint()
        .memory()?;
    let views = (0..2)
        .map(|_| re_log_types::EntityPath::from(format!("/view/{}", Uuid::random())))
        .collect::<Vec<_>>();
    for (i, view) in views.iter().enumerate() {
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Spatial3D")
                .with_display_name(format!("Line radius view {i}"))
                .with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&"ViewContents".into()),
            &b::ViewContents::new(["+ /world/**", "+ /scaled/**"]),
        )?;
    }
    let id = Uuid::random();
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(id)
            .with_auto_layout(false),
    )?;
    bp.log_static(
        format!("/container/{id}"),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents(views.iter())
            .with_col_shares([1., 1.]),
    )?;
    bp.flush_blocking()?;
    let blueprint = memory.take();
    let id = blueprint[0].store_id().clone();
    messages.extend(blueprint);
    messages.push(re_log_msg::LogMsg::BlueprintActivationCommand(
        re_log_msg::BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    ));
    Ok(messages)
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_protocol::lines::LineRadii;
    use std::collections::BTreeSet;
    #[test]
    fn canonical_line_bytes_stay_immutable_as_current_frames_move_and_hidden_sources_skip()
    -> Result<()> {
        let (rec, mem) = re_sdk::RecordingStreamBuilder::new("line_current_frames").memory()?;
        rec.log_static(
            "/world/line",
            &a::LineStrips3D::new([
                vec![[0., 0., 0.], [1., 0., 0.]],
                vec![[0., 1., 0.], [1., 1., 0.]],
            ])
            .with_radii([0.1, 0.3]),
        )?;
        for t in 0..=4 {
            rec.set_time_sequence("frame", t);
            rec.log(
                "/world",
                &a::Transform3D::from_translation([t as f32, 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in mem.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let options = crate::pose_options::GeometryOptions {
            canonical_placements: true,
            ..Default::default()
        };
        let mut previous = None;
        for t in [4, 0, 2, 1, 4] {
            let out =
                hub.auxiliary_at_with_options(&id, "frame", t, &BTreeSet::new(), 10, 2, &options)?;
            let line = out.iter().find(|v| v.path == "/world/line").unwrap();
            let bytes = line.lines.as_ref().unwrap().encode_minor1()?;
            if let Some(before) = &previous {
                assert_eq!(before, &bytes);
            }
            previous = Some(bytes);
            assert_eq!(line.root_from_geometry.unwrap()[9], t as f64);
            assert_eq!(line.source_hz, 0.);
        }
        let hidden = crate::pose_options::GeometryOptions {
            canonical_placements: true,
            visible_paths: Some(BTreeSet::new()),
            ..Default::default()
        };
        assert!(
            hub.auxiliary_at_with_options(&id, "frame", 4, &BTreeSet::new(), 10, 2, &hidden)?
                .is_empty()
        );
        Ok(())
    }
    #[test]
    fn native_varying_radii_preserve_strip_semantics_units_clear_and_reverse() -> Result<()> {
        let mut hub = crate::StoreHub::default();
        for msg in fixture()? {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        for time in [15, 0, 5, 10, 15, 5, 15] {
            let output = hub.auxiliary_at_with_caps(&id, "frame", time, &BTreeSet::new(), 10, 2)?;
            if time == 10 {
                assert!(
                    output
                        .iter()
                        .filter(|e| e.path.starts_with("/world/"))
                        .all(|e| e.lines.is_none() && e.instances.is_empty())
                );
                continue;
            }
            let factor = if time == 0 {
                1.
            } else if time == 5 {
                2.
            } else {
                3.
            };
            let world = output
                .iter()
                .find(|e| e.path == "/world/lines/world")
                .unwrap();
            assert!(world.reason.is_none(), "{:?}", world.reason);
            assert_eq!(world.sample_time, time);
            let line = world.lines.as_ref().unwrap();
            assert_eq!(
                line.radii,
                Some(LineRadii::Strips(vec![0.02 * factor, 0.1 * factor]))
            );
            assert_eq!(line.strips[0][0], [9., 20., 32.]);
            assert_eq!(line.colours[1], [40, 180, 220, 255]);
            let mixed = output
                .iter()
                .find(|e| e.path == "/world/lines/mixed")
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            assert_eq!(
                mixed.radii,
                Some(LineRadii::Strips(vec![0.03 * factor, -6. * factor]))
            );
            let zero = output
                .iter()
                .find(|e| e.path == "/world/lines/zero")
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            let Some(LineRadii::Strips(values)) = &zero.radii else {
                panic!("zero must use explicit minor1")
            };
            assert_eq!(values[0].to_bits(), 0);
            assert_eq!(values[1].to_bits(), (-0f32).to_bits());
            let clamp = output
                .iter()
                .find(|e| e.path == "/world/lines/clamp")
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            assert_eq!(clamp.radii, Some(LineRadii::Strips(vec![0.01, 0.05, 0.05])));
            let excess = output
                .iter()
                .find(|e| e.path == "/world/lines/excess")
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            assert_eq!(excess.radii, Some(LineRadii::Strips(vec![0.01, 0.02])));
            let arrow = output
                .iter()
                .find(|e| e.path == "/world/arrows/mixed")
                .unwrap();
            assert!(arrow.reason.is_none(), "{:?}", arrow.reason);
            assert_eq!(arrow.instances.len(), 4);
            assert_eq!(
                arrow
                    .instances
                    .iter()
                    .map(|b| (b.screen_space, b.instances.len()))
                    .collect::<Vec<_>>(),
                vec![(false, 1), (false, 1), (true, 2), (true, 2)]
            );
            assert_eq!(arrow.instances[0].instances[0].rgba, [255, 40, 80, 255]);
            assert!(
                arrow.instances[2]
                    .instances
                    .iter()
                    .all(|i| i.rgba == [40, 180, 220, 255])
            );
            assert_eq!(
                arrow.instances[2].instances[0].pose.position,
                [11., 20., 32.]
            );
            assert_eq!(
                arrow.instances[2].instances[1].pose.position,
                [11., 20., 32.]
            );
            assert_eq!(arrow.instances[2].instances[1].pose.scale[0], 4. * factor);
            let scaled = output
                .iter()
                .find(|e| e.path == "/scaled/line")
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            let Some(LineRadii::Strips(values)) = &scaled.radii else {
                panic!("scaled widths")
            };
            let scale = 24f32.cbrt();
            assert!((values[0] - 0.1 * scale).abs() < 1e-5);
            assert!((values[1] - 0.2 * scale).abs() < 1e-5);
            assert_eq!(scaled.strips[0][1], [4., 3., 4.]);
            for e in output.iter().filter_map(|e| e.lines.as_ref()) {
                assert!(e.encode_minor1().is_ok());
                assert!(e.encode().is_err());
            }
        }
        Ok(())
    }
    #[test]
    fn canonical_world_arrow_profiles_survive_moving_nonuniform_frames() -> Result<()> {
        let (rec, mem) = re_sdk::RecordingStreamBuilder::new("arrow_current_frames").memory()?;
        rec.log_static(
            "/world/arrows",
            &a::Arrows3D::from_vectors([[1., 0., 0.], [0., 1., 0.]]).with_radii([
                c::Radius::new_scene_units(0.1),
                c::Radius::new_ui_points(4.),
            ]),
        )?;
        for t in 0..=4 {
            rec.set_time_sequence("frame", t);
            rec.log(
                "/world",
                &a::Transform3D::from_translation_scale(
                    [t as f32, 0., 0.],
                    [2. + t as f32, 3., 4.],
                ),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in mem.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let options = crate::pose_options::GeometryOptions {
            canonical_placements: true,
            world_arrows: true,
            ..Default::default()
        };
        let mut original = None;
        for t in [0, 4, 1, 0, 4] {
            let out =
                hub.auxiliary_at_with_options(&id, "frame", t, &BTreeSet::new(), 10, 2, &options)?;
            let arrows = out.iter().find(|v| v.path == "/world/arrows").unwrap();
            assert!(arrows.reason.is_none(), "{:?}", arrows.reason);
            assert_eq!(arrows.instances.len(), 4);
            let bytes = arrows
                .instances
                .iter()
                .map(|v| v.encode())
                .collect::<Result<Vec<_>>>()?;
            if let Some(before) = &original {
                assert_eq!(before, &bytes);
            }
            original = Some(bytes);
            for tile in &arrows.instances {
                assert_eq!(tile.world_arrow, !tile.screen_space);
                assert_eq!(tile.instances[0].pose.position, [0.; 3]);
                assert_eq!(tile.instances[0].pose.scale[2], 1.);
                assert_eq!(
                    tile.instances[0].pose.scale[0],
                    if tile.screen_space { 4. } else { 0.1 }
                );
            }
            let placement = arrows.root_from_geometry.unwrap();
            assert_eq!(placement[0], 2. + t as f64);
            assert_eq!(placement[4], 3.);
            assert_eq!(placement[8], 4.);
            assert_eq!(placement[9], t as f64);
            assert_eq!(arrows.source_hz, 0.);
        }
        Ok(())
    }
    #[test]
    fn native_annotation_colors_and_invalid_radius_siblings_are_preserved() -> Result<()> {
        let (rec, mem) = re_sdk::RecordingStreamBuilder::new("line_arrow_annotations").memory()?;
        rec.log_static(
            "/",
            &a::AnnotationContext::new([(
                1,
                "source class",
                re_sdk_types::encodings::Rgba32::from_rgb(10, 20, 30),
            )]),
        )?;
        rec.set_time_sequence("frame", 0);
        let strips = [
            vec![[0., 0., 0.], [1., 0., 0.]],
            vec![[0., 1., 0.], [1., 1., 0.]],
        ];
        rec.log(
            "/valid",
            &a::LineStrips3D::new(strips.clone())
                .with_radii([0.1, 0.2])
                .with_class_ids([1]),
        )?;
        rec.log(
            "/arrows",
            &a::Arrows3D::from_vectors([[1., 0., 0.], [0., 1., 0.]])
                .with_radii([
                    c::Radius::new_ui_points(2.),
                    c::Radius::new_scene_units(0.1),
                ])
                .with_class_ids([1]),
        )?;
        rec.log(
            "/invalid",
            &a::LineStrips3D::new(strips)
                .with_radii([c::Radius(re_types_core::encodings::Float32(f32::NAN))]),
        )?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in mem.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let out = hub.auxiliary_at_with_caps(&id, "frame", 0, &BTreeSet::new(), 10, 2)?;
        let valid = out.iter().find(|e| e.path == "/valid").unwrap();
        assert!(valid.reason.is_none());
        assert_eq!(
            valid.lines.as_ref().unwrap().colours,
            vec![[10, 20, 30, 255]; 2]
        );
        let arrows = out.iter().find(|e| e.path == "/arrows").unwrap();
        assert!(arrows.reason.is_none());
        assert!(
            arrows
                .instances
                .iter()
                .flat_map(|b| &b.instances)
                .all(|i| i.rgba == [10, 20, 30, 255])
        );
        let invalid = out.iter().find(|e| e.path == "/invalid").unwrap();
        assert!(
            invalid.lines.is_none()
                && invalid
                    .reason
                    .as_deref()
                    .unwrap()
                    .contains("Non-finite line radius")
        );
        Ok(())
    }
}
