//! Bounded dirty scopes from authoritative ChunkStoreEvents, including GC and clears.
use re_chunk_store::{ChunkMeta, ChunkStoreDiff, ChunkStoreEvent};
use re_log_types::{EntityPath, StoreId};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub struct DirtySnapshot {
    pub revision: u64,
    pub full: bool,
    pub spatial: bool,
    /// Clear/presence invalidations may bypass ordinary wall-clock intervals.
    pub urgent: bool,
    pub entities: BTreeSet<EntityPath>,
    pub subtrees: BTreeSet<EntityPath>,
}
impl DirtySnapshot {
    pub fn contains(&self, path: &EntityPath, is_spatial: bool) -> bool {
        self.full
            || (self.spatial && is_spatial)
            || self.entities.contains(path)
            || self.subtrees.iter().any(|parent| path.starts_with(parent))
    }
    pub fn is_empty(&self) -> bool {
        !self.full && !self.spatial && self.entities.is_empty() && self.subtrees.is_empty()
    }
}
pub struct DirtyTracker {
    store_id: StoreId,
    limit: usize,
    last_event: u64,
    snapshot: DirtySnapshot,
    entity_revisions: BTreeMap<EntityPath, u64>,
    subtree_revisions: BTreeMap<EntityPath, u64>,
    spatial_revision: u64,
    full_revision: u64,
    tracked_path_bytes: usize,
}
impl DirtyTracker {
    pub fn new(store_id: StoreId, max_paths: usize) -> Result<Self, &'static str> {
        if !(1..=65536).contains(&max_paths) {
            return Err("Invalid live dirty-path bound");
        }
        Ok(Self {
            store_id,
            limit: max_paths,
            last_event: 0,
            entity_revisions: BTreeMap::new(),
            subtree_revisions: BTreeMap::new(),
            spatial_revision: 0,
            full_revision: 1,
            tracked_path_bytes: 0,
            snapshot: DirtySnapshot {
                revision: 1,
                full: true,
                spatial: false,
                urgent: false,
                entities: BTreeSet::new(),
                subtrees: BTreeSet::new(),
            },
        })
    }
    pub fn snapshot(&self) -> DirtySnapshot {
        self.snapshot.clone()
    }
    /// Per-consumer changes since the last offered revision. A busy point source does not
    /// repeatedly dirty an unrelated static mesh while another client is paused or slow.
    pub fn snapshot_since(&self, revision: u64) -> DirtySnapshot {
        if revision >= self.snapshot.revision {
            return DirtySnapshot {
                revision: self.snapshot.revision,
                full: false,
                spatial: false,
                urgent: false,
                entities: BTreeSet::new(),
                subtrees: BTreeSet::new(),
            };
        }
        let full = revision < self.full_revision;
        let subtrees = self
            .subtree_revisions
            .iter()
            .filter(|(_, changed)| **changed > revision)
            .map(|(path, _)| path.clone())
            .collect::<BTreeSet<_>>();
        DirtySnapshot {
            revision: self.snapshot.revision,
            full,
            spatial: revision < self.spatial_revision,
            urgent: full || !subtrees.is_empty(),
            entities: self
                .entity_revisions
                .iter()
                .filter(|(_, changed)| **changed > revision)
                .map(|(path, _)| path.clone())
                .collect(),
            subtrees,
        }
    }
    /// Blueprint activation/settings changes invalidate same-application recording views.
    /// Each consumer still acknowledges only its successfully committed transaction.
    pub fn invalidate_full(&mut self) {
        self.snapshot.revision = self.snapshot.revision.saturating_add(1);
        self.snapshot.urgent = true;
        self.full();
    }
    fn full(&mut self) {
        self.full_revision = self.snapshot.revision;
        self.tracked_path_bytes = 0;
        self.entity_revisions.clear();
        self.subtree_revisions.clear();
        self.snapshot.full = true;
        self.snapshot.spatial = false;
        self.snapshot.entities.clear();
        self.snapshot.subtrees.clear();
    }
    fn meta(&mut self, meta: ChunkMeta) {
        let mut subtree = false;
        for component in &meta.components {
            let archetype = component
                .descriptor
                .archetype
                .as_ref()
                .map(|a| a.as_str())
                .unwrap_or("");
            let field = component.descriptor.component.as_str();
            if matches!(
                archetype,
                "rerun.archetypes.Transform3D"
                    | "rerun.archetypes.Pinhole"
                    | "rerun.archetypes.ViewCoordinates"
            ) || field.starts_with("Transform3D:")
                || field.starts_with("Pinhole:")
                || field.starts_with("ViewCoordinates:")
            {
                self.snapshot.spatial = true;
                self.spatial_revision = self.snapshot.revision;
            }
            if matches!(
                archetype,
                "rerun.archetypes.Clear" | "rerun.archetypes.AnnotationContext"
            ) || field.starts_with("Clear:")
                || field.starts_with("AnnotationContext:")
            {
                subtree = true;
            }
        }
        self.snapshot.urgent |= subtree;
        let previous = if subtree {
            self.subtree_revisions
                .insert(meta.entity_path.clone(), self.snapshot.revision)
        } else {
            self.entity_revisions
                .insert(meta.entity_path.clone(), self.snapshot.revision)
        };
        if previous.is_none() {
            self.tracked_path_bytes += meta.entity_path.to_string().len();
        }
        // Bound path text as well as map entries; long authored paths must not defeat residency.
        if self.entity_revisions.len() + self.subtree_revisions.len() > self.limit
            || self.tracked_path_bytes > 1024 * 1024
        {
            self.full();
        }
        if self.snapshot.full {
            return;
        }
        if subtree {
            self.snapshot
                .entities
                .retain(|path| !path.starts_with(&meta.entity_path));
            self.snapshot
                .subtrees
                .retain(|path| !path.starts_with(&meta.entity_path));
            self.snapshot.subtrees.insert(meta.entity_path);
        } else if !self
            .snapshot
            .subtrees
            .iter()
            .any(|parent| meta.entity_path.starts_with(parent))
        {
            self.snapshot.entities.insert(meta.entity_path);
        }
        if self.snapshot.entities.len() + self.snapshot.subtrees.len() > self.limit {
            self.full();
        }
    }
    pub fn process<'a>(
        &mut self,
        events: impl IntoIterator<Item = &'a ChunkStoreEvent>,
    ) -> Result<(), &'static str> {
        for event in events {
            if event.store_id != self.store_id {
                return Err("Live dirty event belongs to another recording");
            }
            if event.event_id <= self.last_event {
                continue;
            }
            let lost_events = event.event_id != self.last_event.saturating_add(1);
            self.last_event = event.event_id;
            self.snapshot.revision = self
                .snapshot
                .revision
                .checked_add(1)
                .ok_or("Live dirty revision exhausted")?;
            if lost_events {
                self.full();
                self.snapshot.urgent = true;
            }
            match &event.diff {
                ChunkStoreDiff::Addition(addition) => {
                    self.meta(ChunkMeta::from_chunk(addition.delta_chunk()))
                }
                ChunkStoreDiff::Deletion(deletion) => {
                    self.meta(ChunkMeta::from_chunk(&deletion.chunk))
                }
                ChunkStoreDiff::SchemaAddition(schema) => {
                    for meta in &schema.new_columns {
                        self.meta(meta.clone());
                    }
                }
                ChunkStoreDiff::VirtualAddition(manifest) => {
                    for meta in manifest.chunk_metas() {
                        self.meta(meta);
                    }
                }
            }
        }
        Ok(())
    }
    /// Acknowledge only after every active client copied the snapshot into its own
    /// pending queue. A newer event cannot be cleared by an older extraction token.
    pub fn acknowledge(&mut self, revision: u64) -> bool {
        if revision != self.snapshot.revision {
            return false;
        }
        self.snapshot.full = false;
        self.snapshot.spatial = false;
        self.snapshot.urgent = false;
        self.snapshot.entities.clear();
        self.snapshot.subtrees.clear();
        true
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use anyhow::Result;
    use re_sdk_types::archetypes as a;
    #[test]
    fn real_store_events_preserve_subtree_invalidations_and_revision_races() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("live_dirty_events").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("robot/points", &a::Points3D::new([[0., 0., 0.]]))?;
        rec.set_time_sequence("frame", 1);
        rec.log("robot", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let messages = storage.take();
        let id = messages
            .iter()
            .find(|m| m.store_id().is_recording())
            .unwrap()
            .store_id()
            .clone();
        let mut db = re_entity_db::EntityDb::new(id.clone());
        let mut dirty = DirtyTracker::new(id, 64).unwrap();
        let initial = dirty.snapshot().revision;
        assert!(dirty.acknowledge(initial));
        let mut saw_clear = false;
        for message in messages {
            let events = db.add_log_msg(&message)?;
            let before = dirty.snapshot();
            dirty.process(events.iter()).unwrap();
            if !events.is_empty() {
                assert!(!dirty.acknowledge(before.revision));
            }
            let snapshot = dirty.snapshot();
            saw_clear |= snapshot.subtrees.contains(&EntityPath::from("robot"));
        }
        let snapshot = dirty.snapshot();
        assert!(saw_clear);
        assert!(snapshot.contains(&EntityPath::from("robot/points"), true));
        assert!(!snapshot.contains(&EntityPath::from("other"), false));
        assert!(dirty.acknowledge(snapshot.revision));
        assert!(dirty.snapshot().is_empty());
        Ok(())
    }
    #[test]
    fn consumer_frontiers_do_not_redirty_static_entities_and_lost_scopes_are_full() -> Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("dirty_consumer_frontiers").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("static_mesh", &a::Points3D::new([[0., 0., 0.]]))?;
        rec.flush_blocking()?;
        let messages = memory.take();
        let id = messages
            .iter()
            .find(|m| m.store_id().is_recording())
            .unwrap()
            .store_id()
            .clone();
        let mut db = re_entity_db::EntityDb::new(id.clone());
        let mut dirty = DirtyTracker::new(id, 4).unwrap();
        for message in messages {
            dirty.process(db.add_log_msg(&message)?.iter()).unwrap();
        }
        let frontier = dirty.snapshot().revision;
        // Deliberately do not acknowledge: another consumer may still be paused behind this frontier.
        rec.set_time_sequence("frame", 1);
        rec.log("dynamic_points", &a::Points3D::new([[1., 0., 0.]]))?;
        rec.flush_blocking()?;
        for message in memory.take() {
            dirty.process(db.add_log_msg(&message)?.iter()).unwrap();
        }
        let delta = dirty.snapshot_since(frontier);
        assert!(!delta.full);
        assert!(delta.contains(&"dynamic_points".into(), false));
        assert!(!delta.contains(&"static_mesh".into(), false));
        assert!(dirty.snapshot_since(0).full);
        let frontier = delta.revision;
        for index in 0..10 {
            rec.log(
                format!("overflow/{index}"),
                &a::Points3D::new([[0., 0., 0.]]),
            )?;
        }
        rec.flush_blocking()?;
        for message in memory.take() {
            dirty.process(db.add_log_msg(&message)?.iter()).unwrap();
        }
        assert!(dirty.snapshot_since(frontier).full);
        assert!(dirty.entity_revisions.len() + dirty.subtree_revisions.len() <= 4);
        assert!(dirty.snapshot_since(dirty.snapshot().revision).is_empty());
        Ok(())
    }
    #[test]
    fn missed_events_and_path_overflow_promote_to_bounded_full_requery() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("live_dirty_bounds").memory()?;
        rec.set_time_sequence("frame", 0);
        for i in 0..20 {
            rec.log(format!("entity/{i}"), &a::Points3D::new([[0., 0., 0.]]))?;
        }
        rec.flush_blocking()?;
        let messages = storage.take();
        let id = messages
            .iter()
            .find(|m| m.store_id().is_recording())
            .unwrap()
            .store_id()
            .clone();
        let mut db = re_entity_db::EntityDb::new(id.clone());
        let mut dirty = DirtyTracker::new(id, 2).unwrap();
        dirty.acknowledge(dirty.snapshot().revision);
        let mut all = Vec::new();
        for msg in messages {
            all.extend(db.add_log_msg(&msg)?);
        }
        dirty.process(all.iter()).unwrap();
        assert!(dirty.snapshot().full);
        assert!(dirty.snapshot().entities.is_empty());
        dirty.acknowledge(dirty.snapshot().revision);
        if let Some(event) = all.last() {
            let mut missing = event.clone();
            missing.event_id += 2;
            dirty.process([&missing]).unwrap();
            assert!(dirty.snapshot().full);
        }
        Ok(())
    }
}
