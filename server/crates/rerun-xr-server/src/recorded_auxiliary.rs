//! Complete bounded historical LINE/MESH/INST delivery. Original sample time and current
//! cursor transforms remain independent; the enclosing scene transaction validates all caps.
use super::*;
use rerun_xr_ingest::{
    blueprint::ViewPlan, pose_options::GeometryOptions, robotics::AuxiliaryEntity,
};
use std::collections::BTreeSet;
const MAX_ROWS: usize = 4096;
const MAX_BYTES: usize = 64 * 1024 * 1024;
pub fn apply(
    client: &ClientSession,
    hub: &mut StoreHub,
    plan: &ViewPlan,
    parts: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    poses: &pose_session::Plan,
) -> Result<()> {
    let store = client
        .store
        .as_deref()
        .context("Missing historical geometry recording")?;
    let prospects = plan
        .spatial()
        .flat_map(|(_, view)| {
            view.members
                .iter()
                .filter(|path| view.entity_ranges.get(*path).is_some_and(Option::is_some))
                .cloned()
        })
        .collect::<BTreeSet<_>>();
    if prospects.is_empty() {
        return Ok(());
    }
    let sources = hub.indexed_auxiliary_archetypes(store, &prospects)?;
    let mut candidate = parts.clone();
    let mut resources = crate::shared_blob::BlobMap::new();
    let mut rows = 0usize;
    let mut bytes = 0usize;
    for (view_id, view) in plan.spatial() {
        for (path, archetypes) in &sources {
            let Some(window) = view.entity_ranges.get(path).copied().flatten() else {
                continue;
            };
            if !view.members.contains(path)
                || poses.suppressed.iter().any(|(source, _)| source == path)
            {
                continue;
            }
            let entity_idx = *client
                .entities
                .get(path)
                .context("Missing stable historical geometry identity")?;
            for archetype in archetypes {
                if archetype == rerun_xr_ingest::axes::ARCHETYPE && !client.transform_axes {
                    continue;
                }
                let mesh = archetype == "rerun.archetypes.Mesh3D";
                let class = if mesh {
                    scene_parts::Class::Meshes
                } else {
                    scene_parts::Class::Points
                };
                if client.extraction_scope.as_ref().is_some_and(|scope| {
                    !scope
                        .due
                        .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                            view_id: *view_id,
                            entity_idx,
                            class: class as u16,
                        })
                }) {
                    continue;
                }
                let options = GeometryOptions {
                    canonical_meshes: true,
                    max_instances: client.instance_budget.clamp(1, 32768),
                    max_mesh_triangles: client.triangle_budget.clamp(1, 2_000_000),
                    ..poses.options.clone()
                };
                let history = hub.auxiliary_history(
                    store,
                    &client.timeline,
                    client.time,
                    path,
                    archetype,
                    window,
                    if mesh { client.mesh_cap } else { 10 },
                    MAX_ROWS,
                    &options,
                )?;
                rows = rows
                    .checked_add(history.frames.len())
                    .context("Historical geometry row overflow")?;
                ensure!(
                    rows <= MAX_ROWS,
                    "Historical geometry exceeds4096source-row presentations; narrow visible ranges"
                );
                let old = candidate
                    .iter()
                    .find(|part| {
                        part["view_id"] == *view_id
                            && part["entity_idx"] == entity_idx
                            && part["params"]["archetypes"]
                                .as_array()
                                .is_some_and(|classes| {
                                    classes.iter().any(|class| class == archetype)
                                })
                    })
                    .cloned();
                candidate.retain(|part| {
                    !(part["view_id"] == *view_id
                        && part["entity_idx"] == entity_idx
                        && part["params"]["archetypes"]
                            .as_array()
                            .is_some_and(|classes| classes.iter().any(|class| class == archetype)))
                });
                for frame in history.frames {
                    let mut part=old.clone().unwrap_or_else(||json!({"view_id":view_id,"entity_idx":entity_idx,"blob_ids":[],"resource_blob_ids":[],"params":{"entity_path":path,"view_name":view.view.name,"interactive":view.interactive.get(path).copied().unwrap_or(true)}}));
                    if let Some(origin) = &view.origin {
                        part["params"]["view_from_root"] = json!(origin.view_from_root);
                        part["params"]["view_coordinates"] = json!(origin.coordinates);
                        part["params"]["view_origin"] = json!(view.view.origin.to_string());
                    }
                    part["params"]
                        .as_object_mut()
                        .context("Missing geometry parameters")?
                        .remove("mesh_draws");
                    part["params"]["history_window"] = json!(window);
                    part["params"]["history_reason"] = json!(history.plan.reason);
                    part["params"]["history_samples"] = json!([{"sample_time":frame.sample_time}]);
                    encode(client, &mut part, frame, &mut resources, poses)?;
                    candidate.push(part);
                }
            }
        }
    }
    for data in resources.values() {
        bytes = bytes
            .checked_add(data.len())
            .context("History encoded byte overflow")?;
        ensure!(
            bytes <= MAX_BYTES,
            "Historical geometry exceeds64MiBwire resources; narrow visible ranges"
        );
    }
    // Existing aggregate validators reject unattainable triangle/instance/line budgets without
    // publishing this candidate. Every admitted row remains represented; no triangle subsets.
    blobs.extend(resources);
    *parts = candidate;
    Ok(())
}
fn insert(
    resources: &mut crate::shared_blob::BlobMap,
    fourcc: [u8; 4],
    minor: u16,
    entity: u32,
    payload: Vec<u8>,
) -> Result<u64> {
    let id = blob_id(fourcc, &payload);
    if !resources.contains_key(&id) {
        let resident = resources.values().try_fold(0usize, |n, bytes| {
            n.checked_add(bytes.len())
                .context("Historical wire residency overflow")
        })?;
        ensure!(
            resident
                .checked_add(payload.len())
                .and_then(|n| n.checked_add(24))
                .is_some_and(|n| n <= MAX_BYTES),
            "Historical geometry exceeds64MiBwire admission; narrow visible ranges"
        );
    }
    resources.insert(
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
fn encode(
    client: &ClientSession,
    part: &mut Value,
    frame: AuxiliaryEntity,
    resources: &mut crate::shared_blob::BlobMap,
    poses: &pose_session::Plan,
) -> Result<()> {
    let entity = part["entity_idx"]
        .as_u64()
        .context("Missing historical identity")? as u32;
    let mut ids = Vec::new();
    let mut refs = Vec::new();
    let count;
    let unit;
    let kind;
    if let Some(tile) = frame.lines {
        count = tile.strips.iter().map(Vec::len).sum::<usize>();
        unit = "vertices";
        kind = "lines";
        ids.push(insert(resources, *b"LINE", 0, entity, tile.encode()?)?);
    } else if let Some(tile) = frame.mesh {
        count = tile.indices.len() / 3;
        unit = "triangles";
        kind = "mesh";
        let texture = if client.wire_minor >= 1 {
            if let Some(texture) = &tile.texture {
                let id = insert(resources, *b"IMG ", 1, entity, texture.encode_texture()?)?;
                refs.push(id);
                id
            } else {
                0
            }
        } else {
            0
        };
        let payload = if client.wire_minor >= 1 {
            tile.encode_minor1(texture)?
        } else {
            tile.encode()?
        };
        let id = insert(resources, *b"MESH", client.wire_minor, entity, payload)?;
        ids.push(id);
        let root = frame
            .root_from_geometry
            .context("Historical mesh missing canonical transform")?;
        let mut draw = json!({"blob_id":id,"root_from_mesh":root,"source_root_from_geometry":root,"source_geometry_from_mesh":rerun_xr_ingest::pose_options::IDENTITY,"rate_class":frame.rate_class});
        if poses.resources.contains_key(&frame.path) {
            draw["root_from_geometry"] = json!(root);
            draw["geometry_from_mesh"] = json!(rerun_xr_ingest::pose_options::IDENTITY);
            poses.attach(&frame.path, &mut draw, &mut refs);
        }
        part["params"]["mesh_draws"] = json!([draw]);
    } else if let Some(tile) = frame.capsules {
        ensure!(client.wire_minor >= 1, "Historical capsules require minor1");
        count = tile.0.len();
        unit = "instances";
        kind = "instances";
        ids.push(insert(resources, *b"INST", 1, entity, tile.encode(1)?)?);
    } else if !frame.instances.is_empty() {
        count = frame
            .instances
            .iter()
            .map(|tile| tile.instances.len())
            .sum();
        unit = "instances";
        kind = "instances";
        for tile in frame.instances {
            ensure!(
                !tile.screen_space || client.wire_minor >= 1,
                "Historical screen-space instances require minor1"
            );
            ids.push(insert(
                resources,
                *b"INST",
                u16::from(tile.screen_space),
                entity,
                tile.encode()?,
            )?);
        }
    } else {
        count = 0;
        unit = "instances";
        kind = "unsupported";
    }
    let copies = if kind == "mesh" {
        poses.copies(&frame.path)
    } else {
        1
    };
    let rendered = count
        .checked_mul(copies)
        .context("Historical geometry density overflow")?;
    part["kind"] = json!(kind);
    part["params"]["history_samples"][0]["blob_ids"] = json!(ids);
    part["blob_ids"] = json!(ids);
    part["resource_blob_ids"] = json!(refs);
    part["density"] = json!({"source":rendered,"delivered":rendered,"unit":unit});
    part["rate"] = json!({"source_hz":frame.source_hz,"delivered_hz":frame.delivered_hz});
    part["params"]["archetypes"] = json!(frame.archetypes);
    part["params"]["reason"] = json!(frame.reason);
    part["params"]["provenance"] = json!(frame.provenance);
    part["params"]["sample_t"] = json!(frame.sample_time);
    part["params"]["rate_class"] = json!(frame.rate_class);
    Ok(())
}
