//! Generated primitives bake local poses. Rebuild the complete source/archetype
//! presentation family when POSE changes: an INST may legitimately become MESH.
//! Source shape rows stay fixed; current W/POSE are never obtained through an inverse.
use super::*;
pub fn pose_id(poses: &pose_session::Plan, path: &str) -> u64 {
    poses.resources.get(path).map_or(0, |(id, _)| *id)
}
pub fn mark(parameters: &mut Value, poses: &pose_session::Plan, path: &str) {
    parameters["baked_pose_identity"] = json!(pose_id(poses, path));
    if let Some(facts) = poses.facts.get(path) {
        parameters["pose_delivery"] = facts.clone();
    } else if let Some(parameters) = parameters.as_object_mut() {
        parameters.remove("pose_delivery");
    }
}
fn insert(
    frames: &mut crate::shared_blob::BlobMap,
    fourcc: [u8; 4],
    minor: u16,
    entity: u32,
    payload: Vec<u8>,
) -> Result<u64> {
    let id = blob_id(fourcc, &payload);
    frames.insert(
        id,
        Header {
            fourcc,
            minor,
            flags: 0,
            blob_id: id,
            entity_idx: entity,
            payload_len: payload.len().try_into()?,
        }
        .encode(&payload)?,
    );
    Ok(id)
}
fn kind(part: &Value) -> &str {
    part["params"]["retained_kind"]
        .as_str()
        .or_else(|| part["kind"].as_str())
        .unwrap_or("")
}
fn encode(
    template: &Value,
    value: rerun_xr_ingest::robotics::AuxiliaryEntity,
    poses: &pose_session::Plan,
    frames: &mut crate::shared_blob::BlobMap,
) -> Result<Value> {
    let mut part = template.clone();
    super::super::placement_session::restore(&mut part);
    let entity = part["entity_idx"]
        .as_u64()
        .context("Missing source identity")?
        .try_into()?;
    let mut ids = Vec::new();
    let mut resources = Vec::new();
    let source;
    let delivered;
    let unit;
    let new_kind;
    if let Some(lines) = value.lines {
        source = lines.strips.iter().map(Vec::len).sum();
        delivered = source;
        unit = "vertices";
        new_kind = "lines";
        ensure!(
            lines.legacy_compatible() || template["params"]["line_radii"] == true,
            "Varying retained lines require line_radii"
        );
        ids.push(insert(
            frames,
            *b"LINE",
            if lines.legacy_compatible() { 0 } else { 1 },
            entity,
            if lines.legacy_compatible() {
                lines.encode()?
            } else {
                lines.encode_minor1()?
            },
        )?);
    } else if let Some(mesh) = value.mesh {
        source = mesh.indices.len() / 3;
        delivered = source;
        unit = "triangles";
        new_kind = "mesh";
        let texture = if let Some(image) = &mesh.texture {
            let id = insert(frames, *b"IMG ", 1, entity, image.encode_texture()?)?;
            resources.push(id);
            id
        } else {
            0
        };
        ids.push(insert(
            frames,
            *b"MESH",
            1,
            entity,
            mesh.encode_minor1(texture)?,
        )?);
    } else if let Some(capsules) = value.capsules {
        source = capsules.0.len();
        delivered = source;
        unit = "instances";
        new_kind = "instances";
        ids.push(insert(frames, *b"INST", 1, entity, capsules.encode(1)?)?);
    } else if !value.instances.is_empty() {
        source = value
            .instances
            .iter()
            .map(|tile| tile.instances.len())
            .sum();
        delivered = source;
        unit = "instances";
        new_kind = "instances";
        for tile in &value.instances {
            if !tile.instances.is_empty() {
                ids.push(insert(
                    frames,
                    *b"INST",
                    u16::from(tile.screen_space || tile.world_arrow),
                    entity,
                    tile.encode()?,
                )?);
            }
        }
    } else {
        anyhow::bail!(
            "Retained primitive cannot be rebuilt: {}",
            value.reason.as_deref().unwrap_or("source epoch ended")
        );
    }
    part["kind"] = json!(new_kind);
    part["blob_ids"] = json!(ids);
    part["resource_blob_ids"] = json!(resources);
    part["density"] = json!({"source":source,"delivered":delivered,"unit":unit});
    part["params"]["reason"] = json!(value.reason);
    part["params"]["root_from_geometry"] = json!(
        value
            .root_from_geometry
            .context("Missing canonical baked source frame")?
    );
    part["params"]["primitive_counts"] = json!(value.instance_counts);
    let path = part["params"]["entity_path"]
        .as_str()
        .unwrap_or_default()
        .to_owned();
    if new_kind == "mesh" {
        let world = part["params"]["root_from_geometry"].clone();
        let identity = rerun_xr_ingest::pose_options::IDENTITY;
        part["params"]["mesh_draws"]=json!(ids.iter().map(|id|json!({"blob_id":id,"root_from_mesh":world,"source_root_from_geometry":world,"source_geometry_from_mesh":identity,"rate_class":"points"})).collect::<Vec<_>>());
    } else if let Some(parameters) = part["params"].as_object_mut() {
        parameters.remove("mesh_draws");
        parameters.remove("rendering");
        parameters.remove("density_method");
    }
    if let Some(parameters) = part["params"].as_object_mut() {
        parameters.remove("bounds_min");
        parameters.remove("bounds_max");
        parameters.remove("placement_blocked");
    }
    mark(&mut part["params"], poses, &path);
    Ok(part)
}
/// All variants of one logical primitive family share its geometry epoch and
/// first-N source admission. Replace the whole family atomically, including type changes.
pub fn prepare(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    parts: &[Value],
    poses: &pose_session::Plan,
    frames: &mut crate::shared_blob::BlobMap,
) -> Result<Vec<Value>> {
    prepare_inner(hub, store, timeline, cursor, parts, poses, frames, None)
}
#[allow(clippy::too_many_arguments)]
pub fn prepare_with_limit(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    parts: &[Value],
    poses: &pose_session::Plan,
    frames: &mut crate::shared_blob::BlobMap,
    maximum: usize,
) -> Result<Vec<Value>> {
    ensure!(
        maximum > 0,
        "Primitive presence requires one logical instance"
    );
    prepare_inner(
        hub,
        store,
        timeline,
        cursor,
        parts,
        poses,
        frames,
        Some(maximum),
    )
}
#[allow(clippy::too_many_arguments)]
fn prepare_inner(
    hub: &mut StoreHub,
    store: &str,
    timeline: &str,
    cursor: i64,
    parts: &[Value],
    poses: &pose_session::Plan,
    frames: &mut crate::shared_blob::BlobMap,
    maximum: Option<usize>,
) -> Result<Vec<Value>> {
    let mut output = Vec::new();
    let mut families = BTreeMap::<(u32, u32, String, i64, String), Vec<&Value>>::new();
    for part in parts {
        if part["params"]["local_pose_baked"] != true {
            output.push(part.clone());
            continue;
        }
        let path = part["params"]["entity_path"]
            .as_str()
            .context("Missing baked source")?
            .to_owned();
        let sample = part["params"]["sample_t"]
            .as_i64()
            .or_else(|| part["params"]["sample_time"].as_i64())
            .context("Missing baked geometry epoch")?;
        let key = (
            part["view_id"]
                .as_u64()
                .context("Missing view")?
                .try_into()?,
            part["entity_idx"]
                .as_u64()
                .context("Missing source")?
                .try_into()?,
            path,
            sample,
            if kind(part) == "skeleton" {
                "skeleton".into()
            } else {
                part["params"]["archetypes"].to_string()
            },
        );
        families.entry(key).or_default().push(part);
    }
    for ((_, entity, path, sample, family), originals) in families {
        let desired = pose_id(poses, &path);
        if originals.iter().all(|part| {
            part["params"]["baked_pose_identity"].as_u64() == Some(desired)
                && part["params"]["placement_blocked"].is_null()
        }) {
            for original in originals {
                let mut part = original.clone();
                mark(&mut part["params"], poses, &path);
                output.push(part);
            }
            continue;
        }
        let mut options = poses.options.clone();
        if let Some(maximum) = maximum {
            options.max_instances = maximum;
        }
        options.visible_paths = Some(BTreeSet::from([path.clone()]));
        let class = originals[0]["params"]["rate_class"]
            .as_str()
            .unwrap_or("points")
            .to_owned();
        let rows = BTreeMap::from([((path.clone(), class), sample)]);
        let rebuilt = (|| -> Result<Vec<Value>> {
            if family == "skeleton" {
                let value = hub
                    .with_retained_source_rows(&rows, |hub| {
                        hub.skeletons_at_with_options(
                            store,
                            timeline,
                            cursor,
                            Some(&BTreeSet::from([path.clone()])),
                            10,
                            65536,
                            &options,
                        )
                    })?
                    .into_iter()
                    .find(|value| value.path == path)
                    .context("Retained skeleton source epoch ended")?;
                let lines = value
                    .lines
                    .context("Retained skeleton geometry is unavailable")?;
                let id = insert(frames, *b"LINE", 0, entity, lines.encode()?)?;
                let mut part = originals[0].clone();
                super::super::placement_session::restore(&mut part);
                part["blob_ids"] = json!([id]);
                part["density"]["source"] = json!(value.source_connections);
                part["density"]["delivered"] = json!(value.delivered_connections);
                part["params"]["reason"] = json!(value.reason);
                mark(&mut part["params"], poses, &path);
                return Ok(vec![part]);
            }
            let archetypes = originals[0]["params"]["archetypes"]
                .as_array()
                .context("Missing primitive family")?
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>();
            let source = hub
                .with_retained_source_rows(&rows, |hub| {
                    hub.auxiliary_at_with_options(
                        store,
                        timeline,
                        cursor,
                        &BTreeSet::new(),
                        10,
                        2,
                        &options,
                    )
                })?
                .into_iter()
                .filter(|value| {
                    value.path == path
                        && value
                            .archetypes
                            .iter()
                            .map(String::as_str)
                            .collect::<Vec<_>>()
                            == archetypes
                })
                .collect::<Vec<_>>();
            ensure!(!source.is_empty(), "Retained primitive source epoch ended");
            source
                .into_iter()
                .map(|value| encode(originals[0], value, poses, frames))
                .collect()
        })();
        match rebuilt {
            Ok(parts) => output.extend(parts),
            Err(error) => {
                for original in originals {
                    let mut part = original.clone();
                    part["params"]["placement_blocked"] = json!(error.to_string());
                    output.push(part);
                }
            }
        }
    }
    Ok(output)
}
