use re_chunk::RowId;
// Bounded recorded log pages and clear-aware latest documents.
use crate::{StoreHub, panel_query as q};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components as c};
use serde::{Deserialize, Serialize};
use std::collections::BTreeSet;
const PAGE_ROWS: usize = 256;
const PAGE_BYTES: usize = 1024 * 1024;
const TEXT_BYTES: usize = 16 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq, PartialOrd, Ord)]
pub struct LogCursor {
    #[serde(rename = "t")]
    pub time: i64,
    pub row_id: String,
    pub entity_idx: u32,
}
#[derive(Clone, Debug, Serialize)]
pub struct LogRow {
    #[serde(flatten)]
    pub cursor: LogCursor,
    pub entity_path: String,
    pub text: String,
    pub level: String,
    pub rgba: Option<[u8; 4]>,
    pub truncated: bool,
}
#[derive(Clone, Debug, Serialize)]
pub struct LogPage {
    pub rows: Vec<LogRow>,
    pub has_before: bool,
    pub has_after: bool,
    pub source_count: usize,
    pub truncated_rows: usize,
}
#[derive(Clone, Debug, Default)]
pub struct LogFilter {
    pub levels: BTreeSet<String>,
    pub text: String,
    pub paths: BTreeSet<String>,
}

#[derive(Clone, Debug, Serialize)]
pub struct Document {
    pub entity_idx: u32,
    pub entity_path: String,
    pub text: String,
    pub media_type: String,
    pub truncated: bool,
    pub sample_time: Option<i64>,
}
fn bounded(text: &str, limit: usize) -> (&str, bool) {
    let mut end = text.len().min(limit);
    while !text.is_char_boundary(end) {
        end -= 1;
    }
    (&text[..end], end < text.len())
}
pub(crate) fn level(value: &str) -> String {
    let value = value.to_uppercase();
    bounded(&value, 64).0.to_owned()
}
impl StoreHub {
    /// Stable keyset paging across same-timestamp log rows. `before` pages end
    /// strictly before the token; `after` pages begin strictly after it. Initial
    /// pages are centered on the authoritative cursor, never an invented rate.
    #[allow(clippy::too_many_arguments)]
    pub fn text_log_page(
        &self,
        store: &str,
        timeline: &str,
        paths: &[(u32, String)],
        window: [i64; 2],
        cursor: i64,
        before: Option<&LogCursor>,
        after: Option<&LogCursor>,
        filter: &LogFilter,
        limit: usize,
    ) -> Result<LogPage> {
        ensure!(
            window[0] <= window[1]
                && cursor >= window[0]
                && cursor <= window[1]
                && paths.len() <= 256
                && (1..=PAGE_ROWS).contains(&limit),
            "Invalid log page allocation"
        );
        ensure!(
            before.is_none() || after.is_none(),
            "Log paging direction is ambiguous"
        );
        ensure!(
            filter.text.len() <= 256 && filter.levels.len() <= 32 && filter.paths.len() <= 256,
            "Log filter limit exceeded"
        );
        for token in [before, after].into_iter().flatten() {
            let _: RowId = token.row_id.parse().context("Invalid log paging row id")?;
        }
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let db = &recording.db;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|t| t.as_str() == timeline)
            .context("Unknown log timeline")?;
        let needle = filter.text.to_lowercase();
        let mut result = vec![];
        let mut source_count = 0usize;
        let mut source_bytes = 0usize;
        for (entity_idx, path) in paths {
            if !filter.paths.is_empty() && !filter.paths.contains(path) {
                continue;
            }
            let entity = EntityPath::from(path.as_str());
            let clears = q::clears(db, name, &entity, window)?;
            let texts = q::rows::<c::Text>(
                db,
                name,
                &entity,
                archetypes::TextLog::descriptor_text().component,
                window,
                false,
            )?;
            let levels = q::rows::<c::TextLogLevel>(
                db,
                name,
                &entity,
                archetypes::TextLog::descriptor_level().component,
                window,
                true,
            )?;
            let colors = q::rows::<c::Color>(
                db,
                name,
                &entity,
                archetypes::TextLog::descriptor_color().component,
                window,
                true,
            )?;
            for (index, texts) in texts {
                if index.0 == i64::MIN {
                    continue;
                }
                let Some(text) = texts.first() else {
                    continue;
                };
                source_count += 1;
                ensure!(
                    source_count <= 100_000,
                    "Log source query exceeds100000rows; narrow visible window"
                );
                source_bytes = source_bytes
                    .checked_add(text.0.as_str().len())
                    .context("Log source size overflow")?;
                ensure!(
                    source_bytes <= 32 * 1024 * 1024,
                    "Log source query exceeds32MiB; narrow visible window"
                );
                let severity = q::value_after_clears(&levels, index, 0, &clears)
                    .map_or_else(|| "INFO".to_owned(), |v| level(v.0.as_str()));
                if !filter.levels.is_empty() && !filter.levels.contains(&severity) {
                    continue;
                }
                if !needle.is_empty() && !text.0.as_str().to_lowercase().contains(&needle) {
                    continue;
                }
                let (text, truncated) = bounded(text.0.as_str(), TEXT_BYTES);
                result.push(LogRow {
                    cursor: LogCursor {
                        time: index.0,
                        row_id: index.1.to_string(),
                        entity_idx: *entity_idx,
                    },
                    entity_path: path.clone(),
                    text: text.into(),
                    level: severity,
                    rgba: q::value_after_clears(&colors, index, 0, &clears).map(|c| c.0.to_array()),
                    truncated,
                });
            }
        }
        // RowId's textual representation is fixed-width chronological hex.
        result.sort_by(|a, b| a.cursor.cmp(&b.cursor));
        result.dedup_by(|a, b| a.cursor == b.cursor);
        let count = result.len();
        let begin = if let Some(token) = after {
            result.partition_point(|r| r.cursor <= *token)
        } else if let Some(token) = before {
            result
                .partition_point(|r| r.cursor < *token)
                .saturating_sub(limit)
        } else {
            let at = result.partition_point(|r| r.cursor.time <= cursor);
            at.saturating_sub(limit / 2)
                .min(count.saturating_sub(limit))
        };
        let end = if let Some(token) = before {
            result.partition_point(|r| r.cursor < *token)
        } else {
            (begin + limit).min(count)
        };
        let mut bytes = 0;
        let mut rows = vec![];
        for row in result.drain(begin..end) {
            let cost = row.text.len() + row.entity_path.len() + row.level.len() + 128;
            if bytes + cost > PAGE_BYTES {
                break;
            }
            bytes += cost;
            rows.push(row);
        }
        let delivered = rows.len();
        let truncated_rows = rows.iter().filter(|r| r.truncated).count();
        Ok(LogPage {
            rows,
            has_before: begin > 0,
            has_after: begin + delivered < count,
            source_count,
            truncated_rows,
        })
    }
    pub fn text_documents_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String)],
    ) -> Result<Vec<Document>> {
        ensure!(paths.len() <= 64, "Too many visible document panels");
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let db = &recording.db;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|t| t.as_str() == timeline)
            .context("Unknown document timeline")?;
        let query = LatestAtQuery::new(name, cursor);
        let text_id = archetypes::TextDocument::descriptor_text().component;
        let media_id = archetypes::TextDocument::descriptor_media_type().component;
        let mut out = vec![];
        let mut total = 0;
        for (id, path) in paths {
            let entity = EntityPath::from(path.as_str());
            let latest = db.latest_at(&query, &entity, [text_id, media_id]);
            let Some(text) = latest
                .component_batch::<c::Text>(text_id)
                .and_then(|v| v.into_iter().next())
            else {
                continue;
            };
            let (text, truncated) = bounded(text.0.as_str(), 256 * 1024);
            total += text.len();
            ensure!(total <= 1024 * 1024, "Visible documents exceed1MiB");
            let media_type = latest
                .component_batch::<c::MediaType>(media_id)
                .and_then(|v| v.into_iter().next())
                .map(|v| v.0.as_str().to_owned())
                .unwrap_or_else(|| "text/plain".into());
            ensure!(media_type.len() <= 256, "Document media type is oversized");
            let sample_time = latest
                .get(text_id)
                .and_then(|c| c.index(Some(&name)))
                .and_then(|(t, _)| (t != re_log_types::TimeInt::STATIC).then(|| t.as_i64()));
            out.push(Document {
                entity_idx: *id,
                entity_path: path.clone(),
                text: text.into(),
                media_type,
                truncated,
                sample_time,
            });
        }
        Ok(out)
    }
}
