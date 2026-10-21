//! Original recorded H264 bytes/PTS with explicitly synthetic layout and overlay regression data.
use anyhow::{Context, Result, ensure};
use re_log_msg::BlueprintActivationCommand;
use re_log_types::{EntityPath, TimeCell};
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components as c, encodings as e,
};
use std::{fs::File, io::Read, path::PathBuf};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn main() -> Result<()> {
    let inventory = PathBuf::from(std::env::args().nth(1).context("inventory.json required")?);
    let output = PathBuf::from(
        std::env::args()
            .nth(2)
            .context("destination.rrd required")?,
    );
    let source: serde_json::Value = serde_json::from_slice(&std::fs::read(inventory)?)?;
    ensure!(
        source["license"] == "CC-BY-4.0",
        "Explicit original recording license required"
    );
    let streams = source["streams"].as_array().context("Missing streams")?;
    ensure!(streams.len() == 4, "Acceptance uses four original sources");
    let application = "egoviz-recorded-canvas-acceptance";
    let (rec, memory) = RecordingStreamBuilder::new(application).memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static("/provenance",&a::TextDocument::new(format!("Original EgoViz-120 H264 bytes and source PTS (first160 samples/stream); four original source topics. CC-BY-4.0; Humaid Tech Inc. Synthetic SDK-authored 2D views and green point overlays supplement the original recording. Source SHA256: {}",source["source_sha256"])))?;
    for (stream, s) in streams.iter().enumerate() {
        let root = format!("/video_canvas/{stream}");
        let video = format!("{root}/video");
        rec.log_static(video.clone(), &a::VideoStream::new(c::VideoCodec::H264))?;
        rec.log_static(
            format!("{root}/shift"),
            &a::Transform3D::from_translation([64., 48., 0.]),
        )?;
        let mut file = File::open(
            s["elementary_stream_path"]
                .as_str()
                .context("No original payload path")?,
        )?;
        let frames = s["frames"].as_array().context("Missing source frames")?;
        ensure!(frames.len() >= 160, "Original source too short");
        for (index, frame) in frames.iter().take(160).enumerate() {
            let size = usize::try_from(
                frame["bytes"]
                    .as_u64()
                    .context("Invalid original sample size")?,
            )?;
            ensure!(
                size > 0 && size <= 2 * 1024 * 1024,
                "Sample exceeds bounded admission"
            );
            let mut bytes = vec![0; size];
            file.read_exact(&mut bytes)?;
            let pts = frame["pts"]
                .as_i64()
                .context("Original PTS must be exact i64")?;
            rec.set_time(
                "message_log_time",
                TimeCell::from_timestamp_nanos_since_epoch(pts),
            );
            rec.log(
                video.clone(),
                &a::VideoStream::update_fields()
                    .with_sample(bytes)
                    .with_is_keyframe(
                        frame["keyframe_nal5"]
                            .as_bool()
                            .context("Missing original keyframe flag")?,
                    ),
            )?;
            let x = 300. + (index % 4) as f32 * 280.;
            let y = 330. + ((index / 4) % 2) as f32 * 240.;
            rec.log(
                format!("{root}/shift/overlay"),
                &a::Points2D::new([[x - 64., y - 48.]])
                    .with_colors([c::Color::from_rgb(0, 255, 0)])
                    .with_radii([40.])
                    .with_draw_order(100.),
            )?;
        }
    }
    let (bp, blueprint) = RecordingStreamBuilder::new(application)
        .blueprint()
        .memory()?;
    let views = (1..=4)
        .map(|n| EntityPath::from(format!("/view/{}", uuid(n))))
        .collect::<Vec<_>>();
    for (stream, view) in views.iter().enumerate() {
        let root = format!("/video_canvas/{stream}");
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("2D")
                .with_display_name(format!("Original video canvas {stream}"))
                .with_space_origin(root.clone()),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new([format!("+ {root}/**")]),
        )?;
    }
    let container = EntityPath::from(format!("/container/{}", uuid(10)));
    bp.log_static(
        container,
        &b::ContainerBlueprint::new(bc::ContainerKind::Grid)
            .with_grid_columns(2)
            .with_contents(views.iter().collect::<Vec<_>>()),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(10))
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let messages = blueprint.take();
    let id = messages[0].store_id().clone();
    rec.send_blueprint(
        messages,
        BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    );
    rec.flush_blocking()?;
    std::fs::write(
        output,
        re_log_encoding::rrd::Encoder::encode(memory.take().iter().map(Ok))?,
    )?;
    Ok(())
}
