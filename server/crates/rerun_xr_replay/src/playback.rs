//! Shared replay clock. Absolute source timestamps never enter floating point.
use anyhow::{Result, ensure};
use std::time::Instant;

#[derive(Debug, Clone)]
pub struct PlaybackClock {
    anchor: Instant,
    anchor_time: i64,
    bounds: [i64; 2],
    temporal: bool,
    playing: bool,
    /// Half-units for all supported rates. Exact rate arithmetic avoids drift.
    speed_halves: u8,
}
impl PlaybackClock {
    pub fn new(bounds: [i64; 2], cursor: i64, temporal: bool, now: Instant) -> Result<Self> {
        ensure!(bounds[0] <= bounds[1], "Reversed playback bounds");
        Ok(Self {
            anchor: now,
            anchor_time: cursor.clamp(bounds[0], bounds[1]),
            bounds,
            temporal,
            playing: false,
            speed_halves: 2,
        })
    }
    /// Source growth preserves the exact cursor, speed and active playback. GC clamps to retained data.
    pub fn update_bounds(&mut self, bounds: [i64; 2], now: Instant) -> Result<()> {
        ensure!(bounds[0] <= bounds[1], "Reversed playback bounds");
        let cursor = self.cursor(now);
        self.bounds = bounds;
        self.anchor_time = cursor.clamp(bounds[0], bounds[1]);
        self.anchor = now;
        if self.anchor_time == bounds[1] {
            self.playing = false;
        }
        Ok(())
    }
    pub fn anchor(&self) -> (i64, Instant) {
        (self.anchor_time, self.anchor)
    }
    pub fn from_shared(
        bounds: [i64; 2],
        cursor: i64,
        temporal: bool,
        anchor: Instant,
        playing: bool,
        speed: f64,
    ) -> Result<Self> {
        let mut clock = Self::new(bounds, cursor, temporal, anchor)?;
        ensure!(
            [0.5, 1., 2., 3., 5., 10.].contains(&speed),
            "Invalid shared playback speed"
        );
        clock.speed_halves = (speed * 2.) as u8;
        clock.playing = playing && clock.anchor_time < bounds[1];
        Ok(clock)
    }
    pub fn playing(&self) -> bool {
        self.playing
    }
    pub fn speed(&self) -> f64 {
        self.speed_halves as f64 / 2.
    }
    pub fn cursor(&mut self, now: Instant) -> i64 {
        if !self.playing {
            return self.anchor_time;
        }
        let nanos = now.saturating_duration_since(self.anchor).as_nanos();
        let elapsed = nanos
            .saturating_mul(if self.temporal { 1 } else { 30 })
            .saturating_mul(self.speed_halves as u128)
            / if self.temporal { 2 } else { 2_000_000_000 };
        let remaining = (self.bounds[1] as i128 - self.anchor_time as i128) as u128;
        if elapsed >= remaining {
            self.anchor_time = self.bounds[1];
            self.anchor = now;
            self.playing = false;
            return self.anchor_time;
        }
        (self.anchor_time as i128 + elapsed as i128) as i64
    }
    pub fn set_playing(&mut self, value: bool, now: Instant) {
        self.anchor_time = self.cursor(now);
        self.anchor = now;
        self.playing = value && self.anchor_time < self.bounds[1];
    }
    pub fn set_speed(&mut self, speed: f64, now: Instant) -> Result<()> {
        ensure!(
            [0.5, 1., 2., 3., 5., 10.].contains(&speed),
            "Playback speed must be 0.5, 1, 2, 3, 5 or 10"
        );
        self.anchor_time = self.cursor(now);
        self.anchor = now;
        self.speed_halves = (speed * 2.) as u8;
        Ok(())
    }
    /// Seeking preserves current play/pause state and reanchors elapsed time.
    pub fn seek(&mut self, time: i64, now: Instant) {
        self.anchor_time = time.clamp(self.bounds[0], self.bounds[1]);
        self.anchor = now;
        if self.anchor_time == self.bounds[1] {
            self.playing = false;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;
    #[test]
    fn precise_clock_speed_seek_and_clamp() -> Result<()> {
        let now = Instant::now();
        let t = 1_800_000_000_000_000_001;
        let mut clock = PlaybackClock::new([t, t + 10_000_000_000], t, true, now)?;
        clock.set_playing(true, now);
        assert_eq!(clock.cursor(now + Duration::from_nanos(3)), t + 3);
        clock.set_speed(0.5, now + Duration::from_nanos(3))?;
        assert_eq!(clock.cursor(now + Duration::from_nanos(7)), t + 5);
        clock.seek(t + 1, now + Duration::from_secs(1));
        assert_eq!(clock.cursor(now + Duration::from_secs(2)), t + 500_000_001);
        clock.set_playing(false, now + Duration::from_secs(2));
        assert_eq!(clock.cursor(now + Duration::from_secs(10)), t + 500_000_001);
        clock.set_playing(true, now + Duration::from_secs(10));
        assert_eq!(
            clock.cursor(now + Duration::from_secs(100)),
            t + 10_000_000_000
        );
        assert!(!clock.playing());
        Ok(())
    }
    #[test]
    fn sequence_is_30_ticks_not_nanoseconds() -> Result<()> {
        let now = Instant::now();
        let mut clock = PlaybackClock::new([100, 1000], 100, false, now)?;
        clock.set_speed(2., now)?;
        clock.set_playing(true, now);
        assert_eq!(clock.cursor(now + Duration::from_secs(1)), 160);
        assert!(clock.set_speed(f64::NAN, now).is_err());
        Ok(())
    }
    #[test]
    fn source_growth_and_gc_preserve_exact_playback_state() -> Result<()> {
        let now = Instant::now();
        let mut clock =
            PlaybackClock::new([i64::MAX - 100, i64::MAX - 50], i64::MAX - 99, true, now)?;
        clock.set_speed(0.5, now)?;
        clock.set_playing(true, now);
        clock.update_bounds([i64::MAX - 100, i64::MAX], now + Duration::from_nanos(4))?;
        assert!(clock.playing());
        assert_eq!(clock.speed(), 0.5);
        assert_eq!(clock.cursor(now + Duration::from_nanos(8)), i64::MAX - 95);
        clock.set_playing(false, now + Duration::from_nanos(8));
        clock.update_bounds([i64::MAX - 90, i64::MAX], now + Duration::from_secs(1))?;
        assert_eq!(clock.cursor(now + Duration::from_secs(2)), i64::MAX - 90);
        assert!(!clock.playing());
        assert!(clock.update_bounds([1, 0], now).is_err());
        assert_eq!(clock.cursor(now), i64::MAX - 90);
        Ok(())
    }
    #[test]
    fn every_rate_reanchors_exactly_and_rejects_invalid_without_mutation() -> Result<()> {
        let now = Instant::now();
        let epoch = 1_800_000_000_000_000_001;
        for speed in [0.5, 1., 2., 3., 5., 10.] {
            for temporal in [false, true] {
                let units = if temporal { 1_000_000_000 } else { 30 };
                let mut clock = PlaybackClock::from_shared(
                    [epoch, epoch + 100_000_000_000],
                    epoch,
                    temporal,
                    now,
                    true,
                    speed,
                )?;
                let next = now + Duration::from_secs(1);
                let expected = epoch + (speed * units as f64) as i64;
                assert_eq!(clock.cursor(next), expected);
                assert_eq!(clock.speed(), speed);
                for invalid in [
                    f64::NAN,
                    f64::INFINITY,
                    f64::NEG_INFINITY,
                    -1.,
                    0.,
                    0.75,
                    4.,
                    16.,
                ] {
                    assert!(clock.set_speed(invalid, next).is_err());
                    assert_eq!(clock.cursor(next), expected);
                    assert_eq!(clock.speed(), speed);
                    assert!(
                        PlaybackClock::from_shared([0, 100], 0, temporal, now, true, invalid)
                            .is_err()
                    );
                }
                clock.set_speed(10., next)?;
                assert_eq!(clock.cursor(next), expected);
                assert_eq!(
                    clock.cursor(next + Duration::from_secs(1)),
                    expected + units * 10
                );
                clock.set_playing(false, next + Duration::from_secs(1));
                assert_eq!(
                    clock.cursor(next + Duration::from_secs(2)),
                    expected + units * 10
                );
                clock.seek(epoch, next + Duration::from_secs(2));
                assert_eq!(clock.cursor(next + Duration::from_secs(3)), epoch);
                assert_eq!(clock.speed(), 10.);
            }
        }
        Ok(())
    }
    #[test]
    fn full_i64_range_does_not_overflow() -> Result<()> {
        let now = Instant::now();
        let mut clock = PlaybackClock::new([i64::MIN, i64::MAX], i64::MIN, true, now)?;
        clock.set_playing(true, now);
        assert_eq!(clock.cursor(now + Duration::from_nanos(1)), i64::MIN + 1);
        Ok(())
    }
}

/// Stable layout metadata is not a clock stream. Repeating it on every playback
/// tick can starve blob requests behind dozens of redundant UI model replacements.
#[derive(Default)]
pub struct MetadataGate {
    last_blueprint: Option<u64>,
}
impl MetadataGate {
    pub fn include(&mut self, frame: &serde_json::Value) -> anyhow::Result<bool> {
        if frame["type"] != "blueprint" {
            return Ok(true);
        }
        let identity = rerun_xr_protocol::blob_id(*b"BPLN", &serde_json::to_vec(frame)?);
        if self.last_blueprint == Some(identity) {
            return Ok(false);
        }
        self.last_blueprint = Some(identity);
        Ok(true)
    }
}
#[cfg(test)]
mod metadata_tests {
    use super::*;
    #[test]
    fn playback_suppresses_only_unchanged_blueprints() -> anyhow::Result<()> {
        let mut gate = MetadataGate::default();
        let mut frame = serde_json::json!({"type":"blueprint","views":[{"view_id":1,"view_from_root":[1,0,0,0,1,0,0,0,1,0,0,0]}]});
        assert!(gate.include(&frame)?);
        assert!(!gate.include(&frame)?);
        frame["views"][0]["view_from_root"][9] = serde_json::json!(1);
        assert!(gate.include(&frame)?);
        for kind in ["scene", "time", "subscription", "error"] {
            let frame = serde_json::json!({"type":kind});
            assert!(gate.include(&frame)? && gate.include(&frame)?);
        }
        Ok(())
    }
}
