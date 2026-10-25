//! Entire splat class admission/negotiation. Session transactions clone this
//! state before extraction; rejected budgets preserve the last valid scene.
use super::*;
use rerun_xr_ingest::splats::{budget, data::ImportanceView};
use std::collections::BTreeSet;
#[derive(Clone)]
pub struct Settings {
    pub enabled: bool,
    pub cap: u32,
    pub max_splats: usize,
    pub degree: u8,
    pub gpu_bytes: usize,
    pub view: Option<ImportanceView>,
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            enabled: false,
            cap: 5,
            max_splats: 1_000_000,
            degree: 0,
            gpu_bytes: 256 * 1024 * 1024,
            view: None,
        }
    }
}
impl Settings {
    pub fn view_key(&self) -> u64 {
        use std::hash::{Hash, Hasher};
        let mut h = std::collections::hash_map::DefaultHasher::new();
        if let Some(v) = self.view {
            v.view_from_object.map(f64::to_bits).hash(&mut h);
            v.focal.map(f64::to_bits).hash(&mut h);
            v.tan_half_fov.map(f64::to_bits).hash(&mut h);
            h.finish()
        } else {
            0
        }
    }
    pub fn updated(
        &self,
        rates: Option<&Value>,
        budgets: Option<&Value>,
        minimum: f64,
    ) -> Result<Self> {
        let mut n = self.clone();
        if let Some(v) = rates.and_then(|v| v.get("splats")) {
            n.cap = v.as_u64().context("splats must be unsigned")?.try_into()?;
            ensure!(
                (1..=5).contains(&n.cap) && f64::from(n.cap) >= minimum,
                "splats must be min_rates..5"
            );
        }
        for (key, target, lo, hi) in [
            ("max_splats", &mut n.max_splats, 1, 1_000_000),
            (
                "max_splat_gpu_bytes",
                &mut n.gpu_bytes,
                8 * 1024 * 1024,
                256 * 1024 * 1024,
            ),
        ] {
            if let Some(v) = budgets.and_then(|v| v.get(key)) {
                *target = v
                    .as_u64()
                    .with_context(|| format!("{key} must be unsigned"))?
                    .try_into()?;
                ensure!((lo..=hi).contains(target), "{key} outside supported bounds");
            }
        }
        if let Some(v) = budgets.and_then(|v| v.get("max_splat_sh_degree")) {
            n.degree = v
                .as_u64()
                .context("SH degree must be unsigned")?
                .try_into()?;
            ensure!(n.degree <= 3, "SH degree must be0..3");
        }
        Ok(n)
    }
}
#[derive(Clone)]
pub struct Epoch {
    pub identity: u64,
    pub ranking_key: u64,
    pub keep: usize,
    pub degree: u8,
    pub copies: usize,
    pub poses: usize,
    pub bytes: usize,
}
pub fn extract(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    spatial: bool,
    options: (
        &rerun_xr_ingest::pose_options::GeometryOptions,
        &rerun_xr_ingest::pose_options::GeometryOptions,
    ),
    entities: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<()> {
    if !client.splat.enabled || !spatial {
        return Ok(());
    }
    entities.retain(|e| {
        e["kind"] != "unsupported"
            || e["params"]["reason"].as_str()
                != Some(
                    "Archetype not implemented in local viewer: rerun.archetypes.GaussianSplats3D",
                )
    });
    let (source_options, transform_options) = options;
    let mut refreshed = source_options.clone();
    if let (Some(paths), Some(scope)) = (&mut refreshed.visible_paths, &client.extraction_scope) {
        for (path, epoch) in &client.splat_epochs {
            let transform_due = scope.allows(scene_parts::Class::Transforms, path)
                && transform_options
                    .visible_paths
                    .as_ref()
                    .is_none_or(|v| v.contains(path));
            if transform_due
                && hub
                    .splat_transforms_at(
                        client.store.as_deref().context("No recording")?,
                        &client.timeline,
                        client.time,
                        path,
                        epoch.degree,
                        transform_options,
                    )
                    .is_ok_and(|m| m.len() != epoch.poses)
            {
                paths.insert(path.clone());
            }
        }
        for part in client.scene_parts.values().into_iter().filter(|p| {
            scene_parts::Class::of(p) == scene_parts::Class::Splats && p["kind"] == "unsupported"
        }) {
            if let Some(path) = part["params"]["entity_path"].as_str()
                && scope.allows(scene_parts::Class::Transforms, path)
            {
                paths.insert(path.to_string());
            }
        }
    }
    let options = &refreshed;
    let store = client.store.clone().context("No recording")?;
    let visible = client
        .entities
        .keys()
        .filter(|p| {
            options
                .visible_paths
                .as_ref()
                .is_none_or(|v| v.contains(*p))
        })
        .cloned()
        .collect::<BTreeSet<_>>();
    let mut candidates = hub.splat_candidates_at(
        &store,
        &client.timeline,
        client.time,
        client.splat.cap,
        client.splat.degree,
        &visible,
        options,
    )?;
    let recorded_plan = client.recorded_plan.clone();
    let view_copies = |path: &str| {
        recorded_plan.as_ref().map_or(1, |plan| {
            plan.spatial()
                .filter(|(_, view)| view.members.contains(path))
                .count()
        })
    };
    candidates.retain(|candidate| view_copies(&candidate.path) > 0);
    let mut inputs = candidates
        .iter()
        .filter(|c| c.reason.is_none())
        .map(|c| budget::Candidate {
            path: c.path.clone(),
            source_count: c.source_count,
            copies: c.copies * view_copies(&c.path),
            degree: c.source_degree.min(client.splat.degree),
            static_data: c.static_data,
            overlap_gpu_bytes: 0,
        })
        .collect::<Vec<_>>();
    let retained = client
        .splat_epochs
        .iter()
        .filter(|(path, _)| {
            client.extraction_scope.is_some() && !candidates.iter().any(|c| &c.path == *path)
        })
        .map(|(_, e)| e)
        .collect::<Vec<_>>();
    let count_available = client
        .splat
        .max_splats
        .checked_sub(retained.iter().map(|e| e.keep * e.copies).sum::<usize>())
        .context("Retained splat count exceeds budget")?;
    let bytes_available = client
        .splat
        .gpu_bytes
        .checked_sub(retained.iter().map(|e| e.bytes).sum::<usize>())
        .context("Retained splat residency exceeds budget")?;
    let allocate = |inputs: &[budget::Candidate]| -> Result<budget::Plan> {
        if inputs.is_empty() {
            return Ok(budget::Plan {
                quotas: Default::default(),
                rendered_splats: 0,
                resident_bytes: 0,
                reduced: false,
            });
        }
        budget::plan(inputs, count_available, bytes_available)
    };
    let mut plan = allocate(&inputs)?;
    // Old/new geometry and sort headroom is required even on paused seeks and
    // static density/SH changes. Identical IDs/configuration are resident once.
    for _ in 0..=inputs.len() {
        let mut changed = false;
        for input in &mut inputs {
            if let Some(old) = client.splat_epochs.get(&input.path) {
                let candidate = candidates.iter().find(|c| c.path == input.path).unwrap();
                let changed_epoch = old.identity != candidate.source_identity
                    || old.ranking_key
                        != if client.splat.view.is_some() {
                            client.splat.view_key() ^ candidate.transform_identity
                        } else {
                            0
                        }
                    || old.keep != plan.quotas[&input.path]
                    || old.degree != input.degree
                    || old.copies != input.copies;
                if changed_epoch && input.overlap_gpu_bytes == 0 {
                    input.overlap_gpu_bytes = old.bytes;
                    changed = true;
                }
            }
        }
        if !changed {
            break;
        }
        plan = allocate(&inputs)?;
    }
    let extracted = hub.splats_at(
        &store,
        &client.timeline,
        client.time,
        client.splat.cap,
        client.splat.degree,
        options,
        &plan.quotas,
        client.splat.view,
    )?;
    if client.extraction_scope.is_none() {
        client
            .splat_epochs
            .retain(|path, _| candidates.iter().any(|c| &c.path == path));
    }
    // Transform-only live ticks borrow prior packed bytes without decoding or
    // resampling source geometry. Data ticks remain independently capped at5Hz.
    if let Some(scope) = &client.extraction_scope {
        for mut part in client
            .scene_parts
            .values()
            .into_iter()
            .filter(|p| scene_parts::Class::of(p) == scene_parts::Class::Splats)
        {
            super::placement_session::restore(&mut part);
            if part["kind"] != "splats" {
                entities.push(part);
                continue;
            }
            let path = part["params"]["entity_path"]
                .as_str()
                .context("Missing splat source path")?
                .to_string();
            if scope.allows(scene_parts::Class::Splats, &path) {
                continue;
            }
            if !scope.allows(scene_parts::Class::Transforms, &path)
                || candidates.iter().any(|c| c.path == path)
                || transform_options
                    .visible_paths
                    .as_ref()
                    .is_some_and(|v| !v.contains(&path))
            {
                continue;
            }
            let lo: [f32; 3] = serde_json::from_value(part["params"]["local_bounds_min"].clone())?;
            let hi: [f32; 3] = serde_json::from_value(part["params"]["local_bounds_max"].clone())?;
            match hub.splat_transforms_at(
                &store,
                &client.timeline,
                client.time,
                &path,
                part["params"]["delivered_degree"].as_u64().unwrap_or(0) as u8,
                transform_options,
            ) {
                Ok(matrices) => {
                    let (lo, hi) = rerun_xr_ingest::splats::transformed_bounds(lo, hi, &matrices);
                    part["params"]["world_from_splats"] = json!(matrices);
                    part["params"]["bounds_min"] = json!(lo);
                    part["params"]["bounds_max"] = json!(hi);
                    let ilo: [f32; 3] =
                        serde_json::from_value(part["params"]["local_interest_min"].clone())?;
                    let ihi: [f32; 3] =
                        serde_json::from_value(part["params"]["local_interest_max"].clone())?;
                    let (ilo, ihi) =
                        rerun_xr_ingest::splats::transformed_bounds(ilo, ihi, &matrices);
                    part["params"]["fit_bounds_min"] = json!(ilo);
                    part["params"]["fit_bounds_max"] = json!(ihi);
                    for id in part["blob_ids"]
                        .as_array()
                        .context("Invalid splat resources")?
                    {
                        let id = id.as_u64().context("Invalid splat identity")?;
                        blobs.insert(
                            id,
                            client
                                .blobs
                                .get(&id)
                                .context("Missing retained splat bytes")?
                                .clone(),
                        );
                    }
                    entities.push(part);
                }
                Err(error) => entities.push(super::placement_session::invalidated(
                    &part,
                    error.to_string(),
                )),
            }
        }
    }
    for e in extracted {
        let idx = client.entities[&e.path];
        let mut ids = Vec::new();
        for payload in &e.tiles {
            let id = blob_id(*b"SPLT", payload);
            let frame = Header {
                fourcc: *b"SPLT",
                minor: 0,
                flags: 0,
                blob_id: id,
                entity_idx: idx,
                payload_len: payload.len().try_into()?,
            }
            .encode(payload)?;
            blobs.insert(id, frame);
            ids.push(id);
        }
        if let Some(candidate) = candidates.iter().find(|c| c.path == e.path) {
            if !ids.is_empty() {
                client.splat_epochs.insert(
                    e.path.clone(),
                    Epoch {
                        identity: candidate.source_identity,
                        ranking_key: if client.splat.view.is_some() {
                            client.splat.view_key() ^ candidate.transform_identity
                        } else {
                            0
                        },
                        keep: e.delivered_count,
                        degree: e.delivered_degree,
                        copies: e.world_from_splats.len() * view_copies(&e.path),
                        poses: e.world_from_splats.len(),
                        bytes: budget::resource_bytes(
                            e.delivered_count,
                            e.world_from_splats.len() * view_copies(&e.path),
                            e.delivered_degree,
                        )?,
                    },
                );
            } else {
                client.splat_epochs.remove(&e.path);
            }
        }
        if e.delivered_count < e.source_count || e.delivered_hz < e.source_hz {
            decimated.push(idx);
        }
        let mut reason = e.reason.clone();
        if let Some(input) = inputs.iter().find(|input| input.path == e.path)
            && plan
                .quotas
                .get(&e.path)
                .is_some_and(|quota| *quota < e.source_count)
        {
            let binding = if plan.rendered_splats.saturating_add(input.copies) > count_available {
                "class count cap including every view/pose copy"
            } else {
                "shared staged GPU residency allocation"
            };
            let text = format!("Splat density reduced by {binding}");
            reason = Some(reason.map_or_else(|| text.clone(), |prior| format!("{prior}; {text}")));
        }
        entities.push(json!({"view_id":0,"entity_idx":idx,"kind":if ids.is_empty(){"unsupported"}else{"splats"},"blob_ids":ids,"params":{"entity_path":e.path,"rate_class":"splats","source_splats":e.source_count,"delivered_splats":e.delivered_count,"rendered_splats":e.rendered_count,"source_degree":e.source_degree,"delivered_degree":e.delivered_degree,"world_from_splats":e.world_from_splats,"local_interest_min":e.local_interest_min,"local_interest_max":e.local_interest_max,"fit_bounds_min":e.fit_bounds_min,"fit_bounds_max":e.fit_bounds_max,"local_bounds_min":e.local_bounds_min,"local_bounds_max":e.local_bounds_max,"bounds_min":e.bounds_min,"bounds_max":e.bounds_max,"source_hz":e.source_hz,"delivered_hz":e.delivered_hz,"sample_time":e.sample_time,"source_sample_time":e.source_sample_time,"static_data":e.static_data,"density_method":e.density_method,"reason":reason},"rate":{"source_hz":e.source_hz,"delivered_hz":e.delivered_hz},"density":{"source":e.source_count,"delivered":e.delivered_count,"unit":"splats"}}));
    }
    for c in candidates.iter().filter(|c| c.reason.is_some()) {
        client.splat_epochs.remove(&c.path);
        entities.push(json!({"view_id":0,"entity_idx":client.entities[&c.path],"kind":"unsupported","blob_ids":[],"params":{"entity_path":c.path,"rate_class":"splats","reason":c.reason}}));
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    fn clouds(frames: &[Value]) -> Vec<Value> {
        let scene = frames.iter().find(|v| v["type"] == "scene").unwrap();
        let mut result = Vec::new();
        for entity in scene["entities"].as_array().unwrap() {
            if entity["kind"] == "splats" {
                result.push(entity.clone());
            }
            for part in entity["attachments"].as_array().into_iter().flatten() {
                if part["kind"] == "splats" {
                    result.push(part.clone());
                }
            }
        }
        result
    }
    #[test]
    fn sdk_pose_caps_clear_reverse_and_failed_transaction_preserves_shared_source() -> Result<()> {
        use re_sdk_types::archetypes as a;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("splat_server_whole_feature").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
        rec.log_static(
            "s",
            &a::InstancePoses3D::new().with_translations([[0., 0., 0.], [1., 0., 0.]]),
        )?;
        rec.log(
            "s",
            &a::GaussianSplats3D::new((0..100).map(|i| [i as f32 * 0.01, 0., 1.]))
                .with_scales([[0.01, 0.02, 0.03]])
                .with_colors([[32, 128, 255, 128]]),
        )?;
        rec.set_time(
            "capture",
            re_log_types::TimeCell::from_duration_nanos(200_000_000),
        );
        rec.log("s", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession {
            instance_poses: true,
            entity_attachments: true,
            ..Default::default()
        };
        client.splat.enabled = true;
        client.splat.max_splats = 10;
        client.activate(&hub, store)?;
        client.timeline = "capture".into();
        client.time = 0;
        let first = clouds(&client.scene(&mut hub)?);
        assert_eq!(first.len(), 1);
        assert_eq!(first[0]["params"]["delivered_splats"], 5);
        assert_eq!(first[0]["params"]["rendered_splats"], 10);
        assert!(
            first[0]["params"]["reason"]
                .as_str()
                .unwrap()
                .contains("Splat density reduced by class count")
        );
        let ids = first[0]["blob_ids"].clone();
        let original = Arc::clone(&client.blobs);
        let mut rejected = client.clone();
        rejected.budget(None, Some(json!({"max_splats":1})))?;
        assert!(rejected.scene(&mut hub).is_err());
        assert!(Arc::ptr_eq(&original, &client.blobs));
        assert_eq!(clouds(&client.scene(&mut hub)?)[0]["blob_ids"], ids);
        client.time = 200_000_000;
        assert!(clouds(&client.scene(&mut hub)?).is_empty());
        client.time = 0;
        assert_eq!(clouds(&client.scene(&mut hub)?)[0]["blob_ids"], ids);
        Ok(())
    }
    #[test]
    fn transactional_settings_and_minimums() {
        let s = Settings::default();
        assert!(s.updated(Some(&json!({"splats":6})), None, 1.).is_err());
        assert!(
            s.updated(None, Some(&json!({"max_splat_sh_degree":4})), 1.)
                .is_err()
        );
        assert!(
            s.updated(None, Some(&json!({"max_splat_gpu_bytes":1})), 1.)
                .is_err()
        );
        assert_eq!(s.max_splats, 1_000_000);
        let next = s
            .updated(
                Some(&json!({"splats":1})),
                Some(&json!({"max_splats":100,"max_splat_sh_degree":3})),
                1.,
            )
            .unwrap();
        assert_eq!(next.degree, 3);
        assert_eq!(next.max_splats, 100);
    }
}
