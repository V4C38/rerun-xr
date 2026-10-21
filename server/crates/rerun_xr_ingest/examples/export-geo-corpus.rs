//! Converted ORIGINAL NOAA observations. Blueprint, styles and track-prefix containers are derived.
use anyhow::{Context, Result, ensure};
use re_log_msg::BlueprintActivationCommand;
use re_log_types::EntityPath;
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components as c, encodings as e,
};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn main() -> Result<()> {
    let input = std::env::args()
        .nth(1)
        .context("source-reference.json required")?;
    let output = std::env::args()
        .nth(2)
        .context("external output.rrd required")?;
    let out = std::path::PathBuf::from(&output);
    let datasets =
        std::path::PathBuf::from(std::env::var_os("RERUN_XR_DATASETS").context("Use scripts/dev")?);
    let builds =
        std::path::PathBuf::from(std::env::var_os("RERUN_XR_BUILDS").context("Use scripts/dev")?);
    ensure!(
        out.starts_with(datasets) || out.starts_with(builds),
        "Output must remain on external dataset/build storage"
    );
    let source: serde_json::Value = serde_json::from_slice(&std::fs::read(&input)?)?;
    let rows = source["positions"]
        .as_array()
        .context("Missing original observations")?;
    ensure!(
        rows.len() > 10 && rows.len() <= 1024,
        "Unexpected original observation count"
    );
    let exact = |row: &serde_json::Value| -> Result<[f64; 2]> {
        let mut result = [0.; 2];
        for (i, value) in result.iter_mut().enumerate() {
            let raw = row["latlon_f64_bits"][i]
                .as_str()
                .context("Independent source float bits missing")?;
            ensure!(raw.len() == 16, "Invalid original f64 bits");
            let mut bytes = [0; 8];
            for (byte, text) in bytes.iter_mut().zip(raw.as_bytes().chunks_exact(2)) {
                *byte = u8::from_str_radix(std::str::from_utf8(text)?, 16)?;
            }
            *value = f64::from_le_bytes(bytes);
        }
        Ok(result)
    };
    let all = rows.iter().map(exact).collect::<Result<Vec<_>>>()?;
    let (rec, memory) = RecordingStreamBuilder::new("noaa-original-hurdat2").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/original/observations",
        &a::GeoPoints::from_lat_lon(all.iter().copied())
            .with_radii([c::Radius::new_ui_points(3.)])
            .with_colors(rows.iter().map(|r| {
                let rgba = r["rgba"].as_array().unwrap();
                c::Color::from([
                    rgba[0].as_u64().unwrap() as u8,
                    rgba[1].as_u64().unwrap() as u8,
                    rgba[2].as_u64().unwrap() as u8,
                    255,
                ])
            })),
    )?;
    rec.log_static(
        "/provenance",
        &a::TextDocument::new(serde_json::to_string_pretty(&source)?),
    )?;
    for (index, row) in rows.iter().enumerate() {
        let time = row["t"]
            .as_str()
            .context("Exact native source time missing")?
            .parse::<i64>()?;
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(time),
        );
        rec.log(
            "/original/current_position",
            &a::GeoPoints::from_lat_lon([all[index]])
                .with_radii([c::Radius::new_ui_points(7.)])
                .with_colors([[255, 255, 255, 255]]),
        )?;
        if index > 0 {
            rec.log(
                "/derived/observed_track_prefix",
                &a::GeoLineStrings::from_lat_lon([c::GeoLineString::from_iter(
                    all[..=index].iter().copied(),
                )])
                .with_radii([c::Radius::new_ui_points(2.)])
                .with_colors([[236, 122, 89, 255]]),
            )?;
        }
    }
    let (bp, blueprint) = RecordingStreamBuilder::new("noaa-original-hurdat2")
        .blueprint()
        .memory()?;
    let mut views = Vec::new();
    for (n, name, provider, zoom) in [
        (
            1,
            "NOAA Katrina · original positions",
            bc::MapProvider::OpenStreetMap,
            3.5,
        ),
        (
            2,
            "Shared source · close map",
            bc::MapProvider::OpenStreetMap,
            4.5,
        ),
        (
            3,
            "Requested Mapbox background",
            bc::MapProvider::MapboxSatellite,
            3.5,
        ),
    ] {
        let view = EntityPath::from(format!("/view/{}", uuid(n)));
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Map")
                .with_display_name(name)
                .with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new(["+ /original/**", "+ /derived/observed_track_prefix"]),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("MapBackground")),
            &b::MapBackground::new(provider),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("MapZoom")),
            &b::MapZoom::new(zoom),
        )?;
        views.push(view);
    }
    let pair = EntityPath::from(format!("/container/{}", uuid(9)));
    bp.log_static(
        pair.clone(),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents(views[..2].iter().collect::<Vec<_>>()),
    )?;
    bp.log_static(
        EntityPath::from(format!("/container/{}", uuid(10))),
        &b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
            .with_contents([&pair, &views[2]])
            .with_active_tab(&pair),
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
        &output,
        re_log_encoding::rrd::Encoder::encode(memory.take().iter().map(Ok))?,
    )?;
    std::fs::write(
        out.with_extension("provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"original":source,"conversion":"Actual SDK GeoPoints retains original f64 coordinates; GeoLineStrings are explicit derived prefixes of those same observations; recorded Map blueprint and colors/radii are authored visualization configuration","synthetic_lifecycle_events":false}),
        )?,
    )?;
    Ok(())
}
