//! TransformAxes3D semantics from pinned re_view_spatial/transform_axes_3d.rs.
//! Geometry is immutable/local; each currently resolved frame has a separate draw matrix.
use crate::{
    pose_options::{Affine, GeometryOptions, compose},
    scheduled_forest::TransformForest,
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use re_tf::{TransformFrameIdHash, TransformResolutionCache};
use rerun_xr_protocol::lines::LineTile;

pub const ARCHETYPE: &str = "rerun.archetypes.TransformAxes3D";
#[derive(Clone, Debug, serde::Serialize)]
pub struct AxisFrame {
    pub root_from_axes: Affine,
    pub frame: String,
    pub source_instance: u32,
}
#[derive(Clone, Debug, serde::Serialize)]
pub struct AxesPresentation {
    pub axis_frames: Vec<AxisFrame>,
    pub source_frames: usize,
    pub axis_length: f32,
    pub axis_length_fallback: bool,
    pub axis_scene_fallback: bool,
    pub axis_fallback_scale: f32,
    pub show_frame: bool,
    pub diagnostics: Vec<String>,
}

fn resolve_frame(forest: &TransformForest, frame: TransformFrameIdHash) -> Result<Affine> {
    if let Some(info) = forest
        .root_from_frame(frame)
        .and_then(|value| forest.pinhole_tree_root_info(value.root))
    {
        let (_, root) = forest
            .transform_from_to(
                TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                std::iter::once(info.parent_tree_root),
                &|_| 1.,
            )
            .next()
            .context("Missing camera axes frame")?;
        return Ok((root?.target_from_source * info.parent_root_from_pinhole_root).to_cols_array());
    }
    let (_, resolved) = forest
        .transform_from_to(
            TransformFrameIdHash::from_entity_path(&EntityPath::root()),
            std::iter::once(frame),
            &|_| 1.,
        )
        .next()
        .context("Missing transform axes frame")?;
    Ok(resolved?.target_from_source.to_cols_array())
}
#[allow(clippy::too_many_arguments)]
pub(crate) fn presentation(
    db: &EntityDb,
    query: &LatestAtQuery,
    current: &LatestAtQuery,
    path: &EntityPath,
    forest: &TransformForest,
    cache: &TransformResolutionCache,
    options: Option<&GeometryOptions>,
) -> Result<Option<AxesPresentation>> {
    let length = a::TransformAxes3D::descriptor_axis_length().component;
    let show = a::TransformAxes3D::descriptor_show_frame().component;
    let values = db.latest_at(query, path, [length, show]);
    let explicit = values
        .component_batch::<c::AxisLength>(length)
        .and_then(|v| v.first().map(|v| v.0.0));
    let show_frame = values
        .component_batch::<c::ShowLabels>(show)
        .and_then(|v| v.first().map(|v| *v.0))
        .unwrap_or(false);
    if explicit.is_none() && values.component_batch::<c::ShowLabels>(show).is_none() {
        return Ok(None);
    }
    let plane = a::Pinhole::descriptor_image_plane_distance().component;
    let camera_fallback = db
        .latest_at(current, path, [plane])
        .component_batch::<c::ImagePlaneDistance>(plane)
        .and_then(|v| v.first().map(|v| v.0.0 * 0.5));
    let calibration = a::Pinhole::descriptor_image_from_camera().component;
    let camera_present = db
        .latest_at(current, path, [calibration])
        .component_batch_raw(calibration)
        .is_some_and(|values| !values.is_empty());
    let fallback = camera_fallback.unwrap_or(if camera_present { 0.15 } else { 0.3 });
    let axis_length = explicit.unwrap_or(fallback);
    ensure!(axis_length.is_finite(), "Non-finite transform axis length");
    if axis_length == 0. {
        return Ok(None);
    }
    let registry = cache.frame_id_registry();
    let own = crate::robotics::source_frame(db, current, path);
    let mut children = registry
        .iter_entities_with_child_frames()
        .find(|(entity, _)| **entity == path.hash())
        .map(|(_, frames)| frames.iter().copied().take(32769).collect::<Vec<_>>())
        .unwrap_or_default();
    ensure!(
        children.len() <= 32768,
        "Transform axes child-frame metadata exceeds admission"
    );
    // Native context resolves all historically registered child IDs at the
    // current cursor, including frames whose current owner has changed. It
    // silently excludes unresolved children before deciding to show the root.
    let mut resolved_children = std::collections::HashMap::new();
    children.retain(|frame| match resolve_frame(forest, *frame) {
        Ok(matrix) => {
            resolved_children.insert(*frame, matrix);
            true
        }
        Err(_) => false,
    });
    let mut frames = children.clone();
    let mut sorting_name_bytes = 0usize;
    for frame in &frames {
        if let Some(name) = registry.lookup_frame_id(*frame) {
            let count = name.0.as_str().encode_utf16().count();
            ensure!(
                count <= 16384,
                "Transform axes frame name exceeds admission"
            );
            sorting_name_bytes = sorting_name_bytes
                .checked_add(count * 2)
                .context("Axis sorting name bytes overflow")?;
            ensure!(
                sorting_name_bytes <= 1024 * 1024,
                "Transform axes frame names exceed admission"
            );
        }
    }
    frames.sort_by_key(|frame| {
        registry
            .lookup_frame_id(*frame)
            .map(|frame| frame.to_string())
            .unwrap_or_default()
    });
    frames.dedup();
    if children.len() >= 2
        && let Some(root) =
            forest.root_from_frame(TransformFrameIdHash::from_entity_path(&EntityPath::root()))
    {
        frames.push(root.root);
    }
    // Own-frame instances and declared child/root frames are distinct native
    // visualizer draws, even when their frame IDs happen to coincide.
    frames.insert(0, own);
    let mut axis_frames = Vec::new();
    let mut source_frames = 0usize;
    let mut frame_name_bytes = 0usize;
    let mut diagnostics = Vec::new();
    for (frame_index, frame) in frames.into_iter().enumerate() {
        let own_entry = frame_index == 0;
        let resolved = resolved_children
            .get(&frame)
            .copied()
            .map(Ok)
            .unwrap_or_else(|| resolve_frame(forest, frame));
        let matrix = match resolved {
            Ok(matrix) => matrix,
            Err(error) => {
                // Native axes suppress only an implicit entity-frame NoPath
                // when independently declared named transforms are drawable.
                let implicit_unconnected = own_entry
                    && !children.is_empty()
                    && own.as_entity_path_hash() == path.hash()
                    && error
                        .downcast_ref::<re_tf::TransformFromToError>()
                        .is_some_and(|error| {
                            matches!(
                                error,
                                re_tf::TransformFromToError::NoPathBetweenFrames { .. }
                            )
                        });
                if !implicit_unconnected {
                    diagnostics.push(error.to_string());
                }
                continue;
            }
        };
        let name = registry
            .lookup_frame_id(frame)
            .map(|frame| frame.to_string())
            .unwrap_or_else(|| path.to_string());
        ensure!(
            name.encode_utf16().count() <= 16384,
            "Transform axes frame name exceeds admission"
        );
        let poses = options
            .filter(|_| own_entry)
            .map(|options| options.instances(&path.to_string()))
            .unwrap_or(std::slice::from_ref(&crate::pose_options::IDENTITY));
        source_frames = source_frames
            .checked_add(poses.len())
            .context("Axis source count overflow")?;
        ensure!(
            source_frames <= 1_000_000,
            "Transform axes source frame count exceeds admission"
        );
        let maximum = options.map_or(32768, |options| options.max_instances.min(32768));
        for (instance, pose) in poses
            .iter()
            .take(maximum.saturating_sub(axis_frames.len()))
            .enumerate()
        {
            ensure!(
                axis_frames.len() < options.map_or(32768, |options| options.max_instances),
                "Transform axes frame admission exceeded"
            );
            let matrix = compose(&matrix, pose);
            ensure!(
                matrix
                    .iter()
                    .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
                "Invalid transform axes placement"
            );
            frame_name_bytes = frame_name_bytes
                .checked_add(name.encode_utf16().count() * 2)
                .context("Axis frame name bytes overflow")?;
            ensure!(
                frame_name_bytes <= 1024 * 1024,
                "Transform axes frame names exceed admission"
            );
            axis_frames.push(AxisFrame {
                root_from_axes: matrix,
                frame: name.clone(),
                source_instance: instance.try_into()?,
            });
        }
    }
    ensure!(
        !axis_frames.is_empty(),
        "No resolved transform axes frames: {}",
        diagnostics.join("; ")
    );
    if source_frames > axis_frames.len() {
        diagnostics.push(format!(
            "Transform axes frames reduced from {source_frames} to {} by instance admission",
            axis_frames.len()
        ));
    }
    Ok(Some(AxesPresentation {
        axis_frames,
        source_frames,
        axis_length,
        axis_length_fallback: explicit.is_none(),
        axis_scene_fallback: explicit.is_none() && camera_fallback.is_none(),
        axis_fallback_scale: if camera_present { 0.01 } else { 0.05 },
        show_frame,
        diagnostics,
    }))
}
pub fn tile(length: f32) -> Result<LineTile> {
    ensure!(
        length.is_finite() && length != 0.,
        "Invalid transform axes length"
    );
    Ok(LineTile {
        strips: (0..3)
            .map(|axis| {
                let mut end = [0.; 3];
                end[axis] = length;
                vec![[0.; 3], end]
            })
            .collect(),
        colours: vec![
            [255, 105, 129, 255],
            [0, 178, 102, 255],
            [122, 149, 255, 255],
        ],
        radius: 1.,
        screen_space: true,
        radii: None,
    })
}

impl crate::StoreHub {
    /// Placement-only refresh; the exact original length/show-frame row stays fixed.
    pub fn axes_placements_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        requests: &std::collections::BTreeMap<String, i64>,
        options: &GeometryOptions,
    ) -> Result<std::collections::BTreeMap<String, std::result::Result<AxesPresentation, String>>>
    {
        ensure!(
            requests.len() <= 65536,
            "Axes placement inventory exceeds bound"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown axes recording")?;
        let name = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown axes timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let current = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        Ok(requests
            .iter()
            .map(|(path, sample)| {
                let entity = EntityPath::from(path.as_str());
                let query = LatestAtQuery::new(name, *sample);
                let value = presentation(
                    &recording.db,
                    &query,
                    &current,
                    &entity,
                    &forest,
                    &recording.transforms,
                    Some(options),
                )
                .and_then(|value| value.context("Retained transform axes source cleared"))
                .map_err(|error| error.to_string());
                (path.clone(), value)
            })
            .collect())
    }
}

/// Explicit synthetic supplemental SDK recording; authentic robot evidence is not claimed.
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("spatial_parity_supplement").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RIGHT_HAND_Z_UP())?;
    rec.log_static(
        "/",
        &a::AnnotationContext::new([
            (
                7,
                "orange",
                re_sdk_types::encodings::Rgba32::from_rgb(240, 120, 30),
            ),
            (
                8,
                "teal",
                re_sdk_types::encodings::Rgba32::from_rgb(30, 180, 170),
            ),
        ]),
    )?;
    rec.set_time_sequence("frame", 0);
    rec.log("axes", &a::TransformAxes3D::new(1.).with_show_frame(true))?;
    rec.log("axes", &a::Transform3D::from_translation([1., 2., 3.]))?;
    rec.log(
        "axes",
        &a::LineStrips3D::new([vec![[-1., 0., 0.], [0., -1., 0.]]])
            .with_radii([c::Radius::new_scene_units(0.05)])
            .with_colors([0x64c832ffu32]),
    )?;

    rec.log(
        "solids",
        &a::Boxes3D::from_half_sizes([[1.; 3], [2., 1., 1.], [3., 1., 1.]])
            .with_centers([[0.; 3], [10., 0., 0.]])
            .with_class_ids([7, 8])
            .with_fill_mode(c::FillMode::Solid),
    )?;
    rec.log(
        "wires",
        &a::Boxes3D::from_half_sizes([[1.; 3], [2., 1., 1.], [3., 1., 1.]])
            .with_centers([[0.; 3], [10., 0., 0.]])
            .with_class_ids([7, 8])
            .with_radii([
                c::Radius::new_scene_units(0.1),
                c::Radius::new_ui_points(2.),
            ])
            .with_fill_mode(c::FillMode::MajorWireframe),
    )?;
    rec.log(
        "zero",
        &a::Boxes3D::from_half_sizes([[1.; 3]])
            .with_radii([c::Radius::new_ui_points(0.)])
            .with_fill_mode(c::FillMode::MajorWireframe),
    )?;
    rec.set_time_sequence("frame", 5);
    rec.log("axes", &a::Transform3D::from_translation([4., 2., 3.]))?;
    rec.set_time_sequence("frame", 10);
    rec.log("axes", &a::Clear::recursive())?;
    rec.set_time_sequence("frame", 20);
    rec.log("axes", &a::TransformAxes3D::new(-2.).with_show_frame(true))?;
    rec.log("axes", &a::Transform3D::from_translation([1., 2., 3.]))?;
    rec.set_time_sequence("frame", 30);
    rec.log(
        "fixture_clock",
        &a::TextDocument::new("Synthetic regression navigation endpoint; not sensor data"),
    )?;
    rec.flush_blocking()?;
    Ok(storage.take())
}
/// Two SDK-authored spatial views independently present the same original source data.
pub fn fixture_with_blueprint() -> Result<Vec<re_log_msg::LogMsg>> {
    use re_sdk_types::{
        blueprint::{archetypes as b, components as bc},
        encodings as e,
    };
    fn id(value: u8) -> e::Uuid {
        let mut bytes = [0; 16];
        bytes[6] = 0x40;
        bytes[8] = 0x80;
        bytes[15] = value;
        e::Uuid { bytes }
    }
    let mut messages = fixture()?;
    let (bp, storage) = re_sdk::RecordingStreamBuilder::new("spatial_parity_supplement")
        .blueprint()
        .memory()?;
    bp.set_time_sequence("blueprint", 1);
    let views = [
        EntityPath::from(format!("/view/{}", id(2))),
        EntityPath::from(format!("/view/{}", id(3))),
    ];
    for (index, view) in views.iter().enumerate() {
        bp.log(
            view.clone(),
            &b::ViewBlueprint::new("3D")
                .with_display_name(if index == 0 {
                    "Original axes and primitives"
                } else {
                    "Independent source view"
                })
                .with_space_origin("/"),
        )?;
        bp.log(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new(["+ /**"]),
        )?;
    }
    let container = EntityPath::from(format!("/container/{}", id(10)));
    bp.log(
        container.clone(),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents(views.iter())
            .with_col_shares([1., 1.]),
    )?;
    bp.log(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(id(10))
            .with_auto_layout(false)
            .with_auto_views(false),
    )?;
    bp.flush_blocking()?;
    let blueprint = storage.take();
    let blueprint_id = blueprint[0].store_id().clone();
    messages.extend(blueprint);
    messages.push(re_log_msg::LogMsg::BlueprintActivationCommand(
        re_log_msg::BlueprintActivationCommand {
            blueprint_id,
            make_active: true,
            make_default: true,
        },
    ));
    Ok(messages)
}

#[cfg(all(test, feature = "ros"))]
mod tests {
    use super::*;
    fn hub() -> Result<(crate::StoreHub, String)> {
        let mut hub = crate::StoreHub::default();
        for msg in fixture()? {
            hub.ingest(&msg)?;
        }
        let store = hub
            .recordings
            .keys()
            .find(|id| id.is_recording())
            .context("fixture store")?
            .to_string();
        Ok((hub, store))
    }
    #[test]
    fn parity_declared_child_frames_keep_native_own_instances_and_duplicate_root() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("axes_named_native").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("tf", &a::TransformAxes3D::new(1.).with_show_frame(true))?;
        // TF relationships are atomic mono-component rows (unlike primitive
        // instance components); each named child gets its own original row.
        for (frame, translation) in [("left", [1., 0., 0.]), ("right", [0., 2., 0.])] {
            rec.log(
                "tf",
                &a::Transform3D::from_translation(translation)
                    .with_child_frame(frame)
                    .with_parent_frame("tf#/"),
            )?;
        }
        rec.log("tf", &a::CoordinateFrame::new("tf#/"))?;
        rec.set_time_sequence("frame", 5);
        rec.log(
            "replacement",
            &a::Transform3D::from_translation([3., 0., 0.])
                .with_child_frame("left")
                .with_parent_frame("tf#/"),
        )?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let mut options = GeometryOptions {
            canonical_placements: true,
            canonical_meshes: true,
            ..Default::default()
        };
        let mut first = crate::pose_options::IDENTITY;
        first[9] = 10.;
        let mut second = first;
        second[9] = 20.;
        options.poses.insert("/tf".into(), vec![first, second]);
        let values = hub.auxiliary_at_with_options(
            &store,
            "frame",
            0,
            &Default::default(),
            10,
            2,
            &options,
        )?;
        let axes = values
            .iter()
            .find(|v| v.archetypes.iter().any(|name| name == ARCHETYPE) && v.lines.is_some())
            .context("named axes")?;
        let metadata = axes.provenance.as_ref().unwrap();
        let frames = metadata["axis_frames"].as_array().unwrap();
        assert_eq!(
            frames.len(),
            5,
            "native own poses + two child frames + separate root draw: {metadata}"
        );
        assert_eq!(
            frames
                .iter()
                .map(|f| f["frame"].as_str().unwrap())
                .collect::<Vec<_>>(),
            ["tf#/", "tf#/", "left", "right", "tf#/"]
        );
        assert_eq!(
            frames
                .iter()
                .map(|f| f["root_from_axes"][9].as_f64().unwrap())
                .collect::<Vec<_>>(),
            [10., 20., 1., 0., 0.]
        );
        assert_eq!(frames[3]["root_from_axes"][10], 2.);
        assert_eq!(frames[1]["source_instance"], 1);
        assert_eq!(frames[2]["source_instance"], 0);
        let later = hub.auxiliary_at_with_options(
            &store,
            "frame",
            6,
            &Default::default(),
            10,
            2,
            &options,
        )?;
        let later = later
            .iter()
            .find(|v| {
                v.path == "/tf"
                    && v.archetypes.iter().any(|name| name == ARCHETYPE)
                    && v.lines.is_some()
            })
            .context("historically declared child axes")?;
        let later = later.provenance.as_ref().unwrap();
        assert_eq!(
            later["axis_frames"].as_array().unwrap().len(),
            5,
            "native original declaration retains a child whose current transform owner changed"
        );
        assert_eq!(later["axis_frames"][2]["frame"], "left");
        assert_eq!(later["axis_frames"][2]["root_from_axes"][9], 3.);
        Ok(())
    }
    #[test]
    fn parity_zero_axis_angle_does_not_apply_native_quaternion_twice() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("zero_axis_native").memory()?;
        rec.set_time_sequence("frame", 0);
        for (path, fill) in [
            ("wire", c::FillMode::MajorWireframe),
            ("solid", c::FillMode::Solid),
        ] {
            rec.log(
                path,
                &a::Boxes3D::from_half_sizes([[2., 1., 1.]])
                    .with_quaternions([[
                        0.,
                        0.,
                        std::f32::consts::FRAC_1_SQRT_2,
                        std::f32::consts::FRAC_1_SQRT_2,
                    ]])
                    .with_rotation_axis_angles([c::RotationAxisAngle::new(
                        [1., 0., 0.],
                        re_sdk_types::encodings::Angle { radians: 0. },
                    )])
                    .with_fill_mode(fill),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let options = GeometryOptions {
            canonical_meshes: true,
            canonical_placements: true,
            ..Default::default()
        };
        for canonical in [false, true] {
            let values = if canonical {
                hub.auxiliary_at_with_options(
                    &store,
                    "frame",
                    0,
                    &Default::default(),
                    10,
                    2,
                    &options,
                )?
            } else {
                hub.auxiliary_at(&store, "frame", 0, &Default::default())?
            };
            let wire = values
                .iter()
                .find(|v| v.path == "/wire" && v.lines.is_some())
                .context("rotated wire")?
                .lines
                .as_ref()
                .unwrap();
            let max_x = wire
                .strips
                .iter()
                .flatten()
                .map(|p| p[0].abs())
                .fold(0f32, f32::max);
            let max_y = wire
                .strips
                .iter()
                .flatten()
                .map(|p| p[1].abs())
                .fold(0f32, f32::max);
            assert!(
                (max_x - 1.).abs() < 1e-5 && (max_y - 2.).abs() < 1e-5,
                "zero axis angle must preserve one 90-degree quaternion: {max_x},{max_y}"
            );
            let solid = values
                .iter()
                .filter(|v| v.path == "/solid")
                .flat_map(|v| &v.instances)
                .flat_map(|tile| &tile.instances)
                .next()
                .context("rotated solid")?;
            assert!(
                (solid.pose.quaternion[2].abs() - std::f32::consts::FRAC_1_SQRT_2).abs() < 1e-5
            );
            assert!(
                (solid.pose.quaternion[3].abs() - std::f32::consts::FRAC_1_SQRT_2).abs() < 1e-5
            );
            assert!((solid.pose.quaternion[2] * solid.pose.quaternion[3] - 0.5).abs() < 1e-5);
        }
        Ok(())
    }
    #[test]
    fn parity_axis_payload_matches_independent_python_legacy_bytes_and_rejects_bad_lengths()
    -> Result<()> {
        let reference: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/spatial-parity.json"
        ))?;
        for length in [1., -2.] {
            let name = format!("axes_{length:.1}");
            let case = reference["cases"]
                .as_array()
                .unwrap()
                .iter()
                .find(|case| case["name"] == name)
                .unwrap();
            let text = case["frame_hex"].as_str().unwrap();
            let frame = (0..text.len())
                .step_by(2)
                .map(|index| u8::from_str_radix(&text[index..index + 2], 16))
                .collect::<std::result::Result<Vec<_>, _>>()?;
            assert_eq!(tile(length)?.encode()?, frame[24..]);
        }
        assert!(tile(0.).is_err());
        assert!(tile(f32::NAN).is_err());
        Ok(())
    }
    #[test]
    fn parity_axes_original_local_bytes_current_frames_clear_reverse_labels_and_visibility()
    -> Result<()> {
        let (mut hub, store) = hub()?;
        let options = GeometryOptions {
            canonical_meshes: true,
            canonical_placements: true,
            ..Default::default()
        };
        let mut original = None;
        for time in [0, 6, 12, 24, 30, 6, 0] {
            let values = hub.auxiliary_at_with_options(
                &store,
                "frame",
                time,
                &Default::default(),
                10,
                2,
                &options,
            )?;
            let axes = values.iter().find(|value| {
                value.path == "/axes"
                    && value.archetypes.iter().any(|name| name == ARCHETYPE)
                    && value.lines.is_some()
            });
            if time == 12 {
                assert!(axes.is_none());
                continue;
            }
            let axes = axes.context("present axes")?;
            let tile = axes.lines.as_ref().unwrap();
            assert_eq!(
                tile.colours,
                [
                    [255, 105, 129, 255],
                    [0, 178, 102, 255],
                    [122, 149, 255, 255]
                ]
            );
            assert_eq!(tile.radius, 1.);
            assert!(tile.screen_space);
            let len = if time >= 20 { -2. } else { 1. };
            assert_eq!(
                tile.strips,
                vec![
                    vec![[0.; 3], [len, 0., 0.]],
                    vec![[0.; 3], [0., len, 0.]],
                    vec![[0.; 3], [0., 0., len]]
                ]
            );
            if time < 20 {
                let bytes = tile.encode()?;
                if let Some(before) = &original {
                    assert_eq!(&bytes, before);
                } else {
                    original = Some(bytes);
                }
            }
            let metadata = axes.provenance.as_ref().unwrap();
            assert_eq!(
                metadata["axis_frames"][0]["root_from_axes"][9]
                    .as_f64()
                    .unwrap(),
                if time == 6 { 4. } else { 1. }
            );
            let labels =
                hub.labels_at_with_options(&store, "frame", time, None, 10, 200, &options)?;
            assert!(
                labels
                    .entities
                    .iter()
                    .any(|entity| entity.path == "/axes" && !entity.labels.is_empty())
            );
        }
        let hidden = GeometryOptions {
            visible_paths: Some(Default::default()),
            ..options
        };
        assert!(
            hub.auxiliary_at_with_options(&store, "frame", 0, &Default::default(), 10, 2, &hidden)?
                .is_empty()
        );
        Ok(())
    }
    #[test]
    fn parity_native_box_component_broadcast_annotation_colors_and_zero_outlines() -> Result<()> {
        let (mut hub, store) = hub()?;
        for options in [
            None,
            Some(GeometryOptions {
                canonical_meshes: true,
                canonical_placements: true,
                ..Default::default()
            }),
        ] {
            let values = if let Some(options) = options {
                hub.auxiliary_at_with_options(
                    &store,
                    "frame",
                    0,
                    &Default::default(),
                    10,
                    2,
                    &options,
                )?
            } else {
                hub.auxiliary_at(&store, "frame", 0, &Default::default())?
            };
            assert!(
                values.iter().all(|value| value.reason.is_none()),
                "{:?}",
                values
                    .iter()
                    .filter_map(|value| value.reason.as_ref())
                    .collect::<Vec<_>>()
            );
            let solids = values
                .iter()
                .filter(|value| value.path == "/solids")
                .flat_map(|value| value.instances.iter())
                .flat_map(|tile| tile.instances.iter())
                .collect::<Vec<_>>();
            assert_eq!(solids.len(), 3);
            assert_eq!(solids[2].pose.position, [10., 0., 0.]);
            assert_eq!(solids[0].rgba, [240, 120, 30, 255]);
            assert_eq!(solids[1].rgba, [30, 180, 170, 255]);
            assert_eq!(solids[2].rgba, [30, 180, 170, 255]);
            let wires = values
                .iter()
                .filter(|value| value.path == "/wires")
                .filter_map(|value| value.lines.as_ref())
                .collect::<Vec<_>>();
            assert_eq!(
                wires.iter().map(|tile| tile.strips.len()).sum::<usize>(),
                36
            );
            assert!(
                wires
                    .iter()
                    .flat_map(|tile| &tile.colours)
                    .all(|color| *color == [240, 120, 30, 255] || *color == [30, 180, 170, 255])
            );
            for tile in wires {
                assert_eq!(LineTile::decode_version(&tile.encode_minor1()?, 1)?, *tile);
            }
            let zero = values
                .iter()
                .find(|value| value.path == "/zero" && value.lines.is_some())
                .unwrap()
                .lines
                .as_ref()
                .unwrap();
            assert!(!zero.legacy_compatible());
            assert!(
                matches!(&zero.radii,Some(rerun_xr_protocol::lines::LineRadii::Strips(values)) if values.iter().all(|value|*value==0.))
            );
        }
        Ok(())
    }
}
