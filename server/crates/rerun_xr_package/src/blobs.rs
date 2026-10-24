//! Sorted blob packing. The exporter supplies an externally sorted stream, avoiding a recording-wide map.
use crate::{
    PACK_BYTES, PackageReader, PackageWriter, canonical_blob,
    index::{self, BlobRecord, Kind},
    json_bytes,
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct BlobPage {
    pub file_id: u32,
    pub first: String,
    pub last: String,
    pub count: u32,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct BlobDirectory {
    pub pages: Vec<BlobPage>,
}

pub struct BlobWriter<'a> {
    writer: &'a mut PackageWriter,
    pack: Vec<u8>,
    pack_number: usize,
    pending: Vec<BlobRecord>,
    index_records: Vec<u8>,
    first: Option<u64>,
    last_index: Option<u64>,
    last: Option<BlobRecord>,
    pages: Vec<BlobPage>,
}
impl<'a> BlobWriter<'a> {
    pub fn new(writer: &'a mut PackageWriter) -> Self {
        Self {
            writer,
            pack: vec![],
            pack_number: 0,
            pending: vec![],
            index_records: vec![],
            first: None,
            last_index: None,
            last: None,
            pages: vec![],
        }
    }
    /// Returns false for identical repeated content. Incompatible minor interpretations fail.
    pub fn append_sorted(&mut self, frame: &[u8]) -> Result<bool> {
        let bytes = canonical_blob(frame)?;
        let header = rerun_xr_protocol::Header::decode(&bytes)?;
        let digest: [u8; 32] = Sha256::digest(&bytes).into();
        if let Some(last) = &self.last {
            ensure!(
                header.blob_id >= last.id,
                "Blob input must be sorted by unsigned ID"
            );
            if header.blob_id == last.id {
                ensure!(
                    digest == last.sha256
                        && header.minor == last.minor
                        && header.fourcc == last.fourcc,
                    "Conflicting content or interpretation under one blob ID"
                );
                return Ok(false);
            }
        }
        if !self.pack.is_empty() && self.pack.len() + bytes.len() > PACK_BYTES {
            self.flush_pack()?;
        }
        let record = BlobRecord {
            id: header.blob_id,
            file_id: 0,
            length: bytes.len() as u32,
            offset: self.pack.len() as u64,
            fourcc: header.fourcc,
            minor: header.minor,
            sha256: digest,
        };
        self.pack.extend(bytes);
        self.pending.push(record.clone());
        self.last = Some(record);
        if self.pack.len() >= PACK_BYTES {
            self.flush_pack()?;
        }
        Ok(true)
    }
    fn flush_pack(&mut self) -> Result<()> {
        if self.pack.is_empty() {
            return Ok(());
        }
        let file = self.writer.write(
            &format!("blobs/data-{:04}.pack", self.pack_number),
            &self.pack,
        )?;
        self.pack_number += 1;
        let pending = std::mem::take(&mut self.pending);
        for mut record in pending {
            record.file_id = file;
            if self.index_records.len() + 64 > index::PAGE_BYTES {
                self.flush_index()?;
            }
            self.first.get_or_insert(record.id);
            self.last_index = Some(record.id);
            record.write(&mut self.index_records);
        }
        self.pack.clear();
        Ok(())
    }
    fn flush_index(&mut self) -> Result<()> {
        if self.index_records.is_empty() {
            return Ok(());
        }
        let file_id = self.writer.write(
            &format!("blobs/index-{:04}.bin", self.pages.len()),
            &index::encode(Kind::Blobs, &self.index_records)?,
        )?;
        self.pages.push(BlobPage {
            file_id,
            first: format!("{:016x}", self.first.take().unwrap()),
            last: format!("{:016x}", self.last_index.unwrap()),
            count: (self.index_records.len() / 64) as u32,
        });
        self.index_records.clear();
        Ok(())
    }
    pub fn finish(mut self) -> Result<u32> {
        self.flush_pack()?;
        self.flush_index()?;
        self.writer.write(
            "blobs/directory.json",
            &json_bytes(&BlobDirectory { pages: self.pages })?,
        )
    }
}

pub fn lookup(reader: &PackageReader, directory: &BlobDirectory, id: u64) -> Result<BlobRecord> {
    let mut previous = None;
    for page in &directory.pages {
        let first = u64::from_str_radix(&page.first, 16)?;
        let last = u64::from_str_radix(&page.last, 16)?;
        ensure!(
            page.first.len() == 16
                && page.last.len() == 16
                && first <= last
                && previous.is_none_or(|p| p < first)
                && page.count > 0,
            "Invalid blob directory"
        );
        previous = Some(last);
    }
    let p = directory
        .pages
        .partition_point(|p| u64::from_str_radix(&p.first, 16).is_ok_and(|first| first <= id));
    let page = directory
        .pages
        .get(p.checked_sub(1).context("Blob not found")?)
        .context("Blob not found")?;
    ensure!(id <= u64::from_str_radix(&page.last, 16)?, "Blob not found");
    let file = reader.file(page.file_id)?;
    ensure!(
        file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
        "Blob index exceeds page bound"
    );
    let bytes = reader.read(file.id, 0, file.length as usize)?;
    let records = index::decode(&bytes, Kind::Blobs)?
        .chunks_exact(64)
        .map(BlobRecord::read)
        .collect::<Result<Vec<_>>>()?;
    ensure!(
        records.len() == page.count as usize
            && records.windows(2).all(|r| r[0].id < r[1].id)
            && records
                .first()
                .is_some_and(|r| format!("{:016x}", r.id) == page.first)
            && records
                .last()
                .is_some_and(|r| format!("{:016x}", r.id) == page.last),
        "Blob index directory mismatch"
    );
    let record = records
        .binary_search_by_key(&id, |r| r.id)
        .ok()
        .map(|i| records[i].clone())
        .context("Blob not found")?;
    ensure!(
        record.length as usize <= crate::frame_limit(record.fourcc, record.minor)
            && (record.length as usize <= crate::MAX_FRAME || reader.manifest.large_f16_volumes())
            && record
                .offset
                .checked_add(u64::from(record.length))
                .is_some_and(|end| reader.file(record.file_id).is_ok_and(|f| end <= f.length)),
        "Blob outside pack"
    );
    Ok(record)
}

pub fn read_blob(reader: &PackageReader, record: &BlobRecord) -> Result<Vec<u8>> {
    let bytes = reader.read(record.file_id, record.offset, record.length as usize)?;
    ensure!(
        <[u8; 32]>::from(Sha256::digest(&bytes)) == record.sha256,
        "Blob SHA256 mismatch"
    );
    let header = rerun_xr_protocol::Header::decode(&bytes)?;
    ensure!(
        header.entity_idx == 0
            && header.blob_id == record.id
            && header.fourcc == record.fourcc
            && header.minor == record.minor,
        "Blob header/index mismatch"
    );
    ensure!(
        header.blob_id == rerun_xr_protocol::blob_id(header.fourcc, &bytes[24..]),
        "Blob content identity mismatch"
    );
    Ok(bytes)
}
