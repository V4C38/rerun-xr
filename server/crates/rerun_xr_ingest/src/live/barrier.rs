//! Shared dirty acknowledgement frontier across active sessions. Staging/failed delivery is not an ack.
use std::collections::BTreeMap;
pub struct SharedAckBarrier {
    sessions: BTreeMap<u64, u64>,
    limit: usize,
}
impl SharedAckBarrier {
    pub fn new(limit: usize) -> Result<Self, &'static str> {
        if !(1..=4096).contains(&limit) {
            return Err("Invalid live client bound");
        }
        Ok(Self {
            sessions: BTreeMap::new(),
            limit,
        })
    }
    pub fn subscribe(&mut self, client: u64) -> Result<(), &'static str> {
        if !self.sessions.contains_key(&client) {
            if self.sessions.len() >= self.limit {
                return Err("Live client bound exceeded");
            }
            self.sessions.insert(client, 0);
        }
        Ok(())
    }
    pub fn unsubscribe(&mut self, client: u64) {
        self.sessions.remove(&client);
    }
    /// Call only after that session's complete scene+pending delivery transaction commits.
    pub fn prepared(&mut self, client: u64, revision: u64) -> bool {
        if let Some(old) = self.sessions.get_mut(&client) {
            *old = (*old).max(revision);
            true
        } else {
            false
        }
    }
    pub fn can_acknowledge(&self, revision: u64) -> bool {
        !self.sessions.is_empty() && self.sessions.values().all(|prepared| *prepared >= revision)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn every_active_session_must_commit_and_new_subscribers_start_unprepared() {
        let mut b = SharedAckBarrier::new(2).unwrap();
        b.subscribe(1).unwrap();
        b.subscribe(2).unwrap();
        assert!(!b.can_acknowledge(1));
        assert!(b.prepared(1, 5));
        assert!(!b.can_acknowledge(5));
        b.prepared(2, 4);
        assert!(!b.can_acknowledge(5));
        b.prepared(2, 5);
        assert!(b.can_acknowledge(5));
        b.unsubscribe(2);
        b.subscribe(2).unwrap();
        assert!(!b.can_acknowledge(5));
        assert!(!b.prepared(3, 99));
        b.unsubscribe(2);
        assert!(b.can_acknowledge(5));
        assert!(!b.can_acknowledge(6));
    }
}
