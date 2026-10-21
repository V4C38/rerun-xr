//! Bounded external sorting for exact source-time and RowId indices. No geometry
//! survives the streaming pass; all scratch files remain in the external cache.
use super::budget::{PageBudget, PageTicket};
use anyhow::{Context, Result, ensure};
use std::{
    cmp::Reverse,
    collections::BinaryHeap,
    fs::File,
    io::{BufReader, BufWriter, Read, Write},
    path::{Path, PathBuf},
    sync::Arc,
};
pub trait IndexRecord: Copy + Ord {
    const WIDTH: usize;
    fn read(reader: &mut impl Read) -> Result<Option<Self>>;
    fn write(self, writer: &mut impl Write) -> Result<()>;
}
fn fixed<const N: usize>(reader: &mut impl Read) -> Result<Option<[u8; N]>> {
    let mut bytes = [0; N];
    let first = reader.read(&mut bytes[..1])?;
    if first == 0 {
        return Ok(None);
    }
    reader
        .read_exact(&mut bytes[1..])
        .context("Truncated source-time index record")?;
    Ok(Some(bytes))
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct TimeRecord(pub i64);
impl IndexRecord for TimeRecord {
    const WIDTH: usize = 8;
    fn read(reader: &mut impl Read) -> Result<Option<Self>> {
        Ok(fixed::<8>(reader)?.map(|v| Self(i64::from_le_bytes(v))))
    }
    fn write(self, writer: &mut impl Write) -> Result<()> {
        writer.write_all(&self.0.to_le_bytes())?;
        Ok(())
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct RowRecord {
    pub time: i64,
    pub row_id: u128,
}
impl IndexRecord for RowRecord {
    const WIDTH: usize = 24;
    fn read(reader: &mut impl Read) -> Result<Option<Self>> {
        Ok(fixed::<24>(reader)?.map(|v| Self {
            time: i64::from_le_bytes(v[..8].try_into().expect("fixed8")),
            row_id: u128::from_le_bytes(v[8..].try_into().expect("fixed16")),
        }))
    }
    fn write(self, writer: &mut impl Write) -> Result<()> {
        writer.write_all(&self.time.to_le_bytes())?;
        writer.write_all(&self.row_id.to_le_bytes())?;
        Ok(())
    }
}
struct Scratch(Vec<PathBuf>);
impl Drop for Scratch {
    fn drop(&mut self) {
        for file in &self.0 {
            let _ = std::fs::remove_file(file);
        }
    }
}
pub(super) fn merge_stream<R: IndexRecord>(
    files: &[PathBuf],
    writer: &mut impl Write,
    max_bytes: u64,
    ticket: &PageTicket,
) -> Result<u64> {
    ensure!(
        files.len() <= 64,
        "External index merge exceeds file-handle bound"
    );
    let mut readers = files
        .iter()
        .map(File::open)
        .map(|file| file.map(BufReader::new))
        .collect::<std::io::Result<Vec<_>>>()?;
    let mut heap = BinaryHeap::new();
    for (index, reader) in readers.iter_mut().enumerate() {
        if let Some(record) = R::read(reader)? {
            heap.push(Reverse((record, index)))
        }
    }
    let mut previous = None;
    let mut consumed = 0usize;
    let mut written = 0u64;
    while let Some(Reverse((record, index))) = heap.pop() {
        if consumed.is_multiple_of(4096) {
            ticket.check()?
        }
        if previous != Some(record) {
            written = written
                .checked_add(1)
                .context("Merged index count overflow")?;
            ensure!(
                written
                    .checked_mul(R::WIDTH as u64)
                    .is_some_and(|bytes| bytes <= max_bytes),
                "Merged index exceeds bounded output allowance"
            );
            record.write(writer)?;
            previous = Some(record)
        }
        if let Some(next) = R::read(&mut readers[index])? {
            ensure!(
                record < next,
                "External merge input is not strictly ordered"
            );
            heap.push(Reverse((next, index)))
        }
        consumed += 1;
    }
    Ok(written)
}
fn merge<R: IndexRecord>(files: &[PathBuf], output: &Path, ticket: &PageTicket) -> Result<()> {
    let mut writer = BufWriter::new(File::create(output)?);
    merge_stream::<R>(files, &mut writer, u64::MAX, ticket)?;
    writer.flush()?;
    Ok(())
}
/// Sorts in bounded runs, deduplicating exact records. Distinct RowIds at the
/// same timestamp survive; repeated projected chunks collapse to one source row.
pub fn sort_dedup<R: IndexRecord>(
    path: &Path,
    buffer_bytes: usize,
    budget: &Arc<PageBudget>,
    ticket: &PageTicket,
) -> Result<u64> {
    ensure!(
        (4096..=64 * 1024 * 1024).contains(&buffer_bytes),
        "Invalid external-sort buffer"
    );
    let capacity = buffer_bytes / std::mem::size_of::<R>();
    let length = std::fs::metadata(path)?.len();
    ensure!(
        length % R::WIDTH as u64 == 0,
        "Truncated external index record"
    );
    let run_count = (length / R::WIDTH as u64).div_ceil(capacity as u64);
    ensure!(
        run_count <= 4096,
        "External source index exceeds bounded sort runs"
    );
    let metadata = run_count
        .checked_mul((path.as_os_str().as_encoded_bytes().len() + 128) as u64)
        .context("Sort metadata size overflow")?;
    let _charge = budget.reserve(buffer_bytes as u64 + 65 * 8192 + metadata)?;
    let mut reader = BufReader::new(File::open(path)?);
    let mut scratch = Scratch(Vec::new());
    let mut runs = Vec::new();
    loop {
        ticket.check()?;
        let mut records = Vec::with_capacity(capacity);
        for _ in 0..capacity {
            let Some(record) = R::read(&mut reader)? else {
                break;
            };
            records.push(record)
        }
        if records.is_empty() {
            break;
        }
        records.sort_unstable();
        records.dedup();
        let run = path.with_extension(format!("run{}", scratch.0.len()));
        scratch.0.push(run.clone());
        let mut writer = BufWriter::new(File::create(&run)?);
        for record in records {
            record.write(&mut writer)?
        }
        writer.flush()?;
        runs.push(run);
    }
    drop(reader);
    if runs.is_empty() {
        File::create(path)?;
        return Ok(0);
    }
    while runs.len() > 1 {
        let mut next = Vec::new();
        for group in runs.chunks(64) {
            ticket.check()?;
            let target = path.with_extension(format!("merge{}", scratch.0.len()));
            scratch.0.push(target.clone());
            merge::<R>(group, &target, ticket)?;
            for file in group {
                std::fs::remove_file(file)?
            }
            next.push(target);
        }
        runs = next;
    }
    ticket.check()?;
    let size = std::fs::metadata(&runs[0])?.len();
    ensure!(size % R::WIDTH as u64 == 0, "Malformed sorted index length");
    std::fs::rename(&runs[0], path)?;
    Ok(size / R::WIDTH as u64)
}
#[cfg(test)]
mod tests {
    use super::super::budget::PageGeneration;
    use super::*;
    #[test]
    fn external_runs_keep_distinct_source_rows_and_signed_nanoseconds() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("rows.bin");
        let mut file = File::create(&path)?;
        let mut expected = std::collections::BTreeSet::new();
        for n in (0..5000u128).rev() {
            let record = RowRecord {
                time: i64::MIN + (n % 700) as i64,
                row_id: n,
            };
            for _ in 0..2 {
                record.write(&mut file)?
            }
            expected.insert(record);
        }
        drop(file);
        let budget = PageBudget::new(1024 * 1024)?;
        let ticket = PageGeneration::default().next();
        assert_eq!(
            sort_dedup::<RowRecord>(&path, 4096, &budget, &ticket)?,
            5000
        );
        let mut reader = File::open(path)?;
        for record in expected {
            assert_eq!(RowRecord::read(&mut reader)?, Some(record))
        }
        assert!(RowRecord::read(&mut reader)?.is_none());
        assert_eq!(budget.used(), 0);
        assert!(std::fs::read_dir(dir.path())?.count() == 1);
        Ok(())
    }
    #[test]
    fn truncated_records_reject_and_release_sort_reservations() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("times.bin");
        std::fs::write(&path, [1u8, 2, 3])?;
        let budget = PageBudget::new(1024 * 1024)?;
        assert!(
            sort_dedup::<TimeRecord>(&path, 4096, &budget, &PageGeneration::default().next())
                .is_err()
        );
        assert_eq!(budget.used(), 0);
        Ok(())
    }
}
