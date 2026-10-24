//! Portable rerun-xr/1 framing and point tiles. All multibyte fields are little endian.
pub mod audio;
pub mod compression;
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
pub mod capsules;
pub mod depth;
pub mod images;
pub mod instances;
pub mod lines;
pub mod meshes;
pub mod point_style;
pub mod poses;
pub mod scalar_images;
pub mod series;
pub mod video;
pub mod volumes;

pub const PROTOCOL: &str = "rerun-xr/1";
pub const HEADER_SIZE: usize = 24;
pub const MAX_PAYLOAD: usize = 64 * 1024 * 1024;
pub const MAX_TILE_POINTS: usize = 16_384;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Header {
    pub fourcc: [u8; 4],
    pub minor: u16,
    pub flags: u16,
    pub blob_id: u64,
    pub entity_idx: u32,
    pub payload_len: u32,
}
impl Header {
    pub fn decode(frame: &[u8]) -> Result<Self> {
        let header = Self::decode_wire(frame)?;
        ensure!(
            header.flags == 0,
            "Expected canonical uncompressed resource"
        );
        Ok(header)
    }
    pub fn decode_wire(frame: &[u8]) -> Result<Self> {
        ensure!(frame.len() >= HEADER_SIZE, "Truncated binary header");
        let header = Self {
            fourcc: frame[0..4].try_into()?,
            minor: u16::from_le_bytes(frame[4..6].try_into()?),
            flags: u16::from_le_bytes(frame[6..8].try_into()?),
            blob_id: u64::from_le_bytes(frame[8..16].try_into()?),
            entity_idx: u32::from_le_bytes(frame[16..20].try_into()?),
            payload_len: u32::from_le_bytes(frame[20..24].try_into()?),
        };
        ensure!(header.minor <= 1, "Unsupported protocol minor");
        ensure!(
            header.flags & !compression::FLAG_ZSTD == 0,
            "Unsupported transport flags"
        );
        ensure!(
            header.payload_len as usize
                <= admitted_payload_limit(
                    header.fourcc,
                    header.minor,
                    header.flags,
                    &frame[HEADER_SIZE..]
                ),
            "Binary payload exceeds limit"
        );
        ensure!(
            frame.len() == HEADER_SIZE + header.payload_len as usize,
            "Binary payload length mismatch"
        );
        Ok(header)
    }
    pub fn encode(self, payload: &[u8]) -> Result<Vec<u8>> {
        ensure!(
            self.minor <= 1 && self.flags == 0,
            "Unsupported binary version or flags"
        );
        ensure!(
            payload.len() <= admitted_payload_limit(self.fourcc, self.minor, self.flags, payload)
                && payload.len() == self.payload_len as usize,
            "Invalid payload length"
        );
        let mut bytes = Vec::with_capacity(HEADER_SIZE + payload.len());
        bytes.extend(self.fourcc);
        bytes.extend(self.minor.to_le_bytes());
        bytes.extend(self.flags.to_le_bytes());
        bytes.extend(self.blob_id.to_le_bytes());
        bytes.extend(self.entity_idx.to_le_bytes());
        bytes.extend(self.payload_len.to_le_bytes());
        bytes.extend(payload);
        Ok(bytes)
    }
}

fn admitted_payload_limit(fourcc: [u8; 4], minor: u16, flags: u16, payload: &[u8]) -> usize {
    if fourcc == *b"VOLM" && flags == 0 && volumes::large_f16_payload(payload, minor) {
        volumes::MAX_F16_PAYLOAD
    } else {
        MAX_PAYLOAD
    }
}

#[derive(Debug, Clone, Copy, Serialize, Deserialize, PartialEq)]
pub struct Point {
    pub position: [f32; 3],
    pub rgba: [u8; 4],
}

#[derive(Debug, Clone, PartialEq)]
pub struct PointTile {
    pub min: [f32; 3],
    pub max: [f32; 3],
    pub scale: [f32; 3],
    pub radius: f32,
    pub points: Vec<Point>,
}
impl PointTile {
    pub fn encode(points: &[Point], radius: f32) -> Result<Vec<u8>> {
        ensure!(
            !points.is_empty() && points.len() <= MAX_TILE_POINTS,
            "Point tile size must be 1..=16384"
        );
        ensure!(
            radius.is_finite() && radius > 0.0,
            "Uniform radius must be finite and positive"
        );
        let mut min = [f32::INFINITY; 3];
        let mut max = [f32::NEG_INFINITY; 3];
        for point in points {
            for axis in 0..3 {
                let value = point.position[axis];
                ensure!(value.is_finite(), "Non-finite point coordinate");
                min[axis] = min[axis].min(value);
                max[axis] = max[axis].max(value);
            }
        }
        let scale: [f32; 3] = std::array::from_fn(|axis| (max[axis] - min[axis]) / 65535.0);
        ensure!(scale.iter().all(|v| v.is_finite()), "Point bounds overflow");
        let mut bytes = Vec::with_capacity(48 + points.len() * 12);
        for vector in [min, max, scale] {
            for value in vector {
                bytes.extend(value.to_le_bytes());
            }
        }
        bytes.extend((points.len() as u32).to_le_bytes());
        bytes.extend(1_u32.to_le_bytes());
        bytes.extend(radius.to_le_bytes());
        for point in points {
            for axis in 0..3 {
                let quantized = if scale[axis] == 0.0 {
                    0
                } else {
                    ((point.position[axis] - min[axis]) / scale[axis])
                        .round()
                        .clamp(0.0, 65535.0) as u16
                };
                bytes.extend(quantized.to_le_bytes());
            }
            bytes.extend(0_u16.to_le_bytes());
        }
        for point in points {
            bytes.extend(point.rgba);
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() >= 48, "Truncated PNTS tile");
        let float =
            |offset: usize| f32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap());
        let min = std::array::from_fn(|axis| float(axis * 4));
        let max = std::array::from_fn(|axis| float(12 + axis * 4));
        let scale = std::array::from_fn(|axis| float(24 + axis * 4));
        let count = u32::from_le_bytes(bytes[36..40].try_into()?) as usize;
        let flags = u32::from_le_bytes(bytes[40..44].try_into()?);
        let radius = float(44);
        ensure!(
            count > 0 && count <= MAX_TILE_POINTS,
            "Invalid PNTS point count"
        );
        ensure!(
            flags == 1,
            "This checkpoint supports per-point colour and uniform world radius only"
        );
        ensure!(
            bytes.len() == 48 + count * 12,
            "PNTS record length mismatch"
        );
        ensure!(radius.is_finite() && radius > 0.0, "Invalid PNTS radius");
        for axis in 0..3 {
            ensure!(
                min[axis].is_finite()
                    && max[axis].is_finite()
                    && scale[axis].is_finite()
                    && min[axis] <= max[axis]
                    && scale[axis] >= 0.0,
                "Invalid PNTS bounds"
            );
        }
        let mut points = Vec::with_capacity(count);
        for index in 0..count {
            let position = std::array::from_fn(|axis| {
                let offset = 48 + index * 8 + axis * 2;
                min[axis]
                    + u16::from_le_bytes(bytes[offset..offset + 2].try_into().unwrap()) as f32
                        * scale[axis]
            });
            let offset = 48 + count * 8 + index * 4;
            points.push(Point {
                position,
                rgba: bytes[offset..offset + 4].try_into()?,
            });
        }
        Ok(Self {
            min,
            max,
            scale,
            radius,
            points,
        })
    }
}

/// Content-addressed payload identity; entity ownership remains in the frame header.
pub fn blob_id(fourcc: [u8; 4], payload: &[u8]) -> u64 {
    let mut hash = blake3::Hasher::new();
    hash.update(&fourcc);
    hash.update(payload);
    u64::from_le_bytes(hash.finalize().as_bytes()[..8].try_into().unwrap())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_shared_golden_frame() -> Result<()> {
        let golden: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/points.json"))?;
        let hex = golden["frame_hex"].as_str().unwrap();
        let frame: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        let header = Header::decode(&frame)?;
        assert_eq!(
            header.blob_id.to_string(),
            golden["blob_id"].as_str().unwrap()
        );
        assert_eq!(header.entity_idx, 7);
        let tile = PointTile::decode(&frame[24..])?;
        assert_eq!(
            tile.points[0],
            Point {
                position: [-1.0, 4.0, 0.0],
                rgba: [255, 0, 1, 255]
            }
        );
        assert_eq!(
            tile.points[1],
            Point {
                position: [2.0, 4.0, 10.0],
                rgba: [0, 255, 2, 255]
            }
        );
        assert_eq!(PointTile::encode(&tile.points, 0.01)?, frame[24..]);
        Ok(())
    }
    #[test]
    fn quantization_preserves_bounds_colours_and_degenerate_axes() -> Result<()> {
        let points = [
            Point {
                position: [-1.0, 4.0, 0.0],
                rgba: [255, 0, 1, 255],
            },
            Point {
                position: [2.0, 4.0, 10.0],
                rgba: [0, 255, 2, 255],
            },
        ];
        let payload = PointTile::encode(&points, 0.01)?;
        let tile = PointTile::decode(&payload)?;
        assert_eq!(tile.points, points);
        let frame = Header {
            fourcc: *b"PNTS",
            minor: 0,
            flags: 0,
            blob_id: blob_id(*b"PNTS", &payload),
            entity_idx: 7,
            payload_len: payload.len() as u32,
        }
        .encode(&payload)?;
        assert_eq!(Header::decode(&frame)?.entity_idx, 7);
        for count in 0..frame.len() {
            assert!(Header::decode(&frame[..count]).is_err());
        }
        Ok(())
    }
    #[test]
    fn malformed_tiles_and_nonfinite_points_fail() {
        assert!(PointTile::decode(&[0; 48]).is_err());
        assert!(
            PointTile::encode(
                &[Point {
                    position: [f32::NAN, 0.0, 0.0],
                    rgba: [0; 4]
                }],
                1.0
            )
            .is_err()
        );
        assert!(PointTile::encode(&[], 1.0).is_err());
    }
}

pub mod splats;
