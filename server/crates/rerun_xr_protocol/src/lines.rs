//! Aligned LINE layout with per-strip colours and a uniform world/pixel radius.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};

#[derive(Clone, Debug, PartialEq)]
pub struct LineTile {
    pub strips: Vec<Vec<[f32; 3]>>,
    pub colours: Vec<[u8; 4]>,
    pub radius: f32,
    pub screen_space: bool,
    /// Minor-1 signed world/UI radii, clamped to strip or exact point count.
    pub radii: Option<LineRadii>,
}
#[derive(Clone, Debug, PartialEq)]
pub enum LineRadii {
    Strips(Vec<f32>),
    Points(Vec<f32>),
}
impl LineTile {
    pub fn legacy_compatible(&self) -> bool {
        self.radii.is_none()
    }
    pub fn encode_minor1(&self) -> Result<Vec<u8>> {
        self.encode_version(1)
    }

    pub fn encode(&self) -> Result<Vec<u8>> {
        self.encode_version(0)
    }
    fn encode_version(&self, minor: u16) -> Result<Vec<u8>> {
        ensure!(
            !self.strips.is_empty() && self.strips.len() == self.colours.len(),
            "Line strip colour cardinality mismatch"
        );
        ensure!(
            self.radius.is_finite() && self.radius > 0.0,
            "Invalid line radius"
        );
        ensure!(
            self.strips
                .iter()
                .all(|s| s.len() >= 2 && s.iter().flatten().all(|p| p.is_finite())),
            "Line strips need at least two finite positions"
        );
        ensure!(
            self.radii.is_none() || (!self.screen_space && self.radius == 1.),
            "Variable LINE radii require canonical unused uniform radius"
        );
        let points: usize = self.strips.iter().map(Vec::len).sum();
        let (flags, extra) = match &self.radii {
            None => (if self.screen_space { 4 } else { 0 }, &[][..]),
            Some(LineRadii::Strips(values)) => {
                ensure!(
                    minor >= 1 && values.len() == self.strips.len(),
                    "Per-strip LINE radii require minor1 and exact strip cardinality"
                );
                (8, values.as_slice())
            }
            Some(LineRadii::Points(values)) => {
                ensure!(
                    minor >= 1 && values.len() == points,
                    "Per-point LINE radii require minor1 and exact point cardinality"
                );
                (16, values.as_slice())
            }
        };
        ensure!(
            extra.iter().all(|v| v.is_finite()),
            "Non-finite LINE radius"
        );
        let bytes = 20 + self.strips.len() * 8 + points * 12 + extra.len() * 4;
        ensure!(bytes <= MAX_PAYLOAD, "Line tile exceeds payload limit");
        let mut out = Vec::with_capacity(bytes);
        out.extend((self.strips.len() as u32).to_le_bytes());
        out.extend((points as u32).to_le_bytes());
        out.extend((flags as u32).to_le_bytes());
        out.extend(self.radius.to_le_bytes());
        let mut offset = 0_u32;
        out.extend(offset.to_le_bytes());
        for strip in &self.strips {
            offset += strip.len() as u32;
            out.extend(offset.to_le_bytes());
        }
        for p in self.strips.iter().flatten().flatten() {
            out.extend(p.to_le_bytes());
        }
        for colour in &self.colours {
            out.extend(colour);
        }
        for value in extra {
            out.extend(value.to_le_bytes());
        }
        Ok(out)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        Self::decode_version(bytes, 0)
    }
    pub fn decode_version(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(
            bytes.len() >= 20 && bytes.len() <= MAX_PAYLOAD,
            "Truncated LINE payload"
        );
        let uint = |offset| u32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap());
        let strips = uint(0) as usize;
        let points = uint(4) as usize;
        let flags = uint(8);
        let radius = f32::from_le_bytes(bytes[12..16].try_into()?);
        ensure!(
            strips > 0
                && points >= strips * 2
                && (matches!(flags, 0 | 4) || (minor >= 1 && matches!(flags, 8 | 16)))
                && radius.is_finite()
                && radius > 0.0
                && (!matches!(flags, 8 | 16) || radius == 1.),
            "Invalid LINE header"
        );
        let positions = 20 + strips * 4;
        let colours = positions + points * 12;
        ensure!(
            bytes.len()
                == colours
                    + strips * 4
                    + match flags {
                        8 => strips * 4,
                        16 => points * 4,
                        _ => 0,
                    }
                && uint(16) == 0
                && uint(16 + strips * 4) as usize == points,
            "Invalid LINE length or strip endpoints"
        );
        let mut result = Self {
            strips: Vec::with_capacity(strips),
            colours: Vec::with_capacity(strips),
            radius,
            screen_space: flags == 4,
            radii: None,
        };
        for index in 0..strips {
            let start = uint(16 + index * 4) as usize;
            let end = uint(20 + index * 4) as usize;
            ensure!(
                end >= start + 2 && end <= points,
                "Invalid LINE strip range"
            );
            let mut strip = Vec::with_capacity(end - start);
            for p in start..end {
                let position = std::array::from_fn(|a| {
                    f32::from_le_bytes(
                        bytes[positions + p * 12 + a * 4..positions + p * 12 + a * 4 + 4]
                            .try_into()
                            .unwrap(),
                    )
                });
                ensure!(
                    position.iter().all(|v| v.is_finite()),
                    "Non-finite LINE position"
                );
                strip.push(position);
            }
            result.strips.push(strip);
            result
                .colours
                .push(bytes[colours + index * 4..colours + index * 4 + 4].try_into()?);
        }
        if matches!(flags, 8 | 16) {
            let start = colours + strips * 4;
            let values = bytes[start..]
                .chunks_exact(4)
                .map(|v| f32::from_le_bytes(v.try_into().unwrap()))
                .collect::<Vec<_>>();
            ensure!(
                values.iter().all(|v| v.is_finite()),
                "Non-finite LINE radius"
            );
            result.radii = Some(if flags == 8 {
                LineRadii::Strips(values)
            } else {
                LineRadii::Points(values)
            });
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn minor1_independent_signed_radii_goldens_and_malformed() -> Result<()> {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/line-radii.json"))?;
        for case in fixture["cases"].as_array().unwrap() {
            let hex = case["frame_hex"].as_str().unwrap();
            let frame = (0..hex.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
                .collect::<Vec<_>>();
            let header = crate::Header::decode(&frame)?;
            assert_eq!(header.minor, 1);
            let payload = &frame[24..];
            let tile = LineTile::decode_version(payload, 1)?;
            assert_eq!(tile.encode_minor1()?, payload);
            assert!(tile.encode().is_err());
            assert!(LineTile::decode(payload).is_err());
            for length in 0..payload.len() {
                assert!(LineTile::decode_version(&payload[..length], 1).is_err());
            }
            for flags in [1u32, 2, 12, 20, 24, 32, u32::MAX] {
                let mut bad = payload.to_vec();
                bad[8..12].copy_from_slice(&flags.to_le_bytes());
                assert!(LineTile::decode_version(&bad, 1).is_err());
            }
            for invalid in [f32::NAN, f32::INFINITY, f32::NEG_INFINITY] {
                let mut bad = payload.to_vec();
                let at = bad.len() - 4;
                bad[at..].copy_from_slice(&invalid.to_le_bytes());
                assert!(LineTile::decode_version(&bad, 1).is_err());
            }
            let mut bad = payload.to_vec();
            bad.extend(0f32.to_le_bytes());
            assert!(LineTile::decode_version(&bad, 1).is_err());
            let mut bad = payload.to_vec();
            bad[..4].copy_from_slice(&u32::MAX.to_le_bytes());
            assert!(LineTile::decode_version(&bad, 1).is_err());
        }
        Ok(())
    }
    #[test]
    fn shared_golden_is_independent_of_rust_encoder() -> Result<()> {
        let golden: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/lines.json"))?;
        let hex = golden["frame_hex"].as_str().unwrap();
        let bytes: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        let header = crate::Header::decode(&bytes)?;
        assert_eq!(header.fourcc, *b"LINE");
        let tile = LineTile::decode(&bytes[24..])?;
        assert_eq!(tile.strips.len(), 2);
        assert_eq!(tile.strips[0][1], [1., 2., 3.]);
        assert_eq!(tile.colours[1], [0, 255, 0, 255]);
        assert!(tile.screen_space);
        assert_eq!(tile.encode()?, bytes[24..]);
        Ok(())
    }
    #[test]
    fn line_roundtrip_and_malformed_offsets() -> Result<()> {
        let tile = LineTile {
            radii: None,
            strips: vec![
                vec![[0., 0., 0.], [1., 2., 3.], [2., 2., 3.]],
                vec![[0., 0., 1.], [1., 1., 1.]],
            ],
            colours: vec![[255, 0, 0, 255], [0, 255, 0, 255]],
            radius: 2.,
            screen_space: true,
        };
        let bytes = tile.encode()?;
        assert_eq!(LineTile::decode(&bytes)?, tile);
        for length in 0..bytes.len() {
            assert!(LineTile::decode(&bytes[..length]).is_err());
        }
        let mut bad = bytes;
        bad[20..24].copy_from_slice(&u32::MAX.to_le_bytes());
        assert!(LineTile::decode(&bad).is_err());
        Ok(())
    }
}
