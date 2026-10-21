//! Only already-opaque JPEGs are eligible; segmentation/PNG, scalar pixels and
//! numeric depth/medical data retain their original lossless representation.
use anyhow::{Result, ensure};
use image::{ImageDecoder, ImageEncoder};
use rerun_xr_protocol::{
    Header, blob_id,
    images::{FORMAT_JPEG, ImageTile, MAX_IMAGE_PIXELS},
};
use std::io::Cursor;
pub const SCRATCH_BYTES: usize = 16 * 1024 * 1024;
pub fn recompress(frame: &[u8], quality: u8) -> Result<Option<Vec<u8>>> {
    ensure!(
        [85, 65, 45, 30].contains(&quality),
        "Invalid network JPEG quality tier"
    );
    let h = Header::decode(frame)?;
    if h.fourcc != *b"IMG " || frame.get(28) != Some(&FORMAT_JPEG) {
        return Ok(None);
    }
    let width = u16::from_le_bytes(frame[24..26].try_into()?);
    let height = u16::from_le_bytes(frame[26..28].try_into()?);
    if usize::from(width) * usize::from(height) > MAX_IMAGE_PIXELS {
        return Ok(None);
    }
    let tile = ImageTile::decode(&frame[24..])?;
    let mut decoder = image::codecs::jpeg::JpegDecoder::new(Cursor::new(&tile.body))?;
    let mut limits = image::Limits::default();
    limits.max_alloc = Some(SCRATCH_BYTES as u64);
    limits.max_image_width = Some(4096);
    limits.max_image_height = Some(4096);
    decoder.set_limits(limits)?;
    ensure!(
        decoder.dimensions() == (u32::from(width), u32::from(height)),
        "JPEG decoded dimensions differ"
    );
    let count = decoder.total_bytes();
    ensure!(
        count <= MAX_IMAGE_PIXELS as u64 * 4,
        "JPEG decoded bytes exceed scratch"
    );
    let color = decoder.color_type();
    let mut samples = vec![0; count as usize];
    decoder.read_image(&mut samples)?;
    let mut body = Vec::new();
    image::codecs::jpeg::JpegEncoder::new_with_quality(&mut body, quality).write_image(
        &samples,
        u32::from(width),
        u32::from(height),
        color.into(),
    )?;
    if body.len() >= tile.body.len() {
        return Ok(None);
    }
    let payload = ImageTile {
        width,
        height,
        format: FORMAT_JPEG,
        body,
    }
    .encode()?;
    Ok(Some(
        Header {
            blob_id: blob_id(*b"IMG ", &payload),
            payload_len: payload.len() as u32,
            ..h
        }
        .encode(&payload)?,
    ))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn opaque_source_is_smaller_dimensions_and_identity_stay_exact() {
        let mut samples = vec![0u8; 128 * 128 * 3];
        for y in 0..128 {
            for x in 0..128 {
                let at = (y * 128 + x) * 3;
                samples[at] = (x * 17 + y * 13) as u8;
                samples[at + 1] = (x * y) as u8;
                samples[at + 2] = (x * 3 + y * 7) as u8;
            }
        }
        let mut original = Vec::new();
        image::codecs::jpeg::JpegEncoder::new_with_quality(&mut original, 95)
            .write_image(&samples, 128, 128, image::ExtendedColorType::Rgb8)
            .unwrap();
        let p = ImageTile {
            width: 128,
            height: 128,
            format: FORMAT_JPEG,
            body: original,
        }
        .encode()
        .unwrap();
        let frame = Header {
            fourcc: *b"IMG ",
            minor: 0,
            flags: 0,
            blob_id: blob_id(*b"IMG ", &p),
            entity_idx: 99,
            payload_len: p.len() as u32,
        }
        .encode(&p)
        .unwrap();
        let before = frame.clone();
        let reduced = recompress(&frame, 45).unwrap().unwrap();
        let tile = ImageTile::decode(&reduced[24..]).unwrap();
        assert_eq!((tile.width, tile.height), (128, 128));
        assert_eq!(Header::decode(&reduced).unwrap().entity_idx, 99);
        assert!(reduced.len() < frame.len());
        assert_ne!(
            Header::decode(&reduced).unwrap().blob_id,
            Header::decode(&frame).unwrap().blob_id
        );
        assert!(recompress(&frame, 0).is_err());
        assert_eq!(frame, before);
    }
}
