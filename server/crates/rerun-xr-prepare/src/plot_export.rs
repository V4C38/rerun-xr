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

#[derive(Clone, serde::Serialize)]
struct SpoolDescriptor {
    entity_idx: u32,
    entity_path: String,
    source_kind: Value,
    component: String,
    encoding: String,
    default_rgba: Option<[u8; 4]>,
}
struct Stream {
    descriptor: SpoolDescriptor,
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
        let descriptor = SpoolDescriptor {
            entity_idx: descriptor.entity_idx,
            entity_path: descriptor.entity_path,
            source_kind: serde_json::to_value(descriptor.source_kind)?,
            component: descriptor.component,
            encoding: descriptor.encoding,
            default_rgba: Some(descriptor.default_rgba),
        };
        self.append_component(timeline, descriptor, rows)
    }
    pub fn append_text(
        &mut self,
        timeline: &str,
        descriptor: rerun_xr_ingest::normalized_text::TextDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        let descriptor = SpoolDescriptor {
            entity_idx: descriptor.entity_idx,
            entity_path: descriptor.entity_path,
            source_kind: serde_json::to_value(descriptor.source_kind)?,
            component: descriptor.component,
            encoding: descriptor.encoding,
            default_rgba: None,
        };
        self.append_component(timeline, descriptor, rows)
    }
    pub fn append_bar(
        &mut self,
        timeline: &str,
        descriptor: rerun_xr_ingest::normalized_bars::BarDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        self.append_component(
            timeline,
            SpoolDescriptor {
                entity_idx: descriptor.entity_idx,
                entity_path: descriptor.entity_path,
                source_kind: json!("bars"),
                component: descriptor.component,
                encoding: descriptor.encoding,
                default_rgba: Some(descriptor.default_rgba),
            },
            rows,
        )
    }
    fn append_component(
        &mut self,
        timeline: &str,
        descriptor: SpoolDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        ensure!(!self.failed, "Component spool failed previously");
        let result = self.append_inner(timeline, descriptor, rows);
        if result.is_err() {
            self.failed = true;
        }
        result
    }
    fn append_inner(
        &mut self,
        timeline: &str,
        descriptor: SpoolDescriptor,
        rows: &mut Rows<'_>,
    ) -> Result<()> {
        let key = (
            timeline.to_owned(),
            descriptor.entity_idx,
            descriptor.component.clone(),
        );
        let kind = descriptor.source_kind.clone();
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
        self.finish_as(writer, "queries/plots.json", 0)
    }
    pub fn finish_as(
        self,
        writer: &mut PackageWriter,
        catalogue: &str,
        first_stream: u32,
    ) -> Result<Value> {
        ensure!(!self.failed, "Plot component spool failed previously");
        let mut streams = Vec::new();
        let mut total = 0u64;
        for (id, ((timeline, entity, component), stream)) in self.streams.iter().enumerate() {
            let mut output = ComponentWriter::new(
                writer,
                first_stream
                    .checked_add(id as u32)
                    .context("Component stream identity overflow")?,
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
            catalogue,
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
            directory.encoding != Encoding::F64Tensor
                || reader
                    .manifest
                    .required_features
                    .iter()
                    .any(|f| f == "bar_rows_v1"),
            "Tensor-vector query feature was not declared"
        );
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
                let cells = directory.encoding.validate(&values)?;
                if directory.encoding == Encoding::Utf8Text {
                    ensure!(
                        match directory.component.as_str() {
                            "TextLog:text" => cells == 0 || cells == 2,
                            "TextDocument:text" => cells <= 1,
                            _ => true,
                        },
                        "Invalid normalized text row semantics"
                    );
                }
            }
            ensure!(
                first == Some(page.first.read()?) && last == Some(page.last.read()?),
                "Component page keys differ from directory"
            );
        }
    }
    for file in reader.manifest.files.iter().filter(|file| {
        file.path == "queries/plots.json"
            || file.path == "queries/texts.json"
            || file.path == "queries/bars.json"
    }) {
        ensure!(
            reader
                .manifest
                .required_features
                .iter()
                .any(|feature| feature == "component_rows_v1"),
            "Missing normalized component feature declaration"
        );
        if file.path == "queries/bars.json" {
            ensure!(
                reader
                    .manifest
                    .required_features
                    .iter()
                    .any(|f| f == "bar_rows_v1")
                    && reader
                        .manifest
                        .required_features
                        .iter()
                        .any(|f| f == "bar_charts"),
                "Missing prepared bar feature declarations"
            );
        }
        if file.path == "queries/texts.json" {
            ensure!(
                reader
                    .manifest
                    .required_features
                    .iter()
                    .any(|f| f == "text_rows_v1"),
                "Missing normalized text feature declaration"
            );
            let case = reader
                .manifest
                .files
                .iter()
                .find(|f| f.path == "queries/text-case.json")
                .context("Missing text case table")?;
            ensure!(
                case.length <= rerun_xr_package::MAX_JSON as u64,
                "Text case table exceeds bound"
            );
            let table: rerun_xr_package::text_case::TextCaseTable =
                reader.read_json(case.id, 0, case.length as usize)?;
            table.validate()?;
        }
        ensure!(
            file.length <= rerun_xr_package::MAX_JSON as u64,
            "Query catalogue exceeds bound"
        );
        let catalogue: Value = reader.read_json(file.id, 0, file.length as usize)?;
        ensure!(catalogue["schema"] == 1, "Unsupported plot catalogue");
        let mut keys = BTreeMap::new();
        let streams = catalogue["streams"]
            .as_array()
            .context("Missing component streams")?;
        ensure!(streams.len() <= 16384, "Too many component streams");
        for stream in streams {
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
                keys.insert(
                    (
                        directory.timeline_id,
                        directory.entity_idx,
                        directory.component
                    ),
                    directory.encoding
                )
                .is_none(),
                "Duplicate component stream"
            );
        }
        if file.path == "queries/texts.json" {
            verify_text_sources(reader, &catalogue, &keys)?;
        } else if file.path == "queries/bars.json" {
            verify_bar_sources(reader, &catalogue, &keys)?;
        }
    }
    if reader
        .manifest
        .required_features
        .iter()
        .any(|f| f == "bar_rows_v1")
    {
        ensure!(
            reader
                .manifest
                .files
                .iter()
                .any(|f| f.path == "queries/bars.json"),
            "Missing bar catalogue"
        );
    }
    if reader
        .manifest
        .required_features
        .iter()
        .any(|f| f == "text_rows_v1")
    {
        ensure!(
            reader
                .manifest
                .files
                .iter()
                .any(|f| f.path == "queries/texts.json"),
            "Missing text catalogue"
        );
    }
    Ok(())
}
fn verify_text_sources(
    reader: &rerun_xr_package::PackageReader,
    catalogue: &Value,
    streams: &BTreeMap<(String, u32, String), Encoding>,
) -> Result<()> {
    let file = reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == "metadata/recording.json")
        .context("Missing original recording metadata")?;
    ensure!(
        file.length <= rerun_xr_package::MAX_JSON as u64,
        "Original recording metadata exceeds bound"
    );
    let recording: Value = reader.read_json(file.id, 0, file.length as usize)?;
    let mut original = BTreeMap::new();
    for entity in recording["entities"]
        .as_array()
        .context("Missing original entities")?
    {
        let id = u32::try_from(
            entity["entity_idx"]
                .as_u64()
                .context("Invalid original entity identity")?,
        )?;
        let path = entity["path"]
            .as_str()
            .context("Missing original entity path")?;
        ensure!(
            original.insert(id, path).is_none(),
            "Duplicate original entity identity"
        );
    }
    let sources = catalogue["sources"]
        .as_array()
        .context("Missing text sources")?;
    ensure!(sources.len() <= 8192, "Too many text sources");
    let mut seen = std::collections::BTreeSet::new();
    for source in sources {
        let timeline = source["timeline"]
            .as_str()
            .context("Missing text timeline")?;
        let entity = u32::try_from(
            source["entity_idx"]
                .as_u64()
                .context("Invalid text entity identity")?,
        )?;
        let path = source["entity_path"]
            .as_str()
            .context("Missing text entity path")?;
        let kind = source["kind"]
            .as_str()
            .context("Missing text source kind")?;
        ensure!(
            reader
                .manifest
                .timelines
                .iter()
                .any(|name| name == timeline)
                && original.get(&entity) == Some(&path)
                && seen.insert((timeline, entity, kind)),
            "Invalid original text source identity/path"
        );
        let required: &[(&str, Encoding)] = match kind {
            "logs" => &[
                ("TextLog:text", Encoding::Utf8Text),
                ("TextLog:level", Encoding::Utf8),
                ("TextLog:color", Encoding::Rgba8),
                ("RerunXR:effective_clear", Encoding::Bool),
            ],
            "documents" => &[
                ("TextDocument:text", Encoding::Utf8Text),
                ("TextDocument:media_type", Encoding::Utf8),
                ("RerunXR:effective_clear", Encoding::Bool),
            ],
            _ => anyhow::bail!("Unknown normalized text source kind"),
        };
        for (component, encoding) in required {
            ensure!(
                streams.get(&(timeline.to_owned(), entity, (*component).to_owned()))
                    == Some(encoding),
                "Missing or incorrectly encoded text component"
            );
        }
    }
    Ok(())
}

fn verify_bar_sources(
    reader: &rerun_xr_package::PackageReader,
    catalogue: &Value,
    streams: &BTreeMap<(String, u32, String), Encoding>,
) -> Result<()> {
    let file = reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == "metadata/recording.json")
        .context("Missing original recording metadata")?;
    ensure!(
        file.length <= rerun_xr_package::MAX_JSON as u64,
        "Original recording metadata exceeds bound"
    );
    let recording: Value = reader.read_json(file.id, 0, file.length as usize)?;
    let mut original = BTreeMap::new();
    for entity in recording["entities"]
        .as_array()
        .context("Missing original entities")?
    {
        let id = u32::try_from(
            entity["entity_idx"]
                .as_u64()
                .context("Invalid original entity identity")?,
        )?;
        let path = entity["path"]
            .as_str()
            .context("Missing original entity path")?;
        ensure!(
            original.insert(id, path).is_none(),
            "Duplicate original entity identity"
        );
    }
    let sources = catalogue["sources"]
        .as_array()
        .context("Missing bar sources")?;
    ensure!(sources.len() <= 8192, "Too many bar sources");
    let mut seen = std::collections::BTreeSet::new();
    for source in sources {
        let timeline = source["timeline"]
            .as_str()
            .context("Missing bar timeline")?;
        let entity = u32::try_from(
            source["entity_idx"]
                .as_u64()
                .context("Invalid bar entity identity")?,
        )?;
        let path = source["entity_path"]
            .as_str()
            .context("Missing bar entity path")?;
        let kind = source["kind"].as_str().context("Missing bar source kind")?;
        ensure!(
            reader
                .manifest
                .timelines
                .iter()
                .any(|name| name == timeline)
                && original.get(&entity) == Some(&path)
                && seen.insert((timeline, entity, kind)),
            "Invalid original bar source identity/path"
        );
        ensure!(kind == "bars", "Unknown normalized bar source kind");
        let required = &[
            ("BarChart:values", Encoding::F64Tensor),
            ("BarChart:abscissa", Encoding::F64Tensor),
            ("BarChart:widths", Encoding::F64),
            ("BarChart:color", Encoding::Rgba8),
            ("RerunXR:effective_clear", Encoding::Bool),
        ];
        for (component, encoding) in required {
            ensure!(
                streams.get(&(timeline.to_owned(), entity, (*component).to_owned()))
                    == Some(encoding),
                "Missing or incorrectly encoded bar component"
            );
        }
    }
    let file = reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == "queries/bar-views.json")
        .context("Missing prepared bar views")?;
    ensure!(
        file.length <= rerun_xr_package::MAX_JSON as u64,
        "Bar views exceed metadata admission"
    );
    let views: Value = reader.read_json(file.id, 0, file.length as usize)?;
    ensure!(views["schema"] == 1, "Unsupported bar view schema");
    let rows = views["views"].as_array().context("Missing bar views")?;
    ensure!(rows.len() <= 8192, "Bar views exceed admission");
    let mut members = std::collections::BTreeSet::new();
    for view in rows {
        let id = u32::try_from(
            view["view_id"]
                .as_u64()
                .context("Invalid bar view identity")?,
        )?;
        let entity = u32::try_from(
            view["entity_idx"]
                .as_u64()
                .context("Invalid bar entity identity")?,
        )?;
        let path = view["entity_path"]
            .as_str()
            .context("Missing original bar path")?;
        ensure!(
            original.get(&entity) == Some(&path)
                && seen.iter().any(|(_, source, _)| *source == entity)
                && members.insert((id, entity))
                && view["settings"].is_object(),
            "Invalid prepared bar view membership"
        );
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
