//! Recorded blueprint scene assembly. Canonical resources remain shared across view presentations.
use super::*;
use rerun_xr_ingest::blueprint::ViewPlan;
use std::collections::BTreeSet;
const ALIAS: u32 = 0x8000_0000;
pub fn excluded(client: &ClientSession, hub: &StoreHub) -> BTreeSet<String> {
    if let Some(scope) = &client.scope_paths {
        hub.catalog()
            .into_iter()
            .find(|r| Some(r.store_id.as_str()) == client.store.as_deref())
            .map(|r| {
                r.entities
                    .into_iter()
                    .filter(|p| !scope.contains(p))
                    .collect()
            })
            .unwrap_or_default()
    } else {
        BTreeSet::new()
    }
}
#[cfg(test)]
fn flatten(entity: &Value) -> Vec<Value> {
    let mut result = vec![entity.clone()];
    result[0].as_object_mut().unwrap().remove("attachments");
    for part in entity["attachments"].as_array().into_iter().flatten() {
        let mut part = part.clone();
        part["entity_idx"] = entity["entity_idx"].clone();
        part["view_id"] = entity["view_id"].clone();
        result.push(part);
    }
    result
}
fn worker_layout(layout: &views::Layout, plan: &ViewPlan) -> views::Layout {
    let eligible = |id: &u32, path: &String| {
        plan.subscribed.contains(id)
            && plan.views[id].reason.is_none()
            && plan.views[id].members.contains(path)
    };
    let mut result = views::Layout::default();
    result.data_views = layout
        .data_views
        .iter()
        .filter(|view| eligible(&view.view_id, &view.path))
        .map(|view| views::DataView {
            view_id: ALIAS + view.view_id,
            class: view.class.clone(),
            path: view.path.clone(),
            settings: if [
                "Graph",
                "Map",
                "Dataframe",
                "StateTimeline",
                "BarChart",
                "Audio",
            ]
            .contains(&view.class.as_str())
            {
                views::recorded_data_settings(&plan.views[&view.view_id].view, &view.path)
            } else {
                view.settings.clone()
            },
        })
        .collect();
    result.image_views = layout
        .image_views
        .iter()
        .filter(|(id, p)| eligible(id, p))
        .map(|(id, p)| (ALIAS + id, p.clone()))
        .collect();
    result.depth_views = layout
        .depth_views
        .iter()
        .filter(|(id, p)| eligible(id, p))
        .map(|(id, p)| (ALIAS + id, p.clone()))
        .collect();
    result.video_views = layout
        .video_views
        .iter()
        .filter(|(id, p)| eligible(id, p))
        .map(|(id, p)| (ALIAS + id, p.clone()))
        .collect();
    result.plot_views = layout
        .plot_views
        .iter()
        .filter(|v| plan.subscribed.contains(&v.view_id) && plan.views[&v.view_id].reason.is_none())
        .map(|v| views::PlotView {
            view_id: ALIAS + v.view_id,
            name: v.name.clone(),
            units: v.units.clone(),
            paths: v.paths.clone(),
        })
        .collect();
    result.text_log_views = layout
        .text_log_views
        .iter()
        .filter(|(id, _)| plan.subscribed.contains(id) && plan.views[id].reason.is_none())
        .map(|(id, paths)| (ALIAS + id, paths.clone()))
        .collect();
    result.document_views = layout
        .document_views
        .iter()
        .filter(|(id, p)| eligible(id, p))
        .map(|(id, p)| (ALIAS + id, p.clone()))
        .collect();
    result.tree_view = u32::MAX;
    result
}
pub fn scene(client: &mut ClientSession, hub: &mut StoreHub) -> Result<Vec<Value>> {
    let store = client.store.clone().context("No recording")?;
    let original = client.layout.clone().context("No recorded layout")?;
    let requested = client.subscribed.iter().copied().collect::<BTreeSet<_>>();
    let mut plan = hub
        .recorded_view_plan(
            &store,
            &client.timeline,
            client.time,
            &requested,
            &original.view_state,
        )?
        .context("Missing recorded view plan")?;
    if client.categories.states_enabled {
        plan.enable_provider("StateTimeline")?;
    }
    if client.categories.bars_enabled {
        plan.enable_provider("BarChart")?;
    }
    if client.audio.enabled {
        plan.enable_provider("Audio")?;
    }
    if client.tables.enabled {
        plan.enable_provider("Dataframe")?;
    }
    if client.geo.enabled {
        plan.enable_provider("Map")?;
    }
    if client.graph.enabled {
        plan.enable_provider("Graph")?;
    }
    if client.tensor_slices {
        plan.enable_provider("Tensor")?;
    }
    ensure!(
        plan.spatial().count() <= 8,
        "Recorded layout exceeds8 simultaneously visible spatial views"
    );
    let mut worker = client.clone();
    for path in hub
        .catalog()
        .into_iter()
        .find(|r| r.store_id == store)
        .context("Unknown recorded source")?
        .entities
    {
        let next = worker.entities.len() as u32;
        worker.entities.entry(path).or_insert(next);
    }
    worker.scope_paths = Some(plan.extraction_paths.clone());
    worker.shared_image_canvas = true;
    worker.canvas_memberships = plan
        .views
        .iter()
        .filter(|(id, view)| {
            plan.subscribed.contains(id)
                && view.reason.is_none()
                && view.view.wire_class == "Spatial2D"
        })
        .map(|(id, view)| (ALIAS + id, view.members.clone()))
        .collect();
    let mut synthetic = worker_layout(&original, &plan);
    let source_videos = views::Layout::from_hub(hub, &store)?.video_views;
    worker.spatial_video_views.clear();
    for (id, view) in plan.spatial() {
        for (_, path) in &source_videos {
            if view.members.contains(path) {
                synthetic.video_views.push((ALIAS + id, path.clone()));
                worker.spatial_video_views.insert(ALIAS + id);
            }
        }
    }
    worker.subscribed = plan.subscribed.iter().map(|id| ALIAS + id).collect();
    if plan.spatial().next().is_some() {
        worker.subscribed.insert(0);
    } else {
        worker.subscribed.remove(&0);
    }
    worker.layout = Some(synthetic);
    worker.visible = true; // Empty initial subscriptions still deliver metadata and bounded controls.
    worker.plot_windows = client
        .plot_windows
        .iter()
        .map(|(id, window)| (ALIAS + id, *window))
        .collect();
    for (id, view) in &plan.views {
        if let Some(window) = view.window {
            worker
                .plot_windows
                .entry(ALIAS + id)
                .or_insert((window, 640));
        }
    }
    let target_pixels = plan.spatial().count().saturating_sub(1) * 512 * 384 * 2;
    worker.texture_pixels = client
        .texture_pixels
        .checked_sub(target_pixels)
        .context("Recorded spatial render targets exceed texture budget")?;
    worker.recorded_plan = Some(Arc::new(plan));
    let output = worker.scene_auto(hub)?;
    worker.layout = Some(original);
    worker.scope_paths = None;
    worker.spatial_video_views = client.spatial_video_views.clone();
    worker.shared_image_canvas = client.shared_image_canvas;
    worker.canvas_memberships = client.canvas_memberships.clone();
    worker.subscribed = client.subscribed.clone();
    worker.visible = client.visible;
    worker.plot_windows = client.plot_windows.clone();
    worker.texture_pixels = client.texture_pixels;
    worker.budget = client.budget;
    worker.triangle_budget = client.triangle_budget;
    worker.instance_budget = client.instance_budget;
    worker.label_budget = client.label_budget;
    for video in &mut worker.native_videos {
        if video.view_id >= ALIAS {
            video.view_id -= ALIAS;
        }
    }
    worker.recorded_plan = None;
    *client = worker;
    Ok(output)
}

pub fn delivery_view(id: u32) -> u32 {
    if (ALIAS..u32::MAX).contains(&id) {
        id - ALIAS
    } else {
        id
    }
}
/// The only scene transform boundary: real view IDs enter SceneParts, then one shared resource
/// retention/aggregate validation/coalescing path handles recorded, automatic and live delivery.
pub fn prepare_parts(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    entities: &mut Vec<Value>,
    pinholes: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    point_budget: usize,
    poses: &pose_session::Plan,
) -> Result<()> {
    let Some(plan) = client.recorded_plan.clone() else {
        return Ok(());
    };
    let mut raw = entities.clone();
    for part in &mut raw {
        if part["kind"] == "panel_diagnostic"
            && let Some(id) = part["entity_idx"].as_u64()
            && let Some((path, _)) = client
                .entities
                .iter()
                .find(|(_, source)| u64::from(**source) == id)
        {
            part["params"]["entity_path"] = json!(path);
        }
    }
    let (mut projected, cameras) = project_parts(&plan, &raw, pinholes, |_| true);
    for part in &mut projected {
        if part["kind"] == "series" {
            let view = part["view_id"].as_u64().context("Missing series view")? as u32;
            remap_series_frames(part, view, blobs, &client.blobs)?;
        }
    }
    // Non-due copies will be retained by SceneParts. They must neither decode history nor
    // consume this transaction's remaining source budget a second time.
    if let Some(scope) = &client.extraction_scope {
        projected.retain(|part| {
            scene_parts::SceneParts::key(part).is_ok_and(|key| scope.due.contains(&key))
        });
    }
    super::recorded_history::points(
        client,
        hub,
        &plan,
        &mut projected,
        point_budget,
        blobs,
        poses,
    )?;
    super::recorded_auxiliary::apply(client, hub, &plan, &mut projected, blobs, poses)?;
    super::recorded_depth::apply(client, hub, &plan, &mut projected, blobs)?;
    for (id, view) in &plan.views {
        if plan.subscribed.contains(id)
            && let Some(reason) = &view.reason
        {
            projected.push(json!({"entity_idx":0xffff_0000u32+id,"view_id":id,"kind":"view_card","blob_ids":[],"params":{"entity_path":view.view.origin.to_string(),"view_name":view.view.name,"class_identifier":view.view.class_identifier,"reason":reason,"settings":view.view.settings.as_ref(),"source":"recording"}}));
        }
    }
    *entities = projected;
    *pinholes = cameras;
    Ok(())
}
fn remap_series_frames(
    part: &mut Value,
    view: u32,
    blobs: &mut crate::shared_blob::BlobMap,
    retained: &crate::shared_blob::BlobMap,
) -> Result<()> {
    let mut next = Vec::new();
    for id in part["blob_ids"]
        .as_array()
        .context("Missing series resources")?
    {
        let id = id.as_u64().context("Invalid series ID")?;
        let bytes = blobs
            .get(&id)
            .or_else(|| retained.get(&id))
            .context("Missing series bytes")?;
        let header = Header::decode(bytes)?;
        ensure!(header.fourcc == *b"SERS", "Wrong series resource");
        let mut tile = rerun_xr_protocol::series::SeriesTile::decode(&bytes[24..])?;
        tile.view_id = view;
        let payload = tile.encode()?;
        let id = blob_id(*b"SERS", &payload);
        let frame = Header {
            blob_id: id,
            payload_len: payload.len().try_into()?,
            ..header
        }
        .encode(&payload)?;
        blobs.insert(id, frame);
        next.push(id);
    }
    part["blob_ids"] = json!(next);
    Ok(())
}

/// Pure source-part projection. Call this BEFORE SceneParts::prepare(due), resource retention,
/// aggregate validation and attachment coalescing. `eligible` receives actual view/source IDs;
/// a live caller passes its due-key predicate so slower views retain their previous raw parts.
/// This function owns no scene/cache/session state and never creates source identities.
pub fn project_parts(
    plan: &ViewPlan,
    raw: &[Value],
    cameras: &[Value],
    mut eligible: impl FnMut(&Value) -> bool,
) -> (Vec<Value>, Vec<Value>) {
    let mut entities = Vec::new();
    let mut pinholes = Vec::new();
    let place = |mut part: Value, id: u32| {
        let view = &plan.views[&id];
        part["view_id"] = json!(id);
        part["params"]["view_name"] = json!(view.view.name);
        if ["series", "text_document", "text_log", "panel_diagnostic"]
            .iter()
            .any(|kind| part["kind"] == *kind)
        {
            part["params"]["name"] = json!(view.view.name);
        }
        let source_path = part["params"]["entity_path"]
            .as_str()
            .unwrap_or_default()
            .to_owned();
        if let Some(matrix) = view.pixel_from_source.get(&source_path) {
            part["params"]["image_from_pixel"] = json!(matrix);
            for key in ["image_layers", "overlay_layers"] {
                if let Some(layers) = part
                    .get_mut("params")
                    .and_then(|params| params.get_mut(key))
                    .and_then(Value::as_array_mut)
                {
                    for layer in layers {
                        layer["image_from_pixel"] = json!(matrix);
                    }
                }
            }
        }
        if let Some(reason) = view.source_reasons.get(&source_path) {
            part["params"]["view_transform_reason"] = json!(reason);
            part["params"]["reason"] = json!(reason);
            part["params"]["canvas_invalid"] = json!(true);
        }

        let path = part["params"]["entity_path"].as_str().unwrap_or_default();
        part["params"]["interactive"] = json!(view.interactive.get(path).copied().unwrap_or(true));
        if let Some(origin) = &view.origin {
            part["params"]["view_from_root"] = json!(origin.view_from_root);
            part["params"]["view_origin"] = json!(view.view.origin.to_string());
            part["params"]["view_coordinates"] = json!(origin.coordinates);
            part["params"]["panel_visible"] = json!(false);
        } else if view.view.wire_class == "Spatial2D" {
            part["params"]["plane_visible"] = json!(false);
        }
        part
    };
    for part in raw {
        let source_view = part["view_id"].as_u64().unwrap_or(0) as u32;
        let path = part["params"]["entity_path"].as_str().unwrap_or_default();
        if source_view >= ALIAS {
            let id = source_view - ALIAS;
            if plan.subscribed.contains(&id)
                && plan
                    .views
                    .get(&id)
                    .is_some_and(|view| view.reason.is_none() && view.members.contains(path))
            {
                let output = place(part.clone(), id);
                if eligible(&output) {
                    entities.push(output);
                }
            }
            continue;
        }
        if part["kind"] == "image_overlay" {
            for (id, view) in &plan.views {
                if plan.subscribed.contains(id)
                    && view.reason.is_none()
                    && view.view.wire_class == "Spatial2D"
                    && view.members.contains(path)
                {
                    let output = place(part.clone(), *id);
                    if eligible(&output) {
                        entities.push(output);
                    }
                }
            }
            continue;
        }
        if ["depth_panel", "image_overlay", "image_overlay_panel"]
            .iter()
            .any(|kind| part["kind"] == *kind)
        {
            continue;
        }
        for (id, view) in plan.spatial() {
            if view.members.contains(path) {
                let output = place(part.clone(), *id);
                if eligible(&output) {
                    entities.push(output);
                }
            }
        }
    }
    for camera in cameras {
        let path = camera["entity_path"].as_str().unwrap_or_default();
        for (id, view) in plan.spatial() {
            if view.members.contains(path) {
                let mut camera = camera.clone();
                camera["view_id"] = json!(id);
                pinholes.push(camera);
            }
        }
    }
    (entities, pinholes)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn parts(frames: &[Value]) -> Vec<Value> {
        frames.iter().find(|f| f["type"] == "scene").unwrap()["entities"]
            .as_array()
            .unwrap()
            .iter()
            .flat_map(flatten)
            .collect()
    }
    #[test]
    fn sdk_recorded_views_share_resources_keep_origins_and_switch_tabs_transactionally()
    -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::blueprint::fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            multi_view: true,
            recorded_blueprints: true,
            typed_depth: true,
            instance_poses: true,
            rich_series: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        let model = client.layout.as_ref().unwrap().recorded.clone().unwrap();
        let id = |name: &str| {
            model
                .views
                .values()
                .find(|view| view.name == name)
                .unwrap()
                .id
        };
        let world = id("World view");
        let rotated = id("Rotated view");
        let speed = id("Speed");
        let logs = id("Recorded logs");
        let future = id("Later map");
        let tabs = model
            .containers
            .values()
            .find(|container| container.kind == rerun_xr_ingest::blueprint::ContainerKind::Tabs)
            .unwrap()
            .id;
        for time in [15, 4, 15, 16, 0, 15] {
            client.time = time;
            let frames = client.scene(&mut hub)?;
            if let Some(subscription) = frames.iter().find(|frame| frame["type"] == "subscription")
            {
                let blueprint = frames
                    .iter()
                    .find(|frame| frame["type"] == "blueprint")
                    .unwrap();
                for id in subscription["views"].as_array().unwrap() {
                    assert!(
                        blueprint["views"]
                            .as_array()
                            .unwrap()
                            .iter()
                            .any(|view| &view["view_id"] == id),
                        "Internal extraction aliases escaped into subscription membership"
                    );
                }
            }
            let values = parts(&frames);
            for image in values.iter().filter(|part| part["kind"] == "image") {
                for key in ["image_layers", "overlay_layers"] {
                    assert!(
                        !image["params"].get(key).is_some_and(Value::is_null),
                        "Projection inserted null optional {key}; strict image readers reject it"
                    );
                }
            }
            let points = |view| {
                values
                    .iter()
                    .find(|p| {
                        p["view_id"] == view
                            && p["kind"] == "points"
                            && p["params"]["entity_path"] == "/world/shared"
                    })
                    .unwrap()
            };
            let a = points(world);
            let b = points(rotated);
            assert_eq!(a["entity_idx"], b["entity_idx"]);
            let history_ids = a["blob_ids"].as_array().unwrap();
            assert!(
                b["blob_ids"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .all(|id| history_ids.contains(id))
            );
            assert_eq!(a["params"]["history_window"], json!([time - 6, time]));
            assert!(
                a["params"]["history_samples"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .all(|sample| sample["sample_time"].as_i64().unwrap() <= time)
            );
            assert_ne!(a["params"]["view_from_root"], b["params"]["view_from_root"]);
            assert_eq!(a["params"]["view_origin"], "/world");
            let boxes = values
                .iter()
                .find(|part| {
                    part["view_id"] == world && part["params"]["entity_path"] == "/world/boxes"
                })
                .context("Missing historical boxes")?;
            let samples = boxes["params"]["history_samples"]
                .as_array()
                .context("Boxes history metadata missing")?;
            assert!(!samples.is_empty());
            assert!(samples.iter().all(|sample| {
                sample["sample_time"]
                    .as_i64()
                    .is_some_and(|sample| sample <= time)
            }));
            if time >= 6 {
                assert!(samples.len() > 1, "Historical boxes lost earlier rows");
            }
            assert!(
                !values
                    .iter()
                    .any(|p| p["params"]["entity_path"] == "/excluded")
            );
            assert!(!values.iter().any(|p| p["view_id"] == logs));
            let series = values
                .iter()
                .find(|p| p["view_id"] == speed && p["kind"] == "series")
                .context("Missing recorded series")?;
            for blob in series["blob_ids"].as_array().unwrap() {
                let bytes = &client.blobs[&blob.as_u64().unwrap()];
                assert_eq!(
                    rerun_xr_protocol::series::SeriesTile::decode(&bytes[24..])?.view_id,
                    speed
                );
            }
        }
        client
            .layout
            .as_mut()
            .unwrap()
            .view_state
            .active_tabs
            .insert(tabs, 1);
        client.subscribed.remove(&speed);
        client.subscribed.insert(logs);
        let values = parts(&client.scene(&mut hub)?);
        assert!(
            values
                .iter()
                .any(|p| p["view_id"] == logs && p["kind"] == "text_log")
        );
        assert!(!values.iter().any(|p| p["view_id"] == speed));
        client
            .layout
            .as_mut()
            .unwrap()
            .view_state
            .active_tabs
            .insert(tabs, 2);
        client.subscribed.remove(&logs);
        client.subscribed.insert(future);
        let values = parts(&client.scene(&mut hub)?);
        assert!(
            values
                .iter()
                .any(|p| p["view_id"] == future && p["kind"] == "view_card")
        );
        client.subscribed = BTreeSet::from([rotated]).into_iter().collect();
        let values = parts(&client.scene(&mut hub)?);
        assert!(!values.is_empty());
        assert!(values.iter().all(|p| p["view_id"] == rotated));
        Ok(())
    }
}
