//! VSMP carries source PTS, never a substituted wall-clock timestamp.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
#[repr(u8)]
pub enum Codec {
    H264 = 0,
    H265 = 1,
    Av1 = 2,
    Vp8 = 3,
    Vp9 = 4,
}
impl TryFrom<u8> for Codec {
    type Error = anyhow::Error;
    fn try_from(value: u8) -> Result<Self> {
        Ok(match value {
            0 => Self::H264,
            1 => Self::H265,
            2 => Self::Av1,
            3 => Self::Vp8,
            4 => Self::Vp9,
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
        self.encode_minor(0)
    }
    pub fn encode_minor(&self, minor: u16) -> Result<Vec<u8>> {
        ensure!(
            minor <= 1 && (minor == 1 || (self.codec as u8) <= 2),
            "Video codec requires minor 1"
        );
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
        Self::decode_minor(bytes, 0)
    }
    pub fn decode_minor(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(
            (17..=MAX_PAYLOAD).contains(&bytes.len()),
            "Invalid VSMP sample size"
        );
        ensure!(
            bytes[5] <= 1 && bytes[6..8] == [0, 0],
            "Invalid VSMP flags or padding"
        );
        ensure!(
            minor <= 1 && (minor == 1 || bytes[4] <= 2),
            "Video codec requires minor 1"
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

pub const VIDEO_WINDOW_BYTES: usize = 8 * 1024 * 1024;
pub const VIDEO_WINDOW_SAMPLES: usize = 32;

/// Sent before any samples. PTS values are native integer ticks, not wall clock.
/// A fresh nonzero stream_id is allocated whenever a decoder must be reset.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
pub struct VideoStreamControl {
    pub stream_id: u32,
    pub entity_idx: u32,
    pub view_id: u32,
    pub codec: Codec,
    pub width: u32,
    pub height: u32,
    pub timescale: u64,
    pub pts_origin: i64,
    pub target_pts: i64,
    #[serde(default)]
    pub csd0: Vec<u8>,
    #[serde(default)]
    pub csd1: Vec<u8>,
    /// "unspecified" means the decoder must consult its output metadata.
    pub color_matrix: String,
    pub full_range: Option<bool>,
}
impl VideoStreamControl {
    pub fn validate(&self) -> Result<()> {
        ensure!(self.stream_id != 0, "Zero video stream id");
        ensure!(
            self.timescale <= 1_000_000_000_000,
            "Video timescale exceeds limit"
        );
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 16384
                && self.height <= 16384
                && u64::from(self.width) * u64::from(self.height) <= 16_777_216,
            "Invalid video dimensions"
        );
        ensure!(
            self.csd0.len() + self.csd1.len() <= 1_000_000,
            "Video configuration exceeds limit"
        );
        ensure!(
            matches!(
                self.color_matrix.as_str(),
                "bt601" | "bt709" | "unspecified"
            ),
            "Invalid video color matrix"
        );
        self.decoder_timestamp_us(self.target_pts)?;
        Ok(())
    }
    /// Decoder timestamps are relative. Zero timescale explicitly denotes
    /// sequence ticks: each tick is an ordering unit, never a claimed frame rate.
    pub fn decoder_timestamp_us(&self, pts: i64) -> Result<i64> {
        let delta = i128::from(pts) - i128::from(self.pts_origin);
        let value = if self.timescale == 0 {
            delta
        } else {
            delta * 1_000_000 / i128::from(self.timescale)
        };
        i64::try_from(value).map_err(|_| anyhow::anyhow!("Video decoder timestamp overflow"))
    }
}

#[cfg(test)]
mod video_tests {
    use super::*;
    #[test]
    fn decoder_clock_keeps_native_integer_semantics() -> Result<()> {
        let epoch = 1_777_436_785_302_221_001_i64;
        let mut config: VideoStreamControl = serde_json::from_value(
            serde_json::json!({"stream_id":9,"entity_idx":7,"view_id":0,"codec":"h264","width":1920,"height":1200,"timescale":1_000_000_000,"pts_origin":epoch,"target_pts":epoch+3_000_000_000,"color_matrix":"unspecified","full_range":null}),
        )?;
        config.validate()?;
        assert_eq!(config.decoder_timestamp_us(epoch + 1001)?, 1);
        assert_eq!(config.decoder_timestamp_us(epoch - 1001)?, -1);
        config.timescale = 90_000;
        assert_eq!(config.decoder_timestamp_us(epoch + 90_001)?, 1_000_011);
        config.timescale = 0;
        assert_eq!(config.decoder_timestamp_us(epoch + 17)?, 17);
        config.timescale = 1;
        config.pts_origin = i64::MIN;
        config.target_pts = i64::MAX;
        assert!(config.validate().is_err());
        config.timescale = 1_000_000_000_001;
        assert!(config.validate().is_err());
        Ok(())
    }
    #[test]
    fn independent_video_stream_goldens() -> Result<()> {
        let fixtures: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/video-streams/goldens.json"
        ))?;
        let decode_hex = |value: &serde_json::Value| -> Vec<u8> {
            let hex = value["frame_hex"].as_str().unwrap();
            (0..hex.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
                .collect()
        };
        for fixture in fixtures["valid"].as_array().unwrap() {
            let frame = decode_hex(fixture);
            let header = crate::Header::decode(&frame)?;
            let sample = VideoSample::decode_minor(&frame[24..], header.minor)?;
            assert_eq!(sample.pts, fixture["pts"].as_str().unwrap().parse::<i64>()?);
            assert_eq!(sample.codec as u64, fixture["codec"].as_u64().unwrap());
            assert_eq!(sample.encode_minor(header.minor)?, frame[24..]);
        }
        for fixture in fixtures["invalid"].as_array().unwrap() {
            let frame = decode_hex(fixture);
            let header = crate::Header::decode(&frame)?;
            assert!(VideoSample::decode_minor(&frame[24..], header.minor).is_err());
        }
        Ok(())
    }
    #[test]
    fn legacy_and_minor_one_codec_layouts() -> Result<()> {
        for codec in [Codec::H264, Codec::H265, Codec::Av1, Codec::Vp8, Codec::Vp9] {
            let sample = VideoSample {
                stream_id: 7,
                codec,
                keyframe: true,
                pts: i64::MIN + 17,
                data: vec![0, 0, 1, 9],
            };
            let bytes = sample.encode_minor(1)?;
            assert_eq!(&bytes[8..16], &(i64::MIN + 17).to_le_bytes());
            assert_eq!(VideoSample::decode_minor(&bytes, 1)?, sample);
            assert_eq!(sample.encode().is_ok(), (codec as u8) <= 2);
            assert_eq!(VideoSample::decode(&bytes).is_ok(), (codec as u8) <= 2);
            for length in 0..17 {
                assert!(VideoSample::decode_minor(&bytes[..length], 1).is_err());
            }
        }
        Ok(())
    }
}
