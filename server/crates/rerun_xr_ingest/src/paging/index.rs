//! Checksum-bound exact compact source indices. The RRD footer does not contain
//! all row timestamps; residency-local timestamps must never drive replay rates.
use super::{
    budget::{PageBudget, PageCharge, PageTicket},
    sort::{IndexRecord, RowRecord, TimeRecord, sort_dedup},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::{File, OpenOptions},
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};
pub const INDEX_VERSION: u32 = 3;
pub const PINNED_SDK: &str = "0.39.0-da3164fcb09437b5b32375460a8626cd3f960ddd";
#[derive(Clone, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TimeKey {
    pub store: String,
    pub entity: String,
    pub timeline: String,
    pub component: String,
}
impl TimeKey {
    pub fn timeline(store: &str, timeline: &str) -> Self {
        Self {
            store: store.into(),
            entity: String::new(),
            timeline: timeline.into(),
            component: "@source_times".into(),
        }
    }
    pub fn rows(store: &str, timeline: &str) -> Self {
        Self {
            store: store.into(),
            entity: String::new(),
            timeline: timeline.into(),
            component: String::new(),
        }
    }
    pub fn is_rows(&self) -> bool {
        self.entity.is_empty() && self.component.is_empty()
    }
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct IndexEntry {
    pub key: TimeKey,
    pub file: String,
    pub records: u64,
    pub first: i64,
    pub last: i64,
    pub bytes: u64,
    pub sha256: String,
}
#[derive(Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct IndexManifest {
    pub version: u32,
    pub sdk: String,
    pub source_sha256: String,
    pub source_bytes: u64,
    pub entries: Vec<IndexEntry>,
}
pub fn file_hash(path: &Path, ticket: &PageTicket, budget: &Arc<PageBudget>) -> Result<String> {
    let _charge = budget.reserve(1024 * 1024 + 8192)?;
    let mut reader = BufReader::new(File::open(path)?);
    let mut bytes = vec![0; 1024 * 1024];
    let mut digest = Sha256::new();
    loop {
        ticket.check()?;
        let n = reader.read(&mut bytes)?;
        if n == 0 {
            break;
        }
        digest.update(&bytes[..n]);
    }
    Ok(format!("{:x}", digest.finalize()))
}
fn entry_file(key: &TimeKey) -> Result<String> {
    let key = serde_json::to_vec(key)?;
    Ok(format!("{:x}.idx", Sha256::digest(key)))
}
pub struct IndexWriter {
    root: PathBuf,
    entries: BTreeMap<TimeKey, PathBuf>,
    charges: Vec<Arc<PageCharge>>,
    budget: Arc<PageBudget>,
    bytes: u64,
    max_disk_bytes: u64,
}
impl IndexWriter {
    pub fn new(root: &Path, budget: Arc<PageBudget>, max_disk_bytes: u64) -> Result<Self> {
        ensure!(
            max_disk_bytes >= 4096,
            "Source time-index disk allowance is too small"
        );
        std::fs::create_dir_all(root)?;
        Ok(Self {
            root: root.into(),
            entries: BTreeMap::new(),
            charges: Vec::new(),
            budget,
            bytes: 0,
            max_disk_bytes,
        })
    }
    fn open(&mut self, key: &TimeKey, records: usize, width: usize) -> Result<BufWriter<File>> {
        let incoming = (records as u64)
            .checked_mul(width as u64)
            .context("Source time-index byte overflow")?;
        let next = self
            .bytes
            .checked_add(incoming)
            .filter(|&size| size <= self.max_disk_bytes)
            .context("Compact source time-index exceeds external disk allowance")?;
        if !self.entries.contains_key(key) {
            ensure!(
                self.entries.len() < 65536,
                "Source time-index has too many entity/component keys"
            );
            let charge = self.budget.reserve(
                (1024
                    + 3 * (key.store.len()
                        + key.entity.len()
                        + key.timeline.len()
                        + key.component.len())) as u64,
            )?;
            let path = self.root.join(entry_file(key)?);
            File::create(&path)?;
            self.entries.insert(key.clone(), path);
            self.charges.push(charge);
        }
        self.bytes = next;
        Ok(BufWriter::new(
            OpenOptions::new().append(true).open(&self.entries[key])?,
        ))
    }
    fn append_disk(&mut self, width: usize) -> Result<()> {
        self.bytes = self
            .bytes
            .checked_add(width as u64)
            .filter(|&size| size <= self.max_disk_bytes)
            .context("Compact source time-index exceeds external disk allowance")?;
        Ok(())
    }
    pub fn append_times(
        &mut self,
        key: &TimeKey,
        values: impl Iterator<Item = i64>,
        ticket: &PageTicket,
    ) -> Result<()> {
        ensure!(
            !key.is_rows(),
            "Component time key cannot be a global-row key"
        );
        let mut values = values.peekable();
        if values.peek().is_none() {
            return Ok(());
        }
        let _charge = self.budget.reserve(8192)?;
        let mut writer = self.open(key, 0, TimeRecord::WIDTH)?;
        for (index, value) in values.enumerate() {
            if index % 4096 == 0 {
                ticket.check()?
            }
            self.append_disk(TimeRecord::WIDTH)?;
            TimeRecord(value).write(&mut writer)?
        }
        writer.flush()?;
        Ok(())
    }
    pub fn append_rows(
        &mut self,
        key: &TimeKey,
        values: impl Iterator<Item = RowRecord>,
        ticket: &PageTicket,
    ) -> Result<()> {
        ensure!(key.is_rows(), "Global source rows need a row-index key");
        let mut values = values.peekable();
        if values.peek().is_none() {
            return Ok(());
        }
        let _charge = self.budget.reserve(8192)?;
        let mut writer = self.open(key, 0, RowRecord::WIDTH)?;
        for (index, value) in values.enumerate() {
            if index % 4096 == 0 {
                ticket.check()?
            }
            self.append_disk(RowRecord::WIDTH)?;
            value.write(&mut writer)?
        }
        writer.flush()?;
        Ok(())
    }
    pub fn finish(
        self,
        source_sha256: String,
        source_bytes: u64,
        sort_bytes: usize,
        ticket: &PageTicket,
    ) -> Result<Arc<TimeIndex>> {
        let mut entries = Vec::new();
        for (key, path) in &self.entries {
            ticket.check()?;
            let rows = key.is_rows();
            let records = if rows {
                sort_dedup::<RowRecord>(path, sort_bytes, &self.budget, ticket)?
            } else {
                sort_dedup::<TimeRecord>(path, sort_bytes, &self.budget, ticket)?
            };
            if records == 0 {
                continue;
            }
            let width = if rows {
                RowRecord::WIDTH
            } else {
                TimeRecord::WIDTH
            };
            let mut reader = File::open(path)?;
            let first = if rows {
                RowRecord::read(&mut reader)?
                    .context("Empty row index")?
                    .time
            } else {
                TimeRecord::read(&mut reader)?
                    .context("Empty time index")?
                    .0
            };
            reader.seek(SeekFrom::End(-(width as i64)))?;
            let last = if rows {
                RowRecord::read(&mut reader)?
                    .context("Empty row index")?
                    .time
            } else {
                TimeRecord::read(&mut reader)?
                    .context("Empty time index")?
                    .0
            };
            entries.push(IndexEntry {
                key: key.clone(),
                file: entry_file(key)?,
                records,
                first,
                last,
                bytes: records * width as u64,
                sha256: file_hash(path, ticket, &self.budget)?,
            });
        }
        let manifest = IndexManifest {
            version: INDEX_VERSION,
            sdk: PINNED_SDK.into(),
            source_sha256,
            source_bytes,
            entries,
        };
        let path = self.root.join("index.json");
        let temporary = self.root.join("index.json.tmp");
        let _io = self.budget.reserve(8192)?;
        let mut json = BufWriter::new(File::create(&temporary)?);
        serde_json::to_writer(&mut json, &manifest)?;
        json.flush()?;
        drop(json);
        ticket.check()?;
        std::fs::rename(temporary, path)?;
        let lookup = manifest
            .entries
            .iter()
            .enumerate()
            .map(|(i, e)| (e.key.clone(), i))
            .collect();
        let disk_bytes = manifest.entries.iter().map(|entry| entry.bytes).sum();
        Ok(Arc::new(TimeIndex {
            root: self.root,
            manifest,
            disk_bytes,
            lookup,
            budget: self.budget,
            _metadata: self.charges,
            cache: Mutex::new(TimeCache::default()),
            verified: Mutex::new(BTreeSet::new()),
        }))
    }
}
pub struct TimeIndex {
    root: PathBuf,
    pub manifest: IndexManifest,
    pub disk_bytes: u64,
    lookup: BTreeMap<TimeKey, usize>,
    budget: Arc<PageBudget>,
    _metadata: Vec<Arc<PageCharge>>,
    cache: Mutex<TimeCache>,
    verified: Mutex<BTreeSet<String>>,
}
struct TimeCache {
    entries: BTreeMap<String, (Arc<ComponentTimes>, u64)>,
    bytes: u64,
    clock: u64,
    limit: u64,
}
impl Default for TimeCache {
    fn default() -> Self {
        Self {
            entries: BTreeMap::new(),
            bytes: 0,
            clock: 0,
            limit: 64 * 1024 * 1024,
        }
    }
}
impl TimeCache {
    fn evict(&mut self, incoming: u64) -> Result<()> {
        while self.bytes.saturating_add(incoming) > self.limit {
            let key = self
                .entries
                .iter()
                .filter(|(_, (value, _))| Arc::strong_count(value) == 1)
                .min_by_key(|(_, (_, tick))| tick)
                .map(|(key, _)| key.clone())
                .context("Visible source timestamp indices exceed configured metadata residency");
            let key = key?;
            let (old, _) = self.entries.remove(&key).expect("selected entry");
            self.bytes -= old.resident_bytes();
        }
        Ok(())
    }
}
pub type ComponentTimes = crate::source_times::SourceTimes;
impl TimeIndex {
    pub fn open(
        root: &Path,
        source_sha256: &str,
        source_bytes: u64,
        max_disk_bytes: u64,
        budget: Arc<PageBudget>,
        ticket: &PageTicket,
    ) -> Result<Option<Arc<Self>>> {
        let path = root.join("index.json");
        if !path.exists() {
            return Ok(None);
        }
        ticket.check()?;
        let bytes = std::fs::metadata(&path)?.len();
        ensure!(
            bytes <= 32 * 1024 * 1024,
            "Compact source index manifest is too large"
        );
        let charge = budget.reserve(
            bytes
                .checked_mul(8)
                .and_then(|v| v.checked_add(1024 * 1024))
                .context("Index manifest reservation overflow")?,
        )?;
        let manifest: IndexManifest = serde_json::from_reader(BufReader::new(File::open(path)?))?;
        ensure!(
            manifest.version == INDEX_VERSION
                && manifest.sdk == PINNED_SDK
                && manifest.source_sha256 == source_sha256
                && manifest.source_bytes == source_bytes,
            "Compact index does not belong to this pinned recording"
        );
        ensure!(
            manifest.entries.len() <= 65536,
            "Compact index has too many keys"
        );
        let mut lookup = BTreeMap::new();
        let mut files = BTreeSet::new();
        let mut total = 0u64;
        for (index, entry) in manifest.entries.iter().enumerate() {
            ticket.check()?;
            ensure!(
                entry.file == entry_file(&entry.key)?
                    && files.insert(entry.file.clone())
                    && lookup.insert(entry.key.clone(), index).is_none(),
                "Compact index contains malformed/duplicate source keys"
            );
            let width = if entry.key.is_rows() {
                RowRecord::WIDTH
            } else {
                TimeRecord::WIDTH
            };
            ensure!(
                entry.records > 0
                    && entry.first <= entry.last
                    && entry.records.checked_mul(width as u64) == Some(entry.bytes),
                "Invalid compact index summary"
            );
            ensure!(
                entry.sha256.len() == 64
                    && entry
                        .sha256
                        .bytes()
                        .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b)),
                "Invalid compact index checksum"
            );
            ensure!(
                std::fs::metadata(root.join(&entry.file))?.len() == entry.bytes,
                "Truncated compact source index"
            );
            // Source extents drive sampling before a clock is mapped. Validate
            // both endpoint records now, rather than trusting JSON summaries.
            let mut file = File::open(root.join(&entry.file))?;
            let first = if entry.key.is_rows() {
                RowRecord::read(&mut file)?
                    .context("Empty source row index")?
                    .time
            } else {
                TimeRecord::read(&mut file)?
                    .context("Empty source time index")?
                    .0
            };
            file.seek(SeekFrom::End(-(width as i64)))?;
            let last = if entry.key.is_rows() {
                RowRecord::read(&mut file)?
                    .context("Empty source row index")?
                    .time
            } else {
                TimeRecord::read(&mut file)?
                    .context("Empty source time index")?
                    .0
            };
            ensure!(
                first == entry.first && last == entry.last,
                "Compact source summary does not match recorded endpoints"
            );
            total = total
                .checked_add(entry.bytes)
                .context("Compact index disk size overflow")?;
        }
        ensure!(
            total <= max_disk_bytes,
            "Compact time index exceeds external disk allowance"
        );
        Ok(Some(Arc::new(Self {
            root: root.into(),
            manifest,
            disk_bytes: total,
            lookup,
            budget,
            _metadata: vec![charge],
            cache: Mutex::new(TimeCache::default()),
            verified: Mutex::new(BTreeSet::new()),
        })))
    }

    /// Charge bounded query scratch against the same process budget as index
    /// mappings and source pages. The caller keeps this lease through its query.
    pub fn reserve_scratch(&self, bytes: u64) -> Result<Arc<PageCharge>> {
        self.budget.reserve(bytes)
    }
    pub fn entry(&self, key: &TimeKey) -> Option<&IndexEntry> {
        self.lookup
            .get(key)
            .map(|&index| &self.manifest.entries[index])
    }
    pub fn entries_for<'a>(
        &'a self,
        store: &'a str,
        entity: &'a str,
        timeline: &'a str,
    ) -> impl Iterator<Item = &'a IndexEntry> {
        let start = TimeKey {
            store: store.into(),
            entity: entity.into(),
            timeline: timeline.into(),
            component: String::new(),
        };
        self.lookup
            .range(start..)
            .take_while(move |(key, _)| {
                key.store == store && key.entity == entity && key.timeline == timeline
            })
            .map(|(_, &index)| &self.manifest.entries[index])
    }
    pub fn source_rate(&self, key: &TimeKey, temporal: bool) -> Option<f64> {
        let e = self.entry(key)?;
        if e.records < 2 || e.first == e.last {
            return Some(0.);
        }
        Some(
            (e.records - 1) as f64 / (e.last as i128 - e.first as i128) as f64
                * if temporal { 1e9 } else { 30. },
        )
    }
    pub fn times(&self, key: &TimeKey, ticket: &PageTicket) -> Result<Option<Arc<ComponentTimes>>> {
        let Some(entry) = self.entry(key) else {
            return Ok(None);
        };
        ensure!(
            !entry.key.is_rows(),
            "Global rows cannot be read as component times"
        );
        ticket.check()?;
        let mut cache = self
            .cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Timestamp metadata cache poisoned"))?;
        cache.clock += 1;
        let tick = cache.clock;
        if let Some((value, last)) = cache.entries.get_mut(&entry.sha256) {
            ensure!(
                value.len() as u64 == entry.records
                    && value.first() == Some(&entry.first)
                    && value.last() == Some(&entry.last),
                "Aliased timestamp summary mismatch"
            );
            *last = tick;
            return Ok(Some(value.clone()));
        }
        let bytes = entry
            .records
            .checked_mul(8)
            .and_then(|v| v.checked_add(8192))
            .context("Component time-index memory overflow")?;
        ensure!(
            bytes <= cache.limit,
            "One source timestamp index exceeds metadata cache allowance"
        );
        cache.evict(bytes)?;
        let charge = self.budget.reserve(bytes)?;
        let path = self.root.join(&entry.file);
        ensure!(
            std::fs::metadata(&path)?.len() == entry.bytes
                && file_hash(&path, ticket, &self.budget)? == entry.sha256,
            "Compact source time-index is corrupted"
        );
        let file = File::open(path)?;
        let value = Arc::new(ComponentTimes::mapped(&file, charge, bytes)?);
        let mut previous = None;
        for (index, &time) in value.iter().enumerate() {
            if index % 4096 == 0 {
                ticket.check()?
            }
            ensure!(
                previous.is_none_or(|last| last < time),
                "Source time-index is not strictly ordered"
            );
            previous = Some(time);
        }
        ensure!(
            value.len() as u64 == entry.records
                && value.first() == Some(&entry.first)
                && value.last() == Some(&entry.last),
            "Source time-index summary mismatch"
        );
        cache.bytes += bytes;
        cache
            .entries
            .insert(entry.sha256.clone(), (value.clone(), tick));
        Ok(Some(value))
    }

    pub fn union(
        &self,
        keys: &[TimeKey],
        ticket: &PageTicket,
    ) -> Result<Option<Arc<ComponentTimes>>> {
        ensure!(
            keys.len() <= 65536,
            "Source timestamp union driver traversal exceeds bound"
        );
        ticket.check()?;
        let mut inputs = BTreeMap::new();
        for key in keys {
            if let Some(entry) = self.entry(key) {
                ensure!(
                    !key.is_rows(),
                    "Global row indices cannot drive component sampling"
                );
                inputs.entry(entry.sha256.clone()).or_insert(entry);
            }
        }
        ensure!(
            inputs.len() <= 64,
            "Source timestamp union has too many distinct recorded clocks"
        );
        if inputs.is_empty() {
            return Ok(None);
        }
        if inputs.len() == 1 {
            return self.times(&inputs.values().next().expect("one input").key, ticket);
        }
        let identity = format!(
            "union:{:x}",
            Sha256::digest(serde_json::to_vec(&inputs.keys().collect::<Vec<_>>())?)
        );
        let mut cache = self
            .cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Timestamp metadata cache poisoned"))?;
        cache.clock += 1;
        let tick = cache.clock;
        if let Some((value, last)) = cache.entries.get_mut(&identity) {
            *last = tick;
            return Ok(Some(value.clone()));
        }
        let _io = self.budget.reserve(66 * 8192)?;
        let mut paths = Vec::new();
        for entry in inputs.values() {
            let path = self.root.join(&entry.file);
            ensure!(
                std::fs::metadata(&path)?.len() == entry.bytes
                    && file_hash(&path, ticket, &self.budget)? == entry.sha256,
                "Source driver index is corrupted"
            );
            paths.push(path);
        }
        // Unnamed external-SSD scratch file: deletion/crash cannot leave an
        // unbounded persistent union cache, while the read-only mmap owns backing.
        let mut file = tempfile::tempfile_in(&self.root)?;
        let mut writer = BufWriter::new(file.try_clone()?);
        let records = super::sort::merge_stream::<TimeRecord>(
            &paths,
            &mut writer,
            cache.limit.saturating_sub(8192),
            ticket,
        )?;
        writer.flush()?;
        drop(writer);
        let bytes = records
            .checked_mul(8)
            .and_then(|v| v.checked_add(8192))
            .context("Source driver union size overflow")?;
        cache.evict(bytes)?;
        let charge = self.budget.reserve(bytes)?;
        file.seek(SeekFrom::Start(0))?;
        let value = Arc::new(ComponentTimes::mapped(&file, charge, bytes)?);
        cache.bytes += bytes;
        cache.entries.insert(identity, (value.clone(), tick));
        Ok(Some(value))
    }
    /// Binary-search exact global source updates without mapping an entire huge
    /// timeline. The immutable index checksum is verified with bounded scratch.
    /// Count exact timestamps in an inclusive interval using two bounded file
    /// binary searches. This never maps or collects the source's full clock.
    pub fn range_count(&self, key: &TimeKey, window: [i64; 2], ticket: &PageTicket) -> Result<u64> {
        ensure!(window[0] <= window[1], "Reversed timestamp count interval");
        ensure!(!key.is_rows(), "Cannot count row tuples as timestamps");
        let Some(entry) = self.entry(key) else {
            return Ok(0);
        };
        ticket.check()?;
        let path = self.root.join(&entry.file);
        ensure!(
            std::fs::metadata(&path)?.len() == entry.bytes,
            "Source count index is truncated"
        );
        {
            let mut verified = self
                .verified
                .lock()
                .map_err(|_| anyhow::anyhow!("Count checksum cache poisoned"))?;
            if !verified.contains(&entry.sha256) {
                ensure!(
                    file_hash(&path, ticket, &self.budget)? == entry.sha256,
                    "Source count index is corrupted"
                );
                verified.insert(entry.sha256.clone());
            }
        }
        let _charge = self.budget.reserve(8192)?;
        let mut file = File::open(path)?;
        let mut ordinal = |cursor: i64, upper: bool| -> Result<u64> {
            let (mut lo, mut hi) = (0, entry.records);
            while lo < hi {
                ticket.check()?;
                let mid = lo + (hi - lo) / 2;
                file.seek(SeekFrom::Start(mid * 8))?;
                let value = TimeRecord::read(&mut file)?
                    .context("Truncated count index")?
                    .0;
                if value < cursor || (upper && value == cursor) {
                    lo = mid + 1;
                } else {
                    hi = mid;
                }
            }
            Ok(lo)
        };
        let before = ordinal(window[0], false)?;
        let through = ordinal(window[1], true)?;
        through
            .checked_sub(before)
            .context("Timestamp count bounds differ")
    }
    pub fn neighbor(
        &self,
        key: &TimeKey,
        cursor: i64,
        direction: i32,
        ticket: &PageTicket,
    ) -> Result<Option<i64>> {
        ensure!(
            direction == -1 || direction == 1,
            "Invalid source navigation direction"
        );
        let Some(entry) = self.entry(key) else {
            return Ok(None);
        };
        ensure!(
            !key.is_rows(),
            "Cannot binary-search row tuples as timestamps"
        );
        ticket.check()?;
        let path = self.root.join(&entry.file);
        ensure!(
            std::fs::metadata(&path)?.len() == entry.bytes,
            "Source navigation index is truncated"
        );
        {
            let mut verified = self
                .verified
                .lock()
                .map_err(|_| anyhow::anyhow!("Navigation checksum cache poisoned"))?;
            if !verified.contains(&entry.sha256) {
                ensure!(
                    file_hash(&path, ticket, &self.budget)? == entry.sha256,
                    "Source navigation index is corrupted"
                );
                verified.insert(entry.sha256.clone());
            }
        }
        let _charge = self.budget.reserve(8192)?;
        let mut file = File::open(path)?;
        let (mut lo, mut hi) = (0, entry.records);
        while lo < hi {
            ticket.check()?;
            let mid = lo + (hi - lo) / 2;
            file.seek(SeekFrom::Start(mid * 8))?;
            let value = TimeRecord::read(&mut file)?
                .context("Truncated source navigation index")?
                .0;
            if if direction < 0 {
                value < cursor
            } else {
                value <= cursor
            } {
                lo = mid + 1;
            } else {
                hi = mid;
            }
        }
        let index = if direction < 0 {
            let Some(index) = lo.checked_sub(1) else {
                return Ok(None);
            };
            index
        } else {
            if lo >= entry.records {
                return Ok(None);
            }
            lo
        };
        file.seek(SeekFrom::Start(index * 8))?;
        Ok(Some(
            TimeRecord::read(&mut file)?
                .context("Truncated source update")?
                .0,
        ))
    }
    pub fn configure_cache(&self, limit: u64) -> Result<()> {
        ensure!(
            limit > 0 && limit <= self.budget.limit(),
            "Invalid timestamp metadata residency cap"
        );
        let mut cache = self
            .cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Timestamp metadata cache poisoned"))?;
        let pinned = cache
            .entries
            .values()
            .filter(|(value, _)| Arc::strong_count(value) > 1)
            .map(|(value, _)| value.resident_bytes())
            .sum::<u64>();
        ensure!(
            pinned <= limit,
            "Visible timestamp metadata exceeds proposed cache allowance"
        );
        cache.limit = limit;
        cache.evict(0)
    }
    pub fn rows(
        &self,
        key: &TimeKey,
        ticket: &PageTicket,
        mut visit: impl FnMut(RowRecord) -> Result<()>,
    ) -> Result<()> {
        let entry = self
            .entry(key)
            .context("Unknown recording timeline index")?;
        ensure!(
            key.is_rows(),
            "Component times cannot be read as source rows"
        );
        let _charge = self.budget.reserve(1024 * 1024 + 8192)?;
        let path = self.root.join(&entry.file);
        ensure!(
            std::fs::metadata(&path)?.len() == entry.bytes
                && file_hash(&path, ticket, &self.budget)? == entry.sha256,
            "Compact timeline-row index is corrupted"
        );
        let mut reader = BufReader::new(File::open(path)?);
        let mut previous = None;
        let mut count = 0u64;
        while let Some(row) = RowRecord::read(&mut reader)? {
            if count.is_multiple_of(4096) {
                ticket.check()?
            }
            ensure!(
                previous.is_none_or(|old| old < row),
                "Timeline-row index is not strictly ordered"
            );
            visit(row)?;
            previous = Some(row);
            count += 1;
        }
        ensure!(count == entry.records, "Timeline-row count mismatch");
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::super::budget::PageGeneration;
    use super::*;
    fn key(entity: &str) -> TimeKey {
        TimeKey {
            store: "Recording:fixture:rows".into(),
            entity: entity.into(),
            timeline: "recording".into(),
            component: "rerun.components.Position3D".into(),
        }
    }
    #[test]
    fn exact_component_index_and_global_rows_are_checksum_bound() -> Result<()> {
        let root = tempfile::tempdir()?;
        let budget = PageBudget::new(8 * 1024 * 1024)?;
        let ticket = PageGeneration::default().next();
        let mut writer = IndexWriter::new(root.path(), budget.clone(), 4096)?;
        let first = i64::MAX - 10;
        let k = key("/a");
        writer.append_times(
            &k,
            [first + 2, first, first + 1, first].into_iter(),
            &ticket,
        )?;
        writer.append_times(&k, [first + 1].into_iter(), &ticket)?;
        let global = TimeKey::rows(&k.store, &k.timeline);
        writer.append_rows(
            &global,
            [
                RowRecord {
                    time: first,
                    row_id: 9,
                },
                RowRecord {
                    time: first,
                    row_id: 3,
                },
                RowRecord {
                    time: first,
                    row_id: 9,
                },
                RowRecord {
                    time: first + 1,
                    row_id: 3,
                },
            ]
            .into_iter(),
            &ticket,
        )?;
        let index = writer.finish("ab".repeat(32), 10, 4096, &ticket)?;
        assert_eq!(index.entry(&k).unwrap().records, 3);
        let times = index.times(&k, &ticket)?.unwrap();
        assert_eq!(
            times.iter().copied().collect::<BTreeSet<_>>(),
            BTreeSet::from([first, first + 1, first + 2])
        );
        assert_eq!(index.source_rate(&k, true), Some(1e9));
        let mut rows = Vec::new();
        index.rows(&global, &ticket, |row| {
            rows.push(row);
            Ok(())
        })?;
        assert_eq!(rows.len(), 3);
        assert_eq!(rows[0].row_id, 3);
        assert_eq!(rows[1].row_id, 9);
        drop(times);
        drop(index);
        let reopened = TimeIndex::open(
            root.path(),
            &"ab".repeat(32),
            10,
            4096,
            budget.clone(),
            &ticket,
        )?
        .unwrap();
        assert_eq!(reopened.times(&k, &ticket)?.unwrap().len(), 3);
        assert!(
            TimeIndex::open(
                root.path(),
                &"cd".repeat(32),
                10,
                4096,
                budget.clone(),
                &ticket
            )
            .is_err()
        );
        drop(reopened);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
    #[test]
    fn metadata_cache_preserves_active_leases_and_rejects_corruption() -> Result<()> {
        let root = tempfile::tempdir()?;
        let budget = PageBudget::new(8 * 1024 * 1024)?;
        let ticket = PageGeneration::default().next();
        let mut writer = IndexWriter::new(root.path(), budget.clone(), 4096)?;
        let a = key("/a");
        let b = key("/b");
        writer.append_times(&a, (1..=5).map(i64::from), &ticket)?;
        writer.append_times(&b, (6..=10).map(i64::from), &ticket)?;
        let index = writer.finish("ab".repeat(32), 10, 4096, &ticket)?;
        index.configure_cache(9000)?;
        let active = index.times(&a, &ticket)?.unwrap();
        assert!(index.times(&b, &ticket).is_err());
        assert_eq!(active.len(), 5);
        assert!(index.configure_cache(100).is_err());
        drop(active);
        assert_eq!(index.times(&b, &ticket)?.unwrap().len(), 5);
        let file = root.path().join(&index.entry(&a).unwrap().file);
        let mut bytes = std::fs::read(&file)?;
        bytes[0] ^= 0x10;
        std::fs::write(file, bytes)?;
        assert!(index.times(&a, &ticket).is_err());
        drop(index);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
    #[test]
    fn mapped_driver_union_shares_identical_clocks_and_preserves_exact_i64_ranges() -> Result<()> {
        let root = tempfile::tempdir()?;
        let budget = PageBudget::new(8 * 1024 * 1024)?;
        let ticket = PageGeneration::default().next();
        let mut writer = IndexWriter::new(root.path(), budget.clone(), 4096)?;
        let a = key("/a");
        let b = key("/b");
        let c = key("/c");
        let origin = i64::MAX - 100;
        writer.append_times(&a, [origin, origin + 2, origin + 4].into_iter(), &ticket)?;
        writer.append_times(&b, [origin, origin + 2, origin + 4].into_iter(), &ticket)?;
        writer.append_times(
            &c,
            [origin + 1, origin + 2, origin + 5].into_iter(),
            &ticket,
        )?;
        let index = writer.finish("ab".repeat(32), 10, 4096, &ticket)?;
        let av = index.times(&a, &ticket)?.unwrap();
        let bv = index.times(&b, &ticket)?.unwrap();
        assert!(Arc::ptr_eq(&av, &bv));
        assert!(av.is_paged());
        let union = index
            .union(&[a.clone(), b.clone(), c.clone()], &ticket)?
            .unwrap();
        assert_eq!(
            union.iter().copied().collect::<Vec<_>>(),
            vec![origin, origin + 1, origin + 2, origin + 4, origin + 5]
        );
        assert_eq!(
            union
                .range(origin + 1..origin + 5)
                .copied()
                .collect::<Vec<_>>(),
            vec![origin + 1, origin + 2, origin + 4]
        );
        assert_eq!(union.range(..=origin + 2).next_back(), Some(&(origin + 2)));
        assert!(Arc::ptr_eq(
            &union,
            &index.union(&[c, b, a], &ticket)?.unwrap()
        ));
        drop(av);
        drop(bv);
        drop(union);
        drop(index);
        assert_eq!(budget.used(), 0);
        Ok(())
    }

    #[test]
    fn navigation_is_exact_and_untrusted_extent_metadata_cannot_change_rate() -> Result<()> {
        let root = tempfile::tempdir()?;
        let budget = PageBudget::new(8 * 1024 * 1024)?;
        let ticket = PageGeneration::default().next();
        let k = TimeKey::timeline("recording", "log_time");
        let values = [i64::MIN, -1, 0, 1, i64::MAX];
        let mut writer = IndexWriter::new(root.path(), budget.clone(), 4096)?;
        writer.append_times(&k, values.into_iter(), &ticket)?;
        let index = writer.finish("ab".repeat(32), 10, 4096, &ticket)?;
        assert_eq!(index.neighbor(&k, i64::MIN, -1, &ticket)?, None);
        assert_eq!(index.neighbor(&k, i64::MIN, 1, &ticket)?, Some(-1));
        assert_eq!(index.neighbor(&k, i64::MAX, 1, &ticket)?, None);
        assert_eq!(index.neighbor(&k, i64::MAX, -1, &ticket)?, Some(1));
        assert_eq!(index.neighbor(&k, 0, -1, &ticket)?, Some(-1));
        assert_eq!(index.neighbor(&k, 0, 1, &ticket)?, Some(1));
        assert!(index.neighbor(&k, 0, 0, &ticket).is_err());
        drop(index);
        let path = root.path().join("index.json");
        let mut manifest: IndexManifest = serde_json::from_slice(&std::fs::read(&path)?)?;
        manifest.entries[0].first = i64::MIN + 1;
        std::fs::write(path, serde_json::to_vec(&manifest)?)?;
        assert!(
            TimeIndex::open(
                root.path(),
                &"ab".repeat(32),
                10,
                4096,
                budget.clone(),
                &ticket
            )
            .is_err()
        );
        assert_eq!(budget.used(), 0);
        Ok(())
    }
}
