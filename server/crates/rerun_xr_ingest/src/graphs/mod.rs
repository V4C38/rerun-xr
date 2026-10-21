//! Clear-aware GraphNodes/GraphEdges queries. Node names are scoped by source entity.
pub mod layout;
#[cfg(test)]
mod tests;
use crate::{StoreHub, sampling::SamplingQuery};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{Archetype as _, archetypes as a, components as c};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
pub const MAX_NODES: usize = 2048;
pub const MAX_EDGES: usize = 1536;
pub const MAX_TEXT_BYTES: usize = 256 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Node {
    pub entity_idx: u32,
    pub instance: u32,
    pub id: String,
    pub label: Option<String>,
    pub rgba: [u8; 4],
    pub radius: f32,
    pub fixed: Option<[f32; 2]>,
    pub implicit: bool,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Edge {
    pub entity_idx: u32,
    pub instance: u32,
    pub source: u32,
    pub target: u32,
    pub directed: bool,
}
#[derive(Clone, Debug, Default, Serialize, Deserialize)]
pub struct Graph {
    pub nodes: Vec<Node>,
    pub edges: Vec<Edge>,
    pub sample_times: BTreeMap<u32, Option<i64>>,
    pub source_hz: f64,
    pub delivered_hz: f64,
}
fn clamped<T>(values: &[T], index: usize) -> Option<&T> {
    values.get(index.min(values.len().saturating_sub(1)))
}
impl StoreHub {
    /// Exact requested membership; hidden views call no source query. Invalid topology is
    /// rejected atomically rather than silently losing endpoints or relationships.
    pub fn graph_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
        paths: &[(u32, String)],
    ) -> Result<Graph> {
        ensure!(
            (1..=5).contains(&cap) && paths.len() <= 4096,
            "Graph query exceeds bounds"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown graph recording")?;
        let (name, kind) = recording
            .db
            .timelines()
            .into_iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown graph timeline")?;
        let request = SamplingQuery {
            rate_class: "graphs",
            timeline: name,
            cursor,
            cap,
            temporal: kind.typ().is_temporal(),
        };
        let mut result = Graph::default();
        let mut text_bytes = 0usize;
        let mut sorted = paths.to_vec();
        sorted.sort();
        sorted.dedup();
        ensure!(
            sorted.windows(2).all(|v| v[0].0 != v[1].0),
            "Graph source IDs must be unique"
        );
        for (entity_idx, path) in sorted {
            let path = EntityPath::from(path.as_str());
            let mut ids = BTreeMap::<String, u32>::new();
            let drivers = a::GraphNodes::all_components()
                .iter()
                .chain(a::GraphEdges::all_components().iter())
                .map(|d| (path.clone(), d.component))
                .collect::<Vec<_>>();
            let nc = a::GraphNodes::descriptor_node_ids().component;
            if let Some(sampled) =
                crate::image_sampling::sample_driven(recording, &request, &path, nc, &drivers)?
            {
                let latest = recording.db.latest_at(
                    &LatestAtQuery::new(name, sampled.time),
                    &path,
                    a::GraphNodes::all_components().iter().map(|d| d.component),
                );
                ensure!(
                    latest.component_batch_raw(nc).map_or(0, |a| a.len())
                        <= MAX_NODES - result.nodes.len(),
                    "Graph node budget exceeded (2048)"
                );
                for descriptor in a::GraphNodes::all_components().iter() {
                    ensure!(
                        latest
                            .component_batch_raw(descriptor.component)
                            .map_or(0, |v| v.len())
                            <= MAX_NODES,
                        "Graph style component exceeds2048values"
                    );
                }
                let nodes = latest
                    .component_batch::<c::GraphNode>(nc)
                    .unwrap_or_default();
                let positions = latest
                    .component_batch::<c::Position2D>(
                        a::GraphNodes::descriptor_positions().component,
                    )
                    .unwrap_or_default();
                let colors = latest
                    .component_batch::<c::Color>(a::GraphNodes::descriptor_colors().component)
                    .unwrap_or_default();
                let labels = latest
                    .component_batch::<c::Text>(a::GraphNodes::descriptor_labels().component)
                    .unwrap_or_default();
                let radii = latest
                    .component_batch::<c::Radius>(a::GraphNodes::descriptor_radii().component)
                    .unwrap_or_default();
                let show = latest
                    .component_batch::<c::ShowLabels>(
                        a::GraphNodes::descriptor_show_labels().component,
                    )
                    .and_then(|v| v.first().map(|v| v.0.0))
                    .unwrap_or(true);
                for (instance, node) in nodes.iter().enumerate() {
                    let id = node.0.as_str();
                    ensure!(
                        !id.is_empty() && id.len() <= 1024,
                        "Graph node ID must be1..1024 bytes"
                    );
                    ensure!(
                        !ids.contains_key(id),
                        "Duplicate GraphNode ID in source {path}"
                    );
                    let fixed = clamped(&positions, instance).map(|p| p.0.0);
                    ensure!(
                        fixed.is_none_or(|p| p.iter().all(|v| v.is_finite() && v.abs() <= 1e9)),
                        "Invalid graph position"
                    );
                    let radius = clamped(&radii, instance).map_or(4., |r| r.0.0.abs());
                    ensure!(radius.is_finite() && radius <= 1e6, "Invalid graph radius");
                    let label = show.then(|| {
                        clamped(&labels, instance)
                            .map_or(id, |v| v.0.as_str())
                            .to_owned()
                    });
                    text_bytes += id.len() + label.as_ref().map_or(0, String::len);
                    ensure!(
                        text_bytes <= MAX_TEXT_BYTES
                            && label.as_ref().is_none_or(|l| l.len() <= 4096),
                        "Graph text budget exceeded"
                    );
                    ids.insert(id.to_owned(), result.nodes.len() as u32);
                    result.nodes.push(Node {
                        entity_idx,
                        instance: instance as u32,
                        id: id.to_owned(),
                        label,
                        rgba: clamped(&colors, instance).map_or_else(
                            || crate::annotations::entity_color(&path),
                            |v| v.0.to_array(),
                        ),
                        radius,
                        fixed,
                        implicit: false,
                    });
                }
                let source_time = drivers
                    .iter()
                    .filter_map(|(_, component)| {
                        latest
                            .get(*component)
                            .and_then(|chunk| chunk.index(Some(&name)))
                    })
                    .filter(|(time, _)| *time != TimeInt::STATIC)
                    .map(|(time, _)| time.as_i64())
                    .max();
                result
                    .sample_times
                    .entry(entity_idx)
                    .and_modify(|old| *old = (*old).max(source_time))
                    .or_insert(source_time);
                result.source_hz = result.source_hz.max(sampled.source_hz);
                result.delivered_hz = result.delivered_hz.max(sampled.delivered_hz);
            }
            let ec = a::GraphEdges::descriptor_edges().component;
            if let Some(sampled) =
                crate::image_sampling::sample_driven(recording, &request, &path, ec, &drivers)?
            {
                let latest = recording.db.latest_at(
                    &LatestAtQuery::new(name, sampled.time),
                    &path,
                    a::GraphEdges::all_components().iter().map(|d| d.component),
                );
                ensure!(
                    latest.component_batch_raw(ec).map_or(0, |a| a.len())
                        <= MAX_EDGES - result.edges.len(),
                    "Graph edge budget exceeded (1536)"
                );
                let edges = latest
                    .component_batch::<c::GraphEdge>(ec)
                    .unwrap_or_default();
                let directed = latest
                    .component_batch::<c::GraphType>(
                        a::GraphEdges::descriptor_graph_type().component,
                    )
                    .and_then(|v| v.first().copied())
                    .unwrap_or_default()
                    == c::GraphType::Directed;
                for (instance, edge) in edges.iter().enumerate() {
                    let mut endpoints = [0u32; 2];
                    for (slot, id) in [edge.0.first.as_str(), edge.0.second.as_str()]
                        .into_iter()
                        .enumerate()
                    {
                        ensure!(
                            !id.is_empty() && id.len() <= 1024,
                            "Graph edge endpoint must be1..1024 bytes"
                        );
                        endpoints[slot] = if let Some(&idx) = ids.get(id) {
                            idx
                        } else {
                            ensure!(
                                result.nodes.len() < MAX_NODES,
                                "Implicit graph nodes exceed budget (2048)"
                            );
                            text_bytes += id.len();
                            ensure!(text_bytes <= MAX_TEXT_BYTES, "Graph text budget exceeded");
                            let idx = result.nodes.len() as u32;
                            ids.insert(id.into(), idx);
                            result.nodes.push(Node {
                                entity_idx,
                                instance: u32::MAX,
                                id: id.into(),
                                label: None,
                                rgba: crate::annotations::entity_color(&path),
                                radius: 4.,
                                fixed: None,
                                implicit: true,
                            });
                            idx
                        };
                    }
                    result.edges.push(Edge {
                        entity_idx,
                        instance: instance as u32,
                        source: endpoints[0],
                        target: endpoints[1],
                        directed,
                    });
                }
                let source_time = drivers
                    .iter()
                    .filter_map(|(_, component)| {
                        latest
                            .get(*component)
                            .and_then(|chunk| chunk.index(Some(&name)))
                    })
                    .filter(|(time, _)| *time != TimeInt::STATIC)
                    .map(|(time, _)| time.as_i64())
                    .max();
                result
                    .sample_times
                    .entry(entity_idx)
                    .and_modify(|old| *old = (*old).max(source_time))
                    .or_insert(source_time);
                result.source_hz = result.source_hz.max(sampled.source_hz);
                result.delivered_hz = result.delivered_hz.max(sampled.delivered_hz);
            }
        }
        let identities = result
            .nodes
            .iter()
            .map(|n| (n.entity_idx, n.id.as_str()))
            .collect::<BTreeSet<_>>();
        ensure!(
            identities.len() == result.nodes.len(),
            "Duplicate graph source identity"
        );
        Ok(result)
    }
}
