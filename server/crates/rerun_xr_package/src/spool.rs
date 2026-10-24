//! Disk-backed unsigned blob-ID sort. Only one bounded metadata run and one frame are resident.
use crate::{PackageWriter, blobs::BlobWriter, canonical_blob};
use anyhow::{Result, ensure};
use sha2::{Digest, Sha256};
use std::{
    cmp::Reverse,
    collections::{BinaryHeap, HashMap, VecDeque},
    fs::{self, File},
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
};

const RECORDS_PER_RUN: usize = 8192;
const FAN_IN: usize = 8;

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
struct Record {
    id: u64,
    offset: u64,
    length: u32,
}
impl Record {
    fn write(self, writer: &mut impl Write) -> Result<()> {
        writer.write_all(&self.id.to_le_bytes())?;
        writer.write_all(&self.offset.to_le_bytes())?;
        writer.write_all(&self.length.to_le_bytes())?;
        Ok(())
    }
    fn read(reader: &mut impl Read) -> Result<Option<Self>> {
        let mut bytes = [0; 20];
        if reader.read(&mut bytes[..1])? == 0 {
            return Ok(None);
        }
        reader.read_exact(&mut bytes[1..])?;
        Ok(Some(Self {
            id: u64::from_le_bytes(bytes[..8].try_into()?),
            offset: u64::from_le_bytes(bytes[8..16].try_into()?),
            length: u32::from_le_bytes(bytes[16..].try_into()?),
        }))
    }
}

pub struct BlobSpool {
    data: File,
    bytes: u64,
    records: Vec<Record>,
    runs: usize,
    run_limit: usize,
    recent: HashMap<u64, [u8; 32]>,
    recent_order: VecDeque<u64>,
    failed: bool,
    // Drop open data before deleting its directory (also required on Windows).
    directory: tempfile::TempDir,
}
impl BlobSpool {
    /// Parent must be explicit external scratch storage, separate from the published package.
    pub fn create(parent: &Path) -> Result<Self> {
        ensure!(parent.is_absolute(), "Blob scratch path must be absolute");
        fs::create_dir_all(parent)?;
        let directory = tempfile::Builder::new()
            .prefix("replay-blobs-")
            .tempdir_in(parent)?;
        let data = File::options()
            .create_new(true)
            .read(true)
            .write(true)
            .open(directory.path().join("frames"))?;
        Ok(Self {
            directory,
            data,
            bytes: 0,
            records: Vec::with_capacity(RECORDS_PER_RUN),
            runs: 0,
            run_limit: RECORDS_PER_RUN,
            recent: HashMap::new(),
            recent_order: VecDeque::new(),
            failed: false,
        })
    }
    fn run_path(&self, pass: usize, run: usize) -> PathBuf {
        self.directory.path().join(format!("{pass}-{run}.idx"))
    }
    pub fn append(&mut self, frame: &[u8]) -> Result<()> {
        let result = self.append_inner(frame);
        if result.is_err() {
            self.failed = true;
        }
        result
    }
    fn append_inner(&mut self, frame: &[u8]) -> Result<()> {
        ensure!(!self.failed, "Blob spool already failed");
        let frame = canonical_blob(frame)?;
        let header = rerun_xr_protocol::Header::decode(&frame)?;
        let digest: [u8; 32] = Sha256::digest(&frame).into();
        if let Some(previous) = self.recent.get(&header.blob_id) {
            ensure!(
                *previous == digest,
                "Conflicting recent blob content or interpretation"
            );
            return Ok(());
        }
        let end = self
            .bytes
            .checked_add(frame.len() as u64)
            .ok_or_else(|| anyhow::anyhow!("Blob spool length overflow"))?;
        self.data.write_all(&frame)?;
        self.records.push(Record {
            id: header.blob_id,
            offset: self.bytes,
            length: frame.len() as u32,
        });
        self.bytes = end;
        // A bounded FIFO avoids writing unchanged map/texture payloads on every candidate.
        // Evicted IDs remain safe: the final external sort performs authoritative deduplication.
        if self.recent.len() == RECORDS_PER_RUN
            && let Some(id) = self.recent_order.pop_front()
        {
            self.recent.remove(&id);
        }
        self.recent.insert(header.blob_id, digest);
        self.recent_order.push_back(header.blob_id);
        if self.records.len() == self.run_limit {
            self.flush_run()?;
        }
        Ok(())
    }
    fn flush_run(&mut self) -> Result<()> {
        if self.records.is_empty() {
            return Ok(());
        }
        self.records.sort_unstable();
        let mut output = BufWriter::new(File::create(self.run_path(0, self.runs))?);
        for record in &self.records {
            record.write(&mut output)?;
        }
        output.flush()?;
        self.records.clear();
        self.runs += 1;
        Ok(())
    }
    /// Canonical collision checks and deduplication remain in the same package BlobWriter.
    /// All scratch files are removed on success, failure or cancellation by dropping the spool.
    pub fn finish(mut self, writer: &mut PackageWriter) -> Result<u32> {
        ensure!(!self.failed, "Cannot publish a failed blob spool");
        self.flush_run()?;
        self.data.flush()?;
        let mut pass = 0;
        while self.runs > 1 {
            let mut outputs = 0;
            for first in (0..self.runs).step_by(FAN_IN) {
                let end = (first + FAN_IN).min(self.runs);
                let mut inputs = (first..end)
                    .map(|run| Ok(BufReader::new(File::open(self.run_path(pass, run))?)))
                    .collect::<Result<Vec<_>>>()?;
                let mut heap = BinaryHeap::new();
                for (i, input) in inputs.iter_mut().enumerate() {
                    if let Some(record) = Record::read(input)? {
                        heap.push(Reverse((record, i)));
                    }
                }
                let mut output = BufWriter::new(File::create(self.run_path(pass + 1, outputs))?);
                while let Some(Reverse((record, i))) = heap.pop() {
                    record.write(&mut output)?;
                    if let Some(next) = Record::read(&mut inputs[i])? {
                        heap.push(Reverse((next, i)));
                    }
                }
                output.flush()?;
                drop(inputs);
                for run in first..end {
                    fs::remove_file(self.run_path(pass, run))?;
                }
                outputs += 1;
            }
            pass += 1;
            self.runs = outputs;
        }
        let mut blobs = BlobWriter::new(writer);
        if self.runs == 1 {
            let mut input = BufReader::new(File::open(self.run_path(pass, 0))?);
            while let Some(record) = Record::read(&mut input)? {
                ensure!(
                    record.length as usize <= crate::MAX_LARGE_VOLUME_FRAME
                        && record
                            .offset
                            .checked_add(u64::from(record.length))
                            .is_some_and(|end| end <= self.bytes),
                    "Invalid scratch blob range"
                );
                self.data.seek(SeekFrom::Start(record.offset))?;
                let mut bytes = vec![0; record.length as usize];
                self.data.read_exact(&mut bytes)?;
                ensure!(
                    rerun_xr_protocol::Header::decode(&bytes)?.blob_id == record.id,
                    "Scratch blob identity mismatch"
                );
                blobs.append_sorted(&bytes)?;
            }
        }
        blobs.finish()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;

    #[test]
    fn unsigned_sort_crosses_many_merge_passes_and_checks_duplicate_interpretations() -> Result<()>
    {
        let root = std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT")
            .ok_or_else(|| anyhow::anyhow!("Explicit external test root"))?;
        fs::create_dir_all(&root)?;
        let scratch = tempfile::tempdir_in(root)?;
        let mut spool = BlobSpool::create(scratch.path())?;
        spool.run_limit = 2; // Exercise more than FAN_IN runs without allocating a large recording.
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../tests/fixtures/points.json"))?;
        let hex = fixture["frame_hex"].as_str().unwrap();
        let original = hex
            .as_bytes()
            .chunks_exact(2)
            .map(|b| u8::from_str_radix(std::str::from_utf8(b).unwrap(), 16).unwrap())
            .collect::<Vec<_>>();
        for i in (0_u32..150).rev() {
            let mut bytes = original.clone();
            bytes[24..28].copy_from_slice(&i.to_le_bytes());
            let id = rerun_xr_protocol::blob_id(*b"PNTS", &bytes[24..]);
            bytes[8..16].copy_from_slice(&id.to_le_bytes());
            spool.append(&bytes)?;
            bytes[16..20].copy_from_slice(&i.to_le_bytes());
            spool.append(&bytes)?;
        }
        let owned = spool.directory.path().to_owned();
        let mut package = PackageWriter::create(&scratch.path().join("package"))?;
        spool.finish(&mut package)?;
        assert!(!owned.exists());
        let directory: crate::blobs::BlobDirectory = serde_json::from_slice(&fs::read(
            scratch.path().join("package/blobs/directory.json"),
        )?)?;
        assert_eq!(
            directory
                .pages
                .iter()
                .map(|p| p.count as usize)
                .sum::<usize>(),
            150
        );
        let index = fs::read(scratch.path().join("package/blobs/index-0000.bin"))?;
        let records = crate::index::decode(&index, crate::index::Kind::Blobs)?;
        let ids = records
            .chunks_exact(64)
            .map(|b| u64::from_le_bytes(b[..8].try_into().unwrap()))
            .collect::<Vec<_>>();
        assert!(ids.windows(2).all(|p| p[0] < p[1]));
        assert!(ids.iter().any(|id| *id > i64::MAX as u64));

        let mut spool = BlobSpool::create(scratch.path())?;
        let mut bytes = original;
        let id = rerun_xr_protocol::blob_id(*b"PNTS", &bytes[24..]);
        bytes[8..16].copy_from_slice(&id.to_le_bytes());
        spool.append(&bytes)?;
        bytes[4..6].copy_from_slice(&1_u16.to_le_bytes());
        assert!(spool.append(&bytes).is_err());
        let owned = spool.directory.path().to_owned();
        let mut package = PackageWriter::create(&scratch.path().join("conflict"))?;
        assert!(spool.finish(&mut package).is_err());
        assert!(!owned.exists());
        assert!(!scratch.path().join("conflict/manifest.json").exists());
        Ok(())
    }
}
