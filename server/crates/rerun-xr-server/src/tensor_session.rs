//! Negotiated scalar tensor panels. Source candidates and aggregate admission precede conversion.
use super::*;
use rerun_xr_ingest::{
    grids::{GridRasterCandidate, allocate_raster_budget},
    tensors::{
        TensorSource,
        selection::{self, Selection},
    },
};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
pub const GPU_BYTES: usize = 16 * 1024 * 1024;
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Controls {
    #[serde(default)]
    pub selection: Selection,
    #[serde(default = "default_palette")]
    pub colormap: String,
    #[serde(default = "default_gamma")]
    pub gamma: f32,
    #[serde(default = "default_filter")]
    pub filter: String,
    pub value_range: Option<[f64; 2]>,
}
fn default_palette() -> String {
    "Viridis".into()
}
fn default_filter() -> String {
    "Nearest".into()
}
fn default_gamma() -> f32 {
    1.
}
impl Default for Controls {
    fn default() -> Self {
        Self {
            selection: Selection::default(),
            colormap: default_palette(),
            gamma: 1.,
            filter: default_filter(),
            value_range: None,
        }
    }
}
fn rows(value: Option<&Value>) -> Vec<&Value> {
    value
        .into_iter()
        .flat_map(|v| v.as_array().map_or_else(|| vec![v], |a| a.iter().collect()))
        .collect()
}
impl Controls {
    fn validate(&self) -> Result<()> {
        ensure!(
            self.gamma.is_finite() && (0.01..=100.).contains(&self.gamma),
            "Tensor gamma must be0.01..100"
        );
        ensure!(
            ["Nearest", "Linear", "Bicubic"].contains(&self.filter.as_str()),
            "Unsupported tensor filter"
        );
        ensure!(
            [
                "Grayscale",
                "Inferno",
                "Magma",
                "Plasma",
                "Turbo",
                "Viridis",
                "CyanToYellow",
                "Spectral",
                "Twilight",
                "RvizMap",
                "RvizCostmap",
                "Costmap",
            ]
            .contains(&self.colormap.as_str()),
            "Unsupported tensor colormap"
        );
        if let Some(range) = self.value_range {
            let gpu = range.map(|v| v as f32);
            ensure!(
                gpu.iter().all(|v| v.is_finite()) && gpu[0] != gpu[1],
                "Tensor range needs finite distinct f32 endpoints"
            );
        }
        Ok(())
    }
    fn recorded(settings: &Value) -> Result<Self> {
        let mut result = Self::default();
        if let Some(slice) = settings.get("TensorSliceSelection") {
            for (key, target) in [
                ("width", &mut result.selection.width),
                ("height", &mut result.selection.height),
            ] {
                if let Some(axis) = slice.get(key) {
                    *target = Some(serde_json::from_value(axis.clone())?);
                }
            }
            for row in rows(slice.get("indices")) {
                let dimension = row["dimension"]
                    .as_u64()
                    .context("Invalid recorded tensor index dimension")?
                    .try_into()?;
                let index = row["index"]
                    .as_u64()
                    .context("Invalid recorded tensor index")?;
                result.selection.indices.insert(dimension, index);
            }
            if slice.get("slider").is_some() {
                result.selection.sliders = Some(
                    rows(slice.get("slider"))
                        .into_iter()
                        .map(|row| {
                            Ok(row["dimension"]
                                .as_u64()
                                .context("Invalid recorded tensor slider")?
                                .try_into()?)
                        })
                        .collect::<Result<_>>()?,
                );
            }
        }
        if let Some(mapping) = settings.get("TensorScalarMapping") {
            if let Some(v) = mapping.get("gamma") {
                result.gamma = v.as_f64().context("Invalid recorded tensor gamma")? as f32;
            }
            if let Some(v) = mapping.get("colormap") {
                result.colormap = v.as_str().context("Invalid recorded colormap")?.into();
            }
            if let Some(v) = mapping.get("mag_filter") {
                result.filter = v.as_str().context("Invalid recorded tensor filter")?.into();
            }
        }
        if let Some(range) = settings.get("Tensor").and_then(|t| t.get("value_range")) {
            result.value_range = Some(serde_json::from_value(range.clone())?);
        }
        result.validate()?;
        Ok(result)
    }
}
#[derive(Clone, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub view_id: u32,
    pub entity_idx: u32,
    pub controls: Controls,
}
#[derive(Clone)]
pub struct Epoch {
    identity: u64,
    quota: usize,
    blob: u64,
    pixels: usize,
}
impl ClientSession {
    pub fn tensor_request(&mut self, hub: &StoreHub, request: Request) -> Result<()> {
        ensure!(self.tensor_slices, "Tensor slices were not negotiated");
        let view = self
            .layout
            .as_ref()
            .and_then(|l| {
                l.data_views
                    .iter()
                    .find(|v| v.view_id == request.view_id && v.class == "Tensor")
            })
            .context("Unknown tensor view")?;
        ensure!(
            self.entities.get(&view.path) == Some(&request.entity_idx),
            "Tensor source does not belong to view"
        );
        ensure!(
            self.subscribed.contains(&view.view_id),
            "Tensor view is hidden"
        );
        request.controls.validate()?;
        let source = rerun_xr_ingest::with_entity_rate_overrides(self.entity_rates.all(), || {
            hub.tensor_source_at(
                self.store.as_deref().context("No recording")?,
                &self.timeline,
                self.time,
                self.image_cap,
                &view.path,
                &Selection::default(),
            )
        })?
        .context("No tensor at cursor")?;
        selection::validate_request(&source.dimensions, &request.controls.selection)?;
        self.tensor_controls
            .insert((request.view_id, request.entity_idx), request.controls);
        Ok(())
    }
}
#[derive(Clone)]
pub struct Encoded {
    pub frame: Arc<Vec<u8>>,
    blob: u64,
    width: u16,
    height: u16,
    pixels: usize,
}
struct Candidate {
    view: u32,
    entity: u32,
    path: String,
    controls: Controls,
    source: TensorSource,
    identity: u64,
}
pub fn extract(
    client: &mut ClientSession,
    hub: &StoreHub,
    entities: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<()> {
    if !client.tensor_slices {
        return Ok(());
    }
    entities.retain(|e| {
        e["kind"] != "unsupported"
            || e["params"]["reason"].as_str()
                != Some("Archetype not implemented in local viewer: rerun.archetypes.Tensor")
    });
    let Some(layout) = &client.layout else {
        return Ok(());
    };
    let mut candidates = Vec::new();
    for view in &layout.data_views {
        if view.class != "Tensor" || !client.subscribed.contains(&view.view_id) {
            continue;
        }
        let idx = client.entities[&view.path];
        if client.extraction_scope.as_ref().is_some_and(|scope| {
            !scope
                .due
                .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: recorded_views::delivery_view(view.view_id),
                    entity_idx: idx,
                    class: scene_parts::Class::Images as u16,
                })
        }) {
            continue;
        }
        let controls = client
            .tensor_controls
            .get(&(recorded_views::delivery_view(view.view_id), idx))
            .cloned()
            .map(Ok)
            .unwrap_or_else(|| Controls::recorded(&view.settings));
        let prepared = (|| -> Result<Option<Candidate>> {
            let controls = controls?;
            let Some(source) = hub.tensor_source_at(
                client.store.as_deref().context("No recording")?,
                &client.timeline,
                client.time,
                client.image_cap,
                &view.path,
                &controls.selection,
            )?
            else {
                return Ok(None);
            };
            let range = controls
                .value_range
                .unwrap_or(source.value_range)
                .map(|v| v as f32);
            ensure!(
                range.iter().all(|v| v.is_finite()) && range[0] != range[1],
                "Tensor value_range needs finite distinct f32 endpoints"
            );
            let identity = blob_id(
                *b"TSLC",
                &serde_json::to_vec(&json!([view.path, source.row_id, source.selection]))?,
            );
            Ok(Some(Candidate {
                view: view.view_id,
                entity: idx,
                path: view.path.clone(),
                controls,
                source,
                identity,
            }))
        })();
        match prepared {
            Ok(Some(candidate))=>candidates.push(candidate),
            Ok(None)=>{},
            Err(error)=>entities.push(json!({"view_id":view.view_id,"entity_idx":idx,"kind":"panel_diagnostic","blob_ids":[],"params":{"entity_path":view.path,"rate_class":"images","reason":error.to_string()}})),
        }
    }
    // Pinned Tensor view explicitly diagnoses multi-entity queries rather than stacking
    // or silently choosing a source. Keep the original source identity on the card.
    let mut view_counts = BTreeMap::<u32, usize>::new();
    for c in &candidates {
        *view_counts.entry(c.view).or_default() += 1;
    }
    let mut diagnosed = BTreeSet::new();
    candidates.retain(|c|{
        let count=view_counts[&c.view];if count<=1{return true;}
        if diagnosed.insert(c.view){entities.push(json!({"view_id":c.view,"entity_idx":c.entity,"kind":"panel_diagnostic","blob_ids":[],"params":{"entity_path":c.path,"rate_class":"images","reason":format!("Can only show one tensor at a time; was given {count}. Update the recorded query to return one tensor and create additional views for the others.")}}));}false
    });
    ensure!(
        candidates.len() <= 64,
        "Too many visible Tensor presentations (64 maximum)"
    );
    let keys = candidates
        .iter()
        .map(|c| (recorded_views::delivery_view(c.view), c.entity))
        .collect::<BTreeSet<_>>();
    if client.extraction_scope.is_none() {
        client.tensor_epochs.retain(|key, _| keys.contains(key));
    }
    let mut shared = BTreeMap::new();
    for c in &candidates {
        let sw = c.source.selection.source_width;
        let sh = c.source.selection.source_height;
        let pixels = sw
            .checked_mul(sh)
            .context("Tensor source pixels overflow")?;
        shared
            .entry(c.identity.to_string())
            .or_insert(GridRasterCandidate {
                path: c.identity.to_string(),
                source_resolution: [sw.try_into()?, sh.try_into()?],
                source_pixels: pixels,
                static_data: c.source.source_sample_time.is_none(),
                requested_pixels: pixels.min(client.image_pixels).clamp(1, 921600),
            });
    }
    // Explicit retained bytes also cover static slice/control changes. Sharing is by immutable
    // sample+slice identity; independent display styles never duplicate scalar buffers.
    let mut old = BTreeMap::<u64, usize>::new();
    if client.extraction_scope.is_some() {
        for (key, epoch) in &client.tensor_epochs {
            if !keys.contains(key) {
                old.insert(epoch.blob, epoch.pixels);
            }
        }
    }
    let mut quotas = BTreeMap::new();
    for _ in 0..=candidates.len() {
        let available = (GPU_BYTES / 4)
            .checked_sub(old.values().sum())
            .context("Retained Tensor epochs exceed GPU budget")?;
        quotas = allocate_raster_budget(&shared.values().cloned().collect::<Vec<_>>(), available)?;
        let before = old.len();
        for c in &candidates {
            if let Some(epoch) = client
                .tensor_epochs
                .get(&(recorded_views::delivery_view(c.view), c.entity))
                && (epoch.identity != c.identity || epoch.quota != quotas[&c.identity.to_string()])
            {
                old.insert(epoch.blob, epoch.pixels);
            }
        }
        if old.len() == before {
            break;
        }
    }
    let mut active = BTreeSet::new();
    for c in candidates {
        let quota = quotas[&c.identity.to_string()];
        let key = (c.identity, quota);
        active.insert(key);
        let cached = if let Some(encoded) = client.tensor_encoded.get(&key) {
            encoded.clone()
        } else {
            let tile = c.source.image(quota)?;
            let pixels = usize::from(tile.width) * usize::from(tile.height);
            let payload = tile.encode(1)?;
            let id = blob_id(*b"IMG ", &payload);
            let frame = Header {
                fourcc: *b"IMG ",
                minor: 1,
                flags: 0,
                blob_id: id,
                entity_idx: c.entity,
                payload_len: payload.len().try_into()?,
            }
            .encode(&payload)?;
            let cached = Encoded {
                frame: Arc::new(frame),
                blob: id,
                width: tile.width,
                height: tile.height,
                pixels,
            };
            client.tensor_encoded.insert(key, cached.clone());
            cached
        };
        let Encoded {
            blob: id,
            width,
            height,
            pixels,
            ..
        } = cached;
        blobs
            .entry(id)
            .or_insert_with(|| cached.frame.as_ref().clone().into());
        client.tensor_epochs.insert(
            (recorded_views::delivery_view(c.view), c.entity),
            Epoch {
                identity: c.identity,
                quota,
                blob: id,
                pixels,
            },
        );
        let source_pixels = c.source.selection.source_width * c.source.selection.source_height;
        if pixels < source_pixels || c.source.delivered_hz < c.source.source_hz {
            decimated.push(c.entity);
        }
        let range = c.controls.value_range.unwrap_or(c.source.value_range);
        entities.push(json!({"view_id":c.view,"entity_idx":c.entity,"kind":"tensor_panel","blob_ids":[id],"params":{"entity_path":c.path,"rate_class":"images","dimensions":c.source.dimensions,"selection":c.source.selection,"value_range":range,"value_range_override":c.controls.value_range,"colormap":c.controls.colormap,"gamma":c.controls.gamma,"filter":c.controls.filter,"width":width,"height":height,"source_dtype":c.source.source_dtype,"source_sample_row_id":c.source.row_id,"sample_time":c.source.sample_time,"source_sample_time":c.source.source_sample_time,"static_data":c.source.source_sample_time.is_none(),"density_method":if pixels<source_pixels{"finite fractional-area scalar mean"}else{"source scalar slice"}},"rate":{"source_hz":c.source.source_hz,"delivered_hz":c.source.delivered_hz},"density":{"source":source_pixels,"delivered":pixels,"unit":"pixels"}}));
    }
    let mut bytes = client
        .tensor_encoded
        .iter()
        .filter(|(k, _)| active.contains(k))
        .map(|(_, v)| v.frame.len())
        .sum::<usize>();
    client.tensor_encoded.retain(|key, value| {
        if active.contains(key) {
            true
        } else if bytes + value.frame.len() <= 32 * 1024 * 1024 {
            bytes += value.frame.len();
            true
        } else {
            false
        }
    });
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn actual_tagged_request_preserves_nonempty_numeric_dimension_keys() -> Result<()> {
        let request: super::super::Request = serde_json::from_value(
            json!({"type":"tensor_slice_request","view_id":1,"entity_idx":7,"controls":{"selection":{"width":{"dimension":2},"height":{"dimension":1},"indices":{"0":3}},"value_range":null}}),
        )?;
        let super::super::Request::TensorSlice(request) = request else {
            panic!("wrong request");
        };
        assert_eq!(request.controls.selection.indices[&0], 3);
        for indices in [
            json!({"01":0}),
            json!({"-1":0}),
            json!({"32":0}),
            json!({"0":-1}),
        ] {
            assert!(serde_json::from_value::<super::super::Request>(json!({"type":"tensor_slice_request","view_id":1,"entity_idx":7,"controls":{"selection":{"indices":indices}}})).is_err());
        }
        Ok(())
    }
    #[test]
    fn recorded_selection_and_strict_user_controls() -> Result<()> {
        let controls = Controls::recorded(
            &json!({"TensorSliceSelection":{"width":{"dimension":2,"invert":true},"height":{"dimension":1,"invert":false},"indices":{"dimension":0,"index":3},"slider":{"dimension":0}},"TensorScalarMapping":{"mag_filter":"Linear","colormap":"Turbo","gamma":0.75},"Tensor":{"value_range":[0.,1000.]}}),
        )?;
        assert_eq!(controls.selection.indices[&0], 3);
        assert_eq!(controls.selection.sliders, Some(vec![0]));
        assert_eq!(controls.colormap, "Turbo");
        assert_eq!(controls.value_range, Some([0., 1000.]));
        for bad in [
            json!({"gamma":0}),
            json!({"colormap":"invented"}),
            json!({"filter":"trilinear"}),
            json!({"value_range":[1.,1.]}),
        ] {
            let mut raw = serde_json::to_value(Controls::default())?;
            for (k, v) in bad.as_object().unwrap() {
                raw[k] = v.clone();
            }
            let controls: Controls = serde_json::from_value(raw)?;
            assert!(controls.validate().is_err());
        }
        Ok(())
    }
    #[test]
    fn explicit_range_override_can_recover_invalid_recorded_scalar_range() -> Result<()> {
        use re_sdk_types::{
            archetypes as a,
            encodings::{TensorBuffer, TensorData},
        };
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("tensor_range_override").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
        rec.log(
            "v",
            &a::Tensor::new(TensorData::new(
                vec![2, 2],
                TensorBuffer::F32(vec![0., 1., 2., 3.].into()),
            ))
            .with_value_range([1., 1.]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession {
            multi_view: true,
            tensor_slices: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "capture".into();
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
        assert!(
            scene["entities"]
                .as_array()
                .unwrap()
                .iter()
                .any(|e| e["kind"] == "panel_diagnostic")
        );
        let view = &client.layout.as_ref().unwrap().data_views[0];
        let request = Request {
            view_id: view.view_id,
            entity_idx: client.entities[&view.path],
            controls: Controls {
                value_range: Some([0., 3.]),
                ..Default::default()
            },
        };
        client.tensor_request(&hub, request)?;
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
        let tensor = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["kind"] == "tensor_panel")
            .unwrap();
        assert_eq!(tensor["params"]["value_range_override"], json!([0., 3.]));
        assert_eq!(tensor["params"]["value_range"], json!([0., 3.]));
        Ok(())
    }
    #[test]
    fn actual_sdk_tensor_views_share_samples_and_seeks_controls_clears_are_atomic() -> Result<()> {
        use re_sdk_types::{
            archetypes as a,
            encodings::{TensorBuffer, TensorData},
        };
        use rerun_xr_ingest::tensors::selection::Axis;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("tensor_panels").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        for (time, offset) in [(0, 0.), (100_000_000, 100.), (300_000_000, 200.)] {
            rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(time));
            rec.log(
                "tensor",
                &a::Tensor::new(TensorData::new(
                    vec![2, 3, 4],
                    TensorBuffer::F32(
                        (0..24)
                            .map(|v| v as f32 + offset)
                            .collect::<Vec<_>>()
                            .into(),
                    ),
                ))
                .with_value_range([0., 300.]),
            )?;
        }
        rec.set_time(
            "capture",
            re_log_types::TimeCell::from_duration_nanos(200_000_000),
        );
        rec.log("tensor", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession {
            multi_view: true,
            tensor_slices: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "capture".into();
        client.time = 0;
        let first = client.layout.as_ref().unwrap().data_views[0].clone();
        let mut second = first.clone();
        second.view_id = 999;
        client.layout.as_mut().unwrap().data_views.push(second);
        client.subscribed.insert(999);
        let idx = client.entities[&first.path];
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
        let tensors = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|e| e["kind"] == "tensor_panel")
            .collect::<Vec<_>>();
        assert_eq!(tensors.len(), 2);
        assert_eq!(tensors[0]["entity_idx"], tensors[1]["entity_idx"]);
        assert_eq!(tensors[0]["blob_ids"], tensors[1]["blob_ids"]);
        assert!(!scene["entities"].as_array().unwrap().iter().any(|e| {
            e["params"]["reason"]
                .as_str()
                .is_some_and(|s| s.contains("not implemented") && s.contains("Tensor"))
        }));
        let controls = Controls {
            selection: Selection {
                width: Some(Axis {
                    dimension: 2,
                    invert: false,
                }),
                height: Some(Axis {
                    dimension: 1,
                    invert: false,
                }),
                indices: [(0, 0)].into(),
                sliders: None,
            },
            ..Default::default()
        };
        client.tensor_request(
            &hub,
            Request {
                view_id: first.view_id,
                entity_idx: idx,
                controls: controls.clone(),
            },
        )?;
        let mut identities = Vec::new();
        for time in [0, 100_000_000, 300_000_000, 100_000_000, 0] {
            client.time = time;
            let frames = client.scene(&mut hub)?;
            let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
            let entity = scene["entities"]
                .as_array()
                .unwrap()
                .iter()
                .find(|e| e["view_id"] == first.view_id)
                .unwrap();
            let id = entity["blob_ids"][0].as_u64().unwrap();
            let bytes = &client.blobs[&id];
            let tile = rerun_xr_protocol::scalar_images::ScalarImage::decode(&bytes[24..], 1)?;
            assert_eq!((tile.width, tile.height), (4, 3));
            let expected = match time {
                0 => 0.,
                100_000_000 => 100.,
                _ => 200.,
            };
            assert_eq!(f32::from_le_bytes(tile.values[..4].try_into()?), expected);
            identities.push(id);
        }
        assert_eq!(identities[0], identities[4]);
        assert_eq!(identities[1], identities[3]);
        let accepted = Arc::clone(&client.blobs);
        let mut candidate = client.clone();
        let mut invalid = controls.clone();
        invalid.selection.indices.insert(0, 2);
        assert!(
            candidate
                .tensor_request(
                    &hub,
                    Request {
                        view_id: first.view_id,
                        entity_idx: idx,
                        controls: invalid
                    }
                )
                .is_err()
        );
        assert!(Arc::ptr_eq(&accepted, &client.blobs));
        let mut style = controls;
        style.gamma = 2.;
        style.colormap = "Turbo".into();
        client.tensor_request(
            &hub,
            Request {
                view_id: first.view_id,
                entity_idx: idx,
                controls: style,
            },
        )?;
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
        let entity = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["view_id"] == first.view_id)
            .unwrap();
        assert_eq!(entity["blob_ids"][0].as_u64(), Some(identities[0]));
        client.time = 250_000_000;
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|f| f["type"] == "scene").unwrap();
        assert!(
            !scene["entities"]
                .as_array()
                .unwrap()
                .iter()
                .any(|e| e["kind"] == "tensor_panel")
        );
        client.subscribed.clear();
        client.time = 0;
        let mut entities = Vec::new();
        let mut blobs = crate::shared_blob::BlobMap::new();
        extract(&mut client, &hub, &mut entities, &mut blobs, &mut vec![])?;
        assert!(blobs.is_empty() && entities.is_empty());
        Ok(())
    }
}
