//! Source-preserving scene assembly shared by host and preparation.
use crate::primitive_counts;
use anyhow::{Context, Result, ensure};
use rerun_xr_protocol::{Header, blob_id};
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};

/// One immutable scalar resource may back independent cloud and panel instances.
pub fn scalar_record<B: From<Vec<u8>>>(
    path: &str,
    entity_idx: u32,
    panel: &rerun_xr_ingest::depth::DepthPanel,
    panel_visible: bool,
    blobs: &mut HashMap<u64, B>,
) -> Result<Value> {
    let payload = panel.tile.encode()?;
    let id = blob_id(*b"DPTH", &payload);
    blobs.insert(
        id,
        Header {
            fourcc: *b"DPTH",
            minor: 1,
            flags: 0,
            blob_id: id,
            entity_idx,
            payload_len: payload.len() as u32,
        }
        .encode(&payload)?
        .into(),
    );
    Ok(
        json!({"entity_idx":entity_idx,"view_id":0,"kind":"depth_panel","blob_ids":[id],"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
        "params":{"entity_path":path,"source_format":panel.source_format,"source_meter":panel.source_meter,"source_resolution":panel.source_resolution,
            "resolution":[panel.tile.width,panel.tile.height],"source_range":panel.source_range,"colormap":panel.colormap,"image_from_pixel":panel.image_from_pixel,
            "sample_time":panel.sample_time,"camera_path":panel.camera_path,"cloud_reason":panel.cloud_reason,"reason":panel.presentation_reason,"panel_visible":panel_visible,"finite_range":panel.finite_range,
            "sample_stride":panel.sample_stride,"sample_origin":panel.sample_origin,"filter":panel.filter,"opacity":panel.opacity,"draw_order":panel.draw_order},
        "rate":{"source_hz":panel.source_hz,"delivered_hz":panel.delivered_hz},"density":{"source":panel.source_pixels,"delivered":panel.tile.pixels(),"unit":"pixels"}}),
    )
}
/// Preserve source identity while allowing independent compatible renderers.
pub fn coalesce_entities(entities: Vec<Value>, attachments_enabled: bool) -> Result<Vec<Value>> {
    let mut indices = HashMap::new();
    let mut groups: Vec<Vec<Value>> = Vec::new();
    for entity in entities {
        let key = (
            entity["view_id"]
                .as_u64()
                .context("Missing view identity")?,
            entity["entity_idx"]
                .as_u64()
                .context("Missing entity identity")?,
        );
        let next = groups.len();
        let index = *indices.entry(key).or_insert_with(|| {
            groups.push(Vec::new());
            next
        });
        groups[index].push(entity);
    }
    let priority = |e: &Value| match e["kind"].as_str() {
        Some("points") => 0,
        Some("depth") => 1,
        Some("image" | "image_overlay_panel") => 2,
        Some("unsupported") => 100,
        Some("mesh") => 3,
        Some("lines") => 4,
        _ => 5,
    };
    let mut output = Vec::with_capacity(groups.len());
    for mut group in groups {
        group.sort_by_key(priority);
        let mut primary = group.remove(0);
        let mut parts = Vec::new();
        let mut kinds = HashSet::new();
        kinds.insert(
            primary["kind"]
                .as_str()
                .context("Missing representation kind")?
                .to_owned(),
        );
        for mut part in group {
            let duplicate_kind = part["kind"].as_str().unwrap_or("");
            if attachments_enabled
                && matches!(
                    duplicate_kind,
                    "mesh" | "lines" | "instances" | "labels" | "image_overlay"
                )
            {
                let existing = if primary["kind"] == duplicate_kind {
                    Some(&mut primary)
                } else {
                    parts
                        .iter_mut()
                        .find(|value: &&mut Value| value["kind"] == duplicate_kind)
                };
                if let Some(existing) = existing {
                    merge_geometry_parts(existing, part)?;
                    continue;
                }
            }
            let kind = part["kind"]
                .as_str()
                .context("Missing representation kind")?;
            if kind == "unsupported" || !attachments_enabled {
                let reason = if kind == "unsupported" {
                    part["params"]["reason"]
                        .as_str()
                        .unwrap_or("Unsupported representation")
                        .to_owned()
                } else {
                    format!(
                        "Additional {kind} presentation requires the entity_attachments extension"
                    )
                };
                let previous = primary["params"]["reason"].as_str().unwrap_or("");
                primary["params"]["reason"] = json!(if previous.is_empty() {
                    reason
                } else {
                    format!("{previous}; {reason}")
                });
                continue;
            }
            ensure!(
                kinds.insert(kind.to_owned()),
                "Duplicate representation kind on source entity"
            );
            let object = part
                .as_object_mut()
                .context("Invalid scene representation")?;
            object.remove("entity_idx");
            object.remove("view_id");
            parts.push(part);
        }
        if !parts.is_empty() {
            primary["attachments"] = json!(parts);
        }
        output.push(primary);
    }
    Ok(output)
}

/// Equal geometry classes share one presentation part while preserving source
/// provenance. Canonical asset placements coexist with world-baked mesh parts.
fn merge_geometry_parts(target: &mut Value, source: Value) -> Result<()> {
    if target["kind"] == "mesh"
        && (target["params"]["mesh_draws"].is_array() || source["params"]["mesh_draws"].is_array())
    {
        let mut draws = Vec::new();
        for part in [&*target, &source] {
            if let Some(placements) = part["params"]["mesh_draws"].as_array() {
                draws.extend(placements.iter().cloned());
            } else {
                for id in part["blob_ids"]
                    .as_array()
                    .context("Missing geometry references")?
                {
                    draws.push(json!({"blob_id":id,"root_from_mesh":[1,0,0,0,1,0,0,0,1,0,0,0],"rate_class":part["params"]["rate_class"].as_str().unwrap_or("meshes")}));
                }
            }
        }
        target["params"]["mesh_draws"] = json!(draws);
        target["params"]
            .as_object_mut()
            .unwrap()
            .remove("bounds_min");
        target["params"]
            .as_object_mut()
            .unwrap()
            .remove("bounds_max");
    }
    let historical = target["params"]["history_samples"].is_array()
        || source["params"]["history_samples"].is_array();
    if historical {
        let mut samples = target["params"]["history_samples"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        samples.extend(
            source["params"]["history_samples"]
                .as_array()
                .into_iter()
                .flatten()
                .cloned(),
        );
        ensure!(
            samples.len() <= 4096,
            "Historical geometry sample count exceeds4096"
        );
        target["params"]["history_samples"] = json!(samples);
    }
    for field in ["blob_ids", "resource_blob_ids", "labels"] {
        let mut ids = target[field].as_array().cloned().unwrap_or_default();
        ids.extend(source[field].as_array().into_iter().flatten().cloned());
        if field != "labels" && !(field == "blob_ids" && historical && target["kind"] != "mesh") {
            ids.sort_by_key(|id| id.as_u64());
            ids.dedup();
        }
        target[field] = json!(ids);
    }
    for field in ["source", "delivered"] {
        target["density"][field] = json!(
            target["density"][field].as_u64().unwrap_or(0)
                + source["density"][field].as_u64().unwrap_or(0)
        );
    }
    for field in ["source_hz", "delivered_hz"] {
        target["rate"][field] = json!(
            target["rate"][field]
                .as_f64()
                .unwrap_or(0.)
                .max(source["rate"][field].as_f64().unwrap_or(0.))
        );
    }
    if let Some(additional) = source["params"]["axes_draws"].as_array() {
        let mut draws = target["params"]["axes_draws"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        draws.extend(additional.iter().cloned());
        ensure!(draws.len() <= 32768, "Merged axes draw admission exceeded");
        target["params"]["axes_draws"] = json!(draws);
    }
    primitive_counts::merge(&mut target["params"], &source["params"])?;
    let mut provenance = target["params"]["parts"]
        .as_array()
        .cloned()
        .unwrap_or_else(|| vec![target["params"].clone()]);
    provenance.push(source["params"].clone());
    target["params"]["parts"] = json!(provenance);
    Ok(())
}
