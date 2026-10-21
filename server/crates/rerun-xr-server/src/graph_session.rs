//! Negotiated graph panels. Bounded fjadra work is prepared on the candidate session.
use super::*;
use rerun_xr_ingest::graphs::layout::{Forces, LayoutState};
use std::collections::{BTreeMap, BTreeSet};
pub const MAX_ACTIVE_VIEWS: usize = 16;
pub const MAX_GRAPH_JSON: usize = 2 * 1024 * 1024;
#[derive(Clone, Default)]
pub struct State {
    pub enabled: bool,
    pub advance_only: bool,
    pub cap: u32,
    pub layouts: BTreeMap<u32, LayoutState>,
    pub last_advance: BTreeMap<u32, std::time::Instant>,
}
impl State {
    pub fn estimated_bytes(&self) -> u64 {
        self.layouts
            .values()
            .map(LayoutState::estimated_bytes)
            .sum()
    }
    pub fn clear(&mut self) {
        self.advance_only = false;
        self.layouts.clear();
        self.last_advance.clear();
    }
}
pub fn scope(client: &ClientSession) -> Option<scene_parts::ExtractionScope> {
    if !client.graph.enabled {
        return None;
    }
    let layout = client.layout.as_ref()?;
    let mut result = scene_parts::ExtractionScope::default();
    for view in &layout.data_views {
        if view.class == "Graph"
            && client.subscribed.contains(&view.view_id)
            && due(client, view.view_id)
            && client
                .graph
                .layouts
                .get(&view.view_id)
                .is_some_and(|s| !s.settled)
            && client
                .scene_parts
                .values()
                .iter()
                .any(|p| p["view_id"] == view.view_id && p["kind"] == "graph")
            && let Some(&entity_idx) = client.entities.get(&view.path)
        {
            result.due.insert(rerun_xr_ingest::live::caps::DeliveryKey {
                view_id: view.view_id,
                entity_idx,
                class: scene_parts::Class::Graphs as u16,
            });
            result
                .paths_by_class
                .entry(scene_parts::Class::Graphs)
                .or_default()
                .insert(view.path.clone());
        }
    }
    (!result.due.is_empty()).then_some(result)
}
pub fn extract(client: &mut ClientSession, hub: &StoreHub, parts: &mut Vec<Value>) -> Result<()> {
    if !client.graph.enabled {
        return Ok(());
    }
    parts.retain_mut(|part| {
        if part["kind"] != "unsupported"
            || !part["params"]["reason"]
                .as_str()
                .is_some_and(|r| r.starts_with("Archetype not implemented in local viewer: "))
        {
            return true;
        }
        let Some(archetypes) = part["params"]["archetypes"].as_array() else {
            return true;
        };
        let retained = archetypes
            .iter()
            .filter(|a| {
                ![
                    Some("rerun.archetypes.GraphNodes"),
                    Some("rerun.archetypes.GraphEdges"),
                ]
                .contains(&a.as_str())
            })
            .cloned()
            .collect::<Vec<_>>();
        if retained.len() == archetypes.len() {
            return true;
        }
        if retained.is_empty() {
            return false;
        }
        part["params"]["reason"] = json!(format!(
            "Archetype not implemented in local viewer: {}",
            retained
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join(", ")
        ));
        part["params"]["archetypes"] = json!(retained);
        true
    });
    let Some(layout) = &client.layout else {
        return Ok(());
    };
    let mut views = BTreeMap::<u32, Vec<&views::DataView>>::new();
    for view in &layout.data_views {
        if view.class == "Graph" && client.subscribed.contains(&view.view_id) {
            views.entry(view.view_id).or_default().push(view);
        }
    }
    ensure!(views.len() <= MAX_ACTIVE_VIEWS, "Graph panel budget is16");
    let active = views
        .keys()
        .map(|v| recorded_views::delivery_view(*v))
        .collect::<BTreeSet<_>>();
    client.graph.layouts.retain(|v, _| active.contains(v));
    client.graph.last_advance.retain(|v, _| active.contains(v));
    let mut json_bytes = 0;
    for (view_id, members) in views {
        let delivery = recorded_views::delivery_view(view_id);
        let paths = members
            .iter()
            .filter_map(|v| client.entities.get(&v.path).map(|id| (*id, v.path.clone())))
            .collect::<Vec<_>>();
        let Some(&(owner, ref owner_path)) = paths.first() else {
            continue;
        };
        if client.extraction_scope.as_ref().is_some_and(|scope| {
            !paths.iter().any(|(id, _)| {
                scope
                    .due
                    .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                        view_id: delivery,
                        entity_idx: *id,
                        class: scene_parts::Class::Graphs as u16,
                    })
            })
        }) {
            continue;
        }
        if client.graph.advance_only {
            // Keep the exact source snapshot, authored settings and provenance. A
            // derived animation tick must not re-query a quantized/older cursor.
            if let Some(old) = client
                .scene_parts
                .values()
                .into_iter()
                .find(|p| p["view_id"] == delivery && p["kind"] == "graph")
                && let Some(state) = client.graph.layouts.get(&delivery)
            {
                let state = state.progressed()?;
                let mut part = old;
                part["view_id"] = json!(view_id);
                let graph = &mut part["params"]["graph"];
                let nodes = graph["nodes"]
                    .as_array_mut()
                    .context("Missing cached Graph nodes")?;
                ensure!(
                    nodes.len() == state.positions.len(),
                    "Cached Graph topology changed"
                );
                for (node, position) in nodes.iter_mut().zip(&state.positions) {
                    node["position"] = json!(position);
                }
                graph["revision"] = json!(state.revision);
                graph["settled"] = json!(state.settled);
                parts.push(part);
                client
                    .graph
                    .last_advance
                    .insert(delivery, std::time::Instant::now());
                client.graph.layouts.insert(delivery, state);
            }
            continue;
        }
        let prepared = (|| -> Result<LayoutState> {
            let mut graph = hub.graph_at(
                client.store.as_deref().context("No recording")?,
                &client.timeline,
                client.time,
                client.graph.cap.max(1),
                &paths,
            )?;
            for member in &members {
                let source = client.entities[&member.path];
                if let Some(style) = member.settings.get("GraphNodes") {
                    apply_node_style(&mut graph, source, style)?;
                }
                if let Some(style) = member
                    .settings
                    .get("GraphEdges")
                    .and_then(|s| s.get("graph_type"))
                {
                    let style = style.as_array().and_then(|a| a.first()).unwrap_or(style);
                    let directed = match style.as_str() {
                        Some("Directed") => true,
                        Some("Undirected") => false,
                        _ if style.as_u64() == Some(2) => true,
                        _ if style.as_u64() == Some(1) => false,
                        _ => return Err(anyhow::anyhow!("Invalid recorded graph type override")),
                    };
                    for edge in &mut graph.edges {
                        if edge.entity_idx == source {
                            edge.directed = directed;
                        }
                    }
                }
            }
            let forces = Forces::recorded(&members[0].settings)?;
            LayoutState::prepare_at(
                client.graph.layouts.get(&delivery),
                graph,
                forces,
                client.graph.last_advance.get(&delivery).is_none_or(|at| {
                    at.elapsed() >= Duration::from_secs_f64(1.0 / client.graph.cap.max(1) as f64)
                }),
            )
        })();
        match prepared{Ok(state)=>{
   let mut graph_json=payload(&state);settings(&mut graph_json,&members,&client.entities)?;json_bytes+=serde_json::to_vec(&graph_json)?.len();ensure!(json_bytes<=MAX_GRAPH_JSON,"Aggregate graph JSON budget is2MiB");
   // One panel owns the combined graph; every node/edge carries its original
   // source entity and instance. No fabricated source IDs or duplicated resources.
   if !client.scene_parts.values().iter().any(|old| old["view_id"]==delivery && old["kind"]=="graph" && old["params"]["graph"]==graph_json){client.graph.last_advance.insert(delivery,std::time::Instant::now());}
   parts.push(json!({"view_id":view_id,"entity_idx":owner,"kind":"graph","blob_ids":[],"params":{"entity_path":owner_path,"rate_class":"graphs","graph":graph_json},"rate":{"source_hz":state.graph.source_hz,"delivered_hz":client.graph.cap.max(1)}}));client.graph.layouts.insert(delivery,state);
  },Err(error)=>parts.push(json!({"view_id":view_id,"entity_idx":owner,"kind":"panel_diagnostic","blob_ids":[],"params":{"entity_path":owner_path,"rate_class":"graphs","reason":error.to_string()}}))}
    }
    Ok(())
}
fn payload(state: &LayoutState) -> Value {
    let nodes=state.graph.nodes.iter().zip(&state.positions).map(|(n,p)|json!({"entity_idx":n.entity_idx,"instance":n.instance,"id":n.id,"label":n.label,"rgba":n.rgba,"radius":n.radius,"position":p,"fixed":n.fixed.is_some(),"implicit":n.implicit})).collect::<Vec<_>>();
    json!({"version":1,"revision":state.revision,"settled":state.settled,"nodes":nodes,"edges":state.graph.edges,"sample_times":state.graph.sample_times})
}

pub fn validate(parts: &[Value]) -> Result<()> {
    let graphs = parts
        .iter()
        .filter(|p| scene_parts::Class::of(p) == scene_parts::Class::Graphs)
        .collect::<Vec<_>>();
    ensure!(graphs.len() <= MAX_ACTIVE_VIEWS, "Graph panel budget is16");
    let bytes = graphs.iter().try_fold(0usize, |n, p| {
        Ok::<_, anyhow::Error>(n + serde_json::to_vec(p)?.len())
    })?;
    ensure!(
        bytes <= MAX_GRAPH_JSON,
        "Aggregate graph JSON budget is2MiB"
    );
    Ok(())
}
pub fn due(client: &ClientSession, view: u32) -> bool {
    client.graph.last_advance.get(&view).is_none_or(|at| {
        at.elapsed() >= Duration::from_secs_f64(1.0 / client.graph.cap.max(1) as f64)
    })
}
pub fn pending(client: &ClientSession) -> bool {
    client.graph.enabled
        && client.graph.layouts.iter().any(|(view, state)| {
            client.subscribed.contains(view)
                && !state.settled
                && client
                    .scene_parts
                    .values()
                    .iter()
                    .any(|p| p["view_id"] == *view && p["kind"] == "graph")
        })
}

fn apply_node_style(
    graph: &mut rerun_xr_ingest::graphs::Graph,
    source: u32,
    style: &Value,
) -> Result<()> {
    fn values<'a>(style: &'a Value, key: &str) -> Vec<&'a Value> {
        style
            .get(key)
            .into_iter()
            .flat_map(|v| v.as_array().map_or_else(|| vec![v], |a| a.iter().collect()))
            .collect()
    }
    fn at<'a>(values: &[&'a Value], index: usize) -> Option<&'a Value> {
        values
            .get(index.min(values.len().saturating_sub(1)))
            .copied()
    }
    let show = values(style, "show_labels");
    let labels = values(style, "labels");
    let radii = values(style, "radii");
    let colors = values(style, "colors");
    let position_value = style.get("positions");
    let positions = if position_value.is_some_and(|v| {
        v.as_array()
            .is_some_and(|a| a.len() == 2 && a.iter().all(Value::is_number))
    }) {
        position_value.into_iter().collect()
    } else {
        values(style, "positions")
    };
    for node in graph
        .nodes
        .iter_mut()
        .filter(|n| n.entity_idx == source && !n.implicit)
    {
        if let Some(v) = at(&show, node.instance as usize) {
            if v.as_bool().context("Invalid graph show_labels override")? {
                if node.label.is_none() {
                    node.label = Some(node.id.clone());
                }
            } else {
                node.label = None;
            }
        }
        if node.label.is_some()
            && let Some(v) = at(&labels, node.instance as usize)
        {
            let text = v.as_str().context("Invalid graph label override")?;
            ensure!(text.len() <= 4096, "Graph label override exceeds bound");
            node.label = Some(text.into());
        }
        if let Some(v) = at(&radii, node.instance as usize) {
            let radius = v.as_f64().context("Invalid graph radius override")?.abs();
            ensure!(
                radius.is_finite() && radius <= 1e6,
                "Invalid graph radius override"
            );
            node.radius = radius as f32;
        }
        if let Some(v) = at(&positions, node.instance as usize) {
            let point: [f32; 2] = serde_json::from_value(v.clone())?;
            ensure!(
                point.iter().all(|v| v.is_finite() && v.abs() <= 1e9),
                "Invalid graph position override"
            );
            node.fixed = Some(point);
        }
        if let Some(value) = at(&colors, node.instance as usize) {
            node.rgba = color(value)?;
        }
    }
    ensure!(
        graph
            .nodes
            .iter()
            .map(|n| n.id.len() + n.label.as_ref().map_or(0, String::len))
            .sum::<usize>()
            <= rerun_xr_ingest::graphs::MAX_TEXT_BYTES,
        "Graph style text budget exceeded"
    );
    Ok(())
}

fn settings(
    graph: &mut Value,
    members: &[&views::DataView],
    entities: &HashMap<String, u32>,
) -> Result<()> {
    let source_settings = &members[0].settings;
    if let Some(color) = source_settings
        .get("GraphBackground")
        .and_then(|v| v.get("color"))
    {
        let color = color.as_array().and_then(|a| a.first()).unwrap_or(color);
        graph["background"] = json!(self::color(color)?);
    }
    if let Some(bounds) = source_settings
        .get("VisualBounds2D")
        .and_then(|v| v.get("range"))
    {
        let bounds = bounds
            .as_array()
            .and_then(|a| a.first())
            .filter(|_| bounds.as_array().is_some_and(|a| a.len() == 1))
            .unwrap_or(bounds);
        let x: [f32; 2] = serde_json::from_value(bounds["x_range"].clone())?;
        let y: [f32; 2] = serde_json::from_value(bounds["y_range"].clone())?;
        ensure!(
            x.iter().chain(&y).all(|v| v.is_finite() && v.abs() <= 1e12)
                && x[0] < x[1]
                && y[0] < y[1],
            "Invalid graph visual bounds"
        );
        graph["visual_bounds"] = json!([x[0], x[1], y[0], y[1]]);
    }
    let interaction = members
        .iter()
        .map(|v| {
            (
                entities[&v.path],
                v.settings
                    .get("$interactive")
                    .and_then(Value::as_bool)
                    .unwrap_or(true),
            )
        })
        .collect::<BTreeMap<_, _>>();
    for node in graph["nodes"]
        .as_array_mut()
        .context("Missing graph nodes")?
    {
        let id = node["entity_idx"]
            .as_u64()
            .context("Missing graph source")? as u32;
        node["interactive"] = json!(interaction.get(&id).copied().unwrap_or(true));
    }
    Ok(())
}

fn color(value: &Value) -> Result<[u8; 4]> {
    if let Some(text) = value.as_str() {
        let hex = text
            .strip_prefix('#')
            .context("Graph color must be #RRGGBB or #RRGGBBAA")?;
        ensure!(
            [6, 8].contains(&hex.len()) && hex.bytes().all(|v| v.is_ascii_hexdigit()),
            "Invalid reflected graph color"
        );
        let value = u32::from_str_radix(hex, 16)?;
        return Ok(if hex.len() == 6 {
            ((value << 8) | 255).to_be_bytes()
        } else {
            value.to_be_bytes()
        });
    }
    if let Some(packed) = value.as_u64() {
        return Ok(u32::try_from(packed)?.to_be_bytes());
    }
    let bytes = value.as_array().context("Invalid graph color override")?;
    ensure!(bytes.len() == 4, "Graph color must have four channels");
    let mut rgba = [0; 4];
    for (i, v) in bytes.iter().enumerate() {
        rgba[i] = v
            .as_u64()
            .context("Invalid graph color channel")?
            .try_into()?;
    }
    Ok(rgba)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn actual_sdk_graph_views_preserve_membership_clear_reverse_and_hidden() -> Result<()> {
        use re_sdk_types::archetypes as a;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("graph_panels").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time_sequence("frame", 0);
        rec.log(
            "g",
            &a::GraphNodes::new(["a", "b"]).with_positions([[0., 0.], [60., 0.]]),
        )?;
        rec.log("g", &a::GraphEdges::new([("a", "b")]))?;
        rec.set_time_sequence("frame", 3);
        rec.log("g", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in memory.take() {
            hub.ingest(&msg)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession {
            multi_view: true,
            graph: State {
                enabled: true,
                cap: 5,
                ..Default::default()
            },
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        client.time = 0;
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|v| v["type"] == "scene").unwrap();
        let g = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|v| v["kind"] == "graph")
            .context("graph panel missing")?;
        assert_eq!(g["params"]["graph"]["nodes"].as_array().unwrap().len(), 2);
        let source = g["entity_idx"].clone();
        assert_eq!(g["params"]["graph"]["nodes"][0]["entity_idx"], source);
        // A layout animation must use the exact existing topology even if the
        // request cursor now points at a clear. Source queries own that transition.
        client.time = 3;
        client.graph.advance_only = true;
        let animated = client.scene(&mut hub)?;
        let animated = animated.iter().find(|v| v["type"] == "scene").unwrap()["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|p| p["kind"] == "graph")
            .unwrap();
        assert_eq!(
            animated["params"]["graph"]["nodes"]
                .as_array()
                .unwrap()
                .len(),
            2
        );
        assert_eq!(
            animated["params"]["graph"]["sample_times"],
            g["params"]["graph"]["sample_times"]
        );
        client.graph.advance_only = false;
        client.time = 3;
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|v| v["type"] == "scene").unwrap();
        let g = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|v| v["kind"] == "graph")
            .context("empty graph clear missing")?;
        assert!(g["params"]["graph"]["nodes"].as_array().unwrap().is_empty());
        client.time = 0;
        assert!(client.scene(&mut hub)?.iter().any(|v| v["type"] == "scene"));
        client.subscribed.clear();
        let mut parts = vec![];
        extract(&mut client, &hub, &mut parts)?;
        assert!(parts.is_empty() && client.graph.layouts.is_empty());
        Ok(())
    }
    #[test]
    fn pinned_reflected_colors_and_graph_view_settings() -> Result<()> {
        assert_eq!(color(&json!("#14c850"))?, [20, 200, 80, 255]);
        assert_eq!(color(&json!("#14c85080"))?, [20, 200, 80, 128]);
        assert!(color(&json!("#xx00ff")).is_err());
        assert!(color(&json!("#00")).is_err());
        Ok(())
    }
}
