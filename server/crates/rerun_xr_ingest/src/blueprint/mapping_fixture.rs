//! Explicitly synthetic SDK-authored sensor values and original visualization instructions.
use anyhow::Result;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc, encodings as be},
    encodings::{TensorBuffer, TensorData, Uuid},
};
fn tensor(values: Vec<f64>) -> TensorData {
    TensorData::new(vec![values.len() as u64], TensorBuffer::F64(values.into()))
}
pub fn messages() -> Result<Vec<re_log_msg::LogMsg>> {
    messages_inner(false, false)
}
/// The extra unsupported FixedSizeList selector deliberately exercises a real pinned-engine diagnostic.
pub fn messages_with_diagnostic() -> Result<Vec<re_log_msg::LogMsg>> {
    messages_inner(true, false)
}
pub fn messages_raw_only() -> Result<Vec<re_log_msg::LogMsg>> {
    messages_inner(false, true)
}
fn messages_inner(include_diagnostic: bool, raw_only: bool) -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("rerun-xr-synthetic-mapping-regression").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    for (frame, x, z, bars) in [
        (0, 1., 10., vec![2., 4., 6.]),
        (5, 3., 30., vec![3., 5., 7.]),
        (15, 5., 50., vec![4., 6., 8.]),
    ] {
        rec.set_time_sequence("frame", frame);
        if !raw_only {
            rec.log(
                "/sensors/points",
                &a::Points3D::new([[x, 0., z], [x + 1., 0., z * 2.]]),
            )?;
        }
        {
            use re_chunk::external::arrow::{
                array::{ArrayRef, Float32Array, StructArray},
                datatypes::{DataType, Field},
            };
            use std::sync::Arc;
            let fields = vec![
                (
                    Arc::new(Field::new("x", DataType::Float32, false)),
                    Arc::new(Float32Array::from(vec![x, x + 1.])) as ArrayRef,
                ),
                (
                    Arc::new(Field::new("z", DataType::Float32, false)),
                    Arc::new(Float32Array::from(vec![z, z * 2.])) as ArrayRef,
                ),
            ];
            rec.log(
                "/sensors/points",
                &re_sdk_types::AnyValues::default()
                    .with_component_from_data("sensor:axes", Arc::new(StructArray::from(fields))),
            )?;
        }
        rec.log("/sensors/tensor", &a::Tensor::new(tensor(bars)))?;
        rec.log("/sensors/tensor", &a::Scalars::new([0.5, 1., 2.]))?;
    }
    if !raw_only {
        rec.set_time_sequence("frame", 10);
        rec.log("/sensors/points", &a::Clear::flat())?;
    }
    let (bp, bmem) = re_sdk::RecordingStreamBuilder::new("rerun-xr-synthetic-mapping-regression")
        .blueprint()
        .memory()?;
    for (class, name, source) in [
        (
            "StateTimeline",
            "Four original state instructions",
            "/sensors/points",
        ),
        (
            "BarChart",
            "Two original bar instructions",
            "/sensors/tensor",
        ),
    ] {
        let uuid = Uuid::random();
        let root = format!("/view/{uuid}");
        bp.log_static(
            root.as_str(),
            &b::ViewBlueprint::new(class)
                .with_display_name(name)
                .with_space_origin("/"),
        )?;
        bp.log_static(
            format!("{root}/ViewContents"),
            &b::ViewContents::new([format!("+ {source}")]),
        )?;
        let prefix = format!("{root}/ViewContents/overrides{source}/visualizers");
        let count = if class == "StateTimeline" {
            if include_diagnostic { 5 } else { 4 }
        } else {
            2
        };
        let ids = (0..count)
            .map(|i| bc::VisualizerInstructionId::new_deterministic(&source.into(), i))
            .collect::<Vec<_>>();
        bp.log_static(prefix.as_str(), &b::ActiveVisualizers::new(ids.clone()))?;
        for (index, id) in ids.iter().enumerate() {
            let path = format!("{prefix}/{id}");
            let mappings = if class == "StateTimeline" {
                match index {
                    0 | 1 => vec![
                        be::VisualizerComponentMapping::new_source_component_with_selector(
                            "StateChange:state",
                            "sensor:axes",
                            if index == 0 { ".x" } else { ".z" },
                        ),
                    ],
                    2 => vec![be::VisualizerComponentMapping::new_default(
                        "StateChange:state",
                    )],
                    3 => vec![be::VisualizerComponentMapping::new_override(
                        "StateChange:state",
                    )],
                    _ => vec![
                        be::VisualizerComponentMapping::new_source_component_with_selector(
                            "StateChange:state",
                            "Points3D:positions",
                            ".[0]",
                        ),
                    ],
                }
            } else {
                let mut mappings = vec![if index == 0 {
                    be::VisualizerComponentMapping::new_source_component(
                        "BarChart:values",
                        "Tensor:data",
                    )
                } else {
                    be::VisualizerComponentMapping::new_default("BarChart:values")
                }];
                mappings.push(be::VisualizerComponentMapping::new_source_component(
                    "BarChart:widths",
                    "Scalars:scalars",
                ));
                mappings
            };
            bp.log_static(
                path.as_str(),
                &b::VisualizerInstruction::new(if class == "StateTimeline" {
                    "StateVisualizer"
                } else {
                    "BarChart"
                })
                .with_component_map(mappings),
            )?;
            if class == "StateTimeline" && index < 2 {
                let labels = if index == 0 {
                    vec!["1", "2", "3", "4", "5", "6"]
                } else {
                    vec!["10", "20", "30", "60", "50", "100"]
                };
                let color = if index == 0 {
                    [220, 80, 100, 255]
                } else {
                    [60, 180, 210, 255]
                };
                bp.log_static(
                    path.as_str(),
                    &a::StateConfiguration::new()
                        .with_values(labels)
                        .with_colors(vec![color; 6]),
                )?;
            }
            if class == "StateTimeline" && index == 3 {
                bp.log_static(
                    path.as_str(),
                    &re_types_core::SerializedComponentBatch::new(
                        std::sync::Arc::new(re_chunk::external::arrow::array::Float64Array::from(
                            vec![800.],
                        )),
                        a::StateChange::descriptor_state(),
                    ),
                )?;
            }
        }
        if class == "StateTimeline" {
            bp.log_static(
                format!("{root}/defaults"),
                &re_types_core::SerializedComponentBatch::new(
                    std::sync::Arc::new(re_chunk::external::arrow::array::Float64Array::from(
                        vec![900.],
                    )),
                    a::StateChange::descriptor_state(),
                ),
            )?;
        } else {
            bp.log_static(
                format!("{root}/defaults"),
                &a::BarChart::new(tensor(vec![9., 8., 7.])),
            )?;
        }
    }
    bp.flush_blocking()?;
    let messages = bmem.take();
    let blueprint_id = messages[0].store_id().clone();
    rec.send_blueprint(
        messages,
        re_log_msg::BlueprintActivationCommand {
            blueprint_id,
            make_active: true,
            make_default: true,
        },
    );
    rec.flush_blocking()?;
    Ok(memory.take())
}
