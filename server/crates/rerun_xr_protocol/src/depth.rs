//! Aligned DPTH: raw u16 depth, zero invalid, meter in depth units per world unit.
use anyhow::{Result, ensure};
pub const MAX_DEPTH_PIXELS: usize = 76_800;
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
