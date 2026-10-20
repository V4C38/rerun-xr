//! IMG : bounded, top-to-bottom sRGB RGBA8 image panels.
use anyhow::{Result, ensure};
pub const MAX_IMAGE_PIXELS: usize = 921_600;
pub const MAX_TEXTURE_PIXELS: usize = 16_777_216;
#[derive(Clone, Debug, PartialEq)]
pub struct ImageTile {
    pub width: u16,
    pub height: u16,
    pub rgba: Vec<u8>,
}
impl ImageTile {
    pub fn encode(&self) -> Result<Vec<u8>> {
        let count = self.width as usize * self.height as usize;
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 4096
                && self.height <= 4096
                && count <= MAX_IMAGE_PIXELS
                && self.rgba.len() == count * 4,
            "Invalid IMG dimensions or pixels"
        );
        let mut bytes = Vec::with_capacity(8 + self.rgba.len());
        bytes.extend(self.width.to_le_bytes());
        bytes.extend(self.height.to_le_bytes());
        bytes.extend([4, 1, 0, 0]); // format RGBA8, colorspace sRGB, reserved
        bytes.extend(&self.rgba);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() >= 8, "Truncated IMG");
        let width = u16::from_le_bytes(bytes[..2].try_into()?);
        let height = u16::from_le_bytes(bytes[2..4].try_into()?);
        ensure!(
            bytes[4..8] == [4, 1, 0, 0],
            "Only sRGB RGBA8 IMG is implemented"
        );
        let tile = Self {
            width,
            height,
            rgba: bytes[8..].to_vec(),
        };
        tile.encode()?;
        Ok(tile)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn golden_and_invalid_images() -> Result<()> {
        let json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/images.json"))?;
        let hex = json["frame_hex"].as_str().unwrap();
        let frame: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        assert_eq!(crate::Header::decode(&frame)?.fourcc, *b"IMG ");
        let image = ImageTile::decode(&frame[24..])?;
        assert_eq!((image.width, image.height), (2, 2));
        assert_eq!(
            image.rgba,
            [
                255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 255, 255, 255, 0
            ]
        );
        assert_eq!(image.encode()?, frame[24..]);
        for len in 0..24 {
            assert!(ImageTile::decode(&frame[24..24 + len]).is_err());
        }
        for at in [0, 2, 4, 5, 6, 7] {
            let mut bad = frame[24..].to_vec();
            bad[at] = if at < 4 { 0 } else { 99 };
            assert!(ImageTile::decode(&bad).is_err());
        }
        Ok(())
    }
}
