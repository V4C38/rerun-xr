//! IMG : bounded sRGB image panels. Format 4 is top-down RGBA8. Formats 1 and 2 are JPEG and PNG containers.
use anyhow::{Result, bail, ensure};
pub const MAX_IMAGE_PIXELS: usize = 921_600;
pub const MAX_TEXTURE_PIXELS: usize = 16_777_216;
pub const MAX_CONTAINER_BYTES: usize = 4 * 1024 * 1024;
pub const FORMAT_JPEG: u8 = 1;
pub const FORMAT_PNG: u8 = 2;
pub const FORMAT_RGBA8: u8 = 4;
#[derive(Clone, Debug, PartialEq)]
pub struct ImageTile {
    pub width: u16,
    pub height: u16,
    pub format: u8,
    /// Bytes after the 8-byte IMG prefix: RGBA8 pixels, or a JPEG/PNG container.
    pub body: Vec<u8>,
}
impl ImageTile {
    pub fn encode(&self) -> Result<Vec<u8>> {
        self.encode_with_pixel_limit(MAX_IMAGE_PIXELS)
    }
    /// Minor-1 material texture, sharing the IMG layout with a separately negotiated cap.
    pub fn encode_texture(&self) -> Result<Vec<u8>> {
        self.encode_with_pixel_limit(MAX_TEXTURE_PIXELS)
    }
    fn encode_with_pixel_limit(&self, limit: usize) -> Result<Vec<u8>> {
        let count = self.width as usize * self.height as usize;
        ensure!(
            self.width > 0
                && self.height > 0
                && self.width <= 4096
                && self.height <= 4096
                && count <= limit,
            "Invalid IMG dimensions or pixels"
        );
        match self.format {
            FORMAT_RGBA8 => ensure!(self.body.len() == count * 4, "Invalid RGBA8 IMG length"),
            FORMAT_JPEG => {
                ensure!(
                    self.body.len() <= MAX_CONTAINER_BYTES,
                    "JPEG container exceeds 4 MiB"
                );
                let (width, height) = jpeg_dimensions(&self.body)?;
                ensure!(
                    (width, height) == (self.width, self.height),
                    "JPEG SOF dimensions disagree with the IMG header"
                );
            }
            FORMAT_PNG => {
                ensure!(
                    self.body.len() <= MAX_CONTAINER_BYTES,
                    "PNG container exceeds 4 MiB"
                );
                let (width, height) = png_dimensions(&self.body)?;
                ensure!(
                    (width, height) == (self.width, self.height),
                    "PNG IHDR dimensions disagree with the IMG header"
                );
            }
            _ => bail!("Unsupported IMG format"),
        }
        ensure!(
            8 + self.body.len() <= crate::MAX_PAYLOAD,
            "IMG exceeds payload limit"
        );
        let mut bytes = Vec::with_capacity(8 + self.body.len());
        bytes.extend(self.width.to_le_bytes());
        bytes.extend(self.height.to_le_bytes());
        bytes.extend([self.format, 1, 0, 0]); // colorspace sRGB, reserved
        bytes.extend(&self.body);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        Self::decode_with_pixel_limit(bytes, MAX_IMAGE_PIXELS)
    }
    pub fn decode_texture(bytes: &[u8]) -> Result<Self> {
        Self::decode_with_pixel_limit(bytes, MAX_TEXTURE_PIXELS)
    }
    fn decode_with_pixel_limit(bytes: &[u8], limit: usize) -> Result<Self> {
        ensure!(bytes.len() >= 8, "Truncated IMG");
        let width = u16::from_le_bytes(bytes[..2].try_into()?);
        let height = u16::from_le_bytes(bytes[2..4].try_into()?);
        ensure!(
            bytes[5] == 1 && bytes[6] == 0 && bytes[7] == 0,
            "Invalid IMG colorspace or reserved bytes"
        );
        let tile = Self {
            width,
            height,
            format: bytes[4],
            body: bytes[8..].to_vec(),
        };
        tile.encode_with_pixel_limit(limit)?;
        Ok(tile)
    }
}
pub fn jpeg_dimensions(bytes: &[u8]) -> Result<(u16, u16)> {
    ensure!(
        bytes.len() >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8,
        "JPEG container is missing its start-of-image marker"
    );
    let mut index = 2;
    while index + 1 < bytes.len() {
        ensure!(bytes[index] == 0xFF, "JPEG marker expected");
        while index < bytes.len() && bytes[index] == 0xFF {
            index += 1;
        }
        ensure!(index < bytes.len(), "Truncated JPEG marker");
        let marker = bytes[index];
        index += 1;
        if marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (0xD0..=0xD7).contains(&marker) {
            continue;
        }
        if marker == 0xDA {
            break;
        }
        ensure!(index + 1 < bytes.len(), "Truncated JPEG segment");
        let length = u16::from_be_bytes([bytes[index], bytes[index + 1]]) as usize;
        ensure!(
            length >= 2 && index + length <= bytes.len(),
            "Truncated JPEG segment"
        );
        if matches!(
            marker,
            0xC0 | 0xC1
                | 0xC2
                | 0xC3
                | 0xC5
                | 0xC6
                | 0xC7
                | 0xC9
                | 0xCA
                | 0xCB
                | 0xCD
                | 0xCE
                | 0xCF
        ) {
            ensure!(length >= 7, "Truncated JPEG SOF");
            let height = u16::from_be_bytes([bytes[index + 3], bytes[index + 4]]);
            let width = u16::from_be_bytes([bytes[index + 5], bytes[index + 6]]);
            ensure!(width > 0 && height > 0, "JPEG SOF dimensions are empty");
            return Ok((width, height));
        }
        index += length;
    }
    bail!("JPEG container is missing a SOF segment")
}
pub fn png_dimensions(bytes: &[u8]) -> Result<(u16, u16)> {
    const SIGNATURE: &[u8] = b"\x89PNG\r\n\x1a\n";
    ensure!(
        bytes.len() >= 24 && bytes.starts_with(SIGNATURE) && &bytes[12..16] == b"IHDR",
        "PNG container is missing its signature or IHDR"
    );
    let width = u32::from_be_bytes(bytes[16..20].try_into()?);
    let height = u32::from_be_bytes(bytes[20..24].try_into()?);
    ensure!(
        (1..=u32::from(u16::MAX)).contains(&width) && (1..=u32::from(u16::MAX)).contains(&height),
        "PNG IHDR dimensions are invalid"
    );
    Ok((width as u16, height as u16))
}
#[cfg(test)]
mod tests {
    use super::*;
    fn hex(value: &str) -> Vec<u8> {
        (0..value.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&value[i..i + 2], 16).unwrap())
            .collect()
    }
    #[test]
    fn golden_and_invalid_images() -> Result<()> {
        let json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/images.json"))?;
        let frame = hex(json["frame_hex"].as_str().unwrap());
        assert_eq!(crate::Header::decode(&frame)?.fourcc, *b"IMG ");
        let image = ImageTile::decode(&frame[24..])?;
        assert_eq!(
            (image.width, image.height, image.format),
            (2, 2, FORMAT_RGBA8)
        );
        assert_eq!(
            image.body,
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
        let mut reserved = frame[24..].to_vec();
        reserved[4] = 3;
        assert!(ImageTile::decode(&reserved).is_err());
        Ok(())
    }
    #[test]
    fn encoded_containers_roundtrip_and_reject_disagreement() -> Result<()> {
        let json: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/encoded-images.json"
        ))?;
        for (name, format) in [
            ("jpeg_frame_hex", FORMAT_JPEG),
            ("png_frame_hex", FORMAT_PNG),
        ] {
            let frame = hex(json[name].as_str().unwrap());
            let header = crate::Header::decode(&frame)?;
            assert_eq!(header.fourcc, *b"IMG ");
            assert_eq!(header.blob_id, crate::blob_id(*b"IMG ", &frame[24..]));
            let image = ImageTile::decode(&frame[24..])?;
            assert_eq!((image.width, image.height, image.format), (2, 2, format));
            assert_eq!(image.encode()?, frame[24..]);
            for len in 0..image.body.len().min(24) {
                assert!(ImageTile::decode(&frame[24..24 + len]).is_err());
            }
            for at in [0, 2, 4, 5, 6, 7] {
                let mut bad = frame[24..].to_vec();
                bad[at] = if at < 4 { 0 } else { 99 };
                assert!(ImageTile::decode(&bad).is_err(), "{name} offset {at}");
            }
            let mut magic = frame[24..].to_vec();
            magic[8] ^= 0xFF;
            assert!(ImageTile::decode(&magic).is_err());
        }
        Ok(())
    }
}
