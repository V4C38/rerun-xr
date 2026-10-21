use super::*;
use layout::{Forces, LayoutState};
use re_sdk_types::{archetypes as a, components as c};
#[test]
fn sdk_graph_entity_scope_implicit_nodes_styles_clear_and_reverse() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("graph_source").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "a",
        &a::GraphNodes::new(["x", "y"])
            .with_positions([[1., 2.], [5., 6.]])
            .with_colors([[10, 20, 30, 40]])
            .with_labels(["named"]),
    )?;
    rec.log(
        "a",
        &a::GraphEdges::new([("x", "implicit"), ("x", "x"), ("x", "y"), ("x", "y")])
            .with_graph_type(c::GraphType::Directed),
    )?;
    rec.log(
        "b",
        &a::GraphNodes::new(["x"])
            .with_show_labels(false)
            .with_radii([c::Radius::new_ui_points(7.)]),
    )?;
    rec.set_time_sequence("frame", 2);
    rec.log("a", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    let paths = vec![(7, "a".into()), (8, "b".into())];
    let first = hub.graph_at(&store, "frame", 0, 5, &paths)?;
    assert_eq!((first.nodes.len(), first.edges.len()), (4, 4));
    assert_eq!(first.nodes[0].fixed, Some([1., 2.]));
    assert_eq!(first.nodes[1].rgba, [10, 20, 30, 40]);
    assert_eq!(first.nodes[1].label.as_deref(), Some("named"));
    assert!(first.nodes[2].implicit);
    assert_eq!(first.nodes[3].id, "x");
    assert_eq!(first.nodes[3].radius, 7.);
    assert!(first.nodes[3].label.is_none());
    assert!(first.edges.iter().all(|e| e.directed));
    let cleared = hub.graph_at(&store, "frame", 2, 5, &paths)?;
    assert_eq!(cleared.nodes.len(), 1);
    assert!(cleared.edges.is_empty());
    assert_eq!(
        serde_json::to_value(&first)?,
        serde_json::to_value(hub.graph_at(&store, "frame", 0, 5, &paths)?)?
    );
    assert!(hub.graph_at(&store, "frame", 0, 5, &[])?.nodes.is_empty());
    Ok(())
}
#[test]
fn pinned_layout_progress_is_transactional_deterministic_and_fixed_nodes_stay_fixed() -> Result<()>
{
    let mut graph = Graph::default();
    for i in 0..8 {
        graph.nodes.push(Node {
            entity_idx: 1,
            instance: i,
            id: i.to_string(),
            label: None,
            rgba: [255; 4],
            radius: 4.,
            fixed: (i == 0).then_some([10., 20.]),
            implicit: false,
        });
        if i > 0 {
            graph.edges.push(Edge {
                entity_idx: 1,
                instance: i,
                source: 0,
                target: i,
                directed: false,
            });
        }
    }
    let first = LayoutState::prepare(None, graph.clone(), Forces::default())?;
    let golden: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../../tests/fixtures/graphs/fjadra-golden.json"
    ))?;
    let expected: Vec<[f32; 2]> = serde_json::from_value(golden["steps"][0]["positions"].clone())?;
    assert_eq!(first.positions, expected);
    let held = first.positions.clone();
    let candidate = LayoutState::prepare(Some(&first), graph.clone(), Forces::default())?;
    let expected: Vec<[f32; 2]> = serde_json::from_value(golden["steps"][1]["positions"].clone())?;
    assert_eq!(candidate.positions, expected);
    assert_ne!(candidate.positions, held);
    assert_eq!(first.positions, held);
    assert_eq!(candidate.positions[0], [10., 20.]);
    let mut state = first;
    for _ in 0..30 {
        state = LayoutState::prepare(Some(&state), graph.clone(), Forces::default())?;
    }
    assert!(state.settled);
    let expected: Vec<[f32; 2]> = serde_json::from_value(golden["steps"][2]["positions"].clone())?;
    assert_eq!(state.positions, expected);
    assert_eq!(
        LayoutState::prepare(Some(&state), graph.clone(), Forces::default())?.positions,
        state.positions
    );
    let mut independent = LayoutState::prepare(None, graph.clone(), Forces::default())?;
    for _ in 0..30 {
        independent = LayoutState::prepare(Some(&independent), graph.clone(), Forces::default())?;
    }
    assert_eq!(state.positions, independent.positions);
    Ok(())
}
#[test]
fn graph_limits_and_force_settings_fail_explicitly() -> Result<()> {
    assert!(Forces::recorded(&serde_json::json!({"ForceLink":{"iterations":17}})).is_err());
    let f = Forces::recorded(
        &serde_json::json!({"ForceLink":{"distance":80.,"iterations":2},"ForceCenter":{"enabled":true,"strength":0.1},"ForcePosition":{"position":[10.,20.]}}),
    )?;
    assert_eq!(f.distance, 80.);
    assert_eq!(f.target, [10., 20.]);
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("graph_limits").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "g",
        &a::GraphNodes::new((0..MAX_NODES + 1).map(|v| v.to_string())),
    )?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    assert!(
        hub.graph_at(&store, "frame", 0, 5, &[(1, "g".into())])
            .is_err()
    );
    Ok(())
}
#[test]
fn style_only_updates_share_the_five_hz_grid_and_keep_original_row_times() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("graph_style_rate").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("g", &a::GraphNodes::new(["a"]))?;
    for frame in 0..=30 {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_duration_nanos(frame * 33_333_333),
        );
        rec.log(
            "g",
            &a::GraphNodes::update_fields().with_positions([[frame as f32, 0.]]),
        )?;
    }
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    let paths = [(1, "g".into())];
    let first = hub.graph_at(&store, "recording", 210_000_000, 5, &paths)?;
    let held = hub.graph_at(&store, "recording", 390_000_000, 5, &paths)?;
    assert_eq!(first.nodes[0].fixed, held.nodes[0].fixed);
    assert_eq!(first.sample_times, held.sample_times);
    assert!(first.source_hz > 29. && first.source_hz < 31.);
    assert_eq!(first.delivered_hz, 5.);
    let next = hub.graph_at(&store, "recording", 410_000_000, 5, &paths)?;
    assert_ne!(next.nodes[0].fixed, first.nodes[0].fixed);
    assert_eq!(first.sample_times[&1], Some(199_999_998));
    Ok(())
}
#[test]
fn entity_graph_rate_override_samples_real_source_styles_without_reducing_siblings() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("selected_graph_rate").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    for path in ["a", "b"] {
        rec.log_static(path, &a::GraphNodes::new(["node"]))?;
    }
    for frame in 0..=30 {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_duration_nanos(frame * 33_333_333),
        );
        for path in ["a", "b"] {
            rec.log(
                path,
                &a::GraphNodes::update_fields().with_positions([[frame as f32, 0.]]),
            )?;
        }
    }
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    let paths = [(1, "a".into()), (2, "b".into())];
    let desired = std::collections::BTreeMap::from([(("/a".to_owned(), "graphs".to_owned()), 1)]);
    let graph = crate::sampling::with_entity_rate_overrides(&desired, || {
        hub.graph_at(&store, "recording", 410_000_000, 5, &paths)
    })?;
    assert_eq!(
        graph
            .nodes
            .iter()
            .find(|n| n.entity_idx == 1)
            .unwrap()
            .fixed,
        Some([0., 0.])
    );
    assert_eq!(
        graph
            .nodes
            .iter()
            .find(|n| n.entity_idx == 2)
            .unwrap()
            .fixed,
        Some([12., 0.])
    );
    let inherited = hub.graph_at(&store, "recording", 410_000_000, 5, &paths)?;
    assert_eq!(
        inherited
            .nodes
            .iter()
            .find(|n| n.entity_idx == 1)
            .unwrap()
            .fixed,
        Some([12., 0.])
    );
    Ok(())
}
