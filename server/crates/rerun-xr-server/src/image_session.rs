//! Bounded image-coordinate overlays retain their source identities across panels.
use super::*;
use rerun_xr_ingest::image_overlays::{
    ImageOverlayRequest, allocate_overlay_budget_for_presentations,
};
use std::collections::{BTreeMap, BTreeSet};

fn within(path: &str, origin: &str) -> bool {
    path == origin
        || (origin == "/" && path.starts_with('/'))
        || path
            .strip_prefix(origin)
            .is_some_and(|tail| tail.starts_with('/'))
}
pub fn overlays(
    client: &ClientSession,
    hub: &mut StoreHub,
    entities: &mut Vec<Value>,
    paths: &[String],
) -> Result<()> {
    if client.shared_image_canvas && client.canvas_memberships.is_empty() {
        return Ok(());
    }
    // Query only image families that will actually be presented this snapshot.
    let mut receivers = entities
        .iter()
        .filter(|e| {
            (e["kind"] == "image" || e["kind"] == "video")
                && e["params"]["canvas_invalid"] != true
                && e["params"]["panel_visible"] != false
        })
        .filter(|e| {
            client.layout.as_ref().is_none_or(|layout| {
                layout
                    .image_views
                    .iter()
                    .chain(&layout.video_views)
                    .any(|(id, path)| {
                        client.subscribed.contains(id)
                            && e["params"]["entity_path"].as_str() == Some(path)
                    })
            })
        })
        .map(|e| {
            (
                e["params"]["entity_path"]
                    .as_str()
                    .unwrap_or_default()
                    .to_owned(),
                e["params"]["camera_path"].as_str().map(str::to_owned),
            )
        })
        .collect::<Vec<_>>();
    receivers.sort();
    receivers.dedup();
    let inventory = hub.inventory();
    let camera_paths = inventory
        .as_array()
        .into_iter()
        .flatten()
        .filter(|store| store["store_id"].as_str() == client.store.as_deref())
        .flat_map(|store| store["entities"].as_object().into_iter().flatten())
        .filter(|(_, fields)| {
            fields.as_array().is_some_and(|v| {
                v.iter()
                    .filter_map(Value::as_str)
                    .any(|f| f.starts_with("rerun.archetypes.Pinhole:"))
            })
        })
        .map(|(path, _)| path.as_str())
        .collect::<Vec<_>>();
    for origin in &client.image_origins {
        if client
            .extraction_scope
            .as_ref()
            .is_some_and(|scope| !scope.allows(scene_parts::Class::Images, origin))
        {
            continue;
        }
        let visible = client.layout.as_ref().is_none_or(|layout| {
            layout
                .image_views
                .iter()
                .any(|(id, path)| path == origin && client.subscribed.contains(id))
        });
        if visible && !receivers.iter().any(|(path, _)| path == origin) {
            let camera = camera_paths
                .iter()
                .filter(|camera| within(origin, camera))
                .max_by_key(|camera| camera.len())
                .map(|camera| (*camera).to_owned());
            receivers.push((origin.clone(), camera));
        }
    }
    if receivers.is_empty() && !client.shared_image_canvas {
        return Ok(());
    }
    let visible = paths
        .iter()
        .filter(|path| {
            client.shared_image_canvas
                || receivers
                    .iter()
                    .any(|(image, camera)| within(path, camera.as_deref().unwrap_or(image)))
        })
        .cloned()
        .collect::<BTreeSet<_>>();
    let world_labels = entities
        .iter()
        .filter_map(|e| e["labels"].as_array())
        .map(Vec::len)
        .sum::<usize>();
    let request = ImageOverlayRequest {
        store: client.store.as_deref().context("No recording")?,
        timeline: &client.timeline,
        time: client.time,
        image_hz: client.image_cap,
        max_primitives: 20000,
        max_vertices: 60000,
        max_labels: client.label_budget.saturating_sub(world_labels),
        quotas: None,
        visible_paths: Some(&visible),
    };
    let candidates = hub.image_overlay_candidates_at(&request)?;
    let copies = candidates
        .iter()
        .map(|candidate| {
            if client.shared_image_canvas {
                return (
                    candidate.key(),
                    client
                        .canvas_memberships
                        .values()
                        .filter(|members| members.contains(&candidate.path))
                        .count(),
                );
            }
            let mut view_ids = BTreeSet::new();
            for (origin, camera) in &receivers {
                if !matches_family(
                    origin,
                    camera.as_deref(),
                    &candidate.path,
                    candidate.camera_path.as_deref(),
                ) {
                    continue;
                }
                if let Some(layout) = &client.layout {
                    view_ids.extend(
                        layout
                            .image_views
                            .iter()
                            .chain(&layout.video_views)
                            .filter(|(id, path)| path == origin && client.subscribed.contains(id))
                            .map(|(id, _)| *id),
                    );
                } else {
                    view_ids.insert(0);
                }
            }
            let count = view_ids.len();
            (candidate.key(), count)
        })
        .filter(|(_, count)| *count > 0)
        .collect::<BTreeMap<_, _>>();
    let candidates = candidates
        .into_iter()
        .filter(|candidate| copies.contains_key(&candidate.key()))
        .collect::<Vec<_>>();
    let quotas = allocate_overlay_budget_for_presentations(
        &candidates,
        request.max_primitives,
        request.max_vertices,
        request.max_labels,
        &copies,
    )?;
    let admitted_paths = candidates
        .iter()
        .map(|candidate| candidate.path.clone())
        .collect::<BTreeSet<_>>();
    let mut overlays = hub.image_overlays_at(ImageOverlayRequest {
        quotas: Some(&quotas),
        visible_paths: Some(&admitted_paths),
        ..request
    })?;
    for overlay in &mut overlays {
        let count = copies
            .get(&(overlay.path.clone(), overlay.source_kind))
            .copied()
            .unwrap_or(0);
        if count > 1 {
            let note = format!("Aggregate overlay admission accounts for {count} visible canvases");
            overlay.reason = Some(
                overlay
                    .reason
                    .take()
                    .map_or_else(|| note.clone(), |reason| format!("{reason}; {note}")),
            );
        }
    }
    for (origin, camera) in &receivers {
        if client.shared_image_canvas {
            continue;
        }
        if entities.iter().any(|e| {
            (e["kind"] == "image" || e["kind"] == "video")
                && e["params"]["entity_path"].as_str() == Some(origin)
        }) {
            continue;
        }
        let sources = overlays
            .iter()
            .filter(|overlay| matches_origin(origin, camera.as_deref(), overlay))
            .collect::<Vec<_>>();
        let Some(first) = sources
            .iter()
            .find(|overlay| !overlay.primitives.is_empty())
        else {
            continue;
        };
        let (resolution, affine) = canvas(&sources)?;
        entities.push(json!({"entity_idx":client.entities[&first.path],"view_id":0,"kind":"image_overlay_panel","blob_ids":[],"resource_blob_ids":[],
            "params":{"entity_path":first.path,"canvas_origin":origin,"camera_path":camera,"overlay_only":true,"source_resolution":resolution,"resolution":resolution,"image_from_pixel":affine,"opacity":1,"filter":1,"image_layers":[],"rate_class":"images","presentation":"overlay-only canvas; source raster absent"}}));
    }
    for image in entities.iter_mut().filter(|e| {
        e["kind"] == "image" || e["kind"] == "video" || e["kind"] == "image_overlay_panel"
    }) {
        if client.shared_image_canvas {
            continue;
        }
        let path = image["params"]["canvas_origin"]
            .as_str()
            .or_else(|| image["params"]["entity_path"].as_str())
            .unwrap_or_default();
        let camera = image["params"]["camera_path"].as_str();
        let layers = overlays
            .iter()
            .filter(|overlay| matches_origin(path, camera, overlay))
            .map(|overlay| {
                let mut layer = serde_json::to_value(overlay)?;
                layer["entity_idx"] = json!(client.entities[&overlay.path]);
                Ok(layer)
            })
            .collect::<Result<Vec<_>>>()?;
        image["params"]["overlay_layers"] = json!(layers);
    }
    let mut grouped = BTreeMap::<String, Vec<_>>::new();
    for overlay in overlays {
        grouped
            .entry(overlay.path.clone())
            .or_default()
            .push(overlay);
    }
    for (path, overlays) in grouped {
        let idx = client.entities[&path];
        let first = &overlays[0];
        let source = overlays
            .iter()
            .map(|overlay| overlay.source_primitives)
            .sum::<usize>();
        let delivered = overlays
            .iter()
            .map(|overlay| overlay.primitives.len())
            .sum::<usize>();
        let mut params = json!({"entity_path":path,"source_kind":first.source_kind,"camera_path":first.camera_path,"sample_time":first.sample_time,"reason":first.reason,"rate_class":"images"});
        if client.shared_image_canvas {
            let refs = overlays.iter().collect::<Vec<_>>();
            let (resolution, affine) = if delivered == 0 {
                ([1, 1], [1., 0., 0., 1., 0., 0.])
            } else {
                canvas(&refs)?
            };
            let mut layers = Vec::new();
            for overlay in &overlays {
                let mut value = serde_json::to_value(overlay)?;
                value["entity_idx"] = json!(idx);
                layers.push(value);
            }
            params["overlay_layers"] = json!(layers);
            params["overlay_only"] = json!(true);
            params["source_resolution"] = json!(resolution);
            params["image_from_pixel"] = json!(affine);
        }
        entities.push(json!({"entity_idx":idx,"view_id":0,"kind":"image_overlay","blob_ids":[],"params":params,"rate":{"source_hz":first.source_hz,"delivered_hz":first.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"primitives"}}));
    }
    Ok(())
}

fn matches_origin(
    origin: &str,
    camera: Option<&str>,
    overlay: &rerun_xr_ingest::image_overlays::ImageOverlayEntity,
) -> bool {
    matches_family(
        origin,
        camera,
        &overlay.path,
        overlay.camera_path.as_deref(),
    )
}
fn matches_family(
    origin: &str,
    camera: Option<&str>,
    path: &str,
    source_camera: Option<&str>,
) -> bool {
    match (camera, source_camera) {
        (Some(a), Some(b)) => a == b,
        (None, None) => within(path, origin),
        _ => false,
    }
}
/// Only viewport metadata is derived; no replacement image or sensor pixels.
fn canvas(
    overlays: &[&rerun_xr_ingest::image_overlays::ImageOverlayEntity],
) -> Result<([usize; 2], [f64; 6])> {
    let mut min = [f64::INFINITY; 2];
    let mut max = [f64::NEG_INFINITY; 2];
    for overlay in overlays {
        let a = overlay.image_from_pixel;
        for primitive in &overlay.primitives {
            let positions = if primitive.kind == "ellipse" && primitive.positions.len() == 2 {
                let center = primitive.positions[0];
                let half = primitive.positions[1];
                (0..4)
                    .map(|i| {
                        [
                            center[0] + if i & 1 == 0 { -half[0] } else { half[0] },
                            center[1] + if i & 2 == 0 { -half[1] } else { half[1] },
                        ]
                    })
                    .collect::<Vec<_>>()
            } else {
                primitive.positions.clone()
            };
            for [x, y] in positions {
                let value = [
                    a[0] * f64::from(x) + a[2] * f64::from(y) + a[4],
                    a[1] * f64::from(x) + a[3] * f64::from(y) + a[5],
                ];
                for axis in 0..2 {
                    ensure!(
                        value[axis].is_finite() && value[axis].abs() <= f32::MAX as f64,
                        "Overlay viewport exceeds render precision"
                    );
                    let radius = f64::from(primitive.radius.max(0.))
                        * (if axis == 0 {
                            a[0].abs() + a[2].abs()
                        } else {
                            a[1].abs() + a[3].abs()
                        });
                    min[axis] = min[axis].min(value[axis] - radius);
                    max[axis] = max[axis].max(value[axis] + radius);
                }
            }
        }
    }
    let span = [(max[0] - min[0]).max(1.), (max[1] - min[1]).max(1.)];
    for axis in 0..2 {
        min[axis] -= span[axis] * 0.1;
    }
    let scale = (span[0].max(span[1]) * 1.2 / 1000.).max(f64::MIN_POSITIVE);
    let resolution = [
        ((span[0] * 1.2 / scale).ceil() as usize).clamp(1, 1001),
        ((span[1] * 1.2 / scale).ceil() as usize).clamp(1, 1001),
    ];
    Ok((resolution, [scale, 0., 0., scale, min[0], min[1]]))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn duplicate_image_views_share_pixels_and_charge_overlay_labels_per_canvas() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::image_formats::fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .context("Missing image store")?
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            multi_view: true,
            label_budget: 1,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        client.time = 0;
        let layout = client.layout.as_mut().context("Missing image layout")?;
        let first_view = layout
            .image_views
            .iter()
            .find(|(_, path)| path == "/camera/layers")
            .context("Missing layer view")?
            .0;
        let second_view = 4000;
        layout
            .image_views
            .push((second_view, "/camera/layers".into()));
        client.subscribed = HashSet::from([first_view, second_view]);
        let frames = client.scene(&mut hub)?;
        let parts = flatten(frames.iter().find(|f| f["type"] == "scene").unwrap());
        assert!(
            !parts.iter().any(|part| part["kind"] == "unsupported"
                && part["params"]["entity_path"]
                    .as_str()
                    .is_some_and(|path| path.starts_with("/camera/layers/"))),
            "Converted image-coordinate sources were falsely labeled unsupported"
        );
        let panels = parts
            .iter()
            .filter(|part| part["kind"] == "image")
            .collect::<Vec<_>>();
        assert_eq!(panels.len(), 2);
        assert_eq!(panels[0]["blob_ids"], panels[1]["blob_ids"]);
        let mut labels = 0;
        for panel in panels {
            let layers = panel["params"]["overlay_layers"].as_array().unwrap();
            assert_eq!(layers.len(), 5);
            for layer in layers {
                assert!(
                    layer["reason"]
                        .as_str()
                        .unwrap()
                        .contains("2 visible canvases")
                );
                labels += layer["primitives"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .filter(|primitive| primitive["label"].is_string())
                    .count();
            }
        }
        assert!(
            labels <= 1,
            "Two canvases exceeded their shared label budget"
        );
        // Spatial image planes do not need image-coordinate UI extraction.
        client.subscribed = HashSet::from([0]);
        let frames = client.scene(&mut hub)?;
        let parts = flatten(frames.iter().find(|f| f["type"] == "scene").unwrap());
        assert!(!parts.iter().any(|part| part["kind"] == "image_overlay"));
        assert!(
            parts
                .iter()
                .filter(|part| part["kind"] == "image")
                .all(|part| part["params"]["overlay_layers"]
                    .as_array()
                    .is_none_or(Vec::is_empty))
        );
        Ok(())
    }
    fn flatten(scene: &Value) -> Vec<Value> {
        scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .flat_map(|e| {
                std::iter::once(e.clone())
                    .chain(e["attachments"].as_array().into_iter().flatten().cloned())
            })
            .collect()
    }
    #[test]
    fn sdk_layers_overlay_lifetimes_canvas_and_hidden_views_replay_end_to_end() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::image_formats::fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .context("Missing image store")?
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            multi_view: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        let view = client
            .layout
            .as_ref()
            .unwrap()
            .image_views
            .iter()
            .find(|(_, path)| path == "/camera/layers")
            .unwrap()
            .0;
        for (time, overlays, canvas_only) in [
            (0, 5, false),
            (12, 4, false),
            (15, 4, true),
            (18, 5, false),
            (0, 5, false),
        ] {
            client.time = time;
            let frames = client.scene(&mut hub)?;
            let parts = flatten(frames.iter().find(|f| f["type"] == "scene").unwrap());
            let panel = parts
                .iter()
                .find(|p| {
                    p["view_id"] == view
                        && (p["kind"] == "image" || p["kind"] == "image_overlay_panel")
                })
                .context("Missing image/overlay canvas")?;
            assert_eq!(
                panel["params"]["overlay_layers"].as_array().unwrap().len(),
                overlays
            );
            assert_eq!(panel["kind"] == "image_overlay_panel", canvas_only);
            if canvas_only {
                assert!(panel["blob_ids"].as_array().unwrap().is_empty());
                assert_eq!(panel["params"]["overlay_only"], true);
            } else {
                assert_eq!(panel["params"]["image_layers"].as_array().unwrap().len(), 2);
                for layer in panel["params"]["image_layers"].as_array().unwrap() {
                    let id = layer["blob_id"].as_u64().unwrap();
                    assert!(
                        panel["resource_blob_ids"]
                            .as_array()
                            .unwrap()
                            .contains(&json!(id))
                    );
                    assert!(client.blobs[&id].starts_with(b"IMG "));
                }
            }
        }
        client.subscribed = HashSet::from([client.layout.as_ref().unwrap().tree_view]);
        let frames = client.scene(&mut hub)?;
        let parts = flatten(frames.iter().find(|f| f["type"] == "scene").unwrap());
        assert!(!parts.iter().any(|p| {
            ["image", "image_overlay_panel", "image_overlay"]
                .contains(&p["kind"].as_str().unwrap_or_default())
        }));
        Ok(())
    }
}
