//! Authored SDK placement/blueprint for a real performance. Audio bytes remain unchanged.
use anyhow::{Context as _, Result, ensure};
use re_log_msg::{BlueprintActivationCommand, LogMsg};
use re_log_types::{EntityPath, TimeCell};
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
};
fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(
        args.len() == 3,
        "Usage: export-audio-corpus input.aac output.rrd"
    );
    let bytes = std::fs::read(&args[1])?;
    ensure!(
        !bytes.is_empty() && bytes.len() <= 64 * 1024 * 1024,
        "Invalid encoded source size"
    );
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("authentic-audio-musopen-sdk-authored-layout")
            .memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time(
        "recording",
        TimeCell::from_timestamp_nanos_since_epoch(1_700_000_000_000_000_001),
    );
    rec.log(
        "music/toreador",
        &a::AssetAudio::new(bytes).with_media_type("audio/aac"),
    )?;
    rec.log_static("provenance",&a::TextDocument::new("Authentic Musopen performance of Bizet Carmen Toreador Song, CC0. Exact pinned Rerun audio asset (SHA256 ed371d45933c5aaf95e705fb95ce37410727b96b2b3aaf6ad3cdb9f2bae54d43). Encoded audio unchanged. Recording time and Audio blueprint authored by this exporter; neither is claimed as original performance wall-clock metadata."))?;
    rec.flush_blocking()?;
    let mut output = memory.take();
    let (bp, memory) =
        re_sdk::RecordingStreamBuilder::new("authentic-audio-musopen-sdk-authored-layout")
            .blueprint()
            .memory()?;
    let view = EntityPath::from("/view/00000000-0000-4000-8000-000000000001");
    bp.log_static(
        view.clone(),
        &b::ViewBlueprint::new("Audio")
            .with_display_name("Musopen · original performance")
            .with_space_origin("/music"),
    )?;
    bp.log_static(
        view.join(&"ViewContents".into()),
        &b::ViewContents::new(["+ /music/**"]),
    )?;
    bp.log_static(
        view.join(&"AudioPlayback".into()),
        &b::AudioPlayback::new().with_volume(0.7),
    )?;
    bp.log_static(
        "/container/00000000-0000-4000-8000-000000000010",
        &b::ContainerBlueprint::new(bc::ContainerKind::Vertical).with_contents([&view]),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(re_sdk_types::encodings::Uuid {
                bytes: [0, 0, 0, 0, 0, 0, 0x40, 0, 0x80, 0, 0, 0, 0, 0, 0, 0x10],
            })
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let blueprint = memory.take();
    let id = blueprint
        .first()
        .context("Missing blueprint")?
        .store_id()
        .clone();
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
    Ok(())
}
