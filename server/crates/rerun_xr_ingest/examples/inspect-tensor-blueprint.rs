use anyhow::{Context, Result};
use re_log_types::EntityPath;
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components as c, encodings as e,
};
fn main() -> Result<()> {
    let (bp, memory) = RecordingStreamBuilder::new("tensor-settings-reflection")
        .blueprint()
        .memory()?;
    let view = EntityPath::from("/view/00000000-0000-4000-8000-000000000002");
    let container = EntityPath::from("/container/00000000-0000-4000-8000-000000000003");
    bp.log_static(
        view.clone(),
        &b::ViewBlueprint::new("Tensor")
            .with_display_name("Pinned slice")
            .with_space_origin("/mri/t1"),
    )?;
    bp.log_static(
        view.join(&EntityPath::from("ViewContents")),
        &b::ViewContents::new(["+ /mri/t1"]),
    )?;
    bp.log_static(
        view.join(&EntityPath::from("TensorSliceSelection")),
        &b::TensorSliceSelection::new()
            .with_width(c::TensorWidthDimension(e::TensorDimensionSelection {
                dimension: 2,
                invert: true,
            }))
            .with_height(c::TensorHeightDimension(e::TensorDimensionSelection {
                dimension: 1,
                invert: false,
            }))
            .with_indices([c::TensorDimensionIndexSelection::new(0, 3)])
            .with_slider([bc::TensorDimensionIndexSlider::new(0)]),
    )?;
    bp.log_static(
        view.join(&EntityPath::from("TensorScalarMapping")),
        &b::TensorScalarMapping::new()
            .with_mag_filter(c::MagnificationFilter::Linear)
            .with_colormap(c::Colormap::Turbo)
            .with_gamma(0.75),
    )?;
    bp.log_static(
        view.join(&EntityPath::from("ViewContents/overrides"))
            .join(&EntityPath::from("/mri/t1"))
            .join(&EntityPath::from("visualizers")),
        &a::Tensor::update_fields().with_value_range([0., 1000.]),
    )?;
    bp.log_static(
        container.clone(),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal).with_contents([&view]),
    )?;
    let mut root = [0u8; 16];
    root[6] = 0x40;
    root[8] = 0x80;
    root[15] = 3;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(e::Uuid { bytes: root })
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let mut hub = rerun_xr_ingest::StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let (_, recording) = hub
        .recordings()
        .find(|(id, _)| !id.is_recording())
        .context("Missing blueprint store")?;
    let model = rerun_xr_ingest::blueprint::BlueprintReader::default().read(&recording.db)?;
    println!(
        "{}",
        serde_json::to_string_pretty(
            model
                .views
                .values()
                .next()
                .context("Missing source view")?
                .settings
                .as_ref()
        )?
    );
    Ok(())
}
