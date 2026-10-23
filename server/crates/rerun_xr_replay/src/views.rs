//! Stable, source-derived replay workspace. Membership is independent of cursor time.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::StoreHub;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet, HashSet};

#[derive(Clone, Debug)]
pub struct PlotView {
    pub view_id: u32,
    pub name: String,
    pub units: String,
    pub paths: Vec<String>,
}
#[derive(Clone, Debug, Eq, PartialEq, Ord, PartialOrd)]
enum ViewIdentity {
    Spatial,
    GenericTable,
    Data(String, String),
    Image(String),
    Depth(String),
    Video(String),
    Plot(String),
    TextLog,
    Document(String),
    Tree,
}

#[derive(Clone, Debug)]
pub struct DataView {
    pub settings: Value,
    pub view_id: u32,
    pub class: String,
    pub path: String,
}
#[derive(Clone, Debug, Default)]
pub struct Layout {
    pub data_views: Vec<DataView>,
    pub image_views: Vec<(u32, String)>,
    pub depth_views: Vec<(u32, String)>,
    pub video_views: Vec<(u32, String)>,
    pub plot_views: Vec<PlotView>,
    pub text_log_views: Vec<(u32, Vec<String>)>,
    pub document_views: Vec<(u32, String)>,
    pub tree_view: u32,
    pub recorded: Option<std::sync::Arc<rerun_xr_ingest::blueprint::RecordedBlueprint>>,
    pub view_state: rerun_xr_ingest::blueprint::ViewState,
    // Append-only for this recording activation: removed sources retain their IDs.
    identities: BTreeMap<ViewIdentity, u32>,
}
impl Layout {
    pub fn from_hub(hub: &StoreHub, store: &str) -> Result<Self> {
        let inventory = hub.inventory();
        let source = inventory
            .as_array()
            .context("Invalid source inventory")?
            .iter()
            .find(|entry| entry["store_id"].as_str() == Some(store))
            .context("Unknown recording for layout")?;
        let entities = source["entities"]
            .as_object()
            .context("Missing source inventory entities")?;
        let generic_tables = entities
            .iter()
            .filter(|(path, descriptors)| {
                !path.starts_with("/__")
                    && descriptors.as_array().is_some_and(|values| {
                        !values.is_empty()
                            && values
                                .iter()
                                .filter_map(Value::as_str)
                                .all(|d| d.starts_with(':'))
                    })
            })
            .map(|(path, _)| path.clone())
            .collect::<Vec<_>>();
        let mut audios = BTreeSet::new();
        let mut tensors = BTreeSet::new();
        let mut graphs = BTreeSet::new();
        let mut geo = BTreeSet::new();
        let mut states = BTreeSet::new();
        let mut bars = BTreeSet::new();
        let mut images = BTreeSet::new();
        let mut depths = BTreeSet::new();
        let mut videos = BTreeSet::new();
        let mut groups: BTreeMap<String, Vec<String>> = BTreeMap::new();
        for (path, descriptors) in entities {
            let descriptors = descriptors
                .as_array()
                .context("Invalid component inventory")?;
            if descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with("rerun.archetypes.StateChange:"))
            {
                states.insert(path.clone());
            }
            if descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with("rerun.archetypes.BarChart:"))
            {
                bars.insert(path.clone());
            }
            if descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with("rerun.archetypes.AssetAudio:"))
            {
                audios.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.GeoPoints:")
                    || d.starts_with("rerun.archetypes.GeoLineStrings:")
            }) {
                geo.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.GraphNodes:")
                    || d.starts_with("rerun.archetypes.GraphEdges:")
            }) {
                graphs.insert(path.clone());
            }
            if descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with("rerun.archetypes.Tensor:"))
            {
                tensors.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.SegmentationImage:")
                    || d.starts_with("rerun.archetypes.Image:")
                    || d.starts_with("rerun.archetypes.EncodedImage:")
            }) {
                images.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.DepthImage:")
                    || d.starts_with("rerun.archetypes.EncodedDepthImage:")
            }) {
                depths.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.VideoStream:")
                    || d.starts_with("rerun.archetypes.VideoFrameReference:")
            }) {
                videos.insert(path.clone());
            }
            if descriptors.iter().filter_map(Value::as_str).any(|d| {
                d.starts_with("rerun.archetypes.Scalars:")
                    || d.starts_with("rerun.archetypes.Measurements:")
            }) {
                let parent = path
                    .rsplit_once('/')
                    .map(|(parent, _)| parent)
                    .filter(|p| !p.is_empty())
                    .unwrap_or("/");
                groups
                    .entry(parent.to_owned())
                    .or_default()
                    .push(path.clone());
            }
        }
        let overlay_sources = entities
            .iter()
            .filter(|(_, descriptors)| {
                descriptors.as_array().is_some_and(|values| {
                    values.iter().filter_map(Value::as_str).any(|d| {
                        [
                            "Points2D",
                            "Boxes2D",
                            "LineStrips2D",
                            "Arrows2D",
                            "Ellipses2D",
                        ]
                        .iter()
                        .any(|kind| d.starts_with(&format!("rerun.archetypes.{kind}:")))
                    })
                })
            })
            .map(|(path, _)| path.clone())
            .collect::<Vec<_>>();
        let cameras = entities
            .iter()
            .filter(|(_, d)| {
                d.as_array().is_some_and(|v| {
                    v.iter()
                        .filter_map(Value::as_str)
                        .any(|d| d.starts_with("rerun.archetypes.Pinhole:"))
                })
            })
            .map(|(p, _)| p.as_str())
            .collect::<Vec<_>>();
        for path in overlay_sources {
            let within = |p: &str, origin: &str| {
                p == origin
                    || p.strip_prefix(origin)
                        .is_some_and(|tail| tail.starts_with('/'))
            };
            let camera = cameras
                .iter()
                .filter(|c| within(&path, c))
                .max_by_key(|c| c.len());
            if !images.iter().any(|image| {
                within(&path, image) || camera.is_some_and(|camera| within(image, camera))
            }) {
                images.insert(path);
            }
        }
        let mut next = 1;
        let image_views = images
            .into_iter()
            .map(|path| {
                let id = next;
                next += 1;
                (id, path)
            })
            .collect();
        let depth_views = depths
            .into_iter()
            .map(|path| {
                let id = next;
                next += 1;
                (id, path)
            })
            .collect();
        let video_views = videos
            .into_iter()
            .map(|path| {
                let id = next;
                next += 1;
                (id, path)
            })
            .collect();
        let plot_views = groups
            .into_iter()
            .map(|(name, mut paths)| {
                paths.sort();
                let view_id = next;
                next += 1;
                // Group channels independently of source availability; per-series units stay explicit.
                PlotView {
                    view_id,
                    name: name.clone(),
                    units: if name == "/plots/odom" {
                        "m".to_owned()
                    } else if name == "/plots/cmd_vel" {
                        "m/s; rad/s".to_owned()
                    } else {
                        String::new()
                    },
                    paths,
                }
            })
            .collect();
        let (logs, docs) = text_sources(hub, store)?;
        let text_log_views = if logs.is_empty() {
            vec![]
        } else {
            let id = next;
            next += 1;
            vec![(id, logs)]
        };
        let document_views = docs
            .into_iter()
            .map(|path| {
                let id = next;
                next += 1;
                (id, path)
            })
            .collect();
        let mut data_views: Vec<DataView> = tensors
            .into_iter()
            .map(|path| ("Tensor", path))
            .chain(graphs.into_iter().map(|path| ("Graph", path)))
            .chain(states.into_iter().map(|path| ("StateTimeline", path)))
            .chain(bars.into_iter().map(|path| ("BarChart", path)))
            .chain(audios.into_iter().map(|path| ("Audio", path)))
            .map(|(class, path)| {
                let id = next;
                next += 1;
                DataView {
                    view_id: id,
                    class: class.into(),
                    settings: json!({}),
                    path,
                }
            })
            .collect();
        if !geo.is_empty() {
            let view_id = next;
            next += 1;
            data_views.extend(geo.into_iter().map(|path| DataView {
                view_id,
                class: "Map".into(),
                settings: json!({}),
                path,
            }));
        }
        if !generic_tables.is_empty() {
            let view_id = next;
            next += 1;
            data_views.extend(generic_tables.into_iter().map(|path| DataView {
                view_id,
                class: "Dataframe".into(),
                settings: json!({}),
                path,
            }));
        }
        let mut result = Self {
            data_views,
            text_log_views,
            document_views,
            image_views,
            depth_views,
            video_views,
            plot_views,
            tree_view: next,
            identities: BTreeMap::new(),
            recorded: None,
            view_state: Default::default(),
        };
        result.seed_identities();
        Ok(result)
    }
    fn seed_identities(&mut self) {
        for view in &self.data_views {
            self.identities.insert(
                if view.class == "Dataframe" {
                    ViewIdentity::GenericTable
                } else {
                    ViewIdentity::Data(view.class.clone(), view.path.clone())
                },
                view.view_id,
            );
        }
        for (id, _) in &self.text_log_views {
            self.identities.insert(ViewIdentity::TextLog, *id);
        }
        for (id, path) in &self.document_views {
            self.identities
                .insert(ViewIdentity::Document(path.clone()), *id);
        }

        self.identities.insert(ViewIdentity::Spatial, 0);
        self.identities.insert(ViewIdentity::Tree, self.tree_view);
        for (id, path) in &self.image_views {
            self.identities
                .insert(ViewIdentity::Image(path.clone()), *id);
        }
        for (id, path) in &self.depth_views {
            self.identities
                .insert(ViewIdentity::Depth(path.clone()), *id);
        }
        for (id, path) in &self.video_views {
            self.identities
                .insert(ViewIdentity::Video(path.clone()), *id);
        }
        for view in &self.plot_views {
            self.identities
                .insert(ViewIdentity::Plot(view.name.clone()), view.view_id);
        }
    }
    /// Rebuild membership after source growth without changing retained view IDs or subscriptions.
    /// Identity reservations survive disappearance/reappearance until recording activation ends.
    pub fn refreshed(&self, hub: &StoreHub, store: &str) -> Result<Self> {
        if self.recorded.is_some() {
            let mut layout = Self::recorded_from_hub(hub, store)?;
            if let Some(model) = &layout.recorded {
                layout.view_state.active_tabs = self
                    .view_state
                    .active_tabs
                    .iter()
                    .filter(|(id, index)| {
                        model.containers.get(id).is_some_and(|container| {
                            container.kind == rerun_xr_ingest::blueprint::ContainerKind::Tabs
                                && **index < container.children.len()
                        })
                    })
                    .map(|(id, index)| (*id, *index))
                    .collect();
                layout.view_state.visibility = self
                    .view_state
                    .visibility
                    .iter()
                    .filter(|(id, _)| model.views.contains_key(id))
                    .map(|(id, visible)| (*id, *visible))
                    .collect();
            }
            return Ok(layout);
        }
        Self::from_hub(hub, store)?.reconcile_ids(self)
    }
    fn reconcile_ids(mut self, previous: &Self) -> Result<Self> {
        let mut registry = previous.identities.clone();
        let mut next = registry
            .values()
            .max()
            .copied()
            .unwrap_or(0)
            .checked_add(1)
            .context("View ID space exhausted")?;
        let mut identify = |key: ViewIdentity| -> Result<u32> {
            if let Some(id) = registry.get(&key) {
                return Ok(*id);
            }
            ensure!(next < 0x7fff_0000, "View ID space exhausted");
            let id = next;
            next += 1;
            registry.insert(key, id);
            Ok(id)
        };
        for view in &mut self.data_views {
            view.view_id = identify(if view.class == "Dataframe" {
                ViewIdentity::GenericTable
            } else {
                ViewIdentity::Data(view.class.clone(), view.path.clone())
            })?;
        }
        for (id, path) in &mut self.image_views {
            *id = identify(ViewIdentity::Image(path.clone()))?;
        }
        for (id, path) in &mut self.depth_views {
            *id = identify(ViewIdentity::Depth(path.clone()))?;
        }
        for (id, path) in &mut self.video_views {
            *id = identify(ViewIdentity::Video(path.clone()))?;
        }
        for view in &mut self.plot_views {
            view.view_id = identify(ViewIdentity::Plot(view.name.clone()))?;
        }
        for (id, _) in &mut self.text_log_views {
            *id = identify(ViewIdentity::TextLog)?;
        }
        for (id, path) in &mut self.document_views {
            *id = identify(ViewIdentity::Document(path.clone()))?;
        }
        self.tree_view = identify(ViewIdentity::Tree)?;
        self.identities = registry;
        Ok(self)
    }
    pub fn recorded_from_hub(hub: &StoreHub, store: &str) -> Result<Self> {
        let auto = Self::from_hub(hub, store)?;
        let Some(recorded) = hub.recorded_blueprint(store)? else {
            return Ok(auto);
        };
        if recorded.views.is_empty() && recorded.auto_views {
            return Ok(auto);
        }
        let db = &hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recorded layout store")?
            .1
            .db;
        let memberships = recorded.memberships(db, false)?;
        let mut layout = Self {
            data_views: Vec::new(),
            text_log_views: Vec::new(),
            document_views: Vec::new(),
            identities: BTreeMap::new(),
            image_views: Vec::new(),
            depth_views: Vec::new(),
            video_views: Vec::new(),
            plot_views: Vec::new(),
            tree_view: u32::MAX,
            recorded: Some(recorded.clone()),
            view_state: Default::default(),
        };
        for (id, view) in &recorded.views {
            let members = &memberships[id];
            let has = |path: &str| members.iter().any(|member| member.to_string() == path);
            match view.wire_class.as_str() {
                "Spatial2D" => {
                    layout.image_views.extend(
                        auto.image_views
                            .iter()
                            .filter(|(_, p)| has(p))
                            .map(|(_, p)| (*id, p.clone())),
                    );
                    layout.depth_views.extend(
                        auto.depth_views
                            .iter()
                            .filter(|(_, p)| has(p))
                            .map(|(_, p)| (*id, p.clone())),
                    );
                    layout.video_views.extend(
                        auto.video_views
                            .iter()
                            .filter(|(_, p)| has(p))
                            .map(|(_, p)| (*id, p.clone())),
                    );
                }
                "TextLog" => {
                    let paths = auto
                        .text_log_views
                        .iter()
                        .flat_map(|(_, paths)| paths)
                        .filter(|p| has(p))
                        .cloned()
                        .collect::<BTreeSet<_>>()
                        .into_iter()
                        .collect::<Vec<_>>();
                    if !paths.is_empty() {
                        layout.text_log_views.push((*id, paths));
                    }
                }
                "TextDocument" => {
                    layout.document_views.extend(
                        auto.document_views
                            .iter()
                            .filter(|(_, p)| has(p))
                            .map(|(_, p)| (*id, p.clone())),
                    );
                }
                "TimeSeries" => {
                    let paths = auto
                        .plot_views
                        .iter()
                        .flat_map(|v| &v.paths)
                        .filter(|p| has(p))
                        .cloned()
                        .collect::<BTreeSet<_>>()
                        .into_iter()
                        .collect::<Vec<_>>();
                    if !paths.is_empty() {
                        layout.plot_views.push(PlotView {
                            view_id: *id,
                            name: view.name.clone(),
                            units: String::new(),
                            paths,
                        });
                    }
                }
                "Map" => {
                    layout
                        .data_views
                        .extend(members.iter().map(|path| DataView {
                            view_id: *id,
                            class: "Map".into(),
                            path: path.to_string(),
                            settings: recorded_data_settings(
                                &recorded.views[id],
                                &path.to_string(),
                            ),
                        }));
                }
                "StateTimeline" | "BarChart" => {
                    layout
                        .data_views
                        .extend(members.iter().map(|path| DataView {
                            view_id: *id,
                            class: view.class_identifier.clone(),
                            path: path.to_string(),
                            settings: recorded_data_settings(
                                &recorded.views[id],
                                &path.to_string(),
                            ),
                        }));
                }
                "Dataframe" => {
                    layout
                        .data_views
                        .extend(members.iter().map(|path| DataView {
                            view_id: *id,
                            class: "Dataframe".into(),
                            path: path.to_string(),
                            settings: recorded_data_settings(
                                &recorded.views[id],
                                &path.to_string(),
                            ),
                        }));
                }
                class => {
                    layout.data_views.extend(
                        auto.data_views
                            .iter()
                            .filter(|view| view.class == class && has(&view.path))
                            .map(|view| DataView {
                                view_id: *id,
                                class: view.class.clone(),
                                path: view.path.clone(),
                                settings: recorded_data_settings(&recorded.views[id], &view.path),
                            }),
                    );
                }
            }
        }
        Ok(layout)
    }
    fn view_class(&self, id: u32) -> &str {
        if let Some(view) = self.data_views.iter().find(|view| view.view_id == id) {
            return &view.class;
        }
        if let Some(model) = &self.recorded {
            return model
                .views
                .get(&id)
                .map_or("Unknown", |view| view.wire_class.as_str());
        }
        if id == 0 {
            return "Spatial3D";
        }
        if id == self.tree_view {
            return "EntityTree";
        }
        if self.text_log_views.iter().any(|(view, _)| *view == id) {
            return "TextLog";
        }
        if self.document_views.iter().any(|(view, _)| *view == id) {
            return "TextDocument";
        }
        if self.plot_views.iter().any(|view| view.view_id == id) {
            return "TimeSeries";
        }
        "Spatial2D"
    }
    /// All source views stay in metadata. Only this bounded initial subset extracts/allocates.
    pub fn initial_subscriptions(&self) -> Result<HashSet<u32>> {
        let available = if let Some(model) = &self.recorded {
            model.active_views()?
        } else {
            self.known_views().into_iter().collect()
        };
        let mut result = HashSet::new();
        let mut available = available.into_iter().collect::<Vec<_>>();
        available.sort_by_key(|id| {
            let priority = match self.view_class(*id) {
                "Spatial3D" => 0,
                "EntityTree" => 1,
                "Spatial2D" => 2,
                "TimeSeries" => 3,
                "TextLog" => 4,
                "TextDocument" => 5,
                _ => 6,
            };
            (priority, *id)
        });
        let mut counts = BTreeMap::<&str, usize>::new();
        for id in available {
            if result.len() >= 64 {
                break;
            }
            let class = self.view_class(id);
            let limit = match class {
                "Spatial3D" => 8,
                "Spatial2D" | "TimeSeries" | "Tensor" => 32,
                "Graph" => 16,
                "Map" | "Dataframe" | "StateTimeline" | "BarChart" | "Audio" => 8,
                "TextLog" | "TextDocument" => 32,
                _ => 64,
            };
            let bucket = if class == "StateTimeline" || class == "BarChart" {
                "Categorical"
            } else if class == "TextLog" || class == "TextDocument" {
                "Text"
            } else {
                class
            };
            if counts.get(bucket).copied().unwrap_or(0) >= limit {
                continue;
            }
            if self
                .document_views
                .iter()
                .filter(|(view, _)| *view == id)
                .count()
                > 64
            {
                continue;
            }
            result.insert(id);
            *counts.entry(bucket).or_default() += 1;
        }
        self.validate_subscriptions(&result)?;
        Ok(result)
    }
    pub fn validate_subscriptions(&self, subscribed: &HashSet<u32>) -> Result<()> {
        ensure!(
            subscribed.len() <= 64,
            "Visible panel budget is64; hide a view before showing another"
        );
        let count = |class: &str| {
            subscribed
                .iter()
                .filter(|id| self.view_class(**id) == class)
                .count()
        };
        ensure!(
            count("Spatial3D") <= 8,
            "Visible Spatial3D budget is8; hide a spatial view first"
        );
        ensure!(
            count("Spatial2D") <= 32,
            "Visible image/depth/video panel budget is32"
        );
        ensure!(count("TimeSeries") <= 32, "Visible plot panel budget is32");
        ensure!(count("Tensor") <= 32, "Visible Tensor panel budget is32");
        ensure!(
            count("Dataframe") <= 8,
            "Visible Dataframe panel budget is8"
        );
        ensure!(count("Map") <= 8, "Visible Map panel budget is8");
        ensure!(count("Graph") <= 16, "Visible Graph panel budget is16");
        ensure!(count("Audio") <= 8, "Visible Audio voice budget is8");
        ensure!(
            count("StateTimeline") + count("BarChart") <= 8,
            "Visible categorical panel budget is8"
        );
        ensure!(
            count("TextLog") + count("TextDocument") <= 32,
            "Visible text panel budget is32"
        );
        ensure!(
            subscribed.iter().all(|id| self
                .document_views
                .iter()
                .filter(|(view, _)| view == id)
                .count()
                <= 64),
            "A recorded text panel exceeds64 source documents; narrow its view filter"
        );
        Ok(())
    }
    pub fn subscribed_blueprint(
        &self,
        coordinates: Value,
        entities: &[Value],
        subscribed: &HashSet<u32>,
    ) -> Value {
        let mut wire = self.blueprint(coordinates, entities);
        if let Some(views) = wire["views"].as_array_mut() {
            for view in views {
                view["visible"] = json!(
                    view["view_id"]
                        .as_u64()
                        .is_some_and(|id| subscribed.contains(&(id as u32)))
                );
            }
        }
        // Inactive inventory does not create thousands of layout children or TMP controls.
        if let Some(containers) = wire["containers"].as_array_mut() {
            for container in containers {
                if let Some(children) = container["children"].as_array_mut() {
                    children.retain(|child| {
                        child["view_id"]
                            .as_u64()
                            .is_none_or(|id| subscribed.contains(&(id as u32)))
                    });
                }
            }
        }
        let total = self.known_views().len();
        if total > subscribed.len() {
            wire["budget_notice"] = json!(format!(
                "{}of{total}views shown. Panel budgets:64 total,32 text,32 image,32 plot,8 spatial. Page view controls to replace the visible subset; all source entities remain in the browser.",
                subscribed.len()
            ));
        }
        wire
    }
    pub fn known_views(&self) -> Vec<u32> {
        if let Some(recorded) = &self.recorded {
            return recorded.views.keys().copied().collect();
        }
        let mut ids = BTreeSet::from([0, self.tree_view]);
        ids.extend(self.data_views.iter().map(|view| view.view_id));
        ids.extend(
            self.image_views
                .iter()
                .chain(&self.depth_views)
                .chain(&self.video_views)
                .map(|(id, _)| *id),
        );
        ids.extend(self.plot_views.iter().map(|view| view.view_id));
        ids.extend(self.text_log_views.iter().map(|(id, _)| *id));
        ids.extend(self.document_views.iter().map(|(id, _)| *id));
        ids.into_iter().collect()
    }
    pub fn blueprint(&self, coordinates: Value, entities: &[Value]) -> Value {
        let mut views = vec![
            json!({"view_id":0,"class":"Spatial3D","name":"Spatial scene","space_origin":"/","view_coordinates":coordinates,"entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(0)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}),
        ];
        let mut panels = Vec::new();
        let mut data_ids = BTreeSet::new();
        for view in &self.data_views {
            if !data_ids.insert(view.view_id) {
                continue;
            }
            let paths = self
                .data_views
                .iter()
                .filter(|v| v.view_id == view.view_id)
                .map(|v| v.path.clone())
                .collect::<Vec<_>>();
            views.push(json!({"view_id":view.view_id,"class":view.class,"name":if view.class=="Map"{"Geographic recording"}else{&view.path},"space_origin":"/","filter":paths,"entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(view.view_id as u64)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}));
            panels.push(json!({"view_id":view.view_id,"share":1}));
        }
        for (id, path) in &self.image_views {
            views.push(json!({"view_id":id,"class":"Spatial2D","name":path,"space_origin":path,"filter":[path],"entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(*id as u64)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}));
            panels.push(json!({"view_id":id,"share":1}));
        }
        for (id, path) in &self.depth_views {
            views.push(json!({"view_id":id,"class":"Spatial2D","name":path,"space_origin":path,"filter":[path],"presentation":"depth_panel","entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(*id as u64)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}));
            panels.push(json!({"view_id":id,"share":1}));
        }
        for (id, path) in &self.video_views {
            views.push(json!({"view_id":id,"class":"Spatial2D","name":path,"space_origin":path,"filter":[path],"presentation":"video_panel","entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(*id as u64)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}));
            panels.push(json!({"view_id":id,"share":1}));
        }
        for plot in &self.plot_views {
            views.push(json!({"view_id":plot.view_id,"class":"TimeSeries","name":plot.name,"space_origin":"/","filter":plot.paths,"units":plot.units,"entity_idx":entities.iter().filter(|e|e["view_id"].as_u64()==Some(plot.view_id as u64)).map(|e|e["entity_idx"].clone()).collect::<Vec<_>>()}));
            panels.push(json!({"view_id":plot.view_id,"share":1}));
        }
        for (id, paths) in &self.text_log_views {
            views.push(json!({"view_id":id,"class":"TextLog","name":"Recorded logs","space_origin":"/","filter":paths}));
            panels.push(json!({"view_id":id,"share":1}));
        }
        for (id, path) in &self.document_views {
            views.push(json!({"view_id":id,"class":"TextDocument","name":path,"space_origin":path,"filter":[path]}));
            panels.push(json!({"view_id":id,"share":1}));
        }
        views.push(json!({"view_id":self.tree_view,"class":"EntityTree","name":"Recorded entities","space_origin":"/"}));
        panels.push(json!({"view_id":self.tree_view,"share":1}));
        json!({"type":"blueprint","source":"auto","root_container":0,"containers":[{"container_id":0,"kind":"Horizontal","children":[{"view_id":0,"share":3},{"container_id":1,"share":2}]},{"container_id":1,"kind":"Vertical","children":panels}],"views":views})
    }
}

pub fn recorded_data_settings(view: &rerun_xr_ingest::blueprint::View, path: &str) -> Value {
    let mut settings = view.settings.as_ref().clone();
    if let Some(tensor) = view
        .entity_settings(&path.into())
        .and_then(|overrides| overrides.get("Tensor"))
    {
        settings["Tensor"] = tensor.clone();
    }
    settings["$interactive"] = json!(
        view.entity_behavior(&path.into())
            .map(|(_, hit)| hit)
            .unwrap_or(true)
    );
    for archetype in [
        "GraphNodes",
        "GraphEdges",
        "StateConfiguration",
        "BarChart",
        "VisibleTimeRanges",
        "TimeAxis",
        "PlotLegend",
        "VisualizerInstruction",
    ] {
        if let Some(value) = view
            .entity_settings(&path.into())
            .and_then(|v| v.get(archetype))
        {
            settings[archetype] = value.clone();
            if archetype == "StateConfiguration" {
                settings["$state_configuration_override"] = json!(true);
            }
            if archetype == "BarChart" {
                settings["$bar_chart_override"] = json!(true);
            }
        }
    }
    match view.categorical_instruction_settings(&path.into()) {
        Ok(Some(instruction)) => {
            for (archetype, marker) in [
                ("StateConfiguration", "$state_configuration_override"),
                ("BarChart", "$bar_chart_override"),
            ] {
                if let Some(value) = instruction.get(archetype) {
                    settings[archetype] = value.clone();
                    settings[marker] = json!(true);
                }
            }
        }
        Ok(None) => {}
        Err(error) => {
            settings[if view.class_identifier == "StateTimeline" {
                "$state_binding_error"
            } else {
                "$bar_binding_error"
            }] = json!(error.to_string());
        }
    }
    if view.class_identifier == "StateTimeline" {
        match view.state_component_binding(&path.into()) {
            Ok(Some(component)) => settings["$state_component"] = json!(component),
            Ok(None) => {}
            Err(error) => settings["$state_binding_error"] = json!(error.to_string()),
        }
    }
    settings
}

/// Source-generated ROS cards are not duplicated as ordinary document panels.
pub fn text_sources(hub: &StoreHub, store: &str) -> Result<(Vec<String>, Vec<String>)> {
    let inventory = hub.inventory();
    let recording = inventory
        .as_array()
        .context("Invalid inventory")?
        .iter()
        .find(|v| v["store_id"].as_str() == Some(store))
        .context("Unknown recording")?;
    let entities = recording["entities"]
        .as_object()
        .context("Missing entity inventory")?;
    let (mut logs, mut docs) = (vec![], vec![]);
    for (path, descriptors) in entities {
        let descriptors = descriptors
            .as_array()
            .context("Invalid component inventory")?;
        let contains = |prefix: &str| {
            descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with(prefix))
        };
        if contains("rerun.archetypes.TextLog:") {
            logs.push(path.clone());
        }
        if contains("rerun.archetypes.TextDocument:")
            && !descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.ends_with(":rerunxr.ros_source") || d.ends_with(":rerunxr.ros_marker"))
        {
            docs.push(path.clone());
        }
    }
    Ok((logs, docs))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn generic_import_columns_share_one_table_and_keep_view_id_on_growth() -> Result<()> {
        let (rec, data) =
            re_sdk::RecordingStreamBuilder::new("source_import_regression").memory()?;
        rec.set_log_time_enabled(false);
        let mut hub = StoreHub::default();
        for path in ["/data/b", "/data/c"] {
            rec.log_static(
                path,
                &re_sdk_types::AnyValues::default()
                    .with_component::<re_sdk_types::components::Scalar>("value", [1.]),
            )?;
        }
        rec.flush_blocking()?;
        for message in data.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let first = Layout::from_hub(&hub, &store)?;
        let tables = first
            .data_views
            .iter()
            .filter(|view| view.class == "Dataframe")
            .collect::<Vec<_>>();
        assert_eq!(tables.len(), 2);
        let id = tables[0].view_id;
        assert!(tables.iter().all(|view| view.view_id == id));
        rec.log_static(
            "/data/a",
            &re_sdk_types::AnyValues::default()
                .with_component::<re_sdk_types::components::Scalar>("value", [2.]),
        )?;
        rec.flush_blocking()?;
        for message in data.take() {
            hub.ingest(&message)?;
        }
        let grown = first.refreshed(&hub, &store)?;
        let tables = grown
            .data_views
            .iter()
            .filter(|view| view.class == "Dataframe")
            .collect::<Vec<_>>();
        assert_eq!(tables.len(), 3);
        assert!(tables.iter().all(|view| view.view_id == id));
        Ok(())
    }
    #[test]
    fn recorded_tensor_provider_keeps_full_settings_and_per_source_override() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::blueprint::fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let model = hub.recorded_blueprint(&store)?.unwrap();
        let mut view = model.views.values().next().unwrap().clone();
        view.settings = std::sync::Arc::new(json!({
            "TensorSliceSelection":{"width":{"dimension":2,"invert":true}},
            "TensorScalarMapping":{"colormap":"Turbo","gamma":0.75},
            "$entities":{"ViewContents/overrides/mri/t1/visualizers":{"Tensor":{"value_range":[0.0,1000.0]}}}
        }));
        let settings = recorded_data_settings(&view, "/mri/t1");
        assert_eq!(settings["Tensor"]["value_range"], json!([0.0, 1000.0]));
        assert_eq!(settings["TensorSliceSelection"]["width"]["invert"], true);
        assert!(
            recorded_data_settings(&view, "/mri/other")
                .get("Tensor")
                .is_none()
        );
        let mut plan = hub
            .recorded_view_plan(
                &store,
                "frame",
                15,
                &model.active_views()?,
                &Default::default(),
            )?
            .unwrap();
        let id = *plan.subscribed.iter().next().unwrap();
        let member = "/tensor/provider-only".to_owned();
        let planned = plan.views.get_mut(&id).unwrap();
        planned.view.wire_class = "Tensor".into();
        planned.reason = Some("unnegotiated Tensor provider".into());
        planned.members.insert(member.clone());
        assert!(plan.views[&id].reason.is_some());
        assert!(!plan.extraction_paths.contains(&member));
        plan.enable_provider("Tensor")?;
        assert!(plan.views[&id].reason.is_none());
        assert!(plan.extraction_paths.contains(&member));
        assert!(plan.enable_provider("UnimplementedMap").is_err());
        Ok(())
    }
    #[test]
    fn growing_and_reappearing_sources_keep_view_ids_and_tree() -> Result<()> {
        let make = |images: Vec<(u32, &str)>, depths: Vec<(u32, &str)>, tree| {
            let mut layout = Layout {
                data_views: vec![],
                image_views: images.into_iter().map(|(i, p)| (i, p.into())).collect(),
                depth_views: depths.into_iter().map(|(i, p)| (i, p.into())).collect(),
                video_views: vec![],
                text_log_views: vec![],
                document_views: vec![],
                plot_views: vec![PlotView {
                    view_id: tree - 1,
                    name: "/velocity".into(),
                    units: String::new(),
                    paths: vec!["/velocity/x".into()],
                }],
                tree_view: tree,
                identities: BTreeMap::new(),
                recorded: None,
                view_state: Default::default(),
            };
            layout.seed_identities();
            layout
        };
        let initial = make(vec![(1, "/z")], vec![], 3);
        let mut grown =
            make(vec![(1, "/a"), (2, "/z")], vec![(3, "/depth")], 5).reconcile_ids(&initial)?;
        assert_eq!(grown.image_views, vec![(4, "/a".into()), (1, "/z".into())]);
        assert_eq!(grown.depth_views[0].0, 5);
        assert_eq!(grown.plot_views[0].view_id, 2);
        assert_eq!(grown.tree_view, 3);
        grown.plot_views[0].paths.push("/velocity/y".into());
        let removed = make(vec![(1, "/a")], vec![], 3).reconcile_ids(&grown)?;
        assert!(!removed.known_views().contains(&1));
        assert!(!removed.known_views().contains(&5));
        let restored =
            make(vec![(1, "/a"), (2, "/z")], vec![(3, "/depth")], 5).reconcile_ids(&removed)?;
        assert_eq!(restored.image_views, grown.image_views);
        assert_eq!(restored.depth_views, grown.depth_views);
        assert_eq!(restored.tree_view, 3);
        assert_eq!(restored.known_views(), vec![0, 1, 2, 3, 4, 5]);
        Ok(())
    }
    #[test]
    fn stable_workspace_uses_recorded_scalar_groups_and_image_sources() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::images::fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let layout = Layout::from_hub(&hub, &id)?;
        assert!(!layout.image_views.is_empty());
        assert!(layout.known_views().contains(&0));
        let blueprint = layout.blueprint(json!("RDF"), &[]);
        assert_eq!(blueprint["containers"][0]["kind"], "Horizontal");
        assert_eq!(blueprint["containers"][1]["kind"], "Vertical");
        assert_eq!(Layout::from_hub(&hub, &id)?.image_views, layout.image_views);
        assert!(Layout::from_hub(&hub, "missing").is_err());
        Ok(())
    }
    #[test]
    fn many_document_sources_keep_metadata_but_bound_initial_panel_admission() -> Result<()> {
        let layout = Layout {
            tree_view: 10001,
            document_views: (1..=10000).map(|id| (id, format!("/docs/{id}"))).collect(),
            ..Default::default()
        };
        let selected = layout.initial_subscriptions()?;
        assert_eq!(selected.len(), 34);
        assert!(selected.contains(&0) && selected.contains(&10001));
        assert_eq!(
            selected
                .iter()
                .filter(|id| layout.view_class(**id) == "TextDocument")
                .count(),
            32
        );
        let wire = layout.subscribed_blueprint(json!("RDF"), &[], &selected);
        assert_eq!(wire["views"].as_array().unwrap().len(), 10002);
        assert!(wire["budget_notice"].as_str().unwrap().contains("10002"));
        assert!(
            wire["containers"]
                .as_array()
                .unwrap()
                .iter()
                .all(|container| container["children"].as_array().unwrap().len() <= 64)
        );
        let mut invalid = selected.clone();
        invalid.insert(9999);
        assert!(layout.validate_subscriptions(&invalid).is_err());
        let mut replacement = selected;
        replacement.remove(&1);
        replacement.insert(9999);
        layout.validate_subscriptions(&replacement)?;
        Ok(())
    }
}
