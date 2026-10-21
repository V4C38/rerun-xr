//! Instruction-scoped raw query resolution, reusable by latest-at providers.
use super::{
    RecordedBlueprint, View,
    mappings::{Binding, ComponentSelector, Instruction, MappedChunk},
};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_types_core::ComponentIdentifier;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Debug, Serialize)]
pub struct ComponentProvenance {
    pub origin: String,
    pub source_store_id: String,
    pub source_entity_path: String,
    pub source_component: String,
    pub source_time: Option<i64>,
    pub source_row_id: String,
    pub selector: Option<String>,
}
pub struct MappedLatest {
    results: re_query::LatestAtResults,
    pub provenance: BTreeMap<String, ComponentProvenance>,
    // Leases outlive the result arrays during conversion.
    _mapped: Vec<MappedChunk>,
}
impl std::ops::Deref for MappedLatest {
    type Target = re_query::LatestAtResults;
    fn deref(&self) -> &Self::Target {
        &self.results
    }
}
impl MappedLatest {
    pub fn native(results: re_query::LatestAtResults) -> Self {
        Self {
            results,
            _mapped: vec![],
            provenance: BTreeMap::new(),
        }
    }
}
#[derive(Clone)]
pub struct MappedSource {
    pub blueprint: std::sync::Arc<RecordedBlueprint>,
    pub view_id: u32,
    pub instruction: Instruction,
}
impl MappedSource {
    /// Borrow immutable recorded settings; never clone an entire view per instruction.
    pub fn view(&self) -> Result<&View> {
        self.blueprint
            .views
            .get(&self.view_id)
            .context("Mapped view unavailable")
    }
}
impl StoreHub {
    #[allow(clippy::too_many_arguments)]
    pub fn mapped_latest_at(
        &self,
        store: &str,
        query: &LatestAtQuery,
        path: &EntityPath,
        blueprint: &RecordedBlueprint,
        view: &View,
        instruction: &Instruction,
        targets: &[ComponentIdentifier],
    ) -> Result<MappedLatest> {
        ensure!(targets.len() <= 1024, "Mapped target count exceeds bound");
        let recording = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Mapped recording unavailable")?
            .1;
        let queried = targets
            .iter()
            .map(ToString::to_string)
            .collect::<BTreeSet<_>>();
        let dependencies = instruction
            .recording_dependencies(&queried)
            .into_iter()
            .map(ComponentIdentifier::try_new)
            .collect::<std::result::Result<Vec<_>, _>>()?;
        let source = recording.db.latest_at(query, path, dependencies);
        ensure!(
            !source.is_partial(),
            "Mapped source page is incomplete: {:?}",
            source.missing_virtual
        );
        let mut results = re_query::LatestAtResults::empty(path.clone(), query.clone());
        let mut mapped = Vec::new();
        let mut provenance = BTreeMap::new();
        for &target in targets {
            let binding = instruction.mappings.get(target.as_str());
            match binding {
                Some(Binding::SourceComponent {
                    component,
                    selector,
                }) => {
                    let component = ComponentIdentifier::try_new(component)?;
                    let unit = source
                        .get(component)
                        .context("Explicit mapped source has no query value")?;
                    let index = unit
                        .index(query.timeline().as_ref())
                        .context("Mapped source provenance missing")?;
                    provenance.insert(
                        target.to_string(),
                        ComponentProvenance {
                            origin: "recording".into(),
                            source_store_id: store.into(),
                            source_entity_path: path.to_string(),
                            source_component: component.to_string(),
                            source_time: (index.0 != re_log_types::TimeInt::STATIC)
                                .then(|| index.0.as_i64()),
                            source_row_id: index.1.to_string(),
                            selector: (!selector.is_empty()).then(|| selector.clone()),
                        },
                    );
                    let selected = ComponentSelector::parse(selector)?.map_chunk(
                        store,
                        unit,
                        component,
                        target,
                        |dtype| {
                            if target.as_str() == "StateChange:state" {
                                state_cast(dtype)
                            } else {
                                re_sdk_types::reflection::reflection()
                                    .lookup_datatype(target)
                                    .cloned()
                            }
                        },
                    )?;
                    let value = selected
                        .chunk
                        .clone()
                        .into_unit()
                        .context("Mapped latest source is not one row")?;
                    results.components.insert(target, value);
                    mapped.push(selected);
                }
                Some(Binding::AnnotationContext) => {
                    anyhow::bail!("Annotation mapping requires resolved annotation target")
                }
                value => {
                    let explicit_override = matches!(value, Some(Binding::Override));
                    let default_only = matches!(value, Some(Binding::Default));
                    let override_batch = if default_only {
                        None
                    } else {
                        self.blueprint_mapping_batch(
                            blueprint,
                            view,
                            path,
                            Some(&instruction.id),
                            target.as_str(),
                        )?
                    };
                    if explicit_override {
                        ensure!(
                            override_batch.is_some(),
                            "Explicit override is unavailable or cleared"
                        );
                    }
                    if override_batch.is_none()
                        && !default_only
                        && !explicit_override
                        && let Some(unit) = source.get(target)
                    {
                        results.components.insert(target, unit.clone());
                        continue;
                    }
                    let batch = if override_batch.is_some() {
                        override_batch
                    } else if explicit_override {
                        None
                    } else {
                        self.blueprint_mapping_batch(blueprint, view, path, None, target.as_str())?
                    };
                    if let Some(batch) = batch {
                        if target.as_str() != "StateChange:state"
                            && let Some(expected) =
                                re_sdk_types::reflection::reflection().lookup_datatype(target)
                        {
                            ensure!(
                                batch.array.data_type() == expected,
                                "Blueprint mapping datatype differs from target {target}"
                            );
                        }
                        provenance.insert(
                            target.to_string(),
                            ComponentProvenance {
                                origin: if default_only {
                                    "view_default"
                                } else if explicit_override {
                                    "instruction_override"
                                } else {
                                    "blueprint_fallback"
                                }
                                .into(),
                                source_store_id: batch.store_id.clone(),
                                source_entity_path: batch.entity_path.clone(),
                                source_component: target.to_string(),
                                source_time: batch.source_time,
                                source_row_id: batch.source_row_id.clone(),
                                selector: None,
                            },
                        );
                        // Blueprint values are query-static with zero query row IDs; original
                        // blueprint source provenance remains available through BlueprintBatch.
                        let descriptor = re_types_core::ComponentDescriptor {
                            component: target,
                            archetype: None,
                            component_type: None,
                        };
                        let chunk = re_chunk::Chunk::builder(path.clone())
                            .with_row(
                                re_chunk::RowId::ZERO,
                                re_log_types::TimePoint::default(),
                                [(descriptor, batch.array)],
                            )
                            .build()?;
                        results.components.insert(
                            target,
                            chunk.into_unit().context("Blueprint batch row shape")?,
                        );
                    }
                }
            }
        }
        for unit in results.components.values() {
            if let Some(index) = unit.index(query.timeline().as_ref()) {
                results.min_index = results.min_index.min(index);
                results.max_index = results.max_index.max(index);
            }
        }
        Ok(MappedLatest {
            results,
            _mapped: mapped,
            provenance,
        })
    }
}
pub(crate) fn state_cast(
    dtype: &re_chunk::external::arrow::datatypes::DataType,
) -> Option<re_chunk::external::arrow::datatypes::DataType> {
    use re_chunk::external::arrow::datatypes::DataType;
    match dtype {
        DataType::Boolean | DataType::Utf8 | DataType::LargeUtf8 => None,
        DataType::UInt8
        | DataType::UInt16
        | DataType::UInt32
        | DataType::UInt64
        | DataType::Int8
        | DataType::Int16
        | DataType::Int32
        | DataType::Int64
        | DataType::Float16
        | DataType::Float32
        | DataType::Float64 => Some(DataType::Float64),
        _ => None,
    }
}
