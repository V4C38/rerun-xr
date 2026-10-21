//! Per-session live dirty delivery at wall-clock caps, independent of source timestamps.
use std::collections::BTreeMap;
#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
pub struct DeliveryKey {
    pub view_id: u32,
    pub entity_idx: u32,
    pub class: u16,
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct DueDelivery {
    pub key: DeliveryKey,
    pub revision: u64,
    epoch: u64,
}
#[derive(Clone)]
struct Pending {
    epoch: u64,
    cap_hz: u32,
    last_sent_ns: Option<u64>,
    delivered_revision: Option<u64>,
    revision: Option<u64>,
    urgent: bool,
}
#[derive(Clone)]
pub struct WallClockCaps {
    records: BTreeMap<DeliveryKey, Pending>,
    max_records: usize,
    next_epoch: u64,
    last_clock_ns: u64,
    cursor: Option<DeliveryKey>,
}
impl WallClockCaps {
    pub fn new(max_records: usize) -> Result<Self, &'static str> {
        if !(1..=65536).contains(&max_records) {
            return Err("Invalid live delivery membership bound");
        }
        Ok(Self {
            records: BTreeMap::new(),
            max_records,
            next_epoch: 1,
            last_clock_ns: 0,
            cursor: None,
        })
    }
    /// Clear/presence changes may bypass the rate interval. Ordinary updates coalesce
    /// to the latest revision and remain pending until successfully delivered.
    pub fn offer(
        &mut self,
        key: DeliveryKey,
        revision: u64,
        cap_hz: u32,
        urgent: bool,
    ) -> Result<(), &'static str> {
        if !(1..=30).contains(&cap_hz) {
            return Err("Live wall-clock cap must be1..30Hz");
        }
        if !self.records.contains_key(&key) {
            if self.records.len() >= self.max_records {
                return Err("Live delivery membership bound exceeded");
            }
            let epoch = self.next_epoch;
            self.next_epoch = epoch
                .checked_add(1)
                .ok_or("Live delivery epoch exhausted")?;
            self.records.insert(
                key,
                Pending {
                    epoch,
                    cap_hz,
                    last_sent_ns: None,
                    delivered_revision: None,
                    revision: None,
                    urgent: false,
                },
            );
        }
        let state = self.records.get_mut(&key).unwrap();
        state.cap_hz = cap_hz;
        if state.delivered_revision.is_none_or(|old| revision > old) {
            state.revision = Some(state.revision.map_or(revision, |old| old.max(revision)));
            state.urgent |= urgent;
        }
        Ok(())
    }
    fn clock(&mut self, now_ns: u64) -> Result<(), &'static str> {
        if now_ns < self.last_clock_ns {
            return Err("Live scheduler requires a monotonic wall clock");
        }
        self.last_clock_ns = now_ns;
        Ok(())
    }
    /// Obtaining a token does not consume dirtiness or advance its clock. Failed
    /// extraction, full socket queues and cancellation can retry the same revision.
    pub fn due(&mut self, now_ns: u64, max_work: usize) -> Result<Vec<DueDelivery>, &'static str> {
        self.clock(now_ns)?;
        if max_work == 0 {
            return Ok(Vec::new());
        }
        let mut output = Vec::new();
        let eligible = |state: &Pending| {
            state.revision.is_some()
                && (state.urgent
                    || state.last_sent_ns.is_none_or(|last| {
                        now_ns
                            >= last
                                .saturating_add(1_000_000_000_u64.div_ceil(u64::from(state.cap_hz)))
                    }))
        };
        let cursor = self.cursor;
        for (&key, state) in self
            .records
            .iter()
            .filter(|(key, _)| cursor.is_none_or(|c| **key > c))
            .chain(
                self.records
                    .iter()
                    .filter(|(key, _)| cursor.is_some_and(|c| **key <= c)),
            )
        {
            if eligible(state) {
                output.push(DueDelivery {
                    key,
                    revision: state.revision.unwrap(),
                    epoch: state.epoch,
                });
                if output.len() == max_work {
                    break;
                }
            }
        }
        if let Some(last) = output.last() {
            self.cursor = Some(last.key);
        }
        Ok(output)
    }
    pub fn set_cap(&mut self, key: DeliveryKey, cap_hz: u32) -> Result<(), &'static str> {
        if !(1..=30).contains(&cap_hz) {
            return Err("Live wall-clock cap must be1..30Hz");
        }
        self.records
            .get_mut(&key)
            .ok_or("Unknown live membership")?
            .cap_hz = cap_hz;
        Ok(())
    }
    pub fn accepts(&self, delivery: DueDelivery) -> bool {
        self.records.get(&delivery.key).is_some_and(|state| {
            state.epoch == delivery.epoch
                && state
                    .delivered_revision
                    .is_none_or(|r| r < delivery.revision)
        })
    }
    pub fn acknowledge(
        &mut self,
        delivery: DueDelivery,
        now_ns: u64,
    ) -> Result<bool, &'static str> {
        self.clock(now_ns)?;
        let Some(state) = self
            .records
            .get_mut(&delivery.key)
            .filter(|state| state.epoch == delivery.epoch)
        else {
            return Ok(false);
        };
        if state
            .delivered_revision
            .is_some_and(|r| r >= delivery.revision)
        {
            return Ok(false);
        }
        state.last_sent_ns = Some(now_ns);
        state.delivered_revision = Some(delivery.revision);
        if state.revision.is_some_and(|r| r <= delivery.revision) {
            state.revision = None;
            state.urgent = false;
        }
        Ok(true)
    }
    pub fn pending_count(&self) -> usize {
        self.records
            .values()
            .filter(|state| state.revision.is_some())
            .count()
    }
    pub fn remove_view(&mut self, view: u32) {
        self.records.retain(|key, _| key.view_id != view);
    }
    pub fn remove(&mut self, key: DeliveryKey) {
        self.records.remove(&key);
    }
    pub fn len(&self) -> usize {
        self.records.len()
    }
    pub fn is_empty(&self) -> bool {
        self.records.is_empty()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn key(entity: u32, class: u16) -> DeliveryKey {
        DeliveryKey {
            view_id: 0,
            entity_idx: entity,
            class,
        }
    }
    #[test]
    fn source_bursts_coalesce_but_unsent_changes_survive_caps_and_socket_failures() {
        let mut caps = WallClockCaps::new(4).unwrap();
        caps.offer(key(1, 1), 1, 5, false).unwrap();
        let first = caps.due(0, 4).unwrap()[0];
        assert_eq!(caps.due(0, 4).unwrap()[0], first);
        caps.acknowledge(first, 0).unwrap();
        for revision in 2..1000 {
            caps.offer(key(1, 1), revision, 5, false).unwrap();
        }
        assert!(caps.due(199_999_999, 4).unwrap().is_empty());
        let latest = caps.due(200_000_000, 4).unwrap()[0];
        assert_eq!(latest.revision, 999);
        caps.offer(key(1, 1), 1000, 5, false).unwrap();
        caps.acknowledge(latest, 200_000_000).unwrap();
        assert_eq!(caps.pending_count(), 1);
        assert_eq!(caps.due(400_000_000, 4).unwrap()[0].revision, 1000);
    }
    #[test]
    fn archetypes_views_and_presence_have_independent_admission() {
        let mut caps = WallClockCaps::new(4).unwrap();
        for (class, rate) in [(1, 2), (2, 30)] {
            caps.offer(key(1, class), 1, rate, false).unwrap();
        }
        for delivery in caps.due(0, 4).unwrap() {
            caps.acknowledge(delivery, 0).unwrap();
        }
        caps.offer(key(1, 1), 2, 2, false).unwrap();
        caps.offer(key(1, 2), 2, 30, false).unwrap();
        assert_eq!(caps.due(40_000_000, 4).unwrap()[0].key.class, 2);
        caps.offer(key(1, 1), 3, 2, true).unwrap();
        assert!(
            caps.due(40_000_000, 4)
                .unwrap()
                .iter()
                .any(|d| d.key.class == 1 && d.revision == 3)
        );
        caps.remove_view(0);
        assert!(caps.is_empty());
    }
    #[test]
    fn bounded_round_robin_and_stale_epoch_tokens() {
        let mut caps = WallClockCaps::new(3).unwrap();
        for i in 0..3 {
            caps.offer(key(i, 1), 1, 5, false).unwrap();
        }
        assert!(caps.offer(key(4, 1), 1, 5, false).is_err());
        let a = caps.due(0, 1).unwrap()[0];
        let b = caps.due(0, 1).unwrap()[0];
        assert_ne!(a.key, b.key);
        caps.remove(a.key);
        caps.offer(a.key, 1, 5, false).unwrap();
        assert!(!caps.acknowledge(a, 0).unwrap());
        assert!(caps.due(1, 0).unwrap().is_empty());
        assert!(caps.due(0, 1).is_err());
    }
}
