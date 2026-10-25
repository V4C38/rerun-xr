//! Bounded credentials for completed presentations. Advancing playback does not
//! revoke an in-flight pick; explicit seeks/store/subscription changes do.
use anyhow::{Context, Result, ensure};
use serde_json::{Value, json};
use std::{
    collections::VecDeque,
    sync::Arc,
    time::{Duration, Instant},
};
const MAX_SCENES: usize = 64;
const MAX_BYTES: usize = 8 * 1024 * 1024;
const MAX_AGE: Duration = Duration::from_secs(3);
#[derive(Clone, Debug)]
pub(crate) struct Offer {
    pub id: u64,
    pub cursor: i64,
    pub timeline: String,
    pub parts: Arc<Vec<Value>>,
    at: Instant,
    bytes: usize,
}
#[allow(dead_code)] // Narrow validated provenance API consumed by the following DimOS adapter.
#[derive(Clone, Debug)]
pub(crate) struct ValidatedHit {
    pub request_id: u64,
    pub offer_id: u64,
    pub entity_idx: u32,
    pub view_id: u32,
    pub entity_path: String,
    pub space_origin: String,
    pub sample_time: i64,
    pub pos: [f64; 3],
}
#[derive(Clone, Debug, Default)]
pub(crate) struct Offers {
    serial: u64,
    invalidation_epoch: u64,
    scenes: VecDeque<Offer>,
    bytes: usize,
    hits: VecDeque<(ValidatedHit, Instant)>,
}
impl Offers {
    #[cfg(test)]
    pub fn latest_id(&self) -> Option<u64> {
        self.scenes.back().map(|offer| offer.id)
    }
    pub fn clear(&mut self) {
        self.invalidation_epoch = self.invalidation_epoch.wrapping_add(1);
        self.scenes.clear();
        self.hits.clear();
        self.bytes = 0;
    }
    /// Async replay candidates may predate the last published scene or hit.
    /// Keep that bounded history only within the same explicit-seek/view epoch,
    /// and never reuse a credential serial after an invalidation.
    pub fn inherit_serial(&mut self, previous: &Self) {
        self.serial = self.serial.max(previous.serial);
    }
    pub fn inherit_replay(&mut self, previous: &Self) {
        let serial = self.serial.max(previous.serial);
        if self.invalidation_epoch == previous.invalidation_epoch {
            *self = previous.clone();
        }
        self.serial = serial;
    }
    pub fn estimated_bytes(&self) -> u64 {
        self.bytes as u64 + 16 * 16384
    }
    pub fn capture(
        &mut self,
        parts: &[Value],
        blobs: &crate::shared_blob::BlobMap,
        timeline: &str,
        cursor: i64,
    ) -> Result<Option<u64>> {
        self.capture_at(parts, blobs, timeline, cursor, Instant::now())
    }
    fn capture_at(
        &mut self,
        parts: &[Value],
        blobs: &crate::shared_blob::BlobMap,
        timeline: &str,
        cursor: i64,
        at: Instant,
    ) -> Result<Option<u64>> {
        let mut retained = Vec::new();
        for part in parts.iter().filter(|p| {
            matches!(
                p["kind"].as_str(),
                Some(
                    "points" | "depth" | "lines" | "skeleton" | "mesh" | "voxel_grid" | "instances"
                )
            )
        }) {
            let mut params = serde_json::Map::new();
            for key in [
                "entity_path",
                "view_origin",
                "view_from_root",
                "view_coordinates",
                "interactive",
                "canvas_invalid",
                "view_transform_reason",
                "pose_count",
                "source_resolution",
                "sample_origin",
                "sample_stride",
                "rate_class",
                "pose_delivery",
                "transform_sources",
                "reason",
            ] {
                if !part["params"][key].is_null() {
                    params.insert(key.into(), part["params"][key].clone());
                }
            }
            if let Some(draws) = part["params"]["mesh_draws"].as_array() {
                params.insert("mesh_draws".into(),Value::Array(draws.iter().map(|draw|json!({"blob_id":draw["blob_id"],"pose_count":draw["pose_count"]})).collect()));
            }
            let mut counts = serde_json::Map::new();
            for id in part["blob_ids"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(Value::as_u64)
            {
                if let Some(frame) = blobs.get(&id) {
                    let count = primitive_count(frame)?;
                    counts.insert(id.to_string(), json!(count));
                }
            }
            retained.push(json!({"entity_idx":part["entity_idx"],"view_id":part["view_id"],"kind":part["kind"],"blob_ids":part["blob_ids"],"pick_counts":counts,"rate":part["rate"],"density":part["density"],"params":params}));
        }
        let bytes = serde_json::to_vec(&retained)?
            .len()
            .saturating_mul(8)
            .saturating_add(256);
        if bytes > MAX_BYTES {
            self.clear();
            return Ok(None);
        }
        // A paused current epoch may be captured immediately before replacement.
        // Its bounded grace period starts when it ceases to be current.
        if let Some(previous) = self.scenes.back_mut() {
            previous.at = at;
        }
        loop {
            let pressure = self.scenes.len() >= MAX_SCENES || self.bytes + bytes > MAX_BYTES;
            let index = self
                .scenes
                .iter()
                .position(|old| {
                    let expired = at.saturating_duration_since(old.at) > MAX_AGE;
                    let validated = self.hits.iter().any(|(hit, accepted)| {
                        hit.offer_id == old.id && at.saturating_duration_since(*accepted) <= MAX_AGE
                    });
                    expired || pressure && !validated
                })
                .or_else(|| (pressure && !self.scenes.is_empty()).then_some(0));
            let Some(index) = index else {
                break;
            };
            let old = self.scenes.remove(index).unwrap();
            self.bytes -= old.bytes;
        }
        self.serial = self
            .serial
            .checked_add(1)
            .context("Selection offer ID exhausted")?;
        let id = self.serial;
        self.bytes += bytes;
        self.scenes.push_back(Offer {
            id,
            cursor,
            timeline: timeline.to_owned(),
            parts: Arc::new(retained),
            at,
            bytes,
        });
        Ok(Some(id))
    }
    pub fn get(&self, id: u64) -> Result<&Offer> {
        self.get_at(id, Instant::now())
    }
    fn get_at(&self, id: u64, now: Instant) -> Result<&Offer> {
        let offer = self.scenes.iter().find(|offer| offer.id == id).context(
            "Captured selection epoch was evicted or invalidated; retry on current presentation",
        )?;
        ensure!(
            self.scenes.back().is_some_and(|last| last.id == id)
                || now.saturating_duration_since(offer.at) <= MAX_AGE,
            "Captured selection epoch expired; retry on current presentation"
        );
        Ok(offer)
    }
    pub fn record_hit(&mut self, hit: ValidatedHit) {
        if let Some(offer) = self
            .scenes
            .iter_mut()
            .find(|offer| offer.id == hit.offer_id)
        {
            offer.at = Instant::now();
        }
        while self.hits.len() >= 16 {
            self.hits.pop_front();
        }
        self.hits.push_back((hit, Instant::now()));
    }
    /// Root write-back adapters reuse the successful source/origin validation;
    /// current scene membership is deliberately not substituted for that epoch.
    pub fn validated(&self, request_id: u64, offer_id: u64) -> Result<ValidatedHit> {
        self.get(offer_id)?;
        let (hit, at) = self
            .hits
            .iter()
            .rev()
            .find(|(hit, _)| hit.request_id == request_id && hit.offer_id == offer_id)
            .context("No matching server-validated hit")?;
        ensure!(
            Instant::now().saturating_duration_since(*at) <= MAX_AGE,
            "Validated hit expired"
        );
        Ok(hit.clone())
    }
}
fn primitive_count(frame: &[u8]) -> Result<u32> {
    ensure!(frame.len() >= 32, "Truncated offered geometry");
    Ok(match &frame[..4] {
        b"PNTS" => u32::from_le_bytes(
            frame
                .get(60..64)
                .context("Truncated offered PNTS count")?
                .try_into()?,
        ),
        b"DPTH" => {
            u32::from(u16::from_le_bytes(frame[24..26].try_into()?))
                * u32::from(u16::from_le_bytes(frame[26..28].try_into()?))
        }
        b"LINE" => u32::from_le_bytes(frame[28..32].try_into()?)
            .saturating_sub(u32::from_le_bytes(frame[24..28].try_into()?)),
        b"INST" => u32::from_le_bytes(frame[28..32].try_into()?),
        b"MESH" => u32::from_le_bytes(frame[28..32].try_into()?) / 3,
        _ => anyhow::bail!("Offered payload is not geometry"),
    })
}
#[cfg(test)]
mod tests {
    use super::*;
    fn blobs() -> crate::shared_blob::BlobMap {
        let mut frame = vec![0; 64];
        frame[..4].copy_from_slice(b"PNTS");
        frame[60..64].copy_from_slice(&1u32.to_le_bytes());
        crate::shared_blob::BlobMap::from([(9, frame)])
    }
    fn parts() -> Vec<Value> {
        vec![
            json!({"entity_idx":1,"view_id":0,"kind":"points","blob_ids":[9],"rate":{},"params":{"entity_path":"/p"}}),
        ]
    }
    #[test]
    fn accepted_hit_expires_even_when_its_current_scene_is_paused() -> Result<()> {
        let mut offers = Offers::default();
        let id = offers.capture(&parts(), &blobs(), "frame", 0)?.unwrap();
        offers.record_hit(ValidatedHit {
            request_id: 1,
            offer_id: id,
            entity_idx: 1,
            view_id: 0,
            entity_path: "/p".into(),
            space_origin: "/".into(),
            sample_time: 0,
            pos: [1., 2., 3.],
        });
        assert!(offers.validated(1, id).is_ok());
        offers.hits.back_mut().unwrap().1 = Instant::now() - Duration::from_secs(4);
        assert!(offers.get(id).is_ok());
        assert!(offers.validated(1, id).is_err());
        Ok(())
    }
    #[test]
    fn advancing_epochs_are_bounded_and_current_paused_epoch_does_not_expire() -> Result<()> {
        let mut offers = Offers::default();
        let now = Instant::now();
        let first = offers
            .capture_at(&parts(), &blobs(), "frame", 0, now)?
            .unwrap();
        assert_eq!(
            offers.get_at(first, now + Duration::from_secs(60))?.cursor,
            0
        );
        let second = offers
            .capture_at(&parts(), &blobs(), "frame", 1, now + Duration::from_secs(1))?
            .unwrap();
        assert!(offers.get_at(first, now + Duration::from_secs(2)).is_ok());
        assert!(offers.get_at(first, now + Duration::from_secs(5)).is_err());
        assert_eq!(
            offers.get_at(second, now + Duration::from_secs(60))?.cursor,
            1
        );
        for i in 2..100 {
            offers.capture_at(&parts(), &blobs(), "frame", i, now + Duration::from_secs(1))?;
        }
        assert!(offers.scenes.len() <= MAX_SCENES && offers.bytes <= MAX_BYTES);
        assert!(offers.get_at(second, now + Duration::from_secs(2)).is_err());
        offers.clear();
        assert!(offers.get(second).is_err());
        let new = offers.capture(&parts(), &blobs(), "frame", 0)?.unwrap();
        assert!(new > second);
        Ok(())
    }
    #[test]
    fn paging_replay_inherits_current_offers_but_explicit_clear_rejects_history_and_serial_reuse()
    -> Result<()> {
        let mut latest = Offers::default();
        let first = latest.capture(&parts(), &blobs(), "frame", 0)?.unwrap();
        let mut queued = latest.clone();
        let second = latest.capture(&parts(), &blobs(), "frame", 1)?.unwrap();
        queued.inherit_replay(&latest);
        assert!(queued.get(second).is_ok());
        queued.clear();
        queued.inherit_replay(&latest);
        assert!(queued.get(first).is_err() && queued.get(second).is_err());
        let next = queued.capture(&parts(), &blobs(), "frame", 0)?.unwrap();
        assert!(next > second);
        Ok(())
    }
}
