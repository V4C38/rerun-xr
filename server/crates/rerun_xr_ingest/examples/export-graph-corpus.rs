//! Observed Zachary network topology; separately labelled synthetic edge/clear regression cases.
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
    let output = std::env::args().nth(2).context("output.rrd required")?;
    let source: serde_json::Value = serde_json::from_slice(&std::fs::read(input)?)?;
    let nodes = source["nodes"].as_array().context("source nodes missing")?;
    let edges = source["edges"].as_array().context("source edges missing")?;
    ensure!(
        nodes.len() == 34 && edges.len() == 78,
        "Original empirical topology count differs"
    );
    let (rec, memory) = RecordingStreamBuilder::new("zachary-observed-graph").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/empirical/karate",
        &a::GraphNodes::new(nodes.iter().map(|n| n["id"].as_str().unwrap()))
            .with_labels(nodes.iter().map(|n| {
                format!(
                    "{} · {}",
                    n["id"].as_str().unwrap(),
                    n["club"].as_str().unwrap()
                )
            }))
            .with_colors(nodes.iter().map(|n| {
                c::Color::from([
                    n["rgba"][0].as_u64().unwrap() as u8,
                    n["rgba"][1].as_u64().unwrap() as u8,
                    n["rgba"][2].as_u64().unwrap() as u8,
                    255,
                ])
            })),
    )?;
    rec.log_static(
        "/empirical/karate",
        &a::GraphEdges::new(
            edges
                .iter()
                .map(|e| (e["source"].as_str().unwrap(), e["target"].as_str().unwrap())),
        ),
    )?;
    rec.log_static(
        "/provenance",
        &a::TextDocument::new(serde_json::to_string_pretty(&source)?),
    )?;
    for time in [0, 1_000_000_000, 3_000_000_000] {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_duration_nanos(time),
        );
        rec.log(
            "/synthetic/geometry_cases",
            &a::GraphNodes::new(["fixed A", "fixed B", "fixed C"])
                .with_positions([[0., 0.], [140., 0.], [70., 100.]])
                .with_colors([[245, 80, 110, 255]])
                .with_labels(["fixed A", "fixed B", "fixed C"]),
        )?;
        rec.log(
            "/synthetic/geometry_cases",
            &a::GraphEdges::new([
                ("fixed A", "fixed B"),
                ("fixed A", "fixed B"),
                ("fixed B", "fixed A"),
                ("fixed A", "fixed A"),
                ("fixed B", "fixed C"),
            ])
            .with_graph_type(c::GraphType::Directed),
        )?;
    }
    rec.set_time(
        "recording",
        re_log_types::TimeCell::from_duration_nanos(2_000_000_000),
    );
    rec.log("/synthetic/geometry_cases", &a::Clear::recursive())?;
    let (bp, blueprint) = RecordingStreamBuilder::new("zachary-observed-graph")
        .blueprint()
        .memory()?;
    let mut views = vec![];
    for (n, path, title) in [
        (
            1,
            "/empirical/karate",
            "Observed Zachary network · 34 people /78 ties",
        ),
        (
            2,
            "/synthetic/geometry_cases",
            "Synthetic directed/multiple/self edges",
        ),
        (
            3,
            "/empirical/karate",
            "Same original sources · label-free view",
        ),
    ] {
        let view = EntityPath::from(format!("/view/{}", uuid(n)));
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Graph")
                .with_display_name(title)
                .with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new([format!("+ {path}")]),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ForceLink")),
            &b::ForceLink::new().with_distance(70.).with_iterations(3),
        )?;
        if n == 3 {
            bp.log_static(
                view.join(&EntityPath::from("GraphBackground")),
                &b::GraphBackground::new().with_color(c::Color::from_rgb(18, 22, 30)),
            )?;
            bp.log_static(
                view.join(&EntityPath::from("VisualBounds2D")),
                &b::VisualBounds2D::new(e::Range2D {
                    x_range: e::Range1D([-400., 400.]),
                    y_range: e::Range1D([-400., 400.]),
                }),
            )?;
            bp.log_static(
                view.join(&EntityPath::from(
                    "ViewContents/overrides/empirical/karate/visualizers",
                )),
                &a::GraphNodes::update_fields()
                    .with_show_labels(false)
                    .with_radii([8.])
                    .with_colors([[20, 200, 80, 255]]),
            )?;
        }
        views.push(view);
    }
    bp.log_static(
        EntityPath::from(format!("/container/{}", uuid(10))),
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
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
