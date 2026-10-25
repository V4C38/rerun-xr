//! Complete Volume3D admission and immutable encoding. All settings/epochs are cloned with session transactions.
use super::*;
use rerun_xr_ingest::volumes::budget;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone)]
pub struct Settings {
    pub enabled: bool,
    pub raw_f16: bool,
    /// Enabled only by the package preparation profile, never by live hello.
    pub large_f16: bool,
    pub cap: u32,
    pub max_voxels: usize,
    pub gpu_bytes: usize,
    pub max_edge: usize,
    pub storage: usize,
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            enabled: false,
            raw_f16: false,
            large_f16: false,
            cap: 2,
            max_voxels: 16_777_216,
            gpu_bytes: 128 * 1024 * 1024,
            max_edge: 2048,
            storage: 4,
        }
    }
}
impl Settings {
    pub fn updated(
        &self,
        rates: Option<&Value>,
        budgets: Option<&Value>,
        minimum: f64,
    ) -> Result<Self> {
        let mut n = self.clone();
        if let Some(v) = rates.and_then(|v| v.get("volumes")) {
            n.cap = v.as_u64().context("volumes must be unsigned")?.try_into()?;
            ensure!(
                (1..=2).contains(&n.cap) && f64::from(n.cap) >= minimum,
                "volumes must be min_rates..2"
            );
        }
        let large = n.large_f16 && n.raw_f16;
        for (key, target, min, max) in [
            (
                "max_volume_voxels",
                &mut n.max_voxels,
                1,
                if large { 64 * 1024 * 1024 } else { 16_777_216 },
            ),
            (
                "max_volume_gpu_bytes",
                &mut n.gpu_bytes,
                8 * 1024 * 1024,
                if large {
                    256 * 1024 * 1024
                } else {
                    128 * 1024 * 1024
                },
            ),
            ("max_volume_edge", &mut n.max_edge, 1, 16_384),
            ("volume_storage_bytes_per_voxel", &mut n.storage, 2, 4),
        ] {
            if let Some(v) = budgets.and_then(|v| v.get(key)) {
                *target = v
                    .as_u64()
                    .with_context(|| format!("{key} must be unsigned"))?
                    .try_into()?;
                ensure!(
                    (min..=max).contains(target),
                    "{key} outside supported bound"
                );
            }
        }
        ensure!(
            n.storage == 2 || n.storage == 4,
            "Volume storage must be2 or4 bytes"
        );
        if !n.raw_f16 {
            n.storage = 4;
        }
        Ok(n)
    }
}
#[derive(Clone)]
pub struct Epoch {
    pub id: u64,
    pub bytes: usize,
    pub identity: u64,
    pub dimensions: [usize; 3],
    pub format: u8,
}
pub fn extract(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    visible: bool,
    options: (
        &rerun_xr_ingest::pose_options::GeometryOptions,
        &rerun_xr_ingest::pose_options::GeometryOptions,
    ),
    entities: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<()> {
    let (options, transform_options) = options;
    if !client.volume.enabled || !visible {
        return Ok(());
    }
    // The generic robotics extractor still diagnoses classes owned by dedicated
    // negotiated providers. Do not merge its old Volume3D placeholder reason
    // onto a successfully rendered volume (or resurrect it after a clear).
    entities.retain(|entity| {
        entity["kind"] != "unsupported"
            || entity["params"]["reason"].as_str()
                != Some("Archetype not implemented in local viewer: rerun.archetypes.Volume3D")
    });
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
    let candidates = hub.volume_candidates_at(
        &store,
        &client.timeline,
        client.time,
        client.volume.cap,
        &visible,
        options,
    )?;
    let format = if client.volume.raw_f16 { 2 } else { 1 };
    let inputs = candidates
        .iter()
        .filter_map(|c| c.candidate.clone())
        .collect::<Vec<_>>();
    let mut old = BTreeMap::new();
    if client.extraction_scope.is_some() {
        for (path, e) in &client.volume_epochs {
            if !candidates.iter().any(|c| &c.path == path) {
                old.insert(e.id, e.bytes);
            }
        }
    }
    let mut admitted = BTreeMap::new();
    // Re-plan until every changed epoch (including resized static sources) has
    // explicit old-residency headroom. Identical held resources charge only once.
    for _ in 0..=candidates.len() {
        let available = client
            .volume
            .gpu_bytes
            .checked_sub(4 * 1024 * 1024 + old.values().sum::<usize>())
            .context("Retained volume epochs exceed GPU budget")?;
        admitted = budget::allocate(
            &inputs,
            client.volume.max_voxels,
            client.volume.max_edge,
            available,
            client.volume.storage,
        )?;
        let before = old.len();
        for c in &candidates {
            if let (Some(input), Some(epoch)) = (&c.candidate, client.volume_epochs.get(&c.path))
                && (epoch.identity != input.source_identity
                    || epoch.format != format
                    || epoch.dimensions != admitted[&input.source_identity].dimensions)
            {
                old.insert(epoch.id, epoch.bytes);
            }
        }
        if old.len() == before {
            break;
        }
    }
    let quotas = candidates
        .iter()
        .filter_map(|c| {
            c.candidate
                .as_ref()
                .map(|v| (c.path.clone(), admitted[&v.source_identity].dimensions))
        })
        .collect();
    let extracted = hub.volumes_at(
        &store,
        &client.timeline,
        client.time,
        client.volume.cap,
        client.volume.max_voxels,
        client.volume.max_edge,
        format,
        options,
        &quotas,
    )?;
    if client.extraction_scope.is_none() {
        client
            .volume_epochs
            .retain(|path, _| candidates.iter().any(|c| &c.path == path));
    }
    let mut active = BTreeSet::new();
    if let Some(scope) = &client.extraction_scope {
        for mut part in client
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| scene_parts::Class::of(part) == scene_parts::Class::Volumes)
        {
            let path = part["params"]["entity_path"]
                .as_str()
                .context("Volume source path missing")?
                .to_owned();
            if !scope.allows(scene_parts::Class::Transforms, &path)
                || scope.allows(scene_parts::Class::Volumes, &path)
            {
                continue;
            }
            if transform_options
                .visible_paths
                .as_ref()
                .is_some_and(|paths| !paths.contains(&path))
            {
                continue;
            }
            super::placement_session::restore(&mut part);
            if part["kind"] != "volume" {
                entities.push(part);
                continue;
            }
            let local: [f64; 12] =
                serde_json::from_value(part["params"]["entity_from_volume"].clone())?;
            match hub.volume_transform_at(
                &store,
                &client.timeline,
                client.time,
                &path,
                &local,
                transform_options,
            ) {
                Ok((matrix, lo, hi)) => {
                    part["params"]["world_from_volume"] = json!(matrix);
                    part["params"]["bounds_min"] = json!(lo);
                    part["params"]["bounds_max"] = json!(hi);
                    for id in part["blob_ids"]
                        .as_array()
                        .context("Invalid volume resource")?
                    {
                        let id = id.as_u64().context("Invalid volume identity")?;
                        blobs.insert(
                            id,
                            client
                                .blobs
                                .get(&id)
                                .context("Retained volume bytes missing")?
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
    for entity in extracted {
        let idx = client.entities[&entity.path];
        let mut ids = Vec::new();
        let mut delivered = 0;
        if let Some(tile) = &entity.tile {
            let (id, frame) = if let Some(cached) = client.volume_encoded.get(&entity.cache_key) {
                cached.clone()
            } else {
                let payload = tile.encode_minor(if format == 2 { 1 } else { 0 })?;
                let id = blob_id(*b"VOLM", &payload);
                let frame = Header {
                    fourcc: *b"VOLM",
                    minor: if format == 2 { 1 } else { 0 },
                    flags: 0,
                    blob_id: id,
                    entity_idx: idx,
                    payload_len: payload.len().try_into()?,
                }
                .encode(&payload)?;
                (id, Arc::new(frame))
            };
            active.insert(entity.cache_key);
            client
                .volume_encoded
                .entry(entity.cache_key)
                .or_insert_with(|| (id, frame.clone()));
            blobs.insert(id, frame.as_ref().clone());
            ids.push(id);
            delivered = tile
                .dimensions
                .into_iter()
                .map(usize::from)
                .product::<usize>();
            let identity = candidates
                .iter()
                .find(|c| c.path == entity.path)
                .and_then(|c| c.candidate.as_ref())
                .map_or(0, |c| c.source_identity);
            client.volume_epochs.insert(
                entity.path.clone(),
                Epoch {
                    id,
                    bytes: delivered * client.volume.storage,
                    identity,
                    dimensions: tile.dimensions.map(usize::from),
                    format,
                },
            );
        } else {
            client.volume_epochs.remove(&entity.path);
        }
        let source = entity.source_dimensions.into_iter().product::<usize>();
        if delivered < source || entity.delivered_hz < entity.source_hz {
            decimated.push(idx);
        }
        entities.push(json!({"entity_idx":idx,"view_id":0,"kind":if ids.is_empty(){"unsupported"}else{"volume"},"blob_ids":ids,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":{"entity_path":entity.path,"rate_class":"volumes","storage_bytes_per_voxel":client.volume.storage,"world_from_volume":entity.world_from_volume,"entity_from_volume":entity.entity_from_volume,"bounds_min":entity.bounds_min,"bounds_max":entity.bounds_max,"source_dimensions":entity.source_dimensions,"source_voxels":source,"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz,"sample_time":entity.sample_time,"source_sample_time":entity.source_sample_time,"static_data":entity.static_data,"density_method":entity.density_method,"reason":entity.reason},"rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"voxels"}}));
    }
    // Retain current encodings first. Bounded old cache is useful for reverse seeks but never grows with playback.
    let mut bytes = client
        .volume_encoded
        .iter()
        .filter(|(k, _)| active.contains(k))
        .map(|(_, (_, b))| b.len())
        .sum::<usize>();
    client.volume_encoded.retain(|k, (_, b)| {
        if active.contains(k) {
            true
        } else if bytes + b.len() <= 64 * 1024 * 1024 {
            bytes += b.len();
            true
        } else {
            false
        }
    });
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn large_f16_limits_are_preparation_only_and_opt_in() {
        let request = json!({"max_volume_voxels":64*1024*1024,"max_volume_gpu_bytes":256*1024*1024,"volume_storage_bytes_per_voxel":2});
        assert!(
            Settings::default()
                .updated(None, Some(&request), 1.)
                .is_err()
        );
        let mut settings = Settings {
            raw_f16: true,
            ..Settings::default()
        };
        assert!(settings.updated(None, Some(&request), 1.).is_err());
        settings.large_f16 = true;
        let admitted = settings.updated(None, Some(&request), 1.).unwrap();
        assert_eq!(admitted.max_voxels, 64 * 1024 * 1024);
        assert_eq!(admitted.gpu_bytes, 256 * 1024 * 1024);
        assert!(
            settings
                .updated(None, Some(&json!({"max_volume_voxels":64*1024*1024+1})), 1.)
                .is_err()
        );
        assert!(
            settings
                .updated(
                    None,
                    Some(&json!({"max_volume_gpu_bytes":256*1024*1024+1})),
                    1.
                )
                .is_err()
        );
    }
    #[test]
    fn transactional_settings() {
        let s = Settings::default();
        assert!(s.updated(Some(&json!({"volumes":3})), None, 1.).is_err());
        assert!(
            s.updated(None, Some(&json!({"max_volume_gpu_bytes":1})), 1.)
                .is_err()
        );
        assert_eq!(s.cap, 2);
        let n = s
            .updated(
                Some(&json!({"volumes":1})),
                Some(&json!({"max_volume_voxels":8})),
                1.,
            )
            .unwrap();
        assert_eq!(n.max_voxels, 8);
    }
    #[test]
    fn actual_sdk_static_resize_overlap_and_transform_epoch_identity() -> Result<()> {
        use re_sdk_types::{
            archetypes as a,
            encodings::{TensorBuffer, TensorData},
        };
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("volume_server_admission").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "v",
            &a::Volume3D::new(TensorData::new(
                vec![128; 3],
                TensorBuffer::F16(vec![half::f16::from_f32(0.5); 128 * 128 * 128].into()),
            ))
            .with_voxel_size([0.01; 3]),
        )?;
        rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
        rec.log("v", &a::Transform3D::from_translation([0., 0., 0.]))?;
        rec.set_time(
            "capture",
            re_log_types::TimeCell::from_duration_nanos(100_000_000),
        );
        rec.log("v", &a::Transform3D::from_translation([1., 2., 3.]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession::default();
        client.volume.enabled = true;
        client.volume.raw_f16 = true;
        client.volume.gpu_bytes = 16 * 1024 * 1024;
        client.activate(&hub, store)?;
        client.timeline = "capture".into();
        client.time = 0;
        let first = client.scene(&mut hub)?;
        let scene = first.iter().find(|v| v["type"] == "scene").unwrap();
        assert!(
            scene["entities"][0]["params"]["reason"].is_null(),
            "Negotiated volume retained generic unimplemented-class diagnostic"
        );
        let id = scene["entities"][0]["blob_ids"][0].as_u64().unwrap();
        let accepted = Arc::clone(&client.blobs);
        let cached = Arc::clone(&client.volume_encoded.values().next().unwrap().1);
        let mut candidate = client.clone();
        assert!(Arc::ptr_eq(
            &cached,
            &candidate.volume_encoded.values().next().unwrap().1
        ));
        candidate.budget(
            None,
            Some(json!({"max_volume_gpu_bytes":12*1024*1024,"max_volume_voxels":1})),
        )?;
        assert!(
            candidate.scene(&mut hub).is_err(),
            "Static resize ignored retained old epoch"
        );
        assert!(Arc::ptr_eq(&accepted, &client.blobs));
        client.time = 100_000_000;
        let next = client.scene(&mut hub)?;
        let scene = next.iter().find(|v| v["type"] == "scene").unwrap();
        assert_eq!(scene["entities"][0]["blob_ids"][0].as_u64(), Some(id));
        assert_eq!(scene["entities"][0]["params"]["world_from_volume"][12], 1.);
        assert!(Arc::ptr_eq(
            &cached,
            &client.volume_encoded.values().next().unwrap().1
        ));
        Ok(())
    }
}
