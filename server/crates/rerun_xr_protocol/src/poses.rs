//! Negotiated minor-1 affine POSE extension; minor-0 TRS layout stays unchanged.
//!
//! Legacy: `u32 count` then `count * 40` TRS bytes. Affine: `u32 (count|0x80000000)`,
//! `u32 flags=1`, then `count * 48` bytes (column-major f32 3x4 affine). All record
//! fields are 4-byte aligned. Source shear/reflection/zero-scale are retained;
//! finite values outside f32 rendering precision are rejected rather than clamped.
use crate::{MAX_PAYLOAD, instances::Poses};
use anyhow::{Result, ensure};
pub const AFFINE_MARKER: u32 = 0x8000_0000;
pub const AFFINE_FLAG: u32 = 1;
pub const MAX_POSES: usize = 32768;
pub const DEFAULT_POSES: usize = 256;
#[derive(Clone, Debug, PartialEq)]
pub enum PosePayload {
    Trs(Poses),
    Affine(Vec<[f32; 12]>),
}
impl PosePayload {
    pub fn from_affines(values: &[[f64; 12]]) -> Result<Self> {
        ensure!(values.len() <= MAX_POSES, "Pose admission bound exceeded");
        let mut result = Vec::with_capacity(values.len());
        for value in values {
            ensure!(
                value
                    .iter()
                    .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
                "Affine pose exceeds render precision"
            );
            result.push(value.map(|v| v as f32));
        }
        Ok(Self::Affine(result))
    }
    pub fn encode(&self, minor: u16) -> Result<Vec<u8>> {
        ensure!(minor <= 1, "Unsupported pose minor");
        match self {
            Self::Trs(poses) => {
                ensure!(poses.0.len() <= MAX_POSES, "Pose admission bound exceeded");
                poses.encode()
            }
            Self::Affine(values) => {
                ensure!(minor == 1, "Affine poses require minor 1");
                ensure!(values.len() <= MAX_POSES, "Pose admission bound exceeded");
                let mut bytes = Vec::with_capacity(8 + values.len() * 48);
                bytes.extend(((values.len() as u32) | AFFINE_MARKER).to_le_bytes());
                bytes.extend(AFFINE_FLAG.to_le_bytes());
                for value in values {
                    for v in value {
                        ensure!(v.is_finite(), "Nonfinite affine pose");
                        bytes.extend(v.to_le_bytes());
                    }
                }
                Ok(bytes)
            }
        }
    }
    pub fn decode(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(
            minor <= 1 && (4..=MAX_PAYLOAD).contains(&bytes.len()),
            "Invalid POSE framing"
        );
        let tagged = u32::from_le_bytes(bytes[..4].try_into()?);
        let count = (tagged & !AFFINE_MARKER) as usize;
        ensure!(count <= MAX_POSES, "Pose admission bound exceeded");
        if tagged & AFFINE_MARKER == 0 {
            return Ok(Self::Trs(Poses::decode(bytes)?));
        }
        ensure!(
            minor == 1 && bytes.len() >= 8,
            "Affine poses require minor 1"
        );
        ensure!(
            u32::from_le_bytes(bytes[4..8].try_into()?) == AFFINE_FLAG,
            "Unsupported affine pose flags"
        );
        ensure!(bytes.len() == 8 + count * 48, "Invalid affine POSE count");
        let mut values = Vec::with_capacity(count);
        for record in bytes[8..].chunks_exact(48) {
            let value = std::array::from_fn(|i| {
                f32::from_le_bytes(record[i * 4..i * 4 + 4].try_into().unwrap())
            });
            ensure!(value.iter().all(|v| v.is_finite()), "Nonfinite affine pose");
            values.push(value);
        }
        Ok(Self::Affine(values))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_affine_golden_and_malformed() -> Result<()> {
        let value = [1., 0., 0., 0.5, 1., 0., 0., 0., 0., -3., 4., 5.];
        let payload = PosePayload::from_affines(&[value])?;
        let bytes = payload.encode(1)?;
        let json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/poses/golden.json"))?;
        let expected = json["affine_hex"].as_str().unwrap();
        assert_eq!(
            bytes.iter().map(|b| format!("{b:02x}")).collect::<String>(),
            expected
        );
        assert_eq!(PosePayload::decode(&bytes, 1)?, payload);
        assert!(payload.encode(0).is_err());
        assert!(PosePayload::decode(&bytes, 0).is_err());
        for n in 0..bytes.len() {
            assert!(PosePayload::decode(&bytes[..n], 1).is_err());
        }
        let mut invalid = bytes.clone();
        invalid[4] = 3;
        assert!(PosePayload::decode(&invalid, 1).is_err());
        let mut invalid = bytes.clone();
        invalid[8..12].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(PosePayload::decode(&invalid, 1).is_err());
        let mut invalid = bytes.clone();
        invalid.extend([0; 4]);
        assert!(PosePayload::decode(&invalid, 1).is_err());
        assert!(PosePayload::from_affines(&[[f64::MAX; 12]]).is_err());
        assert_eq!(
            PosePayload::decode(&[0, 0, 0, 0], 0)?,
            PosePayload::Trs(Poses(vec![]))
        );
        Ok(())
    }
}
