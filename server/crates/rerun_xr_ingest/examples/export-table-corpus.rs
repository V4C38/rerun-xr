//! Ordinary original Go2 scalar chunks, unchanged RowIds/ChunkIds and payloads.
//! Only the presentation blueprint is authored for this acceptance demo.
use anyhow::{Context, Result, ensure};
use re_log_msg::{BlueprintActivationCommand, LogMsg};
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components as c, encodings as e,
};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(
        args.len() == 4,
        "input.rrd output.rrd reference.json required"
    );
    let decoder = re_log_encoding::rrd::Decoder::<LogMsg>::decode_eager(std::io::BufReader::new(
        std::fs::File::open(&args[1])?,
    ))?;
    let scalar = a::Scalars::descriptor_scalars().component;
    let mut output = Vec::new();
    let mut samples = BTreeMap::<String, Vec<Value>>::new();
    let mut paths = BTreeSet::new();
    let mut chunks = 0;
    for message in decoder {
        let message = message?;
        match &message {
            LogMsg::SetStoreInfo(info) if info.info.store_id.is_recording() => output.push(message),
            LogMsg::ArrowMsg(store, arrow) if store.is_recording() => {
                let chunk = re_chunk::Chunk::from_arrow_msg(arrow)?;
                if chunk.components().get_array(scalar).is_none() {
                    continue;
                }
                ensure!(
                    chunk.entity_path().to_string().starts_with("/plots/"),
                    "Unexpected scalar source outside observed Go2 plots inventory"
                );
                paths.insert(chunk.entity_path().to_string());
                chunks += 1;
                for name in chunk.timelines().keys() {
                    let key = name.to_string();
                    for ((time, row), values) in chunk
                        .iter_component_indices(*name, scalar)
                        .zip(chunk.iter_component::<c::Scalar>(scalar))
                    {
                        samples.entry(key.clone()).or_default().push(json!({"path":chunk.entity_path().to_string(),"time":time.as_i64(),"row_id":row.to_string(),"values":values.iter().map(|v|json!({"value":v.0.0,"bits":format!("{:016x}",v.0.0.to_bits())})).collect::<Vec<_>>()}));
                    }
                }
                output.push(message);
            }
            _ => {}
        }
    }
    ensure!(
        paths.len() == 4 && chunks > 0,
        "Expected four original Go2 scalar channels"
    );
    let source_id = output
        .first()
        .context("No original recording metadata")?
        .store_id()
        .clone();
    let timeline = if samples.contains_key("recording") {
        "recording".to_owned()
    } else if samples.contains_key("log_time") {
        "log_time".to_owned()
    } else {
        samples
            .keys()
            .next()
            .context("No original scalar timeline")?
            .clone()
    };
    let (bp, memory) = re_sdk::RecordingStreamBuilder::new(source_id.application_id().clone())
        .blueprint()
        .memory()?;
    let mut views = Vec::new();
    for (n, title, latest) in [
        (1, "Original Go2 source events", false),
        (2, "Original Go2 latest-at values", true),
    ] {
        let view = re_log_types::EntityPath::from(format!("/view/{}", uuid(n)));
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Dataframe")
                .with_display_name(title)
                .with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&"ViewContents".into()),
            &b::ViewContents::new(paths.iter().map(|p| format!("+ {p}"))),
        )?;
        bp.log_static(
            view.join(&"DataframeQuery".into()),
            &b::DataframeQuery::new()
                .with_timeline(timeline.clone())
                .with_apply_latest_at(latest)
                .with_auto_scroll(false),
        )?;
        views.push(view);
    }
    bp.log_static(
        format!("/container/{}", uuid(10)),
        &b::ContainerBlueprint::new(bc::ContainerKind::Vertical)
            .with_contents(views.iter().collect::<Vec<_>>()),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let blueprint = memory.take();
    let id = blueprint[0].store_id().clone();
    output.extend(blueprint);
    output.push(LogMsg::BlueprintActivationCommand(
        BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    ));
    std::fs::write(
        &args[2],
        re_log_encoding::rrd::Encoder::encode(output.iter().map(Ok))?,
    )?;
    for rows in samples.values_mut() {
        rows.sort_by(|a, b| {
            a["time"]
                .as_i64()
                .cmp(&b["time"].as_i64())
                .then_with(|| a["path"].as_str().cmp(&b["path"].as_str()))
        });
    }
    use sha2::{Digest, Sha256};
    let source_sha = format!("{:x}", Sha256::digest(std::fs::read(&args[1])?));
    let export_sha = format!("{:x}", Sha256::digest(std::fs::read(&args[2])?));
    std::fs::write(
        &args[3],
        serde_json::to_vec_pretty(
            &json!({"schema":1,"source":args[1],"source_sha256":source_sha,"recording":args[2],"recording_sha256":export_sha,"license":"User supplied; redistribution license not supplied","presentation":"SDK-authored Dataframe blueprint; selected original scalar chunks and row identities unchanged; no generated sensor values","source_store_id":source_id.to_string(),"paths":paths,"chunk_count":chunks,"timeline":timeline,"samples":samples}),
        )?,
    )?;
    Ok(())
}
