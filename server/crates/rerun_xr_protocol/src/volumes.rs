//! VOLM: legacy normalized R16 and negotiated raw F16, [z,y,x] row-major.
//! The36-byte prefix and every legacy texel remain byte-for-byte stable.
use anyhow::{Result, ensure};
pub const MAX_VOLUME_VOXELS: usize = 16_777_216;
/// Package-only opt-in ceiling for original raw F16 volumes. Ordinary profiles stay16M.
pub const MAX_F16_VOLUME_VOXELS: usize = 64 * 1024 * 1024;
pub const MAX_F16_PAYLOAD: usize = VALUES_OFFSET + MAX_F16_VOLUME_VOXELS * 2;
pub fn maximum_voxels(format: u8, minor: u16) -> usize {
    if format == FORMAT_F16 && minor == 1 {
        MAX_F16_VOLUME_VOXELS
    } else {
        MAX_VOLUME_VOXELS
    }
}
/// Validate the large canonical exception before header/frame allocation. Other types
/// and compressed wire envelopes retain the existing64MiB ceiling.
pub fn large_f16_payload(bytes: &[u8], minor: u16) -> bool {
    if minor != 1 || bytes.len() < VALUES_OFFSET || bytes[6] != FORMAT_F16 {
        return false;
    }
    let count = (0..3).try_fold(1usize, |n, axis| {
        let edge = u16::from_le_bytes([bytes[axis * 2], bytes[axis * 2 + 1]]) as usize;
        if edge == 0 { None } else { n.checked_mul(edge) }
    });
    count.is_some_and(|n| {
        n <= MAX_F16_VOLUME_VOXELS && bytes.len() == (VALUES_OFFSET + n * 2).next_multiple_of(4)
    })
}
pub const VALUES_OFFSET: usize = 36;
pub const FORMAT_R16: u8 = 1;
pub const FORMAT_F16: u8 = 2;
#[derive(Clone, Debug, PartialEq)]
pub struct VolumeTile {
    pub dimensions: [u16; 3],
    pub format: u8,
    pub colormap: u8,
    pub voxel_size: [f32; 3],
    pub value_range: [f32; 2],
    pub gamma: f32,
    pub optical_density: f32,
    /// Raw bits: normalized U16 forformat1; original IEEE754 binary16 forformat2.
    pub values: Vec<u16>,
}
impl VolumeTile {
    pub fn count(&self) -> usize {
        self.dimensions
            .iter()
            .try_fold(1usize, |n, v| n.checked_mul(usize::from(*v)))
            .unwrap_or(usize::MAX)
    }
    fn validate(&self, minor: u16) -> Result<()> {
        ensure!(minor <= 1, "Unsupported VOLM minor");
        ensure!(
            self.format == FORMAT_R16 || (minor == 1 && self.format == FORMAT_F16),
            "VOLM rawF16 requires negotiated minor1"
        );
        ensure!(
            !self.dimensions.contains(&0)
                && self.count() <= maximum_voxels(self.format, minor)
                && self.values.len() == self.count(),
            "Invalid VOLM dimensions/texel count"
        );
        ensure!(
            self.voxel_size.iter().all(|v| v.is_finite() && *v > 0.),
            "Invalid VOLM voxel size"
        );
        ensure!(
            self.value_range.iter().all(|v| v.is_finite())
                && (self.format == FORMAT_F16 || self.value_range[0] < self.value_range[1]),
            "Invalid VOLM value range"
        );
        ensure!(
            self.gamma.is_finite()
                && self.gamma > 0.
                && self.optical_density.is_finite()
                && self.optical_density >= 0.,
            "Invalid VOLM transfer parameters"
        );
        ensure!((1..=12).contains(&self.colormap), "Invalid VOLM colormap");
        Ok(())
    }
    pub fn encode(&self) -> Result<Vec<u8>> {
        self.encode_minor(0)
    }
    pub fn encode_minor(&self, minor: u16) -> Result<Vec<u8>> {
        self.validate(minor)?;
        let mut bytes = Vec::with_capacity((VALUES_OFFSET + self.count() * 2).next_multiple_of(4));
        for value in self.dimensions {
            bytes.extend(value.to_le_bytes());
        }
        bytes.extend([self.format, self.colormap]);
        for value in self
            .voxel_size
            .into_iter()
            .chain(self.value_range)
            .chain([self.gamma, self.optical_density])
        {
            bytes.extend(value.to_le_bytes());
        }
        for value in &self.values {
            bytes.extend(value.to_le_bytes());
        }
        bytes.resize(bytes.len().next_multiple_of(4), 0);
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        Self::decode_minor(bytes, 0)
    }
    pub fn decode_minor(bytes: &[u8], minor: u16) -> Result<Self> {
        ensure!(bytes.len() >= VALUES_OFFSET, "Truncated VOLM prefix");
        let dimensions = std::array::from_fn(|i| {
            u16::from_le_bytes(bytes[i * 2..i * 2 + 2].try_into().unwrap())
        });
        let count = dimensions
            .iter()
            .try_fold(1usize, |n, v| n.checked_mul(usize::from(*v)))
            .ok_or_else(|| anyhow::anyhow!("VOLM dimensions overflow"))?;
        ensure!(
            count > 0 && count <= maximum_voxels(bytes[6], minor),
            "VOLM voxel count exceeds limit"
        );
        let end = VALUES_OFFSET + count * 2;
        ensure!(
            bytes.len() == end.next_multiple_of(4) && bytes[end..].iter().all(|v| *v == 0),
            "Invalid VOLM length/padding"
        );
        let float = |at| f32::from_le_bytes(bytes[at..at + 4].try_into().unwrap());
        let tile = Self {
            dimensions,
            format: bytes[6],
            colormap: bytes[7],
            voxel_size: std::array::from_fn(|i| float(8 + i * 4)),
            value_range: [float(20), float(24)],
            gamma: float(28),
            optical_density: float(32),
            values: bytes[VALUES_OFFSET..end]
                .chunks_exact(2)
                .map(|v| u16::from_le_bytes(v.try_into().unwrap()))
                .collect(),
        };
        tile.validate(minor)?;
        Ok(tile)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn hex(s: &str) -> Vec<u8> {
        (0..s.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&s[i..i + 2], 16).unwrap())
            .collect()
    }
    #[test]
    fn independent_wire_goldens_and_minor0_preservation() {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/volumes/golden.json"
        ))
        .unwrap();
        for case in fixture["cases"].as_array().unwrap() {
            let payload = hex(case["payload_hex"].as_str().unwrap());
            let minor = case["minor"].as_u64().unwrap() as u16;
            let tile = VolumeTile::decode_minor(&payload, minor).unwrap();
            assert_eq!(tile.encode_minor(minor).unwrap(), payload);
            assert_eq!(
                tile.values,
                case["values_bits"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .map(|v| v.as_u64().unwrap() as u16)
                    .collect::<Vec<_>>()
            );
            if minor == 1 {
                assert!(VolumeTile::decode(&payload).is_err());
            } else {
                assert_eq!(tile.encode().unwrap(), payload);
            }
            for end in 0..payload.len() {
                assert!(VolumeTile::decode_minor(&payload[..end], minor).is_err());
            }
        }
    }
    #[test]
    fn invalid_dimensions_parameters_formats_and_padding_rejected() {
        let base = VolumeTile {
            dimensions: [1, 1, 1],
            format: 1,
            colormap: 5,
            voxel_size: [1.; 3],
            value_range: [0., 1.],
            gamma: 3.,
            optical_density: 1.,
            values: vec![1],
        }
        .encode()
        .unwrap();
        for (offset, value) in [(0, 0), (6, 0), (6, 3), (7, 0), (7, 13), (38, 1)] {
            let mut bad = base.clone();
            bad[offset] = value;
            assert!(VolumeTile::decode(&bad).is_err(), "offset{offset}");
        }
        for offset in [8, 12, 16, 20, 24, 28, 32] {
            let mut bad = base.clone();
            bad[offset..offset + 4].copy_from_slice(&f32::NAN.to_le_bytes());
            assert!(VolumeTile::decode(&bad).is_err());
        }
        let mut overflow = base;
        overflow[..6].fill(255);
        assert!(VolumeTile::decode(&overflow).is_err());
    }
    #[test]
    fn raw_f16_preserves_equal_and_descending_pinned_ranges() {
        for range in [[0.5, 0.5], [1., 0.]] {
            let tile = VolumeTile {
                dimensions: [1; 3],
                format: FORMAT_F16,
                colormap: 1,
                voxel_size: [1.; 3],
                value_range: range,
                gamma: 1.,
                optical_density: 1.,
                values: vec![0x3800],
            };
            let encoded = tile.encode_minor(1).unwrap();
            assert_eq!(
                VolumeTile::decode_minor(&encoded, 1).unwrap().value_range,
                range
            );
            let legacy = VolumeTile {
                format: FORMAT_R16,
                ..tile
            };
            assert!(legacy.encode().is_err());
        }
    }
    #[test]
    fn full_mri_raw_f16_keeps_bits_and_large_header_is_type_specific() {
        let tile = VolumeTile {
            dimensions: [512, 512, 212],
            format: FORMAT_F16,
            colormap: 1,
            voxel_size: [1.; 3],
            value_range: [0., 1.],
            gamma: 1.,
            optical_density: 0.5,
            values: vec![0x3c00; 512 * 512 * 212],
        };
        let payload = tile.encode_minor(1).unwrap();
        assert_eq!(payload.len(), VALUES_OFFSET + 111_149_056);
        let decoded = VolumeTile::decode_minor(&payload, 1).unwrap();
        assert_eq!(decoded.dimensions, [512, 512, 212]);
        assert_eq!(decoded.values.first(), Some(&0x3c00));
        assert_eq!(decoded.values.last(), Some(&0x3c00));
        drop(decoded);
        drop(tile);
        let header = crate::Header {
            fourcc: *b"VOLM",
            minor: 1,
            flags: 0,
            blob_id: 1,
            entity_idx: 0,
            payload_len: payload.len() as u32,
        };
        let mut frame = header.encode(&payload).unwrap();
        assert_eq!(crate::Header::decode(&frame).unwrap(), header);
        frame[..4].copy_from_slice(b"MESH");
        assert!(crate::Header::decode(&frame).is_err());
        frame[..4].copy_from_slice(b"VOLM");
        frame[4] = 0;
        assert!(crate::Header::decode(&frame).is_err());
        frame[4] = 1;
        frame[6] = 1;
        assert!(crate::Header::decode_wire(&frame).is_err());
        frame[6] = 0;
        frame[crate::HEADER_SIZE + 6] = FORMAT_R16;
        assert!(crate::Header::decode(&frame).is_err());
        assert!(VolumeTile::decode_minor(&frame[crate::HEADER_SIZE..], 1).is_err());
    }
    #[test]
    fn legacy_and_raw_dimension_ceilings_remain_distinct() {
        assert_eq!(maximum_voxels(FORMAT_R16, 1), MAX_VOLUME_VOXELS);
        assert_eq!(maximum_voxels(FORMAT_F16, 0), MAX_VOLUME_VOXELS);
        assert_eq!(maximum_voxels(FORMAT_F16, 1), MAX_F16_VOLUME_VOXELS);
        let mut prefix = vec![0; VALUES_OFFSET];
        prefix[..6].copy_from_slice(&[1, 2, 1, 2, 1, 2]);
        prefix[6] = FORMAT_F16;
        assert!(!large_f16_payload(&prefix, 1));
        assert!(VolumeTile::decode_minor(&prefix, 1).is_err());
    }
}
