//! Paged normalized component rows. Original row IDs, equal-time records and float bits survive export.
//! This is an indexed component stream, not an Arrow database or a pre-rendered plot window.
use crate::{
    MAX_JSON, PACK_BYTES, PackageWriter,
    index::{self, Kind},
    json_bytes,
};
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};

pub const STRIDE: usize = 40;
pub const MAX_CELLS: usize = 1_000_000;

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Encoding {
    F64,
    F64Tensor,
    F32,
    U32,
    Rgba8,
    U8,
    Bool,
    Utf8,
    Utf8Text,
}
impl Encoding {
    /// Count-prefixed little-endian vectors; floats retain IEEE bits including NaN/gap values.
    pub fn validate(self, bytes: &[u8]) -> Result<usize> {
        ensure!(
            (4..=PACK_BYTES).contains(&bytes.len()),
            "Invalid component row size"
        );
        let count = u32::from_le_bytes(bytes[..4].try_into()?) as usize;
        ensure!(count <= MAX_CELLS, "Component row exceeds cell admission");
        if self == Self::F64Tensor {
            ensure!(
                bytes.len() == 8 + count * 8,
                "Tensor component vector length mismatch"
            );
            let present = u32::from_le_bytes(bytes[4..8].try_into()?);
            ensure!(
                present <= 1 && (present == 1 || count == 0),
                "Invalid tensor component presence"
            );
            return Ok(count);
        }
        let width = match self {
            Self::F64 | Self::F64Tensor => 8,
            Self::F32 | Self::U32 | Self::Rgba8 => 4,
            Self::U8 | Self::Bool => 1,
            Self::Utf8 | Self::Utf8Text => 0,
        };
        if width != 0 {
            ensure!(
                bytes.len() == 4 + count * width,
                "Component vector length mismatch"
            );
            if self == Self::Bool {
                ensure!(
                    bytes[4..].iter().all(|v| *v <= 1),
                    "Invalid component boolean"
                );
            }
        } else {
            let mut cursor = 4usize;
            for _ in 0..count {
                ensure!(cursor + 4 <= bytes.len(), "Truncated component string");
                let length = u32::from_le_bytes(bytes[cursor..cursor + 4].try_into()?) as usize;
                cursor += 4;
                ensure!(
                    length
                        <= if self == Self::Utf8 {
                            4096
                        } else {
                            PACK_BYTES - 8
                        }
                        && length <= bytes.len() - cursor,
                    "Component string exceeds bound"
                );
                std::str::from_utf8(&bytes[cursor..cursor + length])?;
                cursor += length;
            }
            ensure!(cursor == bytes.len(), "Trailing component string data");
        }
        Ok(count)
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
pub struct RowKey {
    pub time: i64,
    pub row_id: u128,
}
#[derive(Clone, Copy, Debug)]
pub struct RowRecord {
    pub key: RowKey,
    pub file_id: u32,
    pub length: u32,
    pub offset: u64,
}
impl RowRecord {
    pub fn write(self, bytes: &mut Vec<u8>) {
        bytes.extend(self.key.time.to_le_bytes());
        bytes.extend(self.key.row_id.to_le_bytes());
        bytes.extend(self.file_id.to_le_bytes());
        bytes.extend(self.length.to_le_bytes());
        bytes.extend(self.offset.to_le_bytes());
    }
    pub fn read(bytes: &[u8]) -> Result<Self> {
        ensure!(bytes.len() == STRIDE, "Invalid component index record");
        let length = u32::from_le_bytes(bytes[28..32].try_into()?);
        ensure!(
            (4..=PACK_BYTES as u32).contains(&length),
            "Invalid indexed component row length"
        );
        Ok(Self {
            key: RowKey {
                time: i64::from_le_bytes(bytes[..8].try_into()?),
                row_id: u128::from_le_bytes(bytes[8..24].try_into()?),
            },
            file_id: u32::from_le_bytes(bytes[24..28].try_into()?),
            length,
            offset: u64::from_le_bytes(bytes[32..40].try_into()?),
        })
    }
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Key {
    pub time: String,
    pub row_id: String,
}
impl From<RowKey> for Key {
    fn from(key: RowKey) -> Self {
        Self {
            time: key.time.to_string(),
            row_id: format!("{:032x}", key.row_id),
        }
    }
}
impl Key {
    pub fn read(&self) -> Result<RowKey> {
        ensure!(
            self.row_id.len() == 32
                && self
                    .row_id
                    .bytes()
                    .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b)),
            "Invalid original row ID"
        );
        Ok(RowKey {
            time: self.time.parse()?,
            row_id: u128::from_str_radix(&self.row_id, 16)?,
        })
    }
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Page {
    pub file_id: u32,
    pub first: Key,
    pub last: Key,
    pub count: u32,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Directory {
    pub timeline_id: String,
    pub entity_idx: u32,
    pub component: String,
    pub encoding: Encoding,
    pub row_count: u64,
    pub pages: Vec<Page>,
}
impl Directory {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            !self.timeline_id.is_empty()
                && self.timeline_id.len() <= 4096
                && !self.component.is_empty()
                && self.component.len() <= 4096,
            "Invalid normalized component identity"
        );
        ensure!(self.pages.len() <= 16384, "Too many component index pages");
        let mut last = None;
        let mut rows = 0u64;
        for page in &self.pages {
            let first = page.first.read()?;
            let end = page.last.read()?;
            ensure!(
                page.count > 0
                    && page.count as usize <= index::PAGE_BYTES / STRIDE
                    && first <= end
                    && last.is_none_or(|previous| previous < first),
                "Invalid normalized component page"
            );
            last = Some(end);
            rows = rows
                .checked_add(page.count as u64)
                .ok_or_else(|| anyhow::anyhow!("Component row count overflow"))?;
        }
        ensure!(rows == self.row_count, "Component directory count mismatch");
        Ok(())
    }
}

pub struct ComponentWriter<'a> {
    writer: &'a mut PackageWriter,
    prefix: String,
    directory: Directory,
    pack: Vec<u8>,
    pending: Vec<RowRecord>,
    previous: Option<RowKey>,
    packs: u32,
    failed: bool,
}
impl<'a> ComponentWriter<'a> {
    pub fn new(
        writer: &'a mut PackageWriter,
        stream_id: u32,
        timeline_id: String,
        entity_idx: u32,
        component: String,
        encoding: Encoding,
    ) -> Result<Self> {
        let directory = Directory {
            timeline_id,
            entity_idx,
            component,
            encoding,
            row_count: 0,
            pages: vec![],
        };
        directory.validate()?;
        Ok(Self {
            writer,
            prefix: format!("components/{stream_id:08}"),
            directory,
            pack: vec![],
            pending: vec![],
            previous: None,
            packs: 0,
            failed: false,
        })
    }
    pub fn append(&mut self, key: RowKey, payload: &[u8]) -> Result<()> {
        ensure!(!self.failed, "Component writer failed previously");
        let result = self.append_inner(key, payload);
        if result.is_err() {
            self.failed = true;
        }
        result
    }
    fn append_inner(&mut self, key: RowKey, payload: &[u8]) -> Result<()> {
        self.directory.encoding.validate(payload)?;
        ensure!(
            self.previous.is_none_or(|previous| previous < key),
            "Component rows must retain strict original (time, row ID) ordering"
        );
        if self.pack.len() + payload.len() > PACK_BYTES
            || self.pending.len() == index::PAGE_BYTES / STRIDE
        {
            self.flush()?;
        }
        self.pending.push(RowRecord {
            key,
            file_id: 0,
            length: payload.len() as u32,
            offset: self.pack.len() as u64,
        });
        self.pack.extend(payload);
        self.previous = Some(key);
        self.directory.row_count += 1;
        Ok(())
    }
    fn flush(&mut self) -> Result<()> {
        if self.pending.is_empty() {
            return Ok(());
        }
        ensure!(
            self.directory.pages.len() < 16384,
            "Too many normalized component pages"
        );
        let file_id = self.writer.write(
            &format!("{}/rows-{:06}.pack", self.prefix, self.packs),
            &self.pack,
        )?;
        self.packs += 1;
        let mut bytes = Vec::with_capacity(self.pending.len() * STRIDE);
        for record in &self.pending {
            RowRecord { file_id, ..*record }.write(&mut bytes);
        }
        let index_id = self.writer.write(
            &format!("{}/rows-{:06}.idx", self.prefix, self.directory.pages.len()),
            &index::encode(Kind::ComponentRows, &bytes)?,
        )?;
        self.directory.pages.push(Page {
            file_id: index_id,
            first: self.pending.first().unwrap().key.into(),
            last: self.pending.last().unwrap().key.into(),
            count: self.pending.len() as u32,
        });
        self.pack.clear();
        self.pending.clear();
        Ok(())
    }
    pub fn finish(mut self) -> Result<u32> {
        ensure!(!self.failed, "Component writer failed previously");
        self.flush()?;
        self.directory.validate()?;
        let bytes = json_bytes(&self.directory)?;
        ensure!(bytes.len() <= MAX_JSON, "Component directory exceeds bound");
        self.writer
            .write(&format!("{}/directory.json", self.prefix), &bytes)
    }
}

#[cfg(test)]
mod tensor_vector_contract {
    use super::*;
    #[test]
    fn python_tensor_vector_golden_keeps_original_keys_and_presence() -> Result<()> {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/tensor-vector-rows.json"
        ))?;
        let decode = |value: &str| -> Result<Vec<u8>> {
            ensure!(value.len().is_multiple_of(2), "Odd hex fixture");
            (0..value.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&value[i..i + 2], 16).map_err(Into::into))
                .collect()
        };
        let payload = decode(fixture["files"][0]["hex"].as_str().unwrap())?;
        let index_bytes = decode(fixture["files"][1]["hex"].as_str().unwrap())?;
        let records = index::decode(&index_bytes, Kind::ComponentRows)?;
        let records = records
            .chunks_exact(40)
            .map(RowRecord::read)
            .collect::<Result<Vec<_>>>()?;
        assert_eq!(records.len(), 3);
        for (record, count) in records.iter().zip([0, 0, 2]) {
            assert_eq!(
                Encoding::F64Tensor.validate(
                    &payload
                        [record.offset as usize..record.offset as usize + record.length as usize]
                )?,
                count
            );
        }
        assert_eq!(records[2].key.row_id, (1_u128 << 127) + 9);
        assert_eq!(&payload[4..8], &[0, 0, 0, 0]);
        assert_eq!(&payload[12..16], &[1, 0, 0, 0]);
        for bad in fixture["malformed_rows"].as_array().unwrap() {
            assert!(
                Encoding::F64Tensor
                    .validate(&decode(bad.as_str().unwrap())?)
                    .is_err()
            );
        }
        Ok(())
    }
    #[test]
    fn absent_empty_bits_and_malformed_presence_are_distinct() -> Result<()> {
        let absent = [0, 0, 0, 0, 0, 0, 0, 0];
        let empty = [0, 0, 0, 0, 1, 0, 0, 0];
        assert_eq!(Encoding::F64Tensor.validate(&absent)?, 0);
        assert_eq!(Encoding::F64Tensor.validate(&empty)?, 0);
        let mut values = vec![2, 0, 0, 0, 1, 0, 0, 0];
        values.extend(0x8000000000000000_u64.to_le_bytes());
        values.extend(0x7ff8000000000042_u64.to_le_bytes());
        assert_eq!(Encoding::F64Tensor.validate(&values)?, 2);
        for bad in [
            vec![0, 0, 0, 0],
            vec![0, 0, 0, 0, 2, 0, 0, 0],
            vec![1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            vec![0, 0, 0, 0, 1, 0, 0, 0, 0],
        ] {
            assert!(Encoding::F64Tensor.validate(&bad).is_err());
        }
        Ok(())
    }
}
