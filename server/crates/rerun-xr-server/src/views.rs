//! Stable, source-derived replay workspace. Membership is independent of cursor time.
use anyhow::{Context, Result};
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
#[derive(Clone, Debug)]
pub struct Layout {
    pub image_views: Vec<(u32, String)>,
    pub depth_views: Vec<(u32, String)>,
    pub video_views: Vec<(u32, String)>,
    pub plot_views: Vec<PlotView>,
    pub tree_view: u32,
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
            if descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with("rerun.archetypes.Scalars:"))
            {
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
        Ok(Self {
            image_views,
            depth_views,
            video_views,
            plot_views,
            tree_view: next,
        })
    }
    pub fn known_views(&self) -> Vec<u32> {
        (0..=self.tree_view).collect()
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
        views.push(json!({"view_id":self.tree_view,"class":"EntityTree","name":"Recorded entities","space_origin":"/"}));
        panels.push(json!({"view_id":self.tree_view,"share":1}));
        json!({"type":"blueprint","source":"auto","root_container":0,"containers":[{"container_id":0,"kind":"Horizontal","children":[{"view_id":0,"share":3},{"container_id":1,"share":2}]},{"container_id":1,"kind":"Vertical","children":panels}],"views":views})
    }
}

#[cfg(test)]
mod tests {
    use super::*;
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
