//! Bounded, instruction-scoped recorded visualizer mapping plan.
//! Resolution never chains through other mapped targets: sources refer to the recording.
pub use super::mapping_memory::MappingBusy;
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind")]
pub enum Binding {
    SourceComponent { component: String, selector: String },
    Override,
    Default,
    AnnotationContext,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Instruction {
    pub id: String,
    pub visualizer: String,
    pub mappings: BTreeMap<String, Binding>,
}
fn identifier(value: &Value, name: &str) -> Result<String> {
    let text = value.as_str().with_context(|| format!("Invalid {name}"))?;
    ensure!(
        !text.is_empty() && text.len() <= 4096,
        "Invalid {name} length"
    );
    Ok(text.to_owned())
}
fn list(value: &Value) -> Vec<&Value> {
    if value.is_null() {
        vec![]
    } else if let Some(v) = value.as_array() {
        v.iter().collect()
    } else {
        vec![value]
    }
}
impl Instruction {
    pub fn parse(id: &str, value: &Value) -> Result<Self> {
        ensure!(!id.is_empty() && id.len() <= 128, "Invalid instruction ID");
        let instruction = &value["VisualizerInstruction"];
        let visualizer_values = list(&instruction["visualizer_type"]);
        ensure!(
            visualizer_values.len() == 1,
            "Instruction needs one visualizer type"
        );
        let visualizer = identifier(visualizer_values[0], "visualizer type")?;
        let fields = list(&instruction["component_map"]);
        ensure!(fields.len() <= 1024, "Instruction mapping bound exceeded");
        let mut mappings = BTreeMap::new();
        for field in fields {
            let target = identifier(&field["target"], "mapping target")?;
            let source_kind = field["source_kind"]
                .as_u64()
                .or_else(|| match field["source_kind"].as_str() {
                    Some("SourceComponent") => Some(1),
                    Some("Override") => Some(2),
                    Some("Default") => Some(3),
                    Some("AnnotationContext") => Some(4),
                    _ => None,
                });
            let binding = match source_kind {
                Some(1) => {
                    let component = if field["source_component"].is_null() {
                        target.clone()
                    } else {
                        identifier(&field["source_component"], "mapping source")?
                    };
                    let selector = match &field["selector"] {
                        Value::Null => String::new(),
                        Value::String(s) => s.clone(),
                        _ => anyhow::bail!("Invalid selector type"),
                    };
                    ensure!(selector.len() <= 4096, "Selector text bound exceeded");
                    Binding::SourceComponent {
                        component,
                        selector,
                    }
                }
                Some(2) => Binding::Override,
                Some(3) => Binding::Default,
                Some(4) => Binding::AnnotationContext,
                _ => anyhow::bail!("Unknown component source kind"),
            };
            ensure!(
                mappings.insert(target, binding).is_none(),
                "Duplicate mapping target"
            );
        }
        Ok(Self {
            id: id.to_owned(),
            visualizer,
            mappings,
        })
    }
    /// Query sources simultaneously; a source that is also another mapping target stays required.
    pub fn recording_dependencies(&self, queried: &BTreeSet<String>) -> BTreeSet<String> {
        let mut sources = queried
            .iter()
            .filter(|target| !self.mappings.contains_key(*target))
            .cloned()
            .collect::<BTreeSet<_>>();
        for (target, binding) in &self.mappings {
            if queried.contains(target)
                && let Binding::SourceComponent { component, .. } = binding
            {
                sources.insert(component.clone());
            }
        }
        sources
    }
}
/// Compiled pinned selector. The caller owns a query-arena scratch loan for the operation;
/// explicit source rows keep their original time/RowId outside the Arrow value buffer.
pub struct ComponentSelector {
    selector: Option<re_lenses_core::Selector>,
}
impl ComponentSelector {
    /// Own the mapping scratch loan until conversion finishes. Paged queries charge
    /// the same shared source budget as their admitted chunks, in addition to the
    /// process-wide concurrency limit.
    pub fn map_chunk(
        &self,
        store: &str,
        chunk: &re_chunk::Chunk,
        source: re_types_core::ComponentIdentifier,
        target: re_types_core::ComponentIdentifier,
        cast: impl Fn(
            &re_chunk::external::arrow::datatypes::DataType,
        ) -> Option<re_chunk::external::arrow::datatypes::DataType>,
    ) -> Result<MappedChunk> {
        let input = chunk
            .components()
            .get_array(source)
            .context("Mapped source component missing")?;
        let canonical = self
            .selector
            .as_ref()
            .map_or_else(String::new, ToString::to_string);
        let cast_type = cast(&input.value_type());
        let trivial = self.selector.is_none()
            && cast_type
                .as_ref()
                .is_none_or(|dt| *dt == input.value_type());
        let bytes = if trivial {
            (chunk.num_components() as u64 + chunk.timelines().len() as u64 + 1)
                .checked_mul(512)
                .context("Mapping metadata size overflow")?
                .max(4096)
        } else {
            fn string_output(dt: &re_chunk::external::arrow::datatypes::DataType) -> bool {
                use re_chunk::external::arrow::datatypes::DataType;
                match dt {
                    DataType::Utf8 | DataType::LargeUtf8 | DataType::Utf8View => true,
                    DataType::List(field)
                    | DataType::LargeList(field)
                    | DataType::FixedSizeList(field, _) => string_output(field.data_type()),
                    DataType::Struct(fields) => fields.iter().any(|f| string_output(f.data_type())),
                    _ => false,
                }
            }
            let width = if cast_type.as_ref().is_some_and(string_output) {
                64
            } else {
                8
            };
            super::mapping_memory::scratch_for_cast(input, &canonical, width)?
        };
        let process = super::mapping_memory::Charge::acquire(bytes)?;
        #[cfg(feature = "paging")]
        let page = crate::paging::context::current(store)
            .map(|scope| scope.index.reserve_scratch(bytes))
            .transpose()?;
        #[cfg(not(feature = "paging"))]
        let _ = store;
        let chunk = self.shadow_chunk(chunk, source, target, cast)?;
        Ok(MappedChunk {
            chunk,
            _process: process,
            #[cfg(feature = "paging")]
            _page: page,
        })
    }
    pub fn parse(text: &str) -> Result<Self> {
        ensure!(text.len() <= 4096, "Selector text bound exceeded");
        Ok(Self {
            selector: if text.is_empty() {
                None
            } else {
                Some(re_lenses_core::Selector::parse(text).context("Invalid component selector")?)
            },
        })
    }
    /// This operates on a source component batch, never on reflected JSON. Nested-list
    /// iteration and null propagation are the pinned engine's semantics.
    pub fn apply(
        &self,
        input: re_chunk::external::arrow::array::ArrayRef,
    ) -> Result<Option<re_chunk::external::arrow::array::ArrayRef>> {
        if let Some(selector) = &self.selector {
            selector
                .execute(input)
                .context("Component selector execution failed")
        } else {
            Ok(Some(input))
        }
    }
    /// Mirror pinned re_view::query::transform_chunk without GPU/viewer dependencies.
    /// The shadowed component retains the source chunk row identities and timeline columns.
    /// Pass the post-selector element cast chosen by target reflection (or the state
    /// polymorphic rule); no cast means preserve the original element datatype.
    pub fn shadow_chunk(
        &self,
        chunk: &re_chunk::Chunk,
        source: re_types_core::ComponentIdentifier,
        target: re_types_core::ComponentIdentifier,
        cast: impl Fn(
            &re_chunk::external::arrow::datatypes::DataType,
        ) -> Option<re_chunk::external::arrow::datatypes::DataType>,
    ) -> Result<re_chunk::Chunk> {
        use re_chunk::external::arrow::{
            array::{Array, ListArray},
            datatypes::{DataType, Field},
        };
        use std::sync::Arc;
        if self.selector.is_none()
            && let Some(array) = chunk.components().get_array(source)
            && cast(&array.value_type()).is_none_or(|dt| dt == array.value_type())
        {
            if source == target {
                return Ok(chunk.clone());
            }
            return chunk.with_shadowed_component(source, target, Ok);
        }
        chunk.with_shadowed_component(source, target, |array| {
            let selected = self.apply_rows(&array)?.unwrap_or_else(|| {
                ListArray::new_null(
                    Field::new_list_field(array.value_type(), true).into(),
                    array.len(),
                )
            });
            let Some(datatype) = cast(&selected.value_type()) else {
                return Ok(selected);
            };
            let target_type = DataType::List(Arc::new(Field::new_list_field(datatype, true)));
            if selected.data_type() == &target_type {
                return Ok(selected);
            }
            let output = re_chunk::external::arrow::compute::cast(&selected, &target_type)?;
            output
                .as_any()
                .downcast_ref::<ListArray>()
                .cloned()
                .context("Mapped cast was not a row-list")
        })
    }
    /// Arrow row-list execution is used for range queries, retaining one outer row
    /// for every source row even when inner instance cardinality changes.
    pub fn apply_rows(
        &self,
        input: &re_chunk::external::arrow::array::ListArray,
    ) -> Result<Option<re_chunk::external::arrow::array::ListArray>> {
        if let Some(selector) = &self.selector {
            selector
                .execute_per_row(input)
                .context("Component selector row execution failed")
        } else {
            Ok(Some(input.clone()))
        }
    }
}

/// Keep this owner alive while reading converted arrays; temporary output is charged.
pub struct MappedChunk {
    pub chunk: re_chunk::Chunk,
    _process: super::mapping_memory::Charge,
    #[cfg(feature = "paging")]
    _page: Option<std::sync::Arc<crate::paging::budget::PageCharge>>,
}
/// Original blueprint value/provenance; not a fabricated row in the sensor recording.
pub struct BlueprintBatch {
    pub array: re_chunk::external::arrow::array::ArrayRef,
    pub store_id: String,
    pub entity_path: String,
    pub source_row_id: String,
    pub row_id: re_chunk::RowId,
    pub source_time: Option<i64>,
}
impl crate::StoreHub {
    /// Read real Arrow batches from the activated blueprint, avoiding lossy reflected JSON.
    pub fn blueprint_mapping_batch(
        &self,
        blueprint: &super::RecordedBlueprint,
        view: &super::View,
        source_path: &re_log_types::EntityPath,
        instruction: Option<&str>,
        target: &str,
    ) -> Result<Option<BlueprintBatch>> {
        use re_chunk_store::LatestAtQuery;
        use re_log_types::{EntityPath, TimeInt, TimelineName};
        let recording = self
            .recordings
            .get(&blueprint.store_id)
            .context("Blueprint source store unavailable")?;
        let target = re_types_core::ComponentIdentifier::try_new(target)
            .context("Invalid mapping target")?;
        let root = EntityPath::from(format!("/view/{}", view.source_uuid));
        let path = if let Some(instruction) = instruction {
            ensure!(
                !instruction.is_empty() && instruction.len() <= 128,
                "Invalid instruction ID"
            );
            root.join(&EntityPath::from("ViewContents/overrides"))
                .join(source_path)
                .join(&EntityPath::from("visualizers"))
                .join(&EntityPath::from(instruction))
        } else {
            root.join(&EntityPath::from("defaults"))
        };
        let timeline = TimelineName::from_static_str("blueprint");
        let results = recording
            .db
            .latest_at(&LatestAtQuery::latest(timeline), &path, [target]);
        let Some(array) = results.component_batch_raw(target) else {
            return Ok(None);
        };
        ensure!(
            array.get_buffer_memory_size() <= 8 * 1024 * 1024,
            "Blueprint mapping value exceeds bound"
        );
        // A cleared override is unavailable, rather than a valid empty replacement.
        if array.is_empty() {
            return Ok(None);
        }
        let index = results
            .get(target)
            .and_then(|chunk| chunk.index(Some(&timeline)))
            .context("Blueprint mapping row provenance unavailable")?;
        Ok(Some(BlueprintBatch {
            array,
            store_id: blueprint.store_id.to_string(),
            entity_path: path.to_string(),
            source_row_id: index.1.to_string(),
            row_id: index.1,
            source_time: (index.0 != TimeInt::STATIC).then(|| index.0.as_i64()),
        }))
    }
}

/// Parsed instruction strings/metadata are temporary source-query allocations, separate
/// from the selector's Arrow scratch. The immutable model itself remains shared.
#[cfg(feature = "paging")]
pub fn reserve_query_metadata(
    store: &str,
) -> Result<Option<std::sync::Arc<crate::paging::budget::PageCharge>>> {
    crate::paging::context::current(store)
        .map(|scope| {
            scope.ticket.check()?;
            scope.index.reserve_scratch(32 * 1024 * 1024)
        })
        .transpose()
}

/// A malformed instruction is local: valid active siblings remain renderable.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct InstructionSlot {
    pub id: String,
    pub instruction: Option<Instruction>,
    pub diagnostic: Option<String>,
}
impl super::View {
    pub fn mapping_instructions(
        &self,
        path: &re_log_types::EntityPath,
    ) -> Result<Vec<InstructionSlot>> {
        let Some(settings) = self.entity_settings(path) else {
            return Ok(vec![]);
        };
        let ids = list(&settings["ActiveVisualizers"]["instruction_ids"]);
        ensure!(ids.len() <= 64, "Active instruction count exceeds bound");
        let prefix = re_log_types::EntityPath::from("ViewContents/overrides")
            .join(path)
            .join(&re_log_types::EntityPath::from("visualizers"))
            .to_string();
        let mut seen = BTreeSet::new();
        let mut result = Vec::with_capacity(ids.len());
        for value in ids {
            let id = identifier(value, "active instruction ID")?;
            ensure!(
                id.len() <= 128 && seen.insert(id.clone()),
                "Invalid or duplicate active instruction ID"
            );
            let key = format!("{}/{}", prefix.trim_start_matches('/'), id);
            let value = &self.settings["$entities"][key];
            let slot = match Instruction::parse(&id, value) {
                Ok(instruction) => InstructionSlot {
                    id,
                    instruction: Some(instruction),
                    diagnostic: None,
                },
                Err(error) => InstructionSlot {
                    id,
                    instruction: None,
                    diagnostic: Some(error.to_string()),
                },
            };
            result.push(slot);
        }
        Ok(result)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn replacement_sources_do_not_chain_and_preserve_required_original() -> Result<()> {
        let plan = Instruction::parse(
            "actual-uuid",
            &json!({"VisualizerInstruction":{
            "visualizer_type":"StateVisualizer", "component_map":[
                {"target":"StateChange:state","source_kind":1,"source_component":"Scalars:scalars","selector":".[0]"},
                {"target":"Scalars:scalars","source_kind":"Default"}
            ]}}),
        )?;
        assert_eq!(
            plan.recording_dependencies(&BTreeSet::from([
                "StateChange:state".into(),
                "Scalars:scalars".into()
            ])),
            BTreeSet::from(["Scalars:scalars".into()])
        );
        assert!(matches!(plan.mappings["Scalars:scalars"], Binding::Default));
        Ok(())
    }
    #[test]
    fn malformed_duplicate_mapping_is_atomic() {
        let value = json!({"VisualizerInstruction":{"visualizer_type":["BarChart"],"component_map":[
            {"target":"BarChart:values","source_kind":3},{"target":"BarChart:values","source_kind":2}]}});
        assert!(Instruction::parse("uuid", &value).is_err());
    }
    #[test]
    fn pinned_selector_shadow_retains_exact_source_clock_and_rows() -> Result<()> {
        use re_chunk::external::arrow::{
            array::{Array, Float64Array},
            datatypes::DataType,
        };
        use re_sdk_types::archetypes as a;
        let timeline = re_log_types::Timeline::new_timestamp("recording");
        let time = 1_700_000_000_000_000_001i64;
        let row = re_chunk::RowId::new();
        let source: re_types_core::ComponentIdentifier = "sensor:axes".into();
        let target = a::StateChange::descriptor_state().component;
        use re_chunk::external::arrow::{
            array::{ArrayRef, Float32Array, StructArray},
            datatypes::Field,
        };
        use std::sync::Arc;
        let array = Arc::new(StructArray::from(vec![(
            Arc::new(Field::new("x", DataType::Float32, false)),
            Arc::new(Float32Array::from(vec![1.25, -2.])) as ArrayRef,
        )]));
        let descriptor = re_types_core::ComponentDescriptor {
            component: source,
            archetype: None,
            component_type: None,
        };
        let chunk = re_chunk::Chunk::builder("/original/source")
            .with_row(
                row,
                re_log_types::TimePoint::from_iter([(timeline, time)]),
                [(descriptor, array as ArrayRef)],
            )
            .build()?;
        let transformed =
            ComponentSelector::parse(".x")?
                .shadow_chunk(&chunk, source, target, |_| Some(DataType::Float64))?;
        let name = re_log_types::TimelineName::from_static_str("recording");
        assert_eq!(
            chunk
                .iter_component_indices(name, source)
                .collect::<Vec<_>>(),
            transformed
                .iter_component_indices(name, target)
                .collect::<Vec<_>>()
        );
        assert_eq!(transformed.entity_path(), chunk.entity_path());
        let values = transformed
            .components()
            .get_array(target)
            .context("missing mapped state")?
            .value(0);
        let values = values
            .as_any()
            .downcast_ref::<Float64Array>()
            .context("wrong mapped type")?;
        assert_eq!(values.values().as_ref(), &[1.25, -2.0]);
        assert!(
            chunk.components().get_array(target).is_none(),
            "source chunk mutated"
        );
        Ok(())
    }
    #[test]
    fn pinned_selector_list_pack_optional_and_fixed_list_limit_are_explicit() -> Result<()> {
        use re_chunk::external::arrow::{
            array::{Array, ArrayRef, FixedSizeListArray, Float32Array, ListArray, StructArray},
            datatypes::{DataType, Field, Float32Type},
        };
        use std::sync::Arc;
        let lists = Arc::new(ListArray::from_iter_primitive::<Float32Type, _, _>([
            Some(vec![Some(1.), Some(2.)]),
            None,
            Some(vec![Some(3.)]),
        ])) as ArrayRef;
        let selected = ComponentSelector::parse(".[0]")?
            .apply(lists)?
            .context("selected list")?;
        let values = selected
            .as_any()
            .downcast_ref::<Float32Array>()
            .context("float list values")?;
        assert_eq!(
            values.iter().collect::<Vec<_>>(),
            vec![Some(1.), None, Some(3.)]
        );
        let fields = Arc::new(StructArray::from(vec![
            (
                Arc::new(Field::new("x", DataType::Float32, false)),
                Arc::new(Float32Array::from(vec![1., 3.])) as ArrayRef,
            ),
            (
                Arc::new(Field::new("z", DataType::Float32, false)),
                Arc::new(Float32Array::from(vec![2., 4.])) as ArrayRef,
            ),
        ])) as ArrayRef;
        assert!(
            ComponentSelector::parse(".absent?")?
                .apply(fields.clone())?
                .is_none()
        );
        assert!(
            ComponentSelector::parse(".x[0]")?
                .apply(fields.clone())
                .is_err()
        );
        let packed = ComponentSelector::parse("pack(.x,.z)")?
            .apply(fields)?
            .context("packed")?;
        let fixed = packed
            .as_any()
            .downcast_ref::<FixedSizeListArray>()
            .context("fixed list")?;
        assert_eq!(fixed.value_length(), 2);
        assert_eq!(
            fixed
                .values()
                .as_any()
                .downcast_ref::<Float32Array>()
                .unwrap()
                .values()
                .as_ref(),
            &[1., 2., 3., 4.]
        );
        // Pinned engine does not implement FixedSizeList indexing; keep that diagnostic.
        assert!(ComponentSelector::parse(".[0]")?.apply(packed).is_err());
        Ok(())
    }
}
