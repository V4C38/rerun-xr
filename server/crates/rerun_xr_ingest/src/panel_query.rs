use re_chunk::RowId;
// Shared bounded indexed component streams for plot/log panels.
use anyhow::{Result, ensure};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_entity_db::EntityDb;
use re_log_types::{AbsoluteTimeRange, EntityPath, TimeInt, TimelineName};
use re_types_core::{Component, ComponentIdentifier};
use std::collections::BTreeMap;
pub type Index = (i64, RowId);
pub const MAX_ROWS: usize = 1_000_000;
/// Deduplicate physical/projected chunks by source row ID, never timestamp:
/// different source records at the same timestamp remain distinct records.
pub fn rows<C: Component + Clone>(
    db: &EntityDb,
    name: TimelineName,
    path: &EntityPath,
    component: ComponentIdentifier,
    window: [i64; 2],
    bootstrap: bool,
) -> Result<BTreeMap<Index, Vec<C>>> {
    let query = RangeQuery::new(name, AbsoluteTimeRange::new(window[0], window[1]));
    let engine = db.storage_engine();
    let mut result = BTreeMap::new();
    let mut cells = 0usize;
    for chunk in engine
        .store()
        .range_relevant_chunks(ChunkTrackingMode::Report, &query, path, component)
        .chunks
    {
        let chunk = chunk.range(&query, component);
        for ((time, row), values) in chunk
            .iter_component_indices(name, component)
            .zip(chunk.iter_component::<C>(component))
        {
            let time = if time == TimeInt::STATIC {
                i64::MIN
            } else {
                time.as_i64()
            };
            ensure!(
                result.len() < MAX_ROWS || result.contains_key(&(time, row)),
                "Panel query exceeds one million component rows; narrow visible window"
            );
            if !result.contains_key(&(time, row)) {
                cells = cells
                    .checked_add(values.len())
                    .ok_or_else(|| anyhow::anyhow!("Panel component size overflow"))?;
                ensure!(
                    cells <= MAX_ROWS,
                    "Panel query exceeds one million component cells; narrow visible window"
                );
            }
            result.insert((time, row), values.to_vec());
        }
    }
    if bootstrap {
        let at = db.latest_at(&LatestAtQuery::new(name, window[0]), path, [component]);
        if let Some(values) = at.component_batch::<C>(component)
            && let Some((time, row)) = at.get(component).and_then(|chunk| chunk.index(Some(&name)))
        {
            let time = if time == TimeInt::STATIC {
                i64::MIN
            } else {
                time.as_i64()
            };
            result.entry((time, row)).or_insert(values);
        }
    }
    Ok(result)
}
/// Temporal clears reset bootstrapped styling; authored static rows retain the
/// upstream static precedence and cannot be removed by a temporal clear.
pub fn value_after_clears<'a, C>(
    rows: &'a BTreeMap<Index, Vec<C>>,
    at: Index,
    column: usize,
    clears: &[Index],
) -> Option<&'a C> {
    let (index, values) = rows.range(..=at).next_back()?;
    if index.0 != i64::MIN
        && clears
            .iter()
            .rev()
            .find(|clear| **clear <= at)
            .is_some_and(|clear| clear > index)
    {
        return None;
    }
    values.get(column).or_else(|| values.last())
}
pub fn component(archetype: &str, field: &str) -> ComponentIdentifier {
    ComponentIdentifier::try_new(format!("{archetype}:{field}"))
        .expect("nonempty component descriptor")
}
/// All ancestor recursive clears, maintaining original ordering with source rows.
pub fn clears(
    db: &EntityDb,
    name: TimelineName,
    path: &EntityPath,
    window: [i64; 2],
) -> Result<Vec<Index>> {
    let component = re_sdk_types::archetypes::Clear::descriptor_is_recursive().component;
    let mut ancestor = Some(path.clone());
    let mut out = vec![];
    while let Some(current) = ancestor {
        for (index, values) in rows::<re_types_core::components::ClearIsRecursive>(
            db, name, &current, component, window, false,
        )? {
            if index.0 != i64::MIN
                && (current == *path || values.first().is_some_and(|v| bool::from(v.0)))
            {
                out.push(index);
            }
        }
        ancestor = current.parent();
    }
    out.sort_unstable();
    out.dedup();
    Ok(out)
}
