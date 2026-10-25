//! Truthful direct-source transform rate facts, independent of a geometry sample's own rate.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
pub fn describe(client: &ClientSession, hub: &mut StoreHub, parts: &mut [Value]) -> Result<()> {
    let Some(store) = client.store.as_deref() else {
        return Ok(());
    };
    let paths = parts
        .iter()
        .filter(|part| {
            matches!(
                part["kind"].as_str(),
                Some(
                    "points"
                        | "lines"
                        | "skeleton"
                        | "instances"
                        | "mesh"
                        | "depth"
                        | "voxel_grid"
                        | "grid_map"
                        | "image"
                        | "image_overlay"
                        | "image_overlay_panel"
                        | "depth_panel"
                        | "volume"
                        | "splats"
                )
            )
        })
        .filter_map(|part| part["params"]["entity_path"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    let placements = hub
        .spatial_placements_at(store, &client.timeline, client.time, &paths)?
        .into_iter()
        .map(|placement| (placement.path.clone(), placement))
        .collect::<BTreeMap<_, _>>();
    let mut bytes = 0usize;
    for part in parts {
        let Some(placement) = part["params"]["entity_path"]
            .as_str()
            .and_then(|path| placements.get(path))
        else {
            continue;
        };
        let mut sources = Vec::new();
        ensure!(
            placement.sources.len() <= 256,
            "Visible source transform ancestry exceeds256direct rate controls"
        );
        for source in &placement.sources {
            let Some(index) = client.entities.get(&source.path) else {
                continue;
            };
            let mut value = serde_json::to_value(source)?;
            value["entity_idx"] = json!(index);
            value["hz"] = json!(client.entity_rates.desired(&source.path, "transforms"));
            sources.push(value);
        }
        let value = Value::Array(sources);
        bytes = bytes
            .checked_add(serde_json::to_vec(&value)?.len())
            .context("Transform facts overflow")?;
        ensure!(
            bytes <= 2 * 1024 * 1024,
            "Visible transform rate facts exceed bounded2MiB; reduce visible sources"
        );
        part["params"]["transform_sources"] = value;
    }
    Ok(())
}

/// Retain the original source-local quad/grid pose once. Updating placement transforms only
/// these bounded metadata arrays; immutable textures and greedy brick meshes are untouched.
pub fn grid(
    parameters: &mut Value,
    world: &rerun_xr_ingest::pose_options::Affine,
    pose: &rerun_xr_ingest::pose_options::Affine,
) -> Result<()> {
    use rerun_xr_ingest::pose_options::compose;
    let effective = compose(world, pose);
    parameters["root_from_geometry"] = json!(world);
    if parameters["root_from_grid"].is_array() {
        if !parameters["source_geometry_from_grid"].is_array() {
            parameters["source_geometry_from_grid"] = parameters["root_from_grid"].clone();
        }
        let local = affine(&parameters["source_geometry_from_grid"])?;
        parameters["root_from_grid"] = json!(compose(&effective, &local));
        if !parameters["source_bounds_min"].is_array() {
            parameters["source_bounds_min"] = parameters["bounds_min"].clone();
            parameters["source_bounds_max"] = parameters["bounds_max"].clone();
        }
        if parameters["source_bounds_min"].is_array() {
            let lo = point(&parameters["source_bounds_min"])?;
            let hi = point(&parameters["source_bounds_max"])?;
            let mut minimum = [f64::INFINITY; 3];
            let mut maximum = [f64::NEG_INFINITY; 3];
            for corner in 0..8 {
                let p = std::array::from_fn(|axis| {
                    if corner & (1 << axis) == 0 {
                        lo[axis]
                    } else {
                        hi[axis]
                    }
                });
                let p = transform(&effective, p)?;
                for axis in 0..3 {
                    minimum[axis] = minimum[axis].min(p[axis]);
                    maximum[axis] = maximum[axis].max(p[axis]);
                }
            }
            parameters["bounds_min"] = json!(minimum);
            parameters["bounds_max"] = json!(maximum);
        }
    }
    if parameters["quad"].is_array() {
        if !parameters["source_quad"].is_array() {
            parameters["source_quad"] = parameters["quad"].clone();
        }
        parameters["quad"] = quad(&parameters["source_quad"], &effective)?;
        for tile in parameters["tiles"]
            .as_array_mut()
            .context("Missing grid tiles")?
        {
            if !tile["source_quad"].is_array() {
                tile["source_quad"] = tile["quad"].clone();
            }
            tile["quad"] = quad(&tile["source_quad"], &effective)?;
        }
    }
    Ok(())
}
fn affine(value: &Value) -> Result<rerun_xr_ingest::pose_options::Affine> {
    let values = value.as_array().context("Missing retained grid affine")?;
    ensure!(values.len() == 12, "Invalid retained grid affine");
    let mut result = [0.; 12];
    for (out, value) in result.iter_mut().zip(values) {
        *out = value
            .as_f64()
            .filter(|value| value.is_finite() && value.abs() <= f64::from(f32::MAX))
            .context("Invalid retained grid affine precision")?;
    }
    Ok(result)
}
fn point(value: &Value) -> Result<[f64; 3]> {
    let values = value.as_array().context("Missing retained grid point")?;
    ensure!(values.len() == 3, "Invalid retained grid point");
    let mut result = [0.; 3];
    for (out, value) in result.iter_mut().zip(values) {
        *out = value
            .as_f64()
            .filter(|value| value.is_finite())
            .context("Invalid retained grid point precision")?;
    }
    Ok(result)
}
fn transform(matrix: &rerun_xr_ingest::pose_options::Affine, p: [f64; 3]) -> Result<[f64; 3]> {
    let result = std::array::from_fn(|axis| {
        matrix[axis] * p[0] + matrix[3 + axis] * p[1] + matrix[6 + axis] * p[2] + matrix[9 + axis]
    });
    ensure!(
        result
            .iter()
            .all(|value| value.is_finite() && value.abs() <= f64::from(f32::MAX)),
        "Placed grid exceeds render precision"
    );
    Ok(result)
}
fn quad(value: &Value, matrix: &rerun_xr_ingest::pose_options::Affine) -> Result<Value> {
    let values = value.as_array().context("Missing retained grid quad")?;
    ensure!(values.len() == 4, "Invalid retained grid quad");
    Ok(Value::Array(
        values
            .iter()
            .map(|value| {
                point(value)
                    .and_then(|point| transform(matrix, point))
                    .map(|point| json!(point))
            })
            .collect::<Result<_>>()?,
    ))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn raster_refresh_uses_original_quad_and_first_pose_without_inverse_world() -> Result<()> {
        let source = json!([[0., 0., 0.], [1., 0., 0.], [1., 1., 0.], [0., 1., 0.]]);
        let mut parameters =
            json!({"quad":source,"tiles":[{"blob_id":7,"quad":source,"uv_rect":[0,0,1,1]}]});
        let mut pose = rerun_xr_ingest::pose_options::IDENTITY;
        pose[9] = 2.;
        for offset in [8., 3., 8.] {
            let world = [1., 0., 0., 0.5, 1., 0., 0., 0., 0., offset, 4., 0.];
            grid(&mut parameters, &world, &pose)?;
            assert_eq!(parameters["source_quad"], source);
            assert_eq!(parameters["tiles"][0]["blob_id"], 7);
            assert_eq!(parameters["quad"][0], json!([offset + 2., 4., 0.]));
            assert_eq!(parameters["quad"][2], json!([offset + 3.5, 5., 0.]));
        }
        Ok(())
    }
    #[test]
    fn voxel_refresh_keeps_archetype_grid_pose_and_conservative_transformed_bounds() -> Result<()> {
        let identity = rerun_xr_ingest::pose_options::IDENTITY;
        let mut local = identity;
        local[9] = 1.;
        let mut parameters = json!({"root_from_grid":local,"bounds_min":[1,0,0],"bounds_max":[2,1,1],"bricks":[{"blob_id":88,"coordinate":[0,0,0]}]});
        let world = [-1., 0., 0., 0.5, 1., 0., 0., 0., 0., 10., 0., 0.];
        grid(&mut parameters, &world, &identity)?;
        assert_eq!(parameters["root_from_grid"][9], 9.);
        assert_eq!(parameters["bounds_min"], json!([8., 0., 0.]));
        assert_eq!(parameters["bounds_max"], json!([9.5, 1., 0.]));
        grid(&mut parameters, &identity, &identity)?;
        assert_eq!(parameters["root_from_grid"], json!(local));
        assert_eq!(parameters["bounds_min"], json!([1., 0., 0.]));
        assert_eq!(parameters["bricks"][0]["blob_id"], 88);
        Ok(())
    }
}

/// Recalibrate the retained original DPTH resource without touching its bytes or paired IMG.
/// Bounds come from original source indices under the new calibration, never inverse old W.
pub fn depth(
    parameters: &mut Value,
    projection: &rerun_xr_ingest::depth::Projection,
    frame: &[u8],
) -> Result<()> {
    use rerun_xr_protocol::depth::{DepthTile, ScalarDepthTile};
    let header = Header::decode(frame)?;
    ensure!(
        header.fourcc == *b"DPTH",
        "Retained cloud has wrong resource type"
    );
    let payload = &frame[24..];
    let (width, height, meter, values, indices) = if payload.get(4) == Some(&2) {
        let tile = ScalarDepthTile::decode(payload, header.minor)?;
        let values = (0..tile.pixels())
            .map(|index| tile.scalar(index).map(|value| value as f32))
            .collect::<Result<Vec<_>>>()?;
        (
            usize::from(tile.width),
            usize::from(tile.height),
            tile.meter as f32,
            values,
            tile.source_indices,
        )
    } else {
        let tile = DepthTile::decode(payload)?;
        (
            usize::from(tile.width),
            usize::from(tile.height),
            tile.meter,
            tile.values.into_iter().map(f32::from).collect(),
            None,
        )
    };
    let stride = parameters["sample_stride"].as_u64().unwrap_or(1).max(1) as f32;
    let source = parameters["source_resolution"]
        .as_array()
        .filter(|values| values.len() == 2)
        .map(|values| {
            [
                values[0].as_u64().unwrap_or(0),
                values[1].as_u64().unwrap_or(0),
            ]
        })
        .unwrap_or([
            (width as f32 * stride) as u64,
            (height as f32 * stride) as u64,
        ]);
    ensure!(
        source.iter().all(|size| *size > 0 && *size <= 4096),
        "Invalid retained depth source resolution"
    );
    let origin = parameters["sample_origin"]
        .as_array()
        .filter(|values| values.len() == 2)
        .map(|values| {
            [
                values[0].as_u64().unwrap_or(0) as f32,
                values[1].as_u64().unwrap_or(0) as f32,
            ]
        })
        .unwrap_or([0.; 2]);
    let k = [
        projection.intrinsics[0] / stride,
        projection.intrinsics[1] / stride,
        (projection.intrinsics[2] - origin[0]) / stride,
        (projection.intrinsics[3] - origin[1]) / stride,
    ];
    let mut minimum = [f64::INFINITY; 3];
    let mut maximum = [f64::NEG_INFINITY; 3];
    let matrix = projection.root_from_rdf.map(f64::from);
    for (index, value) in values.into_iter().enumerate() {
        let z = value / meter;
        if !z.is_finite() || z <= 0. {
            continue;
        }
        let pixel = if let Some(indices) = &indices {
            let index = u64::from(indices[index]);
            ensure!(
                index < source[0] * source[1],
                "Retained depth source index exceeds calibration"
            );
            [(index % source[0]) as f32, (index / source[0]) as f32]
        } else {
            [
                origin[0] + (index % width) as f32 * stride,
                origin[1] + (index / width) as f32 * stride,
            ]
        };
        let delivered = [
            (pixel[0] - origin[0]) / stride,
            (pixel[1] - origin[1]) / stride,
        ];
        let p = [
            f64::from((delivered[0] - k[2]) * z / k[0]),
            f64::from((delivered[1] - k[3]) * z / k[1]),
            f64::from(z),
        ];
        let p = transform(&matrix, p)?;
        for axis in 0..3 {
            minimum[axis] = minimum[axis].min(p[axis]);
            maximum[axis] = maximum[axis].max(p[axis]);
        }
    }
    if !minimum[0].is_finite() {
        minimum = matrix[9..12].try_into()?;
        maximum = minimum;
    }
    for axis in 0..3 {
        let margin = 1e-6 * minimum[axis].abs().max(maximum[axis].abs()).max(1.);
        minimum[axis] -= margin;
        maximum[axis] += margin;
    }
    parameters["intrinsics"] = json!(k);
    parameters["root_from_rdf"] = json!(projection.root_from_rdf);
    parameters["resolution"] = json!(projection.resolution);
    parameters["point_radius_scale"] = json!(projection.resolution[1].max(1.) / source[1] as f32);
    parameters["bounds_min"] = json!(minimum);
    parameters["bounds_max"] = json!(maximum);
    Ok(())
}
#[cfg(test)]
mod depth_tests {
    use super::*;
    #[test]
    fn retained_typed_depth_reprojects_original_selected_pixel_and_preserves_pair() -> Result<()> {
        use rerun_xr_protocol::depth::{ScalarDatatype, ScalarDepthTile};
        let tile = ScalarDepthTile {
            width: 1,
            height: 1,
            datatype: ScalarDatatype::U16,
            meter: 1000.,
            values: 2000u16.to_le_bytes().to_vec(),
            source_indices: Some(vec![3]),
        };
        let payload = tile.encode()?;
        let frame = Header {
            fourcc: *b"DPTH",
            minor: 1,
            flags: 0,
            blob_id: 7,
            entity_idx: 3,
            payload_len: payload.len() as u32,
        }
        .encode(&payload)?;
        let original = frame.clone();
        let mut parameters = json!({"entity_path":"/camera/depth","sample_time":13,"source_resolution":[2,2],"sample_origin":[0,0],"sample_stride":1,"color_blob_id":18446744073709551615u64,"depth_range":[0,8],"colormap":5});
        let mut projection = rerun_xr_ingest::depth::Projection {
            intrinsics: [2., 2., 0., 0.],
            root_from_rdf: [1., 0., 0., 0.5, 1., 0., 0., 0., 0., 10., 20., 30.],
            bounds_min: [0.; 3],
            bounds_max: [0.; 3],
            depth_range: [0., 10.],
            colormap: 5,
            point_fill_ratio: 1.,
            point_radius_scale: 1.,
            camera_path: "/camera".into(),
            resolution: [2., 2.],
            image_plane_distance: 0.,
            source_resolution: [0, 0],
            sample_origin: [0, 0],
            sample_stride: 0,
        };
        for x in [10., 3., 10.] {
            projection.root_from_rdf[9] = x;
            depth(&mut parameters, &projection, &frame)?;
            for (axis, expected) in [(0, f64::from(x) + 1.5), (1, 21.), (2, 30.)] {
                let lo = parameters["bounds_min"][axis].as_f64().unwrap();
                let hi = parameters["bounds_max"][axis].as_f64().unwrap();
                assert!(lo <= expected && expected <= hi);
                assert!(hi - lo < 0.001);
            }
            assert_eq!(parameters["sample_time"], 13);
            assert_eq!(parameters["color_blob_id"], json!(u64::MAX));
            assert_eq!(parameters["depth_range"], json!([0, 8]));
            assert_eq!(frame, original);
        }
        Ok(())
    }
}

/// Invalid placement hides presentation while preserving its canonical immutable epoch for
/// immediate later recovery; all retained resources still reserve aggregate admission.
pub fn invalidated(original: &Value, reason: String) -> Value {
    let mut diagnostic = original.clone();
    if diagnostic["params"]["retained_kind"].is_null() {
        diagnostic["params"]["retained_kind"] = original["kind"].clone();
        diagnostic["params"]["placement_reason_original"] = original["params"]["reason"].clone();
        if original["labels"].is_array() {
            diagnostic["params"]["retained_labels"] = original["labels"].clone();
        }
    }
    diagnostic["kind"] = json!("unsupported");
    diagnostic["labels"] = json!([]);
    diagnostic["params"]["reason"] = json!(reason);
    diagnostic
}
pub fn restore(part: &mut Value) {
    if let Some(kind) = part["params"]["retained_kind"].as_str().map(str::to_owned) {
        part["kind"] = json!(kind);
        if part["params"]["retained_labels"].is_array() {
            part["labels"] = part["params"]["retained_labels"].clone();
        }
        part["params"]["reason"] = part["params"]["placement_reason_original"].clone();
        if let Some(parameters) = part["params"].as_object_mut() {
            parameters.remove("retained_kind");
            parameters.remove("retained_labels");
            parameters.remove("placement_reason_original");
        }
    }
}
#[cfg(test)]
mod recovery_tests {
    use super::*;
    #[test]
    fn invalid_epoch_keeps_admission_and_hides_labels_without_changing_immutable_ids() -> Result<()>
    {
        let original = json!({"view_id":0,"entity_idx":2,"kind":"points","blob_ids":[],"resource_blob_ids":[],"labels":[{"text":"source"}],"density":{"source":4,"delivered":2},"params":{"entity_path":"/p","rate_class":"points","root_from_geometry":rerun_xr_ingest::pose_options::IDENTITY,"reason":"source note"}});
        let mut hidden = invalidated(&original, "disconnected frame".into());
        assert_eq!(hidden["kind"], "unsupported");
        assert_eq!(hidden["labels"], json!([]));
        let parts = scene_parts::SceneParts::default().prepare(vec![hidden.clone()], None)?;
        assert_eq!(
            parts
                .retained_footprint(&BTreeSet::new(), &crate::shared_blob::BlobMap::new())?
                .points,
            2
        );
        restore(&mut hidden);
        assert_eq!(hidden, original);
        Ok(())
    }
    #[test]
    fn disconnected_then_recovered_frame_restores_canonical_epoch_at_transform_clock() -> Result<()>
    {
        use re_sdk_types::archetypes as a;
        let (rec, data) = re_sdk::RecordingStreamBuilder::new("placement_recovery").memory()?;
        rec.log_static("p", &a::Points3D::new([[1., 2., 3.]]))?;
        for (time, parent) in [(0, "tf#/"), (10, "unconnected"), (20, "tf#/")] {
            rec.set_time_sequence("frame", time);
            rec.log(
                "p",
                &a::Transform3D::from_translation([time as f32, 0., 0.]).with_parent_frame(parent),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in data.take() {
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
        let original = json!({"view_id":0,"entity_idx":2,"kind":"points","blob_ids":[57],"resource_blob_ids":[],"density":{"source":1,"delivered":1},"params":{"entity_path":"/p","rate_class":"points","sample_time":0,"root_from_geometry":rerun_xr_ingest::pose_options::IDENTITY}});
        let failed = retained_placements::refresh(
            &mut hub,
            &store,
            "frame",
            15,
            std::slice::from_ref(&original),
            None,
            &poses,
            &crate::shared_blob::BlobMap::new(),
        )?;
        assert_eq!(failed.invalid.len(), 1);
        let (captured, reason) = &failed.invalid[0];
        let hidden = invalidated(captured, reason.clone());
        let recovered = retained_placements::refresh(
            &mut hub,
            &store,
            "frame",
            25,
            &[hidden],
            None,
            &poses,
            &crate::shared_blob::BlobMap::new(),
        )?;
        assert!(recovered.invalid.is_empty());
        assert_eq!(recovered.parts[0]["kind"], "points");
        assert_eq!(recovered.parts[0]["blob_ids"], json!([57]));
        assert_eq!(recovered.parts[0]["params"]["sample_time"], 0);
        assert_eq!(recovered.parts[0]["params"]["root_from_geometry"][9], 20.);
        Ok(())
    }
}

/// Camera geometry is authored from intrinsic RDF rays, never reconstructed by
/// inverting an old (possibly singular) tree placement. Only changing calibration
/// changes these eight local strips; pure W changes reuse the same LINE bytes.
pub fn frustum(
    tile: &rerun_xr_protocol::lines::LineTile,
    projection: &rerun_xr_ingest::depth::Projection,
) -> Result<(
    rerun_xr_protocol::lines::LineTile,
    rerun_xr_ingest::pose_options::Affine,
)> {
    let [fx, fy, cx, cy] = projection.intrinsics;
    let [w, h] = projection.resolution;
    let d = projection.image_plane_distance;
    ensure!(
        [fx, fy, cx, cy, w, h, d].into_iter().all(f32::is_finite)
            && fx != 0.
            && fy != 0.
            && w > 0.
            && h > 0.
            && d > 0.,
        "Invalid retained pinhole calibration"
    );
    let corners = [[0., 0.], [w, 0.], [w, h], [0., h]]
        .map(|[x, y]| [(x - cx) * d / fx, (y - cy) * d / fy, d]);
    let mut local = tile.clone();
    ensure!(
        local.colours.len() == 8,
        "Pinhole frustum needs eight source strip styles"
    );
    local.strips = (0..4)
        .flat_map(|i| {
            [
                vec![[0.; 3], corners[i]],
                vec![corners[i], corners[(i + 1) % 4]],
            ]
        })
        .collect();
    local.encode()?;
    Ok((local, projection.root_from_rdf.map(f64::from)))
}

#[cfg(test)]
mod frustum_tests {
    use super::*;
    #[test]
    fn camera_frustum_local_bytes_ignore_singular_tree_placement_but_follow_calibration()
    -> Result<()> {
        let tile = rerun_xr_protocol::lines::LineTile {
            radii: None,
            strips: vec![vec![[0., 0., 0.], [1., 1., 1.]]; 8],
            colours: vec![[255, 0, 0, 255]; 8],
            radius: 0.01,
            screen_space: false,
        };
        let mut projection = rerun_xr_ingest::depth::Projection {
            intrinsics: [2., 2., 1., 1.],
            root_from_rdf: [1., 0., 0., 0.5, 1., 0., 0., 0., 0., 10., 20., 30.],
            bounds_min: [0.; 3],
            bounds_max: [0.; 3],
            depth_range: [0., 10.],
            colormap: 5,
            point_fill_ratio: 1.,
            point_radius_scale: 1.,
            camera_path: "/camera".into(),
            resolution: [2., 2.],
            image_plane_distance: 0.3,
            source_resolution: [0, 0],
            sample_origin: [0, 0],
            sample_stride: 0,
        };
        let mut original = None;
        for x in [10., 3., 10.] {
            projection.root_from_rdf[9] = x;
            let (local, root) = frustum(&tile, &projection)?;
            let bytes = local.encode()?;
            if let Some(original) = &original {
                assert_eq!(original, &bytes);
            } else {
                original = Some(bytes);
            }
            assert_eq!(root[9], f64::from(x));
            assert_eq!(root[8], 0.);
            assert_eq!(local.strips[0], vec![[0.; 3], [-0.15, -0.15, 0.3]]);
            assert_eq!(local.colours, tile.colours);
            assert_eq!(local.radius, tile.radius);
        }
        projection.intrinsics[0] = 4.;
        let (local, _) = frustum(&tile, &projection)?;
        assert_ne!(Some(local.encode()?), original);
        assert_eq!(local.strips[0][1][0], -0.075);
        Ok(())
    }
}

/// LINE already bakes its first local POSE radius scale. For noncommuting
/// anisotropic W/P, mean_scale(W*P) is not mean_scale(W)*mean_scale(P).
/// Carry the exact remaining source factor as metadata, preserving raw LINE bytes.
pub fn line_radius(parameters: &mut Value, poses: &pose_session::Plan) -> Result<()> {
    if !parameters["root_from_geometry"].is_array() || parameters["role"] == "pinhole_frustum" {
        return Ok(());
    }
    let world = affine(&parameters["root_from_geometry"])?;
    let path = parameters["entity_path"]
        .as_str()
        .context("Missing line source path")?;
    let pose = poses.options.first(path);
    fn scale(a: &rerun_xr_ingest::pose_options::Affine) -> f64 {
        (a[..9]
            .chunks_exact(3)
            .map(|axis| axis.iter().map(|v| v * v).sum::<f64>().sqrt())
            .product::<f64>())
        .cbrt()
    }
    let local = scale(pose);
    let effective = scale(&rerun_xr_ingest::pose_options::compose(&world, pose));
    let factor = if local > 0. { effective / local } else { 0. };
    ensure!(
        factor.is_finite() && factor <= f64::from(f32::MAX),
        "LINE radius placement exceeds render precision"
    );
    parameters["radius_scale"] = json!(factor);
    Ok(())
}
#[cfg(test)]
mod radius_tests {
    use super::*;
    #[test]
    fn anisotropic_tree_and_rotated_pose_radius_uses_full_composition() -> Result<()> {
        let mut plan = pose_session::Plan {
            options: Default::default(),
            resources: Default::default(),
            facts: Default::default(),
            suppressed: vec![],
        };
        let k = std::f64::consts::FRAC_1_SQRT_2;
        plan.options.poses.insert(
            "/line".into(),
            vec![[k, k, 0., -k, k, 0., 0., 0., 1., 0., 0., 0.]],
        );
        let mut p = json!({"entity_path":"/line","root_from_geometry":[2,0,0,0,0.5,0,0,0,1,0,0,0]});
        line_radius(&mut p, &plan)?;
        assert!((p["radius_scale"].as_f64().unwrap() - 2.125_f64.cbrt()).abs() < 1e-12);
        Ok(())
    }
}
