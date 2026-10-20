//! MESH subset: indexed triangles with finite positions and RGBA8 per vertex.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};

#[derive(Clone, Debug, PartialEq)]
pub struct MeshTile {
    pub positions: Vec<[f32; 3]>,
    pub colours: Vec<[u8; 4]>,
    pub indices: Vec<u32>,
}
impl MeshTile {
    pub fn encode(&self) -> Result<Vec<u8>> {
        ensure!(
            !self.positions.is_empty()
                && self.positions.len() == self.colours.len()
                && !self.indices.is_empty()
                && self.indices.len().is_multiple_of(3),
            "Invalid MESH counts"
        );
        ensure!(
            self.positions.iter().flatten().all(|v| v.is_finite())
                && self
                    .indices
                    .iter()
                    .all(|i| (*i as usize) < self.positions.len()),
            "Invalid MESH position or index"
        );
        let size = 8 + self.positions.len() * 16 + self.indices.len() * 4;
        ensure!(size <= MAX_PAYLOAD, "MESH exceeds payload limit");
        let mut bytes = Vec::with_capacity(size);
        bytes.extend((self.positions.len() as u32).to_le_bytes());
        bytes.extend((self.indices.len() as u32).to_le_bytes());
        for v in self.positions.iter().flatten() {
            bytes.extend(v.to_le_bytes());
        }
        for colour in &self.colours {
            bytes.extend(colour);
        }
        for index in &self.indices {
            bytes.extend(index.to_le_bytes());
        }
        Ok(bytes)
    }
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        ensure!(
            bytes.len() >= 8 && bytes.len() <= MAX_PAYLOAD,
            "Truncated MESH"
        );
        let uint = |offset| u32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap());
        let vertices = uint(0) as usize;
        let indices = uint(4) as usize;
        ensure!(
            vertices > 0
                && indices > 0
                && indices.is_multiple_of(3)
                && 8 + vertices as u64 * 16 + indices as u64 * 4 == bytes.len() as u64,
            "Invalid MESH counts or length"
        );
        let colours = 8 + vertices * 12;
        let offsets = colours + vertices * 4;
        let tile = Self {
            positions: (0..vertices)
                .map(|i| {
                    std::array::from_fn(|a| {
                        f32::from_le_bytes(
                            bytes[8 + i * 12 + a * 4..12 + i * 12 + a * 4]
                                .try_into()
                                .unwrap(),
                        )
                    })
                })
                .collect(),
            colours: (0..vertices)
                .map(|i| {
                    bytes[colours + i * 4..colours + i * 4 + 4]
                        .try_into()
                        .unwrap()
                })
                .collect(),
            indices: (0..indices).map(|i| uint(offsets + i * 4)).collect(),
        };
        ensure!(
            tile.positions.iter().flatten().all(|v| v.is_finite())
                && tile.indices.iter().all(|i| (*i as usize) < vertices),
            "Invalid MESH position or index"
        );
        Ok(tile)
    }

    /// Deterministic triangle subsampling, compacting vertices without changing winding.
    /// This is a bounded preview reduction, not a topology-preserving simplifier.
    pub fn reduced(&self, triangles: usize) -> Self {
        let source = self.indices.len() / 3;
        if triangles >= source {
            return self.clone();
        }
        let mut output = Self {
            positions: Vec::new(),
            colours: Vec::new(),
            indices: Vec::new(),
        };
        let mut remap = std::collections::HashMap::new();
        for i in 0..triangles {
            for old in &self.indices[(i * source / triangles) * 3..(i * source / triangles) * 3 + 3]
            {
                let next = remap.len() as u32;
                let index = *remap.entry(*old).or_insert_with(|| {
                    output.positions.push(self.positions[*old as usize]);
                    output.colours.push(self.colours[*old as usize]);
                    next
                });
                output.indices.push(index);
            }
        }
        output
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn shared_golden_and_invalid_meshes() -> Result<()> {
        let golden: serde_json::Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/meshes.json"))?;
        let hex = golden["frame_hex"].as_str().unwrap();
        let frame: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        assert_eq!(crate::Header::decode(&frame)?.fourcc, *b"MESH");
        let tile = MeshTile::decode(&frame[24..])?;
        assert_eq!(tile.positions[1], [2., 0., 0.]);
        assert_eq!(tile.colours[2], [0, 0, 255, 128]);
        assert_eq!(tile.indices, [0, 1, 2, 0, 2, 3]);
        assert_eq!(tile.encode()?, frame[24..]);
        for length in 0..frame.len() - 24 {
            assert!(MeshTile::decode(&frame[24..24 + length]).is_err());
        }
        let mut bad = frame[24..].to_vec();
        bad[72..76].copy_from_slice(&4_u32.to_le_bytes());
        assert!(MeshTile::decode(&bad).is_err());
        bad = frame[24..].to_vec();
        bad[8..12].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(MeshTile::decode(&bad).is_err());
        let reduced = tile.reduced(1);
        assert_eq!(reduced.indices, [0, 1, 2]);
        assert_eq!(reduced.colours, tile.colours[..3]);
        assert_eq!(reduced.encode()?, tile.reduced(1).encode()?);
        Ok(())
    }
}
