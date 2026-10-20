//! SERS preserves i64 timestamps and per-bucket envelopes with optional bands.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};
use std::collections::HashSet;
#[derive(Clone, Debug, PartialEq)]
pub struct Series {
    pub series_idx: u32,
    pub times: Vec<i64>,
    pub min: Vec<f32>,
    pub max: Vec<f32>,
    pub band: Option<(Vec<f32>, Vec<f32>)>,
}
impl Series {
    fn validate(&self) -> Result<()> {
        ensure!(
            self.times.len() == self.min.len() && self.times.len() == self.max.len(),
            "SERS counts differ"
        );
        ensure!(
            self.times.windows(2).all(|t| t[0] <= t[1]),
            "Unordered SERS times"
        );
        let bounds = |lo: &[f32], hi: &[f32]| {
            lo.iter()
                .zip(hi)
                .all(|(a, b)| a.is_finite() && b.is_finite() && a <= b)
        };
        ensure!(bounds(&self.min, &self.max), "Invalid SERS envelope");
        if let Some((lo, hi)) = &self.band {
            ensure!(
                lo.len() == self.times.len() && hi.len() == self.times.len() && bounds(lo, hi),
                "Invalid SERS band"
            );
        }
        Ok(())
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct SeriesTile {
    pub view_id: u32,
    pub series: Vec<Series>,
}
impl SeriesTile {
    pub fn encode(&self) -> Result<Vec<u8>> {
        let mut size = 8_u64;
        let mut ids = HashSet::new();
        for s in &self.series {
            s.validate()?;
            ensure!(ids.insert(s.series_idx), "Duplicate SERS series id");
            size += 12 + s.times.len() as u64 * if s.band.is_some() { 24 } else { 16 };
            ensure!(size <= MAX_PAYLOAD as u64, "SERS exceeds payload limit");
        }
        let mut bytes = Vec::with_capacity(size as usize);
        bytes.extend(self.view_id.to_le_bytes());
        bytes.extend((self.series.len() as u32).to_le_bytes());
        for s in &self.series {
            bytes.extend(s.series_idx.to_le_bytes());
            bytes.extend((s.times.len() as u32).to_le_bytes());
            bytes.extend(u32::from(s.band.is_some()).to_le_bytes());
            for t in &s.times {
                bytes.extend(t.to_le_bytes());
            }
            for v in s.min.iter().chain(&s.max) {
                bytes.extend(v.to_le_bytes());
            }
            if let Some((lo, hi)) = &s.band {
                for v in lo.iter().chain(hi) {
                    bytes.extend(v.to_le_bytes());
                }
            }
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!((8..=MAX_PAYLOAD).contains(&bytes.len()), "Truncated SERS");
        let uint = |i| u32::from_le_bytes(bytes[i..i + 4].try_into().unwrap());
        let count = uint(4) as usize;
        ensure!(count <= (bytes.len() - 8) / 12, "Invalid SERS series count");
        let mut tile = Self {
            view_id: uint(0),
            series: Vec::with_capacity(count),
        };
        let mut offset = 8;
        let mut ids = HashSet::new();
        for _ in 0..count {
            ensure!(offset + 12 <= bytes.len(), "Truncated SERS series header");
            let id = uint(offset);
            let n = uint(offset + 4) as usize;
            let flags = uint(offset + 8);
            ensure!(
                flags <= 1 && ids.insert(id),
                "Invalid SERS flags or duplicate id"
            );
            offset += 12;
            let size = n as u64 * if flags == 1 { 24 } else { 16 };
            ensure!(
                size <= (bytes.len() - offset) as u64,
                "Truncated SERS samples"
            );
            let times = bytes[offset..offset + n * 8]
                .chunks_exact(8)
                .map(|b| i64::from_le_bytes(b.try_into().unwrap()))
                .collect();
            offset += n * 8;
            let mut floats = || {
                let v = bytes[offset..offset + n * 4]
                    .chunks_exact(4)
                    .map(|b| f32::from_le_bytes(b.try_into().unwrap()))
                    .collect::<Vec<_>>();
                offset += n * 4;
                v
            };
            let min = floats();
            let max = floats();
            let band = if flags == 1 {
                Some((floats(), floats()))
            } else {
                None
            };
            let s = Series {
                series_idx: id,
                times,
                min,
                max,
                band,
            };
            s.validate()?;
            tile.series.push(s);
        }
        ensure!(offset == bytes.len(), "Trailing SERS bytes");
        Ok(tile)
    }
}
