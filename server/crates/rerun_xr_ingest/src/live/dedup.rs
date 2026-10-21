//! Exact bounded reconnect deduplication; an expired window requires explicit resynchronization.
use std::collections::{HashSet, VecDeque};
use std::hash::Hash;
pub struct ReconnectWindow<K> {
    seen: HashSet<K>,
    order: VecDeque<K>,
    limit: usize,
    expired: bool,
}
impl<K: Clone + Eq + Hash> ReconnectWindow<K> {
    pub fn new(limit: usize) -> Result<Self, &'static str> {
        if !(1..=1_000_000).contains(&limit) {
            return Err("Invalid reconnect ChunkId window");
        }
        Ok(Self {
            seen: HashSet::new(),
            order: VecDeque::new(),
            limit,
            expired: false,
        })
    }
    pub fn contains(&self, id: &K) -> bool {
        self.seen.contains(id)
    }
    pub fn len(&self) -> usize {
        self.seen.len()
    }
    pub fn is_empty(&self) -> bool {
        self.seen.is_empty()
    }
    /// Call only after the chunk has been accepted into the recording. Failed or
    /// cancelled ingestion must not poison deduplication of a valid retry.
    pub fn committed(&mut self, id: K) -> bool {
        if !self.seen.insert(id.clone()) {
            return false;
        }
        self.order.push_back(id);
        if self.order.len() > self.limit {
            let old = self.order.pop_front().unwrap();
            self.seen.remove(&old);
            self.expired = true;
        }
        true
    }
    /// A full producer replay is safe only while every previously accepted ID is
    /// known. Once old tombstones expire, require a new-store resync or a producer
    /// resume barrier; silently accepting old IDs would resurrect truncated history.
    pub fn begin_full_replay(&self) -> Result<(), &'static str> {
        if self.expired {
            Err("Reconnect history exceeds ChunkId window; explicit resync/resume barrier required")
        } else {
            Ok(())
        }
    }
    pub fn requires_resync(&self) -> bool {
        self.expired
    }
    /// Explicitly starts a new source/store epoch, never an implicit transport reconnect.
    pub fn reset_for_new_store(&mut self) {
        self.seen.clear();
        self.order.clear();
        self.expired = false;
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn duplicates_stay_ignored_even_after_payload_eviction() {
        let mut ids = ReconnectWindow::new(4).unwrap();
        assert!(ids.committed(1));
        assert!(!ids.committed(1));
        assert!(ids.contains(&1));
        assert_eq!(ids.len(), 1);
        assert!(ids.begin_full_replay().is_ok());
    }
    #[test]
    fn bounded_tombstones_do_not_silently_allow_unbounded_reconnect_resurrection() {
        let mut ids = ReconnectWindow::new(3).unwrap();
        for id in 0..10_000 {
            ids.committed(id);
            assert!(ids.len() <= 3);
        }
        assert!(ids.requires_resync());
        assert!(ids.begin_full_replay().is_err());
        assert!(ids.contains(&9999));
        ids.reset_for_new_store();
        assert!(ids.is_empty());
        assert!(ids.begin_full_replay().is_ok());
    }
}
