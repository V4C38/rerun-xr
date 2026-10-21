//! Placement-only refresh of canonical retained scene parts. Run inside the existing candidate
//! transaction, then perform aggregate validation before acknowledging the dirty transform key.
use super::*;
use rerun_xr_ingest::{
    blueprint::ViewPlan,
    pose_options::{Affine, compose},
};
use std::collections::{BTreeMap, BTreeSet};

pub struct Refresh {
    /// Original immutable blob IDs, source sample times and original lifetimes are preserved.
    pub parts: Vec<Value>,
    /// These parts must be hidden/diagnosed for this epoch; never display a stale valid pose.
    /// Keep their canonical immutable raw data separately to allow recovery at a later valid TF.
    pub invalid: Vec<(u32, u32, String)>,
    /// World-baked parts need their explicit class-specific canonicalization hook. They were
    /// not transformed with an inverse-old-pose delta and must not be advertised as refreshed.
    pub needs_class_hook: BTreeSet<(u32, u32)>,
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
) -> Result<Refresh> {
    ensure!(
        parts.len() <= 65536,
        "Retained placement part count exceeds bound"
    );
    let paths = parts
        .iter()
        .filter_map(|part| part["params"]["entity_path"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    let placements = hub
        .spatial_placements_at(store, timeline, cursor, &paths)?
        .into_iter()
        .map(|p| (p.path.clone(), p))
        .collect::<BTreeMap<_, _>>();
    let mut result = Refresh {
        parts: Vec::new(),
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
        let mut part = original.clone();
        if let Some(plan) = views
            && let Some(view_plan) = plan.views.get(&view)
        {
            if let Some(reason) = &view_plan.reason {
                result.invalid.push((view, entity, reason.clone()));
                continue;
            }
            if let Some(origin) = &view_plan.origin {
                part["params"]["view_from_root"] = json!(origin.view_from_root);
                part["params"]["view_coordinates"] = json!(origin.coordinates);
            }
        }
        if canonical {
            let placement = placements
                .get(path)
                .context("Missing retained placement query")?;
            let Some(world) = placement.root_from_geometry else {
                result.invalid.push((
                    view,
                    entity,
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
            let mut old_pose_ids = BTreeSet::new();
            let mut new_resources = Vec::new();
            if let Some(id) = part["params"]["pose_blob_id"].as_u64() {
                old_pose_ids.insert(id);
            }
            let old_copies = part["params"]["pose_count"].as_u64().unwrap_or(1).max(1) as usize;
            poses.attach(path, &mut part["params"], &mut new_resources);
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
                    if poses.resources.contains_key(path) {
                        draw["root_from_geometry"] = json!(world);
                        draw["geometry_from_mesh"] = json!(local);
                    } else if let Some(d) = draw.as_object_mut() {
                        d.remove("root_from_geometry");
                        d.remove("geometry_from_mesh");
                    }
                    poses.attach(path, draw, &mut new_resources);
                    if !poses.resources.contains_key(path)
                        && let Some(d) = draw.as_object_mut()
                    {
                        d.remove("pose_blob_id");
                        d.remove("pose_count");
                        d.remove("pose_delivery");
                    }
                }
            }
            let copies = poses.copies(path);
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
            let result = refresh(&mut hub, &store, "frame", cursor, &raw, None, &poses)?;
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
