//! Grouped historical DPTH samples preserve original calibration/color pairing while every
//! camera placement resolves at the current view cursor. One immutable resource may repeat.
use super::*;
use rerun_xr_ingest::blueprint::ViewPlan;
use std::collections::BTreeSet;
pub fn apply(
    client: &ClientSession,
    hub: &mut StoreHub,
    plan: &ViewPlan,
    parts: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
) -> Result<()> {
    if !client.typed_depth {
        return Ok(());
    }
    let store = client
        .store
        .as_deref()
        .context("Missing historical depth recording")?;
    let prospective = plan
        .spatial()
        .flat_map(|(_, view)| {
            view.members
                .iter()
                .filter(|path| view.entity_ranges.get(*path).is_some_and(Option::is_some))
                .cloned()
        })
        .collect::<BTreeSet<_>>();
    if prospective.is_empty() {
        return Ok(());
    }
    let paths = hub.indexed_depth_paths(store, &prospective)?;
    let temporal = hub
        .timeline_info(store)?
        .iter()
        .any(|info| info.name == client.timeline && info.time_type == "temporal");
    let tolerance = if temporal { 34_000_000 } else { 0 };
    let mut candidate = parts.clone();
    let mut resources = crate::shared_blob::BlobMap::new();
    let mut total_samples = 0usize;
    for (view_id, view) in plan.spatial() {
        for path in view.members.intersection(&paths) {
            let Some(window) = view.entity_ranges.get(path).copied().flatten() else {
                continue;
            };
            let entity_idx = *client
                .entities
                .get(path)
                .context("Missing depth source identity")?;
            if client.extraction_scope.as_ref().is_some_and(|scope| {
                !scope
                    .due
                    .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                        view_id: *view_id,
                        entity_idx,
                        class: scene_parts::Class::Depth as u16,
                    })
            }) {
                continue;
            }
            let history = hub.depth_history(
                store,
                &client.timeline,
                client.time,
                path,
                window,
                client.depth_cap.min(client.image_cap),
                client.depth_pixels,
                4096,
            )?;
            let old = candidate
                .iter()
                .find(|part| {
                    part["view_id"] == *view_id
                        && part["entity_idx"] == entity_idx
                        && part["kind"] == "depth"
                })
                .cloned();
            candidate.retain(|part| {
                !(part["view_id"] == *view_id
                    && part["entity_idx"] == entity_idx
                    && part["kind"] == "depth")
            });
            let mut grouped=old.unwrap_or_else(||json!({"view_id":view_id,"entity_idx":entity_idx,"kind":"depth","params":{"entity_path":path,"view_name":view.view.name,"rate_class":"depth","interactive":view.interactive.get(path).copied().unwrap_or(true)}}));
            if let Some(origin) = &view.origin {
                grouped["params"]["view_from_root"] = json!(origin.view_from_root);
                grouped["params"]["view_coordinates"] = json!(origin.coordinates);
                grouped["params"]["view_origin"] = json!(view.view.origin.to_string());
            }
            let mut ids = BTreeSet::new();
            let mut colors = BTreeSet::new();
            let mut samples = Vec::new();
            let mut pixels = 0usize;
            let mut source_pixels = 0usize;
            let mut bounds: Option<([f32; 3], [f32; 3])> = None;
            for panel in history.panels {
                let Some(projection) = &panel.projection else {
                    continue;
                };
                bounds = Some(if let Some((lo, hi)) = bounds {
                    (
                        std::array::from_fn(|i| lo[i].min(projection.bounds_min[i])),
                        std::array::from_fn(|i| hi[i].max(projection.bounds_max[i])),
                    )
                } else {
                    (projection.bounds_min, projection.bounds_max)
                });
                total_samples += 1;
                ensure!(
                    total_samples <= 4096,
                    "Visible depth history exceeds4096sample draws; narrow visible ranges"
                );
                let base = scalar_record(path, entity_idx, &panel, false, &mut resources)?;
                let id = base["blob_ids"][0]
                    .as_u64()
                    .context("Missing depth resource")?;
                ids.insert(id);
                pixels = pixels
                    .checked_add(panel.tile.pixels())
                    .context("Depth history density overflow")?;
                source_pixels = source_pixels
                    .checked_add(panel.source_pixels)
                    .context("Depth history source overflow")?;
                let mut params = serde_json::to_value(projection)?;
                params["color_blob_id"] = Value::Null;
                if let Some(camera) = &panel.registration_camera_path
                    && let Some(image) = hub.registered_color_at(
                        store,
                        &client.timeline,
                        panel.sample_time,
                        camera,
                        panel.source_resolution,
                        panel.registration_image_from_pixel,
                        client.image_pixels,
                        tolerance,
                    )?
                    && let Some(tile) = image.tile
                {
                    let payload = tile.encode()?;
                    let color = blob_id(*b"IMG ", &payload);
                    resources.insert(
                        color,
                        Header {
                            fourcc: *b"IMG ",
                            minor: 0,
                            flags: 0,
                            blob_id: color,
                            entity_idx,
                            payload_len: payload.len().try_into()?,
                        }
                        .encode(&payload)?,
                    );
                    colors.insert(color);
                    params["color_blob_id"] = json!(color);
                    params["color_sample_time"] = json!(image.sample_time);
                    params["color_depth_sample_time"] = json!(panel.sample_time);
                    params["color_max_delta_ns"] = if temporal {
                        json!(tolerance)
                    } else {
                        Value::Null
                    };
                    params["color_max_delta_source"] = json!(tolerance);
                    params["color_entity_path"] = json!(image.path);
                }
                samples.push(
                    json!({"blob_id":id,"sample_time":panel.sample_time,"projection":params}),
                );
                let bytes = resources.values().try_fold(0usize, |n, data| {
                    n.checked_add(data.len())
                        .context("Depth history byte overflow")
                })?;
                ensure!(
                    bytes <= 64 * 1024 * 1024,
                    "Depth history exceeds64MiBencoded admission; narrow visible ranges"
                );
            }
            if samples.is_empty() {
                if !history.reasons.is_empty() {
                    grouped["kind"] = json!("unsupported");
                    grouped["blob_ids"] = json!([]);
                    grouped["resource_blob_ids"] = json!([]);
                    grouped["params"]["reason"] = json!(history.reasons.join("; "));
                    candidate.push(grouped);
                }
                continue;
            }
            if let Some((lo, hi)) = bounds {
                grouped["params"]["bounds_min"] = json!(lo);
                grouped["params"]["bounds_max"] = json!(hi);
            }
            grouped["blob_ids"] = json!(ids);
            grouped["resource_blob_ids"] = json!(colors);
            grouped["params"]["depth_samples"] = json!(samples);
            grouped["params"]["history_window"] = json!(window);
            grouped["params"]["history_reason"] = json!(history.reasons);
            grouped["params"]["rate_class"] = json!("depth");
            grouped["density"] = json!({"source":source_pixels,"delivered":pixels,"unit":"pixels"});
            candidate.push(grouped);
        }
    }
    let depth_draws = candidate
        .iter()
        .filter(|part| part["kind"] == "depth")
        .try_fold(0usize, |count, part| {
            count
                .checked_add(
                    part["params"]["depth_samples"]
                        .as_array()
                        .map_or(1, Vec::len),
                )
                .context("Depth draw count overflow")
        })?;
    let limit = if candidate.iter().any(|part| part["kind"] == "points") {
        client.budget / 2
    } else {
        client.budget
    };
    ensure!(
        depth_draws <= limit,
        "Point budget cannot retain every historical depth sample"
    );
    // A source can repeat identical DPTH bytes, but each row still owns a distinct draw slot.
    blobs.extend(resources);
    *parts = candidate;
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    fn parts(frames: &[Value]) -> Vec<Value> {
        let mut out = Vec::new();
        for source in frames
            .iter()
            .find(|frame| frame["type"] == "scene")
            .unwrap()["entities"]
            .as_array()
            .unwrap()
        {
            let mut primary = source.clone();
            primary.as_object_mut().unwrap().remove("attachments");
            out.push(primary);
            for child in source["attachments"].as_array().into_iter().flatten() {
                let mut part = child.clone();
                part["view_id"] = source["view_id"].clone();
                part["entity_idx"] = source["entity_idx"].clone();
                out.push(part);
            }
        }
        out
    }
    #[test]
    fn recorded_depth_history_has_independent_samples_color_calibration_and_atomic_budget()
    -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::blueprint::fixture::messages_with_depth()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|source| source.recording)
            .context("Missing recording")?
            .store_id;
        let mut client = ClientSession {
            multi_view: true,
            wire_minor: 1,
            recorded_blueprints: true,
            typed_depth: true,
            instance_poses: true,
            rich_series: true,
            ..Default::default()
        };
        client.activate(&hub, store.clone())?;
        client.timeline = "frame".into();
        let mut repeated = None;
        for time in [15, 6, 15] {
            client.time = time;
            let values = parts(&client.scene(&mut hub)?);
            let depth = values
                .iter()
                .find(|part| part["kind"] == "depth")
                .context("Missing accumulated depth")?;
            let samples = depth["params"]["depth_samples"]
                .as_array()
                .context("Missing depth groups")?;
            if time == 15 {
                assert!(
                    samples.len() >= 2,
                    "Depth history only delivered latest row"
                );
            }
            let mut signature = Vec::new();
            for sample in samples {
                let at = sample["sample_time"].as_i64().unwrap();
                assert!(at <= time);
                let id = sample["blob_id"].as_u64().unwrap();
                assert!(depth["blob_ids"].as_array().unwrap().contains(&json!(id)));
                let tile =
                    rerun_xr_protocol::depth::ScalarDepthTile::decode(&client.blobs[&id][24..], 1)?;
                assert_eq!(
                    u16::from_le_bytes(tile.values[..2].try_into()?),
                    1000 + at as u16 * 10
                );
                let projection = &sample["projection"];
                assert!(
                    (projection["root_from_rdf"][9].as_f64().unwrap() - (10.0 + time as f64 * 0.1))
                        .abs()
                        < 1e-5
                );
                assert_eq!(projection["color_sample_time"], sample["sample_time"]);
                let color = projection["color_blob_id"]
                    .as_u64()
                    .context("Historical calibrated RGB missing")?;
                assert!(
                    depth["resource_blob_ids"]
                        .as_array()
                        .unwrap()
                        .contains(&json!(color))
                );
                signature.push((at, id, color));
            }
            if time == 15 {
                if let Some(previous) = &repeated {
                    assert_eq!(previous, &signature);
                } else {
                    repeated = Some(signature);
                }
            }
        }
        let mut candidate_parts = parts(&client.scene(&mut hub)?);
        let original_parts = candidate_parts.clone();
        let mut candidate_resources = crate::shared_blob::BlobMap::new();
        let mut rejected = client.clone();
        rejected.budget = 1;
        let subscriptions = client.subscribed.iter().copied().collect();
        let plan = hub
            .recorded_view_plan(
                &store,
                "frame",
                15,
                &subscriptions,
                &client.layout.as_ref().unwrap().view_state,
            )?
            .unwrap();
        assert!(
            apply(
                &rejected,
                &mut hub,
                &plan,
                &mut candidate_parts,
                &mut candidate_resources
            )
            .is_err()
        );
        assert_eq!(candidate_parts, original_parts);
        assert!(candidate_resources.is_empty());
        Ok(())
    }
}
