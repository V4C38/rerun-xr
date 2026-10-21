//! Bounded keyset row clocks before QueryHandle initialization. Stored chunks
//! are only borrowed; selected cell payloads are never decoded here.
use super::{Direction, Request, Settings};
use crate::Recording;
use anyhow::{Result, ensure};
use re_chunk::{ArrowArray as _, ComponentIdentifier};
use re_chunk_store::ColumnDescriptor;
use re_log_types::{EntityPath, TimelineName};
use std::collections::{BTreeMap, BTreeSet};
const MAX_CHUNKS: usize = 65536;
const MAX_ROW_PROBES: usize = 1_000_000;
pub(super) fn window(
    recording: &Recording,
    name: TimelineName,
    schema: &[ColumnDescriptor],
    settings: &Settings,
    request: &Request,
) -> Result<BTreeSet<i64>> {
    #[cfg(feature = "paging")]
    if let Some(scope) = crate::paging::context::current(&recording.db.store_id().to_string()) {
        return super::paged::window(
            &scope,
            &recording.db.store_id().to_string(),
            name,
            schema,
            settings,
            request,
        );
    }
    let limit = request.rows + 1;
    let mut paths = BTreeMap::<EntityPath, BTreeSet<ComponentIdentifier>>::new();
    for column in schema {
        if let ColumnDescriptor::Component(c) = column
            && settings.not_null.as_ref().is_none_or(|p| {
                EntityPath::parse_forgiving(&p.entity_path) == c.entity_path
                    && p.component == c.component.as_str()
            })
        {
            paths
                .entry(c.entity_path.clone())
                .or_default()
                .insert(c.component);
        }
    }
    let mut ancestors = BTreeSet::new();
    for path in paths.keys() {
        let mut current = Some(path.clone());
        while let Some(path) = current {
            ensure!(
                ancestors.len() <= 8192,
                "Table ancestor metadata allowance exceeded"
            );
            ancestors.insert(path.clone());
            current = path.parent();
        }
    }
    let clear = re_sdk_types::archetypes::Clear::descriptor_is_recursive().component;
    let range = settings.range.unwrap_or([i64::MIN, i64::MAX]);
    let mut selected = BTreeSet::new();
    let mut probes = 0usize;
    let mut chunks = 0usize;
    let engine = recording.db.storage_engine();
    let store = engine.store();
    for chunk in store.physical_chunks() {
        let path = chunk.entity_path();
        let components = paths.get(path);
        let inherited = ancestors.contains(path);
        if components.is_none() && !inherited {
            continue;
        }
        let Some(time) = chunk.timelines().get(&name) else {
            continue;
        };
        chunks += 1;
        ensure!(
            chunks <= MAX_CHUNKS,
            "Table source clock work exceeds65536 chunks; use a bounded source index"
        );
        let arrays = components
            .into_iter()
            .flat_map(|c| c.iter())
            .filter_map(|c| chunk.components().get_array(*c))
            .collect::<Vec<_>>();
        let clear_array = inherited
            .then(|| chunk.components().get_array(clear))
            .flatten();
        if arrays.is_empty() && clear_array.is_none() {
            continue;
        }
        let raw = time.times_raw();
        let ordered = chunk.is_timeline_sorted(&name);
        let valid = |row: usize| {
            if arrays.iter().any(|array| array.is_valid(row)) {
                return true;
            }
            let Some(array) = clear_array.filter(|a| a.is_valid(row)) else {
                return false;
            };
            if components.is_some() {
                return true;
            }
            let value = array.value(row);
            value
                .as_any()
                .downcast_ref::<re_chunk::external::arrow::array::BooleanArray>()
                .is_some_and(|a| !a.is_empty() && !a.is_null(0) && a.value(0))
        };
        let accept = |time: i64| {
            time >= range[0]
                && time <= range[1]
                && request.anchor.is_none_or(|anchor| match request.direction {
                    Direction::Before => time < anchor,
                    Direction::After => time > anchor,
                })
        };
        let mut add = |row: usize| -> Result<()> {
            probes += 1;
            ensure!(
                probes <= MAX_ROW_PROBES,
                "Table source clock work exceeds one million row probes; use a bounded source index"
            );
            let t = raw[row];
            if accept(t) && valid(row) {
                selected.insert(t);
                if selected.len() > limit {
                    match request.direction {
                        Direction::Before => {
                            selected.pop_first();
                        }
                        Direction::After => {
                            selected.pop_last();
                        }
                    }
                }
            }
            Ok(())
        };
        if ordered {
            let low = raw.partition_point(|t| {
                *t < range[0]
                    || request
                        .anchor
                        .is_some_and(|a| request.direction == Direction::After && *t <= a)
            });
            let high = raw.partition_point(|t| {
                *t <= range[1]
                    && request
                        .anchor
                        .is_none_or(|a| request.direction != Direction::Before || *t < a)
            });
            match request.direction {
                Direction::After => {
                    let mut emitted = BTreeSet::new();
                    for (row, &time) in raw.iter().enumerate().take(high).skip(low) {
                        if valid(row) {
                            emitted.insert(time);
                        }
                        add(row)?;
                        if emitted.len() >= limit {
                            break;
                        }
                    }
                }
                Direction::Before => {
                    let mut emitted = BTreeSet::new();
                    for row in (low..high).rev() {
                        if valid(row) {
                            emitted.insert(raw[row]);
                        }
                        add(row)?;
                        if emitted.len() >= limit {
                            break;
                        }
                    }
                }
            }
        } else {
            for row in 0..raw.len() {
                add(row)?;
            }
        }
    }
    Ok(selected)
}
pub(super) fn has_neighbor(
    recording: &Recording,
    name: TimelineName,
    schema: &[ColumnDescriptor],
    settings: &Settings,
    time: i64,
    direction: Direction,
) -> Result<bool> {
    Ok(!window(
        recording,
        name,
        schema,
        settings,
        &Request {
            anchor: Some(time),
            direction,
            rows: 1,
            column_offset: 0,
            columns: 1,
        },
    )?
    .is_empty())
}
