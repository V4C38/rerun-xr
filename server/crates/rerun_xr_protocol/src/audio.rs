//! PCM contract from brief §5: 48 kHz, one second or a shorter final chunk.
//! Native temporal nanoseconds are never converted through floating point.
use anyhow::{Result, ensure};
pub const SAMPLE_RATE: u32 = 48_000;
pub const MAX_FRAMES: usize = SAMPLE_RATE as usize;
pub const PREFIX_BYTES: usize = 16;
pub const MAX_BYTES: usize = PREFIX_BYTES + MAX_FRAMES * 2 * 2;
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct PcmTile {
    pub channels: u16,
    pub t_start: i64,
    pub samples: Vec<i16>,
}
impl PcmTile {
    pub fn frames(&self) -> usize {
        self.samples.len() / usize::from(self.channels.max(1))
    }
    fn validate(&self) -> Result<()> {
        ensure!(
            (1..=2).contains(&self.channels),
            "PCM requires mono or stereo"
        );
        ensure!(
            self.t_start != i64::MIN,
            "Static audio has no temporal PCM origin"
        );
        ensure!(
            self.samples
                .len()
                .is_multiple_of(usize::from(self.channels)),
            "Incomplete interleaved PCM frame"
        );
        ensure!(
            (1..=MAX_FRAMES).contains(&self.frames()),
            "PCM chunk exceeds one second or is empty"
        );
        let end = i128::from(self.t_start)
            + (self.frames() as i128 * 1_000_000_000 + i128::from(SAMPLE_RATE) - 1)
                / i128::from(SAMPLE_RATE);
        ensure!(end <= i128::from(i64::MAX), "PCM temporal range overflows");
        Ok(())
    }
    pub fn encode(&self) -> Result<Vec<u8>> {
        self.validate()?;
        let mut bytes = Vec::with_capacity(PREFIX_BYTES + self.samples.len() * 2);
        bytes.extend(SAMPLE_RATE.to_le_bytes());
        bytes.extend(self.channels.to_le_bytes());
        bytes.extend(0_u16.to_le_bytes());
        bytes.extend(self.t_start.to_le_bytes());
        for sample in &self.samples {
            bytes.extend(sample.to_le_bytes());
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(minor == 1, "PCM requires negotiated minor-1 audio_pcm");
        ensure!(
            (PREFIX_BYTES + 2..=MAX_BYTES).contains(&bytes.len()),
            "Invalid PCM payload size"
        );
        ensure!(
            u32::from_le_bytes(bytes[0..4].try_into()?) == SAMPLE_RATE,
            "PCM must be 48 kHz"
        );
        let channels = u16::from_le_bytes(bytes[4..6].try_into()?);
        ensure!((1..=2).contains(&channels), "PCM requires mono or stereo");
        ensure!(bytes[6..8] == [0, 0], "PCM reserved bytes must be zero");
        let sample_bytes = bytes.len() - PREFIX_BYTES;
        ensure!(
            sample_bytes.is_multiple_of(2 * usize::from(channels)),
            "Incomplete interleaved PCM frame"
        );
        let frames = sample_bytes / (2 * usize::from(channels));
        ensure!(frames <= MAX_FRAMES, "PCM chunk exceeds one second");
        let t_start = i64::from_le_bytes(bytes[8..16].try_into()?);
        let duration = (frames as i128 * 1_000_000_000 + i128::from(SAMPLE_RATE) - 1)
            / i128::from(SAMPLE_RATE);
        ensure!(
            t_start != i64::MIN && i128::from(t_start) + duration <= i128::from(i64::MAX),
            "Invalid PCM temporal range"
        );
        // All shape and temporal checks precede allocation.
        let tile = Self {
            channels,
            t_start,
            samples: bytes[PREFIX_BYTES..]
                .chunks_exact(2)
                .map(|v| i16::from_le_bytes([v[0], v[1]]))
                .collect(),
        };
        tile.validate()?;
        Ok(tile)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_python_wire_and_malformed_shapes() -> Result<()> {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/audio/pcm-goldens.json"
        ))?;
        let parse = |name: &str| -> Vec<u8> {
            let text = fixture[name].as_str().unwrap();
            (0..text.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&text[i..i + 2], 16).unwrap())
                .collect()
        };
        let good = parse("stereo");
        let tile = PcmTile::decode(&good, 1)?;
        assert_eq!(tile.t_start, 1_700_000_000_000_000_001);
        assert_eq!(tile.channels, 2);
        assert_eq!(tile.samples, [-32768, 0, 32767, -1, 12345, -12345]);
        assert_eq!(tile.encode()?, good);
        assert!(PcmTile::decode(&good, 0).is_err());
        for key in [
            "reserved", "rate", "channels", "partial", "empty", "static", "overflow",
        ] {
            assert!(PcmTile::decode(&parse(key), 1).is_err(), "{key}");
        }
        let huge = vec![0; MAX_BYTES + 4];
        assert!(PcmTile::decode(&huge, 1).is_err());
        Ok(())
    }
}
