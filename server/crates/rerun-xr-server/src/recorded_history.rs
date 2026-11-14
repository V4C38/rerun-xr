//! Bounded visible-window point delivery, prior to SceneParts retention and aggregate validation.
//! Source sample bytes are content-addressed independently of presentation view and current TF.
use super::*;
use rerun_xr_ingest::{blueprint::ViewPlan, pose_options::GeometryOptions};
use std::collections::BTreeSet;

/// Proportional admission with mandatory presence for every sampled row/pose.
/// Refuses an unattainable window atomically rather than silently losing early scans.
pub fn quotas(demand: &[usize], minimum: &[usize], budget: usize) -> Result<Vec<usize>> {
    ensure!(
        demand.len() == minimum.len(),
        "History admission dimensions differ"
    );
    let required = minimum.iter().try_fold(0usize, |n, &v| {
        n.checked_add(v).context("History minimum overflow")
    })?;
    ensure!(
        minimum.iter().zip(demand).all(|(m, d)| m <= d),
        "Invalid history minimum"
    );
    ensure!(
        required <= budget,
        "Point budget cannot retain every sampled history row and pose"
    );
    let capacity = demand
        .iter()
        .zip(minimum)
        .map(|(d, m)| d - m)
        .collect::<Vec<_>>();
    let total = capacity.iter().try_fold(0usize, |n, &v| {
        n.checked_add(v).context("History demand overflow")
    })?;
    let available = (budget - required).min(total);
    let mut out = minimum.to_vec();
    if total > 0 {
        let mut used = 0;
        for (i, &value) in capacity.iter().enumerate() {
            let extra = ((value as u128) * (available as u128) / (total as u128)) as usize;
            out[i] += extra;
            used += extra;
        }
        let mut left = available - used;
        for (i, &value) in demand.iter().enumerate() {
            if left == 0 {
                break;
            }
            if out[i] < value {
                out[i] += 1;
                left -= 1;
            }
        }
        ensure!(left == 0, "History remainder admission failed");
    }
    Ok(out)
}

/// Preserve source row payloads when the entire history fits. Otherwise retain
/// the existing equal-row cap, including its deterministic remainder order.
fn row_quotas(demand: &[usize], budget: usize) -> Result<Vec<usize>> {
    let total = demand.iter().try_fold(0usize, |sum, &count| {
        sum.checked_add(count)
            .context("History row demand overflow")
    })?;
    if total <= budget || demand.is_empty() {
        return Ok(demand.to_vec());
    }
    let per_row = budget / demand.len();
    let remainder = budget % demand.len();
    Ok(demand
        .iter()
        .enumerate()
        .map(|(index, &count)| count.min(per_row + usize::from(index < remainder)))
        .collect())
}

/// Call with uncoalesced **actual view-ID** parts after recorded projection, before the single
/// SceneParts::prepare(due)/resource-retention/aggregate-cap transaction. `parts` must contain
/// retained non-due point parts too, or the caller must subtract their costs from `point_budget`.
/// No update is committed to either caller argument until every window/resource validates.
pub fn points(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    plan: &ViewPlan,
    parts: &mut Vec<Value>,
    point_budget: usize,
    blobs: &mut crate::shared_blob::BlobMap,
    poses: &pose_session::Plan,
) -> Result<()> {
    let store = client
        .store
        .as_deref()
        .context("Missing history recording")?;
    let mut candidate = parts.clone();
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
    let indexed = hub.indexed_point_paths(store, &prospects)?;
    for (view_id, view) in plan.spatial() {
        for path in view.members.intersection(&indexed) {
            if view.entity_ranges.get(path).is_none_or(Option::is_none)
                || poses.suppressed.iter().any(|(source, _)| source == path)
            {
                continue;
            }
            let entity_idx = *client
                .entities
                .get(path)
                .context("Missing stable history source identity")?;
            if client.extraction_scope.as_ref().is_some_and(|scope| {
                !scope
                    .due
                    .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                        view_id: *view_id,
                        entity_idx,
                        class: scene_parts::Class::Points as u16,
                    })
            }) {
                continue;
            }
            if candidate.iter().any(|part| {
                part["view_id"] == *view_id
                    && part["entity_idx"] == entity_idx
                    && part["kind"] == "points"
            }) {
                continue;
            }
            let mut part = json!({"view_id":view_id,"entity_idx":entity_idx,"kind":"points","blob_ids":[],"params":{"entity_path":path,"rate_class":"points","interactive":view.interactive.get(path).copied().unwrap_or(true),"root_from_geometry":rerun_xr_ingest::pose_options::IDENTITY},"density":{"source":0,"delivered":0,"unit":"points"}});
            if let Some(origin) = &view.origin {
                part["params"]["view_from_root"] = json!(origin.view_from_root);
                part["params"]["view_coordinates"] = json!(origin.coordinates);
                part["params"]["view_origin"] = json!(view.view.origin.to_string());
            }
            let mut resources = Vec::new();
            poses.attach(path, &mut part["params"], &mut resources);
            part["resource_blob_ids"] = json!(resources);
            candidate.push(part);
        }
    }
    let indices = candidate
        .iter()
        .enumerate()
        .filter(|(_, part)| part["kind"] == "points")
        .map(|(i, _)| i)
        .collect::<Vec<_>>();
    if !indices
        .iter()
        .any(|&i| window(plan, &candidate[i]).is_some())
    {
        return Ok(());
    }
    ensure!(
        indices.len() <= 4096,
        "Recorded history exceeds point presentation bound"
    );
    let mut admission = Vec::new();
    let mut demand = Vec::new();
    let mut minimum = Vec::new();
    let mut frame_count = 0usize;
    for &index in &indices {
        let part = &candidate[index];
        let path = part["params"]["entity_path"]
            .as_str()
            .context("Missing history source path")?;
        let copies = part["params"]["pose_count"].as_u64().unwrap_or(1).max(1) as usize;
        let range = window(plan, part);
        let (rows, count) = if let Some(range) = range {
            let history = hub.point_history_plan(
                store,
                &client.timeline,
                client.time,
                path,
                range,
                client.cap,
                4096,
            )?;
            (
                history.samples.len(),
                history.samples.iter().try_fold(0usize, |n, v| {
                    n.checked_add(v.source_instances)
                        .context("Point history density overflow")
                })?,
            )
        } else {
            (
                usize::from(part["density"]["delivered"].as_u64().unwrap_or(0) > 0),
                part["density"]["delivered"].as_u64().unwrap_or(0) as usize / copies,
            )
        };
        frame_count = frame_count
            .checked_add(rows)
            .context("History frame overflow")?;
        ensure!(
            frame_count <= 4096,
            "Visible point history exceeds4096source-row presentations; narrow visible ranges"
        );
        demand.push(
            count
                .checked_mul(copies)
                .context("Posed point history overflow")?,
        );
        minimum.push(
            rows.checked_mul(copies)
                .context("Posed point history minimum overflow")?,
        );
        admission.push((index, path.to_owned(), copies, range));
    }
    let quotas = quotas(&demand, &minimum, point_budget)?;
    let mut resources = crate::shared_blob::BlobMap::new();
    let mut encoded_bytes = 0usize;
    let mut represented = BTreeSet::new();
    for ((index, path, copies, range), quota) in admission.into_iter().zip(quotas) {
        let quota = quota / copies;
        let (frames, source_points, history_reason) = if let Some(range) = range {
            if quota == 0 {
                (vec![], 0, None)
            } else {
                let history = hub.point_history(
                    store,
                    &client.timeline,
                    client.time,
                    &path,
                    range,
                    client.cap,
                    quota,
                )?;
                (history.frames, history.source_points, history.plan.reason)
            }
        } else {
            let options = GeometryOptions {
                canonical_meshes: true,
                visible_paths: Some(BTreeSet::from([path.clone()])),
                ..Default::default()
            };
            let (_, frames) = hub.points_at_with_options(
                store,
                &client.timeline,
                client.time,
                client.cap,
                &options,
            )?;
            let count = frames.iter().map(|frame| frame.points.len()).sum();
            (frames, count, None)
        };
        let part = &mut candidate[index];
        let mut ids = Vec::new();
        let mut rows = Vec::new();
        let mut delivered = 0usize;
        let mut reasons = Vec::new();
        let row_limits = row_quotas(
            &frames
                .iter()
                .map(|frame| frame.points.len())
                .collect::<Vec<_>>(),
            quota,
        )?;
        for (ordinal, frame) in frames.into_iter().enumerate() {
            let keep = row_limits[ordinal];
            let mut row_ids = Vec::new();
            let tiles = if client.wire_minor >= 1 {
                frame.encoded_tiles(keep)?
            } else {
                frame.encoded_tiles_legacy(keep)?
            };
            for (minor, payload) in tiles {
                let id = blob_id(*b"PNTS", &payload);
                let bytes = Header {
                    fourcc: *b"PNTS",
                    minor: minor as u16,
                    flags: 0,
                    blob_id: id,
                    entity_idx: part["entity_idx"]
                        .as_u64()
                        .context("Missing history source ID")?
                        .try_into()?,
                    payload_len: payload.len().try_into()?,
                }
                .encode(&payload)?;
                if !resources.contains_key(&id) {
                    encoded_bytes = encoded_bytes
                        .checked_add(bytes.len())
                        .context("History resource size overflow")?;
                }
                ensure!(
                    encoded_bytes <= 64 * 1024 * 1024,
                    "Visible point history exceeds64MiBencoded resource admission"
                );
                resources.insert(id, bytes);
                ids.push(id);
                row_ids.push(id);
            }
            delivered += keep;
            if let Some(reason) = &frame.reason
                && reasons.len() < 16
                && !reasons.contains(reason)
            {
                reasons.push(reason.clone());
            }
            rows.push(json!({"sample_time":frame.sample_time,"blob_ids":row_ids,"points":keep,"reason":frame.reason}));
            // Every row uses the CURRENT source placement. History never replays old robot TF.
            part["params"]["root_from_geometry"] = json!(frame.root_from_geometry);
        }
        if !ids.is_empty() {
            represented.insert((
                part["view_id"].as_u64().unwrap(),
                part["entity_idx"].as_u64().unwrap(),
            ));
        } else if !reasons.is_empty() {
            part["kind"] = json!("unsupported");
        }
        if !reasons.is_empty() {
            part["params"]["reason"] = json!(reasons.join("; "));
        }
        part["blob_ids"] = json!(ids);
        part["params"]["history_samples"] = json!(rows);
        part["params"]["history_window"] = json!(range);
        part["params"]["history_reason"] = json!(history_reason);
        part["density"] = json!({"source":source_points.checked_mul(copies).context("History density overflow")?,"delivered":delivered.checked_mul(copies).context("History delivered density overflow")?,"unit":"points"});
    }
    // Headers and payloads validated; publish all resources/parts together. The surrounding
    // session candidate still performs aggregate texture/triangle/point/instance admission.
    blobs.extend(resources);
    candidate.retain(|part| {
        !(part["kind"] == "unsupported"
            && represented.contains(&(
                part["view_id"].as_u64().unwrap_or(0),
                part["entity_idx"].as_u64().unwrap_or(0),
            ))
            && part["params"]["archetypes"]
                .as_array()
                .is_some_and(|types| types.len() == 1 && types[0] == "rerun.archetypes.Points3D"))
    });
    *parts = candidate;
    Ok(())
}
fn window(plan: &ViewPlan, part: &Value) -> Option<[i64; 2]> {
    let id = part["view_id"].as_u64()? as u32;
    let path = part["params"]["entity_path"].as_str()?;
    plan.views
        .get(&id)?
        .entity_ranges
        .get(path)
        .copied()
        .flatten()
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn full_history_keeps_unequal_source_rows_and_constrained_policy() -> Result<()> {
        assert_eq!(row_quotas(&[2, 8], 10)?, vec![2, 8]);
        assert_eq!(row_quotas(&[8, 4], 12)?, vec![8, 4]);
        assert_eq!(row_quotas(&[2, 8], 7)?, vec![2, 3]);
        assert_eq!(row_quotas(&[], 0)?, Vec::<usize>::new());
        Ok(())
    }

    #[test]
    fn overlapping_full_windows_reuse_original_unequal_row_blob_ids() -> Result<()> {
        use re_sdk_types::archetypes as a;
        let (recording, storage) =
            re_sdk::RecordingStreamBuilder::new("unequal_history_blob_reuse").memory()?;
        // Sequence sampling uses a 30 Hz clock; align rows to the 10 Hz cap
        // so this density/identity regression does not discard a partial bucket.
        for (time, count) in [(0i64, 2usize), (3, 8), (6, 4)] {
            recording.set_time_sequence("frame", time);
            recording.log(
                "world/points",
                &a::Points3D::new(
                    (0..count).map(|index| [time as f32 * 10. + index as f32 * 0.1, 1., 2.]),
                )
                .with_radii([0.02f32]),
            )?;
        }
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .context("Missing unequal history fixture store")?
            .store_id;
        let mut common = Vec::new();
        for (cursor, window, budget, expected) in
            [(3, [0, 3], 10, vec![2, 8]), (6, [3, 6], 12, vec![8, 4])]
        {
            let history =
                hub.point_history(&store, "frame", cursor, "/world/points", window, 10, budget)?;
            let counts = history
                .frames
                .iter()
                .map(|frame| frame.points.len())
                .collect::<Vec<_>>();
            assert_eq!(counts, expected);
            let limits = row_quotas(&counts, budget)?;
            assert_eq!(limits, expected);
            let mut ids = Vec::new();
            for (frame, keep) in history.frames.into_iter().zip(limits) {
                if frame.sample_time == 3 {
                    for (_, payload) in frame.encoded_tiles(keep)? {
                        ids.push(blob_id(*b"PNTS", &payload));
                    }
                }
            }
            assert!(!ids.is_empty());
            common.push(ids);
        }
        assert_eq!(common[0], common[1]);
        let constrained = hub.point_history(&store, "frame", 3, "/world/points", [0, 3], 10, 7)?;
        assert_eq!(
            constrained
                .frames
                .iter()
                .map(|frame| frame.points.len())
                .collect::<Vec<_>>(),
            vec![2, 3]
        );
        Ok(())
    }
    #[test]
    fn history_presence_is_reserved_before_proportional_density() -> Result<()> {
        assert_eq!(quotas(&[300, 20], &[3, 2], 10)?, vec![8, 2]);
        assert!(quotas(&[300, 20], &[3, 2], 4).is_err());
        assert!(quotas(&[1], &[2], 10).is_err());
        assert_eq!(quotas(&[2, 0], &[1, 0], 100)?, vec![2, 0]);
        Ok(())
    }
    #[test]
    fn future_only_history_keeps_original_rows_current_poses_and_transactional_budget() -> Result<()>
    {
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
        let mut client = ClientSession {
            wire_minor: 1,
            recorded_blueprints: true,
            multi_view: true,
            instance_poses: true,
            ..Default::default()
        };
        client.activate(&hub, store.clone())?;
        client.timeline = "frame".into();
        client.time = 0;
        let model = client.layout.as_ref().unwrap().recorded.as_ref().unwrap();
        let view = model
            .views
            .values()
            .find(|view| view.name == "World view")
            .unwrap()
            .id;
        let mut plan = hub
            .recorded_view_plan(
                &store,
                "frame",
                0,
                &BTreeSet::from([view]),
                &Default::default(),
            )?
            .unwrap();
        plan.views
            .get_mut(&view)
            .unwrap()
            .entity_ranges
            .insert("/world/shared".into(), Some([3, 9]));
        let poses = pose_session::Plan {
            options: Default::default(),
            resources: Default::default(),
            facts: Default::default(),
            suppressed: vec![],
        };
        let mut parts = vec![];
        let mut resources = crate::shared_blob::BlobMap::new();
        points(
            &mut client,
            &mut hub,
            &plan,
            &mut parts,
            100,
            &mut resources,
            &poses,
        )?;
        let part = parts
            .iter()
            .find(|part| part["params"]["entity_path"] == "/world/shared")
            .context("Future geometry omitted despite visible range")?;
        let samples = part["params"]["history_samples"].as_array().unwrap();
        assert_eq!(
            samples
                .iter()
                .map(|sample| sample["sample_time"].as_i64().unwrap())
                .collect::<Vec<_>>(),
            vec![3, 6, 9]
        );
        assert_eq!(part["density"]["delivered"], 9);
        assert_eq!(part["params"]["root_from_geometry"][9], 10.);
        for sample in samples {
            let time = sample["sample_time"].as_i64().unwrap();
            let mut positions = Vec::new();
            for id in sample["blob_ids"].as_array().unwrap() {
                let bytes = &resources[&id.as_u64().unwrap()];
                let header = Header::decode(bytes)?;
                let (tile, _) =
                    rerun_xr_protocol::point_style::decode(&bytes[24..], header.minor as u8)?;
                positions.extend(tile.points.iter().map(|point| point.position[0]));
            }
            assert!(
                positions
                    .iter()
                    .any(|x| (*x - (1. + time as f32 * 0.01)).abs() < 1e-4)
            );
        }
        let accepted = parts.clone();
        let count = resources.len();
        assert!(
            points(
                &mut client,
                &mut hub,
                &plan,
                &mut parts,
                2,
                &mut resources,
                &poses
            )
            .is_err()
        );
        assert_eq!(parts, accepted);
        assert_eq!(resources.len(), count);
        Ok(())
    }
}
