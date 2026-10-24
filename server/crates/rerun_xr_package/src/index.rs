//! Fixed-stride RXPK indexes, independent of native word size and struct layout.
use anyhow::{Result, ensure};

pub const HEADER_BYTES: usize = 32;
pub const PAGE_BYTES: usize = 1024 * 1024;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(u16)]
pub enum Kind {
    Blobs = 1,
    Transitions = 2,
    Checkpoints = 3,
    Steps = 4,
    Scalars = 5,
    ComponentRows = 6,
}
impl Kind {
    pub fn stride(self) -> usize {
        match self {
            Self::Blobs => 64,
            Self::Transitions | Self::Checkpoints => 32,
            Self::Steps => 8,
            Self::Scalars => 24,
            Self::ComponentRows => 40,
        }
    }
}

pub fn encode(kind: Kind, records: &[u8]) -> Result<Vec<u8>> {
    ensure!(
        records.len() <= PAGE_BYTES && records.len().is_multiple_of(kind.stride()),
        "Invalid index page length"
    );
    let mut output = Vec::with_capacity(HEADER_BYTES + records.len());
    output.extend(b"RXPK");
    output.extend(1_u16.to_le_bytes());
    output.extend((kind as u16).to_le_bytes());
    output.extend(32_u32.to_le_bytes());
    output.extend((kind.stride() as u32).to_le_bytes());
    output.extend((records.len() as u64 / kind.stride() as u64).to_le_bytes());
    output.extend(0_u64.to_le_bytes());
    output.extend(records);
    Ok(output)
}

pub fn decode(bytes: &[u8], expected: Kind) -> Result<&[u8]> {
    ensure!(
        (HEADER_BYTES..=HEADER_BYTES + PAGE_BYTES).contains(&bytes.len()),
        "Invalid index page size"
    );
    ensure!(&bytes[..4] == b"RXPK", "Invalid index magic");
    ensure!(
        u16::from_le_bytes(bytes[4..6].try_into()?) == 1,
        "Unsupported index major"
    );
    ensure!(
        u16::from_le_bytes(bytes[6..8].try_into()?) == expected as u16,
        "Unexpected index kind"
    );
    ensure!(
        u32::from_le_bytes(bytes[8..12].try_into()?) == 32,
        "Invalid index header size"
    );
    ensure!(
        u32::from_le_bytes(bytes[12..16].try_into()?) as usize == expected.stride(),
        "Invalid index stride"
    );
    ensure!(bytes[24..32] == [0; 8], "Nonzero index reserved field");
    let count = u64::from_le_bytes(bytes[16..24].try_into()?);
    let size = count
        .checked_mul(expected.stride() as u64)
        .and_then(|n| n.checked_add(32));
    ensure!(
        size == Some(bytes.len() as u64),
        "Index count/length mismatch"
    );
    Ok(&bytes[32..])
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct StateRecord {
    pub time: i64,
    /// Transition ordinal or first unapplied transition for a checkpoint.
    pub ordinal: u64,
    pub file_id: u32,
    pub length: u32,
    pub offset: u64,
}
impl StateRecord {
    pub fn write(&self, output: &mut Vec<u8>) {
        output.extend(self.time.to_le_bytes());
        output.extend(self.ordinal.to_le_bytes());
        output.extend(self.file_id.to_le_bytes());
        output.extend(self.length.to_le_bytes());
        output.extend(self.offset.to_le_bytes());
    }
    pub fn read(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() == 32, "Invalid state index record");
        ensure!(
            u32::from_le_bytes(bytes[20..24].try_into()?) as usize <= crate::MAX_JSON,
            "State record exceeds4MiB"
        );
        Ok(Self {
            time: i64::from_le_bytes(bytes[..8].try_into()?),
            ordinal: u64::from_le_bytes(bytes[8..16].try_into()?),
            file_id: u32::from_le_bytes(bytes[16..20].try_into()?),
            length: u32::from_le_bytes(bytes[20..24].try_into()?),
            offset: u64::from_le_bytes(bytes[24..32].try_into()?),
        })
    }
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct BlobRecord {
    pub id: u64,
    pub file_id: u32,
    pub length: u32,
    pub offset: u64,
    pub fourcc: [u8; 4],
    pub minor: u16,
    pub sha256: [u8; 32],
}
impl BlobRecord {
    pub fn write(&self, output: &mut Vec<u8>) {
        output.extend(self.id.to_le_bytes());
        output.extend(self.file_id.to_le_bytes());
        output.extend(self.length.to_le_bytes());
        output.extend(self.offset.to_le_bytes());
        output.extend(self.fourcc);
        output.extend(self.minor.to_le_bytes());
        output.extend(0_u16.to_le_bytes());
        output.extend(self.sha256);
    }
    pub fn read(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() == 64, "Invalid blob index record");
        ensure!(bytes[30..32] == [0, 0], "Nonzero blob reserved field");
        let length = u32::from_le_bytes(bytes[12..16].try_into()?);
        ensure!(
            (24..=crate::frame_limit(
                bytes[24..28].try_into()?,
                u16::from_le_bytes(bytes[28..30].try_into()?)
            ) as u32)
                .contains(&length),
            "Invalid blob frame length"
        );
        ensure!(
            u16::from_le_bytes(bytes[28..30].try_into()?) <= 1,
            "Unsupported blob minor"
        );
        Ok(Self {
            id: u64::from_le_bytes(bytes[..8].try_into()?),
            file_id: u32::from_le_bytes(bytes[8..12].try_into()?),
            length: u32::from_le_bytes(bytes[12..16].try_into()?),
            offset: u64::from_le_bytes(bytes[16..24].try_into()?),
            fourcc: bytes[24..28].try_into()?,
            minor: u16::from_le_bytes(bytes[28..30].try_into()?),
            sha256: bytes[32..64].try_into()?,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_layout_and_hostile_counts() -> Result<()> {
        let r = StateRecord {
            time: i64::MIN + 3,
            ordinal: u64::MAX,
            file_id: 7,
            length: 123,
            offset: u64::MAX - 123,
        };
        let mut records = vec![];
        r.write(&mut records);
        let bytes = encode(Kind::Checkpoints, &records)?;
        assert_eq!(StateRecord::read(decode(&bytes, Kind::Checkpoints)?)?, r);
        for n in 0..bytes.len() {
            assert!(decode(&bytes[..n], Kind::Checkpoints).is_err());
        }
        let mut invalid = bytes.clone();
        invalid[16..24].copy_from_slice(&u64::MAX.to_le_bytes());
        assert!(decode(&invalid, Kind::Checkpoints).is_err());
        assert!(decode(&bytes, Kind::Transitions).is_err());
        Ok(())
    }
}
