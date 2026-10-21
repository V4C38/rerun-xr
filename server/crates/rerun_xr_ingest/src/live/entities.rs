//! Append-only source identity across live catalog updates, views and reconnects.
use anyhow::{Context, Result, ensure};
use re_log_types::EntityPath;
use std::collections::BTreeMap;
pub struct LiveEntityIds {
    entries: BTreeMap<EntityPath, u32>,
    bytes: usize,
    max_entries: usize,
    max_bytes: usize,
}
impl LiveEntityIds {
    pub fn new(max_entries: usize, max_bytes: usize) -> Result<Self> {
        ensure!(
            (1..=65536).contains(&max_entries) && max_bytes > 0,
            "Invalid live entity identity bounds"
        );
        Ok(Self {
            entries: BTreeMap::new(),
            bytes: 0,
            max_entries,
            max_bytes,
        })
    }
    pub fn get(&self, path: &EntityPath) -> Option<u32> {
        self.entries.get(path).copied()
    }
    pub fn entries(&self) -> impl Iterator<Item = (&EntityPath, u32)> {
        self.entries.iter().map(|(p, id)| (p, *id))
    }
    pub fn prepare(&self, path: &EntityPath) -> Result<Vec<EntityPath>> {
        ensure!(
            path.to_string().len() <= 4096,
            "Live entity path exceeds4096bytes"
        );
        let mut paths = Vec::new();
        let mut current = Some(path.clone());
        let mut bytes = self.bytes;
        while let Some(path) = current {
            current = path.parent();
            if !self.entries.contains_key(&path) {
                bytes = bytes
                    .checked_add(path.to_string().len())
                    .context("Live entity identity byte overflow")?;
                ensure!(
                    bytes <= self.max_bytes && self.entries.len() + paths.len() < self.max_entries,
                    "Live entity identity residency exceeds bound"
                );
                paths.push(path);
            }
        }
        paths.reverse();
        Ok(paths)
    }
    /// Prepared paths are committed only after EntityDb accepted the corresponding source chunk.
    pub fn commit(&mut self, paths: Vec<EntityPath>) {
        for path in paths {
            if !self.entries.contains_key(&path) {
                let index = self.entries.len() as u32;
                self.bytes += path.to_string().len();
                self.entries.insert(path, index);
            }
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn lexically_earlier_sources_do_not_renumber_existing_entities_and_admission_is_atomic()
    -> Result<()> {
        let mut ids = LiveEntityIds::new(32, 4096)?;
        ids.commit(ids.prepare(&"world/z".into())?);
        let original = ids.get(&"world/z".into()).unwrap();
        ids.commit(ids.prepare(&"world/a".into())?);
        assert_eq!(ids.get(&"world/z".into()), Some(original));
        assert_ne!(ids.get(&"world/a".into()), Some(original));
        let before = ids.entries.len();
        assert!(ids.prepare(&EntityPath::from("x".repeat(4097))).is_err());
        assert_eq!(ids.entries.len(), before);
        Ok(())
    }
}
