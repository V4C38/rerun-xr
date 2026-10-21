//! Clearly synthetic SDK-generated recorded-layout acceptance fixture, never real-demo evidence.
use anyhow::Result;
use re_log_msg::{BlueprintActivationCommand, LogMsg};
use re_log_types::EntityPath;
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components::Color,
    encodings as e,
};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn view(n: u8) -> EntityPath {
    EntityPath::from(format!("/view/{}", uuid(n)))
}
fn container(n: u8) -> EntityPath {
    EntityPath::from(format!("/container/{}", uuid(n)))
}
pub fn messages() -> Result<Vec<LogMsg>> {
    build(false, false)
}
pub fn messages_with_entity_overrides() -> Result<Vec<LogMsg>> {
    build(true, false)
}
pub fn messages_with_depth() -> Result<Vec<LogMsg>> {
    build(false, true)
}
fn build(overrides: bool, depth: bool) -> Result<Vec<LogMsg>> {
    let (rec, data) = RecordingStreamBuilder::new("recorded_blueprint_feature").memory()?;
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    if overrides {
        rec.log_static(
            "/named_frame",
            &a::Transform3D::from_translation([4., 0., 0.]).with_child_frame("robot_frame"),
        )?;
    }
    rec.log_static(
        "/world/rotated",
        &a::Transform3D::from_translation([0., 2., 0.]).with_quaternion(e::Quaternion::from_xyzw(
            [
                0.,
                0.,
                std::f32::consts::FRAC_1_SQRT_2,
                std::f32::consts::FRAC_1_SQRT_2,
            ],
        )),
    )?;
    rec.log_static(
        "/camera",
        &a::Pinhole::from_focal_length_and_resolution([48., 48.], [64., 48.])
            .with_image_plane_distance(0.5),
    )?;
    rec.log_static(
        "/camera/shift",
        &a::Transform3D::from_translation([8., 6., 0.]).with_quaternion(e::Quaternion::from_xyzw(
            [
                0.,
                0.,
                std::f32::consts::FRAC_1_SQRT_2,
                std::f32::consts::FRAC_1_SQRT_2,
            ],
        )),
    )?;
    rec.log_static(
        "/camera/shift/rgb",
        &a::Image::from_rgb24(vec![255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255], [2, 2]),
    )?;
    if depth {
        rec.log_static(
            "/world/depth_camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.])
                .with_image_plane_distance(0.5),
        )?;
    }
    for frame in 0..=20i64 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "/world",
            &a::Transform3D::from_translation([10. + frame as f32 * 0.1, 0., 0.]),
        )?;
        rec.log(
            "/world/shared",
            &a::Points3D::new([
                [1. + frame as f32 * 0.01, 0., 0.],
                [2., 1., 0.],
                [1., 1., 1.],
            ])
            .with_colors([Color::from_rgb(255, 64, 20)])
            .with_radii([0.08]),
        )?;
        rec.log(
            "/world/boxes",
            &a::Boxes3D::from_half_sizes([[0.25, 0.5, 0.25]])
                .with_centers([[0., 0., 0.]])
                .with_colors([Color::from_rgb(20, 180, 255)]),
        )?;
        if depth {
            let values = [1000 + frame as u16 * 10, 2000, 3000, 4000]
                .into_iter()
                .flat_map(u16::to_le_bytes)
                .collect::<Vec<_>>();
            rec.log(
                "/world/depth_camera/depth",
                &a::DepthImage::from_gray16(values, [2, 2]).with_meter(1000.),
            )?;
            rec.log(
                "/world/depth_camera/rgb",
                &a::Image::from_rgb24([frame as u8 * 10, 80, 200].repeat(4), [2, 2]),
            )?;
        }
        if depth {
            if frame < 12 {
                rec.log(
                    "/documents/a",
                    &a::TextDocument::new(format!("Alpha at source frame {frame}")),
                )?;
            } else if frame == 12 {
                rec.log("/documents/a", &a::Clear::flat())?;
            }
            rec.log(
                "/documents/b",
                &a::TextDocument::new(format!("Beta at source frame {frame}")),
            )?;
        }
        rec.log("/excluded", &a::Points3D::new([[1000., 1000., 1000.]]))?;
        rec.log("/values/speed", &a::Scalars::new([frame as f64 * 0.1]))?;
        rec.log(
            "/logs",
            &a::TextLog::new(format!("SDK recorded row {frame:02}"))
                .with_level(if frame % 3 == 0 { "WARN" } else { "INFO" }),
        )?;
        let pixels = (0..64 * 48)
            .flat_map(|i| {
                if i % 64 < 32 {
                    [240, 30, 20]
                } else {
                    [20, 220, frame as u8 * 10]
                }
            })
            .collect::<Vec<_>>();
        rec.log("/camera/rgb", &a::Image::from_rgb24(pixels, [64, 48]))?;
    }
    rec.flush_blocking()?;
    let mut result = data.take();
    let (bp, storage) = RecordingStreamBuilder::new("recorded_blueprint_feature")
        .blueprint()
        .memory()?;
    bp.set_time_sequence("blueprint", 1);
    for (id, class, name, origin, queries) in [
        (
            2,
            "3D",
            "World view",
            "/world",
            if depth {
                vec![
                    "+ /world/shared",
                    "+ /world/boxes",
                    "+ /world/depth_camera/**",
                ]
            } else {
                vec!["+ /world/shared", "+ /world/boxes"]
            },
        ),
        (
            3,
            "3D",
            "Rotated view",
            "/world/rotated",
            vec!["+ /world/shared"],
        ),
        (4, "2D", "Camera", "/camera", vec!["+ /camera/**"]),
        (5, "TimeSeries", "Speed", "/values", vec!["+ /values/**"]),
        (6, "TextLog", "Recorded logs", "/logs", vec!["+ /logs"]),
        (7, "Map", "Later map", "/", vec!["+ /**"]),
    ] {
        bp.log(
            view(id),
            &b::ViewBlueprint::new(class)
                .with_display_name(name)
                .with_space_origin(origin),
        )?;
        bp.log(
            view(id).join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new(queries),
        )?;
    }
    if depth {
        bp.log(
            view(8),
            &b::ViewBlueprint::new("TextDocument")
                .with_display_name("Source documents")
                .with_space_origin("/documents"),
        )?;
        bp.log(
            view(8).join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new(["+ /documents/**"]),
        )?;
    }
    for (id, color) in [
        (2, Color::from_rgb(8, 18, 30)),
        (3, Color::from_rgb(35, 8, 20)),
    ] {
        bp.log(
            view(id).join(&EntityPath::from("Background")),
            &b::Background::new(bc::BackgroundKind::SolidColor).with_color(color),
        )?;
        bp.log(
            view(id).join(&EntityPath::from("LineGrid3D")),
            &b::LineGrid3D::new()
                .with_visible(id == 2)
                .with_color(Color::from_rgb(90, 100, 110)),
        )?;
    }
    bp.log(
        view(2).join(&EntityPath::from("VisibleTimeRanges")),
        &b::VisibleTimeRanges::new([e::VisibleTimeRange {
            timeline: "frame".into(),
            range: e::TimeRange {
                start: e::TimeRangeBoundary::CursorRelative((if depth { -18 } else { -6 }).into()),
                end: e::TimeRangeBoundary::CursorRelative(0.into()),
            },
        }]),
    )?;
    bp.log(
        view(5).join(&EntityPath::from("TimeAxis")),
        &b::TimeAxis::new().with_view_range(e::TimeRange {
            start: e::TimeRangeBoundary::Absolute(3.into()),
            end: e::TimeRangeBoundary::Absolute(17.into()),
        }),
    )?;
    bp.log(
        container(10),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents([&container(11), &container(12)])
            .with_col_shares([3., 2.]),
    )?;
    bp.log(
        container(11),
        &b::ContainerBlueprint::new(bc::ContainerKind::Grid)
            .with_contents([&view(2), &view(3)])
            .with_col_shares([3., 2.])
            .with_row_shares([1.])
            .with_grid_columns(2),
    )?;
    bp.log(
        container(12),
        &b::ContainerBlueprint::new(bc::ContainerKind::Vertical)
            .with_contents([&view(4), &container(13)])
            .with_row_shares([2., 3.]),
    )?;
    let tab_contents = if depth {
        vec![view(5), view(6), view(7), view(8)]
    } else {
        vec![view(5), view(6), view(7)]
    };
    bp.log(
        container(13),
        &b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
            .with_contents(&tab_contents)
            .with_active_tab(&view(5)),
    )?;
    bp.log(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false)
            .with_auto_views(false),
    )?;
    if overrides {
        bp.log(
            view(3).join(&EntityPath::from("SpatialInformation")),
            &b::SpatialInformation::new("robot_frame"),
        )?;
        let parent = view(2).join(&EntityPath::from(
            "ViewContents/overrides/world/visualizers",
        ));
        bp.log(
            parent.clone(),
            &b::EntityBehavior::new()
                .with_visible(false)
                .with_interactive(false),
        )?;
        bp.log(
            parent.clone(),
            &b::VisibleTimeRanges::new([e::VisibleTimeRange {
                timeline: "frame".into(),
                range: e::TimeRange {
                    start: e::TimeRangeBoundary::CursorRelative((-100).into()),
                    end: e::TimeRangeBoundary::CursorRelative(0.into()),
                },
            }]),
        )?;
        let point = view(2).join(&EntityPath::from(
            "ViewContents/overrides/world/shared/visualizers",
        ));
        bp.log(point.clone(), &b::EntityBehavior::new().with_visible(true))?;
        bp.log(
            point.clone(),
            &b::VisibleTimeRanges::new([e::VisibleTimeRange {
                timeline: "frame".into(),
                range: e::TimeRange {
                    start: e::TimeRangeBoundary::CursorRelative((-2).into()),
                    end: e::TimeRangeBoundary::CursorRelative(0.into()),
                },
            }]),
        )?;
    }
    bp.flush_blocking()?;
    let blue = storage.take();
    let id = blue[0].store_id().clone();
    result.extend(blue);
    result.push(LogMsg::BlueprintActivationCommand(
        BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    ));
    Ok(result)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn sdk_entity_visibility_inherits_but_time_ranges_are_per_entity() -> Result<()> {
        let mut hub = crate::StoreHub::default();
        for message in messages_with_entity_overrides()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let model = hub.recorded_blueprint(&store)?.unwrap();
        let subscribed = model.views.keys().copied().collect();
        let plan = hub
            .recorded_view_plan(
                &store,
                "frame",
                15,
                &subscribed,
                &super::super::ViewState::default(),
            )?
            .unwrap();
        let world = plan
            .views
            .values()
            .find(|view| view.view.name == "World view")
            .unwrap();
        assert_eq!(
            world.members,
            std::collections::BTreeSet::from(["/world/shared".to_owned()])
        );
        assert_eq!(world.entity_ranges["/world/shared"], Some([13, 15]));
        assert!(!world.interactive["/world/shared"]);
        assert_eq!(
            world
                .view
                .entity_behavior(&EntityPath::from("/world/boxes"))?,
            (false, false)
        );
        let rotated = plan
            .views
            .values()
            .find(|view| view.view.name == "Rotated view")
            .unwrap();
        assert!(rotated.interactive["/world/shared"]);
        assert_eq!(rotated.entity_ranges["/world/shared"], None);
        Ok(())
    }
    #[test]
    fn source_plan_resolves_current_origins_memberships_windows_and_tabs() -> Result<()> {
        let mut hub = crate::StoreHub::default();
        for msg in messages()? {
            hub.ingest(&msg)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let model = hub.recorded_blueprint(&store)?.unwrap();
        let ids = model.views.keys().copied().collect();
        let plan = hub
            .recorded_view_plan(
                &store,
                "frame",
                15,
                &ids,
                &super::super::ViewState::default(),
            )?
            .unwrap();
        let primary = plan
            .views
            .values()
            .find(|v| v.view.name == "World view")
            .unwrap();
        assert_eq!(primary.accumulation, Some([9, 15]));
        assert_eq!(primary.members.len(), 2);
        assert!((primary.origin.as_ref().unwrap().view_from_root[9] + 11.5).abs() < 1e-6);
        let secondary = plan
            .views
            .values()
            .find(|v| v.view.name == "Rotated view")
            .unwrap();
        assert_eq!(secondary.members.len(), 1);
        assert!(secondary.members.contains("/world/shared"));
        assert_ne!(
            secondary.origin.as_ref().unwrap().view_from_root,
            primary.origin.as_ref().unwrap().view_from_root
        );
        let next = hub
            .recorded_view_plan(
                &store,
                "frame",
                16,
                &ids,
                &super::super::ViewState::default(),
            )?
            .unwrap();
        assert_ne!(
            next.views[&primary.view.id]
                .origin
                .as_ref()
                .unwrap()
                .view_from_root[9],
            primary.origin.as_ref().unwrap().view_from_root[9]
        );
        let camera = plan
            .views
            .values()
            .find(|v| v.view.name == "Camera")
            .unwrap();
        let image = camera.pixel_from_source["/camera/rgb"];
        for (actual, wanted) in image.iter().zip([1., 0., 0., 1., 0., 0.]) {
            assert!((actual - wanted).abs() < 1e-6);
        }
        let shifted = camera.pixel_from_source["/camera/shift/rgb"];
        for (actual, wanted) in shifted.iter().zip([0., 1., -1., 0., 8., 6.]) {
            assert!((actual - wanted).abs() < 1e-5);
        }
        let inverse =
            hub.image_affine_to_origin(&store, "frame", 15, "/camera/shift", "/camera/rgb", None)?;
        for (actual, wanted) in inverse.iter().zip([0., -1., 1., 0., -6., 8.]) {
            assert!((actual - wanted).abs() < 1e-5);
        }
        let plot = plan
            .views
            .values()
            .find(|v| v.view.name == "Speed")
            .unwrap();
        assert_eq!(plot.window, Some([3, 17]));
        assert!(!plan.extraction_paths.contains("/excluded"));
        let wire = plan.wire(&std::collections::BTreeMap::new())?;
        let inactive = wire["views"]
            .as_array()
            .unwrap()
            .iter()
            .find(|view| view["name"] == "Recorded logs")
            .unwrap();
        assert_eq!(
            inactive["visible"], true,
            "Inactive authored tab must remain selectable"
        );
        assert_eq!(
            inactive["subscribed"], false,
            "Inactive tab must not extract source data"
        );
        let mut state = super::super::ViewState::default();
        let tabs = model
            .containers
            .values()
            .find(|c| c.kind == super::super::ContainerKind::Tabs)
            .unwrap();
        state.active_tabs.insert(tabs.id, 1);
        let switched = hub
            .recorded_view_plan(&store, "frame", 15, &ids, &state)?
            .unwrap();
        assert!(switched.extraction_paths.contains("/logs"));
        assert!(!switched.extraction_paths.contains("/values/speed"));
        Ok(())
    }
}
