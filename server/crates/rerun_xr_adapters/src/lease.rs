//! Deterministic motion admission. The network worker must service `deadline` before normal input.
use anyhow::{Result, ensure};
use std::{
    collections::BTreeMap,
    time::{Duration, Instant},
};
pub const SILENCE: Duration = Duration::from_millis(500);
pub const TWIST_PERIOD: Duration = Duration::from_millis(50);
pub const CLICK_PERIOD: Duration = Duration::from_millis(100);
pub const MAX_CLIENTS: usize = 64;
#[derive(Clone, Copy, Debug)]
pub struct Stamp {
    pub client: u64,
    pub epoch: u64,
    pub generation: u64,
    pub at: Instant,
}
#[derive(Default)]
struct Client {
    epoch: u64,
    click: Option<Instant>,
}
#[derive(Clone, Copy)]
struct Owner {
    client: u64,
    epoch: u64,
    input: Instant,
}
#[derive(Default)]
pub struct Policy {
    clients: BTreeMap<u64, Client>,
    owner: Option<Owner>,
    twist: Option<Instant>,
    generation: u64,
}
impl Policy {
    pub fn register(&mut self, client: u64) -> Result<()> {
        ensure!(
            client != 0 && !self.clients.contains_key(&client),
            "Invalid or duplicate controller"
        );
        ensure!(
            self.clients.len() < MAX_CLIENTS,
            "Controller admission exhausted"
        );
        self.clients.insert(client, Client::default());
        Ok(())
    }
    pub fn generation(&self) -> u64 {
        self.generation
    }
    pub fn stamp(&self, client: u64, at: Instant) -> Result<Stamp> {
        let state = self
            .clients
            .get(&client)
            .ok_or_else(|| anyhow::anyhow!("Controller disconnected"))?;
        Ok(Stamp {
            client,
            epoch: state.epoch,
            generation: self.generation,
            at,
        })
    }
    pub fn owner(&self) -> Option<u64> {
        self.owner.map(|owner| owner.client)
    }
    pub fn deadline(&self) -> Option<Instant> {
        self.owner.map(|owner| owner.input + SILENCE)
    }
    pub fn disconnect(&mut self, client: u64) -> bool {
        self.clients.remove(&client);
        if self.owner() == Some(client) {
            self.owner = None;
            self.generation += 1;
            true
        } else {
            false
        }
    }
    fn valid(&self, stamp: Stamp, now: Instant) -> Result<()> {
        let client = self
            .clients
            .get(&stamp.client)
            .ok_or_else(|| anyhow::anyhow!("Controller disconnected"))?;
        ensure!(
            client.epoch == stamp.epoch && self.generation == stamp.generation,
            "Command superseded by stop"
        );
        ensure!(
            stamp.at <= now && now.duration_since(stamp.at) < SILENCE,
            "Stale controller input"
        );
        Ok(())
    }
    pub fn click(&mut self, stamp: Stamp, now: Instant) -> Result<()> {
        self.valid(stamp, now)?;
        let client = self.clients.get_mut(&stamp.client).unwrap();
        ensure!(
            client
                .click
                .is_none_or(|last| now.duration_since(last) >= CLICK_PERIOD),
            "Click debounced"
        );
        client.click = Some(now);
        Ok(())
    }
    /// Call immediately before the bounded socket send; a send failure must clear ownership.
    pub fn twist(&mut self, stamp: Stamp, now: Instant) -> Result<()> {
        self.valid(stamp, now)?;
        ensure!(
            self.owner
                .is_none_or(|owner| owner.client == stamp.client && owner.epoch == stamp.epoch),
            "Another controller owns teleoperation"
        );
        ensure!(
            self.twist
                .is_none_or(|last| now.duration_since(last) >= TWIST_PERIOD),
            "Twist rate limited"
        );
        self.twist = Some(now);
        self.owner = Some(Owner {
            client: stamp.client,
            epoch: stamp.epoch,
            input: stamp.at,
        });
        Ok(())
    }
    pub fn heartbeat(&mut self, stamp: Stamp, now: Instant) -> Result<()> {
        self.valid(stamp, now)?;
        let owner = self
            .owner
            .as_ref()
            .ok_or_else(|| anyhow::anyhow!("No teleoperation lease"))?;
        ensure!(
            owner.client == stamp.client && owner.epoch == stamp.epoch,
            "Another controller owns teleoperation"
        );
        // Transport liveness is not fresh motion input. The original Twist
        // deadline must still stop a frozen/disconnected input producer.
        Ok(())
    }
    /// Priority stop invalidates older queued input before the worker drains its normal queue.
    pub fn stop(&mut self, client: u64, epoch: u64) -> Result<()> {
        let state = self
            .clients
            .get_mut(&client)
            .ok_or_else(|| anyhow::anyhow!("Controller disconnected"))?;
        ensure!(epoch > state.epoch, "Stop epoch must advance");
        state.epoch = epoch;
        self.generation += 1;
        self.owner = None;
        Ok(())
    }
    pub fn expired(&mut self, now: Instant) -> bool {
        if self.deadline().is_some_and(|deadline| now >= deadline) {
            self.owner = None;
            self.generation += 1;
            true
        } else {
            false
        }
    }
    pub fn stop_all(&mut self) {
        self.owner = None;
        self.generation += 1;
    }
    /// Clears the local lease; it cannot assert that a failed transport stopped remote hardware.
    pub fn transport_lost(&mut self) {
        self.owner = None;
        self.generation += 1;
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn stamp(client: u64, epoch: u64, at: Instant) -> Stamp {
        Stamp {
            client,
            epoch,
            generation: epoch,
            at,
        }
    }
    #[test]
    fn silence_uses_actual_input_time_and_other_clients_cannot_extend_it() -> Result<()> {
        let start = Instant::now();
        let mut p = Policy::default();
        p.register(1)?;
        p.register(2)?;
        p.twist(stamp(1, 0, start), start + Duration::from_millis(300))?;
        assert_eq!(p.deadline(), Some(start + SILENCE));
        assert!(
            p.heartbeat(
                stamp(2, 0, start + Duration::from_millis(400)),
                start + Duration::from_millis(400)
            )
            .is_err()
        );
        p.heartbeat(
            stamp(1, 0, start + Duration::from_millis(450)),
            start + Duration::from_millis(450),
        )?;
        assert_eq!(
            p.deadline(),
            Some(start + SILENCE),
            "heartbeat renewed motion input"
        );
        assert!(!p.expired(start + Duration::from_millis(499)));
        assert!(p.expired(start + SILENCE));
        assert_eq!(p.owner(), None);
        assert!(p.twist(stamp(1, 0, start), start + SILENCE).is_err());
        Ok(())
    }
    #[test]
    fn stop_invalidates_queued_motion_and_disconnect_only_stops_the_owner() -> Result<()> {
        let t = Instant::now();
        let mut p = Policy::default();
        p.register(1)?;
        p.register(2)?;
        p.twist(stamp(1, 0, t), t)?;
        p.stop(1, 1)?;
        assert!(p.twist(stamp(1, 0, t), t + TWIST_PERIOD).is_err());
        p.twist(stamp(1, 1, t + TWIST_PERIOD), t + TWIST_PERIOD)?;
        assert!(!p.disconnect(2));
        assert_eq!(p.owner(), Some(1));
        assert!(p.disconnect(1));
        assert_eq!(p.owner(), None);
        assert!(p.twist(stamp(1, 1, t), t + TWIST_PERIOD).is_err());
        Ok(())
    }
    #[test]
    fn global_stop_and_timeout_invalidate_other_clients_queued_motion() -> Result<()> {
        let t = Instant::now();
        let mut p = Policy::default();
        p.register(1)?;
        p.register(2)?;
        let queued = p.stamp(2, t)?;
        p.stop(1, 1)?;
        assert!(p.twist(queued, t + TWIST_PERIOD).is_err());
        p.twist(p.stamp(2, t + TWIST_PERIOD)?, t + TWIST_PERIOD)?;
        let queued = p.stamp(1, t + TWIST_PERIOD)?;
        assert!(p.expired(t + TWIST_PERIOD + SILENCE));
        assert!(p.twist(queued, t + TWIST_PERIOD + SILENCE).is_err());
        Ok(())
    }
    #[test]
    fn total_twist_rate_click_debounce_and_registration_are_bounded() -> Result<()> {
        let t = Instant::now();
        let mut p = Policy::default();
        for id in 1..=MAX_CLIENTS as u64 {
            p.register(id)?;
        }
        assert!(p.register(65).is_err());
        assert!(p.register(1).is_err());
        p.click(stamp(1, 0, t), t)?;
        assert!(
            p.click(stamp(1, 0, t), t + Duration::from_millis(99))
                .is_err()
        );
        p.click(stamp(1, 0, t + CLICK_PERIOD), t + CLICK_PERIOD)?;
        p.twist(stamp(1, 0, t), t)?;
        assert!(
            p.twist(stamp(2, 0, t), t + Duration::from_millis(49))
                .is_err()
        );
        assert!(
            p.twist(stamp(2, 0, t + TWIST_PERIOD), t + TWIST_PERIOD)
                .is_err()
        );
        assert_eq!(p.owner(), Some(1));
        assert!(p.disconnect(1));
        p.twist(p.stamp(2, t + TWIST_PERIOD)?, t + TWIST_PERIOD)?;
        assert_eq!(p.owner(), Some(2));
        Ok(())
    }
}
