//! Canonical asset draws and bounded annotation delivery use shared scene resources.
use super::*;

pub fn assets(
    client: &ClientSession,
    assets: Vec<rerun_xr_ingest::assets::AssetEntity>,
    quotas: &mut impl Iterator<Item = usize>,
    poses: &pose_session::Plan,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<Vec<Value>> {
    let mut output = Vec::new();
    for entity in assets {
        let idx = client.entities[&entity.path];
        let mut ids = Vec::new();
        let mut resources = Vec::new();
        let mut delivered = 0;
        let mut source = 0;
        for (mesh_index, mesh) in entity.meshes.iter().enumerate() {
            let copies = entity
                .draws
                .iter()
                .filter(|draw| draw.mesh_index == mesh_index)
                .count()
                .max(1)
                * poses.copies(&entity.path);
            source += mesh.indices.len() / 3 * copies;
            let quota = quotas.next().context("Missing asset mesh quota")?;
            let mesh = rerun_xr_scene::simplify_mesh(mesh, quota)?;
            delivered += mesh.indices.len() / 3 * copies;
            let texture = if client.wire_minor >= 1 {
                if let Some(texture) = &mesh.texture {
                    let id = insert(blobs, *b"IMG ", 1, idx, texture.encode_texture()?)?;
                    resources.push(id);
                    id
                } else {
                    0
                }
            } else {
                0
            };
            let payload = if client.wire_minor >= 1 {
                mesh.encode_minor1(texture)?
            } else {
                mesh.encode()?
            };
            ids.push(insert(blobs, *b"MESH", client.wire_minor, idx, payload)?);
        }
        let draws = entity.draws.iter().map(|draw| {
            let root_from_mesh = entity.root_from_asset.map_or(draw.root_from_mesh, |root| rerun_xr_ingest::pose_options::compose(&root,&draw.asset_from_mesh));
            let mut value = json!({"blob_id":ids.get(draw.mesh_index).context("Asset draw references absent mesh")?,"root_from_mesh":root_from_mesh,"rate_class":"meshes"});
            if let Some(root) = entity.root_from_asset {
                value["source_root_from_geometry"] = json!(root);
                value["source_geometry_from_mesh"] = json!(draw.asset_from_mesh);
                if poses.resources.contains_key(&entity.path) {
                    value["root_from_geometry"] = json!(root);
                    value["geometry_from_mesh"] = json!(draw.asset_from_mesh);
                    poses.attach(&entity.path, &mut value, &mut resources);
                }
            }
            Ok(value)
        }).collect::<Result<Vec<_>>>()?;
        let posed = poses.resources.contains_key(&entity.path);
        if delivered < source || entity.delivered_hz < entity.source_hz {
            decimated.push(idx);
        }
        output.push(json!({"entity_idx":idx,"view_id":0,"kind":if ids.is_empty(){"unsupported"}else{"mesh"},"blob_ids":ids,"resource_blob_ids":resources,
            "params":{"entity_path":entity.path,"archetypes":["rerun.archetypes.Asset3D"],"reason":entity.reason,"sample_time":entity.sample_time,
                "mesh_draws":draws,"bounds_min":entity.bounds_min,"bounds_max":entity.bounds_max,"density_method":"topology and attribute-aware simplification; material seams retained"},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"triangles"}}));
        if posed {
            let params = output.last_mut().unwrap()["params"]
                .as_object_mut()
                .unwrap();
            params.remove("bounds_min");
            params.remove("bounds_max");
        }
    }
    Ok(output)
}

pub fn annotations(
    client: &ClientSession,
    hub: &mut StoreHub,
    options: &rerun_xr_ingest::pose_options::GeometryOptions,
    entities: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<()> {
    let store = client.store.as_deref().context("No recording")?;
    for entity in hub.skeletons_at_with_options(
        store,
        &client.timeline,
        client.time,
        None,
        client.cap,
        65536,
        options,
    )? {
        let idx = client.entities[&entity.path];
        let ids = if let Some(lines) = entity.lines {
            vec![insert(blobs, *b"LINE", 0, idx, lines.encode()?)?]
        } else {
            Vec::new()
        };
        if entity.delivered_connections < entity.source_connections
            || entity.delivered_hz < entity.source_hz
        {
            decimated.push(idx);
        }
        entities.push(json!({"entity_idx":idx,"view_id":0,"kind":if ids.is_empty(){"unsupported"}else{"skeleton"},"blob_ids":ids,
            "params":{"root_from_geometry":entity.root_from_geometry,"local_pose_baked":entity.root_from_geometry.is_some(),"entity_path":entity.path,"role":"keypoint_skeleton","reason":entity.reason,"sample_time":entity.sample_time},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":entity.source_connections,"delivered":entity.delivered_connections,"unit":"connections"}}));
    }
    for part in entities
        .iter_mut()
        .filter(|part| part["params"]["role"] == "keypoint_skeleton")
    {
        if part["params"]["root_from_geometry"].is_null() {
            part["params"]
                .as_object_mut()
                .unwrap()
                .remove("root_from_geometry");
        }
    }
    let labels = hub.labels_at_with_options(
        store,
        &client.timeline,
        client.time,
        None,
        client.cap,
        4096,
        options,
    )?;
    for entity in labels.entities {
        let idx = client.entities[&entity.path];
        // A separate part retains annotation rate and diagnostics beside geometry.
        entities.push(json!({"entity_idx":idx,"view_id":0,"kind":"labels","blob_ids":[],"labels":entity.labels,
            "params":{"source_kind":entity.source_kind,"content_sample_time":entity.content_sample_time,"content_source_hz":entity.content_source_hz,"entity_path":entity.path,"reason":entity.reason,"sample_time":entity.sample_time,
                "reduced_candidates":labels.reduced_candidates,"truncated_text":labels.truncated_text,"reduced_diagnostics":labels.reduced_diagnostics},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz}}));
    }
    Ok(())
}

fn insert(
    blobs: &mut crate::shared_blob::BlobMap,
    fourcc: [u8; 4],
    minor: u16,
    idx: u32,
    payload: Vec<u8>,
) -> Result<u64> {
    let id = blob_id(fourcc, &payload);
    if let std::collections::hash_map::Entry::Vacant(entry) = blobs.entry(id) {
        entry.insert(
            Header {
                fourcc,
                minor,
                flags: 0,
                blob_id: id,
                entity_idx: idx,
                payload_len: payload.len().try_into()?,
            }
            .encode(&payload)?
            .into(),
        );
    }
    Ok(id)
}
