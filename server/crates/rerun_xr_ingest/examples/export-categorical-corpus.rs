//! Faithful derived views of accepted empirical observations; synthetic dynamics stay separate.
use anyhow::{Context, Result, ensure};
use re_log_msg::BlueprintActivationCommand;
use re_log_types::EntityPath;
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    encodings as e,
};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn tensor(buffer: e::TensorBuffer) -> e::TensorData {
    let n = match &buffer {
        e::TensorBuffer::U8(v) => v.len(),
        e::TensorBuffer::U16(v) => v.len(),
        e::TensorBuffer::U32(v) => v.len(),
        e::TensorBuffer::U64(v) => v.len(),
        e::TensorBuffer::I8(v) => v.len(),
        e::TensorBuffer::I16(v) => v.len(),
        e::TensorBuffer::I32(v) => v.len(),
        e::TensorBuffer::I64(v) => v.len(),
        e::TensorBuffer::F16(v) => v.len(),
        e::TensorBuffer::F32(v) => v.len(),
        e::TensorBuffer::F64(v) => v.len(),
    };
    e::TensorData::new(vec![n as u64], buffer)
}
fn main() -> Result<()> {
    let source = std::env::args()
        .nth(1)
        .context("source-reference.json required")?;
    let output = std::env::args().nth(2).context("output.rrd required")?;
    let reference: serde_json::Value = serde_json::from_slice(&std::fs::read(&source)?)?;
    let nodes = reference["nodes"]
        .as_array()
        .context("Missing original nodes")?;
    let edges = reference["edges"]
        .as_array()
        .context("Missing original edges")?;
    ensure!(
        nodes.len() == 34 && edges.len() == 78,
        "Observed source counts differ"
    );
    let mut degrees = vec![0u32; nodes.len()];
    for edge in edges {
        let from = edge["source"]
            .as_str()
            .context("Missing source node")?
            .parse::<usize>()?;
        let to = edge["target"]
            .as_str()
            .context("Missing target node")?
            .parse::<usize>()?;
        ensure!(from < 34 && to < 34 && from != to, "Invalid observed edge");
        degrees[from] += 1;
        degrees[to] += 1;
    }
    ensure!(
        degrees.iter().sum::<u32>() == 156,
        "Original degree sum differs"
    );
    let (rec, memory) = RecordingStreamBuilder::new("zachary-derived-categories").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/observed/club",
        &a::StateChange::new().with_state(nodes.iter().map(|n| n["club"].as_str().unwrap())),
    )?;
    rec.log_static(
        "/observed/club",
        &a::StateConfiguration::new()
            .with_values(["Mr. Hi", "Officer"])
            .with_labels(["Mr. Hi club", "Officer club"])
            .with_colors([[75, 160, 245, 255], [245, 152, 66, 255]]),
    )?;
    rec.log_static(
        "/observed/degrees",
        &a::BarChart::new(tensor(e::TensorBuffer::U32(degrees.clone().into())))
            .with_color([75, 160, 245, 255]),
    )?;
    let provenance = serde_json::json!({"authentic_observations":true,"temporal_observations":false,"source":reference,"conversion":{"states":"Original observed club membership, indexed by original person ID; static, no invented transition time","bars":"Degree computed from the original 78 undirected ties; abscissa is original person ID","synthetic":"Separate /synthetic paths: authored transitions, clears, native numeric cases and density stress; never empirical lifecycle"},"degrees":degrees});
    rec.log_static(
        "/provenance",
        &a::TextDocument::new(serde_json::to_string_pretty(&provenance)?),
    )?;
    rec.log_static(
        "/synthetic/lifecycle",
        &a::StateConfiguration::new()
            .with_values(["idle", "run", "hidden"])
            .with_labels(["Idle", "Running", "Hidden"])
            .with_colors([[40, 190, 80, 255], [250, 130, 30, 128], [255, 0, 255, 255]])
            .with_visible([true, true, false]),
    )?;
    for (t, labels) in [
        (0, [Some("idle"), Some("ready"), Some("idle")]),
        (5, [Some("run"), None, Some("idle")]),
        (7, [Some("run"), Some("fault"), Some("hidden")]),
        (12, [None, Some(""), Some("run")]),
        (20, [Some("idle"), Some("done"), Some("idle")]),
    ] {
        rec.set_time_sequence("frame", t);
        rec.log(
            "/synthetic/lifecycle",
            &a::StateChange::new().with_state_opt(labels),
        )?;
    }
    rec.set_time_sequence("frame", 25);
    rec.log(
        "/synthetic/lifecycle",
        &a::StateChange::single("2026-10-21T12:34:56Z"),
    )?;
    rec.set_time_sequence("frame", 10);
    rec.log("/synthetic/lifecycle", &a::Clear::recursive())?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "/synthetic/basic",
        &a::BarChart::new(tensor(e::TensorBuffer::F64(
            vec![3.0, -2.0, 7.0, 1.0, f64::NAN].into(),
        )))
        .with_abscissa(tensor(e::TensorBuffer::F64(
            vec![0.0, 3.0, 1.0, -3.0, 8.0].into(),
        )))
        .with_widths([2.0, -1.0])
        .with_color([210, 70, 140, 180]),
    )?;
    rec.set_time_sequence("frame", 10);
    rec.log("/synthetic/basic", &a::Clear::recursive())?;
    rec.set_time_sequence("frame", 20);
    rec.log(
        "/synthetic/basic",
        &a::BarChart::new(tensor(e::TensorBuffer::F64(vec![8.0, 2.0, -4.0].into()))),
    )?;
    let native = vec![
        ("U8", e::TensorBuffer::U8(vec![1u8, 2, 3].into())),
        ("U16", e::TensorBuffer::U16(vec![1u16, 2, 3].into())),
        ("U32", e::TensorBuffer::U32(vec![1u32, 2, 3].into())),
        ("U64", e::TensorBuffer::U64(vec![1u64, 2, u64::MAX].into())),
        ("I8", e::TensorBuffer::I8(vec![-1i8, 2, 3].into())),
        ("I16", e::TensorBuffer::I16(vec![-1i16, 2, 3].into())),
        ("I32", e::TensorBuffer::I32(vec![-1i32, 2, 3].into())),
        ("I64", e::TensorBuffer::I64(vec![-1i64, 2, i64::MIN].into())),
        (
            "F16",
            e::TensorBuffer::F16(
                vec![
                    half::f16::from_f32(-1.5),
                    half::f16::from_f32(2.0),
                    half::f16::NAN,
                ]
                .into(),
            ),
        ),
        ("F32", e::TensorBuffer::F32(vec![-1.5f32, 2.0, 3.25].into())),
        ("F64", e::TensorBuffer::F64(vec![-1.5f64, 2.0, 3.25].into())),
    ];
    let mut cases = Vec::new();
    for (i, (dtype, data)) in native.into_iter().enumerate() {
        let t = 30 + i as i64 * 3;
        rec.set_time_sequence("frame", t);
        rec.log("/synthetic/numeric", &a::BarChart::new(tensor(data)))?;
        cases.push(serde_json::json!({"cursor":t,"dtype":dtype}));
    }
    rec.set_time_sequence("frame", 90);
    rec.log(
        "/synthetic/numeric",
        &a::BarChart::new(tensor(e::TensorBuffer::I32(
            (0..2050)
                .map(|i| if i % 2 == 0 { -i } else { i })
                .collect::<Vec<_>>()
                .into(),
        ))),
    )?;
    rec.set_time_sequence("frame", 95);
    rec.log(
        "/synthetic/numeric",
        &a::BarChart::new(tensor(e::TensorBuffer::U32(
            (0..1_000_000).collect::<Vec<u32>>().into(),
        )))
        .with_widths([1_000_000.0]),
    )?;
    let (bp, blueprint) = RecordingStreamBuilder::new("zachary-derived-categories")
        .blueprint()
        .memory()?;
    let mut views = Vec::new();
    for (n, class, path, title) in [
        (
            1,
            "StateTimeline",
            "/observed/club",
            "Observed club categories · static",
        ),
        (
            2,
            "BarChart",
            "/observed/degrees",
            "Observed network · derived degrees",
        ),
        (
            3,
            "StateTimeline",
            "/synthetic/lifecycle",
            "Synthetic state lifecycle",
        ),
        (4, "BarChart", "/synthetic/basic", "Synthetic bin geometry"),
        (
            5,
            "BarChart",
            "/synthetic/numeric",
            "Synthetic native types / density",
        ),
    ] {
        let view = EntityPath::from(format!("/view/{}", uuid(n)));
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new(class)
                .with_display_name(title)
                .with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&EntityPath::from("ViewContents")),
            &b::ViewContents::new([format!("+ {path}")]),
        )?;
        views.push(view);
    }
    bp.log_static(
        EntityPath::from(format!("/container/{}", uuid(20))),
        &b::ContainerBlueprint::new(bc::ContainerKind::Grid)
            .with_contents(views.iter().collect::<Vec<_>>()),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(20))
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
        format!("{output}.provenance.json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"provenance":provenance,"numeric_cases":cases,"synthetic_cursors":[0,5,7,10,12,20,25,90,95]}),
        )?,
    )?;
    Ok(())
}
