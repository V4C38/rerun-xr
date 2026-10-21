//! Per-recording bounded immutable packed-geometry cache. Affine/camera keys
//! belong to the entry because admission ranking is view-dependent.
use std::collections::BTreeMap;
#[derive(Default)]
pub struct Cache {
    entries: BTreeMap<u64, (u64, super::SplatEntity)>,
    clock: u64,
    bytes: usize,
}
impl Cache {
    fn size(value: &super::SplatEntity) -> usize {
        value
            .tiles
            .iter()
            .map(|bytes| bytes.capacity())
            .sum::<usize>()
            + value.source_indices.capacity() * std::mem::size_of::<usize>()
            + value.world_from_splats.capacity() * std::mem::size_of::<[f32; 16]>()
            + value.tiles.capacity() * std::mem::size_of::<std::sync::Arc<Vec<u8>>>()
            + value.path.capacity()
            + value.density_method.capacity()
            + value.reason.as_ref().map_or(0, |reason| reason.capacity())
            + std::mem::size_of::<super::SplatEntity>()
    }
    pub fn bytes(&self) -> usize {
        self.bytes
    }
    pub fn clear(&mut self) {
        self.entries.clear();
        self.bytes = 0;
    }
    pub fn get(&mut self, key: u64) -> Option<super::SplatEntity> {
        self.clock = self.clock.wrapping_add(1);
        let entry = self.entries.get_mut(&key)?;
        entry.0 = self.clock;
        Some(entry.1.clone())
    }
    pub fn insert(&mut self, key: u64, value: &super::SplatEntity) {
        let value = value.clone();
        let size = Self::size(&value);
        if size > 128 * 1024 * 1024 {
            return;
        }
        if let Some((_, old)) = self.entries.remove(&key) {
            self.bytes -= Self::size(&old);
        }
        while self.bytes + size > 128 * 1024 * 1024 || self.entries.len() >= 32 {
            let Some((&old, _)) = self
                .entries
                .iter()
                .min_by_key(|(key, (time, _))| (*time, *key))
            else {
                break;
            };
            let old = self.entries.remove(&old).unwrap().1;
            self.bytes -= Self::size(&old);
        }
        self.clock = self.clock.wrapping_add(1);
        self.bytes += size;
        self.entries.insert(key, (self.clock, value));
    }
}
