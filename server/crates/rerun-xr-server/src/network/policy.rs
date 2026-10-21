//! Deterministic network admission. Source clocks/rate grids never enter this module.
use std::collections::BTreeMap;

pub const DEFAULT_MBPS: f64 = 120.;
pub const MAX_RESOURCES: usize = 65_536;

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Limit(pub u64);
impl Limit {
    pub fn mbps(value: f64) -> Result<Self, &'static str> {
        if !value.is_finite() || !(1. ..=1024.).contains(&value) {
            return Err("max_bitrate_mbps must be finite, 1..=1024");
        }
        Ok(Self((value * 1_000_000. / 8.).floor() as u64))
    }
}
#[derive(Clone, Debug)]
pub struct Resource {
    pub id: u64,
    pub bytes: usize,
    /// Exact delivered class/source rate. Static resources contribute cold bytes only.
    pub hz: f64,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Forecast {
    pub bytes_per_second: u64,
    pub cold_bytes: u64,
    pub unique_resources: usize,
}
pub fn forecast(resources: &[Resource]) -> Result<Forecast, &'static str> {
    if resources.len() > MAX_RESOURCES {
        return Err("Network resource inventory exceeds bound");
    }
    let mut unique: BTreeMap<u64, (usize, f64)> = BTreeMap::new();
    for r in resources {
        if !r.hz.is_finite() || r.hz < 0. || r.hz > 1000. || r.bytes > 64 * 1024 * 1024 + 256 * 1024
        {
            return Err("Invalid network resource rate/size");
        }
        let value = unique.entry(r.id).or_insert((r.bytes, r.hz));
        if value.0 != r.bytes {
            return Err("One immutable resource ID has different sizes");
        }
        value.1 = value.1.max(r.hz);
    }
    let mut per_second = 0u64;
    let mut cold = 0u64;
    for (bytes, hz) in unique.values() {
        cold = cold
            .checked_add(*bytes as u64)
            .ok_or("Cold byte overflow")?;
        per_second = per_second
            .checked_add((*bytes as f64 * hz).ceil() as u64)
            .ok_or("Forecast overflow")?;
    }
    Ok(Forecast {
        bytes_per_second: per_second,
        cold_bytes: cold,
        unique_resources: unique.len(),
    })
}

#[derive(Clone, Debug)]
pub struct Cloud {
    pub key: u64,
    pub count: usize,
    pub fixed_bytes: usize,
    pub bytes_per_point: usize,
    pub hz: f64,
    /// A screen-area preference, never permission to remove a source.
    pub importance: f64,
}
impl Cloud {
    fn bytes_per_second(&self, count: usize) -> u64 {
        let bytes = self.fixed_bytes + count * self.bytes_per_point;
        let wire = bytes + bytes.div_ceil(super::segments::CHUNK_BYTES) * 36;
        (wire as f64 * self.hz).ceil() as u64
    }
}
/// Presence-preserving weighted water fill. Immutable/static bytes never get a fake update rate.
/// Input must represent disjoint wire resources; shared copies are deduplicated before this call.
pub fn point_quotas(clouds: &[Cloud], allowance: u64) -> Result<Vec<usize>, &'static str> {
    if clouds.len() > MAX_RESOURCES {
        return Err("Network cloud inventory exceeds bound");
    }
    let mut seen = std::collections::BTreeSet::new();
    for cloud in clouds {
        if !seen.insert(cloud.key)
            || cloud.count == 0
            || cloud.count > 8_000_000
            || cloud.fixed_bytes > 64 * 1024 * 1024
            || !(1..=16).contains(&cloud.bytes_per_point)
            || !cloud.hz.is_finite()
            || cloud.hz < 0.
            || cloud.hz > 1000.
            || !cloud.importance.is_finite()
            || !(0.01..=1.).contains(&cloud.importance)
        {
            return Err("Invalid point network inventory");
        }
    }
    let cost = |quotas: &[usize]| {
        clouds.iter().zip(quotas).try_fold(0u64, |n, (c, q)| {
            n.checked_add(c.bytes_per_second(*q))
                .ok_or("Point cost overflow")
        })
    };
    let full = clouds.iter().map(|c| c.count).collect::<Vec<_>>();
    if cost(&full)? <= allowance {
        return Ok(full);
    }
    let minimum = clouds
        .iter()
        .map(|c| if c.hz == 0. { c.count } else { 1 })
        .collect::<Vec<_>>();
    if cost(&minimum)? > allowance {
        return Err("Bitrate cannot preserve every point source at its existing rate");
    }
    let make = |lambda: f64| {
        clouds
            .iter()
            .map(|c| {
                if c.hz == 0. {
                    c.count
                } else {
                    ((c.count as f64 * c.importance * lambda).floor() as usize).clamp(1, c.count)
                }
            })
            .collect::<Vec<_>>()
    };
    let mut low = 0.;
    let mut high = 100.;
    for _ in 0..64 {
        let mid = (low + high) * 0.5;
        if cost(&make(mid))? <= allowance {
            low = mid;
        } else {
            high = mid;
        }
    }
    let quotas = make(low);
    if cost(&quotas)? > allowance {
        return Err("Point admission rounding exceeded bitrate");
    }
    Ok(quotas)
}

/// Pacing clock uses only monotonic wall time. A single bounded frame may exceed
/// burst size; it accrues debt, so later frames cannot bypass its actual byte charge.
#[derive(Clone, Debug)]
pub struct Pacer {
    limit: Limit,
    burst: u64,
    credit: f64,
    last: f64,
}
impl Pacer {
    pub fn new(limit: Limit, now: f64) -> Result<Self, &'static str> {
        if !now.is_finite() || now < 0. {
            return Err("Invalid monotonic clock");
        }
        let burst = limit.0.min(256 * 1024);
        Ok(Self {
            limit,
            burst,
            credit: burst as f64,
            last: now,
        })
    }
    pub fn set_limit(&mut self, limit: Limit, now: f64) -> Result<(), &'static str> {
        self.refill(now)?;
        self.limit = limit;
        self.burst = limit.0.min(256 * 1024);
        self.credit = self.credit.min(self.burst as f64);
        Ok(())
    }
    fn refill(&mut self, now: f64) -> Result<(), &'static str> {
        if !now.is_finite() || now < self.last {
            return Err("Monotonic clock moved backwards");
        }
        self.credit =
            (self.credit + (now - self.last) * self.limit.0 as f64).min(self.burst as f64);
        self.last = now;
        Ok(())
    }
    /// Charge only the next <=16KiB transport fragment. Cancelled unsent fragments
    /// are never charged; control frames have a separately bounded reserved lane.
    pub fn delay(&mut self, bytes: usize, now: f64) -> Result<f64, &'static str> {
        if bytes > 16 * 1024 + 14 {
            return Err("Pacing fragment exceeds16KiB");
        }
        self.refill(now)?;
        Ok(((bytes as f64 - self.credit) / self.limit.0 as f64).max(0.))
    }
    pub fn sent(&mut self, bytes: usize, now: f64) -> Result<(), &'static str> {
        self.refill(now)?;
        self.credit -= bytes as f64;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn finite_and_actual_shared_costs() {
        assert!(Limit::mbps(f64::NAN).is_err());
        assert!(Limit::mbps(0.99).is_err());
        let f = forecast(&[
            Resource {
                id: 1,
                bytes: 100,
                hz: 10.,
            },
            Resource {
                id: 1,
                bytes: 100,
                hz: 5.,
            },
            Resource {
                id: 2,
                bytes: 1000,
                hz: 0.,
            },
        ])
        .unwrap();
        assert_eq!(
            f,
            Forecast {
                bytes_per_second: 1000,
                cold_bytes: 1100,
                unique_resources: 2
            }
        );
        assert!(
            forecast(&[
                Resource {
                    id: 1,
                    bytes: 1,
                    hz: 1.
                },
                Resource {
                    id: 1,
                    bytes: 2,
                    hz: 1.
                }
            ])
            .is_err()
        );
    }
    fn cloud(key: u64, importance: f64, hz: f64) -> Cloud {
        Cloud {
            key,
            count: 1000,
            fixed_bytes: 72,
            bytes_per_point: 12,
            hz,
            importance,
        }
    }
    #[test]
    fn weighted_presence_and_static_precedence() {
        let c = [cloud(1, 1., 10.), cloud(2, 0.1, 10.), cloud(3, 0.01, 0.)];
        let q = point_quotas(&c, 60_000).unwrap();
        assert_eq!(q[2], 1000);
        assert!(q[0] > q[1] * 8 && q[1] > 0);
        assert!(
            c.iter()
                .zip(&q)
                .map(|(c, q)| c.bytes_per_second(*q))
                .sum::<u64>()
                <= 60_000
        );
        assert!(point_quotas(&c, 1).is_err());
        assert_eq!(point_quotas(&c, u64::MAX).unwrap(), [1000, 1000, 1000]);
        let reversed = [c[1].clone(), c[0].clone(), c[2].clone()];
        let reversed = point_quotas(&reversed, 60_000).unwrap();
        assert_eq!([q[1], q[0], q[2]], reversed.as_slice());
    }
    #[test]
    fn pacer_real_fragments_no_source_time() {
        let mut p = Pacer::new(Limit::mbps(1.).unwrap(), 0.).unwrap();
        let mut sent = 0usize;
        let mut t = 0.;
        for _ in 0..1000 {
            let n = 16 * 1024;
            t += p.delay(n, t).unwrap();
            p.sent(n, t).unwrap();
            sent += n;
        }
        assert!(sent as f64 <= 125_000. * t + 125_001.);
        assert!(p.delay(16 * 1024, t - 1.).is_err());
        assert!(p.delay(16 * 1024 + 15, t).is_err());
        p.set_limit(Limit::mbps(2.).unwrap(), t).unwrap();
        assert!(p.delay(1024, t).unwrap() <= 0.01);
    }
}
