//! Authenticated source selection and class-aware per-entity rate transactions.
use crate::{ClientSession, entity_rates::EntityRates};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::sync::Arc;
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Hit {
    pub kind: String,
    pub primitive_index: u32,
    pub pose_index: u32,
    pub blob_id: u64,
    pub pos: [f64; 3],
}
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Select {
    pub request_id: u64,
    pub offer_id: Option<u64>,
    pub view_id: u32,
    pub entity_idx: u32,
    pub entity_path: String,
    pub space_origin: Option<String>,
    pub sample_time: i64,
    pub hit: Option<Hit>,
    pub rate_class: Option<String>,
}
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Rate {
    pub request_id: u64,
    pub entity_idx: u32,
    pub rate_class: String,
    pub hz: Option<u32>,
}
#[derive(Clone, Debug)]
pub(crate) struct ValidatedSource {
    pub entity_idx: u32,
    pub space_origin: String,
    pub view_from_root: [f64; 12],
    pub coordinates: Option<String>,
}
/// Shared with write-back adapters: command coordinates belong to this returned
/// view origin, not to the selected source entity's own transform frame.
#[allow(dead_code)] // Shared write-back hook; validated-hit lookup below is preferred after async picking.
pub(crate) fn validate_source(
    client: &ClientSession,
    view_id: u32,
    entity_path: &str,
    expected_origin: Option<&str>,
) -> Result<ValidatedSource> {
    let parts = client.scene_parts.values();
    let id = *client
        .entities
        .get(entity_path)
        .context("Selected source entity is absent")?;
    let part = parts
        .iter()
        .find(|part| {
            part["view_id"].as_u64() == Some(u64::from(view_id))
                && part["entity_idx"].as_u64() == Some(u64::from(id))
        })
        .context("Source is absent from current view")?;
    validate_part(client, view_id, entity_path, expected_origin, part)
}
fn validate_part(
    client: &ClientSession,
    view_id: u32,
    entity_path: &str,
    expected_origin: Option<&str>,
    part: &Value,
) -> Result<ValidatedSource> {
    ensure!(
        client.visible && client.subscribed.contains(&view_id),
        "Selected view is hidden or unsubscribed"
    );
    let spatial = client
        .layout
        .as_ref()
        .and_then(|layout| layout.recorded.as_ref())
        .map_or(view_id == 0, |layout| {
            layout
                .views
                .get(&view_id)
                .is_some_and(|view| view.wire_class == "Spatial3D")
        });
    ensure!(spatial, "Hit coordinates require a Spatial3D view");
    let entity_idx = *client
        .entities
        .get(entity_path)
        .context("Selected source entity is absent")?;
    ensure!(
        part["view_id"].as_u64() == Some(u64::from(view_id))
            && part["entity_idx"].as_u64() == Some(u64::from(entity_idx))
            && part["params"]["interactive"].as_bool() != Some(false)
            && !part["params"]["categorical"]["non_interactive_sources"]
                .as_array()
                .is_some_and(|ids| ids
                    .iter()
                    .any(|id| id.as_u64() == Some(u64::from(entity_idx)))),
        "Captured source is not interactive in this view"
    );
    ensure!(
        part["params"]["canvas_invalid"].as_bool() != Some(true)
            && part["params"]["view_transform_reason"].is_null(),
        "Selected view origin is unavailable"
    );
    let origin = part["params"]["view_origin"].as_str().unwrap_or("/");
    ensure!(
        expected_origin.is_none_or(|expected| expected == origin),
        "Selection space_origin does not match recorded view"
    );
    let mut matrix = rerun_xr_ingest::pose_options::IDENTITY;
    if let Some(values) = part["params"]["view_from_root"].as_array() {
        ensure!(values.len() == 12, "Invalid selected view origin transform");
        for (out, value) in matrix.iter_mut().zip(values) {
            *out = value
                .as_f64()
                .filter(|v| v.is_finite())
                .context("Invalid selected view origin transform")?;
        }
    }
    Ok(ValidatedSource {
        entity_idx,
        space_origin: origin.to_owned(),
        view_from_root: matrix,
        coordinates: part["params"]["view_coordinates"]
            .as_str()
            .map(str::to_owned),
    })
}
impl ClientSession {
    pub(crate) fn rate_cap(&self, class: &str) -> Result<u32> {
        Ok(match class {
            "points" => self.cap,
            "depth" => self.depth_cap,
            "images" => self.image_cap,
            "meshes" => self.mesh_cap,
            "transforms" => self.transform_cap,
            "video_transcoded" => self.video_transcoded_cap,
            "splats" => self.splat.cap,
            "volumes" => self.volume.cap,
            "graphs" => self.graph.cap,
            "geo" => self.geo.cap,
            _ => anyhow::bail!("Unknown source rate class"),
        })
    }
    fn source_path(&self, id: u32) -> Result<String> {
        self.entities
            .iter()
            .find(|(_, index)| **index == id)
            .map(|(path, _)| path.clone())
            .context("Selected source identity is absent")
    }
    #[allow(dead_code)]
    pub(crate) fn validated_selection_hit(
        &self,
        request_id: u64,
        offer_id: u64,
    ) -> Result<crate::selection_offers::ValidatedHit> {
        let hit = self.selection_offers.validated(request_id, offer_id)?;
        ensure!(
            self.visible && self.subscribed.contains(&hit.view_id),
            "Validated hit view is hidden or unsubscribed"
        );
        ensure!(
            self.entities.get(&hit.entity_path) == Some(&hit.entity_idx),
            "Validated hit recording/source changed"
        );
        Ok(hit)
    }
    pub(crate) fn source_rate(&mut self, request: Rate) -> Result<Value> {
        ensure!(
            self.selection_enabled,
            "Selection/rate controls were not negotiated"
        );
        let path = self.source_path(request.entity_idx)?;
        let cap = self.rate_cap(&request.rate_class)?;
        let visible = self
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| {
                self.visible
                    && part["view_id"]
                        .as_u64()
                        .and_then(|id| u32::try_from(id).ok())
                        .is_some_and(|id| self.subscribed.contains(&id))
            })
            .collect::<Vec<_>>();
        ensure!(
            available_classes(&visible, request.entity_idx).contains(&request.rate_class),
            "Selected source has no delivered representation in that rate class"
        );
        if let Some(hz) = request.hz {
            ensure!(
                f64::from(hz) >= self.min_rate,
                "Entity rate is below negotiated minimum"
            );
        }
        self.entity_rates
            .set(&path, &request.rate_class, request.hz)?;
        Ok(
            json!({"type":"rate","request_id":request.request_id,"entity_idx":request.entity_idx,"entity_path":path,"rate_class":request.rate_class,"hz":request.hz,"effective_hz":self.entity_rates.effective(&path,&request.rate_class,cap),"class_cap":cap}),
        )
    }
    /// Cheap preflight before an independent paged inspection query. Full validation
    /// is repeated after paging so stale credentials cannot publish source values.
    pub(crate) fn validate_selection_offer(&self, request: &Select) -> Result<()> {
        ensure!(
            request
                .hit
                .as_ref()
                .is_none_or(|hit| hit.kind != "instance" || self.instance_picking),
            "Instance picking was not negotiated"
        );
        ensure!(
            self.selection_enabled && self.visible && self.subscribed.contains(&request.view_id),
            "Selection view is hidden, unsubscribed or unnegotiated"
        );
        ensure!(
            request.entity_path.len() <= 4096
                && request.entity_path == self.source_path(request.entity_idx)?,
            "Selection source identity differs"
        );
        let offered = if let Some(hit) = &request.hit {
            ensure!(
                hit.pos.iter().all(|v| v.is_finite()),
                "Selection position must be finite"
            );
            let snapshot = self.selection_offers.get(
                request
                    .offer_id
                    .context("Spatial hit requires offered-scene credential")?,
            )?;
            ensure!(
                snapshot.cursor == request.sample_time && snapshot.timeline == self.timeline,
                "Captured selection cursor/timeline differs from offer"
            );
            Some(Arc::clone(&snapshot.parts))
        } else {
            None
        };
        let current = self.scene_parts.values();
        let parts = offered.as_deref().unwrap_or(&current);
        let part = parts
            .iter()
            .find(|part| {
                contains_source(part, request.entity_idx)
                    && part["view_id"].as_u64() == Some(u64::from(request.view_id))
                    && request.hit.as_ref().is_none_or(|hit| {
                        part["blob_ids"].as_array().is_some_and(|ids| {
                            ids.iter().any(|id| id.as_u64() == Some(hit.blob_id))
                        })
                    })
            })
            .context("Source/resource is absent from selected view epoch")?;
        ensure!(
            part["params"]["interactive"].as_bool() != Some(false)
                && !part["params"]["categorical"]["non_interactive_sources"]
                    .as_array()
                    .is_some_and(|ids| ids
                        .iter()
                        .any(|id| id.as_u64() == Some(u64::from(request.entity_idx)))),
            "Recorded source is not interactive"
        );
        if let Some(hit) = &request.hit {
            validate_part(
                self,
                request.view_id,
                &request.entity_path,
                request.space_origin.as_deref(),
                part,
            )?;
            ensure!(
                u64::from(hit.primitive_index)
                    < part["pick_counts"][hit.blob_id.to_string()]
                        .as_u64()
                        .context("Offered primitive count is absent")?,
                "Primitive exceeds offered resource count"
            );
        }
        Ok(())
    }
    /// Independent inspection paging must load this selected query row, then repeat
    /// membership/offer validation before publishing. It is not a source timestamp.
    pub(crate) fn selection_query_time(&self, request: &Select) -> Result<i64> {
        self.validate_selection_offer(request)?;
        let offered = if request.hit.is_some() {
            Some(Arc::clone(
                &self
                    .selection_offers
                    .get(request.offer_id.context("Missing offered epoch")?)?
                    .parts,
            ))
        } else {
            None
        };
        let current = self.scene_parts.values();
        let parts = offered.as_deref().unwrap_or(&current);
        let part = parts
            .iter()
            .find(|part| {
                contains_source(part, request.entity_idx)
                    && part["view_id"].as_u64() == Some(u64::from(request.view_id))
                    && request.hit.as_ref().is_none_or(|hit| {
                        part["blob_ids"].as_array().is_some_and(|ids| {
                            ids.iter().any(|id| id.as_u64() == Some(hit.blob_id))
                        })
                    })
            })
            .context("Inspection source membership changed")?;
        component_query_time(part, request)
    }
    pub(crate) fn selection(
        &mut self,
        hub: &rerun_xr_ingest::StoreHub,
        request: Select,
    ) -> Result<Value> {
        let selected_query_time = self.selection_query_time(&request)?;
        ensure!(
            self.selection_enabled,
            "Selection controls were not negotiated"
        );
        ensure!(
            request.entity_path.len() <= 4096
                && request
                    .space_origin
                    .as_ref()
                    .is_none_or(|origin| origin.len() <= 4096),
            "Selection paths exceed bounds"
        );
        let path = self.source_path(request.entity_idx)?;
        ensure!(
            path == request.entity_path,
            "Selected entity path does not match identity"
        );
        ensure!(
            self.visible && self.subscribed.contains(&request.view_id),
            "Selected view is hidden or unsubscribed"
        );
        let offered = if request.hit.is_some() {
            let id = request
                .offer_id
                .context("Spatial hit requires offered-scene credential")?;
            let snapshot = self.selection_offers.get(id)?;
            ensure!(
                snapshot.cursor == request.sample_time && snapshot.timeline == self.timeline,
                "Captured selection cursor/timeline differs from offer"
            );
            Some(Arc::clone(&snapshot.parts))
        } else {
            None
        };
        let current = self.scene_parts.values();
        let parts = offered.as_deref().unwrap_or(&current);
        let part = parts
            .iter()
            .find(|part| {
                contains_source(part, request.entity_idx)
                    && part["view_id"].as_u64() == Some(u64::from(request.view_id))
                    && request.hit.as_ref().is_none_or(|hit| {
                        part["blob_ids"].as_array().is_some_and(|ids| {
                            ids.iter().any(|id| id.as_u64() == Some(hit.blob_id))
                        })
                    })
            })
            .context("Selected resource is no longer presented by this source/view")?;
        ensure!(
            part["params"]["interactive"].as_bool() != Some(false)
                && !part["params"]["categorical"]["non_interactive_sources"]
                    .as_array()
                    .is_some_and(|ids| ids
                        .iter()
                        .any(|id| id.as_u64() == Some(u64::from(request.entity_idx)))),
            "Recorded view disables interaction for this source"
        );
        let origin = part["params"]["view_origin"].as_str().unwrap_or("/");
        ensure!(
            request
                .space_origin
                .as_ref()
                .is_none_or(|expected| expected == origin),
            "Pick space_origin does not match recorded view"
        );
        let mut resolved_origin = None;
        let mut resolved_hit = serde_json::to_value(&request.hit)?;
        if let Some(hit) = &request.hit {
            ensure!(
                request.space_origin.is_some(),
                "Spatial hit requires explicit space_origin"
            );
            let identity = validate_part(
                self,
                request.view_id,
                &path,
                request.space_origin.as_deref(),
                part,
            )?;
            ensure!(
                identity.entity_idx == request.entity_idx,
                "Selected entity identity changed"
            );
            resolved_origin = Some(identity);
            ensure!(
                hit.pos.iter().all(|v| v.is_finite()),
                "Selection position must be finite"
            );
            let expected = match part["kind"].as_str().unwrap_or("") {
                "points" => "point",
                "depth" => "depth",
                "lines" | "skeleton" => "line",
                "mesh" => "mesh",
                "instances" => "instance",
                "voxel_grid" => "voxel",
                _ => "",
            };
            ensure!(
                !expected.is_empty() && expected == hit.kind,
                "Pick kind does not match delivered representation"
            );
            let count = part["pick_counts"][hit.blob_id.to_string()]
                .as_u64()
                .context("Captured resource count is absent")?;
            let blob = self.blobs.get(&hit.blob_id);
            ensure!(
                u64::from(hit.primitive_index) < count,
                "Picked primitive exceeds delivered payload"
            );
            resolved_hit["index_semantics"] =
                json!("delivered resource primitive; not an original source instance");
            if let Some(blob) = blob.filter(|frame| frame.starts_with(b"DPTH")) {
                let width = u32::from(u16::from_le_bytes(blob[24..26].try_into()?));
                let source_width = part["params"]["source_resolution"][0]
                    .as_u64()
                    .unwrap_or(u64::from(width));
                if blob[28] == 2 {
                    let tile = rerun_xr_protocol::depth::ScalarDepthTile::decode(
                        &blob[24..],
                        u16::from_le_bytes(blob[4..6].try_into()?),
                    )?;
                    if let Some(indices) = tile.source_indices {
                        let index = u64::from(indices[hit.primitive_index as usize]);
                        ensure!(source_width > 0, "Depth source resolution is absent");
                        resolved_hit["source_pixel"] =
                            json!([index % source_width, index / source_width]);
                    }
                }
                if resolved_hit["source_pixel"].is_null() {
                    let origin = part["params"]["sample_origin"].as_array();
                    let x = origin
                        .and_then(|v| v.first())
                        .and_then(Value::as_u64)
                        .unwrap_or(0);
                    let y = origin
                        .and_then(|v| v.get(1))
                        .and_then(Value::as_u64)
                        .unwrap_or(0);
                    let stride = part["params"]["sample_stride"].as_u64().unwrap_or(1);
                    resolved_hit["source_pixel"] = json!([
                        x + u64::from(hit.primitive_index % width) * stride,
                        y + u64::from(hit.primitive_index / width) * stride
                    ]);
                }
            }

            let poses = part["params"]["pose_count"]
                .as_u64()
                .unwrap_or(0)
                .max(
                    part["params"]["mesh_draws"]
                        .as_array()
                        .into_iter()
                        .flatten()
                        .filter(|draw| draw["blob_id"].as_u64() == Some(hit.blob_id))
                        .filter_map(|draw| draw["pose_count"].as_u64())
                        .max()
                        .unwrap_or(0),
                )
                .max(1);
            ensure!(
                u64::from(hit.pose_index) < poses,
                "Picked pose exceeds delivered source placements"
            );
        }
        let store = self.store.as_ref().context("No selected recording")?;
        let bounds = hub
            .timeline_info(store)?
            .into_iter()
            .find(|timeline| timeline.name == self.timeline)
            .context("Selected timeline is absent")?
            .range;
        ensure!(
            (bounds[0]..=bounds[1]).contains(&request.sample_time),
            "Selection sample is outside recording bounds"
        );
        let component_query_time = selected_query_time;
        let source = hub.selection_at(store, &self.timeline, component_query_time, &path, None)?;
        let classes = available_classes(parts, request.entity_idx);
        let class = request.rate_class.as_deref().unwrap_or_else(|| {
            if part["entity_idx"].as_u64() != Some(u64::from(request.entity_idx))
                && !matches!(
                    part["kind"].as_str(),
                    Some("geo" | "graph" | "states" | "bars")
                )
            {
                "transforms"
            } else {
                rate_class(part)
            }
        });
        ensure!(
            request.rate_class.is_none() || classes.iter().any(|allowed| allowed == class),
            "Selected source does not deliver that rate class"
        );
        let delivery = if class == "transforms" {
            part["params"]["transform_sources"]
                .as_array()
                .and_then(|sources| {
                    sources.iter().find(|source| {
                        source["entity_idx"].as_u64() == Some(u64::from(request.entity_idx))
                    })
                })
                .unwrap_or(&part["params"]["pose_delivery"])
        } else {
            &part["rate"]
        };
        let rate=self.rate_cap(class).ok().filter(|_|classes.iter().any(|allowed|allowed==class)).map(|cap|json!({"rate_class":class,"class_cap":cap,"hz":self.entity_rates.desired(&path,class),"effective_hz":self.entity_rates.effective(&path,class,cap),"source_hz":delivery["source_hz"].as_f64().unwrap_or(0.),"delivered_hz":delivery["delivered_hz"].as_f64().unwrap_or(0.).min(delivery["source_hz"].as_f64().unwrap_or(0.)),"reason":if class=="graphs"{json!("Graph rates describe the aggregate panel; each source is sampled at its own entity cap")}else if class=="geo"{json!("Geographic rates describe the aggregate panel; each source is sampled at its own entity cap")}else{part["params"]["reason"].clone()}}));
        if let Some(hit) = &request.hit {
            self.selection_offers
                .record_hit(crate::selection_offers::ValidatedHit {
                    request_id: request.request_id,
                    offer_id: request.offer_id.unwrap(),
                    entity_idx: request.entity_idx,
                    view_id: request.view_id,
                    entity_path: path.clone(),
                    space_origin: origin.to_owned(),
                    sample_time: request.sample_time,
                    pos: hit.pos,
                });
        }
        Ok(
            json!({"type":"selection","request_id":request.request_id,"offer_id":request.offer_id,"view_id":request.view_id,"entity_idx":request.entity_idx,"entity_path":path,"space_origin":origin,"timeline":self.timeline,"t":request.sample_time,"component_query_time":component_query_time,"hit":resolved_hit,"view_from_root":resolved_origin.as_ref().map(|identity|identity.view_from_root),"view_coordinates":resolved_origin.as_ref().and_then(|identity|identity.coordinates.clone()),"resolved_space_origin":resolved_origin.as_ref().map(|identity|identity.space_origin.clone()),"transform_sources":part["params"]["transform_sources"],"pose_delivery":part["params"]["pose_delivery"],"components":source["components"],"density":part["density"],"source_components":source["source_components"],"truncated":source["truncated"],"rate":rate,"rate_classes":classes}),
        )
    }
}
fn component_query_time(part: &Value, request: &Select) -> Result<i64> {
    let tree = request.rate_class.as_deref() == Some("transforms")
        || request.rate_class.is_none()
            && part["entity_idx"].as_u64() != Some(u64::from(request.entity_idx))
            && !matches!(
                part["kind"].as_str(),
                Some("geo" | "graph" | "states" | "bars")
            );
    if request.hit.is_none()
        && tree
        && let Some(clock) = part["params"]["transform_sources"]
            .as_array()
            .and_then(|sources| {
                sources.iter().find(|source| {
                    source["entity_idx"].as_u64() == Some(u64::from(request.entity_idx))
                })
            })
    {
        let time = clock["sample_time"]
            .as_i64()
            .context("Invalid delivered transform query time")?;
        ensure!(
            time <= request.sample_time,
            "Delivered transform query is newer than captured cursor"
        );
        return Ok(time);
    }
    Ok(request.sample_time)
}
pub(crate) fn available_classes(parts: &[Value], entity_idx: u32) -> Vec<String> {
    let mut classes = std::collections::BTreeSet::new();
    for part in parts
        .iter()
        .filter(|part| contains_source(part, entity_idx))
    {
        let direct = part["entity_idx"].as_u64() == Some(u64::from(entity_idx))
            || part["kind"] == "graph"
            || part["kind"] == "geo";
        if direct
            && matches!(
                part["kind"].as_str(),
                Some(
                    "points"
                        | "lines"
                        | "skeleton"
                        | "instances"
                        | "mesh"
                        | "voxel_grid"
                        | "grid_map"
                        | "image"
                        | "image_overlay"
                        | "image_overlay_panel"
                        | "tensor_panel"
                        | "depth"
                        | "depth_panel"
                        | "volume"
                        | "splats"
                        | "graph"
                        | "geo"
                )
            )
        {
            classes.insert(rate_class(part).to_owned());
        }
        if part["params"]["transform_sources"]
            .as_array()
            .is_some_and(|sources| {
                sources
                    .iter()
                    .any(|source| source["entity_idx"].as_u64() == Some(u64::from(entity_idx)))
            })
            || part["params"]["pose_delivery"].is_object()
            || part["params"]["pose_blob_id"].is_u64()
            || part["params"]["mesh_draws"]
                .as_array()
                .is_some_and(|draws| draws.iter().any(|draw| draw["pose_blob_id"].is_u64()))
        {
            classes.insert("transforms".to_owned());
        }
    }
    classes.into_iter().collect()
}
pub(crate) fn rate_class(part: &Value) -> &str {
    part["params"]["rate_class"].as_str().unwrap_or_else(|| {
        match part["kind"].as_str().unwrap_or("") {
            "depth" | "depth_panel" => "depth",
            "image" | "image_overlay" | "image_overlay_panel" => "images",
            "mesh" | "voxel_grid" | "grid_map" => "meshes",
            "lines" | "skeleton" | "instances" => "points",
            "volume" => "volumes",
            "splats" => "splats",
            "graph" => "graphs",
            _ => "points",
        }
    })
}
pub(crate) fn describe_rates(
    parts: &mut [Value],
    rates: &EntityRates,
    cap: impl Fn(&str) -> Result<u32>,
) {
    for part in parts {
        let class = rate_class(part).to_owned();
        let Some(path) = part["params"]["entity_path"].as_str().map(str::to_owned) else {
            continue;
        };
        if let Ok(class_cap) = cap(&class) {
            part["params"]["entity_rate"] = json!({"rate_class":class,"hz":rates.desired(&path,&class),"effective_hz":rates.effective(&path,&class,class_cap),"class_cap":class_cap});
        }
    }
}

fn contains_source(part: &Value, entity: u32) -> bool {
    part["entity_idx"].as_u64() == Some(u64::from(entity))
        || part["kind"] == "geo"
            && part["params"]["member_ids"]
                .as_array()
                .is_some_and(|ids| ids.iter().any(|id| id.as_u64() == Some(u64::from(entity))))
        || part["params"]["transform_sources"]
            .as_array()
            .is_some_and(|sources| {
                sources
                    .iter()
                    .any(|source| source["entity_idx"].as_u64() == Some(u64::from(entity)))
            })
        || matches!(part["kind"].as_str(), Some("states" | "bars"))
            && ["groups", "charts"].iter().any(|field| {
                part["params"]["categorical"][field]
                    .as_array()
                    .is_some_and(|items| {
                        items
                            .iter()
                            .any(|item| item["entity_idx"].as_u64() == Some(u64::from(entity)))
                    })
            })
        || part["kind"] == "graph"
            && ["nodes", "edges"].iter().any(|field| {
                part["params"]["graph"][field]
                    .as_array()
                    .is_some_and(|items| {
                        items
                            .iter()
                            .any(|item| item["entity_idx"].as_u64() == Some(u64::from(entity)))
                    })
            })
}
