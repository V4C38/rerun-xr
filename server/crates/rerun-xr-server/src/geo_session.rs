//! Source features and viewport metadata are independent of asynchronous tile delivery.
//! Full feature JSON is sent only when its immutable revision changes, never at scene tick rate.
use super::*;
use rerun_xr_geo::{projection::Viewport, tiles::Provider};
use rerun_xr_ingest::geo::{Feature, Member};
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};
pub const MAX_VIEWS: usize = 8;
pub const MAX_JSON: usize = 2 * 1024 * 1024;
#[derive(Clone, Deserialize, Debug)]
pub struct Request {
    pub view_id: u32,
    pub center: [f64; 2],
    pub zoom: f64,
    #[serde(default)]
    pub request_id: u64,
    #[serde(default)]
    pub reset: bool,
}
#[derive(Clone, Debug)]
pub struct Control {
    pub viewport: Viewport,
    pub id: u64,
}
#[derive(Clone, Default)]
pub struct Background {
    pub effective: Option<String>,
    pub attribution: Option<String>,
    pub unavailable: Option<String>,
    pub mapbox: bool,
}
#[derive(Clone, Serialize)]
pub struct Tile {
    pub z: u8,
    pub x: u32,
    pub y: u32,
    pub wrap: i32,
    pub blob_id: u64,
}
#[derive(Clone, Serialize)]
pub struct Payload {
    #[serde(rename = "type")]
    pub type_: &'static str,
    pub version: u8,
    pub view_id: u32,
    pub source_store_id: String,
    pub timeline: String,
    pub feature_revision: u64,
    pub viewport_revision: u64,
    pub control_id: u64,
    pub center: [f64; 2],
    pub zoom: f64,
    pub default_center: [f64; 2],
    pub default_zoom: f64,
    pub requested_provider: Provider,
    pub provider: String,
    pub provider_reason: Option<String>,
    pub source_reason: Option<String>,
    pub attribution: String,
    pub tiles: Vec<Tile>,
    pub features: Arc<Vec<Feature>>,
    pub mercator_clamped: usize,
    pub longitude_wrapped: usize,
}
impl Payload {
    pub fn viewport(&self) -> Result<Viewport> {
        Viewport::checked(self.center, self.zoom)
    }
    pub fn tile_key(&self) -> Result<String> {
        // Tile workers depend on physical XYZ placements, not fractional pan or
        // source epochs. Keep an in-flight request alive while those placements
        // remain needed during continuous source motion or pointer updates.
        Ok(serde_json::to_string(&(
            self.source_store_id.as_str(),
            self.requested_provider,
            self.viewport()?.tiles()?,
        ))?)
    }
    fn refresh(&mut self) -> Result<()> {
        self.viewport_revision = rerun_xr_protocol::blob_id(
            *b"GMAP",
            &serde_json::to_vec(
                &json!({"feature_revision":self.feature_revision,"control_id":self.control_id,"center":self.center,"zoom":self.zoom,"provider":self.provider,"provider_reason":self.provider_reason,"source_reason":self.source_reason,"attribution":self.attribution,"tiles":self.tiles}),
            )?,
        );
        Ok(())
    }
    pub fn required(&self) -> BTreeSet<u64> {
        self.tiles.iter().map(|t| t.blob_id).collect()
    }
}
#[derive(Clone)]
pub struct State {
    pub enabled: bool,
    pub cap: u32,
    pub pixel_limit: usize,
    pub background: Background,
    pub controls: BTreeMap<u32, Control>,
    pub payloads: BTreeMap<u32, Arc<Payload>>,
    pub encoded: BTreeMap<u64, geo_tiles::Encoded>,
    sent: BTreeMap<u32, (u64, u64)>,
    membership: Arc<()>,
}
impl Default for State {
    fn default() -> Self {
        Self {
            enabled: false,
            cap: 5,
            pixel_limit: 4 * 1024 * 1024,
            background: Background::default(),
            controls: BTreeMap::new(),
            payloads: BTreeMap::new(),
            sent: BTreeMap::new(),
            membership: Arc::new(()),
            encoded: BTreeMap::new(),
        }
    }
}
impl State {
    pub fn encoded_pixels(&self) -> usize {
        self.encoded.values().map(|v| v.pixels).sum()
    }
    pub fn prune_resources(&mut self) {
        let ids = self
            .payloads
            .values()
            .flat_map(|p| p.required())
            .collect::<BTreeSet<_>>();
        self.encoded.retain(|id, _| ids.contains(id));
    }
    pub fn clear(&mut self) {
        self.membership = Arc::new(());
        self.controls.clear();
        self.payloads.clear();
        self.sent.clear();
        self.encoded.clear();
    }
    pub fn estimated_bytes(&self) -> u64 {
        self.payloads
            .values()
            .map(|p| {
                p.features
                    .iter()
                    .map(|f| 128 + f.latlon.len() * 16 + f.source_row_id.len())
                    .sum::<usize>() as u64
            })
            .sum()
    }
    /// Subscription ACKs retire client source arrays before a later scene can publish.
    /// A new generation prevents an older committed delivery from reviving that ACK.
    pub fn retain_views(&mut self, subscribed: &HashSet<u32>, changed: bool) {
        if changed {
            self.membership = Arc::new(());
            self.sent.clear();
        }
        self.payloads.retain(|view, _| subscribed.contains(view));
        self.sent.retain(|view, _| subscribed.contains(view));
        self.prune_resources();
    }
    /// Refresh only completed delivery state. Queued user caps, negotiated flags,
    /// quota and membership generation remain owned by the desired candidate.
    pub fn inherit_delivery(&mut self, previous: &State, subscribed: &HashSet<u32>) {
        let same_membership = Arc::ptr_eq(&self.membership, &previous.membership);
        self.payloads = previous.payloads.clone();
        self.encoded = previous.encoded.clone();
        self.controls = previous.controls.clone();
        self.sent = if same_membership {
            previous.sent.clone()
        } else {
            BTreeMap::new()
        };
        self.retain_views(subscribed, false);
    }
    pub fn reset_outbound(&mut self) {
        self.sent.clear();
    }
    pub fn messages(&mut self) -> Result<Vec<Value>> {
        let mut messages = Vec::new();
        for (view, payload) in &self.payloads {
            let revision = (payload.feature_revision, payload.viewport_revision);
            if self.sent.get(view) == Some(&revision) {
                continue;
            }
            let mut value = serde_json::to_value(&**payload)?;
            if self.sent.get(view).is_some_and(|old| old.0 == revision.0) {
                value
                    .as_object_mut()
                    .context("Invalid geo message")?
                    .remove("features");
            }
            messages.push(value);
            self.sent.insert(*view, revision);
        }
        Ok(messages)
    }
    pub fn request(&mut self, request: &Request, subscribed: &HashSet<u32>) -> Result<Vec<Value>> {
        ensure!(
            self.enabled && subscribed.contains(&request.view_id),
            "Map view is hidden or geo_maps was not negotiated"
        );
        let old = self
            .payloads
            .get(&request.view_id)
            .context("Map view has no committed source snapshot")?;
        let viewport = if request.reset {
            Viewport::checked(old.default_center, old.default_zoom)?
        } else {
            Viewport::checked(request.center, request.zoom)?
        };
        viewport.tiles()?;
        let evict = if !request.reset
            && !self.controls.contains_key(&request.view_id)
            && self.controls.len() >= 64
        {
            self.controls
                .iter()
                .filter(|(id, _)| !self.payloads.contains_key(id))
                .min_by_key(|(_, control)| control.id)
                .map(|(id, _)| *id)
        } else {
            None
        };
        ensure!(
            request.reset
                || self.controls.contains_key(&request.view_id)
                || self.controls.len() < 64
                || evict.is_some(),
            "Active map control cache is64 views"
        );
        let mut payload = (**old).clone();
        payload.center = viewport.center;
        payload.zoom = viewport.zoom;
        payload.control_id = request.request_id;
        let wanted = viewport.tiles()?;
        payload.tiles.retain(|tile| {
            wanted
                .iter()
                .any(|w| w.z == tile.z && w.x == tile.x && w.y == tile.y && w.wrap == tile.wrap)
        });
        if payload.tiles.len() < wanted.len() && payload.provider_reason.is_none() {
            payload.provider_reason = Some("Loading visible map tiles".into());
        }
        payload.refresh()?;
        if let Some(id) = evict {
            self.controls.remove(&id);
        }
        if request.reset {
            self.controls.remove(&request.view_id);
        } else {
            self.controls.insert(
                request.view_id,
                Control {
                    viewport,
                    id: request.request_id,
                },
            );
        }
        self.payloads.insert(request.view_id, Arc::new(payload));
        self.messages()
    }
    pub fn set_tiles(
        &mut self,
        view: u32,
        key: &str,
        tiles: Vec<Tile>,
        reason: Option<String>,
    ) -> Result<bool> {
        let Some(old) = self.payloads.get(&view) else {
            return Ok(false);
        };
        if old.tile_key()? != key {
            return Ok(false);
        }
        let mut payload = (**old).clone();
        payload.tiles = tiles;
        payload.provider_reason = reason;
        payload.refresh()?;
        self.payloads.insert(view, Arc::new(payload));
        Ok(true)
    }
    /// Source extraction may have been queued before the latest UI pan/tile completion.
    /// Reapply only presentation delivery metadata; source feature arrays stay that candidate's.
    pub fn inherit(&mut self, previous: &State) -> Result<()> {
        let mut candidate = self.clone();
        candidate.inherit_candidate(previous)?;
        validate(&candidate)?;
        *self = candidate;
        Ok(())
    }
    fn inherit_candidate(&mut self, previous: &State) -> Result<()> {
        self.encoded = previous.encoded.clone();
        self.controls = previous.controls.clone();
        self.sent = if Arc::ptr_eq(&self.membership, &previous.membership) {
            previous
                .sent
                .iter()
                .filter(|(view, _)| {
                    self.payloads.contains_key(view) && previous.payloads.contains_key(view)
                })
                .map(|(view, epoch)| (*view, *epoch))
                .collect()
        } else {
            BTreeMap::new()
        };
        for (view, payload) in &mut self.payloads {
            let mut next = (**payload).clone();
            if let Some(control) = self.controls.get(view) {
                next.center = control.viewport.center;
                next.zoom = control.viewport.zoom;
                next.control_id = control.id;
            }
            if let Some(old) = previous.payloads.get(view)
                && old.tile_key()? == next.tile_key()?
            {
                next.tiles = old.tiles.clone();
                next.provider_reason = old.provider_reason.clone();
            } else {
                next.tiles.clear();
            }
            next.refresh()?;
            *payload = Arc::new(next);
        }
        self.prune_resources();
        Ok(())
    }
}
fn scalar(value: &Value) -> &Value {
    value
        .as_array()
        .filter(|a| a.len() == 1)
        .map_or(value, |a| &a[0])
}
fn provider(settings: &Value) -> Result<Provider> {
    let Some(value) = settings
        .get("MapBackground")
        .and_then(|s| s.get("provider"))
    else {
        return Ok(Provider::OpenStreetMap);
    };
    Ok(serde_json::from_value(scalar(value).clone())?)
}
fn default_zoom(settings: &Value, fallback: f64) -> Result<f64> {
    let value = settings
        .get("MapZoom")
        .and_then(|s| s.get("zoom"))
        .map(scalar);
    let zoom = value
        .map(|v| v.as_f64().context("Invalid recorded MapZoom"))
        .transpose()?
        .unwrap_or(fallback);
    ensure!(
        zoom.is_finite() && (0.0..=19.0).contains(&zoom),
        "Recorded MapZoom must be0..19"
    );
    Ok(zoom)
}
fn prune_false_cards(parts: &mut Vec<Value>) {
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
        let remaining = archetypes
            .iter()
            .filter(|v| {
                ![
                    Some("rerun.archetypes.GeoPoints"),
                    Some("rerun.archetypes.GeoLineStrings"),
                ]
                .contains(&v.as_str())
            })
            .cloned()
            .collect::<Vec<_>>();
        if remaining.len() == archetypes.len() {
            return true;
        }
        if remaining.is_empty() {
            return false;
        }
        part["params"]["reason"] = json!(format!(
            "Archetype not implemented in local viewer: {}",
            remaining
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join(", ")
        ));
        part["params"]["archetypes"] = json!(remaining);
        true
    });
}
pub fn extract(client: &mut ClientSession, hub: &StoreHub, parts: &mut Vec<Value>) -> Result<()> {
    if !client.geo.enabled {
        return Ok(());
    }
    prune_false_cards(parts);
    let Some(layout) = &client.layout else {
        return Ok(());
    };
    let mut views = BTreeMap::<u32, Vec<&views::DataView>>::new();
    for view in &layout.data_views {
        if view.class == "Map" && client.subscribed.contains(&view.view_id) {
            views.entry(view.view_id).or_default().push(view);
        }
    }
    ensure!(views.len() <= MAX_VIEWS, "Map panel budget is8");
    let active = views
        .keys()
        .map(|v| recorded_views::delivery_view(*v))
        .collect::<BTreeSet<_>>();
    client.geo.payloads.retain(|v, _| active.contains(v));
    client.geo.sent.retain(|v, _| active.contains(v));
    let store = client.store.as_deref().context("No geo recording")?;
    for (view, members) in views {
        let delivery = recorded_views::delivery_view(view);
        let paths = members
            .iter()
            .filter_map(|member| {
                client.entities.get(&member.path).map(|id| Member {
                    entity_idx: *id,
                    path: member.path.clone(),
                    window: client
                        .recorded_plan
                        .as_ref()
                        .and_then(|plan| plan.views.get(&delivery))
                        .and_then(|v| v.entity_ranges.get(&member.path))
                        .copied()
                        .flatten(),
                })
            })
            .collect::<Vec<_>>();
        let Some(owner) = paths.first() else { continue };
        if client.extraction_scope.as_ref().is_some_and(|scope| {
            !scope
                .due
                .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: delivery,
                    entity_idx: owner.entity_idx,
                    class: scene_parts::Class::Geo as u16,
                })
        }) {
            continue;
        }
        let data = hub.geo_window_at(store, &client.timeline, client.time, client.geo.cap, &paths);
        let (source, source_reason) = match data {
            Ok(data) => (data, None),
            Err(error) => (
                Default::default(),
                Some(bounded_reason(format!(
                    "Geographic source unavailable: {error}"
                ))),
            ),
        };
        let requested = provider(&members[0].settings)?;
        let mut default = rerun_xr_geo::projection::fit(
            source
                .features
                .iter()
                .flat_map(|f| f.latlon.iter().copied()),
        );
        if source.features.is_empty()
            && let Some(old) = client.geo.payloads.get(&delivery)
        {
            default.center = old.default_center;
            default.zoom = old.default_zoom;
        }
        default.zoom = default_zoom(&members[0].settings, default.zoom)?;
        let viewport = client
            .geo
            .controls
            .get(&delivery)
            .map_or(default, |c| c.viewport);
        let control_id = client.geo.controls.get(&delivery).map_or(0, |c| c.id);
        let feature_revision = rerun_xr_protocol::blob_id(
            *b"GEOF",
            &serde_json::to_vec(
                &json!({"store":store,"timeline":client.timeline,"features":source.features,"source_reason":source_reason}),
            )?,
        );
        let mut reason = client.geo.background.unavailable.clone();
        if requested != Provider::OpenStreetMap
            && !client.geo.background.mapbox
            && client.geo.background.effective.is_none()
        {
            reason=Some("Mapbox selected without RERUN_MAPBOX_ACCESS_TOKEN; geographic features remain visible".into());
        }
        if client.geo.pixel_limit < 256 * 256 {
            reason=Some("Map background needs at least 65536 pixels in its shared texture quota; geographic features remain visible".into());
        }
        let mut payload = Payload {
            type_: "geo",
            version: 1,
            view_id: delivery,
            source_store_id: store.into(),
            timeline: client.timeline.clone(),
            feature_revision,
            viewport_revision: 0,
            control_id,
            center: viewport.center,
            zoom: viewport.zoom,
            default_center: default.center,
            default_zoom: default.zoom,
            requested_provider: requested,
            provider: client
                .geo
                .background
                .effective
                .clone()
                .unwrap_or_else(|| format!("{requested:?}")),
            provider_reason: reason,
            source_reason,
            attribution: client
                .geo
                .background
                .attribution
                .clone()
                .unwrap_or_else(|| requested.attribution().into()),
            tiles: Vec::new(),
            features: Arc::new(source.features),
            mercator_clamped: source.mercator_clamped,
            longitude_wrapped: source.longitude_wrapped,
        };
        if let Some(old) = client.geo.payloads.get(&delivery)
            && old.tile_key()? == payload.tile_key()?
        {
            payload.tiles = old.tiles.clone();
            if client.geo.pixel_limit >= 256 * 256 {
                payload.provider_reason = old.provider_reason.clone();
            }
        }
        if payload.tiles.len() < viewport.tiles()?.len() && payload.provider_reason.is_none() {
            payload.provider_reason = Some("Loading visible map tiles".into());
        }
        payload.refresh()?;
        let payload = Arc::new(payload);
        let resource_ids: Vec<u64> = Vec::new();
        parts.push(json!({"view_id":view,"entity_idx":owner.entity_idx,"kind":"geo","blob_ids":[],"resource_blob_ids":resource_ids,"params":{"entity_path":owner.path,"rate_class":"geo","geo_revision":feature_revision,"member_ids":paths.iter().map(|p|p.entity_idx).collect::<Vec<_>>()},"rate":{"source_hz":source.source_hz,"delivered_hz":source.delivered_hz},"density":{"source":payload.features.iter().map(|f|f.latlon.len()).sum::<usize>(),"delivered":payload.features.iter().map(|f|f.latlon.len()).sum::<usize>(),"unit":"geo_vertices"}}));
        client.geo.payloads.insert(delivery, payload);
    }
    client.geo.prune_resources();
    validate(&client.geo)?;
    Ok(())
}
pub fn validate(state: &State) -> Result<()> {
    ensure!(
        state.encoded_pixels() <= state.pixel_limit,
        "Current map textures exceed the negotiated map background share; hide a map before reducing texture budgets"
    );
    ensure!(state.payloads.len() <= MAX_VIEWS, "Map panel budget is8");
    let mut bytes = 0usize;
    let mut features = 0usize;
    let mut vertices = 0usize;
    for payload in state.payloads.values() {
        bytes += serde_json::to_vec(&**payload)?.len();
        features += payload.features.len();
        vertices += payload
            .features
            .iter()
            .map(|f| f.latlon.len())
            .sum::<usize>();
    }
    ensure!(
        bytes <= MAX_JSON
            && features <= rerun_xr_ingest::geo::MAX_FEATURES
            && vertices <= rerun_xr_ingest::geo::MAX_VERTICES,
        "Aggregate geo metadata/features/vertices exceed admission; narrow visible sources/history"
    );
    Ok(())
}

pub fn texture_reservation(client: &ClientSession) -> Result<usize> {
    let previous = client.geo.encoded_pixels().saturating_mul(2);
    if !client.geo.enabled || !client.visible {
        return Ok(previous);
    }
    let possible = client.geo.background.unavailable.is_none()
        && client.layout.as_ref().is_some_and(|layout| {
            layout.data_views.iter().any(|v| {
                v.class == "Map"
                    && client.subscribed.contains(&v.view_id)
                    && provider(&v.settings).is_ok_and(|p| {
                        p == Provider::OpenStreetMap
                            || client.geo.background.mapbox
                            || client.geo.background.effective.is_some()
                    })
            })
        });
    Ok(previous.max(if possible {
        client.geo.pixel_limit.saturating_mul(2)
    } else {
        0
    }))
}

/// Match the portable reader's UTF-8 admission even for four-byte source names.
pub fn bounded_reason(mut value: String) -> String {
    if value.len() > 2048 {
        let mut end = 2045;
        while !value.is_char_boundary(end) {
            end -= 1;
        }
        value.truncate(end);
        value.push('…');
    }
    value
}
