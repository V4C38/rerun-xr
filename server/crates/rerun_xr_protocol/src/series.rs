//! SERS preserves i64 timestamps and per-bucket envelopes with optional bands.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};
use std::collections::HashSet;
#[derive(Clone, Debug, PartialEq)]
pub struct Series {
    pub series_idx: u32,
    pub times: Vec<i64>,
    /// Optional minor-1 aggregate trace; envelope remains source min/max.
    pub values: Option<Vec<f32>>,
    pub min: Vec<f32>,
    pub max: Vec<f32>,
    pub band: Option<(Vec<f32>, Vec<f32>)>,
    /// Optional break-before flags; gaps must never become connecting trace segments.
    pub breaks: Option<Vec<bool>>,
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
        ensure!(
            self.values
                .as_ref()
                .is_none_or(|v| v.len() == self.times.len() && v.iter().all(|n| n.is_finite())),
            "Invalid SERS trace"
        );
        if let Some((lo, hi)) = &self.band {
            ensure!(
                lo.len() == self.times.len() && hi.len() == self.times.len() && bounds(lo, hi),
                "Invalid SERS band"
            );
        }
        ensure!(
            self.breaks
                .as_ref()
                .is_none_or(|b| b.len() == self.times.len()),
            "SERS break count differs"
        );
        Ok(())
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct SeriesTile {
    pub view_id: u32,
    pub series: Vec<Series>,
}
impl SeriesTile {
    /// Minor-0 encoding rejects the optional minor-1 break vector.
    pub fn encode_legacy(&self) -> Result<Vec<u8>> {
        ensure!(
            self.series
                .iter()
                .all(|s| s.breaks.is_none() && s.values.is_none()),
            "SERS gaps require protocol minor 1"
        );
        self.encode()
    }
    pub fn encode(&self) -> Result<Vec<u8>> {
        let mut size = 8_u64;
        let mut ids = HashSet::new();
        for s in &self.series {
            s.validate()?;
            ensure!(ids.insert(s.series_idx), "Duplicate SERS series id");
            size += 12
                + s.times.len() as u64
                    * (if s.band.is_some() { 24 } else { 16 }
                        + u64::from(s.breaks.is_some())
                        + 4 * u64::from(s.values.is_some()));
            ensure!(size <= MAX_PAYLOAD as u64, "SERS exceeds payload limit");
        }
        let mut bytes = Vec::with_capacity(size as usize);
        bytes.extend(self.view_id.to_le_bytes());
        bytes.extend((self.series.len() as u32).to_le_bytes());
        for s in &self.series {
            bytes.extend(s.series_idx.to_le_bytes());
            bytes.extend((s.times.len() as u32).to_le_bytes());
            bytes.extend(
                (u32::from(s.band.is_some())
                    | (u32::from(s.breaks.is_some()) << 1)
                    | (u32::from(s.values.is_some()) << 2))
                    .to_le_bytes(),
            );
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
            if let Some(values) = &s.values {
                for value in values {
                    bytes.extend(value.to_le_bytes());
                }
            }
            if let Some(breaks) = &s.breaks {
                bytes.extend(breaks.iter().map(|b| u8::from(*b)));
            }
        }
        Ok(bytes)
    }
    pub fn decode_legacy(bytes: &[u8]) -> Result<Self> {
        let tile = Self::decode(bytes)?;
        ensure!(
            tile.series
                .iter()
                .all(|s| s.breaks.is_none() && s.values.is_none()),
            "SERS gaps require protocol minor 1"
        );
        Ok(tile)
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
                flags <= 7 && ids.insert(id),
                "Invalid SERS flags or duplicate id"
            );
            offset += 12;
            let size = n as u64
                * (if flags & 1 != 0 { 24 } else { 16 }
                    + u64::from(flags & 2 != 0)
                    + 4 * u64::from(flags & 4 != 0));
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
            let band = if flags & 1 != 0 {
                Some((floats(), floats()))
            } else {
                None
            };
            let values = if flags & 4 != 0 { Some(floats()) } else { None };
            let breaks = if flags & 2 != 0 {
                ensure!(
                    bytes[offset..offset + n].iter().all(|b| *b <= 1),
                    "Invalid SERS break flag"
                );
                let values = bytes[offset..offset + n].iter().map(|b| *b != 0).collect();
                offset += n;
                Some(values)
            } else {
                None
            };
            let s = Series {
                series_idx: id,
                values,
                times,
                min,
                max,
                band,
                breaks,
            };
            s.validate()?;
            tile.series.push(s);
        }
        ensure!(offset == bytes.len(), "Trailing SERS bytes");
        Ok(tile)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_rich_series_optional_sections_and_legacy_layouts() -> Result<()> {
        let golden: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/panels/golden.json"
        ))?;
        for value in golden["valid"].as_array().unwrap() {
            let encoded = value["hex"].as_str().unwrap();
            let bytes = (0..encoded.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&encoded[i..i + 2], 16).unwrap())
                .collect::<Vec<_>>();
            let flags = value["flags"].as_u64().unwrap();
            let tile = SeriesTile::decode(&bytes)?;
            assert_eq!(tile.encode()?, bytes);
            assert_eq!(
                tile.series[0].times,
                vec![1_800_000_000_000_000_001, 1_800_000_000_000_000_002]
            );
            assert_eq!(tile.series[0].values.is_some(), flags & 4 != 0);
            if flags & 4 != 0 {
                assert_eq!(tile.series[0].values, Some(vec![4., 8.]));
            }
            assert_eq!(SeriesTile::decode_legacy(&bytes).is_ok(), flags & 6 == 0);
            for end in 0..bytes.len() {
                assert!(SeriesTile::decode(&bytes[..end]).is_err());
            }
            let mut invalid = bytes.clone();
            invalid[16..20].copy_from_slice(&8_u32.to_le_bytes());
            assert!(SeriesTile::decode(&invalid).is_err());
            if flags & 4 != 0 {
                let offset = 20 + 2 * 16 + if flags & 1 != 0 { 16 } else { 0 };
                invalid = bytes.clone();
                invalid[offset..offset + 4].copy_from_slice(&f32::NAN.to_le_bytes());
                assert!(SeriesTile::decode(&invalid).is_err());
            }
        }
        Ok(())
    }
    #[test]
    fn independent_gap_golden_and_legacy() -> Result<()> {
        // view=9, one series id7, two buckets, flag2, times 10/20, lo1/2 hi3/4, breaks1/0.
        let golden = [
            9, 0, 0, 0, 1, 0, 0, 0, 7, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 10, 0, 0, 0, 0, 0, 0, 0,
            20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 63, 0, 0, 0, 64, 0, 0, 64, 64, 0, 0, 128, 64, 1, 0,
        ];
        let tile = SeriesTile::decode(&golden)?;
        assert_eq!(tile.series[0].breaks, Some(vec![true, false]));
        assert_eq!(tile.encode()?, golden);
        assert!(tile.encode_legacy().is_err());
        for n in 0..golden.len() {
            assert!(SeriesTile::decode(&golden[..n]).is_err());
        }
        let mut invalid = golden;
        invalid[52] = 2;
        assert!(SeriesTile::decode(&invalid).is_err());
        let mut legacy = tile;
        legacy.series[0].breaks = None;
        assert!(legacy.encode_legacy().is_ok());
        Ok(())
    }
}
