//! Pinned fjadra0.2.1 layout, bounded per-update work and cloneable candidate state.
use super::Graph;
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Forces {
    pub link: bool,
    pub distance: f64,
    pub link_iterations: u32,
    pub many_body: bool,
    pub charge: f64,
    pub position: bool,
    pub position_strength: f64,
    pub target: [f64; 2],
    pub center: bool,
    pub center_strength: f64,
    pub collision: bool,
    pub collision_strength: f64,
    pub collision_iterations: u32,
}
// Exact component defaults plus GraphView's registered fallback providers.
impl Default for Forces {
    fn default() -> Self {
        Self {
            link: true,
            distance: 0.,
            link_iterations: 3,
            many_body: true,
            charge: -60.,
            position: true,
            position_strength: 0.01,
            target: [0.; 2],
            center: false,
            center_strength: 0.,
            collision: false,
            collision_strength: 0.,
            collision_iterations: 1,
        }
    }
}
impl Forces {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            [
                self.distance,
                self.charge,
                self.position_strength,
                self.target[0],
                self.target[1],
                self.center_strength,
                self.collision_strength
            ]
            .iter()
            .all(|v| v.is_finite() && v.abs() <= 1e6),
            "Graph force parameters must be finite and bounded"
        );
        ensure!(
            self.distance >= 0. && self.link_iterations <= 16 && self.collision_iterations <= 16,
            "Graph force iteration/distance budget exceeded"
        );
        Ok(())
    }
    pub fn recorded(value: &Value) -> Result<Self> {
        let mut f = Self::default();
        for (name, enabled, strength) in [
            ("ForceManyBody", &mut f.many_body, &mut f.charge),
            ("ForcePosition", &mut f.position, &mut f.position_strength),
            ("ForceCenter", &mut f.center, &mut f.center_strength),
            (
                "ForceCollisionRadius",
                &mut f.collision,
                &mut f.collision_strength,
            ),
        ] {
            if let Some(v) = value.get(name) {
                if let Some(e) = v.get("enabled") {
                    *enabled = e.as_bool().context("Invalid graph force enabled")?;
                }
                if let Some(s) = v.get("strength") {
                    *strength = s.as_f64().context("Invalid graph force strength")?;
                }
            }
        }
        if let Some(v) = value.get("ForceLink") {
            if let Some(e) = v.get("enabled") {
                f.link = e.as_bool().context("Invalid graph link enabled")?;
            }
            if let Some(d) = v.get("distance") {
                f.distance = d.as_f64().context("Invalid graph link distance")?;
            }
            if let Some(i) = v.get("iterations") {
                f.link_iterations = i
                    .as_u64()
                    .context("Invalid graph link iterations")?
                    .try_into()?;
            }
        }
        if let Some(v) = value
            .get("ForceCollisionRadius")
            .and_then(|v| v.get("iterations"))
        {
            f.collision_iterations = v
                .as_u64()
                .context("Invalid graph collision iterations")?
                .try_into()?;
        }
        if let Some(v) = value.get("ForcePosition").and_then(|v| v.get("position")) {
            f.target = serde_json::from_value(v.clone())?;
        }
        f.validate()?;
        Ok(f)
    }
}
#[derive(Clone)]
pub struct LayoutState {
    pub graph: Graph,
    pub positions: Vec<[f32; 2]>,
    pub revision: u32,
    pub settled: bool,
    identity: Vec<u8>,
    simulation: Option<fjadra::Simulation>,
    ticks: u32,
}
impl LayoutState {
    pub fn estimated_bytes(&self) -> u64 {
        let text = self
            .graph
            .nodes
            .iter()
            .map(|n| n.id.capacity() + n.label.as_ref().map_or(0, String::capacity))
            .sum::<usize>();
        (text
            + self.identity.capacity()
            + self.graph.nodes.len() * 1024
            + self.graph.edges.len() * 512) as u64
    }
    pub fn prepare(previous: Option<&Self>, graph: Graph, forces: Forces) -> Result<Self> {
        Self::prepare_at(previous, graph, forces, true)
    }
    pub fn prepare_at(
        previous: Option<&Self>,
        graph: Graph,
        forces: Forces,
        advance: bool,
    ) -> Result<Self> {
        forces.validate()?;
        ensure!(
            graph.nodes.len() <= super::MAX_NODES && graph.edges.len() <= super::MAX_EDGES,
            "Graph layout admission exceeded"
        );
        let templates = graph
            .nodes
            .iter()
            .map(|n| (n.entity_idx, &n.id, n.fixed, node_radius(n)))
            .collect::<Vec<_>>();
        let identity = serde_json::to_vec(&(templates, &graph.edges, &forces))?;
        if let Some(old) = previous.filter(|old| old.identity == identity) {
            let mut next = old.clone();
            next.graph = graph;
            if advance {
                next.advance()?;
            }
            return Ok(next);
        }
        let old_positions = previous
            .map(|old| {
                old.graph
                    .nodes
                    .iter()
                    .zip(&old.positions)
                    .map(|(n, p)| ((n.entity_idx, n.id.as_str()), *p))
                    .collect::<std::collections::BTreeMap<_, _>>()
            })
            .unwrap_or_default();
        let nodes = graph.nodes.iter().map(|n| {
            if let Some(p) = n.fixed {
                fjadra::Node::default().fixed_position(p[0] as f64, p[1] as f64)
            } else if let Some(p) = old_positions.get(&(n.entity_idx, n.id.as_str())) {
                fjadra::Node::default().position(p[0] as f64, p[1] as f64)
            } else {
                fjadra::Node::default()
            }
        });
        let mut simulation = fjadra::SimulationBuilder::default().build(nodes);
        // Self edges have no force; retaining them in Link makes fjadra's degree ratios
        // depend on display-only loops. Pinned provider omits loop slots from link forces.
        let links = graph
            .edges
            .iter()
            .filter(|e| e.source != e.target)
            .map(|e| (e.source as usize, e.target as usize))
            .collect::<std::collections::BTreeSet<_>>()
            .into_iter()
            .collect::<Vec<_>>();
        if forces.link {
            simulation = simulation.add_force(
                "link",
                fjadra::Link::new(links)
                    .distance(forces.distance)
                    .iterations(forces.link_iterations as usize),
            );
        }
        if forces.many_body {
            simulation =
                simulation.add_force("charge", fjadra::ManyBody::new().strength(forces.charge));
        }
        if forces.position {
            simulation = simulation
                .add_force(
                    "x",
                    fjadra::PositionX::new()
                        .strength(forces.position_strength)
                        .x(forces.target[0]),
                )
                .add_force(
                    "y",
                    fjadra::PositionY::new()
                        .strength(forces.position_strength)
                        .y(forces.target[1]),
                );
        }
        if forces.collision {
            let radii = graph.nodes.iter().map(node_radius).collect::<Vec<_>>();
            simulation = simulation.add_force(
                "collision",
                fjadra::Collide::new()
                    .radius(move |i| radii[i])
                    .strength(forces.collision_strength)
                    .iterations(forces.collision_iterations as usize),
            );
        }
        if forces.center {
            simulation = simulation.add_force(
                "center",
                fjadra::Center::new().strength(forces.center_strength),
            );
        }
        let positions = simulation
            .positions()
            .map(|p| p.map(|v| v as f32))
            .collect();
        let fixed = graph.nodes.iter().all(|n| n.fixed.is_some());
        let mut next = Self {
            graph,
            positions,
            revision: previous.map_or(0, |p| p.revision.wrapping_add(1)),
            settled: fixed,
            identity,
            simulation: (!fixed).then_some(simulation),
            ticks: 0,
        };
        next.advance()?;
        Ok(next)
    }
    /// Advance only the already sampled topology; never query or replace source data.
    pub fn progressed(&self) -> Result<Self> {
        let mut next = self.clone();
        next.advance()?;
        Ok(next)
    }
    fn advance(&mut self) -> Result<()> {
        if self.settled {
            return Ok(());
        }
        let Some(sim) = &mut self.simulation else {
            return Ok(());
        };
        sim.tick(12);
        self.ticks += 12;
        self.positions = sim.positions().map(|p| p.map(|v| v as f32)).collect();
        ensure!(
            self.positions
                .iter()
                .flatten()
                .all(|v| v.is_finite() && v.abs() <= 1e12),
            "Graph force layout diverged"
        );
        self.settled = sim.is_finished() || self.ticks >= 312;
        self.revision = self.revision.wrapping_add(1);
        if self.settled {
            self.simulation = None;
        }
        Ok(())
    }
}

/// Same bounded label quad geometry used by GraphPanelRenderer; radius is half
/// the maximum extent (pinned GraphView collision convention), not the diagonal.
fn node_radius(node: &super::Node) -> f64 {
    node.label.as_ref().map_or(node.radius as f64, |text| {
        ((text.encode_utf16().count() as f64 * 7. + 12.).clamp(20., 160.)).max(20.) * 0.5
    })
}
