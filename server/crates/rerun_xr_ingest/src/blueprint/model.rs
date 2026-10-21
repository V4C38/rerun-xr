use anyhow::{Result, ensure};
use re_entity_db::EntityDb;
use re_log_types::{EntityPath, ResolvedEntityPathFilter, StoreId};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum ContainerKind {
    Horizontal,
    Vertical,
    Grid,
    Tabs,
}
impl ContainerKind {
    pub fn name(self) -> &'static str {
        match self {
            Self::Horizontal => "Horizontal",
            Self::Vertical => "Vertical",
            Self::Grid => "Grid",
            Self::Tabs => "Tabs",
        }
    }
}
#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
pub enum Content {
    View(u32),
    Container(u32),
}
#[derive(Clone, Debug)]
pub struct Container {
    pub id: u32,
    pub source_uuid: String,
    pub name: String,
    pub kind: ContainerKind,
    pub children: Vec<Content>,
    pub col_shares: Vec<f64>,
    pub row_shares: Vec<f64>,
    pub grid_columns: Option<usize>,
    pub active_tab: usize,
    pub visible: bool,
}
#[derive(Clone, Debug)]
pub struct View {
    pub id: u32,
    pub source_uuid: String,
    pub class_identifier: String,
    pub wire_class: String,
    pub name: String,
    pub origin: EntityPath,
    pub queries: Vec<String>,
    pub filter: ResolvedEntityPathFilter,
    pub visible: bool,
    pub titlebar: bool,
    pub settings: std::sync::Arc<Value>,
    pub reason: Option<String>,
}
#[derive(Clone, Debug)]
pub struct RecordedBlueprint {
    pub store_id: StoreId,
    pub application_id: String,
    pub root: u32,
    pub containers: BTreeMap<u32, Container>,
    pub views: BTreeMap<u32, View>,
    pub maximized: Option<u32>,
    pub raw: std::sync::Arc<Value>,
    pub estimated_heap_bytes: u64,
    pub diagnostics: Vec<String>,
    pub auto_layout: bool,
    pub auto_views: bool,
}
impl RecordedBlueprint {
    pub fn active_views(&self) -> Result<BTreeSet<u32>> {
        if let Some(id) = self.maximized {
            return Ok(self
                .views
                .get(&id)
                .filter(|v| v.visible)
                .map(|_| [id].into_iter().collect())
                .unwrap_or_default());
        }
        fn walk(
            model: &RecordedBlueprint,
            id: u32,
            ancestors: &mut BTreeSet<u32>,
            output: &mut BTreeSet<u32>,
        ) -> Result<()> {
            ensure!(ancestors.insert(id), "Blueprint container cycle");
            let container = &model.containers[&id];
            if container.visible {
                for (i, child) in container.children.iter().enumerate() {
                    if container.kind == ContainerKind::Tabs && i != container.active_tab {
                        continue;
                    }
                    let share = match container.kind {
                        ContainerKind::Horizontal => container.col_shares.get(i),
                        ContainerKind::Vertical => container.row_shares.get(i),
                        _ => None,
                    };
                    if share == Some(&0.) {
                        continue;
                    }
                    if container.kind == ContainerKind::Grid {
                        let columns = container.grid_columns.unwrap_or_else(|| {
                            (container.children.len() as f64).sqrt().ceil().max(1.) as usize
                        });
                        if container.col_shares.get(i % columns) == Some(&0.)
                            || container.row_shares.get(i / columns) == Some(&0.)
                        {
                            continue;
                        }
                    }
                    match child {
                        Content::View(id) => {
                            if model.views[id].visible {
                                output.insert(*id);
                            }
                        }
                        Content::Container(id) => walk(model, *id, ancestors, output)?,
                    }
                }
            }
            ancestors.remove(&id);
            Ok(())
        }
        let mut output = BTreeSet::new();
        walk(self, self.root, &mut BTreeSet::new(), &mut output)?;
        Ok(output)
    }
    /// Membership depends on source schema/filter/class, not whether a temporal row exists at the cursor.
    pub fn memberships(
        &self,
        recording: &EntityDb,
        visible_only: bool,
    ) -> Result<BTreeMap<u32, BTreeSet<EntityPath>>> {
        let active = self.active_views()?;
        let mut source = BTreeMap::<EntityPath, BTreeSet<String>>::new();
        for (path, column) in recording
            .storage_engine()
            .store()
            .schema()
            .all_column_metadata()
        {
            // Explicit component mappings can target raw-only entities without a
            // standard archetype; schema membership must not silently discard them.
            let archetypes = source.entry(path.clone()).or_default();
            if let Some(archetype) = column.descriptor.archetype {
                archetypes.insert(archetype.to_string());
                ensure!(
                    source.len() <= 65536,
                    "Blueprint membership source inventory exceeds bound"
                );
            }
        }
        ensure!(
            source.len() <= 65536,
            "Blueprint membership source inventory exceeds bound"
        );
        Ok(self
            .views
            .iter()
            .filter(|(id, _)| !visible_only || active.contains(id))
            .map(|(id, view)| {
                (
                    *id,
                    source
                        .iter()
                        .filter(|(path, archetypes)| {
                            view.filter.matches(path)
                                && (matches_class(&view.class_identifier, archetypes)
                                    || (view.class_identifier == "StateTimeline"
                                        && view.has_state_visualizer(path))
                                    || (view.class_identifier == "BarChart"
                                        && view.has_bar_visualizer(path)))
                        })
                        .map(|(path, _)| path.clone())
                        .collect(),
                )
            })
            .collect())
    }
    pub fn wire(
        &self,
        memberships: &BTreeMap<u32, BTreeSet<EntityPath>>,
        ids: &BTreeMap<EntityPath, u32>,
    ) -> Result<Value> {
        let containers:Vec<_>=self.containers.values().map(|c|{
   let children:Vec<_>=c.children.iter().enumerate().map(|(i,child)|{let share=match c.kind{ContainerKind::Horizontal=>c.col_shares.get(i),ContainerKind::Vertical=>c.row_shares.get(i),_=>None}.copied().unwrap_or(1.);match child{Content::View(id)=>json!({"view_id":id,"share":share}),Content::Container(id)=>json!({"container_id":id,"share":share})}}).collect();
   json!({"container_id":c.id,"source_uuid":c.source_uuid,"name":c.name,"kind":c.kind.name(),"children":children,"col_shares":if c.col_shares.is_empty(){None}else{Some(&c.col_shares)},"row_shares":if c.row_shares.is_empty(){None}else{Some(&c.row_shares)},"grid_columns":c.grid_columns,"active_tab":c.active_tab,"visible":c.visible})
  }).collect();
        let views:Vec<_>=self.views.values().map(|v|json!({"view_id":v.id,"source_uuid":v.source_uuid,"class":v.wire_class,"class_identifier":v.class_identifier,"name":v.name,"space_origin":v.origin.to_string(),"filter":v.queries,"entity_idx":memberships.get(&v.id).into_iter().flatten().filter_map(|p|ids.get(p)).collect::<Vec<_>>(),"visible":v.visible,"titlebar":v.titlebar,"settings":v.settings.as_ref(),"background":v.settings.get("Background"),"line_grid":v.settings.get("LineGrid3D"),"visible_time_ranges":v.settings.get("VisibleTimeRanges"),"reason":v.reason})).collect();
        let result = json!({"type":"blueprint","source":"recording","source_store_id":self.store_id.to_string(),"application_id":self.application_id,"root_container":self.root,"containers":containers,"views":views,"maximized_view":self.maximized,"auto_layout":self.auto_layout,"auto_views":self.auto_views,"diagnostics":self.diagnostics});
        ensure!(
            serde_json::to_vec(&result)?.len() <= 4 * 1024 * 1024,
            "Blueprint control exceeds4MiB budget"
        );
        Ok(result)
    }
}
fn matches_class(class: &str, archetypes: &BTreeSet<String>) -> bool {
    let names: &[&str] = match class {
        "3D" | "Spatial3D" => &[
            "Points3D",
            "LineStrips3D",
            "Arrows3D",
            "Boxes3D",
            "Ellipsoids3D",
            "Cylinders3D",
            "Capsules3D",
            "Mesh3D",
            "Asset3D",
            "Pinhole",
            "DepthImage",
            "EncodedDepthImage",
            "Image",
            "EncodedImage",
            "SegmentationImage",
            "VideoStream",
            "VideoFrameReference",
            "TransformAxes3D",
            "GridMap",
            "VoxelGridMap",
            "InstancePoses3D",
            "Volume3D",
            "GaussianSplats3D",
        ],
        "2D" | "Spatial2D" => &[
            "Image",
            "EncodedImage",
            "SegmentationImage",
            "DepthImage",
            "EncodedDepthImage",
            "VideoStream",
            "VideoFrameReference",
            "Points2D",
            "Boxes2D",
            "LineStrips2D",
            "Arrows2D",
            "Ellipses2D",
            "Pinhole",
        ],
        "TimeSeries" => &["Scalars", "SeriesLines", "SeriesPoints", "Measurements"],
        "TextLog" => &["TextLog"],
        "TextDocument" => &["TextDocument"],
        "Tensor" => &["Tensor"],
        "BarChart" => &["BarChart"],
        "Graph" => &["GraphNodes", "GraphEdges"],
        "Map" => &["GeoPoints", "GeoLineStrings"],
        "Audio" => &["AssetAudio"],
        "StateTimeline" => &["StateChange"],
        "Dataframe" => return true,
        _ => return true,
    };
    archetypes.iter().any(|a| {
        names
            .iter()
            .any(|name| a == &format!("rerun.archetypes.{name}"))
    })
}

/// Normalized top-left-origin layout. Hidden and inactive views have no rectangle.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct LayoutRect {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}
impl RecordedBlueprint {
    pub fn layout(&self) -> Result<BTreeMap<u32, LayoutRect>> {
        let mut output = BTreeMap::new();
        let full = LayoutRect {
            x: 0.,
            y: 0.,
            width: 1.,
            height: 1.,
        };
        if let Some(id) = self.maximized {
            if self.views[&id].visible {
                output.insert(id, full);
            }
            return Ok(output);
        }
        fn portions(shares: &[f64], count: usize) -> Vec<(f64, f64)> {
            let total: f64 = (0..count)
                .map(|i| shares.get(i).copied().unwrap_or(1.))
                .sum();
            let mut before = 0.;
            (0..count)
                .map(|i| {
                    let length = shares.get(i).copied().unwrap_or(1.) / total;
                    let result = (before, length);
                    before += length;
                    result
                })
                .collect()
        }
        fn child(
            model: &RecordedBlueprint,
            content: Content,
            rect: LayoutRect,
            out: &mut BTreeMap<u32, LayoutRect>,
            depth: usize,
        ) -> Result<()> {
            if rect.width <= 0. || rect.height <= 0. {
                return Ok(());
            }
            match content {
                Content::View(id) => {
                    if model.views[&id].visible {
                        out.insert(id, rect);
                    }
                }
                Content::Container(id) => walk(model, id, rect, out, depth + 1)?,
            }
            Ok(())
        }
        fn walk(
            model: &RecordedBlueprint,
            id: u32,
            rect: LayoutRect,
            out: &mut BTreeMap<u32, LayoutRect>,
            depth: usize,
        ) -> Result<()> {
            ensure!(depth <= 128, "Blueprint layout nesting exceeds bound");
            let c = &model.containers[&id];
            if !c.visible || c.children.is_empty() {
                return Ok(());
            }
            match c.kind {
                ContainerKind::Tabs => child(model, c.children[c.active_tab], rect, out, depth)?,
                ContainerKind::Horizontal | ContainerKind::Vertical => {
                    let horizontal = c.kind == ContainerKind::Horizontal;
                    let shares = if horizontal {
                        &c.col_shares
                    } else {
                        &c.row_shares
                    };
                    for (content, (start, length)) in
                        c.children.iter().zip(portions(shares, c.children.len()))
                    {
                        let r = if horizontal {
                            LayoutRect {
                                x: rect.x + start * rect.width,
                                width: length * rect.width,
                                ..rect
                            }
                        } else {
                            LayoutRect {
                                y: rect.y + start * rect.height,
                                height: length * rect.height,
                                ..rect
                            }
                        };
                        child(model, *content, r, out, depth)?;
                    }
                }
                ContainerKind::Grid => {
                    let columns = c.grid_columns.unwrap_or_else(|| {
                        (c.children.len() as f64).sqrt().ceil().max(1.) as usize
                    });
                    let cols = portions(&c.col_shares, columns);
                    let rows = portions(&c.row_shares, c.children.len().div_ceil(columns));
                    for (i, content) in c.children.iter().enumerate() {
                        let (x, width) = cols[i % columns];
                        let (y, height) = rows[i / columns];
                        child(
                            model,
                            *content,
                            LayoutRect {
                                x: rect.x + x * rect.width,
                                y: rect.y + y * rect.height,
                                width: width * rect.width,
                                height: height * rect.height,
                            },
                            out,
                            depth,
                        )?;
                    }
                }
            }
            Ok(())
        }
        walk(self, self.root, full, &mut output, 0)?;
        Ok(output)
    }
}

#[cfg(test)]
mod default_shares_wire_tests {
    use super::*;
    #[test]
    fn missing_recorded_shares_remain_optional_and_authored_shares_stay_exact() -> Result<()> {
        let mut hub = crate::StoreHub::default();
        for message in crate::blueprint::mapping_fixture::messages()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|c| c.recording)
            .unwrap()
            .store_id;
        let model = hub.recorded_blueprint(&store)?.unwrap();
        let mut model = (*model).clone();
        let root = model.containers.get_mut(&model.root).unwrap();
        assert!(!root.children.is_empty());
        root.kind = ContainerKind::Horizontal;
        root.col_shares.clear();
        root.row_shares.clear();
        let wire = model.wire(&BTreeMap::new(), &BTreeMap::new())?;
        let c = wire["containers"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["container_id"] == model.root)
            .unwrap();
        assert!(c["col_shares"].is_null() && c["row_shares"].is_null());
        let shares = (0..model.containers[&model.root].children.len())
            .map(|i| (i + 1) as f64)
            .collect::<Vec<_>>();
        model.containers.get_mut(&model.root).unwrap().col_shares = shares.clone();
        let wire = model.wire(&BTreeMap::new(), &BTreeMap::new())?;
        let c = wire["containers"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["container_id"] == model.root)
            .unwrap();
        assert_eq!(c["col_shares"], json!(shares));
        Ok(())
    }
}
