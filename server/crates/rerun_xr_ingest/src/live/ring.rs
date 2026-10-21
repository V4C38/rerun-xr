//! Fixed-slot, byte-bounded live resource ring. Stale leases never resolve to reused slots.
use std::collections::HashMap;
use std::hash::Hash;
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct SlotLease {
    pub slot: usize,
    pub generation: u64,
}
#[derive(Debug)]
struct Entry<K, V> {
    key: K,
    value: V,
    bytes: usize,
    generation: u64,
}
#[derive(Debug)]
pub struct RingInsert<K, V> {
    pub lease: SlotLease,
    pub evicted: Vec<(K, V)>,
}
pub struct LiveRing<K, V> {
    slots: Vec<Option<Entry<K, V>>>,
    keys: HashMap<K, usize>,
    cursor: usize,
    next_generation: u64,
    bytes: usize,
    byte_limit: usize,
}
impl<K: Clone + Eq + Hash, V> LiveRing<K, V> {
    pub fn new(slots: usize, byte_limit: usize) -> Result<Self, &'static str> {
        if !(1..=4096).contains(&slots) || byte_limit == 0 {
            return Err("Invalid live ring bounds");
        }
        Ok(Self {
            slots: std::iter::repeat_with(|| None).take(slots).collect(),
            keys: HashMap::new(),
            cursor: 0,
            next_generation: 1,
            bytes: 0,
            byte_limit,
        })
    }
    pub fn bytes(&self) -> usize {
        self.bytes
    }
    pub fn len(&self) -> usize {
        self.keys.len()
    }
    pub fn is_empty(&self) -> bool {
        self.keys.is_empty()
    }
    pub fn capacity(&self) -> usize {
        self.slots.len()
    }
    pub fn get(&self, lease: SlotLease) -> Option<&V> {
        self.slots
            .get(lease.slot)?
            .as_ref()
            .filter(|entry| entry.generation == lease.generation)
            .map(|entry| &entry.value)
    }
    pub fn lease(&self, key: &K) -> Option<SlotLease> {
        let slot = *self.keys.get(key)?;
        Some(SlotLease {
            slot,
            generation: self.slots[slot].as_ref()?.generation,
        })
    }
    fn evict(&mut self, slot: usize, evicted: &mut Vec<(K, V)>) {
        if let Some(entry) = self.slots[slot].take() {
            self.bytes -= entry.bytes;
            self.keys.remove(&entry.key);
            evicted.push((entry.key, entry.value));
        }
    }
    /// Byte size must include every allocation retained by V. Oversized input is rejected
    /// atomically; Rust drops the unsuccessful input. V must own its resource disposal.
    pub fn insert(
        &mut self,
        key: K,
        value: V,
        bytes: usize,
    ) -> Result<RingInsert<K, V>, &'static str> {
        if bytes == 0 || bytes > self.byte_limit {
            return Err("Live resource exceeds ring byte limit");
        }
        let generation = self.next_generation;
        let next = generation
            .checked_add(1)
            .ok_or("Live ring generation exhausted")?;
        let slot = self.keys.get(&key).copied().unwrap_or(self.cursor);
        let mut evicted = Vec::new();
        self.evict(slot, &mut evicted);
        while bytes > self.byte_limit - self.bytes {
            let victim = (0..self.slots.len())
                .map(|i| (self.cursor + i) % self.slots.len())
                .find(|&i| self.slots[i].is_some())
                .ok_or("Live ring accounting invariant failed")?;
            self.evict(victim, &mut evicted);
        }
        self.bytes += bytes;
        self.keys.insert(key.clone(), slot);
        self.slots[slot] = Some(Entry {
            key,
            value,
            bytes,
            generation,
        });
        self.next_generation = next;
        self.cursor = (slot + 1) % self.slots.len();
        Ok(RingInsert {
            lease: SlotLease { slot, generation },
            evicted,
        })
    }
    pub fn remove(&mut self, key: &K) -> Option<V> {
        let slot = self.keys.remove(key)?;
        let entry = self.slots[slot].take()?;
        self.bytes -= entry.bytes;
        Some(entry.value)
    }
    pub fn clear(&mut self) -> Vec<(K, V)> {
        let mut evicted = Vec::new();
        for slot in 0..self.slots.len() {
            self.evict(slot, &mut evicted);
        }
        self.cursor = 0;
        evicted
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn wrapping_replacement_and_stale_leases_are_bounded() {
        let mut ring = LiveRing::new(3, 10).unwrap();
        let first = ring.insert(1, "one", 3).unwrap().lease;
        ring.insert(2, "two", 3).unwrap();
        ring.insert(3, "three", 3).unwrap();
        let replaced = ring.insert(4, "four", 3).unwrap();
        assert_eq!(replaced.evicted, [(1, "one")]);
        assert!(ring.get(first).is_none());
        assert_eq!(ring.len(), 3);
        let old = ring.lease(&2).unwrap();
        let updated = ring.insert(2, "TWO", 5).unwrap();
        assert!(ring.get(old).is_none());
        assert_eq!(ring.get(updated.lease), Some(&"TWO"));
        assert!(ring.bytes() <= 10);
        assert!(ring.len() <= 3);
    }
    #[test]
    fn oversized_admission_is_atomic_and_disposal_is_explicit() {
        let mut ring = LiveRing::new(2, 8).unwrap();
        let lease = ring.insert("old", 17, 5).unwrap().lease;
        assert!(ring.insert("oversized", 99, 9).is_err());
        assert_eq!(ring.get(lease), Some(&17));
        assert_eq!(ring.bytes(), 5);
        assert_eq!(ring.clear(), [("old", 17)]);
        assert_eq!(ring.bytes(), 0);
        assert!(ring.get(lease).is_none());
    }
    #[test]
    fn repeated_high_rate_streams_do_not_grow_slot_or_byte_residency() {
        let mut ring = LiveRing::new(32, 1024).unwrap();
        for i in 0..100_000 {
            ring.insert(i, i, 31).unwrap();
            assert!(ring.len() <= 32 && ring.bytes() <= 1024);
        }
        assert_eq!(ring.len(), 32);
        assert_eq!(ring.remove(&99_999), Some(99_999));
        assert_eq!(ring.len(), 31);
    }
}
