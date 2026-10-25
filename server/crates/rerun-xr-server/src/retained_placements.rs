//! Placement-only refresh of canonical retained scene parts. Run inside the existing candidate
//! transaction, then perform aggregate validation before acknowledging the dirty transform key.
use super::*;
pub(crate) mod primitives;
use rerun_xr_ingest::{
    blueprint::ViewPlan,
    pose_options::{Affine, compose},
};
use std::collections::{BTreeMap, BTreeSet};

pub struct Refresh {
    /// Original immutable blob IDs, source sample times and original lifetimes are preserved.
    pub parts: Vec<Value>,
    pub blobs: crate::shared_blob::BlobMap,
    pub pinholes: Vec<Value>,
    /// These parts must be hidden/diagnosed for this epoch; never display a stale valid pose.
    /// Keep their canonical immutable raw data separately to allow recovery at a later valid TF.
    pub invalid: Vec<(Value, String)>,
    /// World-baked parts need their explicit class-specific canonicalization hook. They were
    /// not transformed with an inverse-old-pose delta and must not be advertised as refreshed.
    pub needs_class_hook: BTreeSet<(u32, u32)>,
}
fn kind(part: &Value) -> &str {
    part["params"]["retained_kind"]
        .as_str()
        .or_else(|| part["kind"].as_str())
        .unwrap_or("")
}
fn affine(value: &Value) -> Result<Affine> {
    let a = value
        .as_array()
        .context("Missing canonical affine decomposition")?;
    ensure!(a.len() == 12, "Invalid canonical affine length");
    let mut result = [0.; 12];
    for (out, input) in result.iter_mut().zip(a) {
        *out = input.as_f64().context("Invalid canonical affine value")?;
        ensure!(
            out.is_finite() && out.abs() <= f32::MAX as f64,
            "Invalid canonical affine precision"
        );
    }
    Ok(result)
}

#[allow(clippy::too_many_arguments)]
pub fn refresh(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    parts: &[Value],
    views: Option<&ViewPlan>,
    poses: &pose_session::Plan,
    blobs: &crate::shared_blob::BlobMap,
) -> Result<Refresh> {
    ensure!(
        parts.len() <= 65536,
        "Retained placement part count exceeds bound"
    );
    let mut prepared_blobs = crate::shared_blob::BlobMap::new();
    let prepared_parts = primitives::prepare(
        hub,
        store,
        timeline,
        cursor,
        parts,
        poses,
        &mut prepared_blobs,
    )?;
    let axes_requests = prepared_parts
        .iter()
        .filter(|part| {
            kind(part) == "lines"
                && part["params"]["archetypes"]
                    .as_array()
                    .is_some_and(|values| {
                        values
                            .iter()
                            .any(|value| value == rerun_xr_ingest::axes::ARCHETYPE)
                    })
        })
        .map(|part| {
            Ok((
                part["params"]["entity_path"]
                    .as_str()
                    .context("Missing axes source")?
                    .to_owned(),
                part["params"]["sample_t"]
                    .as_i64()
                    .context("Missing axes source sample")?,
            ))
        })
        .collect::<Result<BTreeMap<_, _>>>()?;
    let axes = if axes_requests.is_empty() {
        BTreeMap::new()
    } else {
        hub.axes_placements_at(store, timeline, cursor, &axes_requests, &poses.options)?
    };
    let parts = prepared_parts.as_slice();
    let paths = parts
        .iter()
        .filter_map(|part| part["params"]["entity_path"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    let placements = hub
        .spatial_placements_at(store, timeline, cursor, &paths)?
        .into_iter()
        .map(|p| (p.path.clone(), p))
        .collect::<BTreeMap<_, _>>();
    let depth_paths = parts
        .iter()
        .filter(|part| kind(part) == "depth" || part["params"]["role"] == "pinhole_frustum")
        .filter_map(|part| part["params"]["entity_path"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    let cameras = if depth_paths.is_empty() {
        BTreeMap::new()
    } else {
        hub.camera_placements_at(store, timeline, cursor, &depth_paths)?
            .into_iter()
            .map(|camera| (camera.path.clone(), camera))
            .collect::<BTreeMap<_, _>>()
    };
    let image_requests = parts
        .iter()
        .filter(|part| matches!(kind(part), "image" | "depth_panel"))
        .map(|part| -> Result<_> {
            let path = part["params"]["entity_path"]
                .as_str()
                .context("Missing retained image source")?;
            let resolution = part["params"]["source_resolution"]
                .as_array()
                .context("Missing retained image dimensions")?;
            ensure!(resolution.len() == 2, "Invalid retained image dimensions");
            Ok(rerun_xr_ingest::images::ImagePlacementRequest {
                path: path.into(),
                source_resolution: [
                    resolution[0]
                        .as_u64()
                        .context("Invalid source image width")?
                        .try_into()?,
                    resolution[1]
                        .as_u64()
                        .context("Invalid source image height")?
                        .try_into()?,
                ],
                first_pose: *poses.options.first(path),
                apply_pose: poses.options.poses.contains_key(path),
            })
        })
        .collect::<Result<Vec<_>>>()?;
    let images = if image_requests.is_empty() {
        BTreeMap::new()
    } else {
        hub.image_placements_at(store, timeline, cursor, &image_requests)?
            .into_iter()
            .map(|image| (image.path.clone(), image))
            .collect::<BTreeMap<_, _>>()
    };
    let overlay_paths = parts
        .iter()
        .flat_map(|part| {
            part["params"]["overlay_layers"]
                .as_array()
                .into_iter()
                .flatten()
        })
        .filter_map(|layer| {
            layer["path"]
                .as_str()
                .or_else(|| layer["entity_path"].as_str())
                .map(str::to_owned)
        })
        .collect::<BTreeSet<_>>();
    let overlays = if overlay_paths.is_empty() {
        BTreeMap::new()
    } else {
        hub.overlay_placements_at(store, timeline, cursor, &overlay_paths)?
            .into_iter()
            .map(|placement| (placement.path.clone(), placement))
            .collect::<BTreeMap<_, _>>()
    };
    let mut result = Refresh {
        parts: Vec::new(),
        blobs: prepared_blobs,
        pinholes: Vec::new(),
        invalid: Vec::new(),
        needs_class_hook: BTreeSet::new(),
    };
    for original in parts {
        let view = original["view_id"]
            .as_u64()
            .context("Missing retained view")?
            .try_into()?;
        let entity = original["entity_idx"]
            .as_u64()
            .context("Missing retained source")?
            .try_into()?;
        let path = original["params"]["entity_path"]
            .as_str()
            .unwrap_or_default();
        let canonical = original["params"]["root_from_geometry"].is_array()
            || original["params"]["mesh_draws"]
                .as_array()
                .is_some_and(|draws| {
                    draws.iter().any(|draw| {
                        draw["source_geometry_from_mesh"].is_array()
                            || draw["geometry_from_mesh"].is_array()
                    })
                });
        if let Some(reason) = original["params"]["placement_blocked"].as_str() {
            result.invalid.push((original.clone(), reason.to_owned()));
            continue;
        }
        let mut part = original.clone();
        super::placement_session::restore(&mut part);

        if let Some(plan) = views
            && let Some(view_plan) = plan.views.get(&view)
        {
            if let Some(reason) = &view_plan.reason {
                result.invalid.push((original.clone(), reason.clone()));
                continue;
            }
            if let Some(origin) = &view_plan.origin {
                part["params"]["view_from_root"] = json!(origin.view_from_root);
                part["params"]["view_coordinates"] = json!(origin.coordinates);
            }
        }
        if kind(&part) == "lines"
            && let Some(value) = axes.get(path)
            && part["params"]["archetypes"]
                .as_array()
                .is_some_and(|values| {
                    values
                        .iter()
                        .any(|value| value == rerun_xr_ingest::axes::ARCHETYPE)
                })
        {
            let value = match value {
                Ok(value) => value,
                Err(reason) => {
                    result.invalid.push((original.clone(), reason.clone()));
                    continue;
                }
            };
            part["params"]["provenance"] = serde_json::to_value(value)?;
            part["params"]["primitive_counts"] =
                json!([value.source_frames, value.axis_frames.len()]);
            if let Some(draws) = part["params"]["axes_draws"].as_array_mut() {
                for draw in draws {
                    draw["presentation"] = serde_json::to_value(value)?;
                }
            }
            part["params"]["transform_time"] = json!(cursor);
            result.parts.push(part);
            continue;
        }
        if let Some(layers) = part["params"]["overlay_layers"].as_array_mut() {
            for layer in layers {
                let Some(path) = layer["path"]
                    .as_str()
                    .or_else(|| layer["entity_path"].as_str())
                else {
                    continue;
                };
                let Some(placement) = overlays.get(path) else {
                    continue;
                };
                if let Some(affine) = placement.image_from_pixel {
                    layer["image_from_pixel"] = json!(affine);
                    layer["placement_valid"] = json!(true);
                    if let Some(original) = layer
                        .as_object_mut()
                        .and_then(|layer| layer.remove("placement_reason_original"))
                    {
                        layer["reason"] = original;
                    }
                } else {
                    if layer.get("placement_reason_original").is_none() {
                        layer["placement_reason_original"] = layer["reason"].clone();
                    }
                    layer["placement_valid"] = json!(false);
                    layer["reason"] = json!(placement.reason);
                }
            }
        }
        if matches!(
            part["kind"].as_str(),
            Some("image_overlay" | "image_overlay_panel")
        ) {
            let layers = part["params"]["overlay_layers"].as_array();
            if layers.is_some_and(|layers| {
                !layers.is_empty() && layers.iter().all(|layer| layer["placement_valid"] == false)
            }) {
                result.invalid.push((original.clone(),"All retained overlay placements are invalid; inspect source transform dependencies".into()));
                continue;
            }
            super::image_session::retained_canvas(&mut part["params"])?;
            part["params"]["transform_time"] = json!(cursor);
            result.parts.push(part);
            continue;
        }
        if part["kind"] == "labels" {
            let request = rerun_xr_ingest::labels::LabelSampleRequest {
                path: path.into(),
                source_kind: part["params"]["source_kind"]
                    .as_str()
                    .context("Retained label source binding missing")?
                    .into(),
                sample_time: part["params"]["sample_time"]
                    .as_i64()
                    .context("Retained label geometry time missing")?,
                content_sample_time: part["params"]["content_sample_time"]
                    .as_i64()
                    .context("Retained label content time missing")?,
            };
            let limit = part["labels"]
                .as_array()
                .map_or(1, |labels| labels.len().max(1));
            let labels =
                hub.labels_at_sample(store, timeline, cursor, &request, limit, &poses.options)?;
            part["params"]["reduced_candidates"] = json!(labels.reduced_candidates);
            part["params"]["truncated_text"] = json!(labels.truncated_text);
            part["params"]["reduced_diagnostics"] = json!(labels.reduced_diagnostics);
            if let Some(labels) = labels.entities.into_iter().next() {
                part["labels"] = serde_json::to_value(labels.labels)?;
                part["params"]["reason"] = json!(labels.reason);
            } else {
                part["labels"] = json!([]);
            }
            part["params"]["transform_time"] = json!(cursor);
            result.parts.push(part);
            continue;
        }
        if matches!(part["kind"].as_str(), Some("image" | "depth_panel")) {
            let image = images
                .get(path)
                .context("Missing retained image placement")?;
            // Match ordinary source extraction: a nonplanar image-space frame
            // keeps its raw 2D panel at identity with an explicit diagnostic. It
            // must never keep the previous valid affine or its old 3D plane.
            let affine = image.image_from_pixel.unwrap_or([1., 0., 0., 1., 0., 0.]);
            {
                part["params"]["image_from_pixel"] = json!(affine);
                if let Some(layers) = part["params"]["image_layers"].as_array_mut() {
                    for layer in layers {
                        layer["image_from_pixel"] = json!(affine);
                    }
                }
            }
            if let Some(plane) = image.image_plane {
                part["params"]["image_plane"] = json!(plane);
                part["params"]["camera_path"] = json!(image.camera_path);
            } else if let Some(parameters) = part["params"].as_object_mut() {
                parameters.remove("image_plane");
                parameters.remove("camera_path");
            }
            if part["params"].get("placement_data_reason").is_none() {
                part["params"]["placement_data_reason"] = part["params"]["reason"].clone();
            }
            let data = part["params"]["placement_data_reason"].as_str();
            part["params"]["reason"] = json!(match (data, image.reason.as_deref()) {
                (Some(a), Some(b)) if a != b => Some(format!("{a}; {b}")),
                (Some(a), _) => Some(a.to_owned()),
                (_, Some(b)) => Some(b.to_owned()),
                _ => None,
            });
            part["params"]["transform_time"] = json!(cursor);
            result.parts.push(part);
            continue;
        }
        if part["params"]["role"] == "pinhole_frustum" {
            let camera = cameras
                .get(path)
                .context("Missing retained pinhole query")?;
            if let Some(projection) = &camera.projection {
                let id = part["blob_ids"][0]
                    .as_u64()
                    .context("Missing retained frustum resource")?;
                let frame = blobs
                    .get(&id)
                    .context("Retained frustum resource evicted before placement refresh")?;
                let old = rerun_xr_protocol::lines::LineTile::decode(&frame[24..])?;
                let (tile, root) = super::placement_session::frustum(&old, projection)?;
                let payload = tile.encode()?;
                let id = blob_id(*b"LINE", &payload);
                let frame = Header {
                    fourcc: *b"LINE",
                    minor: 0,
                    flags: 0,
                    blob_id: id,
                    entity_idx: entity,
                    payload_len: payload.len() as u32,
                }
                .encode(&payload)?;
                result.blobs.insert(id, frame);
                part["blob_ids"] = json!([id]);
                part["params"]["root_from_geometry"] = json!(root);
                part["params"]["transform_time"] = json!(cursor);
                result.parts.push(part);
            } else {
                result.invalid.push((
                    original.clone(),
                    camera
                        .reason
                        .clone()
                        .unwrap_or_else(|| "Invalid retained pinhole".into()),
                ));
            }
            continue;
        }
        if part["kind"] == "depth" {
            let camera = cameras
                .get(path)
                .context("Missing retained depth camera query")?;
            if let Some(projection) = &camera.projection {
                let id = part["blob_ids"]
                    .as_array()
                    .and_then(|ids| ids.first())
                    .and_then(Value::as_u64)
                    .context("Missing retained depth resource")?;
                let frame = blobs
                    .get(&id)
                    .context("Retained depth resource was evicted before placement refresh")?;
                super::placement_session::depth(&mut part["params"], projection, frame)?;
                part["params"]["transform_time"] = json!(cursor);
                result.parts.push(part);
            } else {
                result.invalid.push((
                    original.clone(),
                    camera
                        .reason
                        .clone()
                        .unwrap_or_else(|| "Invalid retained depth calibration".into()),
                ));
            }
            continue;
        }
        if matches!(part["kind"].as_str(), Some("grid_map" | "voxel_grid")) && canonical {
            let placement = placements
                .get(path)
                .context("Missing retained grid placement")?;
            if let Some(world) = placement.root_from_geometry {
                super::placement_session::grid(
                    &mut part["params"],
                    &world,
                    poses.options.first(path),
                )?;
                part["params"]["transform_time"] = json!(cursor);
                result.parts.push(part);
            } else {
                result.invalid.push((
                    original.clone(),
                    placement
                        .reason
                        .clone()
                        .unwrap_or_else(|| "Invalid retained grid frame".into()),
                ));
            }
            continue;
        }
        if canonical {
            let placement = placements
                .get(path)
                .context("Missing retained placement query")?;
            let Some(world) = placement.root_from_geometry else {
                result.invalid.push((
                    original.clone(),
                    placement
                        .reason
                        .clone()
                        .unwrap_or_else(|| "Invalid current transform".into()),
                ));
                continue;
            };
            if part["params"]["root_from_geometry"].is_array() {
                part["params"]["root_from_geometry"] = json!(world);
            }
            let poses_baked = part["params"]["local_pose_baked"]
                .as_bool()
                .unwrap_or(false)
                || part["kind"] == "lines"
                || part["kind"] == "skeleton"
                || part["kind"] == "instances";
            let mut old_pose_ids = BTreeSet::new();
            let mut new_resources = Vec::new();
            if let Some(id) = part["params"]["pose_blob_id"].as_u64() {
                old_pose_ids.insert(id);
            }
            let old_copies = part["params"]["pose_count"].as_u64().unwrap_or(1).max(1) as usize;
            if !poses_baked {
                poses.attach(path, &mut part["params"], &mut new_resources);
            }
            if !poses.resources.contains_key(path)
                && let Some(p) = part["params"].as_object_mut()
            {
                p.remove("pose_blob_id");
                p.remove("pose_count");
                p.remove("pose_delivery");
            }
            if let Some(draws) = part["params"]["mesh_draws"].as_array_mut() {
                for draw in draws {
                    if let Some(id) = draw["pose_blob_id"].as_u64() {
                        old_pose_ids.insert(id);
                    }
                    let local = affine(if draw["source_geometry_from_mesh"].is_array() {
                        &draw["source_geometry_from_mesh"]
                    } else {
                        &draw["geometry_from_mesh"]
                    })?;
                    draw["source_root_from_geometry"] = json!(world);
                    draw["source_geometry_from_mesh"] = json!(local);
                    draw["root_from_mesh"] = json!(compose(&world, &local));
                    if !poses_baked && poses.resources.contains_key(path) {
                        draw["root_from_geometry"] = json!(world);
                        draw["geometry_from_mesh"] = json!(local);
                    } else if let Some(d) = draw.as_object_mut() {
                        d.remove("root_from_geometry");
                        d.remove("geometry_from_mesh");
                    }
                    if !poses_baked {
                        poses.attach(path, draw, &mut new_resources);
                    }
                    if (poses_baked || !poses.resources.contains_key(path))
                        && let Some(d) = draw.as_object_mut()
                    {
                        d.remove("pose_blob_id");
                        d.remove("pose_count");
                        d.remove("pose_delivery");
                    }
                }
            }
            let copies = if poses_baked { 1 } else { poses.copies(path) };
            for key in ["source", "delivered"] {
                if let Some(value) = part["density"][key].as_u64() {
                    let original: usize = value.try_into()?;
                    ensure!(
                        original.is_multiple_of(old_copies),
                        "Retained posed density is not integral"
                    );
                    part["density"][key] = json!(
                        (original / old_copies)
                            .checked_mul(copies)
                            .context("Refreshed pose density overflow")?
                    );
                }
            }
            let mut resources = part["resource_blob_ids"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(Value::as_u64)
                .filter(|id| !old_pose_ids.contains(id))
                .chain(new_resources)
                .collect::<Vec<_>>();
            resources.sort_unstable();
            resources.dedup();
            part["resource_blob_ids"] = json!(resources);
            // Bounds depend on W and POSE. Do not retain previously baked world bounds.
            if let Some(params) = part["params"].as_object_mut() {
                params.remove("bounds_min");
                params.remove("bounds_max");
            }
            if matches!(part["kind"].as_str(), Some("lines" | "skeleton"))
                || part["params"]["arrow_radii"] == true
            {
                super::placement_session::line_radius(&mut part["params"], poses)?;
            }
            part["params"]["transform_time"] = json!(cursor);
        } else if [
            "lines",
            "instances",
            "labels",
            "depth",
            "grid",
            "voxels",
            "image",
        ]
        .iter()
        .any(|kind| part["kind"] == *kind)
        {
            result.needs_class_hook.insert((view, entity));
        }
        result.parts.push(part);
    }
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn current_world_pose_keeps_immutable_node_and_source_samples() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::blueprint::fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let poses = pose_session::Plan {
            options: Default::default(),
            resources: Default::default(),
            facts: Default::default(),
            suppressed: vec![],
        };
        let identity = rerun_xr_ingest::pose_options::IDENTITY;
        let mut node = identity;
        node[9] = 2.;
        let raw = vec![
            json!({"view_id":1,"entity_idx":7,"kind":"mesh","blob_ids":[57],"resource_blob_ids":[99],"params":{"entity_path":"/world/shared","sample_time":9,"pose_blob_id":99,"pose_count":2,"mesh_draws":[{"blob_id":57,"source_root_from_geometry":identity,"source_geometry_from_mesh":node,"root_from_mesh":node,"pose_blob_id":99,"pose_count":2}]},"density":{"source":12,"delivered":8}}),
        ];
        for cursor in [15, 4, 15] {
            let result = refresh(
                &mut hub,
                &store,
                "frame",
                cursor,
                &raw,
                None,
                &poses,
                &crate::shared_blob::BlobMap::new(),
            )?;
            assert!(result.invalid.is_empty());
            let part = &result.parts[0];
            assert_eq!(part["blob_ids"], json!([57]));
            assert_eq!(part["params"]["sample_time"], 9);
            assert_eq!(
                part["params"]["mesh_draws"][0]["source_geometry_from_mesh"],
                json!(node)
            );
            assert!(
                (part["params"]["mesh_draws"][0]["root_from_mesh"][9]
                    .as_f64()
                    .unwrap()
                    - (12. + cursor as f64 * 0.1))
                    .abs()
                    < 1e-5
            );
            assert_eq!(part["resource_blob_ids"], json!([]));
            assert_eq!(part["density"]["delivered"], 4);
        }
        assert_eq!(raw[0]["resource_blob_ids"], json!([99]));
        Ok(())
    }
}

#[cfg(test)]
mod baked_pose_tests {
    use super::*;
    use re_sdk_types::{archetypes as a, components as c, encodings as e};
    #[test]
    fn local_pose_refresh_rebakes_retained_line_solid_instance_and_skeleton_without_new_geometry()
    -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("retained_baked_pose_epoch").memory()?;
        rec.log_static(
            "world",
            &a::AnnotationContext::new([e::ClassDescriptionMapElem {
                class_id: e::ClassId(7),
                class_description: e::ClassDescription {
                    info: e::AnnotationInfo {
                        id: 7,
                        label: None,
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
        for frame in [0, 5] {
            rec.set_time_sequence("frame", frame);
            let x = if frame == 0 { 1. } else { 100. };
            rec.log(
                "world/line",
                &a::LineStrips3D::new([vec![[x, 0., 2.], [x + 1., 0., 2.]]]).with_radii([0.01]),
            )?;
            rec.log(
                "world/solid",
                &a::Boxes3D::from_half_sizes([[0.1, 0.1, 0.1]])
                    .with_centers([[x, 0., 2.]])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            rec.log(
                "world/instance",
                &a::Ellipsoids3D::from_half_sizes([[0.1, 0.1, 0.1]])
                    .with_centers([[x, 0., 2.]])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            rec.log(
                "world/sphere",
                &a::Ellipsoids3D::from_half_sizes([[0.1, 0.1, 0.1]])
                    .with_centers([[x, 0., 2.]])
                    .with_fill_mode(c::FillMode::Solid),
            )?;
            rec.log(
                "world/skeleton",
                &a::Points3D::new([[x, 0., 2.], [x + 1., 0., 2.]])
                    .with_class_ids([7])
                    .with_keypoint_ids([10, 11]),
            )?;
            for path in [
                "world/line",
                "world/solid",
                "world/instance",
                "world/sphere",
                "world/skeleton",
            ] {
                let mut pose = a::InstancePoses3D::new().with_translations([[
                    if frame == 0 { 0. } else { 50. },
                    0.,
                    0.,
                ]]);
                if path == "world/solid" || (path == "world/instance" && frame == 5) {
                    pose = pose.with_mat3x3([[[1., 0., 0.], [0.25, 1., 0.], [0., 0., 1.]]]);
                }
                rec.log(path, &pose)?;
            }
        }
        for frame in 0..30 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.set_time_sequence("frame", 8);
        rec.log("world/line", &a::Clear::flat())?;
        rec.set_time_sequence("frame", 12);
        rec.log(
            "world/line",
            &a::LineStrips3D::new([vec![[1000., 0., 2.], [1001., 0., 2.]]]).with_radii([0.01]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store.clone())?;
        client.timeline = "frame".into();
        client.time = 0;
        client.wire_minor = 1;
        client.instance_poses = true;
        client.placement_updates = true;
        client.cap = 1;
        client.scene(&mut hub)?;
        let untouched = client.scene_parts.values();
        let original = client
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| {
                matches!(
                    part["kind"].as_str(),
                    Some("lines" | "instances" | "skeleton" | "mesh")
                )
            })
            .collect::<Vec<_>>();
        assert!(
            original
                .iter()
                .all(|part| part["params"]["baked_pose_identity"].is_u64())
        );
        let paths = client.entities.keys().cloned().collect::<Vec<_>>();
        client.time = 7;
        let mut frames = client.blobs.as_ref().clone();
        let result = hub.with_transform_clock(&store, "frame", 7, 30, |hub| {
            let poses = pose_session::prepare(&client, hub, true, &paths, &mut frames)?;
            refresh(hub, &store, "frame", 7, &original, None, &poses, &frames)
        })?;
        assert!(result.invalid.is_empty(), "{:?}", result.invalid);
        assert_eq!(result.parts.len(), original.len());
        assert!(
            original
                .iter()
                .any(|part| part["params"]["entity_path"] == "/world/instance"
                    && part["kind"] == "instances")
        );
        assert!(result.parts.iter().any(
            |part| part["params"]["entity_path"] == "/world/instance" && part["kind"] == "mesh"
        ));
        assert!(
            result
                .parts
                .iter()
                .any(|part| part["params"]["entity_path"] == "/world/sphere"
                    && part["kind"] == "instances")
        );
        for part in &result.parts {
            let path = part["params"]["entity_path"].as_str().unwrap();
            let root = if part["kind"] == "mesh" {
                &part["params"]["mesh_draws"][0]["source_root_from_geometry"]
            } else {
                &part["params"]["root_from_geometry"]
            };
            assert_eq!(root[9], 7., "{path}");
            assert_eq!(
                part["params"]["sample_t"]
                    .as_i64()
                    .or_else(|| part["params"]["sample_time"].as_i64()),
                Some(0)
            );
            assert_eq!(part["params"]["pose_delivery"]["sample_time"], 7);
            let id = part["blob_ids"][0].as_u64().unwrap();
            let frame = result
                .blobs
                .get(&id)
                .context("Changed local pose must regenerate baked resource")?;
            match part["kind"].as_str().unwrap() {
                "lines" | "skeleton" => {
                    let lines = rerun_xr_protocol::lines::LineTile::decode(&frame[24..])?;
                    assert_eq!(lines.strips[0][0], [51., 0., 2.], "{path}");
                }
                "instances" => {
                    let instances = rerun_xr_protocol::instances::Instances::decode(&frame[24..])?;
                    assert!((instances.instances[0].pose.position[0] - 51.).abs() < 1e-5);
                }
                "mesh" => {
                    let (mesh, _) =
                        rerun_xr_protocol::meshes::MeshTile::decode_minor1(&frame[24..])?;
                    assert!(
                        mesh.positions
                            .iter()
                            .all(|point| point[0] > 50.8 && point[0] < 51.2)
                    );
                }
                _ => unreachable!(),
            }
        }
        let overrides = BTreeMap::from([
            (("/world".into(), "transforms".into()), 10),
            (("/world/line".into(), "transforms".into()), 3),
        ]);
        let limited = rerun_xr_ingest::with_entity_rate_overrides(&overrides, || {
            hub.with_transform_clock(&store, "frame", 7, 30, |hub| {
                let poses = pose_session::prepare(&client, hub, true, &paths, &mut frames)?;
                refresh(hub, &store, "frame", 7, &original, None, &poses, &frames)
            })
        })?;
        let line = limited
            .parts
            .iter()
            .find(|part| part["params"]["entity_path"] == "/world/line")
            .unwrap();
        let old = original
            .iter()
            .find(|part| part["params"]["entity_path"] == "/world/line")
            .unwrap();
        assert_eq!(line["blob_ids"], old["blob_ids"]);
        assert_eq!(line["params"]["root_from_geometry"][9], 6.);
        assert_eq!(line["params"]["pose_delivery"]["delivered_hz"], 3.);
        assert_eq!(line["params"]["pose_delivery"]["sample_time"], 0);
        let mut reduced = client.clone();
        reduced.transform_cap = 2;
        let reduced = rerun_xr_ingest::with_entity_rate_overrides(&overrides, || {
            hub.with_transform_clock(&store, "frame", 7, 2, |hub| {
                let poses = pose_session::prepare(&reduced, hub, true, &paths, &mut frames)?;
                refresh(hub, &store, "frame", 7, &original, None, &poses, &frames)
            })
        })?;
        let line = reduced
            .parts
            .iter()
            .find(|part| part["params"]["entity_path"] == "/world/line")
            .unwrap();
        assert_eq!(line["blob_ids"], old["blob_ids"]);
        assert_eq!(line["params"]["root_from_geometry"][9], 0.);
        assert_eq!(line["params"]["pose_delivery"]["delivered_hz"], 2.);
        // A current clear ends the old geometry lifetime. It cannot be bypassed by
        // exact source rows, even when newer ordinary geometry will later exist.
        client.time = 14;
        let ended = hub.with_transform_clock(&store, "frame", 14, 30, |hub| {
            let poses = pose_session::prepare(&client, hub, true, &paths, &mut frames)?;
            refresh(hub, &store, "frame", 14, &original, None, &poses, &frames)
        })?;
        assert!(
            ended
                .invalid
                .iter()
                .any(|(part, _)| part["params"]["entity_path"] == "/world/line")
        );
        assert_eq!(client.scene_parts.values(), untouched);
        Ok(())
    }
}
