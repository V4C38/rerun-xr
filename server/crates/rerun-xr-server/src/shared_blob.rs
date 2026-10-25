//! Immutable allocation ownership across scene transactions and outbound loans.
use anyhow::{Context, Result};
use rerun_xr_ingest::paging::budget::PageCharge;
use std::{
    collections::HashMap,
    ops::{Deref, DerefMut},
    sync::{Arc, OnceLock},
};

#[derive(Debug)]
struct Allocation {
    // Free the bytes before releasing their process reservation.
    bytes: Vec<u8>,
    charge: OnceLock<Arc<PageCharge>>,
}
#[derive(Clone, Debug)]
pub(crate) struct SharedBlob(Arc<Allocation>);
impl SharedBlob {
    pub fn uncharged_bytes(&self) -> u64 {
        if self.0.charge.get().is_some() {
            0
        } else {
            self.capacity() as u64
        }
    }
    pub fn admit(&self, arena: &mut PageCharge) -> Result<()> {
        if self.0.charge.get().is_none() {
            // A failed competing initialization drops its transferred lease. Payloads
            // can be borrowed concurrently; their allocation is charged exactly once.
            let charge = arena.split(self.capacity() as u64)?;
            let _ = self.0.charge.set(charge);
        }
        Ok(())
    }
}
impl From<Vec<u8>> for SharedBlob {
    fn from(bytes: Vec<u8>) -> Self {
        Self(Arc::new(Allocation {
            bytes,
            charge: OnceLock::new(),
        }))
    }
}
impl Deref for SharedBlob {
    type Target = Vec<u8>;
    fn deref(&self) -> &Self::Target {
        &self.0.bytes
    }
}
impl AsRef<[u8]> for SharedBlob {
    fn as_ref(&self) -> &[u8] {
        &self.0.bytes
    }
}
impl From<SharedBlob> for axum::body::Bytes {
    fn from(value: SharedBlob) -> Self {
        Self::from_owner(value)
    }
}
impl PartialEq for SharedBlob {
    fn eq(&self, other: &Self) -> bool {
        self.0.bytes == other.0.bytes
    }
}
impl Eq for SharedBlob {}
impl PartialEq<Vec<u8>> for SharedBlob {
    fn eq(&self, other: &Vec<u8>) -> bool {
        &self.0.bytes == other
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(crate) struct BlobMap(HashMap<u64, SharedBlob>);
impl BlobMap {
    pub fn new() -> Self {
        Self::default()
    }
    pub fn insert(&mut self, id: u64, bytes: impl Into<SharedBlob>) -> Option<SharedBlob> {
        self.0.insert(id, bytes.into())
    }
    pub fn extend<B: Into<SharedBlob>>(&mut self, values: impl IntoIterator<Item = (u64, B)>) {
        for (id, bytes) in values {
            self.insert(id, bytes);
        }
    }
    pub fn admit(&self, arena: &mut PageCharge) -> Result<()> {
        for bytes in self.0.values() {
            bytes.admit(arena)?;
        }
        Ok(())
    }
    pub fn uncharged_bytes(&self) -> Result<u64> {
        self.0
            .values()
            .try_fold(0u64, |sum, bytes| sum.checked_add(bytes.uncharged_bytes()))
            .context("Shared blob residency overflow")
    }
}
impl Deref for BlobMap {
    type Target = HashMap<u64, SharedBlob>;
    fn deref(&self) -> &Self::Target {
        &self.0
    }
}
impl DerefMut for BlobMap {
    fn deref_mut(&mut self) -> &mut Self::Target {
        &mut self.0
    }
}
impl rerun_xr_replay::preparation::PreparedBlobs for BlobMap {
    fn get(&self, id: u64) -> Option<&[u8]> {
        self.0.get(&id).map(AsRef::as_ref)
    }
}
impl IntoIterator for BlobMap {
    type Item = (u64, SharedBlob);
    type IntoIter = std::collections::hash_map::IntoIter<u64, SharedBlob>;
    fn into_iter(self) -> Self::IntoIter {
        self.0.into_iter()
    }
}
impl<'a> IntoIterator for &'a BlobMap {
    type Item = (&'a u64, &'a SharedBlob);
    type IntoIter = std::collections::hash_map::Iter<'a, u64, SharedBlob>;
    fn into_iter(self) -> Self::IntoIter {
        self.0.iter()
    }
}
impl<B: Into<SharedBlob>> FromIterator<(u64, B)> for BlobMap {
    fn from_iter<T: IntoIterator<Item = (u64, B)>>(values: T) -> Self {
        let mut result = Self::new();
        result.extend(values);
        result
    }
}
impl<B: Into<SharedBlob>, const N: usize> From<[(u64, B); N]> for BlobMap {
    fn from(values: [(u64, B); N]) -> Self {
        values.into_iter().collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_ingest::paging::budget::PageBudget;
    #[test]
    fn identical_retained_resources_reuse_the_allocation_and_reject_collision() -> Result<()> {
        let source = serde_json::json!({"entity_idx":1,"view_id":0,"kind":"points","blob_ids":[7],"params":{}});
        let parts = crate::scene_parts::SceneParts::default().prepare(vec![source], None)?;
        let previous = BlobMap::from([(7, vec![5; 64])]);
        let mut next = BlobMap::from([(7, vec![5; 64])]);
        parts.retain_resources(&mut next, &previous)?;
        assert!(Arc::ptr_eq(&previous[&7].0, &next[&7].0));
        let mut collision = BlobMap::from([(7, vec![6; 64])]);
        assert!(parts.retain_resources(&mut collision, &previous).is_err());
        Ok(())
    }
    #[test]
    fn shared_payload_and_transfer_outlive_all_scene_containers() -> Result<()> {
        let budget = PageBudget::new(128)?;
        let mut arena = budget.reserve(128)?;
        let mut first = BlobMap::new();
        first.insert(7, vec![5; 64]);
        first.admit(Arc::get_mut(&mut arena).unwrap())?;
        let second = first.clone();
        assert!(Arc::ptr_eq(&first[&7].0, &second[&7].0));
        assert_eq!(first.uncharged_bytes()?, 0);
        assert_eq!(arena.bytes(), 64);
        assert_eq!(budget.used(), 128);
        let outbound = second[&7].clone();
        drop(first);
        drop(second);
        drop(arena);
        assert_eq!(budget.used(), 64);
        assert_eq!(outbound.as_ref(), &[5; 64]);
        drop(outbound);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
}
