//! Native dataframe cell lanes. Bounded conversion pages are never stored as pages.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::tables::{self, ComponentSelection, Settings};
use rerun_xr_package::{
    PackageWriter,
    components::{ComponentWriter, Encoding, RowKey},
    json_bytes,
};
use rerun_xr_server::preparation::{PreparationSource, PreparedTableView};
use serde_json::{Value, json};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
};
const FIRST_STREAM: u32 = 0x30000;
const MAX_STREAMS: u32 = 131072;

#[derive(Clone, Copy)]
enum Lane {
    Candidates,
    Rows,
    Cells(usize),
}
struct History {
    index: PathBuf,
    data: PathBuf,
    rows: u64,
}
impl History {
    fn new(root: &Path, id: u32) -> Result<Self> {
        let index = root.join(format!("{id}.index"));
        let data = root.join(format!("{id}.data"));
        File::create(&index)?;
        File::create(&data)?;
        Ok(Self {
            index,
            data,
            rows: 0,
        })
    }
    fn append(&mut self, time: i64, payload: &[u8]) -> Result<()> {
        let mut data = std::fs::OpenOptions::new().append(true).open(&self.data)?;
        let offset = data.metadata()?.len();
        data.write_all(payload)?;
        let mut index = std::fs::OpenOptions::new().append(true).open(&self.index)?;
        index.write_all(&time.to_le_bytes())?;
        index.write_all(&offset.to_le_bytes())?;
        index.write_all(&(payload.len() as u64).to_le_bytes())?;
        self.rows += 1;
        Ok(())
    }
    fn at(&self, time: i64, latest: bool) -> Result<Option<Vec<u8>>> {
        let mut file = File::open(&self.index)?;
        let (mut low, mut high) = (0, self.rows);
        while low < high {
            let middle = low + (high - low) / 2;
            file.seek(SeekFrom::Start(middle * 24))?;
            let mut bytes = [0; 8];
            file.read_exact(&mut bytes)?;
            if i64::from_le_bytes(bytes) <= time {
                low = middle + 1;
            } else {
                high = middle;
            }
        }
        if low == 0 {
            return Ok(None);
        }
        file.seek(SeekFrom::Start((low - 1) * 24))?;
        let mut bytes = [0; 24];
        file.read_exact(&mut bytes)?;
        if !latest && i64::from_le_bytes(bytes[..8].try_into()?) != time {
            return Ok(None);
        }
        let offset = u64::from_le_bytes(bytes[8..16].try_into()?);
        let length = u64::from_le_bytes(bytes[16..24].try_into()?);
        ensure!(length <= 8192, "Table scratch cell exceeds bound");
        let mut payload = vec![0; length as usize];
        let mut data = File::open(&self.data)?;
        data.seek(SeekFrom::Start(offset))?;
        data.read_exact(&mut payload)?;
        Ok(Some(payload))
    }
}
fn cell_payload(cell: &tables::Cell) -> Result<Vec<u8>> {
    let text = json_bytes(cell)?;
    ensure!(text.len() <= 8192, "Prepared cell JSON exceeds bound");
    let mut bytes = 1u32.to_le_bytes().to_vec();
    bytes.extend((text.len() as u32).to_le_bytes());
    bytes.extend(text);
    Ok(bytes)
}
fn null_payload() -> Result<Vec<u8>> {
    cell_payload(&tables::Cell {
        text: String::new(),
        null: true,
        instances: 0,
        truncated: false,
        derived_clear: false,
        source_time: None,
        source_row_id: None,
    })
}
fn mode(latest: bool) -> &'static str {
    if latest { "latest_at" } else { "sparse" }
}

#[allow(clippy::too_many_arguments)]
async fn lane(
    source: &mut PreparationSource,
    writer: &mut PackageWriter,
    view: &PreparedTableView,
    timeline: &str,
    range: [i64; 2],
    settings: &Settings,
    role: Lane,
    id: u32,
    component: String,
    mut history: Option<&mut History>,
    verify: Option<&History>,
) -> Result<(u32, u64)> {
    ensure!(
        id - FIRST_STREAM < MAX_STREAMS,
        "Prepared table stream admission exceeded"
    );
    let cells = matches!(role, Lane::Cells(_));
    let mut output = ComponentWriter::new(
        writer,
        id,
        timeline.into(),
        view.view_id,
        component,
        if cells {
            Encoding::Utf8Text
        } else {
            Encoding::Bool
        },
    )?;
    let mut anchor = None;
    let mut previous_payload = None;
    let mut total = 0u64;
    loop {
        let request = tables::Request {
            anchor,
            direction: tables::Direction::After,
            rows: 128,
            column_offset: if let Lane::Cells(column) = role {
                column
            } else {
                0
            },
            columns: 1,
        };
        let batch = source
            .table_batch(timeline, view, settings, &request)
            .await?;
        let end = batch.page.next.unwrap_or(range[1]);
        let mut append = |time: i64, payload: &[u8]| -> Result<()> {
            ensure!(
                time >= range[0] && time <= range[1],
                "Prepared table clock outside selected bounds"
            );
            output.append(RowKey { time, row_id: 0 }, payload)?;
            if let Some(history) = history.as_deref_mut() {
                history.append(time, payload)?;
            }
            total += 1;
            Ok(())
        };
        match role {
            Lane::Candidates => {
                for &time in batch.candidates.iter().filter(|&&time| time <= end) {
                    append(time, &[1, 0, 0, 0, 1])?;
                }
            }
            Lane::Rows => {
                for row in &batch.page.rows {
                    append(row.time.unwrap_or(0), &[1, 0, 0, 0, 1])?;
                }
            }
            Lane::Cells(_) => {
                for row in &batch.page.rows {
                    let time = row.time.unwrap_or(0);
                    let cell = row.cells.first().context("Missing native table cell")?;
                    let payload = cell_payload(cell)?;
                    if let Some(history) = verify {
                        let original = history
                            .at(time, settings.latest_at)?
                            .unwrap_or(null_payload()?);
                        ensure!(
                            payload == original,
                            "Native not-null filter changed cell values at {timeline}/{time}"
                        );
                    } else if (!settings.latest_at && !cell.null)
                        || (settings.latest_at && previous_payload.as_ref() != Some(&payload))
                    {
                        append(time, &payload)?;
                        previous_payload = Some(payload);
                    }
                }
            }
        }
        if !batch.page.has_after {
            break;
        }
        let next = batch
            .page
            .next
            .context("Native table page omitted next cursor")?;
        ensure!(
            anchor.is_none_or(|previous| next > previous),
            "Native table export failed to progress"
        );
        anchor = Some(next);
    }
    Ok((output.finish()?, total))
}

pub async fn export(
    source: &mut PreparationSource,
    writer: &mut PackageWriter,
    scratch: &Path,
    selections: &[(String, [i64; 2])],
) -> Result<Value> {
    let temporary = tempfile::tempdir_in(scratch)?;
    let views = source.table_views()?;
    let mut result = Vec::new();
    let mut stream = FIRST_STREAM;
    let mut rows = 0u64;
    for view in &views {
        let mut contexts = Vec::new();
        if let Some(authored) = &view.settings.timeline {
            ensure!(
                selections.iter().any(|(name, _)| name == authored),
                "Authored table timeline must be included in export: {authored}"
            );
        }
        // A real filter selected on one timeline remains valid after switching
        // to another timeline where that component has no rows. Authored
        // selectors may also legitimately name a component no longer present.
        let mut union = std::collections::BTreeMap::new();
        for (timeline, range) in selections {
            let mut settings = view.settings.clone();
            settings.timeline = Some(timeline.clone());
            settings.range = Some(*range);
            settings.not_null = None;
            settings.select = None;
            for column in source.table_schema(timeline, view, &settings)? {
                if let (Some(path), Some(component)) = (column.entity_path, column.component) {
                    union.insert(
                        (path.clone(), component.clone()),
                        ComponentSelection {
                            entity_path: path,
                            component,
                        },
                    );
                }
            }
        }
        if let Some(authored) = &view.settings.not_null {
            ensure!(
                view.paths
                    .iter()
                    .any(|(_, path)| path == &authored.entity_path),
                "Authored table filter is outside recorded membership"
            );
            union.insert(
                (authored.entity_path.clone(), authored.component.clone()),
                authored.clone(),
            );
        }
        let selectors = std::iter::once(None)
            .chain(union.into_values().map(Some))
            .collect::<Vec<_>>();
        ensure!(
            selectors.len() <= tables::MAX_SCHEMA_COLUMNS + 1,
            "Too many table filter selectors across exported timelines"
        );
        for (timeline, range) in selections {
            // Every exported timeline is available to the runtime timeline selector.
            let mut settings = view.settings.clone();
            settings.timeline = Some(timeline.clone());
            settings.range = Some(*range);
            settings.not_null = None;
            let columns = source.table_schema(timeline, view, &settings)?;
            let context = contexts.len();
            let mut sparse = Vec::new();
            let mut filled = Vec::new();
            let mut histories = Vec::new();
            for latest in [false, true] {
                settings.latest_at = latest;
                let mut mode_histories = Vec::new();
                for column in 0..columns.len() {
                    let mut history = History::new(temporary.path(), stream)?;
                    let (directory, count) = lane(
                        source,
                        writer,
                        view,
                        timeline,
                        *range,
                        &settings,
                        Lane::Cells(column),
                        stream,
                        format!("table:{context}:{}:cell:{column}", mode(latest)),
                        Some(&mut history),
                        None,
                    )
                    .await?;
                    stream += 1;
                    rows += count;
                    if latest {
                        filled.push(directory)
                    } else {
                        sparse.push(directory)
                    };
                    mode_histories.push(history);
                }
                histories.push(mode_histories);
            }
            let mut filters = Vec::new();
            for (filter, selector) in selectors.iter().cloned().enumerate() {
                settings.not_null = selector.clone();
                settings.latest_at = false;
                let (candidates, count) = lane(
                    source,
                    writer,
                    view,
                    timeline,
                    *range,
                    &settings,
                    Lane::Candidates,
                    stream,
                    format!("table:{context}:filter:{filter}:candidates"),
                    None,
                    None,
                )
                .await?;
                stream += 1;
                rows += count;
                let mut presence = Vec::new();
                for (mode_index, latest) in [false, true].into_iter().enumerate() {
                    settings.latest_at = latest;
                    let (directory, count) = lane(
                        source,
                        writer,
                        view,
                        timeline,
                        *range,
                        &settings,
                        Lane::Rows,
                        stream,
                        format!("table:{context}:filter:{filter}:{}:rows", mode(latest)),
                        None,
                        None,
                    )
                    .await?;
                    stream += 1;
                    rows += count;
                    presence.push(directory);
                    if selector.is_some() {
                        for (column, history) in histories[mode_index].iter().enumerate() {
                            // Validate every filter using bounded on-disk lane lookups.
                            validate_filter(source, view, timeline, &settings, column, history)
                                .await?;
                        }
                    }
                }
                filters.push(json!({"selector":selector,"candidates":candidates,"sparse_rows":presence[0],"latest_at_rows":presence[1]}));
            }
            let navigation = timeline == "@static_navigation";
            // Recording metadata uses kind names; native pages are authoritative for temporal/sequence classification.
            let sample = source
                .table_batch(
                    timeline,
                    view,
                    &settings,
                    &tables::Request {
                        rows: 1,
                        columns: 1,
                        ..Default::default()
                    },
                )
                .await?;
            contexts.push(json!({"timeline":timeline,"time_type":sample.page.time_type,"navigation_only":navigation,"range":range.map(|v|v.to_string()),"columns":columns,"filters":filters,"sparse":{"cells":sparse},"latest_at":{"cells":filled}}));
        }
        result.push(json!({"view_id":view.view_id,"epoch":view.epoch,"source_ids":view.source_ids,"settings":view.settings,"contexts":contexts}));
    }
    writer.write(
        "queries/tables.json",
        &json_bytes(&json!({"schema":1,"views":result}))?,
    )?;
    Ok(json!({"views":views.len(),"streams":stream-FIRST_STREAM,"rows":rows}))
}

async fn validate_filter(
    source: &mut PreparationSource,
    view: &PreparedTableView,
    timeline: &str,
    settings: &Settings,
    column: usize,
    history: &History,
) -> Result<()> {
    let mut anchor = None;
    loop {
        let batch = source
            .table_batch(
                timeline,
                view,
                settings,
                &tables::Request {
                    anchor,
                    rows: 128,
                    columns: 1,
                    column_offset: column,
                    ..Default::default()
                },
            )
            .await?;
        for row in &batch.page.rows {
            let time = row.time.unwrap_or(0);
            let payload = cell_payload(row.cells.first().context("Missing filter cell")?)?;
            let original = history
                .at(time, settings.latest_at)?
                .unwrap_or(null_payload()?);
            ensure!(
                original == payload,
                "Native filtered table cell differs from shared lane at {timeline}/{time}"
            );
        }
        if !batch.page.has_after {
            break;
        }
        let next = batch.page.next.context("Missing filter cursor")?;
        ensure!(
            anchor.is_none_or(|previous| next > previous),
            "Filter failed to advance"
        );
        anchor = Some(next);
    }
    Ok(())
}

/// Structural and semantic verification of all native-prepared query lanes.
pub fn verify(reader: &rerun_xr_package::PackageReader) -> Result<()> {
    use rerun_xr_package::{
        components::{Directory, RowRecord},
        index::{self, Kind},
    };
    let declared = reader
        .manifest
        .required_features
        .iter()
        .any(|feature| feature == "table_rows_v1");
    let catalogue = reader
        .manifest
        .files
        .iter()
        .find(|file| file.path == "queries/tables.json");
    ensure!(
        declared == catalogue.is_some(),
        "Prepared table feature/catalogue mismatch"
    );
    let Some(file) = catalogue else { return Ok(()) };
    ensure!(
        reader
            .manifest
            .required_features
            .iter()
            .any(|f| f == "component_rows_v1")
            && reader
                .manifest
                .extensions
                .iter()
                .any(|f| f == "table_panels"),
        "Prepared table feature dependencies missing"
    );
    let root: Value =
        rerun_xr_package::json::parse(&reader.read(file.id, 0, file.length as usize)?)?;
    ensure!(root["schema"] == 1, "Unsupported table catalogue schema");
    let views = root["views"].as_array().context("Missing table views")?;
    ensure!(views.len() <= 8, "Too many prepared table views");
    let recording_file = reader
        .manifest
        .files
        .iter()
        .find(|file| file.path == "metadata/recording.json")
        .context("Missing table source inventory")?;
    let recording: Value = rerun_xr_package::json::parse(&reader.read(
        recording_file.id,
        0,
        recording_file.length as usize,
    )?)?;
    let mut source_paths = std::collections::BTreeMap::new();
    for source in recording["entities"]
        .as_array()
        .context("Missing source inventory")?
    {
        let id: u32 = serde_json::from_value(source["entity_idx"].clone())?;
        let path = source["path"].as_str().context("Missing source path")?;
        ensure!(
            source_paths.insert(id, path).is_none(),
            "Duplicate source identity"
        );
    }
    let mut view_ids = std::collections::BTreeSet::new();
    let mut referenced = std::collections::BTreeSet::new();
    for view in views {
        let owner: u32 = serde_json::from_value(view["view_id"].clone())?;
        ensure!(view_ids.insert(owner), "Duplicate table view");
        let epoch = view["epoch"].as_str().context("Missing table epoch")?;
        ensure!(
            !epoch.is_empty() && epoch.len() <= 64,
            "Invalid table epoch"
        );
        let source_ids: Vec<u32> = serde_json::from_value(view["source_ids"].clone())?;
        ensure!(
            !source_ids.is_empty()
                && source_ids.len() <= tables::MAX_VIEW_PATHS
                && source_ids
                    .iter()
                    .collect::<std::collections::BTreeSet<_>>()
                    .len()
                    == source_ids.len(),
            "Invalid table source membership"
        );
        ensure!(
            source_ids.iter().all(|id| source_paths.contains_key(id)),
            "Prepared table member is outside source inventory"
        );
        let settings: Settings = serde_json::from_value(view["settings"].clone())?;
        settings.validate()?;
        let contexts = view["contexts"]
            .as_array()
            .context("Missing table contexts")?;
        ensure!(
            contexts.len() == reader.manifest.timelines.len(),
            "Table context coverage mismatch"
        );
        let mut timelines = std::collections::BTreeSet::new();
        for (context_index, context) in contexts.iter().enumerate() {
            let timeline = context["timeline"]
                .as_str()
                .context("Missing table timeline")?;
            ensure!(
                reader
                    .manifest
                    .timelines
                    .iter()
                    .any(|name| name == timeline)
                    && timelines.insert(timeline),
                "Unknown/duplicate table timeline"
            );
            let range = context["range"].as_array().context("Missing table range")?;
            ensure!(range.len() == 2, "Invalid table bounds");
            let bounds = [
                range[0]
                    .as_str()
                    .context("Missing range start")?
                    .parse::<i64>()?,
                range[1]
                    .as_str()
                    .context("Missing range end")?
                    .parse::<i64>()?,
            ];
            ensure!(bounds[0] <= bounds[1], "Inverted table bounds");
            let navigation = context["navigation_only"]
                .as_bool()
                .context("Missing navigation flag")?;
            ensure!(
                navigation == (timeline == "@static_navigation")
                    && (!navigation || bounds == [0, 0]),
                "Invalid static table context"
            );
            ensure!(
                matches!(context["time_type"].as_str(), Some("temporal" | "sequence")),
                "Invalid table time type"
            );
            let columns: Vec<tables::Column> = serde_json::from_value(context["columns"].clone())?;
            ensure!(
                columns.len() <= tables::MAX_SCHEMA_COLUMNS,
                "Table schema admission exceeded"
            );
            let mut column_ids = std::collections::BTreeSet::new();
            for column in &columns {
                ensure!(
                    column_ids.insert(&column.id)
                        && column.id.len() <= 9000
                        && column.datatype.len() <= 4096,
                    "Invalid table schema"
                );
                if let Some(source) = column.entity_idx {
                    ensure!(
                        source_ids.contains(&source)
                            && column.entity_path.is_some()
                            && column.component.is_some()
                            && column.timeline.is_none(),
                        "Table column source outside membership"
                    );
                    ensure!(
                        source_paths.get(&source).copied() == column.entity_path.as_deref(),
                        "Prepared table column path disagrees with source identity"
                    );
                } else {
                    ensure!(
                        column.entity_path.is_none()
                            && column.component.is_none()
                            && column.timeline.is_some(),
                        "Invalid table clock provenance"
                    );
                }
            }
            let mut verify_lane = |directory_id: u32,
                                   encoding: Encoding,
                                   component: String,
                                   column: Option<&tables::Column>|
             -> Result<()> {
                ensure!(
                    referenced.insert(directory_id),
                    "Aliased prepared table lane"
                );
                let file = reader.file(directory_id)?;
                ensure!(
                    file.length <= rerun_xr_package::MAX_JSON as u64,
                    "Table directory exceeds bound"
                );
                let directory: Directory = rerun_xr_package::json::parse(&reader.read(
                    directory_id,
                    0,
                    file.length as usize,
                )?)?;
                directory.validate()?;
                ensure!(
                    directory.timeline_id == timeline
                        && directory.entity_idx == owner
                        && directory.component == component
                        && directory.encoding == encoding,
                    "Prepared table lane identity mismatch"
                );
                for page in &directory.pages {
                    let file = reader.file(page.file_id)?;
                    ensure!(
                        file.length <= (index::HEADER_BYTES + index::PAGE_BYTES) as u64,
                        "Table index admission exceeded"
                    );
                    for raw in index::decode(
                        &reader.read(file.id, 0, file.length as usize)?,
                        Kind::ComponentRows,
                    )?
                    .chunks_exact(40)
                    {
                        let record = RowRecord::read(raw)?;
                        ensure!(
                            record.key.row_id == 0
                                && (bounds[0]..=bounds[1]).contains(&record.key.time),
                            "Invalid derived table index key"
                        );
                        let payload =
                            reader.read(record.file_id, record.offset, record.length as usize)?;
                        directory.encoding.validate(&payload)?;
                        if let Some(column) = column {
                            ensure!(
                                payload.len() >= 8
                                    && u32::from_le_bytes(payload[..4].try_into()?) == 1
                                    && payload.len()
                                        == 8 + u32::from_le_bytes(payload[4..8].try_into()?)
                                            as usize,
                                "Invalid table cell encoding"
                            );
                            let cell: tables::Cell = serde_json::from_slice(&payload[8..])?;
                            validate_cell(&cell, column, record.key.time)?;
                        } else {
                            ensure!(
                                payload == [1, 0, 0, 0, 1],
                                "Invalid table clock/presence flag"
                            );
                        }
                    }
                }
                Ok(())
            };
            for latest in [false, true] {
                let lanes = context[mode(latest)]["cells"]
                    .as_array()
                    .context("Missing table cell lanes")?;
                ensure!(
                    lanes.len() == columns.len(),
                    "Table cell/schema arity mismatch"
                );
                for (index, (column, lane)) in columns.iter().zip(lanes).enumerate() {
                    let id: u32 = serde_json::from_value(lane.clone())?;
                    verify_lane(
                        id,
                        Encoding::Utf8Text,
                        format!("table:{context_index}:{}:cell:{index}", mode(latest)),
                        Some(column),
                    )?;
                }
            }
            let filters = context["filters"]
                .as_array()
                .context("Missing table filters")?;
            ensure!(
                !filters.is_empty()
                    && filters.len() <= tables::MAX_SCHEMA_COLUMNS + 1
                    && filters[0]["selector"].is_null(),
                "Invalid table filters"
            );
            let mut selectors = std::collections::BTreeSet::new();
            for (filter_index, filter) in filters.iter().enumerate() {
                let selector: Option<ComponentSelection> =
                    serde_json::from_value(filter["selector"].clone())?;
                ensure!(
                    selectors.insert(json_bytes(&selector)?),
                    "Duplicate table filter"
                );
                if let Some(selector) = selector {
                    ensure!(
                        selector.entity_path.len() <= 4096
                            && selector.component.len() <= 4096
                            && !selector.entity_path.is_empty()
                            && !selector.component.is_empty(),
                        "Invalid table selector"
                    );
                    ensure!(
                        source_ids.iter().any(|id| source_paths.get(id).copied()
                            == Some(selector.entity_path.as_str())),
                        "Prepared table filter is outside membership"
                    );
                }
                for (field, suffix) in [
                    ("candidates", "candidates"),
                    ("sparse_rows", "sparse:rows"),
                    ("latest_at_rows", "latest_at:rows"),
                ] {
                    let id: u32 = serde_json::from_value(filter[field].clone())?;
                    verify_lane(
                        id,
                        Encoding::Bool,
                        format!("table:{context_index}:filter:{filter_index}:{suffix}"),
                        None,
                    )?;
                }
            }
        }
    }
    Ok(())
}
fn validate_cell(cell: &tables::Cell, column: &tables::Column, time: i64) -> Result<()> {
    ensure!(
        cell.text.len() <= 512,
        "Table cell exceeds native preview allowance"
    );
    ensure!(
        !cell.null
            || (cell.text.is_empty()
                && cell.instances == 0
                && cell.source_time.is_none()
                && cell.source_row_id.is_none()
                && !cell.truncated
                && !cell.derived_clear),
        "Invalid null table cell"
    );
    ensure!(
        !cell.derived_clear
            || (!cell.null
                && cell.text == "[]"
                && cell.instances == 0
                && !cell.truncated
                && cell.source_time.is_none()
                && cell.source_row_id.is_none()
                && column.entity_idx.is_some()),
        "Invalid derived table clear"
    );
    if column.entity_idx.is_none() {
        ensure!(
            cell.source_row_id.is_none() && cell.source_time.is_none(),
            "Clock cell has invented source provenance"
        );
    } else if !cell.null && !cell.derived_clear {
        let row = cell
            .source_row_id
            .as_deref()
            .context("Missing original table RowId")?;
        ensure!(
            row.len() == 36
                && row.starts_with("row_")
                && row[4..].bytes().all(|byte| byte.is_ascii_hexdigit()),
            "Invalid original table RowId"
        );
    }
    ensure!(
        cell.source_time.is_none_or(|source| source <= time),
        "Table cell has future source provenance"
    );
    Ok(())
}
