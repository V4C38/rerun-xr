//! Incremental source metadata. Activation and source growth have distinct lifetimes.
use super::*;
use rerun_xr_ingest::live::owner::{LiveSnapshot, SourceState};

impl ClientSession {
    pub(crate) fn textlog(
        &self,
        hub: &StoreHub,
        request: &panels_session::TextLogRequest,
    ) -> Result<Value> {
        ensure!(self.rich_series, "Rich panels were not negotiated");
        let store = self.store.as_ref().context("No active recording")?;
        let layout = self.layout.as_ref().context("No active layout")?;
        let paths = layout
            .text_log_views
            .iter()
            .find(|(id, _)| *id == request.view_id)
            .map(|(_, paths)| paths)
            .context("Unknown log view")?;
        let paths = paths
            .iter()
            .map(|path| (self.entities[path], path.clone()))
            .collect::<Vec<_>>();
        let range = hub
            .timeline_info(store)?
            .into_iter()
            .find(|info| info.name == self.timeline)
            .context("Unknown log timeline")?
            .range;
        panels_session::textlog(
            hub,
            request,
            store,
            &self.timeline,
            range,
            request.view_id,
            self.subscribed.contains(&request.view_id),
            &paths,
        )
    }
    pub(crate) fn live_memory_reservation(&self) -> Result<u64> {
        let blobs = self
            .blobs
            .values()
            .try_fold(0u64, |n, bytes| n.checked_add(bytes.len() as u64))
            .context("Live blob residency overflow")?;
        let grid = self
            .grid_cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Grid cache poisoned"))?
            .resident_bytes() as u64;
        // Includes resident wire bytes, old/candidate snapshots and geometry encoding staging.
        // The fixed allowance covers bounded decoder, control, per-view and JPEG working sets.
        blobs
            .checked_mul(4)
            .and_then(|n| n.checked_add(self.audio.estimated_bytes()))
            .and_then(|n| n.checked_add(self.graph.estimated_bytes().saturating_mul(2)))
            .and_then(|n| n.checked_add(self.geo.estimated_bytes().saturating_mul(2)))
            .and_then(|n| n.checked_add(self.selection_offers.estimated_bytes()))
            .and_then(|n| n.checked_add(self.tables.estimated_bytes().saturating_mul(2)))
            .and_then(|n| n.checked_add(grid))
            .and_then(|n| {
                n.checked_add(
                    self.tensor_encoded
                        .values()
                        .map(|e| e.frame.len() as u64)
                        .sum::<u64>(),
                )
            })
            .and_then(|n| {
                n.checked_add(
                    self.layout
                        .as_ref()
                        .and_then(|layout| layout.recorded.as_ref())
                        .map_or(0, |model| model.estimated_heap_bytes.saturating_mul(2)),
                )
            })
            .and_then(|n| n.checked_add(128 * 1024 * 1024))
            .context("Live application residency overflow")
    }
    pub(crate) fn refresh_entity_ids(
        &mut self,
        hub: &StoreHub,
        store: &str,
        paths: &[String],
    ) -> Result<()> {
        if let Some(source) = &self.live_source {
            let (id, _) = hub
                .recordings()
                .find(|(id, _)| id.to_string() == store)
                .context("Unknown live recording")?;
            for path in paths {
                let index = source
                    .entity_index(id, &path.as_str().into())
                    .context("Live catalog path has no admitted source identity")?;
                if let Some(previous) = self.entities.get(path) {
                    ensure!(*previous == index, "Live source identity changed");
                }
                self.entities.insert(path.clone(), index);
            }
        } else {
            for path in paths {
                let next = u32::try_from(self.entities.len())?;
                self.entities.entry(path.clone()).or_insert(next);
            }
        }
        Ok(())
    }
    pub(crate) fn entity_catalog(&mut self, hub: &StoreHub, store: &str) -> Result<Vec<Value>> {
        let paths = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.store_id == store)
            .context("Unknown recording")?
            .entities;
        self.refresh_entity_ids(hub, store, &paths)?;
        let inventory = hub.inventory();
        let source_entities = inventory
            .as_array()
            .into_iter()
            .flatten()
            .find(|entry| entry["store_id"].as_str() == Some(store))
            .and_then(|entry| entry["entities"].as_object());
        Ok(paths.into_iter().map(|path| {
            let generated = source_entities.and_then(|entities| entities.get(&path)).and_then(Value::as_array).is_some_and(|descriptors| descriptors.iter().filter_map(Value::as_str).any(|name| name.ends_with(":rerunxr.ros_source") || name.ends_with(":rerunxr.ros_marker") || name.ends_with(":rerunxr.ros_label")));
            json!({"entity_idx":self.entities[&path],"path":path,"source":if generated {"rerun-xr-lens"} else {"recording"}})
        }).collect())
    }
}

pub(crate) fn source_frame(snapshot: &LiveSnapshot) -> Value {
    let status = &snapshot.source;
    let state = match status.state {
        SourceState::Connecting => "connecting",
        SourceState::Streaming => "streaming",
        SourceState::Reconnecting => "reconnecting",
        SourceState::Closed => "closed",
        SourceState::Failed => "failed",
        SourceState::ResyncRequired => "resync_required",
    };
    json!({"type":"source_state","source_id":"live","revision":status.revision,"state":state,"transport_ready":status.transport_ready,"reason":status.error,"upstream_history_complete":status.upstream_history_complete})
}

/// Poll only when source messages or transport facts change. snapshot() must run before locking hub.
pub(crate) fn metadata(
    app: &App,
    client: &mut ClientSession,
    snapshot: &LiveSnapshot,
) -> Result<Vec<Value>> {
    let mut hub = app
        .hub
        .lock()
        .map_err(|_| anyhow::anyhow!("Store lock poisoned"))?;
    let catalog = hub.catalog();
    let mut frames = vec![
        source_frame(snapshot),
        json!({"type":"recordings","recordings":catalog.iter().filter(|r| r.recording).map(|r| json!({"store_id":r.store_id,"name":r.store_id,"source":"live","source_id":"live","state":"ready","reason":null})).collect::<Vec<_>>()}),
    ];
    if client.store.is_none() {
        let recordings = catalog.iter().filter(|r| r.recording).collect::<Vec<_>>();
        if let [recording] = recordings.as_slice()
            && !hub.timeline_info(&recording.store_id)?.is_empty()
        {
            frames.extend(client.activate(&hub, recording.store_id.clone())?);
            frames.extend(client.scene(&mut hub)?);
        }
    }
    if let Some(store) = client.store.clone()
        && let Some(update) = snapshot
            .recordings
            .iter()
            .find(|r| r.store_id.to_string() == store)
    {
        let timelines = hub.timeline_info(&store)?;
        let promoted_clock = crate::connectivity_clock::promote_static_navigation(client, &hub)?;
        if let Some(info) = timelines.iter().find(|t| t.name == client.timeline)
            && let Some(clock) = client.playback.as_mut()
        {
            clock.update_bounds(info.range, std::time::Instant::now())?;
        }
        if let Some(layout) = &client.layout {
            let known = layout.known_views().into_iter().collect::<HashSet<_>>();
            let all_visible = known == client.subscribed;
            let refreshed = layout.refreshed(&hub, &store)?;
            if all_visible {
                client.subscribed = refreshed.known_views().into_iter().collect();
            } else {
                client
                    .subscribed
                    .retain(|id| refreshed.known_views().contains(id));
            }
            client.depth_sources = refreshed.depth_views.len();
            client.image_origins = refreshed
                .image_views
                .iter()
                .map(|(_, path)| path.clone())
                .collect();
            client.layout = Some(refreshed);
        }
        let entities = client.entity_catalog(&hub, &store)?;
        frames.push(json!({"type":"recording_update","source_id":"live","store_id":store,"revision":update.dirty.revision,"timelines":timelines,"entities":entities,"history_truncated":update.memory.history_truncated,"upstream_history_complete":snapshot.source.upstream_history_complete}));
        if !promoted_clock.is_empty() {
            frames.extend(client.scene(&mut hub)?);
        }
    }
    if !client.live_negotiated {
        frames
            .retain(|frame| frame["type"] != "source_state" && frame["type"] != "recording_update");
    }
    Ok(frames)
}

use rerun_xr_ingest::live::{
    caps::DeliveryKey,
    session::{CursorMode, LiveSessionScheduler, Membership, PreparedLive},
};
use std::collections::{BTreeMap, BTreeSet};

/// The pending scheduler belongs to this socket. Source dirty snapshots can be acknowledged only
/// after their bounded pending membership has been accepted, independently of the socket's speed.
pub(crate) struct LiveClient {
    pub revisions: BTreeMap<re_log_types::StoreId, u64>,
    scheduler: LiveSessionScheduler,
    pending_graphs: BTreeMap<u32, u64>,
    acknowledged_graphs: BTreeMap<u32, u64>,
    source: Option<(String, String)>,
    latest: Option<LiveSnapshot>,
    started: std::time::Instant,
}
impl LiveClient {
    pub fn new() -> Result<Self> {
        Ok(Self {
            revisions: BTreeMap::new(),
            scheduler: LiveSessionScheduler::new(65536)?,
            pending_graphs: BTreeMap::new(),
            acknowledged_graphs: BTreeMap::new(),
            source: None,
            latest: None,
            started: std::time::Instant::now(),
        })
    }
    fn wall_ns(&self) -> u64 {
        self.started.elapsed().as_nanos().min(u64::MAX as u128) as u64
    }
    pub fn configure(&mut self, client: &ClientSession, hub: &StoreHub) -> Result<()> {
        let identity = client
            .store
            .as_ref()
            .map(|store| (store.clone(), client.timeline.clone()));
        if identity != self.source {
            self.scheduler = LiveSessionScheduler::new(65536)?;
            self.source = identity;
            self.pending_graphs.clear();
            self.acknowledged_graphs.clear();
        }
        let mut members = BTreeMap::new();
        let inventory = hub.inventory();
        let entities = inventory
            .as_array()
            .into_iter()
            .flatten()
            .find(|entry| entry["store_id"].as_str() == client.store.as_deref())
            .and_then(|entry| entry["entities"].as_object());
        let mut add =
            |view_id: u32, path: &str, class: scene_parts::Class, cap_hz: u32, spatial: bool| {
                if !client.visible || !client.subscribed.contains(&view_id) {
                    return;
                }
                let rate_class = match class {
                    scene_parts::Class::Points => Some("points"),
                    scene_parts::Class::Meshes => Some("meshes"),
                    scene_parts::Class::Images => Some("images"),
                    scene_parts::Class::Depth => Some("depth"),
                    scene_parts::Class::Transforms => Some("transforms"),
                    scene_parts::Class::Splats => Some("splats"),
                    scene_parts::Class::Volumes => Some("volumes"),
                    scene_parts::Class::Graphs => Some("graphs"),
                    scene_parts::Class::Geo => Some("geo"),
                    scene_parts::Class::Video if cap_hz < 30 => Some("video_transcoded"),
                    _ => None,
                };
                let cap_hz = rate_class.map_or(cap_hz, |class| {
                    client.entity_rates.effective(path, class, cap_hz)
                });
                if let Some(&entity_idx) = client.entities.get(path) {
                    let key = DeliveryKey {
                        view_id,
                        entity_idx,
                        class: class as u16,
                    };
                    members.insert(
                        key,
                        Membership {
                            key,
                            path: path.into(),
                            spatial,
                            cap_hz,
                        },
                    );
                }
            };
        if let Some(entities) = entities {
            for (path, fields) in entities {
                let has = |kind: &str| {
                    fields.as_array().is_some_and(|fields| {
                        fields
                            .iter()
                            .filter_map(Value::as_str)
                            .any(|field| field.starts_with(&format!("rerun.archetypes.{kind}:")))
                    })
                };
                if [
                    "Points3D",
                    "LineStrips3D",
                    "TransformAxes3D",
                    "Arrows3D",
                    "Boxes3D",
                    "Ellipsoids3D",
                    "Capsules3D",
                    "Cylinders3D",
                ]
                .iter()
                .any(|kind| has(kind))
                {
                    add(0, path, scene_parts::Class::Points, client.cap, true);
                }
                if client.splat.enabled && has("GaussianSplats3D") {
                    add(0, path, scene_parts::Class::Splats, client.splat.cap, true);
                    add(
                        0,
                        path,
                        scene_parts::Class::Transforms,
                        client.transform_cap,
                        true,
                    );
                }
                if client.volume.enabled && has("Volume3D") {
                    add(
                        0,
                        path,
                        scene_parts::Class::Volumes,
                        client.volume.cap,
                        true,
                    );
                    add(
                        0,
                        path,
                        scene_parts::Class::Transforms,
                        client.transform_cap,
                        true,
                    );
                }
                if ["Mesh3D", "Asset3D", "GridMap", "VoxelGridMap"]
                    .iter()
                    .any(|kind| has(kind))
                {
                    add(0, path, scene_parts::Class::Meshes, client.mesh_cap, true);
                }
                if ["Image", "EncodedImage", "SegmentationImage"]
                    .iter()
                    .any(|kind| has(kind))
                {
                    add(0, path, scene_parts::Class::Images, client.image_cap, true);
                    if let Some(layout) = &client.layout {
                        for (view, origin) in &layout.image_views {
                            if path == origin {
                                add(
                                    *view,
                                    path,
                                    scene_parts::Class::Images,
                                    client.image_cap,
                                    true,
                                );
                            }
                        }
                    }
                }
                if ["DepthImage", "EncodedDepthImage", "Pinhole"]
                    .iter()
                    .any(|kind| has(kind))
                {
                    add(
                        0,
                        path,
                        scene_parts::Class::Depth,
                        client.depth_cap.min(client.image_cap),
                        true,
                    );
                    if let Some(layout) = &client.layout {
                        for (view, origin) in &layout.depth_views {
                            if path == origin {
                                add(
                                    *view,
                                    path,
                                    scene_parts::Class::Depth,
                                    client.depth_cap,
                                    true,
                                );
                            }
                        }
                    }
                }
                if ["VideoStream", "VideoFrameReference"]
                    .iter()
                    .any(|kind| has(kind))
                {
                    if let Some(layout) = &client.layout {
                        for (view, origin) in &layout.video_views {
                            if path == origin {
                                add(
                                    *view,
                                    path,
                                    scene_parts::Class::Video,
                                    if client
                                        .native_videos
                                        .iter()
                                        .any(|video| video.source.path == *path)
                                    {
                                        30
                                    } else {
                                        client.video_transcoded_cap
                                    },
                                    true,
                                );
                            }
                        }
                    } else {
                        add(
                            0,
                            path,
                            scene_parts::Class::Video,
                            if client
                                .native_videos
                                .iter()
                                .any(|video| video.source.path == *path)
                            {
                                30
                            } else {
                                client.video_transcoded_cap
                            },
                            true,
                        );
                    }
                }
                if [
                    "Points2D",
                    "Boxes2D",
                    "LineStrips2D",
                    "Arrows2D",
                    "Ellipses2D",
                ]
                .iter()
                .any(|kind| has(kind))
                {
                    let within = |path: &str, origin: &str| {
                        path == origin
                            || path
                                .strip_prefix(origin)
                                .is_some_and(|tail| tail.starts_with('/'))
                    };
                    add(0, path, scene_parts::Class::Images, client.image_cap, true);
                    if let Some(layout) = &client.layout {
                        for (view, origin) in &layout.image_views {
                            let camera = entities
                                .iter()
                                .filter(|(camera, fields)| {
                                    within(origin, camera)
                                        && fields.as_array().is_some_and(|fields| {
                                            fields.iter().filter_map(Value::as_str).any(|field| {
                                                field.starts_with("rerun.archetypes.Pinhole:")
                                            })
                                        })
                                })
                                .max_by_key(|(camera, _)| camera.len())
                                .map(|(camera, _)| camera.as_str());
                            if within(path, camera.unwrap_or(origin)) {
                                add(
                                    *view,
                                    path,
                                    scene_parts::Class::Images,
                                    client.image_cap,
                                    true,
                                );
                            }
                        }
                    }
                }
            }
        }
        if let Some(layout) = &client.layout {
            for view in &layout.plot_views {
                if let Some(path) = view.paths.first() {
                    add(view.view_id, path, scene_parts::Class::Series, 30, false);
                }
            }
        }
        if let Some(layout) = &client.layout {
            for (view, path) in &layout.document_views {
                add(*view, path, scene_parts::Class::Logs, 30, false);
            }
            for (view, paths) in &layout.text_log_views {
                if let Some(owner) = paths.first() {
                    add(*view, owner, scene_parts::Class::Logs, 30, false);
                }
            }
        }
        if client.tensor_slices
            && let Some(layout) = &client.layout
        {
            for view in &layout.data_views {
                if view.class == "Tensor" {
                    add(
                        view.view_id,
                        &view.path,
                        scene_parts::Class::Images,
                        client.image_cap,
                        false,
                    );
                }
            }
        }
        if client.graph.enabled
            && let Some(layout) = &client.layout
        {
            let mut views = BTreeSet::new();
            for view in layout.data_views.iter().filter(|v| v.class == "Graph") {
                if views.insert(view.view_id) {
                    add(
                        view.view_id,
                        &view.path,
                        scene_parts::Class::Graphs,
                        client.graph.cap,
                        false,
                    );
                }
            }
        }
        if client.geo.enabled
            && let Some(layout) = &client.layout
        {
            let mut views = BTreeSet::new();
            for view in layout.data_views.iter().filter(|v| v.class == "Map") {
                if views.insert(view.view_id) {
                    add(
                        view.view_id,
                        &view.path,
                        scene_parts::Class::Geo,
                        client.geo.cap,
                        false,
                    );
                }
            }
        }
        if let Some(layout) = &client.layout {
            let mut seen = BTreeSet::new();
            for view in &layout.data_views {
                let class = if view.class == "StateTimeline" && client.categories.states_enabled {
                    Some(scene_parts::Class::States)
                } else if view.class == "BarChart" && client.categories.bars_enabled {
                    Some(scene_parts::Class::Bars)
                } else {
                    None
                };
                if let Some(class) = class
                    && seen.insert((view.view_id, class))
                {
                    add(view.view_id, &view.path, class, 30, false);
                }
            }
        }
        if client.audio.enabled
            && let Some(layout) = &client.layout
        {
            for view in layout.data_views.iter().filter(|v| v.class == "Audio") {
                add(
                    view.view_id,
                    &view.path,
                    scene_parts::Class::Audio,
                    1,
                    false,
                );
            }
        }
        // Include source diagnostic cards and other negotiated parts in the same bounded scheduler.
        for part in client.scene_parts.values() {
            let key = scene_parts::SceneParts::key(&part)?;
            if !members.contains_key(&key)
                && client.subscribed.contains(&key.view_id)
                && let Some(path) = part["params"]["entity_path"].as_str()
            {
                members.insert(
                    key,
                    Membership {
                        key,
                        path: path.into(),
                        spatial: key.view_id == 0,
                        cap_hz: match scene_parts::Class::of(&part) {
                            scene_parts::Class::Points => client.cap,
                            scene_parts::Class::Meshes => client.mesh_cap,
                            scene_parts::Class::Images => client.image_cap,
                            scene_parts::Class::Depth => client.depth_cap,
                            scene_parts::Class::Splats => client.splat.cap,
                            scene_parts::Class::Volumes => client.volume.cap,
                            scene_parts::Class::Graphs => client.graph.cap,
                            scene_parts::Class::Geo => client.geo.cap,
                            scene_parts::Class::Tables => 5,
                            scene_parts::Class::Audio => 1,
                            scene_parts::Class::Video
                                if part["params"]["rate_class"] == "video_transcoded" =>
                            {
                                client.video_transcoded_cap
                            }
                            _ => 30,
                        },
                    },
                );
            }
        }
        let placements = members
            .values()
            .filter(|member| {
                client.placement_updates
                    && member.spatial
                    && matches!(member.key.class, 1 | 2 | 3 | 4 | 8 | 10)
            })
            .cloned()
            .collect::<Vec<_>>();
        for member in placements {
            let key = DeliveryKey {
                class: scene_parts::Class::Transforms as u16,
                ..member.key
            };
            let cap_hz = client.entity_rates.effective(
                &member.path.to_string(),
                "transforms",
                client.transform_cap,
            );
            members.entry(key).or_insert(Membership {
                key,
                path: member.path,
                spatial: true,
                cap_hz,
            });
        }
        for membership in members.values_mut() {
            // A descendant's local POSE cap cannot throttle a different ancestor's
            // tree clock. Refresh bounded placement metadata at the class clock;
            // the independent owner/POSE queries apply their own desired caps.
            if client.placement_updates
                && membership.key.class == scene_parts::Class::Transforms as u16
            {
                membership.cap_hz = client.transform_cap;
                continue;
            }
            let class = match membership.key.class {
                1 => Some("points"),
                2 => Some("meshes"),
                3 => Some("images"),
                4 => Some("depth"),
                8 => Some("volumes"),
                9 => Some("transforms"),
                10 => Some("splats"),
                11 => Some("graphs"),
                16 => Some("geo"),
                5 if membership.cap_hz < 30 => Some("video_transcoded"),
                _ => None,
            };
            if let Some(class) = class {
                membership.cap_hz = client.entity_rates.effective(
                    &membership.path.to_string(),
                    class,
                    membership.cap_hz,
                );
            }
        }
        self.pending_graphs
            .retain(|view, _| client.visible && client.subscribed.contains(view));
        self.acknowledged_graphs
            .retain(|view, _| client.subscribed.contains(view));
        self.scheduler.set_membership(members.into_values())?;
        self.scheduler.set_mode(if client.follow_live {
            CursorMode::FollowLive
        } else if client
            .playback
            .as_ref()
            .is_some_and(|clock| clock.playing())
        {
            CursorMode::Playing
        } else {
            CursorMode::Paused
        })?;
        Ok(())
    }
    pub fn offer(
        &mut self,
        snapshot: LiveSnapshot,
        client: &ClientSession,
        hub: &StoreHub,
    ) -> Result<()> {
        self.configure(client, hub)?;
        for recording in &snapshot.recordings {
            self.revisions
                .insert(recording.store_id.clone(), recording.dirty.revision);
            if Some(recording.store_id.to_string()).as_ref() == client.store.as_ref() {
                let mut dirty = recording.dirty.clone();
                if let Some(layout) = &client.layout {
                    for view in &layout.plot_views {
                        if view
                            .paths
                            .iter()
                            .any(|path| dirty.contains(&path.as_str().into(), false))
                            && let Some(owner) = view.paths.first()
                        {
                            dirty.entities.insert(owner.as_str().into());
                        }
                    }
                }
                if let Some(layout) = &client.layout {
                    for (_, paths) in &layout.text_log_views {
                        if paths
                            .iter()
                            .any(|path| dirty.contains(&path.as_str().into(), false))
                            && let Some(owner) = paths.first()
                        {
                            dirty.entities.insert(owner.as_str().into());
                        }
                    }
                }
                mark_geo_dirty(client, &mut dirty);
                crate::categorical_session::mark_dirty(client, &mut dirty)?;
                for view in mark_graph_dirty(client, &mut dirty) {
                    if self
                        .acknowledged_graphs
                        .get(&view)
                        .is_none_or(|ack| *ack < dirty.revision)
                    {
                        self.pending_graphs
                            .entry(view)
                            .and_modify(|r| *r = (*r).max(dirty.revision))
                            .or_insert(dirty.revision);
                    }
                }
                let changed = dirty.clone();
                for part in client.scene_parts.values().iter().filter(|part| {
                    matches!(
                        scene_parts::Class::of(part),
                        scene_parts::Class::Images | scene_parts::Class::Video
                    )
                }) {
                    let owner = part["params"]["entity_path"].as_str().unwrap_or_default();
                    let origin = part["params"]["camera_path"]
                        .as_str()
                        .or_else(|| part["params"]["canvas_origin"].as_str())
                        .unwrap_or(owner);
                    if changed
                        .entities
                        .iter()
                        .any(|path| path.starts_with(&origin.into()))
                        || changed.subtrees.iter().any(|path| {
                            path.starts_with(&origin.into())
                                || re_log_types::EntityPath::from(origin).starts_with(path)
                        })
                    {
                        dirty.entities.insert(owner.into());
                    }
                }
                let newest = recording
                    .timelines
                    .iter()
                    .find(|t| t.name == client.timeline)
                    .map(|t| t.range[1]);
                self.scheduler.offer(&dirty, newest)?;
            }
        }
        self.latest = Some(snapshot);
        Ok(())
    }
    pub fn refresh(&mut self, client: &ClientSession, hub: &StoreHub) -> Result<()> {
        if let Some(snapshot) = self.latest.take() {
            self.offer(snapshot, client, hub)
        } else {
            self.configure(client, hub)
        }
    }
    pub fn prepare(
        &mut self,
        client: &ClientSession,
    ) -> Result<Option<(PreparedLive, scene_parts::ExtractionScope)>> {
        let Some(mut prepared) = self.scheduler.prepare(self.wall_ns(), 65536)? else {
            return Ok(None);
        };
        // Source and derived layout updates share one actual presentation clock.
        // Filtering a prepared token does not acknowledge it: pending source work
        // survives the cap, budget rejection and failed candidate preparation.
        prepared.deliveries.retain(|d| {
            d.key.class != scene_parts::Class::Graphs as u16
                || graph_session::due(client, d.key.view_id)
        });
        if prepared.deliveries.is_empty() {
            return Ok(None);
        }
        let reverse = client
            .entities
            .iter()
            .map(|(path, index)| (*index, path))
            .collect::<HashMap<_, _>>();
        let mut scope = scene_parts::ExtractionScope::default();
        for delivery in &prepared.deliveries {
            scope.due.insert(delivery.key);
            let class = match delivery.key.class {
                1 => scene_parts::Class::Points,
                2 => scene_parts::Class::Meshes,
                3 => scene_parts::Class::Images,
                4 => scene_parts::Class::Depth,
                5 => scene_parts::Class::Video,
                6 => scene_parts::Class::Series,
                7 => scene_parts::Class::Logs,
                10 => scene_parts::Class::Splats,
                8 => scene_parts::Class::Volumes,
                11 => scene_parts::Class::Graphs,
                16 => scene_parts::Class::Geo,
                12 => scene_parts::Class::Tables,
                14 => scene_parts::Class::States,
                15 => scene_parts::Class::Bars,
                13 => scene_parts::Class::Audio,
                _ => scene_parts::Class::Transforms,
            };
            let path = reverse
                .get(&delivery.key.entity_idx)
                .context("Live delivery source identity disappeared")?;
            scope
                .paths_by_class
                .entry(class)
                .or_default()
                .insert((*path).clone());
        }
        let volume_transform_keys = scope
            .due
            .iter()
            .filter(|key| key.class == scene_parts::Class::Transforms as u16)
            .map(|key| DeliveryKey {
                class: scene_parts::Class::Volumes as u16,
                ..*key
            })
            .collect::<Vec<_>>();
        scope.due.extend(volume_transform_keys);
        let splat_transform_keys = scope
            .due
            .iter()
            .filter(|key| key.class == scene_parts::Class::Transforms as u16)
            .map(|key| DeliveryKey {
                class: scene_parts::Class::Splats as u16,
                ..*key
            })
            .collect::<Vec<_>>();
        scope.due.extend(splat_transform_keys);
        for part in client.scene_parts.values() {
            if scope.due.contains(&scene_parts::SceneParts::key(&part)?)
                && let Some(origin) = part["params"]["canvas_origin"].as_str()
            {
                scope
                    .paths_by_class
                    .entry(scene_parts::Class::Images)
                    .or_default()
                    .insert(origin.to_owned());
            }
        }
        Ok(Some((prepared, scope)))
    }
    pub fn graph_pending(&self) -> bool {
        !self.pending_graphs.is_empty()
    }
    pub fn commit(&mut self, prepared: &PreparedLive) -> Result<bool> {
        let committed = self.scheduler.commit(self.wall_ns(), prepared)?;
        if committed {
            for delivery in &prepared.deliveries {
                if delivery.key.class == scene_parts::Class::Graphs as u16
                    && self
                        .pending_graphs
                        .get(&delivery.key.view_id)
                        .is_some_and(|revision| *revision <= delivery.revision)
                {
                    self.pending_graphs.remove(&delivery.key.view_id);
                    self.acknowledged_graphs
                        .insert(delivery.key.view_id, delivery.revision);
                }
            }
        }
        Ok(committed)
    }
}

fn mark_graph_dirty(
    client: &ClientSession,
    dirty: &mut rerun_xr_ingest::live::dirty::DirtySnapshot,
) -> Vec<u32> {
    let mut changed = Vec::new();
    if client.graph.enabled
        && let Some(layout) = &client.layout
    {
        let original = dirty.clone();
        let mut groups = BTreeMap::<u32, Vec<&str>>::new();
        for view in layout
            .data_views
            .iter()
            .filter(|v| v.class == "Graph" && client.subscribed.contains(&v.view_id))
        {
            groups.entry(view.view_id).or_default().push(&view.path);
        }
        for (view, paths) in groups {
            if paths.iter().any(|p| original.contains(&(*p).into(), false)) {
                dirty.entities.insert(paths[0].into());
                changed.push(view);
            }
        }
    }
    changed
}

fn mark_geo_dirty(client: &ClientSession, dirty: &mut rerun_xr_ingest::live::dirty::DirtySnapshot) {
    if !client.geo.enabled {
        return;
    }
    let Some(layout) = &client.layout else { return };
    let original = dirty.clone();
    let mut groups = BTreeMap::<u32, Vec<&str>>::new();
    for view in layout
        .data_views
        .iter()
        .filter(|v| v.class == "Map" && client.subscribed.contains(&v.view_id))
    {
        groups.entry(view.view_id).or_default().push(&view.path);
    }
    for paths in groups.values() {
        if paths.iter().any(|p| original.contains(&(*p).into(), false)) {
            dirty.entities.insert(paths[0].into());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::archetypes::Points3D;
    use rerun_xr_ingest::live::{owner::LiveSource, store::LiveOptions};

    #[test]
    fn graph_nonowner_dirty_and_shared_delivery_clock_are_transactional() -> Result<()> {
        use rerun_xr_ingest::live::dirty::DirtySnapshot;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("graph_live_group").memory()?;
        rec.set_time_sequence("frame", 0);
        for path in ["g/a", "g/b"] {
            rec.log(path, &re_sdk_types::archetypes::GraphNodes::new(["node"]))?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in memory.take() {
            hub.ingest(&msg)?;
        }
        let mut client = ClientSession {
            multi_view: true,
            follow_live: true,
            graph: graph_session::State {
                enabled: true,
                cap: 5,
                ..Default::default()
            },
            ..Default::default()
        };
        client.activate(&hub, hub.catalog()[0].store_id.clone())?;
        client.follow_live = true;
        let layout = client.layout.as_mut().unwrap();
        let graph_views = layout
            .data_views
            .iter_mut()
            .filter(|v| v.class == "Graph")
            .collect::<Vec<_>>();
        assert_eq!(graph_views.len(), 2);
        let view = graph_views[0].view_id;
        for v in graph_views {
            v.view_id = view;
        }
        client.subscribed.insert(view);
        let mut dirty = DirtySnapshot {
            revision: 9,
            full: false,
            spatial: false,
            urgent: false,
            entities: ["/g/b".into()].into_iter().collect(),
            subtrees: Default::default(),
        };
        assert_eq!(mark_graph_dirty(&client, &mut dirty), vec![view]);
        assert!(dirty.entities.contains(&"/g/a".into()));
        let mut live = LiveClient::new()?;
        live.configure(&client, &hub)?;
        live.pending_graphs.insert(view, 9);
        live.scheduler.offer(&dirty, Some(0))?;
        client
            .graph
            .last_advance
            .insert(view, std::time::Instant::now());
        assert!(
            live.prepare(&client)?.is_none(),
            "source may not exceed the derived update cap"
        );
        assert!(live.graph_pending(), "capped work must stay pending");
        client.graph.last_advance.clear();
        let (prepared, _) = live
            .prepare(&client)?
            .context("pending Graph disappeared")?;
        assert!(
            live.graph_pending(),
            "preparation must not acknowledge source work"
        );
        let (again, _) = live
            .prepare(&client)?
            .context("failed candidate lost source work")?;
        assert_eq!(prepared.deliveries[0].key, again.deliveries[0].key);
        assert!(live.commit(&again)?);
        assert!(!live.graph_pending());
        Ok(())
    }
    #[test]
    fn partial_point_delivery_retains_mesh_archetype_and_failed_delivery_does_not_commit()
    -> Result<()> {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("partial_mixed_app").memory()?;
        for frame in 0..2 {
            rec.set_time_sequence("frame", frame);
            rec.log("world/mixed", &Points3D::new([[frame as f32, 0., 0.]]))?;
            rec.log(
                "world/mixed",
                &re_sdk_types::archetypes::Mesh3D::new([
                    [frame as f32, 0., 0.],
                    [1., 0., 0.],
                    [0., 1., 0.],
                ])
                .with_triangle_indices([[0, 1, 2]]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession {
            entity_attachments: true,
            wire_minor: 1,
            instance_poses: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.scene(&mut hub)?;
        let original = client.scene_parts.values();
        let mesh = original
            .iter()
            .find(|p| p["kind"] == "mesh")
            .unwrap()
            .clone();
        let points = original
            .iter()
            .find(|p| p["kind"] == "points")
            .unwrap()
            .clone();
        let mut candidate = client.clone();
        candidate.time = 1;
        candidate.extraction_scope = Some(scene_parts::ExtractionScope {
            due: [scene_parts::SceneParts::key(&points)?]
                .into_iter()
                .collect(),
            paths_by_class: [(
                scene_parts::Class::Points,
                ["/world/mixed".into()].into_iter().collect(),
            )]
            .into_iter()
            .collect(),
        });
        rerun_xr_ingest::live::with_latest_samples(|| candidate.scene(&mut hub))?;
        let current = candidate.scene_parts.values();
        assert_eq!(current.iter().find(|p| p["kind"] == "mesh"), Some(&mesh));
        assert_ne!(
            current.iter().find(|p| p["kind"] == "points").unwrap()["blob_ids"],
            points["blob_ids"]
        );
        assert_eq!(client.scene_parts.values(), original);
        assert!(
            mesh["blob_ids"]
                .as_array()
                .unwrap()
                .iter()
                .all(|id| candidate.blobs.contains_key(&id.as_u64().unwrap()))
        );
        Ok(())
    }
    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn actual_websocket_follow_pause_and_source_close_preserve_replay() -> Result<()> {
        use futures::StreamExt;
        use tokio_tungstenite::{connect_async, tungstenite::Message as Wire};
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut source, address) =
            LiveSource::serve("127.0.0.1:0".parse()?, hub.clone(), LiveOptions::default())?;
        let token = "live-websocket-test-token-long-enough";
        let app = App {
            adapters: Default::default(),
            geo_tiles: None,
            paged: None,
            hub,
            token: Arc::new(token.into()),
            auto_layout: true,
            live: Some(source.handle()),
        };
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let uri = format!("ws://{}/ws", listener.local_addr()?);
        let task = tokio::spawn(async move {
            axum::serve(
                listener,
                Router::new().route("/ws", get(upgrade)).with_state(app),
            )
            .await
            .unwrap();
        });
        struct Abort(tokio::task::JoinHandle<()>);
        impl Drop for Abort {
            fn drop(&mut self) {
                self.0.abort();
            }
        }
        let _task = Abort(task);
        let (mut socket, _) = connect_async(uri).await?;
        async fn command(
            socket: &mut tokio_tungstenite::WebSocketStream<
                tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>,
            >,
            value: Value,
        ) -> Result<()> {
            socket
                .send(Wire::Text((serde_json::to_string(&value)? + "\n").into()))
                .await?;
            Ok(())
        }
        async fn receive(
            socket: &mut tokio_tungstenite::WebSocketStream<
                tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>,
            >,
            kind: &str,
        ) -> Result<Value> {
            receive_matching(socket, kind, |_| true).await
        }
        async fn receive_matching(
            socket: &mut tokio_tungstenite::WebSocketStream<
                tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>,
            >,
            kind: &str,
            matches: impl Fn(&Value) -> bool,
        ) -> Result<Value> {
            tokio::time::timeout(Duration::from_secs(10), async {
                loop {
                    let frame = socket.next().await.context("Live socket closed")??;
                    if !frame.is_text() {
                        continue;
                    }
                    let value: Value = serde_json::from_str(frame.to_text()?)?;
                    ensure!(value["type"] != "error", "Live server error: {value}");
                    if value["type"] == kind && matches(&value) {
                        return Ok(value);
                    }
                }
            })
            .await?
        }
        command(&mut socket,json!({"type":"hello_request","protocol":PROTOCOL,"token":token,"max_minor":1,"extensions":["live","instance_poses","entity_attachments","multi_view"],"ts_client":1})).await?;
        let hello = receive(&mut socket, "hello").await?;
        assert!(
            hello["extensions"]
                .as_array()
                .unwrap()
                .contains(&json!("live"))
        );
        let rec = re_sdk::RecordingStreamBuilder::new("live_websocket_app")
            .connect_grpc_opts(format!("rerun+http://{address}/proxy"))?;
        rec.set_time_sequence("frame", 0);
        rec.log("world/points", &Points3D::new([[0., 0., 0.]]))?;
        rec.flush_blocking()?;
        receive(&mut socket, "recording").await?;
        // Store metadata can activate a static scene before the first timed row arrives.
        // Wait for the actual source clock before issuing playback controls.
        receive_matching(&mut socket, "scene", |v| {
            v["timeline"] == "frame" && v["t"] == 0
        })
        .await?;
        // Leave a paused response in flight so this exercises stale state broadcasts
        // deterministically, regardless of how ingestion and socket polling interleave.
        command(&mut socket, json!({"type":"time_request","mode":"paused"})).await?;
        command(
            &mut socket,
            json!({"type":"time_request","mode":"follow_live"}),
        )
        .await?;
        // Live activation and clock promotion may already have queued paused snapshots.
        // A time frame is a state broadcast, not a correlated command response.
        let time = receive_matching(&mut socket, "time", |v| v["mode"] == "follow_live").await?;
        assert_eq!(time["mode"], "follow_live");
        receive(&mut socket, "scene").await?;
        for frame in 1..10 {
            rec.set_time_sequence("frame", frame);
            rec.log("world/points", &Points3D::new([[frame as f32, 0., 0.]]))?;
            rec.flush_blocking()?;
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
        loop {
            let scene = receive(&mut socket, "scene").await?;
            if scene["t"] == 9 {
                break;
            }
        }
        command(&mut socket, json!({"type":"time_request","mode":"paused"})).await?;
        let paused = receive_matching(&mut socket, "time", |v| v["mode"] == "paused").await?;
        assert_eq!(paused["mode"], "paused");
        assert_eq!(
            paused["t"], 9,
            "Leaving follow-live jumped back to the replay clock anchor"
        );
        assert_eq!(receive(&mut socket, "scene").await?["t"], 9);
        command(&mut socket, json!({"type":"time_request","t":0})).await?;
        let time = receive_matching(&mut socket, "time", |v| {
            v["mode"] == "paused" && v["t"] == 0
        })
        .await?;
        assert_eq!(time["mode"], "paused");
        let scene = receive(&mut socket, "scene").await?;
        assert_eq!(scene["t"], 0);
        rec.set_time_sequence("frame", 12);
        rec.log("world/points", &Points3D::new([[12., 0., 0.]]))?;
        rec.flush_blocking()?;
        let until = tokio::time::Instant::now() + Duration::from_millis(250);
        while let Ok(Some(frame)) = tokio::time::timeout_at(until, socket.next()).await {
            let frame = frame?;
            if !frame.is_text() {
                continue;
            }
            let value: Value = serde_json::from_str(frame.to_text()?)?;
            assert_ne!(
                value["type"], "scene",
                "Paused live recording replaced its complete scene"
            );
        }
        source.close()?;
        loop {
            let state = receive(&mut socket, "source_state").await?;
            if state["state"] == "closed" {
                assert_eq!(state["transport_ready"], false);
                break;
            }
        }
        command(&mut socket, json!({"type":"time_request","t":12})).await?;
        assert_eq!(receive(&mut socket, "scene").await?["t"], 12);
        socket.close(None).await?;
        Ok(())
    }
    #[test]
    fn local_pose_override_does_not_throttle_an_independent_ancestor_placement_clock() -> Result<()>
    {
        use re_sdk_types::archetypes as a;
        use rerun_xr_ingest::live::dirty::DirtySnapshot;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("independent_owner_wall_clock").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world/points", &a::Points3D::new([[0., 0., 2.]]))?;
        rec.log(
            "world/points",
            &a::InstancePoses3D::new().with_translations([[0., 0., 0.]]),
        )?;
        rec.log("world", &a::Transform3D::from_translation([1., 0., 0.]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        client.wire_minor = 1;
        client.instance_poses = true;
        client.placement_updates = true;
        client.transform_cap = 10;
        client
            .entity_rates
            .set("/world/points", "transforms", Some(1))?;
        client.scene(&mut hub)?;
        client.follow_live = true;
        let mut state = LiveClient::new()?;
        state.configure(&client, &hub)?;
        let dirty = DirtySnapshot {
            revision: 1,
            full: true,
            spatial: true,
            urgent: false,
            entities: Default::default(),
            subtrees: Default::default(),
        };
        state.scheduler.offer(&dirty, Some(0))?;
        let first = state.scheduler.prepare(0, 65536)?.unwrap();
        state.scheduler.commit(0, &first)?;
        let dirty = DirtySnapshot {
            revision: 2,
            full: false,
            entities: ["world".into()].into_iter().collect(),
            ..dirty
        };
        state.scheduler.offer(&dirty, Some(1))?;
        assert!(state.scheduler.prepare(99_999_999, 65536)?.is_none());
        let due = state
            .scheduler
            .prepare(100_000_000, 65536)?
            .context("Ancestor placement was throttled by descendant POSE override")?;
        assert!(due.deliveries.iter().any(|delivery| delivery.key.entity_idx
            == client.entities["/world/points"]
            && delivery.key.class == scene_parts::Class::Transforms as u16));
        assert_eq!(
            client.entity_rates.desired("/world/points", "transforms"),
            Some(1)
        );
        Ok(())
    }
    #[test]
    fn sdk_mixed_archetypes_have_independent_live_wall_clock_caps() -> Result<()> {
        use rerun_xr_ingest::live::dirty::DirtySnapshot;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("live_independent_caps").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world/mixed", &Points3D::new([[0., 0., 0.]]))?;
        rec.log(
            "world/mixed",
            &re_sdk_types::archetypes::Mesh3D::new([[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]])
                .with_triangle_indices([[0, 1, 2]]),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession {
            wire_minor: 1,
            entity_attachments: true,
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.scene(&mut hub)?;
        client.follow_live = true;
        let mut state = LiveClient::new()?;
        state.configure(&client, &hub)?;
        let dirty = DirtySnapshot {
            revision: 2,
            full: true,
            spatial: false,
            urgent: false,
            entities: Default::default(),
            subtrees: Default::default(),
        };
        state.scheduler.offer(&dirty, Some(123))?;
        let first = state.scheduler.prepare(0, 65536)?.unwrap();
        assert!(state.scheduler.commit(0, &first)?);
        let dirty = DirtySnapshot {
            revision: 3,
            full: false,
            entities: ["world/mixed".into()].into_iter().collect(),
            ..dirty
        };
        state.scheduler.offer(&dirty, Some(125))?;
        assert!(state.scheduler.prepare(99_999_999, 65536)?.is_none());
        let point = state.scheduler.prepare(100_000_000, 65536)?.unwrap();
        assert_eq!(point.deliveries.len(), 1);
        assert_eq!(
            point.deliveries[0].key.class,
            scene_parts::Class::Points as u16
        );
        assert!(state.scheduler.commit(100_000_000, &point)?);
        assert!(state.scheduler.prepare(499_999_999, 65536)?.is_none());
        let mesh = state.scheduler.prepare(500_000_000, 65536)?.unwrap();
        assert_eq!(mesh.deliveries.len(), 1);
        assert_eq!(
            mesh.deliveries[0].key.class,
            scene_parts::Class::Meshes as u16
        );
        Ok(())
    }
    async fn await_messages(source: &LiveSource, after: u64) -> Result<()> {
        tokio::time::timeout(Duration::from_secs(10), async {
            while source.status().log_messages <= after {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        Ok(())
    }
    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn growing_sdk_catalog_preserves_source_ids_cursor_and_resources() -> Result<()> {
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut source, address) =
            LiveSource::serve("127.0.0.1:0".parse()?, hub.clone(), LiveOptions::default())?;
        let app = App {
            adapters: Default::default(),
            geo_tiles: None,
            paged: None,
            hub,
            token: Arc::new("live-metadata-test-token-long-enough".into()),
            auto_layout: true,
            live: Some(source.handle()),
        };
        let rec = re_sdk::RecordingStreamBuilder::new("live_catalog_app_integration")
            .connect_grpc_opts(format!("rerun+http://{address}/proxy"))?;
        rec.set_time_sequence("frame", 1);
        rec.log("world/z", &Points3D::new([[1., 2., 3.]]))?;
        rec.flush_blocking()?;
        await_messages(&source, 0).await?;
        // SetStoreInfo may arrive before the point chunk.
        tokio::time::timeout(Duration::from_secs(10), async {
            loop {
                if source
                    .snapshot()
                    .is_ok_and(|s| s.recordings.iter().any(|r| !r.timelines.is_empty()))
                {
                    break;
                }
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        let mut client = ClientSession {
            live_source: Some(source.handle()),
            multi_view: true,
            wire_minor: 1,
            ..Default::default()
        };
        let frames = metadata(&app, &mut client, &source.snapshot()?)?;
        assert!(frames.iter().any(|f| f["type"] == "recording"));
        let original = client.entities["/world/z"];
        let cursor = client.time;
        let blobs = client.blobs.clone();
        let cache = client.grid_cache.clone();
        let previous = source.status().log_messages;
        rec.set_time_sequence("frame", 9);
        rec.log("world/a", &Points3D::new([[4., 5., 6.]]))?;
        rec.flush_blocking()?;
        await_messages(&source, previous).await?;
        let frames = metadata(&app, &mut client, &source.snapshot()?)?;
        assert!(
            frames
                .iter()
                .all(|f| f["type"] != "scene" && f["type"] != "recording")
        );
        assert_eq!(client.entities["/world/z"], original);
        assert_ne!(client.entities["/world/a"], original);
        assert_eq!(client.time, cursor);
        assert!(Arc::ptr_eq(&client.blobs, &blobs));
        assert!(Arc::ptr_eq(&client.grid_cache, &cache));
        let mut later = ClientSession {
            live_source: Some(source.handle()),
            ..Default::default()
        };
        let store = client.store.as_ref().unwrap();
        later.activate(&app.hub.lock().unwrap(), store.clone())?;
        assert_eq!(later.entities, client.entities);
        assert!(source.close()? < Duration::from_secs(2));
        Ok(())
    }
}
