//! Explicit synthetic SDK line/arrow source with independent original-row inventory.
use anyhow::{Result, ensure};
fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(args.len() == 3, "output.rrd reference.json required");
    let messages = rerun_xr_ingest::line_radii::fixture_with_views()?;
    let mut rows = Vec::new();
    for msg in &messages {
        if let re_log_msg::LogMsg::ArrowMsg(store, arrow) = msg {
            let chunk = re_chunk::Chunk::from_arrow_msg(arrow)?;
            for component in [
                re_sdk_types::archetypes::LineStrips3D::descriptor_strips().component,
                re_sdk_types::archetypes::LineStrips3D::descriptor_radii().component,
                re_sdk_types::archetypes::Arrows3D::descriptor_vectors().component,
                re_sdk_types::archetypes::Arrows3D::descriptor_radii().component,
            ] {
                if chunk.components().get_array(component).is_none() {
                    continue;
                }
                let radii = if component
                    == re_sdk_types::archetypes::LineStrips3D::descriptor_radii().component
                    || component == re_sdk_types::archetypes::Arrows3D::descriptor_radii().component
                {
                    Some(
                        chunk
                            .iter_component::<re_sdk_types::components::Radius>(component)
                            .map(|values| {
                                values.iter().map(|v| v.0.0.to_bits()).collect::<Vec<_>>()
                            })
                            .collect::<Vec<_>>(),
                    )
                } else {
                    None
                };
                for (index, (time, row)) in chunk
                    .iter_component_indices(
                        re_log_types::TimelineName::from_static_str("frame"),
                        component,
                    )
                    .enumerate()
                {
                    rows.push(serde_json::json!({"store_id":store.to_string(),"entity_path":chunk.entity_path().to_string(),"component":component.to_string(),"row_id":row.to_string(),"time":if time==re_log_types::TimeInt::STATIC{None}else{Some(time.as_i64())},"radii_bits":radii.as_ref().and_then(|v|v.get(index))}));
                }
            }
        }
    }
    std::fs::write(
        &args[1],
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    std::fs::write(
        &args[2],
        serde_json::to_vec_pretty(
            &serde_json::json!({"synthetic":true,"source":"Original SDK-authored regression rows, not authentic robot sensors","source_rows":rows,"recording":args[1]}),
        )?,
    )?;
    Ok(())
}
