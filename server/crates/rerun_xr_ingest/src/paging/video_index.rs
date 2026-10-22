//! Source-wide packet metadata. Encoded packet bodies never enter this index.
//! Sorted files preserve global ordinals independently of resident sparse pages.
use super::{
    budget::{PageBudget, PageCharge, PageTicket},
    index::{PINNED_SDK, file_hash},
    sort::{IndexRecord, sort_dedup},
};
use anyhow::{Context, Result, ensure};
use re_byte_size::SizeBytes;
use re_chunk::{Chunk, ChunkId, RowId};
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{archetypes as a, components as c};
use re_video::{GopStartDetection, VideoCodec, VideoEncodingDetails};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::{File, OpenOptions},
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};
const VERSION: u32 = 2;
const MAX_KEYS: usize = 65536;
const MAX_CATALOG: usize = 4096;
const MAX_MANIFEST: u64 = 16 * 1024 * 1024;
const MAX_PACKET: u64 = 64 * 1024 * 1024 - 16;
const STATIC: i64 = i64::MIN;
#[derive(Clone, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Key {
    store: String,
    path: String,
    timeline: String,
    kind: String,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
struct Record {
    time: i64,
    row: u128,
    chunk: u128,
    value: i64,
    aux: u64,
    check: u64,
}
impl IndexRecord for Record {
    const WIDTH: usize = 64;
    fn read(reader: &mut impl Read) -> Result<Option<Self>> {
        let mut b = [0; 64];
        if reader.read(&mut b[..1])? == 0 {
            return Ok(None);
        }
        reader
            .read_exact(&mut b[1..])
            .context("Truncated video metadata record")?;
        Ok(Some(Self {
            time: i64::from_le_bytes(b[..8].try_into()?),
            row: u128::from_le_bytes(b[8..24].try_into()?),
            chunk: u128::from_le_bytes(b[24..40].try_into()?),
            value: i64::from_le_bytes(b[40..48].try_into()?),
            aux: u64::from_le_bytes(b[48..56].try_into()?),
            check: u64::from_le_bytes(b[56..64].try_into()?),
        }))
    }
    fn write(self, w: &mut impl Write) -> Result<()> {
        w.write_all(&self.time.to_le_bytes())?;
        w.write_all(&self.row.to_le_bytes())?;
        w.write_all(&self.chunk.to_le_bytes())?;
        w.write_all(&self.value.to_le_bytes())?;
        w.write_all(&self.aux.to_le_bytes())?;
        w.write_all(&self.check.to_le_bytes())?;
        Ok(())
    }
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Details {
    codec_string: String,
    dimensions: [u16; 2],
    depth: Option<u8>,
    chroma: Option<u8>,
    reorder: Option<u32>,
}
impl Details {
    fn from(d: VideoEncodingDetails) -> Result<Self> {
        ensure!(
            d.codec_string.len() <= 256 && d.stsd.is_none(),
            "Video stream configuration exceeds metadata contract"
        );
        Ok(Self {
            codec_string: d.codec_string,
            dimensions: d.coded_dimensions,
            depth: d.bit_depth,
            chroma: d.chroma_subsampling.map(|v| match v {
                re_video::ChromaSubsamplingModes::Monochrome => 0,
                re_video::ChromaSubsamplingModes::Yuv444 => 1,
                re_video::ChromaSubsamplingModes::Yuv422 => 2,
                re_video::ChromaSubsamplingModes::Yuv420 => 3,
            }),
            reorder: d.max_num_reorder_frames,
        })
    }
    fn decoded(&self) -> Result<VideoEncodingDetails> {
        Ok(VideoEncodingDetails {
            codec_string: self.codec_string.clone(),
            coded_dimensions: self.dimensions,
            bit_depth: self.depth,
            chroma_subsampling: match self.chroma {
                None => None,
                Some(0) => Some(re_video::ChromaSubsamplingModes::Monochrome),
                Some(1) => Some(re_video::ChromaSubsamplingModes::Yuv444),
                Some(2) => Some(re_video::ChromaSubsamplingModes::Yuv422),
                Some(3) => Some(re_video::ChromaSubsamplingModes::Yuv420),
                _ => anyhow::bail!("Invalid video chroma metadata"),
            },
            max_num_reorder_frames: self.reorder,
            stsd: None,
        })
    }
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Entry {
    key: Key,
    file: String,
    records: u64,
    sha256: String,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Manifest {
    version: u32,
    sdk: String,
    source_sha256: String,
    source_bytes: u64,
    entries: Vec<Entry>,
    configurations: Vec<Details>,
    references: Vec<String>,
}
fn filename(key: &Key) -> Result<String> {
    Ok(format!(
        "{:x}.vix",
        Sha256::digest(serde_json::to_vec(key)?)
    ))
}
fn codec(code: u8) -> Result<VideoCodec> {
    Ok(match code {
        0 => VideoCodec::H264,
        1 => VideoCodec::H265,
        2 => VideoCodec::AV1,
        3 => VideoCodec::VP8,
        4 => VideoCodec::VP9,
        _ => anyhow::bail!("Invalid indexed video codec"),
    })
}
fn codec_code(code: c::VideoCodec) -> u8 {
    match code {
        c::VideoCodec::H264 => 0,
        c::VideoCodec::H265 => 1,
        c::VideoCodec::AV1 => 2,
        c::VideoCodec::VP8 => 3,
        c::VideoCodec::VP9 => 4,
    }
}
pub(crate) struct VideoIndexBuilder {
    root: PathBuf,
    budget: Arc<PageBudget>,
    max_disk_bytes: u64,
    bytes: u64,
    entries: BTreeMap<Key, PathBuf>,
    configurations: Vec<Details>,
    per_codec_configurations: [usize; 5],
    references: Vec<String>,
    charges: Vec<Arc<PageCharge>>,
}
impl VideoIndexBuilder {
    pub(crate) fn new(root: &Path, budget: Arc<PageBudget>, max_disk_bytes: u64) -> Result<Self> {
        ensure!(
            max_disk_bytes >= 4096,
            "Video metadata disk allowance too small"
        );
        std::fs::create_dir_all(root)?;
        Ok(Self {
            root: root.into(),
            budget,
            max_disk_bytes,
            bytes: 0,
            entries: BTreeMap::new(),
            configurations: Vec::new(),
            per_codec_configurations: [0; 5],
            references: Vec::new(),
            charges: Vec::new(),
        })
    }
    fn append(&mut self, key: Key, record: Record) -> Result<()> {
        self.bytes = self
            .bytes
            .checked_add(Record::WIDTH as u64)
            .filter(|v| *v <= self.max_disk_bytes)
            .context("Video metadata exceeds external disk allowance")?;
        if !self.entries.contains_key(&key) {
            ensure!(
                self.entries.len() < MAX_KEYS,
                "Video metadata key allowance exceeded"
            );
            let charge = self.budget.reserve(
                (1024
                    + 3 * (key.store.len() + key.path.len() + key.timeline.len() + key.kind.len()))
                    as u64,
            )?;
            let file = self.root.join(filename(&key)?);
            File::create(&file)?;
            self.entries.insert(key.clone(), file);
            self.charges.push(charge);
        }
        let mut file = OpenOptions::new().append(true).open(&self.entries[&key])?;
        record.write(&mut file)
    }
    fn config(&mut self, code: u8, details: Details) -> Result<i64> {
        if let Some(i) = self.configurations.iter().position(|d| *d == details) {
            return Ok(i as i64);
        }
        // Codec components can be transported after packet chunks. Probe all
        // five pinned parsers without allowing false positives from another
        // codec to exhaust the true codec's independent configuration budget.
        if self.per_codec_configurations[code as usize] >= 512 {
            return Ok(-1);
        }
        ensure!(
            self.configurations.len() < MAX_CATALOG,
            "Video configuration metadata allowance exceeded"
        );
        let charge = self
            .budget
            .reserve((1024 + details.codec_string.len() * 2) as u64)?;
        self.configurations.push(details);
        self.per_codec_configurations[code as usize] += 1;
        self.charges.push(charge);
        Ok(self.configurations.len() as i64 - 1)
    }
    fn reference(&mut self, path: String) -> Result<i64> {
        if let Some(i) = self.references.iter().position(|p| *p == path) {
            return Ok(i as i64);
        }
        ensure!(
            path.len() <= 4096 && self.references.len() < MAX_CATALOG,
            "Video reference metadata allowance exceeded"
        );
        let charge = self.budget.reserve((1024 + path.len() * 2) as u64)?;
        self.references.push(path);
        self.charges.push(charge);
        Ok(self.references.len() as i64 - 1)
    }
    pub(crate) fn consume(
        &mut self,
        store: &str,
        chunk: &Chunk,
        ticket: &PageTicket,
    ) -> Result<()> {
        ticket.check()?;
        let sample = a::VideoStream::descriptor_sample().component;
        let code = a::VideoStream::descriptor_codec().component;
        let key = a::VideoStream::descriptor_is_keyframe().component;
        let clear = a::Clear::descriptor_is_recursive().component;
        let reference = a::VideoFrameReference::descriptor_video_reference().component;
        if !chunk
            .component_descriptors()
            .any(|d| [sample, code, key, clear, reference].contains(&d.component))
        {
            return Ok(());
        }
        // Component deserialization is admitted separately from the held source
        // Chunk. Blob buffers remain shared; no encoded bytes are retained.
        let _scratch = self
            .budget
            .reserve(chunk.total_size_bytes().saturating_add(16384))?;
        let timelines = if chunk.is_static() {
            vec![TimelineName::from_static_str("@static_video_index")]
        } else {
            chunk.timelines().keys().copied().collect::<Vec<_>>()
        };
        for timeline in timelines {
            let make = |kind: &str, time: i64, row: RowId| {
                (
                    Key {
                        store: store.into(),
                        path: chunk.entity_path().to_string(),
                        timeline: if chunk.is_static() {
                            String::new()
                        } else {
                            timeline.to_string()
                        },
                        kind: kind.into(),
                    },
                    Record {
                        time,
                        row: row.as_u128(),
                        chunk: chunk.id().as_u128(),
                        value: 0,
                        aux: 0,
                        check: 0,
                    },
                )
            };
            for ((time, row), values) in chunk
                .iter_component_indices(timeline, code)
                .zip(chunk.iter_component::<c::VideoCodec>(code))
            {
                ensure!(values.len() <= 1, "Video codec metadata must be singular");
                if let Some(v) = values.first() {
                    let (k, mut r) = make("codec", time.as_i64(), row);
                    r.value = codec_code(*v) as i64;
                    self.append(k, r)?;
                }
            }
            for ((time, row), values) in chunk
                .iter_component_indices(timeline, key)
                .zip(chunk.iter_component::<c::IsKeyframe>(key))
            {
                ensure!(
                    values.len() <= 1,
                    "Video keyframe metadata must be singular"
                );
                if let Some(v) = values.first() {
                    let (k, mut r) = make("key", time.as_i64(), row);
                    r.value = i64::from(v.0.0);
                    self.append(k, r)?;
                }
            }
            for ((time, row), values) in chunk
                .iter_component_indices(timeline, clear)
                .zip(chunk.iter_component::<re_types_core::components::ClearIsRecursive>(clear))
            {
                let (k, mut r) = make("clear", time.as_i64(), row);
                r.value = i64::from(values.first().is_some_and(|v| v.0.0));
                if r.value != 0 {
                    self.append(
                        Key {
                            kind: "recursive_clear".into(),
                            ..k.clone()
                        },
                        r,
                    )?;
                }
                self.append(k, r)?;
            }
            for ((time, row), values) in chunk
                .iter_component_indices(timeline, reference)
                .zip(chunk.iter_component::<c::EntityPath>(reference))
            {
                ensure!(
                    values.len() <= 1,
                    "Video reference metadata must be singular"
                );
                if let Some(v) = values.first() {
                    let (k, mut r) = make("reference", time.as_i64(), row);
                    r.value =
                        self.reference(EntityPath::parse_forgiving(v.0.as_str()).to_string())?;
                    self.append(k, r)?;
                }
            }
            let native = ["timestamp", "header_stamp"]
                .into_iter()
                .enumerate()
                .find_map(|(i, name)| {
                    let name = TimelineName::from_static_str(name);
                    chunk
                        .timelines()
                        .get(&name)
                        .filter(|c| c.timeline().typ().is_temporal())
                        .map(|_| (name, i as u64 + 1, true))
                })
                .unwrap_or((
                    timeline,
                    0,
                    chunk
                        .timelines()
                        .get(&timeline)
                        .is_some_and(|c| c.timeline().typ().is_temporal()),
                ));
            let mut native_times = chunk.iter_component_indices(native.0, sample);
            for ((time, row), values) in chunk
                .iter_component_indices(timeline, sample)
                .zip(chunk.iter_component::<c::VideoSample>(sample))
            {
                ticket.check()?;
                ensure!(values.len() <= 1, "Video sample metadata must be singular");
                let (k, mut r) = make("packet", time.as_i64(), row);
                let (native_time, native_row) = native_times
                    .next()
                    .context("Missing canonical source clock row")?;
                ensure!(native_row == row, "Canonical video row identity differs");
                let Some(v) = values.first().filter(|v| !v.0.is_empty()) else {
                    let (k, mut r) = make("clear", time.as_i64(), row);
                    r.value = 0;
                    self.append(k, r)?;
                    continue;
                };
                let len = v.0.len() as u64;
                r.aux = len.min(u32::MAX as u64);
                r.value = native_time.as_i64();
                r.aux |= native.1 << 40;
                r.aux |= u64::from(native.2) << 44;
                if len > MAX_PACKET {
                    r.aux |= 1 << 63;
                } else {
                    for code in 0..5 {
                        if let Ok(GopStartDetection::StartOfGop(details)) =
                            re_video::detect_gop_start(&v.0, codec(code)?)
                        {
                            let id = self.config(code, Details::from(details)?)?;
                            let (hk, mut hr) = make(&format!("header{code}"), time.as_i64(), row);
                            hr.value = id;
                            self.append(hk, hr)?;
                            r.aux |= 1 << (32 + code);
                        }
                    }
                }
                self.append(k, r)?;
            }
        }
        Ok(())
    }
    pub(crate) fn finish(
        mut self,
        source_sha256: String,
        source_bytes: u64,
        sort_bytes: usize,
        ticket: &PageTicket,
    ) -> Result<Arc<VideoIndex>> {
        let mut entries = Vec::new();
        for (key, path) in &self.entries {
            ticket.check()?;
            if sort_dedup::<Record>(path, sort_bytes, &self.budget, ticket)? == 0 {
                continue;
            }
            let temporary = path.with_extension("canonical");
            let _io = self.budget.reserve(32768)?;
            let mut reader = BufReader::new(File::open(path)?);
            let mut out = BufWriter::new(File::create(&temporary)?);
            let mut pending: Option<Record> = None;
            // The newest RowId wins each timestamp, exactly as latest_at.
            while let Some(r) = Record::read(&mut reader)? {
                ticket.check()?;
                if let Some(old) = pending
                    && old.time != r.time
                {
                    old.write(&mut out)?;
                }
                pending = Some(r);
            }
            if let Some(r) = pending {
                r.write(&mut out)?;
            }
            out.flush()?;
            drop(out);
            drop(reader);
            std::fs::rename(&temporary, path)?;
            let mut reader = BufReader::new(File::open(path)?);
            let mut out = BufWriter::new(File::create(&temporary)?);
            let mut previous: Option<Record> = None;
            let mut count = 0;
            while let Some(mut r) = Record::read(&mut reader)? {
                ticket.check()?;
                if let Some(old) = previous {
                    r.check = old.check
                        + u64::from(if key.kind == "packet" {
                            r.value <= old.value || (r.aux >> 40 & 31) != (old.aux >> 40 & 31)
                        } else {
                            r.value != old.value
                        });
                }
                r.write(&mut out)?;
                previous = Some(r);
                count += 1;
            }
            out.flush()?;
            drop(out);
            drop(reader);
            std::fs::rename(temporary, path)?;
            entries.push(Entry {
                key: key.clone(),
                file: filename(key)?,
                records: count,
                sha256: file_hash(path, ticket, &self.budget)?,
            });
        }
        // Materialize effective keyframe ordinals once, in bounded streaming
        // work. Queries use binary search, never walk a long GOP/history.
        let packets = entries
            .iter()
            .filter(|e| e.key.kind == "packet")
            .cloned()
            .collect::<Vec<_>>();
        for packet in packets {
            let _io = self.budget.reserve(65536)?;
            let mut reader = BufReader::new(File::open(self.root.join(&packet.file))?);
            let key = Key {
                kind: "key".into(),
                ..packet.key.clone()
            };
            let static_key = Key {
                timeline: String::new(),
                ..key.clone()
            };
            let static_flag = if let Some(path) = self.entries.get(&static_key) {
                let mut f = File::open(path)?;
                f.seek(SeekFrom::End(-(Record::WIDTH as i64)))?;
                Record::read(&mut f)?
            } else {
                None
            };
            let mut key_reader = self
                .entries
                .get(&key)
                .map(File::open)
                .transpose()?
                .map(BufReader::new);
            let mut next_key = if let Some(reader) = key_reader.as_mut() {
                Record::read(reader)?
            } else {
                None
            };
            let mut clear_readers = Vec::new();
            let mut ancestor = Some(EntityPath::parse_forgiving(&packet.key.path));
            while let Some(path) = ancestor {
                ensure!(
                    clear_readers.len() < 256,
                    "Video ancestor metadata bound exceeded"
                );
                let clear = Key {
                    path: path.to_string(),
                    kind: if path.to_string() == packet.key.path {
                        "clear".into()
                    } else {
                        "recursive_clear".into()
                    },
                    ..packet.key.clone()
                };
                if let Some(path) = self.entries.get(&clear) {
                    let mut reader = BufReader::new(File::open(path)?);
                    let next = Record::read(&mut reader)?;
                    clear_readers.push((reader, next));
                }
                ancestor = path.parent();
            }
            let mut latest_key = static_flag;
            let mut outputs = Vec::new();
            for code in 0..5 {
                let key = Key {
                    kind: format!("sync{code}"),
                    ..packet.key.clone()
                };
                let path = self.root.join(filename(&key)?);
                outputs.push((key, path.clone(), BufWriter::new(File::create(path)?), 0u64));
            }
            let mut ordinal = 0i64;
            while let Some(r) = Record::read(&mut reader)? {
                ticket.check()?;
                loop {
                    let clear = clear_readers
                        .iter()
                        .enumerate()
                        .filter_map(|(i, (_, v))| v.map(|v| (i, v)))
                        .min_by_key(|(_, v)| (v.time, v.row));
                    let key_first = match (next_key, clear) {
                        (Some(k), Some((_, c))) => (k.time, k.row) <= (c.time, c.row),
                        (Some(_), None) => true,
                        _ => false,
                    };
                    if key_first {
                        let k = next_key.expect("key selected");
                        // Sparse markers may have a later RowId in a separate
                        // chunk at the same source timestamp as their sample.
                        if k.time > r.time {
                            break;
                        }
                        if static_flag.is_none() {
                            latest_key = Some(k);
                        }
                        next_key = if let Some(reader) = key_reader.as_mut() {
                            Record::read(reader)?
                        } else {
                            None
                        };
                    } else if let Some((i, c)) = clear {
                        if (c.time, c.row) > (r.time, r.row) {
                            break;
                        }
                        if static_flag.is_none() {
                            latest_key = None;
                        }
                        clear_readers[i].1 = Record::read(&mut clear_readers[i].0)?;
                    } else {
                        break;
                    }
                }
                for (code, (_, _, out, count)) in outputs.iter_mut().enumerate() {
                    if latest_key
                        .filter(|key| static_flag.is_some() || key.time == r.time)
                        .map_or(r.aux & (1 << (32 + code)) != 0, |key| key.value != 0)
                    {
                        let sync = Record {
                            value: ordinal,
                            ..r
                        };
                        sync.write(out)?;
                        *count += 1;
                        self.bytes = self
                            .bytes
                            .checked_add(Record::WIDTH as u64)
                            .filter(|v| *v <= self.max_disk_bytes)
                            .context("Video keyframe metadata disk allowance exceeded")?;
                    }
                }
                ordinal += 1;
            }
            for (key, path, mut writer, records) in outputs {
                writer.flush()?;
                drop(writer);
                if records == 0 {
                    std::fs::remove_file(path)?;
                    continue;
                }
                ensure!(
                    entries.len() < MAX_KEYS,
                    "Video index key allowance exceeded"
                );
                let charge = self.budget.reserve(
                    (1024
                        + 3 * (key.store.len()
                            + key.path.len()
                            + key.timeline.len()
                            + key.kind.len())) as u64,
                )?;
                self.charges.push(charge);
                entries.push(Entry {
                    key: key.clone(),
                    file: filename(&key)?,
                    records,
                    sha256: file_hash(&path, ticket, &self.budget)?,
                });
            }
        }
        let manifest = Manifest {
            version: VERSION,
            sdk: PINNED_SDK.into(),
            source_sha256,
            source_bytes,
            entries,
            configurations: self.configurations,
            references: self.references,
        };
        let temporary = self.root.join("video.json.tmp");
        let mut file = BufWriter::new(File::create(&temporary)?);
        serde_json::to_writer(&mut file, &manifest)?;
        file.flush()?;
        drop(file);
        ensure!(
            std::fs::metadata(&temporary)?.len() <= MAX_MANIFEST,
            "Video manifest exceeds bounded metadata allowance"
        );
        ticket.check()?;
        std::fs::rename(temporary, self.root.join("video.json"))?;
        VideoIndex::from_manifest(self.root, manifest, self.budget, self.charges)
    }
}
struct Table {
    file: File,
    count: usize,
}
impl Table {
    fn at(&mut self, index: usize) -> Result<Record> {
        ensure!(index < self.count, "Video ordinal outside source");
        self.file
            .seek(SeekFrom::Start(index as u64 * Record::WIDTH as u64))?;
        Record::read(&mut self.file)?.context("Truncated video source index")
    }
    fn upper(&mut self, time: i64) -> Result<usize> {
        let (mut low, mut high) = (0, self.count);
        while low < high {
            let mid = low + (high - low) / 2;
            if self.at(mid)?.time <= time {
                low = mid + 1
            } else {
                high = mid
            }
        }
        Ok(low)
    }
}
pub(crate) struct VideoIndex {
    root: PathBuf,
    manifest: Manifest,
    lookup: BTreeMap<Key, usize>,
    budget: Arc<PageBudget>,
    _charges: Vec<Arc<PageCharge>>,
    verified: Mutex<BTreeSet<String>>,
    pub(crate) disk_bytes: u64,
}
impl VideoIndex {
    fn from_manifest(
        root: PathBuf,
        manifest: Manifest,
        budget: Arc<PageBudget>,
        charges: Vec<Arc<PageCharge>>,
    ) -> Result<Arc<Self>> {
        let lookup = manifest
            .entries
            .iter()
            .enumerate()
            .map(|(i, e)| (e.key.clone(), i))
            .collect();
        let disk_bytes = manifest
            .entries
            .iter()
            .map(|e| e.records * Record::WIDTH as u64)
            .sum();
        Ok(Arc::new(Self {
            root,
            manifest,
            lookup,
            budget,
            _charges: charges,
            verified: Mutex::new(BTreeSet::new()),
            disk_bytes,
        }))
    }
    pub(crate) fn open(
        root: &Path,
        source_sha256: &str,
        source_bytes: u64,
        max_disk_bytes: u64,
        budget: Arc<PageBudget>,
        ticket: &PageTicket,
    ) -> Result<Option<Arc<Self>>> {
        let path = root.join("video.json");
        if !path.exists() {
            return Ok(None);
        }
        ticket.check()?;
        let size = std::fs::metadata(&path)?.len();
        ensure!(
            size <= MAX_MANIFEST,
            "Video manifest exceeds metadata allowance"
        );
        let charge = budget.reserve(
            size.checked_mul(8)
                .and_then(|s| s.checked_add(1024 * 1024))
                .context("Video manifest allocation overflow")?,
        )?;
        let manifest: Manifest = serde_json::from_reader(BufReader::new(File::open(path)?))?;
        ensure!(
            manifest.version == VERSION
                && manifest.sdk == PINNED_SDK
                && manifest.source_sha256 == source_sha256
                && manifest.source_bytes == source_bytes,
            "Video index belongs to another source/SDK"
        );
        ensure!(
            manifest.entries.len() <= MAX_KEYS
                && manifest.configurations.len() <= MAX_CATALOG
                && manifest.references.len() <= MAX_CATALOG,
            "Video index metadata allowance exceeded"
        );
        let mut seen = BTreeSet::new();
        let mut bytes = 0u64;
        for entry in &manifest.entries {
            ticket.check()?;
            ensure!(
                entry.file == filename(&entry.key)?
                    && seen.insert(entry.key.clone())
                    && entry.records > 0
                    && entry.sha256.len() == 64
                    && entry.sha256.bytes().all(|b| b.is_ascii_hexdigit()),
                "Malformed/duplicate video metadata entry"
            );
            let size = entry
                .records
                .checked_mul(Record::WIDTH as u64)
                .context("Video index size overflow")?;
            ensure!(
                std::fs::metadata(root.join(&entry.file))?.len() == size,
                "Truncated video index"
            );
            ensure!(
                file_hash(&root.join(&entry.file), ticket, &budget)? == entry.sha256,
                "Corrupted video metadata checksum"
            );
            bytes = bytes
                .checked_add(size)
                .filter(|v| *v <= max_disk_bytes)
                .context("Video metadata disk allowance exceeded")?;
        }
        for config in &manifest.configurations {
            config.decoded()?;
            ensure!(
                config.codec_string.len() <= 256,
                "Invalid codec string bound"
            );
        }
        ensure!(
            manifest.references.iter().all(|r| r.len() <= 4096),
            "Invalid video reference bound"
        );
        Ok(Some(Self::from_manifest(
            root.into(),
            manifest,
            budget,
            vec![charge],
        )?))
    }
    fn table(&self, key: &Key, ticket: &PageTicket) -> Result<Option<Table>> {
        ticket.check()?;
        let Some(&i) = self.lookup.get(key) else {
            return Ok(None);
        };
        let entry = &self.manifest.entries[i];
        let mut verified = self
            .verified
            .lock()
            .map_err(|_| anyhow::anyhow!("Video verification lock poisoned"))?;
        if !verified.contains(&entry.file) {
            ensure!(
                file_hash(&self.root.join(&entry.file), ticket, &self.budget)? == entry.sha256,
                "Corrupted video metadata checksum"
            );
            verified.insert(entry.file.clone());
        }
        Ok(Some(Table {
            file: File::open(self.root.join(&entry.file))?,
            count: usize::try_from(entry.records)?,
        }))
    }
    fn latest(
        &self,
        store: &str,
        timeline: &str,
        path: &str,
        kind: &str,
        cursor: i64,
        ticket: &PageTicket,
    ) -> Result<Option<Record>> {
        let key = Key {
            store: store.into(),
            timeline: String::new(),
            path: path.into(),
            kind: kind.into(),
        };
        if let Some(mut table) = self.table(&key, ticket)? {
            return table.at(table.count - 1).map(Some);
        }
        let key = Key {
            timeline: timeline.into(),
            ..key
        };
        let Some(mut table) = self.table(&key, ticket)? else {
            return Ok(None);
        };
        let end = table.upper(cursor)?;
        if end == 0 {
            Ok(None)
        } else {
            table.at(end - 1).map(Some)
        }
    }
    /// Explicit source asset dependency; the referenced path never becomes a visible member.
    pub(crate) fn reference_dependency(
        &self,
        store: &str,
        timeline: &str,
        path: &str,
        cursor: i64,
        ticket: &PageTicket,
    ) -> Result<Option<(String, ChunkId)>> {
        let Some(row) = self.latest(store, timeline, path, "reference", cursor, ticket)? else {
            return Ok(None);
        };
        Ok(Some((
            self.manifest
                .references
                .get(usize::try_from(row.value)?)
                .context("Invalid indexed video reference")?
                .clone(),
            ChunkId::from_u128(row.chunk),
        )))
    }
    pub(crate) fn select(
        self: &Arc<Self>,
        store: &str,
        timeline: &str,
        path: &str,
        cursor: i64,
        reference_pts: Option<i64>,
        ticket: &PageTicket,
    ) -> Result<Option<VideoSelection>> {
        let packet_key = Key {
            store: store.into(),
            timeline: timeline.into(),
            path: path.into(),
            kind: "packet".into(),
        };
        let Some(mut packets) = self.table(&packet_key, ticket)? else {
            return Ok(None);
        };
        let _query = self.budget.reserve(65536)?;
        let mut low = STATIC;
        let mut high = i64::MAX;
        let mut dependencies = BTreeSet::new();
        let mut ancestor = Some(EntityPath::parse_forgiving(path));
        let mut depth = 0;
        while let Some(current) = ancestor {
            depth += 1;
            ensure!(depth <= 256, "Video ancestor depth exceeds bound");
            let clear = Key {
                store: store.into(),
                timeline: timeline.into(),
                path: current.to_string(),
                kind: if current.to_string() == path {
                    "clear".into()
                } else {
                    "recursive_clear".into()
                },
            };
            if let Some(mut table) = self.table(&clear, ticket)? {
                let middle = table.upper(cursor)?;
                if middle > 0 {
                    let r = table.at(middle - 1)?;
                    low = low.max(r.time);
                    dependencies.insert(ChunkId::from_u128(r.chunk));
                }
                if middle < table.count {
                    high = high.min(table.at(middle)?.time);
                }
            }
            ancestor = current.parent();
        }
        let start = if low == STATIC {
            0
        } else {
            packets.upper(low.saturating_sub(1))?
        };
        let end = if high == i64::MAX {
            packets.count
        } else {
            packets.upper(high.saturating_sub(1))?
        };
        if start >= end {
            return Ok(None);
        }
        let first = packets.at(start)?;
        let last = packets.at(end - 1)?;
        ensure!(
            first.check == last.check,
            "Video PTS/source clock changes inside a clear lifetime"
        );
        let selected = if let Some(pts) = reference_pts {
            ensure!(
                first.aux & (1 << 44) != 0,
                "VideoFrameReference cannot map ns to sequence video"
            );
            let (mut l, mut h) = (start, end);
            while l < h {
                let m = l + (h - l) / 2;
                if packets.at(m)?.value <= pts {
                    l = m + 1
                } else {
                    h = m
                }
            }
            l
        } else {
            packets.upper(cursor)?.min(end)
        };
        if selected <= start {
            return Ok(None);
        }
        let selected = selected - 1;
        let target = packets.at(selected)?;
        let code = self
            .latest(store, timeline, path, "codec", cursor, ticket)?
            .context("VideoStream needs indexed codec")?;
        ensure!(
            code.time == STATIC || code.time >= low,
            "Video codec cleared before current lifetime"
        );
        let codec_code = u8::try_from(code.value)?;
        codec(codec_code)?;
        dependencies.insert(ChunkId::from_u128(code.chunk));
        if code.time != STATIC {
            let key = Key {
                kind: "codec".into(),
                ..packet_key.clone()
            };
            if let Some(mut table) = self.table(&key, ticket)? {
                let a = table.upper(first.time)?;
                let b = table.upper(last.time)?;
                ensure!(
                    a > 0 && b > 0 && table.at(a - 1)?.check == table.at(b - 1)?.check,
                    "Video codec changes require a Clear boundary"
                );
            }
        }
        let hkind = format!("header{codec_code}");
        let header_key = Key {
            kind: hkind,
            ..packet_key.clone()
        };
        let Some(mut headers) = self.table(&header_key, ticket)? else {
            anyhow::bail!("No video keyframe supplies codec configuration")
        };
        let hs = headers.upper(first.time.saturating_sub(1))?;
        let he = headers.upper(last.time)?;
        ensure!(hs < he, "No codec header in current video lifetime");
        let header = headers.at(hs)?;
        let final_header = headers.at(he - 1)?;
        ensure!(
            header.check == final_header.check,
            "Video configuration changes require a Clear boundary"
        );
        let details = self
            .manifest
            .configurations
            .get(usize::try_from(header.value)?)
            .context("Invalid video codec configuration index")?
            .decoded()?;
        dependencies.insert(ChunkId::from_u128(header.chunk));
        let clock = match first.aux >> 40 & 15 {
            0 => timeline,
            1 => "timestamp",
            2 => "header_stamp",
            _ => anyhow::bail!("Invalid video native source clock"),
        }
        .to_owned();
        Ok(Some(VideoSelection {
            index: self.clone(),
            packet_key,
            start,
            end,
            target_index: selected - start,
            target_pts: target.value,
            codec: codec_code,
            details,
            first_row: RowId::from_u128(first.row).to_string(),
            clock,
            temporal: first.aux & (1 << 44) != 0,
            dependencies,
            ticket: ticket.clone(),
            _charge: _query,
        }))
    }
}
pub(crate) struct VideoSelection {
    index: Arc<VideoIndex>,
    packet_key: Key,
    start: usize,
    end: usize,
    pub(crate) target_index: usize,
    pub(crate) target_pts: i64,
    pub(crate) codec: u8,
    pub(crate) details: VideoEncodingDetails,
    pub(crate) first_row: String,
    pub(crate) clock: String,
    pub(crate) temporal: bool,
    dependencies: BTreeSet<ChunkId>,
    ticket: PageTicket,
    _charge: Arc<PageCharge>,
}
#[derive(Clone, Copy)]
pub(crate) struct Packet {
    pub(crate) time: i64,
    pub(crate) pts: i64,
    pub(crate) row_id: RowId,
    pub(crate) chunk_id: ChunkId,
    pub(crate) keyframe: bool,
    pub(crate) bytes: u64,
}
impl VideoSelection {
    pub(crate) fn len(&self) -> usize {
        self.end - self.start
    }
    pub(crate) fn row(&self, index: usize) -> Result<Packet> {
        self.ticket.check()?;
        ensure!(index < self.len(), "Video source ordinal outside lifetime");
        let _query = self.index.budget.reserve(16384)?;
        let mut table = self
            .index
            .table(&self.packet_key, &self.ticket)?
            .context("Missing indexed video packet table")?;
        let r = table.at(self.start + index)?;
        ensure!(
            r.aux & (1 << 63) == 0,
            "Video packet exceeds bounded delivery limit"
        );
        let key = Key {
            kind: format!("sync{}", self.codec),
            ..self.packet_key.clone()
        };
        let keyframe = if let Some(mut table) = self.index.table(&key, &self.ticket)? {
            let end = table.upper(r.time)?;
            end > 0 && table.at(end - 1)?.value == i64::try_from(self.start + index)?
        } else {
            false
        };
        Ok(Packet {
            time: r.time,
            pts: r.value,
            row_id: RowId::from_u128(r.row),
            chunk_id: ChunkId::from_u128(r.chunk),
            keyframe,
            bytes: r.aux & u32::MAX as u64,
        })
    }
    pub(crate) fn seek_start(&self) -> Result<usize> {
        let target = self.row(self.target_index)?;
        let key = Key {
            kind: format!("sync{}", self.codec),
            ..self.packet_key.clone()
        };
        let mut table = self
            .index
            .table(&key, &self.ticket)?
            .context("No preceding video keyframe")?;
        let end = table.upper(target.time)?;
        ensure!(end > 0, "No preceding video keyframe");
        let global = usize::try_from(table.at(end - 1)?.value)?;
        ensure!(
            global >= self.start && global < self.end,
            "No preceding keyframe in current video lifetime"
        );
        Ok(global - self.start)
    }
    pub(crate) fn dependencies(
        &self,
        from: Option<usize>,
        max_samples: usize,
        max_bytes: usize,
        ticket: &PageTicket,
    ) -> Result<BTreeSet<ChunkId>> {
        ensure!(
            (1..=4096).contains(&max_samples) && (1..=64 * 1024 * 1024).contains(&max_bytes),
            "Invalid bounded video page request"
        );
        let start = from.map(Ok).unwrap_or_else(|| self.seek_start())?;
        ensure!(
            start <= self.len(),
            "Video continuation ordinal outside source"
        );
        let _query = self.index.budget.reserve(
            (max_samples as u64)
                .saturating_mul(128)
                .saturating_add(16384),
        )?;
        let mut chunks = self.dependencies.clone();
        let mut bytes = 0u64;
        for ordinal in start..self.len().min(start.saturating_add(max_samples)) {
            ticket.check()?;
            let row = self.row(ordinal)?;
            let needed = row.bytes + 16;
            if bytes + needed > max_bytes as u64 {
                ensure!(
                    bytes > 0,
                    "Single video packet exceeds page delivery byte budget"
                );
                break;
            }
            bytes += needed;
            chunks.insert(row.chunk_id);
        }
        Ok(chunks)
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::super::budget::PageGeneration;
    use super::*;
    pub(crate) const BASE: i64 = 1_700_000_000_000_000_001;
    pub(crate) fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("paged-video-ordinal-fixture").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static("video/main", &a::VideoStream::new(c::VideoCodec::AV1))?;
        for frame in 0..120i64 {
            rec.set_time(
                "recording",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                    BASE + frame * 33_333_333 + 1_000_000,
                ),
            );
            rec.set_time(
                "timestamp",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(BASE + frame * 33_333_333),
            );
            if frame == 90 {
                rec.log("video", &a::Clear::recursive())?;
                rec.flush_blocking()?;
            }
            rec.log(
                "video/main",
                &a::VideoStream::update_fields()
                    .with_sample(
                        if frame % 30 == 0 {
                            re_video::AV1_TEST_KEYFRAME
                        } else {
                            re_video::AV1_TEST_INTER_FRAME
                        }
                        .to_vec(),
                    )
                    .with_is_keyframe(frame % 30 == 0),
            )?;
            rec.flush_blocking()?;
        }
        rec.log_static(
            "panel/reference",
            &a::VideoFrameReference::new(c::VideoTimestamp::from(
                re_sdk_types::encodings::VideoTimestamp(0),
            ))
            .with_video_reference("assets/movie"),
        )?;
        rec.flush_blocking()?;
        Ok(memory.take())
    }
    fn build(
        root: &Path,
        budget: Arc<PageBudget>,
        ticket: &PageTicket,
    ) -> Result<(Arc<VideoIndex>, String)> {
        let mut writer = VideoIndexBuilder::new(root, budget, 64 * 1024 * 1024)?;
        let mut store = None;
        // Deliberately reverse transport order: chronology comes from recorded
        // indices/RowIds, not callback order or currently loaded pages.
        for message in fixture()?.into_iter().rev() {
            if let re_log_msg::LogMsg::ArrowMsg(id, msg) = message {
                let chunk = Chunk::from_arrow_msg(&msg)?;
                writer.consume(&id.to_string(), &chunk, ticket)?;
                store = Some(id.to_string());
            }
        }
        Ok((
            writer.finish("a".repeat(64), 12345, 4096, ticket)?,
            store.context("No source chunks")?,
        ))
    }
    #[test]
    fn sparse_key_markers_do_not_turn_interframes_into_keyframes() -> Result<()> {
        for first_key in [true, false] {
            let temp = tempfile::tempdir()?;
            let budget = PageBudget::new(32 * 1024 * 1024)?;
            let generation = PageGeneration::default();
            let ticket = generation.next();
            let mut builder = VideoIndexBuilder::new(temp.path(), budget, 64 * 1024 * 1024)?;
            let mut store = None;
            for message in crate::video::sparse_key_tests::fixture_with_first_key(first_key)?
                .into_iter()
                .rev()
            {
                if let re_log_msg::LogMsg::ArrowMsg(id, msg) = message {
                    let chunk = Chunk::from_arrow_msg(&msg)?;
                    builder.consume(&id.to_string(), &chunk, &ticket)?;
                    store = Some(id.to_string());
                }
            }
            let index = builder.finish("c".repeat(64), 1, 4096, &ticket)?;
            let store = store.context("Missing sparse source")?;
            for target in [30, 59, 10, 85, 30, 60] {
                let selection = index
                    .select(&store, "frame", "/video", target, None, &ticket)?
                    .unwrap();
                assert_eq!(selection.target_pts, target);
                if !first_key && target < 60 {
                    assert!(selection.seek_start().is_err());
                } else {
                    assert_eq!(selection.seek_start()?, if target >= 60 { 60 } else { 0 });
                }
                for ordinal in 0..90 {
                    assert_eq!(
                        selection.row(ordinal)?.keyframe,
                        (first_key && ordinal == 0) || ordinal == 60
                    );
                }
            }
        }
        Ok(())
    }

    #[test]
    fn global_ordinals_native_pts_keyframes_clear_reverse_and_continuation_are_bounded()
    -> Result<()> {
        let temp = tempfile::tempdir()?;
        let budget = PageBudget::new(32 * 1024 * 1024)?;
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let (index, store) = build(temp.path(), budget.clone(), &ticket)?;
        let t = BASE + 55 * 33_333_333 + 1_000_000;
        let selected = index
            .select(&store, "recording", "/video/main", t, None, &ticket)?
            .context("No indexed selection")?;
        assert_eq!(selected.len(), 90);
        assert_eq!(selected.target_index, 55);
        assert_eq!(selected.target_pts, BASE + 55 * 33_333_333);
        assert_eq!(selected.clock, "timestamp");
        assert_eq!(selected.seek_start()?, 30);
        assert_eq!(selected.row(30)?.pts, BASE + 30 * 33_333_333);
        let a = selected.dependencies(None, 8, 8 * 1024 * 1024, &ticket)?;
        let b = selected.dependencies(Some(38), 8, 8 * 1024 * 1024, &ticket)?;
        assert!(a.len() < 20 && b.len() < 20);
        assert!(b.contains(&selected.row(38)?.chunk_id));
        assert!(!b.contains(&selected.row(30)?.chunk_id));
        let before = index
            .select(
                &store,
                "recording",
                "/video/main",
                BASE + 10 * 33_333_333 + 1_000_000,
                None,
                &ticket,
            )?
            .unwrap();
        assert_eq!(before.target_index, 10);
        assert_eq!(before.seek_start()?, 0);
        assert_eq!(before.first_row, selected.first_row);
        let after = index
            .select(
                &store,
                "recording",
                "/video/main",
                BASE + 100 * 33_333_333 + 1_000_000,
                None,
                &ticket,
            )?
            .unwrap();
        assert_eq!(after.len(), 30);
        assert_eq!(after.target_index, 10);
        assert_eq!(after.seek_start()?, 0);
        assert_ne!(after.first_row, selected.first_row);
        let paired = index
            .select(
                &store,
                "recording",
                "/video/main",
                t,
                Some(BASE + 44 * 33_333_333),
                &ticket,
            )?
            .unwrap();
        assert_eq!(paired.target_index, 44);
        let reference = index
            .reference_dependency(&store, "recording", "/panel/reference", t, &ticket)?
            .unwrap();
        assert_eq!(reference.0, "/assets/movie");
        assert!(budget.peak() < 32 * 1024 * 1024);
        assert!(index.disk_bytes < 1024 * 1024);
        generation.cancel();
        assert!(selected.row(0).is_err());
        Ok(())
    }
    #[test]
    fn checksummed_cache_source_binding_cancellation_and_leases_are_enforced() -> Result<()> {
        let temp = tempfile::tempdir()?;
        let budget = PageBudget::new(32 * 1024 * 1024)?;
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let (index, store) = build(temp.path(), budget.clone(), &ticket)?;
        assert!(
            VideoIndex::open(
                temp.path(),
                &"b".repeat(64),
                12345,
                64 * 1024 * 1024,
                budget.clone(),
                &ticket
            )
            .is_err()
        );
        drop(index);
        let loaded = VideoIndex::open(
            temp.path(),
            &"a".repeat(64),
            12345,
            64 * 1024 * 1024,
            budget.clone(),
            &ticket,
        )?
        .unwrap();
        let selected = loaded
            .select(
                &store,
                "recording",
                "/video/main",
                BASE + 55 * 33_333_333 + 1_000_000,
                None,
                &ticket,
            )?
            .unwrap();
        let held = budget.used();
        drop(loaded);
        assert_eq!(
            budget.used(),
            held,
            "Source metadata must remain charged while a query leases it"
        );
        drop(selected);
        assert_eq!(budget.used(), 0);
        let loaded = VideoIndex::open(
            temp.path(),
            &"a".repeat(64),
            12345,
            64 * 1024 * 1024,
            budget.clone(),
            &ticket,
        )?
        .unwrap();
        let packet = loaded
            .manifest
            .entries
            .iter()
            .find(|e| e.key.kind == "packet" && e.key.timeline == "recording")
            .unwrap();
        let path = temp.path().join(&packet.file);
        let mut bytes = std::fs::read(&path)?;
        bytes[40] ^= 1;
        std::fs::write(path, bytes)?;
        assert!(
            loaded
                .select(
                    &store,
                    "recording",
                    "/video/main",
                    BASE + 55 * 33_333_333 + 1_000_000,
                    None,
                    &ticket
                )
                .is_err()
        );
        drop(loaded);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
}
