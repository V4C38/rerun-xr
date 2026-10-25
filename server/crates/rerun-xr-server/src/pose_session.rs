//! Shared source-local poses, independent of geometry sampling and view membership.
use super::*;
use rerun_xr_ingest::pose_options::{GeometryOptions, admit_poses};
use std::collections::{BTreeMap, BTreeSet};

pub struct Plan {
    pub options: GeometryOptions,
    pub resources: BTreeMap<String, (u64, usize)>,
    pub facts: BTreeMap<String, Value>,
    pub suppressed: Vec<(String, String)>,
}
impl Plan {
    pub fn attach(&self, path: &str, params: &mut Value, resources: &mut Vec<u64>) {
        if let Some(&(id, count)) = self.resources.get(path) {
            params["pose_blob_id"] = json!(id);
            params["pose_count"] = json!(count);
            resources.push(id);
            if let Some(facts) = self.facts.get(path) {
                params["pose_delivery"] = facts.clone();
            }
        }
    }
    pub fn copies(&self, path: &str) -> usize {
        self.resources
            .get(path)
            .map_or(1, |(_, count)| (*count).max(1))
    }
}
pub fn prepare(
    client: &ClientSession,
    hub: &mut StoreHub,
    visible: bool,
    paths: &[String],
    blobs: &mut crate::shared_blob::BlobMap,
) -> Result<Plan> {
    let mut plan = Plan {
        options: GeometryOptions {
            canonical_meshes: client.instance_poses,
            canonical_placements: client.placement_updates,
            world_arrows: client.arrow_radii && client.wire_minor >= 1,
            capsule_dimensions: client.capsule_dimensions,
            max_instances: client.instance_budget,
            max_mesh_triangles: client.triangle_budget,
            ..Default::default()
        },
        resources: BTreeMap::new(),
        facts: BTreeMap::new(),
        suppressed: Vec::new(),
    };
    if !visible {
        return Ok(plan);
    }
    let store = client.store.as_deref().context("No recording")?;
    let mut entities = hub.instance_poses_at(
        store,
        &client.timeline,
        client.time,
        None,
        client.transform_cap,
        client.pose_budget,
    )?;
    let inventory = hub.inventory();
    let source = inventory
        .as_array()
        .into_iter()
        .flatten()
        .find(|entry| entry["store_id"].as_str() == Some(store));
    entities.retain_mut(|entity| {
        let fields = source
            .and_then(|entry| entry["entities"].get(&entity.path))
            .and_then(Value::as_array);
        let has = |kind: &str| {
            fields.is_some_and(|fields| {
                fields
                    .iter()
                    .filter_map(Value::as_str)
                    .any(|field| field.starts_with(&format!("rerun.archetypes.{kind}:")))
            })
        };
        if [
            "Points3D",
            "Mesh3D",
            "Asset3D",
            "Boxes3D",
            "Ellipsoids3D",
            "Capsules3D",
            "Cylinders3D",
            "Cones3D",
            "GaussianSplats3D",
        ]
        .iter()
        .any(|kind| has(kind))
        {
            return true;
        }
        if [
            "LineStrips3D",
            "Arrows3D",
            "GridMap",
            "VoxelGridMap",
            "Volume3D",
            "Image",
            "EncodedImage",
            "SegmentationImage",
        ]
        .iter()
        .any(|kind| has(kind))
        {
            entity.local_from_instances.truncate(1);
            if let Some(trs) = &mut entity.trs {
                trs.truncate(1);
            }
            return true;
        }
        // Camera/depth and 2D coordinates do not consume instance poses.
        false
    });
    let mut allowed = paths.iter().cloned().collect::<BTreeSet<_>>();
    if !client.instance_poses {
        for entity in entities {
            if !entity.local_from_instances.is_empty() || entity.reason.is_some() {
                allowed.remove(&entity.path);
                plan.suppressed.push((entity.path, "InstancePoses3D requires negotiated protocol minor 1 instance_poses; source geometry suppressed".into()));
            }
        }
        plan.options.visible_paths = Some(allowed);
        return Ok(plan);
    }
    entities.sort_by(|a, b| {
        (a.source_hz != 0.)
            .cmp(&(b.source_hz != 0.))
            .then_with(|| a.path.cmp(&b.path))
    });
    let admissions = admit_poses(
        entities
            .iter()
            .map(|e| (e.path.clone(), e.local_from_instances.len())),
        client.pose_budget,
        32768,
    )?;
    for (entity, admission) in entities.into_iter().zip(admissions) {
        // Failed transforms cannot silently substitute identity placement.
        if admission.suppressed
            || (entity.reason.is_some() && entity.local_from_instances.is_empty())
        {
            allowed.remove(&entity.path);
            plan.suppressed.push((
                entity.path,
                entity.reason.unwrap_or_else(|| {
                    "Global pose budget exhausted; source geometry suppressed".into()
                }),
            ));
            continue;
        }
        if entity.local_from_instances.is_empty() {
            continue;
        }
        let values = entity
            .local_from_instances
            .into_iter()
            .take(admission.keep)
            .collect::<Vec<_>>();
        let payload = rerun_xr_protocol::poses::PosePayload::from_affines(&values)?.encode(1)?;
        let id = blob_id(*b"POSE", &payload);
        blobs.entry(id).or_insert(
            Header {
                fourcc: *b"POSE",
                minor: 1,
                flags: 0,
                blob_id: id,
                entity_idx: client.entities[&entity.path],
                payload_len: payload.len().try_into()?,
            }
            .encode(&payload)?
            .into(),
        );
        plan.facts.insert(entity.path.clone(), json!({"source_count":entity.source_count,"delivered_count":values.len(),"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz,"sample_time":entity.sample_time,"reason":entity.reason,"selection":"first source instances"}));
        plan.resources
            .insert(entity.path.clone(), (id, values.len()));
        plan.options.poses.insert(entity.path, values);
    }
    plan.options.visible_paths = Some(allowed);
    Ok(plan)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn parts(scene: &Value) -> Vec<Value> {
        scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .flat_map(|entity| {
                let mut result = vec![entity.clone()];
                for attachment in entity["attachments"].as_array().into_iter().flatten() {
                    let mut part = attachment.clone();
                    part["entity_idx"] = entity["entity_idx"].clone();
                    result.push(part);
                }
                result
            })
            .collect()
    }
    fn scene(client: &mut ClientSession, hub: &mut StoreHub, time: i64) -> Result<Vec<Value>> {
        client.time = time;
        let frames = client.scene(hub)?;
        Ok(parts(
            frames
                .iter()
                .find(|f| f["type"] == "scene")
                .context("Missing scene")?,
        ))
    }
    #[test]
    fn sdk_pose_source_replays_shared_geometry_current_frames_clears_and_reverse() -> Result<()> {
        let root = std::env::var_os("RERUN_XR_BUILDS")
            .map(PathBuf::from)
            .context("Run through scripts/dev to keep fixture resources external")?
            .join("m2/pose-server-regression");
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::pose_fixture::fixture(&root)? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .context("Missing fixture store")?
            .store_id;
        let mut client = ClientSession {
            instance_poses: true,
            capsule_dimensions: true,
            wire_minor: 1,
            entity_attachments: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        let initial = scene(&mut client, &mut hub, 0)?;
        let point = initial
            .iter()
            .find(|p| p["kind"] == "points" && p["params"]["entity_path"] == "/world/mixed")
            .context("Missing posed points")?;
        let idx = point["entity_idx"].clone();
        let point_id = point["blob_ids"][0].as_u64().unwrap();
        let pose_id = point["params"]["pose_blob_id"].as_u64().unwrap();
        let pose = rerun_xr_protocol::poses::PosePayload::decode(&client.blobs[&pose_id][24..], 1)?;
        assert!(
            matches!(pose,rerun_xr_protocol::poses::PosePayload::Affine(ref values) if values.len()==2)
        );
        let mesh_id = initial
            .iter()
            .filter(|p| p["kind"] == "mesh")
            .flat_map(|p| p["params"]["mesh_draws"].as_array().into_iter().flatten())
            .find(|d| d["pose_blob_id"].is_u64())
            .context("No canonical posed mesh draw")?["blob_id"]
            .as_u64()
            .unwrap();
        let moved = scene(&mut client, &mut hub, 5)?;
        let moved_point = moved
            .iter()
            .find(|p| p["kind"] == "points" && p["entity_idx"] == idx)
            .unwrap();
        assert_eq!(moved_point["blob_ids"][0], point_id);
        assert_eq!(moved_point["params"]["pose_blob_id"], pose_id);
        assert_ne!(
            moved_point["params"]["root_from_geometry"],
            point["params"]["root_from_geometry"]
        );
        assert!(client.blobs.contains_key(&mesh_id));
        let reset = scene(&mut client, &mut hub, 10)?;
        let reset_point = reset
            .iter()
            .find(|p| p["kind"] == "points" && p["entity_idx"] == idx)
            .unwrap();
        assert_eq!(reset_point["params"]["pose_count"], 1);
        assert_eq!(reset_point["blob_ids"][0], point_id);
        let cleared_pose = scene(&mut client, &mut hub, 12)?;
        let clear_point = cleared_pose
            .iter()
            .find(|p| p["kind"] == "points" && p["entity_idx"] == idx)
            .unwrap();
        assert!(clear_point["params"]["pose_blob_id"].is_null());
        assert_eq!(clear_point["blob_ids"][0], point_id);
        let cleared = scene(&mut client, &mut hub, 20)?;
        assert!(
            !cleared
                .iter()
                .any(|p| p["kind"] == "points" && p["entity_idx"] == idx)
        );
        for time in [30, 5, 12, 0] {
            let replay = scene(&mut client, &mut hub, time)?;
            let restored = replay
                .iter()
                .find(|p| p["kind"] == "points" && p["entity_idx"] == idx)
                .context("Reverse seek lost source identity")?;
            assert_eq!(restored["blob_ids"][0], point_id);
        }
        let published = Arc::clone(&client.blobs);
        let mut candidate = client.clone();
        candidate.budget(None, Some(json!({"max_triangles":1})))?;
        assert!(candidate.scene(&mut hub).is_err());
        assert!(Arc::ptr_eq(&published, &client.blobs));
        let mut legacy = ClientSession::default();
        legacy.activate(&hub, client.store.clone().unwrap())?;
        let unsupported = scene(&mut legacy, &mut hub, 0)?;
        assert!(unsupported.iter().any(|part| {
            part["params"]["entity_path"] == "/world/mixed"
                && part["kind"] == "unsupported"
                && part["params"]["reason"]
                    .as_str()
                    .is_some_and(|reason| reason.contains("requires negotiated protocol minor 1"))
        }));
        assert!(
            !unsupported
                .iter()
                .any(|part| part["params"]["entity_path"] == "/world/mixed"
                    && part["kind"] == "points"),
            "Legacy client silently rendered posed geometry at identity"
        );
        let identity = scene(&mut legacy, &mut hub, 12)?;
        assert!(
            identity
                .iter()
                .any(|part| part["params"]["entity_path"] == "/world/mixed"
                    && part["kind"] == "points"),
            "Cleared poses did not restore compatible legacy geometry"
        );
        client.visible = false;
        assert!(client.scene(&mut hub)?.iter().all(|f| f["type"] != "scene"));
        assert!(Arc::ptr_eq(&published, &client.blobs));
        Ok(())
    }
    #[test]
    fn pose_budgets_validate_transactionally_and_keep_transform_floor() -> Result<()> {
        let mut client = ClientSession::default();
        client.budget(
            Some(json!({"transforms":12})),
            Some(json!({"max_instance_poses":512})),
        )?;
        for (rates, budgets) in [
            (json!({"transforms":31}), json!({"max_instance_poses":1})),
            (json!({"transforms":1.5}), json!({"max_instance_poses":1})),
            (json!({"transforms":4}), json!({"max_instance_poses":0})),
            (json!({"transforms":4}), json!({"max_instance_poses":32769})),
        ] {
            assert!(client.budget(Some(rates), Some(budgets)).is_err());
            assert_eq!((client.transform_cap, client.pose_budget), (12, 512));
        }
        client.min_rate = 2.;
        assert!(client.budget(Some(json!({"transforms":1})), None).is_err());
        assert_eq!(client.transform_cap, 12);
        Ok(())
    }
}
