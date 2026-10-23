//! Original text-panel rows for prepared paging, filtering and latest-at documents.
//! Long bodies remain complete; a row outside the package's8MiB admission is rejected.
use crate::{
    StoreHub,
    normalized_plots::{ComponentRow, Rows},
    panel_query as q,
};
use anyhow::{Context, Result, ensure};
use re_entity_db::EntityDb;
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{archetypes as a, components as c};
use re_types_core::{Component, ComponentIdentifier};
use serde::Serialize;

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum TextKind {
    Logs,
    Documents,
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct TextSource {
    pub entity_idx: u32,
    pub path: String,
    pub kind: TextKind,
}
#[derive(Clone, Debug, Serialize)]
pub struct TextDescriptor {
    pub entity_idx: u32,
    pub entity_path: String,
    pub source_kind: TextKind,
    pub component: String,
    pub encoding: String,
}
const MAX_BYTES: usize = 8 * 1024 * 1024;
fn string(value: &str, bytes: &mut Vec<u8>) -> Result<()> {
    ensure!(
        value.len() <= MAX_BYTES - 8 && value.len() + 4 <= MAX_BYTES - bytes.len(),
        "Normalized text exceeds8MiB row admission"
    );
    bytes.extend((value.len() as u32).to_le_bytes());
    bytes.extend(value.as_bytes());
    Ok(())
}
#[allow(clippy::too_many_arguments)]
fn emit<C: Component + Clone>(
    db: &EntityDb,
    timeline: TimelineName,
    path: &EntityPath,
    component: ComponentIdentifier,
    window: [i64; 2],
    bootstrap: bool,
    source: &TextSource,
    encoding: &str,
    encode: impl Fn(Vec<C>) -> Result<Vec<u8>>,
    visitor: &mut impl FnMut(TextDescriptor, &mut Rows<'_>) -> Result<()>,
) -> Result<()> {
    let rows = q::rows::<C>(db, timeline, path, component, window, bootstrap)?;
    let descriptor = TextDescriptor {
        entity_idx: source.entity_idx,
        entity_path: source.path.clone(),
        source_kind: source.kind,
        component: component.to_string(),
        encoding: encoding.into(),
    };
    let mut rows = rows.into_iter().map(|((time, row_id), values)| {
        let values = encode(values)?;
        ensure!(
            values.len() <= MAX_BYTES,
            "Normalized text row exceeds8MiB admission"
        );
        Ok(ComponentRow {
            time,
            row_id: row_id.as_u128(),
            values,
        })
    });
    visitor(descriptor, &mut rows)
}
impl StoreHub {
    pub fn visit_normalized_text_components(
        &self,
        store: &str,
        timeline: &str,
        sources: &[TextSource],
        window: [i64; 2],
        mut visitor: impl FnMut(TextDescriptor, &mut Rows<'_>) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            window[0] <= window[1] && sources.len() <= 64,
            "Invalid normalized text query"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown normalized text recording")?;
        let timeline = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown normalized text timeline")?;
        for source in sources {
            let path = EntityPath::from(source.path.as_str());
            let logs = source.kind == TextKind::Logs;
            emit::<c::Text>(
                &recording.db,
                timeline,
                &path,
                if logs {
                    a::TextLog::descriptor_text().component
                } else {
                    a::TextDocument::descriptor_text().component
                },
                window,
                !logs,
                source,
                "utf8_text",
                |values| {
                    let mut bytes = if let Some(first) = values.first() {
                        let mut bytes = (if logs { 2u32 } else { 1 }).to_le_bytes().to_vec();
                        string(first.0.as_str(), &mut bytes)?;
                        // Search the complete original body before applying the display truncation.
                        if logs {
                            string(&first.0.as_str().to_lowercase(), &mut bytes)?;
                        }
                        bytes
                    } else {
                        0u32.to_le_bytes().to_vec()
                    };
                    bytes.shrink_to_fit();
                    Ok(bytes)
                },
                &mut visitor,
            )?;
            if logs {
                emit::<c::TextLogLevel>(
                    &recording.db,
                    timeline,
                    &path,
                    a::TextLog::descriptor_level().component,
                    window,
                    true,
                    source,
                    "utf8",
                    |values| {
                        let mut bytes = (values.len() as u32).to_le_bytes().to_vec();
                        for value in values {
                            string(&crate::text_panels::level(value.0.as_str()), &mut bytes)?;
                        }
                        Ok(bytes)
                    },
                    &mut visitor,
                )?;
                emit::<c::Color>(
                    &recording.db,
                    timeline,
                    &path,
                    a::TextLog::descriptor_color().component,
                    window,
                    true,
                    source,
                    "rgba8",
                    |values| {
                        let mut bytes = (values.len() as u32).to_le_bytes().to_vec();
                        for value in values {
                            bytes.extend(value.0.to_array());
                        }
                        Ok(bytes)
                    },
                    &mut visitor,
                )?;
            } else {
                emit::<c::MediaType>(
                    &recording.db,
                    timeline,
                    &path,
                    a::TextDocument::descriptor_media_type().component,
                    window,
                    true,
                    source,
                    "utf8",
                    |values| {
                        let mut bytes = (values.len() as u32).to_le_bytes().to_vec();
                        for value in values {
                            ensure!(
                                value.0.as_str().len() <= 256,
                                "Document media type is oversized"
                            );
                            string(value.0.as_str(), &mut bytes)?;
                        }
                        Ok(bytes)
                    },
                    &mut visitor,
                )?;
            }
            let descriptor = TextDescriptor {
                entity_idx: source.entity_idx,
                entity_path: source.path.clone(),
                source_kind: source.kind,
                component: "RerunXR:effective_clear".into(),
                encoding: "bool".into(),
            };
            let mut clear = q::clears(&recording.db, timeline, &path, window)?
                .into_iter()
                .map(|(time, row)| {
                    Ok(ComponentRow {
                        time,
                        row_id: row.as_u128(),
                        values: vec![1, 0, 0, 0, 1],
                    })
                });
            visitor(descriptor, &mut clear)?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::BTreeMap;
    type Streams = BTreeMap<(u32, String, String), BTreeMap<(i64, u128), Vec<u8>>>;
    fn collect(
        hub: &StoreHub,
        store: &str,
        sources: &[TextSource],
        window: [i64; 2],
        out: &mut Streams,
    ) -> Result<()> {
        hub.visit_normalized_text_components(
            store,
            "recording",
            sources,
            window,
            |descriptor, rows| {
                let target = out
                    .entry((
                        descriptor.entity_idx,
                        descriptor.component,
                        descriptor.encoding,
                    ))
                    .or_default();
                for row in rows {
                    let row = row?;
                    if let Some(old) = target.insert((row.time, row.row_id), row.values.clone()) {
                        assert_eq!(old, row.values);
                    }
                }
                Ok(())
            },
        )
    }
    fn text(bytes: &[u8], column: usize) -> &str {
        let mut cursor = 4;
        for i in 0..=column {
            let length = u32::from_le_bytes(bytes[cursor..cursor + 4].try_into().unwrap()) as usize;
            cursor += 4;
            if i == column {
                return std::str::from_utf8(&bytes[cursor..cursor + length]).unwrap();
            }
            cursor += length;
        }
        unreachable!()
    }
    #[test]
    fn sdk_text_rows_preserve_paging_static_documents_clear_ids_and_same_time_logs() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::rich_panels_fixture::fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let sources = [
            TextSource {
                entity_idx: 21,
                path: "/logs/controller".into(),
                kind: TextKind::Logs,
            },
            TextSource {
                entity_idx: 22,
                path: "/documents/status".into(),
                kind: TextKind::Documents,
            },
            TextSource {
                entity_idx: 23,
                path: "/documents/static".into(),
                kind: TextKind::Documents,
            },
        ];
        let base = crate::rich_panels_fixture::BASE;
        let step = 10_000_003;
        let mut whole = Streams::new();
        collect(
            &hub,
            &store,
            &sources,
            [base, base + 159 * step],
            &mut whole,
        )?;
        let mut paged = Streams::new();
        for first in [0, 40, 80, 120] {
            collect(
                &hub,
                &store,
                &sources,
                [base + first * step, base + (first + 39) * step],
                &mut paged,
            )?;
        }
        assert_eq!(whole, paged);
        let logs = &whole[&(
            21,
            a::TextLog::descriptor_text().component.to_string(),
            "utf8_text".into(),
        )];
        assert_eq!(logs.len(), 168);
        assert_eq!(logs.keys().filter(|(time, _)| *time == base).count(), 2);
        for values in logs.values() {
            assert_eq!(text(values, 1), text(values, 0).to_lowercase());
        }
        let static_doc = &whole[&(
            23,
            a::TextDocument::descriptor_text().component.to_string(),
            "utf8_text".into(),
        )];
        assert_eq!(static_doc.len(), 1);
        assert_eq!(static_doc.first_key_value().unwrap().0.0, i64::MIN);
        assert!(
            text(static_doc.first_key_value().unwrap().1, 0).contains("中文 日本語 한글 😀 🚀")
        );
        assert_eq!(
            whole[&(22, "RerunXR:effective_clear".into(), "bool".into())].len(),
            1
        );
        Ok(())
    }
    #[test]
    fn complete_log_body_and_native_search_text_survive_display_truncation() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("prepared_long_log").memory()?;
        rec.set_timestamp_nanos_since_epoch("recording", 10);
        let body = format!("{} İΣ Σς 中文 😀 SEARCHME", "A".repeat(20_000));
        rec.log(
            "logs/controller",
            &a::TextLog::new(body.clone()).with_level("ßerror"),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let sources = [TextSource {
            entity_idx: 21,
            path: "/logs/controller".into(),
            kind: TextKind::Logs,
        }];
        let mut rows = Streams::new();
        collect(&hub, &store, &sources, [10, 10], &mut rows)?;
        let values = rows[&(
            21,
            a::TextLog::descriptor_text().component.to_string(),
            "utf8_text".into(),
        )]
            .first_key_value()
            .unwrap()
            .1;
        assert_eq!(text(values, 0), body);
        assert_eq!(text(values, 1), body.to_lowercase());
        let level = rows[&(
            21,
            a::TextLog::descriptor_level().component.to_string(),
            "utf8".into(),
        )]
            .first_key_value()
            .unwrap()
            .1;
        assert_eq!(text(level, 0), "SSERROR");
        let page = hub.text_log_page(
            &store,
            "recording",
            &[(21, "/logs/controller".into())],
            [10, 10],
            10,
            None,
            None,
            &crate::text_panels::LogFilter {
                text: "searchme".into(),
                ..Default::default()
            },
            1,
        )?;
        assert_eq!(page.rows.len(), 1);
        assert!(page.rows[0].truncated);
        assert!(!page.rows[0].text.contains("SEARCHME"));
        Ok(())
    }
    #[test]
    fn static_documents_and_untimed_logs_keep_original_clock_inventory_empty() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("prepared_static_text").memory()?;
        rec.log_static(
            "document",
            &a::TextDocument::new("# Static 中文 😀").with_media_type("text/markdown"),
        )?;
        rec.log_static("logs", &a::TextLog::new("Untimed source log"))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let clock = crate::navigation::STATIC_TIMELINE;
        assert_eq!(
            hub.transform_clock_plan(&store, clock, 0, 30)?
                .sources()
                .count(),
            0
        );
        let docs = hub.text_documents_at(&store, clock, 0, &[(7, "/document".into())])?;
        assert_eq!(docs.len(), 1);
        assert_eq!(docs[0].text, "# Static 中文 😀");
        assert_eq!(docs[0].sample_time, None);
        let logs = hub.text_log_page(
            &store,
            clock,
            &[(8, "/logs".into())],
            [0, 0],
            0,
            None,
            None,
            &crate::text_panels::LogFilter::default(),
            14,
        )?;
        assert!(logs.rows.is_empty());
        assert_eq!(logs.source_count, 0);
        let sources = [
            TextSource {
                entity_idx: 7,
                path: "/document".into(),
                kind: TextKind::Documents,
            },
            TextSource {
                entity_idx: 8,
                path: "/logs".into(),
                kind: TextKind::Logs,
            },
        ];
        let mut count = 0;
        hub.visit_normalized_text_components(&store, clock, &sources, [0, 0], |_, rows| {
            for row in rows {
                assert_eq!(row?.time, i64::MIN);
                count += 1;
            }
            Ok(())
        })?;
        assert!(count >= 2);
        assert!(
            hub.recordings
                .iter()
                .find(|(id, _)| id.to_string() == store)
                .unwrap()
                .1
                .db
                .timelines()
                .is_empty()
        );
        Ok(())
    }
}
