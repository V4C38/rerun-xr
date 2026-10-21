//! Fixed, aligned INST/POSE layouts from the implementation brief.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum Primitive {
    Box = 0,
    Ellipsoid = 1,
    Capsule = 2,
    Cylinder = 3,
    Cone = 4,
}
impl TryFrom<u8> for Primitive {
    type Error = anyhow::Error;
    fn try_from(value: u8) -> Result<Self> {
        Ok(match value {
            0 => Self::Box,
            1 => Self::Ellipsoid,
            2 => Self::Capsule,
            3 => Self::Cylinder,
            4 => Self::Cone,
            _ => anyhow::bail!("Unknown INST primitive"),
        })
    }
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Pose {
    pub position: [f32; 3],
    pub quaternion: [f32; 4],
    pub scale: [f32; 3],
}
impl Pose {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.position
                .iter()
                .chain(&self.quaternion)
                .chain(&self.scale)
                .all(|v| v.is_finite()),
            "Nonfinite pose"
        );
        let norm: f64 = self.quaternion.iter().map(|v| (*v as f64).powi(2)).sum();
        ensure!(
            (norm - 1.).abs() <= 0.001,
            "Pose quaternion must be normalized"
        );
        // Zero and negative scales are valid Rerun transforms.
        Ok(())
    }
    pub(crate) fn write(&self, bytes: &mut Vec<u8>) -> Result<()> {
        self.validate()?;
        for value in self
            .position
            .iter()
            .chain(&self.quaternion)
            .chain(&self.scale)
        {
            bytes.extend(value.to_le_bytes());
        }
        Ok(())
    }
    pub(crate) fn read(bytes: &[u8]) -> Result<Self> {
        let f = |i| f32::from_le_bytes(bytes[i..i + 4].try_into().unwrap());
        let pose = Self {
            position: std::array::from_fn(|i| f(i * 4)),
            quaternion: std::array::from_fn(|i| f(12 + i * 4)),
            scale: std::array::from_fn(|i| f(28 + i * 4)),
        };
        pose.validate()?;
        Ok(pose)
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Instance {
    pub pose: Pose,
    pub rgba: [u8; 4],
}
#[derive(Clone, Debug, PartialEq)]
pub struct Instances {
    pub primitive: Primitive,
    /// Minor-1 screen-arrow extension: X/Y scales are UI radii, Z is full arrow length.
    pub screen_space: bool,
    /// Minor1 full-arrow scene radius; resolve head/shaft using current affine scale.
    pub world_arrow: bool,
    pub instances: Vec<Instance>,
}
impl Instances {
    pub fn encode(&self) -> Result<Vec<u8>> {
        ensure!(
            self.instances.len() <= (MAX_PAYLOAD - 8) / 44,
            "INST exceeds payload limit"
        );
        ensure!(
            !self.screen_space || matches!(self.primitive, Primitive::Cylinder | Primitive::Cone),
            "Screen-arrow INST primitive must be cylinder or cone"
        );
        ensure!(
            !self.screen_space || !self.world_arrow,
            "Conflicting arrow radius spaces"
        );
        ensure!(
            !self.world_arrow || matches!(self.primitive, Primitive::Cylinder | Primitive::Cone),
            "Invalid world-arrow primitive"
        );
        if self.screen_space || self.world_arrow {
            ensure!(
                self.instances.iter().all(|i| i.pose.scale[0] > 0.
                    && i.pose.scale[0] == i.pose.scale[1]
                    && i.pose.scale[2] >= 0.),
                "Invalid screen-arrow dimensions"
            );
        }
        let mut bytes = vec![
            self.primitive as u8,
            if self.world_arrow {
                4
            } else {
                u8::from(self.screen_space)
            },
            0,
            0,
        ];
        bytes.extend((self.instances.len() as u32).to_le_bytes());
        for instance in &self.instances {
            instance.pose.write(&mut bytes)?;
            bytes.extend(instance.rgba);
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        Self::decode_minor(bytes, 0)
    }
    pub fn decode_minor(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(minor <= 1, "Unknown INST minor");
        ensure!((8..=MAX_PAYLOAD).contains(&bytes.len()), "Truncated INST");
        let primitive = Primitive::try_from(bytes[0])?;
        ensure!(
            matches!(bytes[1], 0 | 1 | 4) && (minor == 1 || bytes[1] == 0) && bytes[2..4] == [0; 2],
            "Unknown INST flags or padding"
        );
        ensure!(
            bytes[1] == 0 || matches!(primitive, Primitive::Cylinder | Primitive::Cone),
            "Invalid screen-arrow primitive"
        );
        let n = u32::from_le_bytes(bytes[4..8].try_into()?) as u64;
        ensure!(8 + n * 44 == bytes.len() as u64, "Invalid INST count");
        Ok(Self {
            primitive,
            screen_space: bytes[1] == 1,
            world_arrow: bytes[1] == 4,
            instances: bytes[8..]
                .chunks_exact(44)
                .map(|b| {
                    let pose = Pose::read(&b[..40])?;
                    ensure!(
                        bytes[1] == 0
                            || (pose.scale[0] > 0.
                                && pose.scale[0] == pose.scale[1]
                                && pose.scale[2] >= 0.),
                        "Invalid screen-arrow dimensions"
                    );
                    Ok(Instance {
                        pose,
                        rgba: b[40..44].try_into()?,
                    })
                })
                .collect::<Result<_>>()?,
        })
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Poses(pub Vec<Pose>);
impl Poses {
    pub fn encode(&self) -> Result<Vec<u8>> {
        ensure!(
            self.0.len() <= (MAX_PAYLOAD - 4) / 40,
            "POSE exceeds payload limit"
        );
        let mut bytes = Vec::with_capacity(4 + self.0.len() * 40);
        bytes.extend((self.0.len() as u32).to_le_bytes());
        for pose in &self.0 {
            pose.write(&mut bytes)?;
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!((4..=MAX_PAYLOAD).contains(&bytes.len()), "Truncated POSE");
        let n = u32::from_le_bytes(bytes[..4].try_into()?) as u64;
        ensure!(4 + n * 40 == bytes.len() as u64, "Invalid POSE count");
        Ok(Self(
            bytes[4..]
                .chunks_exact(40)
                .map(Pose::read)
                .collect::<Result<_>>()?,
        ))
    }
}

#[cfg(test)]
mod arrow_radii_tests {
    #[test]
    fn independent_world_arrow_flags_retain_legacy_layout_and_validate_dimensions()
    -> anyhow::Result<()> {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/line-radii.json"))?;
        for row in fixture["arrows"].as_array().unwrap() {
            let hex = row["frame_hex"].as_str().unwrap();
            let frame = (0..hex.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
                .collect::<Vec<_>>();
            let header = crate::Header::decode(&frame)?;
            let payload = &frame[24..];
            let tile = super::Instances::decode_minor(payload, header.minor)?;
            assert_eq!(tile.encode()?, payload);
            assert_eq!(
                tile.world_arrow,
                row["name"].as_str().unwrap().starts_with("world")
            );
            assert!(super::Instances::decode(payload).is_err());
            for flags in [3, 5, 6, 7, 8, 255] {
                let mut bad = payload.to_vec();
                bad[1] = flags;
                assert!(super::Instances::decode_minor(&bad, 1).is_err());
            }
            let mut bad = payload.to_vec();
            bad[0] = 0;
            assert!(super::Instances::decode_minor(&bad, 1).is_err());
            for size in 0..payload.len() {
                assert!(super::Instances::decode_minor(&payload[..size], 1).is_err());
            }
            let mut bad = payload.to_vec();
            bad[36..40].copy_from_slice(&0f32.to_le_bytes());
            assert!(super::Instances::decode_minor(&bad, 1).is_err());
        }
        Ok(())
    }
}
