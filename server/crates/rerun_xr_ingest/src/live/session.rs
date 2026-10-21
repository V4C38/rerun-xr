//! Per-session follow-live scheduling. Preparing work is reversible; committing delivery is explicit.
use super::{
    caps::{DeliveryKey, DueDelivery, WallClockCaps},
    dirty::DirtySnapshot,
};
use anyhow::{Result, ensure};
use re_log_types::EntityPath;
use std::collections::BTreeMap;
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum CursorMode {
    Paused,
    Playing,
    FollowLive,
}
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Membership {
    pub key: DeliveryKey,
    pub path: EntityPath,
    pub spatial: bool,
    pub cap_hz: u32,
}
#[derive(Clone, Debug)]
pub struct PreparedLive {
    pub target: i64,
    pub source_revision: u64,
    pub deliveries: Vec<DueDelivery>,
    epoch: u64,
}
pub struct LiveSessionScheduler {
    mode: CursorMode,
    epoch: u64,
    membership: BTreeMap<DeliveryKey, Membership>,
    caps: WallClockCaps,
    latest_dirty: Option<DirtySnapshot>,
    newest: Option<i64>,
    capacity: usize,
}
impl LiveSessionScheduler {
    pub fn new(capacity: usize) -> Result<Self> {
        Ok(Self {
            mode: CursorMode::Paused,
            epoch: 1,
            membership: BTreeMap::new(),
            caps: WallClockCaps::new(capacity).map_err(anyhow::Error::msg)?,
            latest_dirty: None,
            newest: None,
            capacity,
        })
    }
    pub fn mode(&self) -> CursorMode {
        self.mode
    }
    /// Validate all view/source memberships before replacing any active subscriptions.
    pub fn set_membership(&mut self, members: impl IntoIterator<Item = Membership>) -> Result<()> {
        let mut next = BTreeMap::new();
        for member in members {
            ensure!(next.len() < self.capacity, "Live membership bound exceeded");
            ensure!((1..=30).contains(&member.cap_hz), "Live cap must be1..30Hz");
            ensure!(
                !next.contains_key(&member.key),
                "Duplicate live presentation membership"
            );
            next.insert(member.key, member);
        }
        if next == self.membership {
            return Ok(());
        }
        let epoch = self
            .epoch
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Live subscription epoch exhausted"))?;
        let mut caps = self.caps.clone();
        for key in self.membership.keys().filter(|key| !next.contains_key(key)) {
            caps.remove(*key);
        }
        for member in next.values() {
            if let Some(old) = self.membership.get(&member.key) {
                ensure!(
                    old.path == member.path && old.spatial == member.spatial,
                    "Live presentation identity changed source"
                );
                caps.set_cap(member.key, member.cap_hz)
                    .map_err(anyhow::Error::msg)?;
            } else {
                caps.offer(
                    member.key,
                    self.latest_dirty.as_ref().map_or(0, |dirty| dirty.revision),
                    member.cap_hz,
                    true,
                )
                .map_err(anyhow::Error::msg)?;
            }
        }
        self.membership = next;
        self.caps = caps;
        self.epoch = epoch;
        Ok(())
    }
    /// User scrub/play always leaves follow-live; only the explicit toggle enables it again.
    pub fn set_mode(&mut self, mode: CursorMode) -> Result<()> {
        if self.mode == mode {
            return Ok(());
        }
        let epoch = self
            .epoch
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Live cursor epoch exhausted"))?;
        if mode == CursorMode::FollowLive {
            let mut caps = WallClockCaps::new(self.capacity).map_err(anyhow::Error::msg)?;
            for member in self.membership.values() {
                caps.offer(
                    member.key,
                    self.latest_dirty.as_ref().map_or(0, |dirty| dirty.revision),
                    member.cap_hz,
                    true,
                )
                .map_err(anyhow::Error::msg)?;
            }
            self.caps = caps;
        }
        self.mode = mode;
        self.epoch = epoch;
        Ok(())
    }
    /// `newest` is latest data on this session's selected recording timeline, never UTC/Instant.
    pub fn offer(&mut self, dirty: &DirtySnapshot, newest: Option<i64>) -> Result<()> {
        self.newest = newest;
        for member in self.membership.values() {
            if dirty.contains(&member.path, member.spatial) {
                let urgent = dirty.urgent
                    && (dirty.full || dirty.subtrees.iter().any(|p| member.path.starts_with(p)));
                self.caps
                    .offer(member.key, dirty.revision, member.cap_hz, urgent)
                    .map_err(anyhow::Error::msg)?;
            }
        }
        self.latest_dirty = Some(dirty.clone());
        Ok(())
    }
    pub fn prepare(
        &mut self,
        wall_elapsed_ns: u64,
        max_parts: usize,
    ) -> Result<Option<PreparedLive>> {
        if self.mode != CursorMode::FollowLive {
            return Ok(None);
        }
        let Some(target) = self.newest else {
            return Ok(None);
        };
        let deliveries = self
            .caps
            .due(wall_elapsed_ns, max_parts)
            .map_err(anyhow::Error::msg)?;
        if deliveries.is_empty() {
            return Ok(None);
        }
        Ok(Some(PreparedLive {
            target,
            source_revision: self.latest_dirty.as_ref().map_or(0, |d| d.revision),
            deliveries,
            epoch: self.epoch,
        }))
    }
    /// Call only after extraction, aggregate budgets, immutable blob admission AND socket delivery
    /// preparation have all succeeded. Any earlier failure simply drops PreparedLive.
    pub fn commit(&mut self, wall_elapsed_ns: u64, prepared: &PreparedLive) -> Result<bool> {
        if prepared.epoch != self.epoch || self.mode != CursorMode::FollowLive {
            return Ok(false);
        }
        // Validate monotonic time before any commit. due(0) performs that check without consuming work.
        self.caps
            .due(wall_elapsed_ns, 0)
            .map_err(anyhow::Error::msg)?;
        if !prepared
            .deliveries
            .iter()
            .all(|token| self.caps.accepts(*token))
        {
            return Ok(false);
        }
        for token in &prepared.deliveries {
            self.caps
                .acknowledge(*token, wall_elapsed_ns)
                .map_err(anyhow::Error::msg)?;
        }
        Ok(true)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::BTreeSet;
    fn dirty(revision: u64) -> DirtySnapshot {
        DirtySnapshot {
            revision,
            full: false,
            spatial: false,
            urgent: false,
            entities: [EntityPath::from("camera")].into_iter().collect(),
            subtrees: BTreeSet::new(),
        }
    }
    fn session() -> Result<LiveSessionScheduler> {
        let mut s = LiveSessionScheduler::new(16)?;
        s.set_membership([Membership {
            key: DeliveryKey {
                view_id: 1,
                entity_idx: 7,
                class: 2,
            },
            path: "camera".into(),
            spatial: false,
            cap_hz: 5,
        }])?;
        s.set_mode(CursorMode::FollowLive)?;
        Ok(s)
    }
    #[test]
    fn failed_preparation_stays_dirty_and_clock_is_wall_time() -> Result<()> {
        let mut s = session()?;
        s.offer(&dirty(10), Some(i64::MAX - 1))?;
        let failed = s.prepare(0, 8)?.unwrap();
        assert_eq!(failed.target, i64::MAX - 1);
        let retry = s.prepare(1, 8)?.unwrap();
        assert_eq!(retry.deliveries, failed.deliveries);
        assert!(s.commit(1, &retry)?);
        s.offer(&dirty(11), Some(-8_000_000_000))?;
        assert!(s.prepare(199_999_999, 8)?.is_none());
        let next = s.prepare(200_000_001, 8)?.unwrap();
        assert_eq!(next.target, -8_000_000_000);
        assert!(s.commit(200_000_001, &next)?);
        Ok(())
    }
    #[test]
    fn pause_and_hidden_view_invalidate_inflight_without_resurrection() -> Result<()> {
        let mut s = session()?;
        s.offer(&dirty(1), Some(1))?;
        let old = s.prepare(0, 8)?.unwrap();
        s.set_mode(CursorMode::Paused)?;
        assert!(!s.commit(1, &old)?);
        assert!(s.prepare(2, 8)?.is_none());
        s.set_mode(CursorMode::FollowLive)?;
        let reenter = s.prepare(3, 8)?.unwrap();
        s.set_membership([])?;
        assert!(!s.commit(4, &reenter)?);
        assert!(s.prepare(5, 8)?.is_none());
        Ok(())
    }
    #[test]
    fn new_dirty_revision_survives_older_success_and_invalid_candidate_is_atomic() -> Result<()> {
        let mut s = session()?;
        s.offer(&dirty(1), Some(1))?;
        let old = s.prepare(0, 8)?.unwrap();
        s.offer(&dirty(2), Some(2))?;
        assert!(s.commit(0, &old)?);
        assert_eq!(s.prepare(200_000_000, 8)?.unwrap().source_revision, 2);
        assert!(
            s.set_membership([Membership {
                key: DeliveryKey {
                    view_id: 9,
                    entity_idx: 7,
                    class: 2
                },
                path: "camera".into(),
                spatial: false,
                cap_hz: 0
            }])
            .is_err()
        );
        assert_eq!(
            s.prepare(200_000_000, 8)?.unwrap().deliveries[0]
                .key
                .view_id,
            1
        );
        Ok(())
    }
}
#[cfg(test)]
mod overflow_caps_tests {
    use super::*;
    use std::collections::BTreeSet;
    #[test]
    fn full_requery_overflow_does_not_bypass_wall_clock_cap() -> Result<()> {
        let mut session = LiveSessionScheduler::new(8)?;
        session.set_membership([Membership {
            key: DeliveryKey {
                view_id: 0,
                entity_idx: 1,
                class: 0,
            },
            path: "points".into(),
            spatial: true,
            cap_hz: 1,
        }])?;
        session.set_mode(CursorMode::FollowLive)?;
        let mut dirty = DirtySnapshot {
            revision: 1,
            full: true,
            spatial: false,
            urgent: false,
            entities: BTreeSet::new(),
            subtrees: BTreeSet::new(),
        };
        session.offer(&dirty, Some(1))?;
        let initial = session.prepare(0, 8)?.unwrap();
        session.commit(0, &initial)?;
        for revision in 2..30 {
            dirty.revision = revision;
            session.offer(&dirty, Some(revision as i64))?;
            assert!(session.prepare(revision * 10_000_000, 8)?.is_none());
        }
        assert_eq!(session.prepare(1_000_000_000, 8)?.unwrap().target, 29);
        Ok(())
    }
}
#[cfg(test)]
mod membership_cap_tests {
    use super::*;
    use std::collections::BTreeSet;
    #[test]
    fn new_source_membership_does_not_reset_existing_delivery_clock() -> Result<()> {
        let old = Membership {
            key: DeliveryKey {
                view_id: 0,
                entity_idx: 1,
                class: 0,
            },
            path: "old".into(),
            spatial: false,
            cap_hz: 1,
        };
        let new = Membership {
            key: DeliveryKey {
                view_id: 0,
                entity_idx: 2,
                class: 0,
            },
            path: "new".into(),
            spatial: false,
            cap_hz: 1,
        };
        let mut session = LiveSessionScheduler::new(8)?;
        session.set_membership([old.clone()])?;
        session.set_mode(CursorMode::FollowLive)?;
        let mut dirty = DirtySnapshot {
            revision: 1,
            full: false,
            spatial: false,
            urgent: false,
            entities: ["old".into()].into_iter().collect(),
            subtrees: BTreeSet::new(),
        };
        session.offer(&dirty, Some(1))?;
        let first = session.prepare(0, 8)?.unwrap();
        session.commit(0, &first)?;
        dirty.revision = 2;
        session.offer(&dirty, Some(2))?;
        session.set_membership([old.clone(), new.clone()])?;
        let added = session.prepare(100_000_000, 8)?.unwrap();
        assert_eq!(added.deliveries.len(), 1);
        assert_eq!(added.deliveries[0].key, new.key);
        session.commit(100_000_000, &added)?;
        assert!(session.prepare(200_000_000, 8)?.is_none());
        assert_eq!(
            session.prepare(1_000_000_000, 8)?.unwrap().deliveries[0].key,
            old.key
        );
        Ok(())
    }
}
