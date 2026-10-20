//! Canonical asset draws and bounded annotation delivery use shared scene resources.
use super::*;

pub fn assets(
    client: &ClientSession,
    assets: Vec<rerun_xr_ingest::assets::AssetEntity>,
    quotas: &mut impl Iterator<Item = usize>,
    blobs: &mut HashMap<u64, Vec<u8>>,
    decimated: &mut Vec<u32>,
) -> Result<Vec<Value>> {
    let mut output = Vec::new();
    for entity in assets {
        let idx = client.entities[&entity.path];
        let mut ids = Vec::new();
        let mut resources = Vec::new();
        let mut delivered = 0;
        let mut source = 0;
        for mesh in &entity.meshes {
            source += mesh.indices.len() / 3;
            let quota = quotas.next().context("Missing asset mesh quota")?;
            let mesh = rerun_xr_scene::simplify_mesh(mesh, quota)?;
            delivered += mesh.indices.len() / 3;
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
        let draws=entity.draws.iter().map(|draw| Ok(json!({"blob_id":ids.get(draw.mesh_index).context("Asset draw references absent mesh")?,"root_from_mesh":draw.root_from_mesh}))).collect::<Result<Vec<_>>>()?;
        if delivered < source || entity.delivered_hz < entity.source_hz {
            decimated.push(idx);
        }
        output.push(json!({"entity_idx":idx,"view_id":0,"kind":if ids.is_empty(){"unsupported"}else{"mesh"},"blob_ids":ids,"resource_blob_ids":resources,
            "params":{"entity_path":entity.path,"archetypes":["rerun.archetypes.Asset3D"],"reason":entity.reason,"sample_time":entity.sample_time,
                "mesh_draws":draws,"bounds_min":entity.bounds_min,"bounds_max":entity.bounds_max,"density_method":"topology and attribute-aware simplification; material seams retained"},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"triangles"}}));
    }
    Ok(output)
}

pub fn annotations(
    client: &ClientSession,
    hub: &mut StoreHub,
    entities: &mut Vec<Value>,
    blobs: &mut HashMap<u64, Vec<u8>>,
    decimated: &mut Vec<u32>,
) -> Result<()> {
    let store = client.store.as_deref().context("No recording")?;
    for entity in hub.skeletons_at(
        store,
        &client.timeline,
        client.time,
        None,
        client.cap,
        65536,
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
            "params":{"entity_path":entity.path,"role":"keypoint_skeleton","reason":entity.reason,"sample_time":entity.sample_time},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":entity.source_connections,"delivered":entity.delivered_connections,"unit":"connections"}}));
    }
    let labels = hub.labels_at(store, &client.timeline, client.time, None, client.cap, 4096)?;
    for entity in labels.entities {
        let idx = client.entities[&entity.path];
        // A separate part retains annotation rate and diagnostics beside geometry.
        entities.push(json!({"entity_idx":idx,"view_id":0,"kind":"labels","blob_ids":[],"labels":entity.labels,
            "params":{"entity_path":entity.path,"reason":entity.reason,"sample_time":entity.sample_time,
                "reduced_candidates":labels.reduced_candidates,"truncated_text":labels.truncated_text,"reduced_diagnostics":labels.reduced_diagnostics},
            "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz}}));
    }
    Ok(())
}

fn insert(
    blobs: &mut HashMap<u64, Vec<u8>>,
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
            .encode(&payload)?,
        );
    }
    Ok(id)
}
