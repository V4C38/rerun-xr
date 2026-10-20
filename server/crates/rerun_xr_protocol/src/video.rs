//! VSMP carries source PTS, never a substituted wall-clock timestamp.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum Codec {
    H264 = 0,
    H265 = 1,
    Av1 = 2,
}
impl TryFrom<u8> for Codec {
    type Error = anyhow::Error;
    fn try_from(value: u8) -> Result<Self> {
        Ok(match value {
            0 => Self::H264,
            1 => Self::H265,
            2 => Self::Av1,
            _ => anyhow::bail!("Unknown VSMP codec"),
        })
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct VideoSample {
    pub stream_id: u32,
    pub codec: Codec,
    pub keyframe: bool,
    pub pts: i64,
    pub data: Vec<u8>,
}
impl VideoSample {
    pub fn encode(&self) -> Result<Vec<u8>> {
        ensure!(
            !self.data.is_empty() && self.data.len() <= MAX_PAYLOAD - 16,
            "Invalid VSMP sample size"
        );
        let mut bytes = Vec::with_capacity(16 + self.data.len());
        bytes.extend(self.stream_id.to_le_bytes());
        bytes.extend([self.codec as u8, u8::from(self.keyframe), 0, 0]);
        bytes.extend(self.pts.to_le_bytes());
        bytes.extend(&self.data);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!(
            (17..=MAX_PAYLOAD).contains(&bytes.len()),
            "Invalid VSMP sample size"
        );
        ensure!(
            bytes[5] <= 1 && bytes[6..8] == [0, 0],
            "Invalid VSMP flags or padding"
        );
        Ok(Self {
            stream_id: u32::from_le_bytes(bytes[..4].try_into()?),
            codec: Codec::try_from(bytes[4])?,
            keyframe: bytes[5] == 1,
            pts: i64::from_le_bytes(bytes[8..16].try_into()?),
            data: bytes[16..].to_vec(),
        })
    }
}
