//! Joint image/grid texture admission before source pixels are converted.
use super::*;
use rerun_xr_ingest::{
    grids::{GridRasterCandidate, allocate_raster_budget},
    images::{ImageCandidate, ImageEntity, ImageQuotaKey},
    pose_options::GeometryOptions,
};
use std::collections::BTreeMap;

#[derive(Clone)]
pub struct Epoch {
    identity: u64,
    quota: usize,
    blobs: BTreeMap<u64, usize>,
}
fn group(candidate: &ImageCandidate) -> String {
    format!("\0image/{:016x}", candidate.source_identity)
}
fn pixels(tile: &rerun_xr_protocol::images::ImageTile) -> usize {
    tile.width as usize * tile.height as usize
}
fn image_tiles(
    image: &ImageEntity,
) -> impl Iterator<Item = (&'static str, &rerun_xr_protocol::images::ImageTile)> {
    image
        .tile
        .iter()
        .map(move |tile| (image.source_kind, tile))
        .chain(
            image
                .layers
                .iter()
                .map(|layer| (layer.source_kind, &layer.tile)),
        )
}

pub fn admit(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    candidates: &[ImageCandidate],
    grids: &[GridRasterCandidate],
    available: usize,
    excluded: &std::collections::BTreeSet<String>,
    options: &GeometryOptions,
) -> Result<(Vec<ImageEntity>, BTreeMap<String, usize>, usize)> {
    let mut shared = BTreeMap::<String, GridRasterCandidate>::new();
    for candidate in candidates
        .iter()
        .filter(|candidate| candidate.reason.is_none())
    {
        let [w, h] = candidate.source_resolution;
        let entry = shared
            .entry(group(candidate))
            .or_insert(GridRasterCandidate {
                path: group(candidate),
                source_resolution: [w.try_into()?, h.try_into()?],
                source_pixels: w * h,
                static_data: true,
                requested_pixels: (w * h).min(client.image_pixels).max(1),
            });
        entry.static_data &= candidate.static_data;
    }
    let combined = grids
        .iter()
        .cloned()
        .chain(shared.values().cloned())
        .collect::<Vec<_>>();
    let mut reserved = 0;
    let mut allocation = BTreeMap::new();
    let mut converged = false;
    // Integer allocations converge geometrically when an old dynamic frame is
    // larger than its new quota; static resizing reserves the actual old bytes.
    for _ in 0..64 {
        allocation = allocate_raster_budget(
            &combined,
            available
                .checked_sub(reserved)
                .context("Texture budget cannot retain the preceding image composition")?,
        )?;
        let mut reused = std::collections::BTreeSet::new();
        for candidate in candidates {
            if let Some(old) = client.image_epochs.get(&candidate.key())
                && old.identity == candidate.source_identity
                && old.quota == allocation.get(&group(candidate)).copied().unwrap_or(1)
            {
                reused.extend(old.blobs.keys().copied());
            }
        }
        let mut assigned = reused;
        let mut prior = BTreeMap::<String, usize>::new();
        for candidate in candidates {
            let Some(owner) = candidates
                .iter()
                .find(|other| other.path == candidate.path && other.reason.is_none())
            else {
                continue;
            };
            let target = if candidate.reason.is_none() {
                group(candidate)
            } else {
                group(owner)
            };
            if let Some(old) = client.image_epochs.get(&candidate.key()) {
                for (&id, &count) in &old.blobs {
                    if assigned.insert(id) {
                        *prior.entry(target.clone()).or_default() += count;
                    }
                }
            }
        }
        let next = prior
            .iter()
            .map(|(key, &count)| {
                if shared[key].static_data {
                    count
                } else {
                    count.saturating_sub(allocation[key])
                }
            })
            .sum();
        if next == reserved {
            converged = true;
            break;
        }
        reserved = next;
    }
    ensure!(
        converged,
        "Image epoch admission did not converge within bounded planning work"
    );
    let quotas = candidates
        .iter()
        .map(|candidate| {
            (
                candidate.key(),
                allocation.get(&group(candidate)).copied().unwrap_or(1),
            )
        })
        .collect::<BTreeMap<ImageQuotaKey, usize>>();
    let images = hub.images_at_with_quotas(
        client.store.as_deref().context("No recording")?,
        &client.timeline,
        client.time,
        client.image_cap,
        client.image_pixels,
        excluded,
        options,
        &quotas,
    )?;
    let mut next_epochs = BTreeMap::new();
    let mut current = BTreeMap::new();
    for image in &images {
        for (kind, tile) in image_tiles(image) {
            let key = (image.path.clone(), kind);
            let candidate = candidates
                .iter()
                .find(|candidate| candidate.key() == key)
                .context("Converted image has no admitted source")?;
            let id = blob_id(*b"IMG ", &tile.encode()?);
            current.insert(id, pixels(tile));
            next_epochs.insert(
                key.clone(),
                Epoch {
                    identity: candidate.source_identity,
                    quota: quotas[&key],
                    blobs: BTreeMap::from([(id, pixels(tile))]),
                },
            );
        }
    }
    let mut retained = BTreeMap::new();
    for candidate in candidates {
        if !candidates
            .iter()
            .any(|other| other.path == candidate.path && other.reason.is_none())
        {
            continue;
        }
        if let Some(old) = client.image_epochs.get(&candidate.key()) {
            for (&id, &count) in &old.blobs {
                if !current.contains_key(&id) {
                    retained.insert(id, count);
                }
            }
        }
    }
    client.image_texture_overlap = retained.values().sum();
    if let Some(scope) = &client.extraction_scope {
        for (key, epoch) in &client.image_epochs {
            if !scope.allows(scene_parts::Class::Images, &key.0) {
                next_epochs.insert(key.clone(), epoch.clone());
            }
        }
    }
    client.image_epochs = next_epochs;
    let grid_quotas = grids
        .iter()
        .map(|candidate| (candidate.path.clone(), allocation[&candidate.path]))
        .collect::<BTreeMap<_, _>>();
    let grid_budget = grids
        .iter()
        .map(|candidate| grid_quotas[&candidate.path] * candidate.overlap())
        .sum();
    ensure!(
        current.values().sum::<usize>() + client.image_texture_overlap + grid_budget <= available,
        "Converted images and preceding compositions exceed joint texture admission"
    );
    Ok((images, grid_quotas, grid_budget))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn real_sdk_compositions_reduce_jointly_and_reject_impossible_epoch_shrinks() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::image_formats::fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .context("Missing image fixture")?
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            texture_pixels: 12000,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        for time in [0, 12, 18, 0] {
            client.time = time;
            client.scene(&mut hub)?;
            let current = client
                .blobs
                .values()
                .filter(|frame| frame.starts_with(b"IMG "))
                .filter(|frame| {
                    client.image_epochs.values().any(|epoch| {
                        epoch
                            .blobs
                            .contains_key(&u64::from_le_bytes(frame[8..16].try_into().unwrap()))
                    })
                })
                .map(|frame| {
                    usize::from(u16::from_le_bytes(frame[24..26].try_into().unwrap()))
                        * usize::from(u16::from_le_bytes(frame[26..28].try_into().unwrap()))
                })
                .sum::<usize>();
            assert!(
                current > 0 && current < 3 * 64 * 48,
                "Every raster should reduce under joint epoch admission"
            );
            assert!(current + client.image_texture_overlap <= 12000);
        }
        let published = Arc::clone(&client.blobs);
        let prior = client
            .image_epochs
            .values()
            .map(|epoch| epoch.blobs.values().sum::<usize>())
            .sum::<usize>();
        let mut candidate = client.clone();
        candidate.budget(None, Some(json!({"max_texture_px":1})))?;
        assert!(candidate.scene(&mut hub).is_err());
        assert!(Arc::ptr_eq(&published, &client.blobs));
        assert_eq!(
            prior,
            client
                .image_epochs
                .values()
                .map(|epoch| epoch.blobs.values().sum::<usize>())
                .sum::<usize>()
        );
        Ok(())
    }
}
