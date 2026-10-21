//! Bounded source component inspection at the selected cursor. Raw image/mesh
//! blobs are never expanded into an unbounded control response.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk::external::arrow::{
    array::RecordBatch,
    datatypes::{Field, Schema},
    json::writer::{JsonArray, WriterBuilder},
};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use serde_json::{Value, json};
use std::{
    io::{self, Write},
    sync::Arc,
};
const COMPONENT_LIMIT: usize = 64;
// Leave room for descriptor and preview metadata inside the 8 KiB row cap.
const VALUE_BYTES: usize = 7168;
const TOTAL_BYTES: usize = 65536;
struct Limited(Vec<u8>);
impl Write for Limited {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if bytes.len() > VALUE_BYTES.saturating_sub(self.0.len()) {
            return Err(io::Error::other(
                "Selected component exceeds bounded inspection value limit",
            ));
        }
        self.0.extend_from_slice(bytes);
        Ok(bytes.len())
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}
impl StoreHub {
    pub fn selection_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        instance: Option<usize>,
    ) -> Result<Value> {
        let recording = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .map(|(_, r)| r)
            .context("Selected recording is absent")?;
        let timeline = recording
            .db
            .timelines()
            .into_keys()
            .find(|t| t.as_str() == timeline)
            .context("Selected timeline is absent")?;
        let path = EntityPath::from(path);
        let engine = recording.db.storage_engine();
        let schema = engine.store().schema();
        let mut descriptors = schema
            .all_components_for_entity(&path)
            .into_iter()
            .flatten()
            .filter_map(|component| schema.entity_component_descriptor(&path, *component))
            .collect::<Vec<_>>();
        ensure!(!descriptors.is_empty(), "Selected source entity is absent");
        descriptors.sort_by_key(|d| d.component.as_str());
        descriptors.dedup_by_key(|d| d.component);
        let source_components = descriptors.len();
        let mut truncated = source_components > COMPONENT_LIMIT;
        let mut components = Vec::new();
        let mut bytes = 0;
        for descriptor in descriptors.into_iter().take(COMPONENT_LIMIT) {
            let query = LatestAtQuery::new(timeline, cursor);
            let latest = recording
                .db
                .latest_at(&query, &path, [descriptor.component]);
            let Some(array) = latest.component_batch_raw(descriptor.component) else {
                continue;
            };
            if array.is_empty() {
                continue;
            }
            let source_instances = array.len();
            let selected = if source_instances == 1 {
                0
            } else {
                instance.unwrap_or(0)
            };
            let name = descriptor
                .component
                .as_str()
                .chars()
                .take(256)
                .collect::<String>();
            let mut component = json!({"component":name,"name_truncated":descriptor.component.as_str().chars().count()>256,"source_instances":source_instances,"instance_index":if instance.is_some()||source_instances==1{Some(selected)}else{None},"preview":instance.is_none()&&source_instances>1});
            if selected >= source_instances {
                component["reason"] =
                    json!("Selected primitive has no corresponding component instance");
            } else {
                let preview = if instance.is_none() {
                    source_instances.min(8)
                } else {
                    1
                };
                let array = array.slice(selected, preview);
                let field = Field::new("value", array.data_type().clone(), true);
                let batch = RecordBatch::try_new(Arc::new(Schema::new(vec![field])), vec![array])?;
                let mut writer = WriterBuilder::new()
                    .with_explicit_nulls(true)
                    .build::<_, JsonArray>(Limited(Vec::new()));
                match writer.write(&batch).and_then(|()| writer.finish()) {
                    Ok(()) => {
                        let rows: Value = serde_json::from_slice(&writer.into_inner().0)?;
                        component["value"] = if preview == 1 {
                            rows[0]["value"].clone()
                        } else {
                            Value::Array(
                                rows.as_array()
                                    .unwrap()
                                    .iter()
                                    .map(|row| row["value"].clone())
                                    .collect(),
                            )
                        };
                    }
                    Err(error) => {
                        component["reason"] = json!(format!(
                            "Component cannot be inspected as bounded JSON: {error}"
                        ))
                    }
                }
            }
            let mut size = serde_json::to_vec(&component)?.len();
            if size > 8192 {
                component = json!({"component":descriptor.component.as_str().chars().take(512).collect::<String>(),"reason":"Selected component exceeds 8192-byte inspection row limit"});
                size = serde_json::to_vec(&component)?.len();
            }
            if size > TOTAL_BYTES.saturating_sub(bytes) {
                truncated = true;
                break;
            }
            bytes += size;
            components.push(component);
        }
        Ok(
            json!({"entity_path":path.to_string(),"t":cursor,"source_components":source_components,"delivered_components":components.len(),"components":components,"truncated":truncated}),
        )
    }
}

#[cfg(test)]
#[path = "selection_tests.rs"]
mod tests;
