//! Negotiated `capsule_dimensions` INST minor1 flag2. No legacy layout is changed.
//! Header8: primitive2,flags2,pad00,count u32; record48: legacyTRS40,RGBA4,
//! f32 normalized segment length. Radius is encoded in the pose XYZ scale.
use crate::instances::Pose;
use anyhow::{Result, ensure};
pub const FLAG: u8 = 2;
pub const RECORD_BYTES: usize = 48;
#[derive(Clone, Debug, PartialEq)]
pub struct CapsuleInstance {
    pub pose: Pose,
    pub rgba: [u8; 4],
    pub length_ratio: f32,
}
#[derive(Clone, Debug, PartialEq, Default)]
pub struct Capsules(pub Vec<CapsuleInstance>);
impl Capsules {
    pub fn encode(&self, minor: u16) -> Result<Vec<u8>> {
        ensure!(minor == 1, "Capsule dimensions require minor1");
        ensure!(self.0.len() <= 32768, "Capsule count exceeds admission");
        let mut bytes = vec![2, FLAG, 0, 0];
        bytes.extend((self.0.len() as u32).to_le_bytes());
        for capsule in &self.0 {
            capsule.pose.write(&mut bytes)?;
            ensure!(
                capsule.length_ratio.is_finite() && capsule.length_ratio >= 0.,
                "Invalid capsule segment ratio"
            );
            bytes.extend(capsule.rgba);
            bytes.extend(capsule.length_ratio.to_le_bytes());
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(
            minor == 1 && bytes.len() >= 8 && bytes[..4] == [2, FLAG, 0, 0],
            "Invalid capsule INST header"
        );
        let n = u32::from_le_bytes(bytes[4..8].try_into()?) as usize;
        ensure!(
            n <= 32768 && bytes.len() == 8 + n * RECORD_BYTES,
            "Invalid capsule count"
        );
        let mut out = Vec::with_capacity(n);
        for record in bytes[8..].chunks_exact(RECORD_BYTES) {
            let ratio = f32::from_le_bytes(record[44..48].try_into()?);
            ensure!(
                ratio.is_finite() && ratio >= 0.,
                "Invalid capsule segment ratio"
            );
            out.push(CapsuleInstance {
                pose: Pose::read(&record[..40])?,
                rgba: record[40..44].try_into()?,
                length_ratio: ratio,
            });
        }
        Ok(Self(out))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_48byte_capsule_golden_legacy_rejection_and_malformed() -> Result<()> {
        let json: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/poses/capsules.json"
        ))?;
        let hex = json["hex"].as_str().unwrap();
        let bytes = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect::<Vec<_>>();
        let tile = Capsules::decode(&bytes, 1)?;
        assert_eq!(tile.0.len(), 1);
        assert_eq!(tile.0[0].length_ratio, 8.);
        assert_eq!(tile.0[0].pose.scale, [-0.25, 0.25, 0.25]);
        assert_eq!(tile.0[0].rgba, [255, 0, 0, 128]);
        assert_eq!(tile.encode(1)?, bytes);
        assert!(tile.encode(0).is_err());
        assert!(Capsules::decode(&bytes, 0).is_err());
        assert!(crate::instances::Instances::decode(&bytes).is_err());
        assert!(crate::instances::Instances::decode_minor(&bytes, 1).is_err());
        for n in 0..bytes.len() {
            assert!(Capsules::decode(&bytes[..n], 1).is_err());
        }
        for flag in [0, 1, 3, 255] {
            let mut bad = bytes.clone();
            bad[1] = flag;
            assert!(Capsules::decode(&bad, 1).is_err());
        }
        for ratio in [f32::NAN, f32::INFINITY, -1.] {
            let mut bad = bytes.clone();
            bad[52..56].copy_from_slice(&ratio.to_le_bytes());
            assert!(Capsules::decode(&bad, 1).is_err());
        }
        let mut bad = bytes.clone();
        bad[2] = 1;
        assert!(Capsules::decode(&bad, 1).is_err());
        let mut bad = bytes.clone();
        bad.extend([0; 4]);
        assert!(Capsules::decode(&bad, 1).is_err());
        Ok(())
    }
}
