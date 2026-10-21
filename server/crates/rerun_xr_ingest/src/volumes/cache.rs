//! Bounded per-recording immutable converted-volume cache. Keys include sampled
//! row identity, all transfer parameters and delivered dimensions; transforms
//! stay outside the cached texture so held samples follow current calibration.
use rerun_xr_protocol::volumes::VolumeTile;
use std::{collections::BTreeMap, sync::Arc};
pub struct VolumeCache {
    entries: BTreeMap<u64, (Arc<VolumeTile>, u64)>,
    clock: u64,
    bytes: usize,
    pub maximum_bytes: usize,
    pub maximum_entries: usize,
}
impl Default for VolumeCache {
    fn default() -> Self {
        Self {
            entries: BTreeMap::new(),
            clock: 0,
            bytes: 0,
            maximum_bytes: 64 * 1024 * 1024,
            maximum_entries: 32,
        }
    }
}
impl VolumeCache {
    pub fn bytes(&self) -> usize {
        self.bytes
    }
    pub fn len(&self) -> usize {
        self.entries.len()
    }
    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }
    pub fn get(&mut self, key: u64) -> Option<Arc<VolumeTile>> {
        self.clock = self.clock.wrapping_add(1);
        let entry = self.entries.get_mut(&key)?;
        entry.1 = self.clock;
        Some(Arc::clone(&entry.0))
    }
    /// An oversized tile remains usable by the caller but is never retained here.
    pub fn insert(&mut self, key: u64, tile: Arc<VolumeTile>) {
        let bytes = tile.values.len() * 2 + std::mem::size_of::<VolumeTile>();
        if let Some((old, _)) = self.entries.remove(&key) {
            self.bytes -= old.values.len() * 2 + std::mem::size_of::<VolumeTile>();
        }
        if bytes > self.maximum_bytes || self.maximum_entries == 0 {
            return;
        }
        while self.bytes + bytes > self.maximum_bytes || self.entries.len() >= self.maximum_entries
        {
            let Some((&oldest, _)) = self.entries.iter().min_by_key(|(_, (_, clock))| clock) else {
                break;
            };
            if let Some((old, _)) = self.entries.remove(&oldest) {
                self.bytes -= old.values.len() * 2 + std::mem::size_of::<VolumeTile>();
            }
        }
        self.clock = self.clock.wrapping_add(1);
        self.bytes += bytes;
        self.entries.insert(key, (tile, self.clock));
    }
    pub fn clear(&mut self) {
        self.entries.clear();
        self.bytes = 0;
        self.clock = 0;
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn tile() -> Arc<VolumeTile> {
        Arc::new(VolumeTile {
            dimensions: [1; 3],
            format: 2,
            colormap: 5,
            voxel_size: [1.; 3],
            value_range: [0., 1.],
            gamma: 3.,
            optical_density: 1.,
            values: vec![1],
        })
    }
    #[test]
    fn least_recent_eviction_shares_live_arc_and_clear_releases_cache() {
        let mut cache = VolumeCache {
            maximum_entries: 2,
            ..Default::default()
        };
        let held = tile();
        cache.insert(1, held.clone());
        cache.insert(2, tile());
        assert!(Arc::ptr_eq(&cache.get(1).unwrap(), &held));
        cache.insert(3, tile());
        assert!(cache.get(2).is_none());
        assert!(cache.get(1).is_some());
        cache.clear();
        assert_eq!(cache.bytes(), 0);
        assert_eq!(Arc::strong_count(&held), 1);
    }
    #[test]
    fn byte_limit_and_oversized_tile_never_expand_cache() {
        let mut cache = VolumeCache {
            maximum_bytes: 1,
            ..Default::default()
        };
        cache.insert(1, tile());
        assert!(cache.is_empty());
        assert_eq!(cache.bytes(), 0);
    }
}
