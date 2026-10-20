//! MESH subset: indexed triangles with finite positions and RGBA8 per vertex.
use crate::MAX_PAYLOAD;
use anyhow::{Result, ensure};

#[derive(Clone, Debug, PartialEq)]
pub struct MeshTile {
    pub positions: Vec<[f32; 3]>,
    pub colours: Vec<[u8; 4]>,
    pub indices: Vec<u32>,
    pub texcoords: Vec<[f32; 2]>,
    pub normals: Vec<[f32; 3]>,
    /// Straight-alpha sRGB material factor, multiplied in linear space at display.
    pub albedo_factor: [u8; 4],
    /// 0 or 1 = double sided, 2 = front, 3 = back (Rerun CCW convention).
    pub face_mode: u8,
    pub texture: Option<crate::images::ImageTile>,
}
impl Default for MeshTile {
    fn default() -> Self {
        Self {
            positions: Vec::new(),
            colours: Vec::new(),
            indices: Vec::new(),
            texcoords: Vec::new(),
            normals: Vec::new(),
            albedo_factor: [255; 4],
            face_mode: 1,
            texture: None,
        }
    }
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
            albedo_factor: [255; 4],
            ..Self::default()
        };
        ensure!(
            tile.positions.iter().flatten().all(|v| v.is_finite())
                && tile.indices.iter().all(|i| (*i as usize) < vertices),
            "Invalid MESH position or index"
        );
        Ok(tile)
    }

    /// Minor 1: legacy prefix and arrays, followed by a 20-byte material header,
    /// optional float2 UVs then float3 normals. Bits 0/1/2 mean UV/normal/texture.
    /// Material header = flags:u32, texture_blob_id:u64, factor:RGBA8, face:u8, reserved[3].
    pub fn encode_minor1(&self, texture_blob_id: u64) -> Result<Vec<u8>> {
        let mut bytes = self.encode()?;
        let n = self.positions.len();
        ensure!(
            self.texcoords.is_empty() || self.texcoords.len() == n,
            "MESH UV cardinality mismatch"
        );
        ensure!(
            self.normals.is_empty() || self.normals.len() == n,
            "MESH normal cardinality mismatch"
        );
        ensure!(
            self.texcoords
                .iter()
                .flatten()
                .chain(self.normals.iter().flatten())
                .all(|x| x.is_finite()),
            "Non-finite MESH attributes"
        );
        ensure!(self.face_mode <= 3, "Invalid MESH face mode");
        ensure!(
            texture_blob_id == 0 || !self.texcoords.is_empty(),
            "MESH texture requires UVs"
        );
        let flags = u32::from(!self.texcoords.is_empty())
            | (u32::from(!self.normals.is_empty()) << 1)
            | (u32::from(texture_blob_id != 0) << 2);
        bytes.extend(flags.to_le_bytes());
        bytes.extend(texture_blob_id.to_le_bytes());
        bytes.extend(self.albedo_factor);
        bytes.extend([self.face_mode.max(1), 0, 0, 0]);
        for value in self
            .texcoords
            .iter()
            .flatten()
            .chain(self.normals.iter().flatten())
        {
            bytes.extend(value.to_le_bytes());
        }
        ensure!(bytes.len() <= MAX_PAYLOAD, "MESH exceeds payload limit");
        Ok(bytes)
    }
    pub fn decode_minor1(bytes: &[u8]) -> Result<(Self, u64)> {
        ensure!(
            bytes.len() >= 28 && bytes.len() <= MAX_PAYLOAD,
            "Truncated MESH material"
        );
        let uint = |o| u32::from_le_bytes(bytes[o..o + 4].try_into().unwrap()) as usize;
        let n = uint(0);
        let base = 8_u64 + n as u64 * 16 + uint(4) as u64 * 4;
        ensure!(base + 20 <= bytes.len() as u64, "Truncated MESH material");
        let base = base as usize;
        let flags = uint(base);
        ensure!(
            flags & !7 == 0 && bytes[base + 17..base + 20] == [0; 3],
            "Invalid MESH flags/reserved bytes"
        );
        let id = u64::from_le_bytes(bytes[base + 4..base + 12].try_into()?);
        ensure!(
            (id != 0) == (flags & 4 != 0),
            "Invalid MESH texture reference"
        );
        let expected = base as u64
            + 20
            + n as u64 * (if flags & 1 != 0 { 8 } else { 0 } + if flags & 2 != 0 { 12 } else { 0 });
        ensure!(
            expected == bytes.len() as u64,
            "Invalid MESH attribute length"
        );
        let mut tile = Self::decode(&bytes[..base])?;
        tile.albedo_factor = bytes[base + 12..base + 16].try_into()?;
        tile.face_mode = bytes[base + 16];
        ensure!((1..=3).contains(&tile.face_mode), "Invalid MESH face mode");
        let mut offset = base + 20;
        let mut next = || {
            let value = f32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap());
            offset += 4;
            value
        };
        if flags & 1 != 0 {
            tile.texcoords = (0..n).map(|_| [next(), next()]).collect();
        }
        if flags & 2 != 0 {
            tile.normals = (0..n).map(|_| [next(), next(), next()]).collect();
        }
        tile.encode_minor1(id)?;
        Ok((tile, id))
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
            albedo_factor: self.albedo_factor,
            face_mode: self.face_mode,
            texture: self.texture.clone(),
            ..Self::default()
        };
        let mut remap = std::collections::HashMap::new();
        for i in 0..triangles {
            for old in &self.indices[(i * source / triangles) * 3..(i * source / triangles) * 3 + 3]
            {
                let next = remap.len() as u32;
                let index = *remap.entry(*old).or_insert_with(|| {
                    output.positions.push(self.positions[*old as usize]);
                    output.colours.push(self.colours[*old as usize]);
                    if !self.texcoords.is_empty() {
                        output.texcoords.push(self.texcoords[*old as usize]);
                    }
                    if !self.normals.is_empty() {
                        output.normals.push(self.normals[*old as usize]);
                    }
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
    fn minor1_independent_golden_and_malformed_attributes() -> Result<()> {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/meshes-minor1.json"
        ))?;
        let hex = fixture["frame_hex"].as_str().unwrap();
        let frame: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        let bytes = &frame[24..];
        let (tile, id) = MeshTile::decode_minor1(bytes)?;
        assert_eq!(id, 18446744073709551599);
        assert_eq!(tile.texcoords, [[0., 0.], [1., 0.], [1., 1.], [0., 1.]]);
        assert_eq!(tile.normals, [[0., 1., 0.]; 4]);
        assert_eq!(tile.face_mode, 2);
        assert_eq!(tile.albedo_factor, [128, 255, 64, 128]);
        assert_eq!(tile.encode_minor1(id)?, bytes);
        for length in 0..bytes.len() {
            assert!(MeshTile::decode_minor1(&bytes[..length]).is_err());
        }
        for (offset, value) in [(96, 8), (96, 3), (113, 1), (112, 4)] {
            let mut bad = bytes.to_vec();
            bad[offset] = value;
            assert!(MeshTile::decode_minor1(&bad).is_err(), "offset {offset}");
        }
        let mut bad = bytes.to_vec();
        bad[116..120].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(MeshTile::decode_minor1(&bad).is_err());
        let reduced = tile.reduced(1);
        assert_eq!(reduced.texcoords.len(), 3);
        assert_eq!(reduced.normals.len(), 3);
        assert_eq!(reduced.face_mode, 2);
        Ok(())
    }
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
