//! Stable, source-derived replay workspace. Membership is independent of cursor time.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::StoreHub;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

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
    Image(String),
    Depth(String),
    Video(String),
    Plot(String),
    TextLog,
    Document(String),
    Tree,
}

#[derive(Clone, Debug)]
pub struct Layout {
    pub image_views: Vec<(u32, String)>,
    pub depth_views: Vec<(u32, String)>,
    pub video_views: Vec<(u32, String)>,
    pub plot_views: Vec<PlotView>,
    pub text_log_views: Vec<(u32, Vec<String>)>,
    pub document_views: Vec<(u32, String)>,
    pub tree_view: u32,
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
        let mut images = BTreeSet::new();
        let mut depths = BTreeSet::new();
        let mut videos = BTreeSet::new();
        let mut groups: BTreeMap<String, Vec<String>> = BTreeMap::new();
        for (path, descriptors) in entities {
            let descriptors = descriptors
                .as_array()
                .context("Invalid component inventory")?;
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
        let (logs, docs) = crate::panels_session::text_sources(hub, store)?;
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
        let mut result = Self {
            text_log_views,
            document_views,
            image_views,
            depth_views,
            video_views,
            plot_views,
            tree_view: next,
            identities: BTreeMap::new(),
        };
        result.seed_identities();
        Ok(result)
    }
    fn seed_identities(&mut self) {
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
    pub fn known_views(&self) -> Vec<u32> {
        let mut ids = BTreeSet::from([0, self.tree_view]);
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

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn growing_and_reappearing_sources_keep_view_ids_and_tree() -> Result<()> {
        let make = |images: Vec<(u32, &str)>, depths: Vec<(u32, &str)>, tree| {
            let mut layout = Layout {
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
}
