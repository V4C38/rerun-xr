//! Aligned DPTH: raw u16 depth, zero invalid, meter in depth units per world unit.
use anyhow::{Result, ensure};
pub const MAX_DEPTH_PIXELS: usize = 76_800;
/// Bounded minor-1 scalar resources used by opt-in offline RGB-D profiles.
/// Legacy format-1 resources and live session defaults retain MAX_DEPTH_PIXELS.
pub const MAX_SCALAR_DEPTH_PIXELS: usize = 230_400;
#[derive(Clone, Debug, PartialEq)]
pub struct DepthTile {
    pub width: u16,
    pub height: u16,
    pub meter: f32,
    pub values: Vec<u16>,
}
impl DepthTile {
    pub fn encode(&self) -> Result<Vec<u8>> {
        let count = self.width as usize * self.height as usize;
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 4096
                && self.height <= 4096
                && count <= MAX_DEPTH_PIXELS
                && self.values.len() == count,
            "Invalid DPTH dimensions"
        );
        ensure!(
            self.meter.is_finite() && self.meter > 0. && (65535. / self.meter).is_finite(),
            "Invalid DPTH meter"
        );
        let mut bytes = Vec::with_capacity((12 + count * 2).next_multiple_of(4));
        bytes.extend(self.width.to_le_bytes());
        bytes.extend(self.height.to_le_bytes());
        bytes.extend([1, 0, 0, 0]);
        bytes.extend(self.meter.to_le_bytes());
        for v in &self.values {
            bytes.extend(v.to_le_bytes());
        }
        bytes.resize(bytes.len().next_multiple_of(4), 0);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() >= 12, "Truncated DPTH");
        let width = u16::from_le_bytes(bytes[..2].try_into()?);
        let height = u16::from_le_bytes(bytes[2..4].try_into()?);
        let count = width as usize * height as usize;
        ensure!(
            width > 0
                && height > 0
                && width <= 4096
                && height <= 4096
                && count <= MAX_DEPTH_PIXELS
                && bytes[4..8] == [1, 0, 0, 0]
                && bytes.len() == (12 + count * 2).next_multiple_of(4),
            "Invalid DPTH layout"
        );
        ensure!(
            bytes[12 + count * 2..].iter().all(|v| *v == 0),
            "Nonzero DPTH padding"
        );
        let meter = f32::from_le_bytes(bytes[8..12].try_into()?);
        ensure!(
            meter.is_finite() && meter > 0. && (65535. / meter).is_finite(),
            "Invalid DPTH meter"
        );
        Ok(Self {
            width,
            height,
            meter,
            values: bytes[12..12 + count * 2]
                .chunks_exact(2)
                .map(|b| u16::from_le_bytes(b.try_into().unwrap()))
                .collect(),
        })
    }
}
/// Original numeric channel representation; codes are part of this minor-1 ABI.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum ScalarDatatype {
    U8 = 6,
    I8 = 7,
    U16 = 8,
    I16 = 9,
    U32 = 10,
    I32 = 11,
    U64 = 12,
    I64 = 13,
    F16 = 33,
    F32 = 34,
    F64 = 35,
}
impl ScalarDatatype {
    pub fn from_code(code: u8) -> Result<Self> {
        Ok(match code {
            6 => Self::U8,
            7 => Self::I8,
            8 => Self::U16,
            9 => Self::I16,
            10 => Self::U32,
            11 => Self::I32,
            12 => Self::U64,
            13 => Self::I64,
            33 => Self::F16,
            34 => Self::F32,
            35 => Self::F64,
            _ => anyhow::bail!("Unknown scalar depth datatype"),
        })
    }
    pub fn byte_width(self) -> usize {
        match self {
            Self::U8 | Self::I8 => 1,
            Self::U16 | Self::I16 | Self::F16 => 2,
            Self::U32 | Self::I32 | Self::F32 => 4,
            Self::U64 | Self::I64 | Self::F64 => 8,
        }
    }
}
/// Minor-1 DPTH format 2. Original scalar bytes are preserved, including nonfinite floats.
/// Optional source indices reference original image pixels, bounded against scene metadata.
#[derive(Clone, Debug, PartialEq)]
pub struct ScalarDepthTile {
    pub width: u16,
    pub height: u16,
    pub datatype: ScalarDatatype,
    pub meter: f64,
    pub values: Vec<u8>,
    pub source_indices: Option<Vec<u32>>,
}
impl ScalarDepthTile {
    /// Original scalar interpreted numerically for bounded CPU metadata queries. Wire bytes,
    /// including exact U64/I64 and NaN payloads, remain unchanged.
    pub fn scalar(&self, index: usize) -> Result<f64> {
        ensure!(index < self.pixels(), "Scalar depth index outside tile");
        let width = self.datatype.byte_width();
        ensure!(
            self.values.len() == self.pixels() * width,
            "Scalar depth storage length mismatch"
        );
        let bytes = &self.values[index * width..(index + 1) * width];
        Ok(match self.datatype {
            ScalarDatatype::U8 => f64::from(bytes[0]),
            ScalarDatatype::I8 => f64::from(bytes[0] as i8),
            ScalarDatatype::U16 => f64::from(u16::from_le_bytes(bytes.try_into()?)),
            ScalarDatatype::I16 => f64::from(i16::from_le_bytes(bytes.try_into()?)),
            ScalarDatatype::U32 => f64::from(u32::from_le_bytes(bytes.try_into()?)),
            ScalarDatatype::I32 => f64::from(i32::from_le_bytes(bytes.try_into()?)),
            ScalarDatatype::U64 => u64::from_le_bytes(bytes.try_into()?) as f64,
            ScalarDatatype::I64 => i64::from_le_bytes(bytes.try_into()?) as f64,
            ScalarDatatype::F16 => {
                half::f16::from_bits(u16::from_le_bytes(bytes.try_into()?)).to_f64()
            }
            ScalarDatatype::F32 => f64::from(f32::from_le_bytes(bytes.try_into()?)),
            ScalarDatatype::F64 => f64::from_le_bytes(bytes.try_into()?),
        })
    }
    pub fn pixels(&self) -> usize {
        self.width as usize * self.height as usize
    }
    pub fn encode(&self) -> Result<Vec<u8>> {
        let count = self.width as usize * self.height as usize;
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 4096
                && self.height <= 4096
                && count <= MAX_SCALAR_DEPTH_PIXELS,
            "Invalid scalar DPTH dimensions"
        );
        ensure!(
            self.meter.is_finite() && self.meter > 0.,
            "Invalid scalar DPTH meter"
        );
        ensure!(
            self.values.len() == count * self.datatype.byte_width(),
            "Invalid scalar DPTH sample count"
        );
        ensure!(
            self.source_indices
                .as_ref()
                .is_none_or(|indices| indices.len() == count),
            "Invalid scalar DPTH source index count"
        );
        let mut bytes = Vec::with_capacity(
            (16 + self.values.len()).next_multiple_of(4)
                + self
                    .source_indices
                    .as_ref()
                    .map_or(0, |indices| indices.len() * 4),
        );
        bytes.extend(self.width.to_le_bytes());
        bytes.extend(self.height.to_le_bytes());
        bytes.push(2);
        bytes.push(self.datatype as u8);
        bytes.extend(u16::from(self.source_indices.is_some()).to_le_bytes());
        bytes.extend(self.meter.to_le_bytes());
        bytes.extend(&self.values);
        bytes.resize(bytes.len().next_multiple_of(4), 0);
        if let Some(indices) = &self.source_indices {
            for value in indices {
                bytes.extend(value.to_le_bytes());
            }
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(minor == 1, "Scalar DPTH requires minor 1");
        ensure!(bytes.len() >= 16, "Truncated scalar DPTH");
        let width = u16::from_le_bytes(bytes[0..2].try_into()?);
        let height = u16::from_le_bytes(bytes[2..4].try_into()?);
        let count = width as usize * height as usize;
        ensure!(
            width > 0 && height > 0 && width <= 4096 && height <= 4096 && count <= MAX_SCALAR_DEPTH_PIXELS,
            "Invalid scalar DPTH dimensions"
        );
        ensure!(bytes[4] == 2, "Invalid scalar DPTH format");
        let datatype = ScalarDatatype::from_code(bytes[5])?;
        let flags = u16::from_le_bytes(bytes[6..8].try_into()?);
        ensure!(flags & !1 == 0, "Unknown scalar DPTH flags");
        let meter = f64::from_le_bytes(bytes[8..16].try_into()?);
        ensure!(meter.is_finite() && meter > 0., "Invalid scalar DPTH meter");
        let values_end = 16 + count * datatype.byte_width();
        let indices_at = values_end.next_multiple_of(4);
        ensure!(
            bytes.len() == indices_at + if flags & 1 != 0 { count * 4 } else { 0 },
            "Invalid scalar DPTH length"
        );
        ensure!(
            bytes[values_end..indices_at].iter().all(|v| *v == 0),
            "Nonzero scalar DPTH padding"
        );
        Ok(Self {
            width,
            height,
            datatype,
            meter,
            values: bytes[16..values_end].to_vec(),
            source_indices: if flags & 1 != 0 {
                Some(
                    bytes[indices_at..]
                        .chunks_exact(4)
                        .map(|v| u32::from_le_bytes(v.try_into().unwrap()))
                        .collect(),
                )
            } else {
                None
            },
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_golden_depth_and_malformed_layouts() -> Result<()> {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/depth.json"))?;
        let hex = fixture["frame_hex"].as_str().unwrap();
        let frame: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        assert_eq!(crate::Header::decode(&frame)?.fourcc, *b"DPTH");
        let tile = DepthTile::decode(&frame[24..])?;
        assert_eq!((tile.width, tile.height, tile.meter), (3, 1, 1000.));
        assert_eq!(tile.values, [0, 1000, 2500]);
        assert_eq!(tile.encode()?, frame[24..]);
        for count in 0..frame.len() - 24 {
            assert!(DepthTile::decode(&frame[24..24 + count]).is_err());
        }
        let mut bad = frame[24..].to_vec();
        *bad.last_mut().unwrap() = 1;
        assert!(DepthTile::decode(&bad).is_err());
        bad = frame[24..].to_vec();
        bad[8..12].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(DepthTile::decode(&bad).is_err());
        bad = frame[24..].to_vec();
        bad[4] = 2;
        assert!(DepthTile::decode(&bad).is_err());
        Ok(())
    }
}

#[cfg(test)]
mod scalar_tests {
    use super::*;
    fn bytes(value: &serde_json::Value) -> Vec<u8> {
        let s = value["frame_hex"].as_str().unwrap();
        (0..s.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&s[i..i + 2], 16).unwrap())
            .collect()
    }
    #[test]
    fn full_offline_scalar_grid_is_bounded_without_expanding_legacy_resources() -> Result<()> {
        assert_eq!(MAX_DEPTH_PIXELS, 76_800);
        let mut tile = ScalarDepthTile {
            width: 640,
            height: 360,
            datatype: ScalarDatatype::U16,
            meter: 1000.,
            values: vec![0; MAX_SCALAR_DEPTH_PIXELS * 2],
            source_indices: None,
        };
        let encoded = tile.encode()?;
        assert_eq!(ScalarDepthTile::decode(&encoded, 1)?, tile);
        assert!(ScalarDepthTile::decode(&encoded, 0).is_err());
        tile.width = 641;
        tile.values.resize(641 * 360 * 2, 0);
        assert!(tile.encode().is_err());
        let mut oversized = encoded;
        oversized[0..2].copy_from_slice(&641_u16.to_le_bytes());
        assert!(ScalarDepthTile::decode(&oversized, 1).is_err());
        let mut legacy = DepthTile {
            width: 320,
            height: 240,
            meter: 1000.,
            values: vec![0; MAX_DEPTH_PIXELS],
        };
        assert!(legacy.encode().is_ok());
        legacy.width = 321;
        legacy.values.resize(321 * 240, 0);
        assert!(legacy.encode().is_err());
        Ok(())
    }
    #[test]
    fn independent_original_scalar_goldens_and_malformed_inputs() -> Result<()> {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/typed-depth/typed-depth.json"
        ))?;
        for valid in fixture["valid"].as_array().unwrap() {
            let frame = bytes(valid);
            let header = crate::Header::decode(&frame)?;
            let tile = ScalarDepthTile::decode(&frame[24..], header.minor)?;
            assert_eq!(tile.encode()?, frame[24..], "{}", valid["name"]);
            assert_eq!(
                tile.datatype as u8,
                valid["datatype_code"].as_u64().unwrap() as u8
            );
            assert_eq!(tile.width, valid["width"].as_u64().unwrap() as u16);
            assert!(DepthTile::decode(&frame[24..]).is_err());
            assert!(ScalarDepthTile::decode(&frame[24..], 0).is_err());
        }
        for invalid in fixture["invalid_wire"].as_array().unwrap() {
            let frame = bytes(invalid);
            let header = crate::Header::decode(&frame)?;
            assert!(
                ScalarDepthTile::decode(&frame[24..], header.minor).is_err(),
                "{}",
                invalid["name"]
            );
        }
        for value in fixture["invalid_projection"].as_array().unwrap() {
            let frame = bytes(value);
            assert!(ScalarDepthTile::decode(&frame[24..], 1).is_ok());
        }
        let legacy = bytes(&fixture["legacy"]);
        assert_eq!(DepthTile::decode(&legacy[24..])?.encode()?, legacy[24..]);
        Ok(())
    }
}
