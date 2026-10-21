//! Negotiated minor-1 IMG format 5: linear scalar samples, filtered before colormapping.
//! Legacy image layouts remain handled by `images` and do not accept this format.
use anyhow::{Result, ensure};

pub const FORMAT_F32: u8 = 5;
pub const MAX_PIXELS: usize = 921_600;

#[derive(Clone, Debug, PartialEq)]
pub struct ScalarImage {
    pub width: u16,
    pub height: u16,
    /// Little-endian f32 bytes, top-down. Preserve nonfinite values and signed zero.
    pub values: Vec<u8>,
}
impl ScalarImage {
    fn validate(&self, minor: u16) -> Result<()> {
        ensure!(minor == 1, "Scalar IMG requires minor 1");
        let pixels = usize::from(self.width) * usize::from(self.height);
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 4096
                && self.height <= 4096
                && pixels <= MAX_PIXELS,
            "Invalid scalar IMG dimensions"
        );
        ensure!(self.values.len() == pixels * 4, "Invalid scalar IMG length");
        Ok(())
    }
    pub fn encode(&self, minor: u16) -> Result<Vec<u8>> {
        self.validate(minor)?;
        let mut bytes = Vec::with_capacity(8 + self.values.len());
        bytes.extend(self.width.to_le_bytes());
        bytes.extend(self.height.to_le_bytes());
        bytes.extend([FORMAT_F32, 0, 0, 0]); // Scalar linear data; reserved bytes stay zero.
        bytes.extend(&self.values);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(
            bytes.len() >= 8 && bytes[4..8] == [FORMAT_F32, 0, 0, 0],
            "Invalid scalar IMG prefix"
        );
        ensure!(minor == 1, "Scalar IMG requires minor 1");
        let width = u16::from_le_bytes(bytes[..2].try_into()?);
        let height = u16::from_le_bytes(bytes[2..4].try_into()?);
        let pixels = usize::from(width) * usize::from(height);
        ensure!(
            width > 0
                && height > 0
                && width <= 4096
                && height <= 4096
                && pixels <= MAX_PIXELS
                && bytes.len() == 8 + 4 * pixels,
            "Invalid scalar IMG dimensions or length"
        );
        let image = Self {
            width: u16::from_le_bytes(bytes[..2].try_into()?),
            height: u16::from_le_bytes(bytes[2..4].try_into()?),
            values: bytes[8..].to_vec(),
        };
        image.validate(minor)?;
        Ok(image)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_golden_and_strict_layout() -> Result<()> {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/tensors/scalar-image.json"
        ))?;
        let hex = fixture["frame_hex"].as_str().unwrap();
        let frame = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect::<Vec<_>>();
        let image = ScalarImage::decode(&frame[24..], 1)?;
        assert_eq!((image.width, image.height), (2, 2));
        assert_eq!(image.encode(1)?, frame[24..]);
        assert!(ScalarImage::decode(&frame[24..], 0).is_err());
        for i in [4, 5, 6, 7] {
            let mut bad = frame[24..].to_vec();
            bad[i] ^= 1;
            assert!(ScalarImage::decode(&bad, 1).is_err());
        }
        for n in 0..24 {
            assert!(ScalarImage::decode(&frame[24..24 + n], 1).is_err());
        }
        let mut extra = frame[24..].to_vec();
        extra.push(0);
        assert!(ScalarImage::decode(&extra, 1).is_err());
        let mut zero = frame[24..].to_vec();
        zero[..2].fill(0);
        assert!(ScalarImage::decode(&zero, 1).is_err());
        assert!(crate::images::ImageTile::decode(&frame[24..]).is_err());
        Ok(())
    }
}
