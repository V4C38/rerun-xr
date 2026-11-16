//! Bounded state packs and paged indexes. Writers retain only the current scene and one page per index.
use crate::{
    MAX_CHAIN, MAX_JSON, PackageReader, PackageWriter,
    index::{self, Kind, StateRecord},
    json_bytes,
    state::{Checkpoint, Delta, EntityKey},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;

// State files are authenticated before their first range read on the headset.
// Keep that work small without changing blob-pack layout or the v1 format.
const STATE_PACK_BYTES: usize = 512 * 1024;

#[derive(Clone, Debug, Eq, PartialEq, Serialize, Deserialize)]
pub struct Page {
    pub file_id: u32,
    pub first: String,
    pub last: String,
    pub count: u32,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct TimelineDirectory {
    pub timeline_id: String,
    pub range: [String; 2],
    pub checkpoints: Vec<Page>,
    pub transitions: Vec<Page>,
    pub steps: Vec<Page>,
}
impl TimelineDirectory {
    pub fn validate(&self) -> Result<[i64; 2]> {
        let range = [self.range[0].parse()?, self.range[1].parse()?];
        ensure!(
            range[0] <= range[1] && !self.timeline_id.is_empty(),
            "Invalid timeline range/identity"
        );
        for pages in [&self.checkpoints, &self.transitions, &self.steps] {
            let mut previous = None;
            for page in pages {
                let first: i64 = page.first.parse()?;
                let last: i64 = page.last.parse()?;
                ensure!(
                    page.count > 0
                        && first <= last
                        && first >= range[0]
                        && last <= range[1]
                        && previous.is_none_or(|t| t < first),
                    "Invalid/overlapping timeline index pages"
                );
                previous = Some(last);
            }
        }
        ensure!(
            self.checkpoints
                .first()
                .is_some_and(|page| page.first == self.range[0]),
            "Missing initial checkpoint"
        );
        Ok(range)
    }
}

struct IndexWriter {
    kind: Kind,
    name: &'static str,
    records: Vec<u8>,
    first: Option<i64>,
    last: Option<i64>,
    pages: Vec<Page>,
}
impl IndexWriter {
    fn new(kind: Kind, name: &'static str) -> Self {
        Self {
            kind,
            name,
            records: vec![],
            first: None,
            last: None,
            pages: vec![],
        }
    }
    fn append(
        &mut self,
        writer: &mut PackageWriter,
        prefix: &str,
        record: &StateRecord,
    ) -> Result<()> {
        ensure!(
            self.last.is_none_or(|time| time < record.time),
            "Unsorted index records"
        );
        if self.records.len() + self.kind.stride() > index::PAGE_BYTES {
            self.flush(writer, prefix)?;
        }
        self.first.get_or_insert(record.time);
        self.last = Some(record.time);
        if self.kind == Kind::Steps {
            self.records.extend(record.time.to_le_bytes());
        } else {
            record.write(&mut self.records);
        }
        Ok(())
    }
    fn flush(&mut self, writer: &mut PackageWriter, prefix: &str) -> Result<()> {
        if self.records.is_empty() {
            return Ok(());
        }
        let file_id = writer.write(
            &format!("{prefix}/{}-{:04}.idx", self.name, self.pages.len()),
            &index::encode(self.kind, &self.records)?,
        )?;
        self.pages.push(Page {
            file_id,
            first: self.first.take().unwrap().to_string(),
            last: self.last.unwrap().to_string(),
            count: (self.records.len() / self.kind.stride()) as u32,
        });
        self.records.clear();
        Ok(())
    }
}

pub struct TimelineWriter<'a> {
    writer: &'a mut PackageWriter,
    prefix: String,
    timeline: String,
    range: [i64; 2],
    current: Option<Checkpoint>,
    last_input: Option<i64>,
    ordinal: u64,
    chain_count: usize,
    chain_bytes: usize,
    pack: Vec<u8>,
    pack_number: usize,
    pending: Vec<(bool, StateRecord)>,
    checkpoints: IndexWriter,
    transitions: IndexWriter,
    steps: IndexWriter,
}
impl<'a> TimelineWriter<'a> {
    pub fn new(
        writer: &'a mut PackageWriter,
        timeline_number: u32,
        timeline: String,
        range: [i64; 2],
    ) -> Result<Self> {
        ensure!(
            range[0] <= range[1] && !timeline.is_empty(),
            "Invalid timeline"
        );
        Ok(Self {
            writer,
            prefix: format!("timelines/{timeline_number:04}"),
            timeline,
            range,
            current: None,
            last_input: None,
            ordinal: 0,
            chain_count: 0,
            chain_bytes: 0,
            pack: vec![],
            pack_number: 0,
            pending: vec![],
            checkpoints: IndexWriter::new(Kind::Checkpoints, "checkpoints"),
            transitions: IndexWriter::new(Kind::Transitions, "transitions"),
            steps: IndexWriter::new(Kind::Steps, "steps"),
        })
    }

    pub fn append(&mut self, scene: Value, blueprint: Value, provenance: Value) -> Result<()> {
        let time = scene["t"].as_i64().context("Missing exact scene clock")?;
        ensure!(
            time >= self.range[0]
                && time <= self.range[1]
                && self.last_input.is_none_or(|last| last < time),
            "Scene outside range or unsorted"
        );
        ensure!(
            self.current.is_some() || time == self.range[0],
            "First scene must start at timeline minimum"
        );
        let mut next = Checkpoint {
            timeline_id: self.timeline.clone(),
            t: time,
            next_ordinal: self.ordinal,
            scene,
            blueprint,
            provenance,
        };
        next.validate()?;
        let mut checkpoint = self.current.is_none();
        let mut delta_bytes = None;
        if let Some(previous) = &self.current {
            let mut old_scene = previous.scene.clone();
            old_scene["t"] = Value::from(time);
            if old_scene == next.scene
                && previous.blueprint == next.blueprint
                && previous.provenance == next.provenance
            {
                self.last_input = Some(time);
                return Ok(());
            }
            let old = super::state::entity_map(&previous.scene)?;
            let new = super::state::entity_map(&next.scene)?;
            // Frozen-profile top-level admission metadata can change only through a full checkpoint.
            let mut old_metadata = old_scene.clone();
            let mut new_metadata = next.scene.clone();
            for name in ["entities", "pinholes", "decimated"] {
                old_metadata
                    .as_object_mut()
                    .context("Invalid scene")?
                    .remove(name);
                new_metadata
                    .as_object_mut()
                    .context("Invalid scene")?
                    .remove(name);
            }
            checkpoint |= old_metadata != new_metadata;
            let delta = Delta {
                timeline_id: self.timeline.clone(),
                t: time,
                ordinal: self.ordinal,
                replace_entities: new
                    .iter()
                    .filter(|(key, value)| old.get(key) != Some(*value))
                    .map(|(_, value)| value.clone())
                    .collect(),
                remove_keys: old
                    .keys()
                    .filter(|key| !new.contains_key(key))
                    .copied()
                    .collect::<Vec<EntityKey>>(),
                pinholes: if previous.scene.get("pinholes") != next.scene.get("pinholes") {
                    Some(
                        next.scene
                            .get("pinholes")
                            .map(|v| serde_json::from_value(v.clone()))
                            .transpose()?
                            .unwrap_or_default(),
                    )
                } else {
                    None
                },
                blueprint: (previous.blueprint != next.blueprint).then(|| next.blueprint.clone()),
                decimated: if previous.scene.get("decimated") != next.scene.get("decimated") {
                    Some(
                        next.scene
                            .get("decimated")
                            .map(|v| serde_json::from_value(v.clone()))
                            .transpose()?
                            .unwrap_or_default(),
                    )
                } else {
                    None
                },
                provenance_updates: next.provenance.clone(),
            };
            // An oversized transaction is represented by a checkpoint, never an oversized JSON record.
            let bytes = crate::canonical_json_bytes(&delta)?;
            checkpoint |=
                // Bound random-access work at high playback multipliers. The wire
                // reader still accepts the v1 maximum of 256 for existing packages.
                self.chain_count == 1 || self.chain_bytes + bytes.len() > MAX_JSON;
            delta_bytes = Some(bytes);
        }
        if self.current.is_some() {
            self.ordinal = self
                .ordinal
                .checked_add(1)
                .context("Transition ordinal exhausted")?;
        }
        next.next_ordinal = self.ordinal;
        let bytes = if checkpoint {
            self.chain_count = 0;
            self.chain_bytes = 0;
            json_bytes(&next)?
        } else {
            let bytes = delta_bytes.context("Missing delta")?;
            ensure!(bytes.len() <= MAX_JSON, "Delta exceeds4MiB");
            self.chain_count += 1;
            self.chain_bytes += bytes.len();
            bytes
        };
        if self.pack.len() + bytes.len() > STATE_PACK_BYTES {
            self.flush_pack()?;
        }
        let record = StateRecord {
            time,
            ordinal: if checkpoint {
                self.ordinal
            } else {
                self.ordinal - 1
            },
            file_id: 0,
            length: bytes.len() as u32,
            offset: self.pack.len() as u64,
        };
        self.pack.extend(bytes);
        self.pending.push((checkpoint, record));
        self.current = Some(next);
        self.last_input = Some(time);
        Ok(())
    }

    pub fn source_step(&mut self, time: i64) -> Result<()> {
        ensure!(
            time >= self.range[0] && time <= self.range[1],
            "Step outside timeline"
        );
        self.steps.append(
            self.writer,
            &self.prefix,
            &StateRecord {
                time,
                ordinal: 0,
                file_id: 0,
                length: 0,
                offset: 0,
            },
        )
    }
    fn flush_pack(&mut self) -> Result<()> {
        if self.pack.is_empty() {
            return Ok(());
        }
        let id = self.writer.write(
            &format!("{}/state-{:04}.pack", self.prefix, self.pack_number),
            &self.pack,
        )?;
        self.pack_number += 1;
        for (checkpoint, mut record) in self.pending.drain(..) {
            record.file_id = id;
            if checkpoint {
                self.checkpoints
                    .append(self.writer, &self.prefix, &record)?;
            } else {
                self.transitions
                    .append(self.writer, &self.prefix, &record)?;
            }
        }
        self.pack.clear();
        Ok(())
    }
    pub fn finish(mut self) -> Result<u32> {
        ensure!(self.current.is_some(), "Timeline has no initial state");
        self.flush_pack()?;
        self.checkpoints.flush(self.writer, &self.prefix)?;
        self.transitions.flush(self.writer, &self.prefix)?;
        self.steps.flush(self.writer, &self.prefix)?;
        let directory = TimelineDirectory {
            timeline_id: self.timeline,
            range: self.range.map(|t| t.to_string()),
            checkpoints: self.checkpoints.pages,
            transitions: self.transitions.pages,
            steps: self.steps.pages,
        };
        directory.validate()?;
        self.writer.write(
            &format!("{}/directory.json", self.prefix),
            &json_bytes(&directory)?,
        )
    }
}

pub fn read_directory(reader: &PackageReader, file_id: u32) -> Result<TimelineDirectory> {
    let file = reader.file(file_id)?;
    let directory: TimelineDirectory = reader.read_json(file_id, 0, file.length.try_into()?)?;
    directory.validate()?;
    Ok(directory)
}

pub(crate) fn page_records(
    reader: &PackageReader,
    page: &Page,
    kind: Kind,
) -> Result<Vec<StateRecord>> {
    let file = reader.file(page.file_id)?;
    ensure!(
        file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
        "Index file exceeds page bound"
    );
    let bytes = reader.read(file.id, 0, file.length as usize)?;
    let records = index::decode(&bytes, kind)?
        .chunks_exact(32)
        .map(StateRecord::read)
        .collect::<Result<Vec<_>>>()?;
    ensure!(
        records.len() == page.count as usize
            && records.windows(2).all(|r| r[0].time < r[1].time)
            && records
                .first()
                .is_some_and(|r| r.time.to_string() == page.first)
            && records
                .last()
                .is_some_and(|r| r.time.to_string() == page.last),
        "Index directory/ordering mismatch"
    );
    for r in &records {
        ensure!(
            r.length as usize <= MAX_JSON
                && r.offset
                    .checked_add(u64::from(r.length))
                    .is_some_and(|end| reader.file(r.file_id).is_ok_and(|file| end <= file.length)),
            "State record outside file"
        );
    }
    Ok(records)
}

/// Bounded forward reconstruction for exhaustive verification and ordered source probes.
/// Random/reverse targets restart from their original checkpoint. The independent
/// `reconstruct` path remains unchanged as an equivalence oracle.
pub struct TimelineCursor<'a> {
    reader: &'a PackageReader,
    directory: &'a TimelineDirectory,
    range: [i64; 2],
    checkpoint_page: Option<(Page, Vec<StateRecord>)>,
    transition_page: Option<(Page, Vec<StateRecord>)>,
    state: Option<Checkpoint>,
    checkpoint: Option<i64>,
    chain_count: usize,
    chain_bytes: usize,
    applied: u64,
}
impl<'a> TimelineCursor<'a> {
    pub fn new(reader: &'a PackageReader, directory: &'a TimelineDirectory) -> Result<Self> {
        Ok(Self {
            reader,
            directory,
            range: directory.validate()?,
            checkpoint_page: None,
            transition_page: None,
            state: None,
            checkpoint: None,
            chain_count: 0,
            chain_bytes: 0,
            applied: 0,
        })
    }
    /// Number of actual delta applications, independent of duplicate/interior probes.
    pub fn applied_transitions(&self) -> u64 {
        self.applied
    }
    fn records(&mut self, page: &Page, kind: Kind) -> Result<&[StateRecord]> {
        let cache = if kind == Kind::Checkpoints {
            &mut self.checkpoint_page
        } else {
            &mut self.transition_page
        };
        if cache.as_ref().is_none_or(|(cached, _)| cached != page) {
            *cache = Some((page.clone(), page_records(self.reader, page, kind)?));
        }
        Ok(&cache.as_ref().expect("loaded bounded page").1)
    }
    pub fn at(&mut self, target: i64) -> Result<&Checkpoint> {
        ensure!(
            target >= self.range[0] && target <= self.range[1],
            "Target outside timeline"
        );
        let page = self
            .directory
            .checkpoints
            .iter()
            .rev()
            .find(|p| p.first.parse::<i64>().is_ok_and(|t| t <= target))
            .context("Missing checkpoint page")?
            .clone();
        let checkpoint = self
            .records(&page, Kind::Checkpoints)?
            .iter()
            .rev()
            .find(|r| r.time <= target)
            .context("Missing checkpoint")?
            .clone();
        if self.checkpoint != Some(checkpoint.time)
            || self.state.as_ref().is_none_or(|state| state.t > target)
        {
            let state: Checkpoint = self.reader.read_json(
                checkpoint.file_id,
                checkpoint.offset,
                checkpoint.length as usize,
            )?;
            state.validate()?;
            ensure!(
                state.timeline_id == self.directory.timeline_id
                    && state.t == checkpoint.time
                    && state.next_ordinal == checkpoint.ordinal,
                "Checkpoint index mismatch"
            );
            self.state = Some(state);
            self.checkpoint = Some(checkpoint.time);
            self.chain_count = 0;
            self.chain_bytes = 0;
        }
        let anchor = self.state.as_ref().context("Missing cursor state")?.t;
        for page in self.directory.transitions.iter().filter(|p| {
            p.last.parse::<i64>().is_ok_and(|t| t >= checkpoint.time)
                && p.first.parse::<i64>().is_ok_and(|t| t <= target)
        }) {
            let page = page.clone();
            let records = self.records(&page, Kind::Transitions)?;
            ensure!(
                records
                    .binary_search_by_key(&checkpoint.time, |r| r.time)
                    .is_err(),
                "Checkpoint and transition overlap"
            );
            let first = records.partition_point(|r| r.time <= anchor);
            let end = records.partition_point(|r| r.time <= target);
            ensure!(
                end - first <= MAX_CHAIN,
                "Checkpoint reconstruction bound exceeded"
            );
            // At most MAX_CHAIN detached fixed-size records; one index page per kind.
            let selected = records[first..end].to_vec();
            for record in selected {
                let count = self
                    .chain_count
                    .checked_add(1)
                    .context("Transition count overflow")?;
                let bytes = self
                    .chain_bytes
                    .checked_add(record.length as usize)
                    .context("Transition bytes overflow")?;
                ensure!(
                    count <= MAX_CHAIN && bytes <= MAX_JSON,
                    "Checkpoint reconstruction bound exceeded"
                );
                let delta: Delta =
                    self.reader
                        .read_json(record.file_id, record.offset, record.length as usize)?;
                ensure!(
                    delta.t == record.time && delta.ordinal == record.ordinal,
                    "Delta index mismatch"
                );
                self.state
                    .as_mut()
                    .context("Missing cursor state")?
                    .apply(&delta)?;
                self.chain_count = count;
                self.chain_bytes = bytes;
                self.applied += 1;
            }
        }
        Ok(self.state.as_ref().expect("validated cursor state"))
    }
}

pub fn reconstruct(
    reader: &PackageReader,
    directory: &TimelineDirectory,
    target: i64,
) -> Result<Checkpoint> {
    let range = directory.validate()?;
    ensure!(
        target >= range[0] && target <= range[1],
        "Target outside timeline"
    );
    let page = directory
        .checkpoints
        .iter()
        .rev()
        .find(|p| p.first.parse::<i64>().is_ok_and(|t| t <= target))
        .context("Missing checkpoint page")?;
    let records = page_records(reader, page, Kind::Checkpoints)?;
    let checkpoint = records
        .iter()
        .rev()
        .find(|r| r.time <= target)
        .context("Missing checkpoint")?;
    let mut state: Checkpoint = reader.read_json(
        checkpoint.file_id,
        checkpoint.offset,
        checkpoint.length as usize,
    )?;
    state.validate()?;
    ensure!(
        state.timeline_id == directory.timeline_id
            && state.t == checkpoint.time
            && state.next_ordinal == checkpoint.ordinal,
        "Checkpoint index mismatch"
    );
    let anchor = state.t;
    let mut count = 0;
    let mut bytes = 0;
    for page in directory.transitions.iter().filter(|p| {
        p.last.parse::<i64>().is_ok_and(|t| t > anchor)
            && p.first.parse::<i64>().is_ok_and(|t| t <= target)
    }) {
        for record in page_records(reader, page, Kind::Transitions)?
            .into_iter()
            .filter(|r| r.time > anchor && r.time <= target)
        {
            count += 1;
            bytes += record.length as usize;
            ensure!(
                count <= MAX_CHAIN && bytes <= MAX_JSON,
                "Checkpoint reconstruction bound exceeded"
            );
            let delta: Delta =
                reader.read_json(record.file_id, record.offset, record.length as usize)?;
            ensure!(
                delta.t == record.time && delta.ordinal == record.ordinal,
                "Delta index mismatch"
            );
            state.apply(&delta)?;
        }
    }
    Ok(state)
}
