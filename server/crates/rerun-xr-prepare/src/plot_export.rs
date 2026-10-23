//! Bounded disk spool for interleaved component windows. No recording history stays in RAM.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::normalized_plots::{ComponentDescriptor, Rows};
use rerun_xr_package::{
    MAX_METADATA, PackageWriter,
    components::{ComponentWriter, Encoding, RowKey, RowRecord},
    json_bytes,
};
use rerun_xr_server::preparation::PreparationSource;
use serde_json::{Value, json};
use std::{
    collections::BTreeMap,
    fs::{File, OpenOptions},
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    path::Path,
};

struct Stream {
    descriptor: ComponentDescriptor,
    encoding: Encoding,
    scratch: usize,
    rows: u64,
    bytes: u64,
    last: Option<RowKey>,
}
pub struct PlotSpool {
    streams: BTreeMap<(String, u32, String), Stream>,
    sources: BTreeMap<(String, u32, String), Value>,
    metadata: usize,
    failed: bool,
    temporary: tempfile::TempDir,
}
impl PlotSpool {
    pub fn new(scratch: &Path) -> Result<Self> {
        Ok(Self {
            streams: BTreeMap::new(),
            sources: BTreeMap::new(),
            metadata: 0,
            failed: false,
            temporary: tempfile::tempdir_in(scratch)?,
        })
    }
    pub fn append(
        &mut self,
        timeline: &str,
        descriptor: ComponentDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        ensure!(!self.failed, "Plot component spool failed previously");
        let result = self.append_inner(timeline, descriptor, rows);
        if result.is_err() {
            self.failed = true;
        }
        result
    }
    fn append_inner(
        &mut self,
        timeline: &str,
        descriptor: ComponentDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        let key = (
            timeline.to_owned(),
            descriptor.entity_idx,
            descriptor.component.clone(),
        );
        let kind = serde_json::to_value(descriptor.source_kind)?;
        self.sources.entry((timeline.to_owned(),descriptor.entity_idx,kind.to_string())).or_insert_with(||json!({"timeline":timeline,"entity_idx":descriptor.entity_idx,"entity_path":descriptor.entity_path,"kind":kind,"default_rgba":descriptor.default_rgba}));
        if !self.streams.contains_key(&key) {
            ensure!(
                self.streams.len() < 16384,
                "Too many normalized component streams"
            );
            self.metadata = self
                .metadata
                .checked_add(json_bytes(&descriptor)?.len() * 4)
                .context("Query metadata overflow")?;
            ensure!(
                self.metadata <= MAX_METADATA,
                "Normalized query metadata exceeds admission"
            );
            let encoding = serde_json::from_value(Value::String(descriptor.encoding.clone()))?;
            self.streams.insert(
                key.clone(),
                Stream {
                    descriptor: descriptor.clone(),
                    encoding,
                    scratch: self.streams.len(),
                    rows: 0,
                    bytes: 0,
                    last: None,
                },
            );
        }
        let stream = self.streams.get_mut(&key).unwrap();
        ensure!(
            stream.descriptor.encoding == descriptor.encoding
                && stream.descriptor.entity_path == descriptor.entity_path,
            "Conflicting normalized component interpretation"
        );
        let index_path = self
            .temporary
            .path()
            .join(format!("{}.index", stream.scratch));
        let data_path = self
            .temporary
            .path()
            .join(format!("{}.data", stream.scratch));
        let mut index = BufWriter::new(
            OpenOptions::new()
                .create(true)
                .append(true)
                .open(&index_path)?,
        );
        let mut data = BufWriter::new(
            OpenOptions::new()
                .create(true)
                .append(true)
                .open(&data_path)?,
        );
        for row in rows {
            let row = row?;
            stream.encoding.validate(&row.values)?;
            let key = RowKey {
                time: row.time,
                row_id: row.row_id,
            };
            // Bootstrap rows and different plot presentations may share a physical component stream.
            // Verify duplicates on disk instead of discarding a conflicting original RowId.
            if stream.last.is_some_and(|last| key <= last) {
                index.flush()?;
                let mut existing = File::open(&index_path)?;
                let mut low = 0;
                let mut high = stream.rows;
                while low < high {
                    let middle = low + (high - low) / 2;
                    existing.seek(SeekFrom::Start(middle * 40))?;
                    let mut bytes = [0; 40];
                    existing.read_exact(&mut bytes)?;
                    if RowRecord::read(&bytes)?.key < key {
                        low = middle + 1;
                    } else {
                        high = middle;
                    }
                }
                if low < stream.rows {
                    existing.seek(SeekFrom::Start(low * 40))?;
                    let mut bytes = [0; 40];
                    existing.read_exact(&mut bytes)?;
                    let record = RowRecord::read(&bytes)?;
                    ensure!(
                        record.key == key,
                        "New normalized row arrived out of original order"
                    );
                    ensure!(
                        record.length as usize == row.values.len(),
                        "Original row ID has conflicting component values"
                    );
                    data.flush()?;
                    let mut original = File::open(&data_path)?;
                    original.seek(SeekFrom::Start(record.offset))?;
                    let mut previous = vec![0; record.length as usize];
                    original.read_exact(&mut previous)?;
                    ensure!(
                        previous == row.values,
                        "Original row ID has conflicting component values"
                    );
                    continue;
                }
                anyhow::bail!("Missing previously exported original row");
            }
            let record = RowRecord {
                key,
                file_id: 0,
                length: row.values.len() as u32,
                offset: stream.bytes,
            };
            let mut bytes = Vec::with_capacity(40);
            record.write(&mut bytes);
            index.write_all(&bytes)?;
            data.write_all(&row.values)?;
            stream.rows += 1;
            stream.bytes += row.values.len() as u64;
            stream.last = Some(key);
        }
        index.flush()?;
        data.flush()?;
        Ok(())
    }
    pub fn finish(self, writer: &mut PackageWriter) -> Result<Value> {
        ensure!(!self.failed, "Plot component spool failed previously");
        let mut streams = Vec::new();
        let mut total = 0u64;
        for (id, ((timeline, entity, component), stream)) in self.streams.iter().enumerate() {
            let mut output = ComponentWriter::new(
                writer,
                id as u32,
                timeline.clone(),
                *entity,
                component.clone(),
                stream.encoding,
            )?;
            let mut index = BufReader::new(File::open(
                self.temporary
                    .path()
                    .join(format!("{}.index", stream.scratch)),
            )?);
            let mut data = BufReader::new(File::open(
                self.temporary
                    .path()
                    .join(format!("{}.data", stream.scratch)),
            )?);
            for _ in 0..stream.rows {
                let mut bytes = [0; 40];
                index.read_exact(&mut bytes)?;
                let record = RowRecord::read(&bytes)?;
                let mut values = vec![0; record.length as usize];
                data.read_exact(&mut values)?;
                output.append(record.key, &values)?;
            }
            let directory = output.finish()?;
            total = total
                .checked_add(stream.rows)
                .context("Query row count overflow")?;
            streams.push(json!({"timeline":timeline,"entity_idx":entity,"component":component,"encoding":stream.descriptor.encoding,"directory_file":directory}));
        }
        let count = streams.len();
        let sources: Vec<_> = self.sources.into_values().collect();
        let source_count = sources.len();
        writer.write(
            "queries/plots.json",
            &json_bytes(&json!({"schema":1,"sources":sources,"streams":streams}))?,
        )?;
        Ok(json!({"sources":source_count,"streams":count,"rows":total}))
    }
}
pub async fn export(
    source: &mut PreparationSource,
    writer: &mut PackageWriter,
    scratch: &Path,
    selections: &[(String, [i64; 2])],
) -> Result<Value> {
    let sources = source.plot_sources()?;
    let mut spool = PlotSpool::new(scratch)?;
    for (timeline, range) in selections {
        let times = tempfile::NamedTempFile::new_in(scratch)?;
        let mut output = BufWriter::new(times.as_file());
        source.visit_source_times(timeline, |time| {
            if (range[0]..=range[1]).contains(&time) {
                output.write_all(&time.to_le_bytes())?;
            }
            Ok(())
        })?;
        output.flush()?;
        drop(output);
        let mut start = range[0];
        let mut count = 0;
        let mut previous = None;
        for time in crate::Times::open(times.path())? {
            let time = time?;
            if count == 512 {
                let end = previous.context("Missing component page endpoint")?;
                for batch in sources.chunks(64) {
                    source
                        .visit_plot_components(timeline, [start, end], batch, |descriptor, rows| {
                            spool.append(timeline, descriptor, rows)
                        })
                        .await?;
                }
                start = end.checked_add(1).context("Component interval overflow")?;
                count = 0;
            }
            count += 1;
            previous = Some(time);
        }
        for batch in sources.chunks(64) {
            source
                .visit_plot_components(timeline, [start, range[1]], batch, |descriptor, rows| {
                    spool.append(timeline, descriptor, rows)
                })
                .await?;
        }
    }
    spool.finish(writer)
}

pub fn verify(reader: &rerun_xr_package::PackageReader) -> Result<()> {
    use rerun_xr_package::{
        components::Directory,
        index::{self, Kind},
    };
    let directories = reader.manifest.files.iter().filter(|file| {
        file.path.starts_with("components/") && file.path.ends_with("/directory.json")
    });
    for file in directories {
        ensure!(
            file.length <= rerun_xr_package::MAX_JSON as u64,
            "Component directory exceeds bound"
        );
        let directory: Directory =
            rerun_xr_package::json::parse(&reader.read(file.id, 0, file.length as usize)?)?;
        directory.validate()?;
        ensure!(
            reader.manifest.timelines.contains(&directory.timeline_id),
            "Unknown component timeline"
        );
        for page in &directory.pages {
            let file = reader.file(page.file_id)?;
            ensure!(
                file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
                "Component index exceeds bound"
            );
            let bytes = reader.read(file.id, 0, file.length as usize)?;
            let records = index::decode(&bytes, Kind::ComponentRows)?;
            ensure!(
                records.len() / 40 == page.count as usize,
                "Component page count differs"
            );
            let mut first = None;
            let mut last = None;
            for raw in records.chunks_exact(40) {
                let record = RowRecord::read(raw)?;
                ensure!(
                    last.is_none_or(|previous| previous < record.key),
                    "Unordered component rows"
                );
                first.get_or_insert(record.key);
                last = Some(record.key);
                let values = reader.read(record.file_id, record.offset, record.length as usize)?;
                directory.encoding.validate(&values)?;
            }
            ensure!(
                first == Some(page.first.read()?) && last == Some(page.last.read()?),
                "Component page keys differ from directory"
            );
        }
    }
    if let Some(file) = reader
        .manifest
        .files
        .iter()
        .find(|file| file.path == "queries/plots.json")
    {
        ensure!(
            reader
                .manifest
                .required_features
                .iter()
                .any(|feature| feature == "component_rows_v1"),
            "Missing normalized component feature declaration"
        );
        let catalogue: Value = reader.read_json(file.id, 0, file.length as usize)?;
        ensure!(catalogue["schema"] == 1, "Unsupported plot catalogue");
        let mut keys = std::collections::BTreeSet::new();
        for stream in catalogue["streams"]
            .as_array()
            .context("Missing plot streams")?
        {
            let id = u32::try_from(
                stream["directory_file"]
                    .as_u64()
                    .context("Invalid component directory reference")?,
            )?;
            let file = reader.file(id)?;
            ensure!(
                file.length <= rerun_xr_package::MAX_JSON as u64,
                "Component directory exceeds bound"
            );
            let directory: Directory =
                rerun_xr_package::json::parse(&reader.read(id, 0, file.length as usize)?)?;
            ensure!(
                stream["timeline"] == directory.timeline_id
                    && stream["entity_idx"] == directory.entity_idx
                    && stream["component"] == directory.component
                    && stream["encoding"] == serde_json::to_value(directory.encoding)?,
                "Plot component identity differs from its directory"
            );
            ensure!(
                keys.insert((
                    directory.timeline_id,
                    directory.entity_idx,
                    directory.component
                )),
                "Duplicate plot component stream"
            );
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_ingest::{normalized_plots::ComponentRow, rich_series::PlotKind};
    fn descriptor(kind: PlotKind) -> ComponentDescriptor {
        ComponentDescriptor {
            entity_idx: 7,
            entity_path: "/signal".into(),
            source_kind: kind,
            component: "Scalars:scalars".into(),
            encoding: "f64".into(),
            default_rgba: [1, 2, 3, 255],
        }
    }
    fn row(time: i64, id: u128, value: f64) -> Result<ComponentRow> {
        let mut values = 1u32.to_le_bytes().to_vec();
        values.extend(value.to_le_bytes());
        Ok(ComponentRow {
            time,
            row_id: id,
            values,
        })
    }
    #[test]
    fn shared_presentations_and_bootstrap_rows_deduplicate_without_hiding_conflicts() -> Result<()>
    {
        let parent =
            std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root")?;
        std::fs::create_dir_all(&parent)?;
        let temporary = tempfile::tempdir_in(parent)?;
        let mut spool = PlotSpool::new(temporary.path())?;
        spool.append(
            "frame",
            descriptor(PlotKind::Scalars),
            &mut [row(0, 1, 1.), row(10, 2, 2.)].into_iter(),
        )?;
        spool.append(
            "frame",
            descriptor(PlotKind::Points),
            &mut [row(0, 1, 1.), row(10, 2, 2.), row(20, 3, 3.)].into_iter(),
        )?;
        let mut writer = PackageWriter::create(&temporary.path().join("package"))?;
        let summary = spool.finish(&mut writer)?;
        assert_eq!(summary["rows"], 3);
        assert_eq!(summary["streams"], 1);
        assert_eq!(summary["sources"], 2);
        let mut bad = PlotSpool::new(temporary.path())?;
        bad.append(
            "frame",
            descriptor(PlotKind::Scalars),
            &mut [row(0, 1, 1.)].into_iter(),
        )?;
        assert!(
            bad.append(
                "frame",
                descriptor(PlotKind::Scalars),
                &mut [row(0, 1, 9.)].into_iter()
            )
            .is_err()
        );
        assert!(bad.finish(&mut writer).is_err());
        Ok(())
    }
}
