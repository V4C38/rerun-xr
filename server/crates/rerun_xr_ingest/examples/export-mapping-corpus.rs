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
    if args[1] == "--synthetic" {
        let messages = rerun_xr_ingest::blueprint::mapping_fixture::messages_with_diagnostic()?;
        std::fs::write(
            &args[2],
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let mut source_rows = Vec::new();
        let timeline = re_log_types::TimelineName::from_static_str("frame");
        for message in &messages {
            if let LogMsg::ArrowMsg(store, arrow) = message {
                let chunk = re_chunk::Chunk::from_arrow_msg(arrow)?;
                for name in [
                    "sensor:axes",
                    "Tensor:data",
                    "Scalars:scalars",
                    "StateChange:state",
                    "BarChart:values",
                    "Clear:is_recursive",
                ] {
                    let component = re_types_core::ComponentIdentifier::try_new(name)?;
                    if chunk.components().get_array(component).is_none() {
                        continue;
                    }
                    for (time, row) in chunk.iter_component_indices(timeline, component) {
                        source_rows.push(json!({"store_id":store.to_string(),"entity_path":chunk.entity_path().to_string(),"component":name,"row_id":row.to_string(),"time":if time==re_log_types::TimeInt::STATIC{None}else{Some(time.as_i64())}}));
                    }
                }
            }
        }
        std::fs::write(
            &args[3],
            serde_json::to_vec_pretty(
                &json!({"source_rows":source_rows,"synthetic":true,"presentation":"SDK-authored exact regression values, not real sensors","recording":args[2]}),
            )?,
        )?;
        return Ok(());
    }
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
    let view = re_log_types::EntityPath::from(format!("/view/{}", uuid(1)));
    bp.log_static(
        view.clone(),
        &b::ViewBlueprint::new("StateTimeline")
            .with_display_name("Original Go2 scalar component mappings")
            .with_space_origin("/"),
    )?;
    bp.log_static(
        view.join(&"ViewContents".into()),
        &b::ViewContents::new(paths.iter().map(|p| format!("+ {p}"))),
    )?;
    let mut instructions = Vec::new();
    for path in &paths {
        let prefix = view
            .join(&re_log_types::EntityPath::from("ViewContents/overrides"))
            .join(&path.as_str().into())
            .join(&"visualizers".into());
        let ids = (0..2)
            .map(|i| bc::VisualizerInstructionId::new_deterministic(&path.as_str().into(), i))
            .collect::<Vec<_>>();
        bp.log_static(prefix.clone(), &b::ActiveVisualizers::new(ids.clone()))?;
        for (i, id) in ids.iter().enumerate() {
            let instruction = prefix.join(&id.to_string().into());
            bp.log_static(instruction.clone(),&b::VisualizerInstruction::new("StateVisualizer").with_component_map([re_sdk_types::blueprint::encodings::VisualizerComponentMapping::new_source_component_with_selector("StateChange:state","Scalars:scalars",if i==0{""}else{"."})]))?;
            bp.log_static(
                instruction,
                &a::StateConfiguration::new().with_colors([if i == 0 {
                    [75, 160, 245, 255]
                } else {
                    [245, 165, 70, 255]
                }]),
            )?;
            instructions.push(json!({"path":path,"instruction_id":id.to_string(),"selector":if i==0{""}else{"."}}));
        }
    }
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false),
    )?;
    bp.log_static(
        format!("/container/{}", uuid(10)),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal).with_contents([&view]),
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
    fn sha(path: &str) -> Result<String> {
        use std::io::Read;
        let mut reader = std::fs::File::open(path)?;
        let mut hash = Sha256::new();
        let mut buffer = [0u8; 65536];
        loop {
            let n = reader.read(&mut buffer)?;
            if n == 0 {
                break;
            }
            hash.update(&buffer[..n]);
        }
        Ok(format!("{:x}", hash.finalize()))
    }
    let source_sha = sha(&args[1])?;
    let export_sha = sha(&args[2])?;
    std::fs::write(
        &args[3],
        serde_json::to_vec_pretty(
            &json!({"schema":1,"source":args[1],"source_sha256":source_sha,"recording":args[2],"recording_sha256":export_sha,"license":"User supplied; redistribution license not supplied","presentation":"SDK-authored two-instruction component-mapped StateTimeline blueprint; selected original scalar chunks and row identities unchanged; no generated sensor values","source_store_id":source_id.to_string(),"paths":paths,"chunk_count":chunks,"instructions":instructions,"timeline":timeline,"samples":samples}),
        )?,
    )?;
    Ok(())
}
