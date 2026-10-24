//! Windowed pinned-SDK dataframes. Source row clocks are selected before query
//! initialization; only a bounded Arrow row slice is formatted at a time.
mod candidates;
mod format;
mod settings;
#[cfg(test)]
mod tests;
use anyhow::{Context, Result, ensure};
pub use format::Cell;
use re_chunk::ArrowArray as _;
use re_chunk_store::{
    ColumnDescriptor, QueryExpression, SparseFillStrategy, StaticColumnSelection,
};
use re_dataframe::QueryEngine;
use re_log_types::{AbsoluteTimeRange, EntityPath, TimelineName};
use re_sorbet::ColumnSelector;
use serde::{Deserialize, Serialize};
pub use settings::{ComponentSelection, Selection, Settings};
use std::collections::BTreeMap;
pub const MAX_ROWS: usize = 128;
pub const MAX_COLUMNS: usize = 8;
pub const MAX_SCHEMA_COLUMNS: usize = 8192;
pub const MAX_VIEW_PATHS: usize = 2048;
pub const MAX_PAGE_BYTES: usize = 512 * 1024;
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Direction {
    Before,
    #[default]
    After,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub anchor: Option<i64>,
    pub direction: Direction,
    pub rows: usize,
    pub column_offset: usize,
    pub columns: usize,
}
impl Default for Request {
    fn default() -> Self {
        Self {
            anchor: None,
            direction: Direction::After,
            rows: 12,
            column_offset: 0,
            columns: 5,
        }
    }
}
impl Request {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            (1..=MAX_ROWS).contains(&self.rows)
                && (1..=MAX_COLUMNS).contains(&self.columns)
                && self.column_offset <= MAX_SCHEMA_COLUMNS,
            "Table request exceeds bounded window allowance"
        );
        Ok(())
    }
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Column {
    pub id: String,
    pub entity_idx: Option<u32>,
    pub entity_path: Option<String>,
    pub component: Option<String>,
    pub timeline: Option<String>,
    pub datatype: String,
    pub static_data: bool,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Row {
    pub time: Option<i64>,
    pub cells: Vec<Cell>,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Page {
    pub version: u32,
    pub timeline: String,
    pub time_type: String,
    pub column_count: usize,
    pub column_offset: usize,
    pub columns: Vec<Column>,
    pub rows: Vec<Row>,
    pub has_before: bool,
    pub has_after: bool,
    pub scanned_candidates: usize,
    pub query: QuerySummary,
    pub previous: Option<i64>,
    pub next: Option<i64>,
    pub diagnostic: Option<String>,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct QuerySummary {
    pub timeline: Option<String>,
    pub range: Option<[i64; 2]>,
    pub not_null: Option<ComponentSelection>,
    pub latest_at: bool,
    pub auto_scroll: bool,
    pub selected_columns: Option<usize>,
}
impl From<&Settings> for QuerySummary {
    fn from(value: &Settings) -> Self {
        Self {
            timeline: value.timeline.clone(),
            range: value.range,
            not_null: value.not_null.clone(),
            latest_at: value.latest_at,
            auto_scroll: value.auto_scroll,
            selected_columns: value
                .select
                .as_ref()
                .map(|s| s.time_columns.len() + s.component_columns.len()),
        }
    }
}
fn selection(
    columns: Vec<ColumnDescriptor>,
    settings: &Settings,
    name: TimelineName,
) -> Vec<ColumnDescriptor> {
    let mut columns = columns
        .into_iter()
        .filter(|c| match c {
            ColumnDescriptor::RowId(_) => false,
            ColumnDescriptor::Time(c) => {
                *c.timeline().name() == name
                    || settings.select.as_ref().is_some_and(|s| {
                        s.time_columns
                            .iter()
                            .any(|n| n == c.timeline().name().as_str())
                    })
            }
            ColumnDescriptor::Component(c) => settings.select.as_ref().is_none_or(|s| {
                s.component_columns.iter().any(|s| {
                    EntityPath::parse_forgiving(&s.entity_path) == c.entity_path
                        && s.component == c.component.as_str()
                })
            }),
        })
        .collect::<Vec<_>>();
    if !settings.entity_order.is_empty() {
        let mut order = BTreeMap::new();
        for (i, path) in settings.entity_order.iter().enumerate() {
            order.entry(EntityPath::parse_forgiving(path)).or_insert(i);
        }
        columns.sort_by_key(|c| match c {
            ColumnDescriptor::Component(c) => {
                (1, order.get(&c.entity_path).copied().unwrap_or(usize::MAX))
            }
            _ => (0, 0),
        });
    }
    columns
}
impl crate::StoreHub {
    /// Query metadata only. Uses the same native schema selection as table pages,
    /// without loading source values or materializing event histories.
    pub fn table_schema(
        &self,
        store: &str,
        default_timeline: &str,
        paths: &[(u32, String)],
        settings: &Settings,
    ) -> Result<Vec<Column>> {
        settings.validate()?;
        ensure!(
            paths.len() <= MAX_VIEW_PATHS,
            "Table source membership allowance exceeded"
        );
        let recording = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .map(|(_, r)| r)
            .context("Unknown table recording")?;
        let timeline = settings.timeline.as_deref().unwrap_or(default_timeline);
        let timelines = recording.db.timelines();
        let temporal = timelines.iter().find(|(n, _)| n.as_str() == timeline);
        ensure!(
            temporal.is_some()
                || (timelines.is_empty() && timeline == crate::navigation::STATIC_TIMELINE),
            "Unknown table timeline"
        );
        let name = TimelineName::try_new(timeline)?;
        let engine = QueryEngine {
            engine: recording.db.storage_engine_arc(),
        };
        let schema = engine
            .schema_for_query(&QueryExpression {
                view_contents: Some(
                    paths
                        .iter()
                        .map(|(_, p)| (EntityPath::parse_forgiving(p), None))
                        .collect(),
                ),
                filtered_index: temporal.map(|_| name),
                filtered_index_range: settings.range.map(|r| AbsoluteTimeRange::new(r[0], r[1])),
                filtered_is_not_null: settings.not_null.as_ref().map(|s| {
                    re_sorbet::ComponentColumnSelector {
                        entity_path: EntityPath::parse_forgiving(&s.entity_path),
                        component: s.component.clone(),
                    }
                }),
                sparse_fill_strategy: if settings.latest_at {
                    SparseFillStrategy::LatestAtGlobal
                } else {
                    SparseFillStrategy::None
                },
                include_semantically_empty_columns: false,
                include_tombstone_columns: false,
                include_static_columns: StaticColumnSelection::Both,
                ..Default::default()
            })
            .indices_and_components();
        ensure!(
            schema.len() <= MAX_SCHEMA_COLUMNS,
            "Table schema exceeds8192-column metadata allowance"
        );
        Ok(selection(schema, settings, name)
            .iter()
            .map(|column| match column {
                ColumnDescriptor::Component(c) => Column {
                    id: format!("component:{}:{}", c.entity_path, c.component),
                    entity_idx: paths
                        .iter()
                        .find(|(_, p)| EntityPath::parse_forgiving(p) == c.entity_path)
                        .map(|(id, _)| *id),
                    entity_path: Some(c.entity_path.to_string()),
                    component: Some(c.component.to_string()),
                    timeline: None,
                    datatype: c.store_datatype.to_string(),
                    static_data: c.is_static,
                },
                ColumnDescriptor::Time(c) => Column {
                    id: format!("time:{}", c.timeline().name()),
                    entity_idx: None,
                    entity_path: None,
                    component: None,
                    timeline: Some(c.timeline().name().to_string()),
                    datatype: format!("{:?}", c.timeline().typ()),
                    static_data: false,
                },
                ColumnDescriptor::RowId(_) => unreachable!(),
            })
            .collect())
    }

    pub fn table_page(
        &self,
        store: &str,
        default_timeline: &str,
        paths: &[(u32, String)],
        settings: &Settings,
        request: &Request,
    ) -> Result<Page> {
        request.validate()?;
        settings.validate()?;
        ensure!(
            paths.len() <= MAX_VIEW_PATHS,
            "Table source membership allowance exceeded"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown table recording")?;
        let timeline = settings.timeline.as_deref().unwrap_or(default_timeline);
        let timelines = recording.db.timelines();
        let temporal = timelines.iter().find(|(n, _)| n.as_str() == timeline);
        ensure!(
            temporal.is_some()
                || (timelines.is_empty()
                    && settings
                        .timeline
                        .as_deref()
                        .is_none_or(|t| t == crate::navigation::STATIC_TIMELINE)),
            "Recorded table query uses an unknown timeline"
        );
        let static_only = temporal.is_none();
        let name = if let Some((name, _)) = temporal {
            *name
        } else {
            TimelineName::try_new(timeline)?
        };
        let is_temporal = temporal.is_some_and(|(_, typ)| typ.typ().is_temporal());
        let view = paths
            .iter()
            .map(|(_, p)| (EntityPath::parse_forgiving(p), None))
            .collect();
        let mut query = QueryExpression {
            view_contents: Some(view),
            filtered_index: (!static_only).then_some(name),
            filtered_index_range: settings.range.map(|r| AbsoluteTimeRange::new(r[0], r[1])),
            filtered_is_not_null: settings.not_null.as_ref().map(|s| {
                re_sorbet::ComponentColumnSelector {
                    entity_path: EntityPath::parse_forgiving(&s.entity_path),
                    component: s.component.clone(),
                }
            }),
            sparse_fill_strategy: if settings.latest_at {
                SparseFillStrategy::LatestAtGlobal
            } else {
                SparseFillStrategy::None
            },
            include_semantically_empty_columns: false,
            include_tombstone_columns: false,
            include_static_columns: StaticColumnSelection::Both,
            ..Default::default()
        };
        let engine = QueryEngine {
            engine: recording.db.storage_engine_arc(),
        };
        let schema = engine.schema_for_query(&query).indices_and_components();
        ensure!(
            schema.len() <= MAX_SCHEMA_COLUMNS,
            "Table schema exceeds8192-column metadata allowance"
        );
        let candidates = candidates::window(recording, name, &schema, settings, request)?;
        let columns = selection(schema.clone(), settings, name);
        let column_count = columns.len();
        ensure!(
            request.column_offset <= column_count,
            "Table column offset exceeds current schema"
        );
        let columns = columns
            .into_iter()
            .skip(request.column_offset)
            .take(request.columns)
            .collect::<Vec<_>>();
        let mut output_columns = Vec::new();
        for column in &columns {
            output_columns.push(match column {
                ColumnDescriptor::Component(c) => Column {
                    id: format!("component:{}:{}", c.entity_path, c.component),
                    entity_idx: paths
                        .iter()
                        .find(|(_, p)| EntityPath::parse_forgiving(p) == c.entity_path)
                        .map(|(id, _)| *id),
                    entity_path: Some(c.entity_path.to_string()),
                    component: Some(c.component.to_string()),
                    timeline: None,
                    datatype: c.store_datatype.to_string(),
                    static_data: c.is_static,
                },
                ColumnDescriptor::Time(c) => Column {
                    id: format!("time:{}", c.timeline().name()),
                    entity_idx: None,
                    entity_path: None,
                    component: None,
                    timeline: Some(c.timeline().name().to_string()),
                    datatype: format!("{:?}", c.timeline().typ()),
                    static_data: false,
                },
                ColumnDescriptor::RowId(_) => unreachable!(),
            });
        }
        let mut page = Page {
            version: 1,
            timeline: timeline.into(),
            time_type: if is_temporal { "temporal" } else { "sequence" }.into(),
            column_count,
            column_offset: request.column_offset,
            columns: output_columns,
            rows: Vec::new(),
            has_before: false,
            has_after: false,
            scanned_candidates: candidates.len(),
            query: settings.into(),
            previous: None,
            next: None,
            diagnostic: None,
        };
        if candidates.is_empty() && !static_only {
            return Ok(page);
        }
        let mut selectors = Vec::new();
        if !static_only {
            query.filtered_index_range = Some(AbsoluteTimeRange::new(
                *candidates.first().unwrap(),
                *candidates.last().unwrap(),
            ));
            query.filtered_index_values = Some(
                candidates
                    .iter()
                    .copied()
                    .map(re_log_types::TimeInt::new_temporal)
                    .collect(),
            );
            // Keep the query clock privately even if it is horizontally offscreen.
            let clock = engine
                .schema_for_query(&query)
                .indices_and_components()
                .into_iter()
                .find(|c| matches!(c,ColumnDescriptor::Time(t)if*t.timeline().name()==name))
                .context("Table query clock missing")?;
            selectors.push(ColumnSelector::from(clock));
        }
        selectors.extend(columns.iter().cloned().map(ColumnSelector::from));
        query.selection = Some(selectors);
        let mut handle = engine.query(query);
        while let Some(arrays) = handle.next_row() {
            ensure!(
                arrays.len() == columns.len() + usize::from(!static_only),
                "Dataframe query returned a mismatched schema"
            );
            let time = if static_only {
                None
            } else {
                let clock_array = re_chunk::external::arrow::compute::cast(
                    &arrays[0],
                    &re_chunk::external::arrow::datatypes::DataType::Int64,
                )?;
                let clock = clock_array
                    .as_any()
                    .downcast_ref::<re_chunk::external::arrow::array::Int64Array>()
                    .context("Unexpected table clock Arrow datatype")?;
                (!clock.is_null(0)).then(|| clock.value(0))
            };
            let mut cells = Vec::new();
            for (array, column) in arrays[usize::from(!static_only)..].iter().zip(&columns) {
                let mut cell = format::cell(array)?;
                if !cell.null
                    && let ColumnDescriptor::Component(column) = column
                {
                    let q = recording.db.latest_at(
                        &re_chunk_store::LatestAtQuery::new(name, time.unwrap_or(0)),
                        &column.entity_path,
                        [column.component],
                    );
                    if let Some((recorded, row)) =
                        q.get(column.component).and_then(|c| c.index(Some(&name)))
                    {
                        cell.source_time = (!recorded.is_static()).then(|| recorded.as_i64());
                        cell.source_row_id = Some(row.to_string());
                    } else {
                        ensure!(
                            cell.instances == 0,
                            "SDK returned a nonempty component without source provenance"
                        );
                        cell.derived_clear = true;
                    }
                }
                cells.push(cell);
            }
            page.rows.push(Row { time, cells });
            ensure!(
                page.rows.len() <= MAX_ROWS + 1,
                "Dataframe exceeded bounded candidate rows"
            );
        }
        if static_only {
            ensure!(
                page.rows.len() <= 1,
                "Static dataframe returned multiple rows"
            );
            ensure!(
                serde_json::to_vec(&page)?.len() <= MAX_PAGE_BYTES,
                "Static table row exceeds transfer allowance"
            );
            return Ok(page);
        }
        // Reduce a wide page before delivery; each formatted cell is independently bounded.
        // Keyset cursors always advance over scanned holes, but never skip an unreturned row.
        let mut reduced = page.rows.len() > request.rows;
        if request.direction == Direction::Before && reduced {
            page.rows.drain(..page.rows.len() - request.rows);
        } else {
            page.rows.truncate(request.rows);
        }
        while serde_json::to_vec(&page)?.len() > MAX_PAGE_BYTES {
            ensure!(
                page.rows.len() > 1,
                "A single table row exceeds512KiB allowance"
            );
            reduced = true;
            if request.direction == Direction::Before {
                page.rows.remove(0);
            } else {
                page.rows.pop();
            }
        }
        let first_scanned = *candidates.first().unwrap();
        let last_scanned = *candidates.last().unwrap();
        let first = if reduced && request.direction == Direction::Before {
            page.rows
                .first()
                .and_then(|r| r.time)
                .unwrap_or(first_scanned)
        } else {
            first_scanned
        };
        let last = if reduced && request.direction == Direction::After {
            page.rows
                .last()
                .and_then(|r| r.time)
                .unwrap_or(last_scanned)
        } else {
            last_scanned
        };
        page.has_before =
            candidates::has_neighbor(recording, name, &schema, settings, first, Direction::Before)?;
        page.has_after =
            candidates::has_neighbor(recording, name, &schema, settings, last, Direction::After)?;
        page.previous = page.has_before.then_some(first);
        page.next = page.has_after.then_some(last);
        if reduced {
            page.diagnostic =
                Some("Wide table page reduced to the bounded transfer allowance".into());
        }
        ensure!(
            serde_json::to_vec(&page)?.len() <= MAX_PAGE_BYTES,
            "Table page exceeds512KiB transfer allowance"
        );
        Ok(page)
    }
}

#[cfg(feature = "paging")]
mod paged;
