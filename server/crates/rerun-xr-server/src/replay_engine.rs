//! Per-source replay extraction and transactional state. Socket/authentication entrypoints stay in main.
use crate::*;

#[derive(Clone)]
pub(crate) struct ClientSession {
    /// Socket-issued accepted local navigation intent, never advanced by derived ticks/imports.
    pub(crate) link_intent: u64,
    pub(crate) link_recording_epoch: u64,
    /// Explicit source activation, including reopening the same original StoreID.
    pub(crate) activation_generation: u64,
    pub(crate) network: network::State,
    pub(crate) selection_enabled: bool,
    pub(crate) selection_offers: selection_offers::Offers,
    pub(crate) entity_rates: entity_rates::EntityRates,
    pub(crate) store: Option<String>,
    pub(crate) timeline: String,
    pub(crate) time: i64,
    pub(crate) cap: u32,
    pub(crate) budget: usize,
    pub(crate) triangle_budget: usize,
    pub(crate) instance_budget: usize,
    pub(crate) mesh_cap: u32,
    pub(crate) image_cap: u32,
    pub(crate) image_pixels: usize,
    pub(crate) texture_pixels: usize,
    pub(crate) depth_cap: u32,
    pub(crate) depth_pixels: usize,
    pub(crate) depth_sources: usize,
    pub(crate) splat: splat_session::Settings,
    pub(crate) splat_epochs: std::collections::BTreeMap<String, splat_session::Epoch>,
    pub(crate) tensor_encoded: std::collections::BTreeMap<(u64, usize), tensor_session::Encoded>,
    pub(crate) tensor_slices: bool,
    pub(crate) graph: graph_session::State,
    pub(crate) geo: geo_session::State,
    pub(crate) categories: categorical_session::State,
    pub(crate) audio: audio_session::State,
    pub(crate) tables: table_session::State,
    pub(crate) tensor_controls: std::collections::BTreeMap<(u32, u32), tensor_session::Controls>,
    pub(crate) tensor_epochs: std::collections::BTreeMap<(u32, u32), tensor_session::Epoch>,
    pub(crate) volume: volume_session::Settings,
    pub(crate) volume_epochs: std::collections::BTreeMap<String, volume_session::Epoch>,
    pub(crate) volume_encoded: std::collections::BTreeMap<u64, (u64, Arc<Vec<u8>>)>,
    pub(crate) min_rate: f64,
    pub(crate) entities: HashMap<String, u32>,
    pub(crate) blobs: Arc<crate::shared_blob::BlobMap>,
    pub(crate) paging_lease: Option<Arc<rerun_xr_ingest::paging::budget::PageCharge>>,
    pub(crate) replay_prefetch: bool,
    pub(crate) blob_recency: Vec<u64>,
    pub(crate) blob_history_limit: usize,
    pub(crate) subscription_announced: bool,
    pub(crate) visible: bool,
    pub(crate) entity_attachments: bool,
    pub(crate) wire_minor: u16,
    pub(crate) rich_series: bool,
    pub(crate) series_registry: rerun_xr_ingest::rich_series::SeriesRegistry,
    pub(crate) timeline_density: bool,
    pub(crate) typed_depth: bool,
    pub(crate) video_streams: bool,
    pub(crate) video_codecs: HashSet<String>,
    pub(crate) failed_video_entities: HashMap<u32, String>,
    pub(crate) video_limit: usize,
    pub(crate) video_pixels: usize,
    pub(crate) video_texture_reservation: usize,
    pub(crate) grid_cache: Arc<Mutex<rerun_xr_ingest::grids::GridCache>>,
    pub(crate) grid_texture_overlap: usize,
    pub(crate) label_budget: usize,
    pub(crate) image_origins: Vec<String>,
    pub(crate) image_epochs:
        std::collections::BTreeMap<rerun_xr_ingest::images::ImageQuotaKey, image_admission::Epoch>,
    pub(crate) image_texture_overlap: usize,
    pub(crate) instance_poses: bool,
    pub(crate) capsule_dimensions: bool,
    pub(crate) line_radii: bool,
    pub(crate) transform_axes: bool,
    pub(crate) arrow_radii: bool,
    pub(crate) instance_picking: bool,
    pub(crate) pose_budget: usize,
    pub(crate) transform_cap: u32,
    pub(crate) native_videos: Vec<video_session::NativeVideo>,
    pub(crate) fallback_videos: Vec<video_transcode::FallbackVideo>,
    pub(crate) video_frames: Arc<video_transcode::Snapshot>,
    pub(crate) video_transcoded_cap: u32,
    pub(crate) last_density: HashMap<String, Arc<rerun_xr_ingest::density::TimelineDensity>>,
    pub(crate) placement_updates: bool,
    pub(crate) multi_view: bool,
    pub(crate) metadata_chunks: bool,
    pub(crate) recorded_blueprints: bool,
    pub(crate) recorded_plan: Option<Arc<rerun_xr_ingest::blueprint::ViewPlan>>,
    pub(crate) scope_paths: Option<std::collections::BTreeSet<String>>,
    pub(crate) spatial_video_views: std::collections::BTreeSet<u32>,
    pub(crate) shared_image_canvas: bool,
    pub(crate) canvas_memberships:
        std::collections::BTreeMap<u32, std::collections::BTreeSet<String>>,
    pub(crate) layout: Option<views::Layout>,
    pub(crate) subscribed: HashSet<u32>,
    pub(crate) plot_windows: HashMap<u32, ([i64; 2], u32)>,
    pub(crate) playback: Option<playback::PlaybackClock>,
    pub(crate) live_source: Option<rerun_xr_ingest::live::owner::LiveSourceHandle>,
    pub(crate) scene_parts: Arc<scene_parts::SceneParts>,
    pub(crate) scene_pinholes: Arc<Vec<Value>>,
    pub(crate) extraction_scope: Option<scene_parts::ExtractionScope>,
    pub(crate) live_negotiated: bool,
    pub(crate) follow_live: bool,
}
impl Default for ClientSession {
    fn default() -> Self {
        Self {
            link_intent: 0,
            link_recording_epoch: 0,
            activation_generation: 0,
            network: network::State::default(),
            selection_enabled: false,
            selection_offers: selection_offers::Offers::default(),
            entity_rates: Default::default(),
            store: None,
            timeline: String::new(),
            time: 0,
            cap: 10,
            budget: 8_000_000,
            triangle_budget: 2_000_000,
            instance_budget: 32_768,
            mesh_cap: 2,
            image_cap: 10,
            image_pixels: 921_600,
            texture_pixels: 16_777_216,
            depth_cap: 5,
            depth_pixels: 76_800,
            depth_sources: 0,
            splat: Default::default(),
            splat_epochs: Default::default(),
            tensor_encoded: Default::default(),
            tensor_slices: false,
            geo: geo_session::State::default(),
            tables: table_session::State::default(),
            categories: categorical_session::State::default(),
            audio: Default::default(),
            graph: graph_session::State {
                cap: 5,
                ..Default::default()
            },
            tensor_controls: Default::default(),
            tensor_epochs: Default::default(),
            volume: Default::default(),
            volume_epochs: Default::default(),
            volume_encoded: Default::default(),
            min_rate: 1.0,
            entities: HashMap::new(),
            blobs: Arc::new(crate::shared_blob::BlobMap::new()),
            paging_lease: None,
            replay_prefetch: false,
            blob_recency: Vec::new(),
            blob_history_limit: 256 * 1024 * 1024,
            subscription_announced: false,
            visible: true,
            entity_attachments: false,
            wire_minor: 0,
            rich_series: false,
            series_registry: Default::default(),
            timeline_density: false,
            typed_depth: false,
            video_streams: false,
            video_codecs: HashSet::new(),
            failed_video_entities: HashMap::new(),
            video_limit: 2,
            video_pixels: 921_600,
            video_texture_reservation: 0,
            grid_cache: Arc::new(Mutex::new(Default::default())),
            grid_texture_overlap: 0,
            label_budget: 200,
            image_origins: Vec::new(),
            image_epochs: Default::default(),
            image_texture_overlap: 0,
            instance_poses: false,
            capsule_dimensions: false,
            line_radii: false,
            transform_axes: false,
            arrow_radii: false,
            instance_picking: false,
            pose_budget: 256,
            transform_cap: 30,
            native_videos: Vec::new(),
            fallback_videos: Vec::new(),
            video_frames: Arc::new(video_transcode::Snapshot::default()),
            video_transcoded_cap: 5,
            last_density: HashMap::new(),
            placement_updates: false,
            multi_view: false,
            metadata_chunks: false,
            recorded_blueprints: false,
            recorded_plan: None,
            scope_paths: None,
            spatial_video_views: Default::default(),
            shared_image_canvas: false,
            canvas_memberships: Default::default(),
            layout: None,
            subscribed: HashSet::new(),
            plot_windows: HashMap::new(),
            playback: None,
            live_source: None,
            scene_parts: Arc::new(scene_parts::SceneParts::default()),
            scene_pinholes: Arc::new(Vec::new()),
            extraction_scope: None,
            live_negotiated: false,
            follow_live: false,
        }
    }
}
impl ClientSession {
    pub(crate) fn budget(&mut self, rates: Option<Value>, budgets: Option<Value>) -> Result<()> {
        let network = network::updated_budget(self, rates.as_ref(), budgets.as_ref())?;
        let splat = self
            .splat
            .updated(rates.as_ref(), budgets.as_ref(), self.min_rate)?;
        let volume = self
            .volume
            .updated(rates.as_ref(), budgets.as_ref(), self.min_rate)?;
        let mut geo_cap = self.geo.cap;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("geo")) {
            geo_cap = value
                .as_u64()
                .context("geo cap must be an integer")?
                .try_into()?;
            ensure!(
                (1..=5).contains(&geo_cap) && f64::from(geo_cap) >= self.min_rate,
                "geo cap must be1..5Hz and respect min_rates"
            );
        }
        let mut graph_cap = self.graph.cap.max(1);
        if let Some(value) = rates.as_ref().and_then(|v| v.get("graphs")) {
            let hz = value.as_u64().context("Graph rate must be unsigned")?;
            ensure!(
                (1..=5).contains(&hz) && hz as f64 >= self.min_rate,
                "Graph rate must be min_rates..=5Hz"
            );
            graph_cap = hz as u32;
        }
        let mut pose_budget = self.pose_budget;
        let mut transform_cap = self.transform_cap;
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_instance_poses")) {
            pose_budget = value
                .as_u64()
                .context("max_instance_poses must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=32768).contains(&pose_budget),
                "max_instance_poses must be 1..=32768"
            );
        }
        if let Some(value) = rates.as_ref().and_then(|v| v.get("transforms")) {
            transform_cap = value
                .as_u64()
                .context("transforms must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=30).contains(&transform_cap) && f64::from(transform_cap) >= self.min_rate,
                "transforms must be min_rates..=30"
            );
        }
        let mut video_transcoded_cap = self.video_transcoded_cap;
        if let Some(value) = rates
            .as_ref()
            .and_then(|rates| rates.get("video_transcoded"))
        {
            video_transcoded_cap = value
                .as_u64()
                .context("video_transcoded must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=5).contains(&video_transcoded_cap)
                    && f64::from(video_transcoded_cap) >= self.min_rate,
                "video_transcoded must be min_rates..=5"
            );
        }
        let mut video_limit = self.video_limit;
        let mut video_pixels = self.video_pixels;
        if let Some(budgets) = &budgets {
            if let Some(value) = budgets.get("max_video_streams") {
                video_limit = value
                    .as_u64()
                    .context("max_video_streams must be unsigned")?
                    .try_into()?;
                ensure!(video_limit <= 8, "max_video_streams must be 0..=8");
            }
            if let Some(value) = budgets.get("max_video_px") {
                video_pixels = value
                    .as_u64()
                    .context("max_video_px must be unsigned")?
                    .try_into()?;
                ensure!(
                    (1..=2_304_000).contains(&video_pixels),
                    "max_video_px must be 1..=2304000"
                );
            }
        }
        let mut instance_budget = self.instance_budget;
        if let Some(value) = budgets
            .as_ref()
            .and_then(|value| value.get("max_instances"))
        {
            instance_budget = value
                .as_u64()
                .context("max_instances must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=32_768).contains(&instance_budget),
                "max_instances must be 1..=32768 for this client residency budget"
            );
        }
        let mut label_budget = self.label_budget;
        if let Some(value) = budgets.as_ref().and_then(|budget| budget.get("max_labels")) {
            label_budget = value
                .as_u64()
                .context("max_labels must be unsigned")?
                .try_into()?;
            ensure!(
                (1..=200).contains(&label_budget),
                "max_labels must be 1..=200"
            );
        }
        let mut mesh_cap = self.mesh_cap;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("meshes")) {
            let hz = value.as_f64().context("meshes rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 2. && hz.fract() == 0.,
                "Mesh rate must be an integer between min_rates and 2 Hz"
            );
            mesh_cap = hz as u32;
        }
        let mut image_cap = self.image_cap;
        let mut image_pixels = self.image_pixels;
        let mut texture_pixels = self.texture_pixels;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("images")) {
            let hz = value.as_f64().context("images rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 10. && hz.fract() == 0.,
                "Image rate must be an integer between min_rates and 10 Hz"
            );
            image_cap = hz as u32;
        }
        for (name, target, limit) in [
            ("max_image_px", &mut image_pixels, 921_600),
            ("max_texture_px", &mut texture_pixels, 16_777_216),
        ] {
            if let Some(value) = budgets.as_ref().and_then(|v| v.get(name)) {
                *target = value
                    .as_u64()
                    .with_context(|| format!("{name} must be an unsigned integer"))?
                    .try_into()?;
                ensure!((1..=limit).contains(target), "{name} must be 1..={limit}");
            }
        }
        let mut cap = self.cap;
        let mut budget = self.budget;
        let mut triangle_budget = self.triangle_budget;
        let mut depth_cap = self.depth_cap;
        let mut depth_pixels = self.depth_pixels;
        if let Some(value) = rates.as_ref().and_then(|v| v.get("depth")) {
            let hz = value.as_f64().context("depth rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 5. && hz.fract() == 0.,
                "Depth rate must be an integer between min_rates and 5 Hz"
            );
            depth_cap = hz as u32;
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_depth_px")) {
            depth_pixels = value
                .as_u64()
                .context("max_depth_px must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=76_800).contains(&depth_pixels),
                "max_depth_px must be 1..=76800 per image"
            );
        }
        if let Some(value) = rates.as_ref().and_then(|v| v.get("points")) {
            let hz = value.as_f64().context("points rate must be numeric")?;
            ensure!(
                hz.is_finite() && hz >= self.min_rate && hz <= 10.0 && hz.fract() == 0.0,
                "This checkpoint accepts integer point rates between min_rates and 10 Hz"
            );
            cap = hz as u32;
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_points")) {
            budget = value
                .as_u64()
                .context("max_points must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=8_000_000).contains(&budget),
                "max_points must be 1..=8000000"
            );
        }
        if let Some(value) = budgets.as_ref().and_then(|v| v.get("max_triangles")) {
            triangle_budget = value
                .as_u64()
                .context("max_triangles must be an unsigned integer")?
                .try_into()?;
            ensure!(
                (1..=2_000_000).contains(&triangle_budget),
                "max_triangles must be 1..=2000000"
            );
        }
        ensure!(
            mesh_cap as f64 >= self.min_rate,
            "Mesh cap is below min_rates"
        );
        self.network = network;
        self.volume = volume;
        self.splat = splat;
        self.pose_budget = pose_budget;
        self.transform_cap = transform_cap;
        self.instance_budget = instance_budget;
        self.graph.cap = graph_cap;
        self.geo.cap = geo_cap;
        self.mesh_cap = mesh_cap;
        self.image_cap = image_cap;
        self.image_pixels = image_pixels;
        self.texture_pixels = texture_pixels;
        self.geo.pixel_limit = (texture_pixels / 4).min(4 * 1024 * 1024);
        self.triangle_budget = triangle_budget;
        self.label_budget = label_budget;
        self.depth_cap = depth_cap;
        self.depth_pixels = depth_pixels;
        self.cap = cap;
        self.budget = budget;
        self.video_transcoded_cap = video_transcoded_cap;
        self.video_limit = video_limit;
        self.video_pixels = video_pixels;
        Ok(())
    }
    pub(crate) fn density_frames(&mut self, hub: &StoreHub) -> Result<Vec<Value>> {
        if !self.timeline_density {
            return Ok(Vec::new());
        }
        let store = self.store.as_ref().context("No active recording")?;
        let mut frames = Vec::new();
        for info in hub
            .timeline_info(store)?
            .into_iter()
            .filter(|info| info.navigation.is_none())
        {
            let density =
                hub.timeline_density(store, &info.name, rerun_xr_ingest::density::DEFAULT_BINS)?;
            if self
                .last_density
                .get(&info.name)
                .is_none_or(|previous| !Arc::ptr_eq(previous, &density))
            {
                frames.push(json!({"type":"timeline_density","timeline":density.timeline,"bins":density.bins}));
                self.last_density.insert(info.name, density);
            }
        }
        Ok(frames)
    }
    pub(crate) fn activate(&mut self, hub: &StoreHub, store: String) -> Result<Vec<Value>> {
        self.categories.clear_controls();
        ensure!(
            hub.catalog()
                .iter()
                .any(|entry| entry.recording && entry.store_id == store),
            "Unknown recording"
        );
        let next_activation = self
            .activation_generation
            .checked_add(1)
            .context("Recording activation generation exhausted")?;
        let timelines = hub.timeline_info(&store)?;
        let timeline = timelines
            .iter()
            .find(|t| t.name == "frame")
            .or_else(|| timelines.iter().find(|t| t.name == "recording"))
            .or_else(|| timelines.iter().find(|t| t.name == "message_log_time"))
            .or_else(|| timelines.iter().find(|t| t.name == "log_time"))
            .or_else(|| timelines.iter().find(|t| t.time_type == "temporal"))
            .or_else(|| timelines.first())
            .context("Recording has no temporal data")?;
        self.failed_video_entities.clear();
        self.timeline = timeline.name.clone();
        self.time = timeline.range[0];
        self.playback = Some(playback::PlaybackClock::new(
            timeline.range,
            self.time,
            timeline.time_type == "temporal",
            std::time::Instant::now(),
        )?);
        let layout = if self.recorded_blueprints {
            views::Layout::recorded_from_hub(hub, &store)?
        } else {
            views::Layout::from_hub(hub, &store)?
        };
        self.depth_sources = layout.depth_views.len();
        self.image_origins = layout
            .image_views
            .iter()
            .map(|(_, path)| path.clone())
            .collect();
        self.layout = if self.multi_view { Some(layout) } else { None };
        self.subscribed = self
            .layout
            .as_ref()
            .map(|layout| layout.initial_subscriptions())
            .transpose()?
            .unwrap_or_else(|| HashSet::from([0]));
        self.subscription_announced = false;
        self.plot_windows.clear();
        self.series_registry = Default::default();
        self.store = Some(store.clone());
        self.visible = true;
        self.blob_recency.clear();
        self.blobs = Arc::new(crate::shared_blob::BlobMap::new());
        self.paging_lease = None;
        self.selection_offers.clear();
        self.entities.clear();
        self.entity_rates = Default::default();
        self.scene_parts = Arc::new(scene_parts::SceneParts::default());
        self.scene_pinholes = Arc::new(Vec::new());
        self.extraction_scope = None;
        self.follow_live = false;
        self.image_epochs.clear();
        self.splat_epochs.clear();
        self.graph.clear();
        self.audio.reset();
        self.geo.clear();
        self.tensor_encoded.clear();
        self.tensor_controls.clear();
        self.tensor_epochs.clear();
        self.volume_epochs.clear();
        self.volume_encoded.clear();
        self.grid_cache = Arc::new(Mutex::new(rerun_xr_ingest::grids::GridCache::default()));
        self.last_density.clear();
        let source_entities = self.entity_catalog(hub, &store)?;
        let application_id = hub
            .recordings()
            .find(|(id, _)| id.to_string() == store)
            .context("Missing active recording")?
            .0
            .application_id()
            .to_string();
        let mut frames = vec![
            json!({"type":"recording", "store_id":store,"application_id":application_id, "timelines":timelines, "history_truncated":false,"image_activity_timeline":self.timeline,"image_activity":hub.image_activity(&store,&self.timeline)?,
            "source_id":if self.live_source.is_some() {Some("live")} else {None},
            "upstream_history_complete":if self.live_source.is_some() {None} else {Some(true)},
            "entities":source_entities}),
        ];
        frames.extend(self.density_frames(hub)?);
        self.activation_generation = next_activation;
        Ok(frames)
    }
    pub(crate) fn scene(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        network::scene(self, hub)
    }
    pub(crate) fn scene_unmetered(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        let overrides = self.entity_rates.all().clone();
        rerun_xr_ingest::with_entity_rate_overrides(&overrides, || {
            if !self.visible || !self.placement_updates {
                return self.scene_scoped(hub);
            }
            let store = self.store.clone().context("No active recording")?;
            let timeline = self.timeline.clone();
            let cursor = self.time;
            let cap = self.transform_cap;
            hub.with_transform_clock(&store, &timeline, cursor, cap, |hub| self.scene_scoped(hub))
        })
    }
    pub(crate) fn scene_scoped(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        if self
            .layout
            .as_ref()
            .is_some_and(|layout| layout.recorded.is_some())
        {
            return recorded_views::scene(self, hub);
        }
        self.scene_auto(hub)
    }
    pub(crate) fn scene_auto(&mut self, hub: &mut StoreHub) -> Result<Vec<Value>> {
        if let Some(layout) = &self.layout {
            layout.validate_subscriptions(&self.subscribed)?;
        }
        let mut density_frames = self.density_frames(hub)?;
        let selected_store = self.store.clone();
        let store = selected_store.as_ref().context("No active recording")?;
        self.video_texture_reservation = 0;
        self.grid_texture_overlap = 0;
        self.image_texture_overlap = 0;
        if let Some(scope) = &self.extraction_scope {
            self.native_videos
                .retain(|video| !scope.allows(scene_parts::Class::Video, &video.source.path));
            self.fallback_videos
                .retain(|video| !scope.allows(scene_parts::Class::Video, &video.source.path));
            self.video_texture_reservation = self
                .native_videos
                .iter()
                .map(|video| {
                    let width = usize::from(video.source.width);
                    let height = usize::from(video.source.height);
                    width * height + width.div_ceil(2) * height.div_ceil(2)
                })
                .sum();
        } else {
            self.native_videos.clear();
            self.fallback_videos.clear();
        }
        self.network.native_costs.retain(|id, _| {
            self.native_videos
                .iter()
                .any(|video| video.entity_idx == *id)
        });
        if !self.visible {
            // Hidden views retain their last scene/blob set and only receive cursor facts.
            density_frames.push(
                json!({"type":"time","timeline":self.timeline,"t":self.time,"mode":if self.follow_live {"follow_live"} else if self.playback.as_ref().is_some_and(|clock|clock.playing()) {"playing"} else {"paused"},"speed":self.playback.as_ref().map(|clock|clock.speed()).unwrap_or(1.0),"ts_server":now()}),
            );
            return Ok(density_frames);
        }
        let spatial_visible = self.layout.is_none() || self.subscribed.contains(&0);
        let mut blobs = crate::shared_blob::BlobMap::new();
        let all_paths = hub
            .catalog()
            .into_iter()
            .find(|recording| recording.store_id == *store)
            .context("Unknown active recording")?
            .entities;
        self.refresh_entity_ids(hub, store, &all_paths)?;
        let all_paths = all_paths
            .into_iter()
            .filter(|path| {
                self.scope_paths
                    .as_ref()
                    .is_none_or(|scope| scope.contains(path))
            })
            .collect::<Vec<_>>();
        let retained = if let Some(scope) = &self.extraction_scope {
            self.scene_parts
                .retained_footprint(&scope.due, &self.blobs)?
        } else {
            scene_parts::Footprint::default()
        };
        let point_available = self
            .budget
            .checked_sub(retained.points)
            .context("Retained point views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let triangle_available = self
            .triangle_budget
            .checked_sub(retained.triangles)
            .context("Retained mesh views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let instance_available = self
            .instance_budget
            .checked_sub(retained.instances)
            .context("Retained primitive views exceed budget")?
            / self
                .recorded_plan
                .as_ref()
                .map_or(1, |plan| plan.spatial().count().max(1));
        let poses = pose_session::prepare(self, hub, spatial_visible, &all_paths, &mut blobs)?;
        let scope = self.extraction_scope.clone();
        let options_for = |classes: &[scene_parts::Class]| {
            scope.as_ref().map_or_else(
                || poses.options.clone(),
                |scope| scope.geometry_options(&poses.options, classes),
            )
        };
        let splat_options = options_for(&[scene_parts::Class::Splats]);
        let volume_options = options_for(&[scene_parts::Class::Volumes]);
        let points_options = options_for(&[scene_parts::Class::Points]);
        let meshes_options = options_for(&[scene_parts::Class::Meshes]);
        let mut auxiliary_options =
            options_for(&[scene_parts::Class::Points, scene_parts::Class::Meshes]);
        if let Some(scope) = &scope {
            auxiliary_options.mesh_paths = Some(
                scope
                    .paths_by_class
                    .get(&scene_parts::Class::Meshes)
                    .cloned()
                    .unwrap_or_default(),
            );
            auxiliary_options.primitive_paths = Some(
                scope
                    .paths_by_class
                    .get(&scene_parts::Class::Points)
                    .cloned()
                    .unwrap_or_default(),
            );
        }
        let video_entities = video_session::scene_videos(self, hub, &mut blobs)?;
        let (coordinates, extracted) = if spatial_visible {
            hub.points_at_with_options(store, &self.timeline, self.time, self.cap, &points_options)?
        } else {
            (
                hub.view_coordinates(store, &self.timeline, self.time)?,
                Vec::new(),
            )
        };
        let point_paths = extracted.iter().map(|e| e.path.clone()).collect();
        let cameras = if spatial_visible && !self.typed_depth {
            hub.cameras_at(
                store,
                &self.timeline,
                self.time,
                self.depth_cap,
                self.depth_pixels,
                &point_paths,
            )?
        } else {
            Vec::new()
        };
        // Bound panel, requested, in-flight and completed snapshots in the same 16 MiB arena.
        let depth_sources = self
            .layout
            .as_ref()
            .map(|layout| {
                layout
                    .depth_views
                    .iter()
                    .filter(|(view, _)| spatial_visible || self.subscribed.contains(view))
                    .count()
            })
            .unwrap_or(self.depth_sources)
            .max(1);
        let typed_pixels = self.depth_pixels.min(
            (4 * 1024 * 1024 / depth_sources / 12)
                .saturating_sub(16)
                .max(1),
        );
        let typed_cameras = if self.typed_depth
            && (spatial_visible
                || self.layout.as_ref().is_some_and(|layout| {
                    layout
                        .depth_views
                        .iter()
                        .any(|(view, _)| self.subscribed.contains(view))
                })) {
            let mut excluded = recorded_views::excluded(self, hub);
            if !spatial_visible && let Some(layout) = &self.layout {
                for (view, path) in &layout.depth_views {
                    if !self.subscribed.contains(view) {
                        excluded.insert(path.clone());
                    }
                }
            }
            if let Some(scope) = &scope {
                excluded.extend(
                    all_paths
                        .iter()
                        .filter(|path| !scope.allows(scene_parts::Class::Depth, path))
                        .cloned(),
                );
            }
            hub.cameras_at_typed_for_views(
                store,
                &self.timeline,
                self.time,
                self.depth_cap,
                typed_pixels,
                &excluded,
                spatial_visible,
            )?
        } else {
            Vec::new()
        };
        let mut slow_clouds: HashMap<_, _> =
            if self.typed_depth && spatial_visible && self.image_cap < self.depth_cap {
                hub.cameras_at_typed(
                    store,
                    &self.timeline,
                    self.time,
                    self.image_cap,
                    typed_pixels,
                    &recorded_views::excluded(self, hub),
                )?
                .into_iter()
                .filter_map(|entity| entity.panel.map(|panel| (entity.path, panel)))
                .collect()
            } else {
                HashMap::new()
            };
        ensure!(
            typed_cameras.iter().filter(|e| e.panel.is_some()).count() <= 32,
            "More than 32 visible depth images exceed the replay limit"
        );
        ensure!(
            cameras.iter().filter(|e| e.depth.is_some()).count() <= 32,
            "More than 32 visible depth images exceed the local replay limit"
        );
        let camera_paths: HashSet<_> = cameras
            .iter()
            .map(|e| e.path.clone())
            .chain(typed_cameras.iter().map(|e| e.path.clone()))
            .collect();
        let mut image_excluded: std::collections::BTreeSet<String> = cameras
            .iter()
            .filter(|e| e.pinhole.is_none())
            .map(|e| e.path.clone())
            .collect();
        if !spatial_visible && let Some(layout) = &self.layout {
            for (view, path) in &layout.image_views {
                if !self.subscribed.contains(view) {
                    image_excluded.insert(path.clone());
                }
            }
        }
        if let Some(scope) = &scope {
            image_excluded.extend(
                all_paths
                    .iter()
                    .filter(|path| !scope.allows(scene_parts::Class::Images, path))
                    .cloned(),
            );
        }
        let image_candidates = hub.image_candidates_at(
            store,
            &self.timeline,
            self.time,
            self.image_cap,
            &image_excluded,
        )?;
        let image_paths: HashSet<_> = image_candidates.iter().map(|c| c.path.clone()).collect();
        let video_paths: HashSet<_> = self
            .layout
            .as_ref()
            .map(|layout| {
                layout
                    .video_views
                    .iter()
                    .map(|(_, path)| path.clone())
                    .collect()
            })
            .unwrap_or_default();
        let converted_panels = if self.rich_series {
            self.layout
                .as_ref()
                .map(|layout| {
                    layout
                        .document_views
                        .iter()
                        .map(|(_, path)| path.clone())
                        .chain(
                            layout
                                .text_log_views
                                .iter()
                                .flat_map(|(_, paths)| paths.iter().cloned()),
                        )
                        .chain(
                            layout
                                .plot_views
                                .iter()
                                .flat_map(|view| view.paths.iter().cloned()),
                        )
                        .collect()
                })
                .unwrap_or_default()
        } else {
            std::collections::BTreeSet::new()
        };
        let mut auxiliary = if spatial_visible {
            hub.auxiliary_at_with_panel_paths(
                store,
                &self.timeline,
                self.time,
                &point_paths,
                self.cap,
                self.mesh_cap,
                Some(&auxiliary_options),
                &converted_panels,
            )?
            .into_iter()
            .filter(|e| {
                !e.archetypes.iter().all(|kind| {
                    (camera_paths.contains(&e.path) && kind == "rerun.archetypes.Pinhole")
                        || (image_paths.contains(&e.path)
                            && matches!(
                                kind.as_str(),
                                "rerun.archetypes.Image"
                                    | "rerun.archetypes.EncodedImage"
                                    | "rerun.archetypes.DepthImage"
                            ))
                        || (video_paths.contains(&e.path)
                            && matches!(
                                kind.as_str(),
                                "rerun.archetypes.VideoStream"
                                    | "rerun.archetypes.AssetVideo"
                                    | "rerun.archetypes.VideoFrameReference"
                            ))
                })
            })
            .filter(|e| {
                self.layout.as_ref().is_none_or(|layout| {
                    !layout
                        .plot_views
                        .iter()
                        .any(|view| view.paths.contains(&e.path))
                })
            })
            .collect::<Vec<_>>()
        } else {
            Vec::new()
        };
        let quotas = rerun_xr_scene::density_quotas(
            &extracted
                .iter()
                .map(|e| e.points.len().saturating_mul(poses.copies(&e.path)))
                .collect::<Vec<_>>(),
            point_available,
        )?;
        let assets = if spatial_visible {
            hub.assets_at_with_frame(
                store,
                &self.timeline,
                self.time,
                meshes_options.visible_paths.as_ref(),
                self.mesh_cap,
                2_000_000,
                poses.options.canonical_meshes,
            )?
        } else {
            Vec::new()
        };
        let mut material_textures = std::collections::BTreeMap::new();
        for texture in auxiliary
            .iter()
            .filter_map(|entity| entity.mesh.as_ref())
            .chain(assets.iter().flat_map(|asset| asset.meshes.iter()))
            .filter_map(|mesh| mesh.texture.as_ref())
        {
            let id = blob_id(*b"IMG ", &texture.encode_texture()?);
            material_textures.insert(id, texture.width as usize * texture.height as usize);
        }
        let material_texture_pixels: usize = material_textures.values().sum();
        let video_pixels: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"IMG ") && frame.get(28) != Some(&5))
            .map(|frame| {
                usize::from(u16::from_le_bytes([frame[24], frame[25]]))
                    * usize::from(u16::from_le_bytes([frame[26], frame[27]]))
            })
            .sum();
        let geo_texture_reservation = geo_session::texture_reservation(self)?;
        let texture_available = self
            .texture_pixels
            .checked_sub(
                material_texture_pixels
                    + video_pixels
                    + self.video_texture_reservation
                    + retained.texture_pixels
                    + geo_texture_reservation,
            )
            .context("Material and video textures exceed max_texture_px")?;
        let grid_candidates =
            grid_session::raster_candidates(self, hub, spatial_visible, &meshes_options)?;
        let (images, grid_quotas, grid_pixels) = image_admission::admit(
            self,
            hub,
            &image_candidates,
            &grid_candidates,
            texture_available,
            &image_excluded,
            &meshes_options,
        )?;
        let grid_plan = grid_session::prepare(
            self,
            hub,
            spatial_visible,
            grid_pixels,
            &meshes_options,
            Some(&grid_quotas),
        )?;
        auxiliary.retain(|entity| !grid_plan.replaces(entity));
        let (mesh_quotas, voxel_quotas) = grid_session::allocate_with_poses(
            &grid_plan,
            &auxiliary,
            &assets,
            triangle_available,
            &poses,
        )?;
        let mut instance_quotas = rerun_xr_scene::density_quotas(
            &auxiliary
                .iter()
                .filter(|entity| {
                    !entity.instances.is_empty()
                        || entity.capsules.is_some()
                        || self.transform_axes
                            && entity
                                .archetypes
                                .iter()
                                .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                })
                .map(|entity| {
                    entity
                        .instances
                        .iter()
                        .map(|tile| tile.instances.len())
                        .sum::<usize>()
                        + entity.capsules.as_ref().map_or(0, |c| c.0.len())
                        + if self.transform_axes {
                            entity
                                .provenance
                                .as_ref()
                                .and_then(|value| value["axis_frames"].as_array())
                                .map_or(0, |frames| frames.len())
                        } else {
                            0
                        }
                })
                .collect::<Vec<_>>(),
            instance_available,
        )?
        .into_iter();
        let mut mesh_quotas = mesh_quotas.into_iter();
        let mut entities = poses.suppressed.iter().map(|(path,reason)|json!({"entity_idx":self.entities[path],"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":path,"reason":reason,"rate_class":"transforms"}})).collect::<Vec<_>>();
        let mut decimated = Vec::new();
        let mut pinholes = Vec::new();
        for (entity, rendered_quota) in extracted.into_iter().zip(quotas) {
            let copies = poses.copies(&entity.path);
            let quota = rendered_quota / copies;
            ensure!(
                entity.points.is_empty() || quota > 0,
                "Point budget cannot retain every posed cloud"
            );
            if !self.visible {
                continue;
            }
            let entity_idx = self.entities[&entity.path];
            let source = entity.points.len();
            let tiles = if self.wire_minor >= 1 {
                entity.encoded_tiles(quota)?
            } else {
                rerun_xr_scene::point_tiles(&rerun_xr_scene::reduce_points(&entity.points, quota))?
                    .iter()
                    .map(|tile| Ok((0, PointTile::encode(tile, 0.01)?)))
                    .collect::<Result<Vec<_>>>()?
            };
            let mut ids = Vec::new();
            for (minor, payload) in tiles {
                let id = blob_id(*b"PNTS", &payload);
                let frame = Header {
                    fourcc: *b"PNTS",
                    minor: minor as u16,
                    flags: 0,
                    blob_id: id,
                    entity_idx,
                    payload_len: payload.len() as u32,
                }
                .encode(&payload)?;
                ids.push(id);
                blobs.insert(id, frame);
            }
            if entity.delivered_hz < entity.source_hz || quota < source {
                decimated.push(entity_idx);
            }
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":if source==0 && entity.reason.is_some(){"unsupported"}else{"points"},"blob_ids":ids,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                "params":{"root_from_geometry":entity.root_from_geometry,"rate_class":"points","entity_path":entity.path,"sample_time":entity.sample_time,"reason":entity.reason,"radius_fallback_m":if self.wire_minor==0 {Some(0.01)} else {None},"radius_semantics":if self.wire_minor>=1 {"recorded or Rerun default; signed world/UI radii"} else {"legacy uniform world radius"}},
                "rate":{"delivered_hz":entity.delivered_hz,"source_hz":entity.source_hz},"density":{"delivered":quota*copies,"source":source*copies,"unit":"points"}}));
        }
        for part in entities.iter_mut().filter(|p| p["kind"] == "points") {
            let path = part["params"]["entity_path"]
                .as_str()
                .unwrap_or_default()
                .to_owned();
            let mut resources = Vec::new();
            if part["params"]["root_from_geometry"].is_null() {
                part["params"]
                    .as_object_mut()
                    .unwrap()
                    .remove("root_from_geometry");
            }
            poses.attach(&path, &mut part["params"], &mut resources);
            part["resource_blob_ids"] = json!(resources);
        }
        let color_temporal = hub
            .timeline_info(store)?
            .iter()
            .any(|timeline| timeline.name == self.timeline && timeline.time_type == "temporal");
        let color_tolerance = if color_temporal { 34_000_000 } else { 0 };
        for entity in typed_cameras {
            let entity_idx = self.entities[&entity.path];
            if let Some(projection) = &entity.pinhole {
                pinholes.push(json!({"entity_idx":entity_idx,"entity_path":entity.path,"projection":projection}));
            }
            if spatial_visible && let Some(tile) = entity.frustum {
                let (tile, root) = if self.placement_updates {
                    let projection = entity
                        .pinhole
                        .as_ref()
                        .context("Pinhole frustum missing canonical calibration")?;
                    let (tile, root) = placement_session::frustum(&tile, projection)?;
                    (tile, Some(root))
                } else {
                    (tile, None)
                };
                let payload = tile.encode()?;
                let id = blob_id(*b"LINE", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"LINE",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"lines","blob_ids":[id],"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                    "params":{"entity_path":entity.path,"role":"pinhole_frustum","rate_class":"depth","root_from_geometry":root},"rate":{"source_hz":0.,"delivered_hz":0.},"density":{"source":16,"delivered":16,"unit":"vertices"}}));
            }
            if !self.placement_updates
                && let Some(part) = entities
                    .last_mut()
                    .filter(|part| part["params"]["role"] == "pinhole_frustum")
            {
                part["params"]
                    .as_object_mut()
                    .unwrap()
                    .remove("root_from_geometry");
            }
            if let Some(panel) = entity.panel {
                let base = scalar_record(
                    &entity.path,
                    entity_idx,
                    &panel,
                    self.layout.is_none(),
                    &mut blobs,
                )?;
                if panel.delivered_hz < panel.source_hz || panel.tile.pixels() < panel.source_pixels
                {
                    decimated.push(entity_idx);
                }
                if spatial_visible {
                    let cloud_panel = slow_clouds.remove(&entity.path);
                    let sample = cloud_panel.as_ref().unwrap_or(&panel);
                    if let Some(projection) = &sample.projection {
                        let mut cloud =
                            scalar_record(&entity.path, entity_idx, sample, false, &mut blobs)?;
                        cloud["kind"] = json!("depth");
                        cloud["params"].as_object_mut().unwrap().extend(
                            serde_json::to_value(projection)?
                                .as_object()
                                .unwrap()
                                .clone(),
                        );
                        let color = if let Some(camera_path) = &sample.registration_camera_path {
                            hub.registered_color_at(
                                store,
                                &self.timeline,
                                sample.sample_time,
                                camera_path,
                                sample.source_resolution,
                                sample.registration_image_from_pixel,
                                self.image_pixels,
                                color_tolerance,
                            )?
                        } else {
                            None
                        };
                        if let Some(image) = color
                            && let Some(tile) = image.tile
                        {
                            let payload = tile.encode()?;
                            let color_id = blob_id(*b"IMG ", &payload);
                            blobs.insert(
                                color_id,
                                Header {
                                    fourcc: *b"IMG ",
                                    minor: 0,
                                    flags: 0,
                                    blob_id: color_id,
                                    entity_idx,
                                    payload_len: payload.len() as u32,
                                }
                                .encode(&payload)?,
                            );
                            cloud["resource_blob_ids"] = json!([color_id]);
                            cloud["params"]["color_blob_id"] = json!(color_id);
                            cloud["params"]["color_sample_time"] = json!(image.sample_time);
                            cloud["params"]["color_depth_sample_time"] = json!(sample.sample_time);
                            cloud["params"]["color_max_delta_ns"] = if color_temporal {
                                json!(color_tolerance)
                            } else {
                                Value::Null
                            };
                            cloud["params"]["color_max_delta_source"] = json!(color_tolerance);
                            cloud["params"]["color_entity_path"] = json!(image.path);
                            cloud["params"]["color_registration"] = json!(
                                "matching source pinhole, dimensions and image affine; nearest original RGB row within 34 ms, earlier wins ties; selected median's source pixel"
                            );
                        } else {
                            cloud["params"]["color_registration_reason"] = json!(
                                "No unambiguous, calibrated same-pixel RGB sample within 34 ms of the selected depth row"
                            );
                        }
                        cloud["params"]["registration_rate_cap"] =
                            json!(self.image_cap.min(self.depth_cap));
                        cloud["params"]["invalid_sample_count"] = json!(sample.invalid_samples);
                        cloud["params"]["reduction_method"] =
                            json!("lower-median-positive-finite-source-pixel");
                        entities.push(cloud);
                    } else if self.layout.is_some() {
                        entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":entity.path,"reason":sample.cloud_reason,"rate_class":"depth"}}));
                    }
                }
                entities.push(base);
            } else if let Some(reason) = entity.reason
                && spatial_visible
            {
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":"unsupported","blob_ids":[],"params":{"entity_path":entity.path,"reason":reason,"rate_class":"depth"}}));
            }
        }
        for entity in cameras {
            let entity_idx = self.entities[&entity.path];
            let mut ids = Vec::new();
            let mut params = json!({"entity_path":entity.path,"archetypes":entity.archetypes,"reason":entity.reason,"rate_class":"depth"});
            let (kind, source, delivered, unit, source_hz, delivered_hz) = if let Some(cloud) =
                entity.depth
            {
                let payload = cloud.tile.encode()?;
                let id = blob_id(*b"DPTH", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"DPTH",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                params.as_object_mut().unwrap().extend(
                    serde_json::to_value(cloud.projection)?
                        .as_object()
                        .unwrap()
                        .clone(),
                );
                params["source_format"] = json!(cloud.source_format);
                params["source_meter"] = json!(cloud.source_meter);
                params["output_quantization_step"] = json!(1. / cloud.tile.meter);
                params["invalid_sample_count"] = json!(cloud.invalid_samples);
                params["reduction_method"] = json!("lower-median-valid-block");
                params["sample_time"] = json!(cloud.sample_time);
                params["density_method"] =
                    json!("lower median of valid depths in square blocks; top-left anchor");
                if cloud.delivered_hz < cloud.source_hz
                    || cloud.tile.values.len() < cloud.source_pixels
                {
                    decimated.push(entity_idx);
                }
                (
                    "depth",
                    cloud.source_pixels,
                    cloud.tile.values.len(),
                    "pixels",
                    cloud.source_hz,
                    cloud.delivered_hz,
                )
            } else if let Some(tile) = entity.frustum {
                let (tile, root) = if self.placement_updates {
                    let projection = entity
                        .pinhole
                        .as_ref()
                        .context("Pinhole frustum missing canonical calibration")?;
                    let (tile, root) = placement_session::frustum(&tile, projection)?;
                    (tile, Some(root))
                } else {
                    (tile, None)
                };
                if let Some(root) = root {
                    params["root_from_geometry"] = json!(root);
                }
                let payload = tile.encode()?;
                let id = blob_id(*b"LINE", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"LINE",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                if let Some(pinhole) = entity.pinhole {
                    pinholes.push(json!({"entity_idx":entity_idx,"entity_path":entity.path,"projection":pinhole}));
                }
                params["role"] = json!("pinhole_frustum");
                params["rate_reason"] =
                    json!("pinhole frustum rates and caps are pending; exact paused query");
                ("lines", 16, 16, "vertices", 0., 0.)
            } else {
                ("unsupported", 0, 0, "pixels", 0., 0.)
            };
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":params,
                "rate":{"source_hz":source_hz,"delivered_hz":delivered_hz},"density":{"source":source,"delivered":delivered,"unit":unit}}));
        }
        let image_links: Vec<(String, u32)> = images
            .iter()
            .filter_map(|image| {
                image
                    .camera_path
                    .clone()
                    .map(|path| (path, self.entities[&image.path]))
            })
            .collect();
        for entity in images {
            let entity_idx = self.entities[&entity.path];
            let mut ids = Vec::new();
            let source = entity.source_resolution[0] * entity.source_resolution[1]
                + entity
                    .layers
                    .iter()
                    .map(|l| l.source_resolution[0] * l.source_resolution[1])
                    .sum::<usize>();
            let mut delivered = 0;
            let mut resolution = [0, 0];
            let kind = if let Some(tile) = entity.tile {
                resolution = [tile.width, tile.height];
                delivered = tile.width as usize * tile.height as usize;
                let payload = tile.encode()?;
                let id = blob_id(*b"IMG ", &payload);
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"IMG ",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                ids.push(id);
                "image"
            } else {
                "unsupported"
            };
            let mut resources = Vec::new();
            let mut layers = Vec::new();
            for layer in entity.layers {
                delivered += layer.tile.width as usize * layer.tile.height as usize;
                let payload = layer.tile.encode()?;
                let id = blob_id(*b"IMG ", &payload);
                blobs.entry(id).or_insert(
                    Header {
                        fourcc: *b"IMG ",
                        minor: 0,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len().try_into()?,
                    }
                    .encode(&payload)?
                    .into(),
                );
                resources.push(id);
                layers.push(json!({"blob_id":id,"source_kind":layer.source_kind,"sample_time":layer.sample_time,"source_resolution":layer.source_resolution,"opacity":layer.opacity,"draw_order":layer.draw_order,"filter":layer.filter,"image_from_pixel":layer.image_from_pixel,"source_hz":layer.source_hz,"delivered_hz":layer.delivered_hz,"density_method":layer.density_method,"source_range":layer.source_range,"source_format":layer.source_format}));
            }
            let mut params = json!({"entity_path":entity.path,"reason":entity.reason,"sample_time":entity.sample_time,"resolution":resolution,"source_resolution":entity.source_resolution,"opacity":entity.opacity,"filter":entity.filter,
                "source_kind":entity.source_kind,"draw_order":entity.draw_order,"image_from_pixel":entity.image_from_pixel,"source_range":entity.source_range,"source_format":entity.source_format,"image_layers":layers,
                "presentation":"standalone image panel","density_method":entity.density_method});
            if let (Some(camera_path), Some(plane)) = (entity.camera_path, entity.image_plane) {
                params["camera_path"] = json!(camera_path);
                params["image_plane"] = json!(plane);
                params["presentation"] = json!("panel plus pinhole image plane");
            }
            if delivered < source || entity.delivered_hz < entity.source_hz {
                decimated.push(entity_idx);
            }
            entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"resource_blob_ids":resources,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":params,
                "rate":{"source_hz":entity.source_hz,"delivered_hz":entity.delivered_hz},"density":{"source":source,"delivered":delivered,"unit":"pixels"}}));
        }
        for (camera_path, image_idx) in &image_links {
            if let Some(record) = pinholes
                .iter_mut()
                .find(|record| record["entity_path"].as_str() == Some(camera_path.as_str()))
            {
                record
                    .as_object_mut()
                    .unwrap()
                    .entry("image_entity_idx")
                    .or_insert_with(|| json!([]))
                    .as_array_mut()
                    .unwrap()
                    .push(json!(*image_idx));
            }
        }
        for entity in entities.iter_mut() {
            if self.typed_depth || entity["kind"] != "depth" {
                continue;
            }
            let Some(camera) = entity["params"]["camera_path"].as_str() else {
                continue;
            };
            if let Some((_, image_idx)) = image_links.iter().find(|(path, _)| path == camera) {
                entity["params"]["color_entity_idx"] = json!(image_idx);
                entity["params"]["color_registration"] =
                    json!("nearest camera-image sample at the depth pixel's source coordinate");
            }
        }
        if self.visible {
            for mut entity in auxiliary {
                if entity.reason.is_none()
                    && entity.lines.is_none()
                    && entity.mesh.is_none()
                    && entity.capsules.is_none()
                    && entity.instances.is_empty()
                    && entity
                        .archetypes
                        .iter()
                        .any(|v| v == "rerun.archetypes.Arrows3D")
                {
                    continue;
                }
                let entity_idx = self.entities[&entity.path];
                if entity.delivered_hz < entity.source_hz && !decimated.contains(&entity_idx) {
                    decimated.push(entity_idx);
                }
                let mut ids = Vec::new();
                let mut resources = Vec::new();
                let mut count = 0;
                let mut source = 0;
                let mut unit = "vertices";
                let root_from_geometry = entity.root_from_geometry;
                if self.wire_minor == 0 && entity.instances.iter().any(|tile| tile.screen_space) {
                    entity.reason=Some("Screen-space arrow instances omitted: protocol minor1 is required; world-space instances remain visible".to_owned());
                }
                if self.transform_axes
                    && entity
                        .archetypes
                        .iter()
                        .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                    && let Some(frames) = entity
                        .provenance
                        .as_mut()
                        .and_then(|value| value["axis_frames"].as_array_mut())
                {
                    let quota = instance_quotas.next().context("Missing axes frame quota")?;
                    let source = entity
                        .instance_counts
                        .map_or(frames.len(), |count| count[0]);
                    frames.truncate(quota);
                    entity.instance_counts = Some([source, frames.len()]);
                    if source > frames.len() {
                        entity.reason = Some(format!(
                            "Transform axes reduced from {source} to {} frames by session instance budget",
                            frames.len()
                        ));
                    }
                }
                let primitive_counts = entity.instance_counts;
                if primitive_counts.is_some_and(|counts| counts[0] > counts[1]) {
                    decimated.push(entity_idx);
                }
                let axes_unavailable = entity
                    .archetypes
                    .iter()
                    .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                    && !self.transform_axes;
                if axes_unavailable {
                    entity.lines = None;
                    entity.reason = Some(
                        "TransformAxes3D frame placements require negotiated minor1 transform_axes"
                            .to_owned(),
                    );
                }
                let kind = if let Some(tile) = entity.lines {
                    count = tile.strips.iter().map(|bytes| bytes.len()).sum::<usize>();
                    source = count;
                    if !tile.legacy_compatible() && !self.line_radii {
                        count = 0;
                        entity.reason = Some(
                            "Varying/zero line radii require negotiated minor1 line_radii"
                                .to_owned(),
                        );
                        "unsupported"
                    } else {
                        let payload = if self.line_radii {
                            tile.encode_minor1()?
                        } else {
                            tile.encode()?
                        };
                        let id = blob_id(*b"LINE", &payload);
                        let frame = Header {
                            fourcc: *b"LINE",
                            minor: if tile.legacy_compatible() { 0 } else { 1 },
                            flags: 0,
                            blob_id: id,
                            entity_idx,
                            payload_len: payload.len() as u32,
                        }
                        .encode(&payload)?;
                        ids.push(id);
                        blobs.insert(id, frame);
                        "lines"
                    }
                } else if let Some(tile) = entity.mesh {
                    source = tile.indices.len() / 3;
                    count = mesh_quotas.next().context("Missing mesh quota")?;
                    unit = "triangles";
                    if count < source && !decimated.contains(&entity_idx) {
                        decimated.push(entity_idx);
                    }
                    let tile = rerun_xr_scene::simplify_mesh(&tile, count)?;
                    let mut texture_id = 0;
                    if self.wire_minor >= 1
                        && let Some(texture) = &tile.texture
                    {
                        let payload = texture.encode_texture()?;
                        texture_id = blob_id(*b"IMG ", &payload);
                        resources.push(texture_id);
                        blobs.insert(
                            texture_id,
                            Header {
                                fourcc: *b"IMG ",
                                minor: 1,
                                flags: 0,
                                blob_id: texture_id,
                                entity_idx,
                                payload_len: payload.len() as u32,
                            }
                            .encode(&payload)?,
                        );
                    }
                    let payload = if self.wire_minor >= 1 {
                        tile.encode_minor1(texture_id)?
                    } else {
                        tile.encode()?
                    };
                    let id = blob_id(*b"MESH", &payload);
                    let frame = Header {
                        fourcc: *b"MESH",
                        minor: self.wire_minor,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?;
                    ids.push(id);
                    blobs.insert(id, frame);
                    "mesh"
                } else if let Some(capsules) = &entity.capsules {
                    let quota = instance_quotas.next().context("Missing capsule quota")?;
                    source = capsules.0.len();
                    count = quota.min(source);
                    unit = "instances";
                    let reduced = rerun_xr_protocol::capsules::Capsules(
                        (0..count)
                            .map(|i| capsules.0[i * source / count].clone())
                            .collect(),
                    );
                    let payload = reduced.encode(1)?;
                    let id = blob_id(*b"INST", &payload);
                    blobs.insert(
                        id,
                        Header {
                            fourcc: *b"INST",
                            minor: 1,
                            flags: 0,
                            blob_id: id,
                            entity_idx,
                            payload_len: payload.len().try_into()?,
                        }
                        .encode(&payload)?,
                    );
                    ids.push(id);
                    "instances"
                } else if !entity.instances.is_empty() {
                    let quota = instance_quotas.next().context("Missing instance quota")?;
                    let source_instances: usize = entity
                        .instances
                        .iter()
                        .map(|tile| tile.instances.len())
                        .sum();
                    let parts = entity
                        .instances
                        .iter()
                        .filter(|tile| !tile.instances.is_empty())
                        .count();
                    ensure!(
                        quota >= parts,
                        "Instance budget cannot retain every primitive part"
                    );
                    let part_quotas = rerun_xr_scene::density_quotas(
                        &entity
                            .instances
                            .iter()
                            .map(|tile| tile.instances.len())
                            .collect::<Vec<_>>(),
                        quota,
                    )?;
                    for (tile, keep) in entity.instances.iter().zip(part_quotas) {
                        if tile.screen_space && self.wire_minor == 0 {
                            continue;
                        }
                        let reduced = rerun_xr_protocol::instances::Instances {
                            world_arrow: tile.world_arrow,
                            primitive: tile.primitive,
                            screen_space: tile.screen_space,
                            instances: (0..keep)
                                .map(|index| {
                                    tile.instances[index * tile.instances.len() / keep].clone()
                                })
                                .collect(),
                        };
                        let payload = reduced.encode()?;
                        count += keep;
                        let id = blob_id(*b"INST", &payload);
                        ids.push(id);
                        blobs.insert(
                            id,
                            Header {
                                fourcc: *b"INST",
                                minor: u16::from(tile.screen_space || tile.world_arrow),
                                flags: 0,
                                blob_id: id,
                                entity_idx,
                                payload_len: payload.len() as u32,
                            }
                            .encode(&payload)?,
                        );
                    }
                    source = source_instances;
                    if count < source && !decimated.contains(&entity_idx) {
                        decimated.push(entity_idx);
                    }
                    unit = "instances";
                    if ids.is_empty() {
                        "unsupported"
                    } else {
                        "instances"
                    }
                } else {
                    "unsupported"
                };
                entities.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,"resource_blob_ids":resources,"pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],
                    "params":{"entity_path":entity.path,"archetypes":entity.archetypes,"provenance":entity.provenance,"reason":if kind == "unsupported" && !entity.instances.is_empty() {Some("Screen-space arrows require protocol minor 1".to_owned())} else {entity.reason},"sample_t":entity.sample_time,"rate_reason":"recording-time rate grid; geometry sampled independently from cursor transforms",
                        "rendering":if kind == "mesh" { Some("source face mode, vertex colors and albedo texture; unlit") } else { None },
                        "density_method":if kind == "mesh" { Some("topology and attribute-aware simplification; UV, normal and color seams retained") } else { None }},
                    "rate":{"delivered_hz":entity.delivered_hz,"source_hz":entity.source_hz},"density":{"delivered":count,"source":source,"unit":unit}}));
                let part = entities.last_mut().unwrap();
                part["params"]["rate_class"] = json!(entity.rate_class);
                part["params"]["line_radii"] = json!(self.line_radii);
                part["params"]["arrow_radii"] = json!(
                    self.arrow_radii
                        && entity
                            .archetypes
                            .iter()
                            .any(|v| v == "rerun.archetypes.Arrows3D")
                );
                if self.placement_updates
                    && root_from_geometry.is_some()
                    && matches!(kind, "lines" | "instances")
                {
                    part["params"]["local_pose_baked"] = json!(true);
                    retained_placements::primitives::mark(
                        &mut part["params"],
                        &poses,
                        &entity.path,
                    );
                }
                if kind == "lines"
                    && entity
                        .archetypes
                        .iter()
                        .any(|name| name == rerun_xr_ingest::axes::ARCHETYPE)
                {
                    part["params"]["axes_draws"] =
                        json!([{"blob_id":ids[0],"presentation":entity.provenance}]);
                }
                if let Some(counts) = primitive_counts.filter(|_| !axes_unavailable) {
                    part["params"]["primitive_counts"] = json!(counts);
                }
                if let Some(root) = root_from_geometry.filter(|_| kind != "mesh") {
                    part["params"]["root_from_geometry"] = json!(root);
                }
                if let Some(root) = root_from_geometry.filter(|_| kind == "mesh") {
                    let native_mesh = entity
                        .archetypes
                        .iter()
                        .any(|name| name == "rerun.archetypes.Mesh3D");
                    let copies = if native_mesh {
                        poses.copies(&entity.path)
                    } else {
                        1
                    };
                    part["params"]["local_pose_baked"] = json!(!native_mesh);
                    if !native_mesh && self.placement_updates {
                        retained_placements::primitives::mark(
                            &mut part["params"],
                            &poses,
                            &entity.path,
                        );
                    }
                    part["density"]["source"] = json!(source * copies);
                    part["density"]["delivered"] = json!(count * copies);
                    let mut draw_resources = Vec::new();
                    let draws = ids.iter().map(|id| {
                        let mut draw = json!({"blob_id":id,"root_from_mesh":root,"source_root_from_geometry":root,"source_geometry_from_mesh":rerun_xr_ingest::pose_options::IDENTITY,"rate_class":entity.rate_class});
                        if native_mesh && poses.resources.contains_key(&entity.path) {
                            draw["root_from_geometry"]=json!(root);draw["geometry_from_mesh"]=json!(rerun_xr_ingest::pose_options::IDENTITY);
                            poses.attach(&entity.path, &mut draw, &mut draw_resources);
                        }
                        draw
                    }).collect::<Vec<_>>();
                    part["params"]["mesh_draws"] = json!(draws);
                    part["resource_blob_ids"]
                        .as_array_mut()
                        .unwrap()
                        .extend(draw_resources.into_iter().map(|id| json!(id)));
                }
            }
        }
        entities.extend(grid_session::finish(
            self,
            hub,
            grid_plan,
            &meshes_options,
            &voxel_quotas,
            &mut blobs,
            &mut decimated,
        )?);
        entities.extend(spatial_session::assets(
            self,
            assets,
            &mut mesh_quotas,
            &poses,
            &mut blobs,
            &mut decimated,
        )?);
        if spatial_visible {
            spatial_session::annotations(
                self,
                hub,
                &points_options,
                &mut entities,
                &mut blobs,
                &mut decimated,
            )?;
        }
        splat_session::extract(
            self,
            hub,
            spatial_visible,
            (&splat_options, &poses.options),
            &mut entities,
            &mut blobs,
            &mut decimated,
        )?;
        volume_session::extract(
            self,
            hub,
            spatial_visible,
            (&volume_options, &poses.options),
            &mut entities,
            &mut blobs,
            &mut decimated,
        )?;
        entities.extend(video_entities);
        image_session::overlays(self, hub, &mut entities, &all_paths)?;
        if let Some(layout) = &self.layout {
            let mut panels = Vec::new();
            for entity in &mut entities {
                if entity["kind"] == "depth_panel" {
                    for (view_id, path) in &layout.depth_views {
                        if entity["params"]["entity_path"].as_str() == Some(path.as_str())
                            && self.subscribed.contains(view_id)
                        {
                            let mut panel = entity.clone();
                            panel["view_id"] = json!(view_id);
                            panel["params"]["panel_visible"] = json!(true);
                            panels.push(panel);
                        }
                    }
                }
                if (entity["kind"] == "image" || entity["kind"] == "image_overlay_panel")
                    && entity["view_id"] == 0
                {
                    entity["params"]["panel_visible"] = json!(false);
                    for (view_id, path) in &layout.image_views {
                        if (entity["params"]["canvas_origin"]
                            .as_str()
                            .or_else(|| entity["params"]["entity_path"].as_str()))
                            == Some(path.as_str())
                            && self.subscribed.contains(view_id)
                        {
                            let mut panel = entity.clone();
                            panel["view_id"] = json!(view_id);
                            panel["params"]["panel_visible"] = json!(true);
                            panel["params"]["plane_visible"] = json!(false);
                            panels.push(panel);
                        }
                    }
                }
            }
            if !self.subscribed.contains(&0) {
                // Recorded 2D workers have no synthetic spatial subscription. Canonical
                // overlays still need their view membership projected below.
                entities.retain(|entity| {
                    entity["view_id"].as_u64() != Some(0)
                        || (self.shared_image_canvas && entity["kind"] == "image_overlay")
                });
            } else {
                entities.retain(|entity| entity["kind"] != "depth_panel");
            }
            entities.extend(panels);
            for view in &layout.plot_views {
                if !self.subscribed.contains(&view.view_id) {
                    continue;
                }
                let info = hub
                    .timeline_info(store)?
                    .into_iter()
                    .find(|info| info.name == self.timeline)
                    .context("Missing plot timeline")?;
                let paths: Vec<_> = view
                    .paths
                    .iter()
                    .map(|path| (self.entities[path], path.clone()))
                    .collect();
                let rich_sources = if self.rich_series {
                    hub.rich_plot_sources(store, &paths)?
                } else {
                    vec![]
                };
                let source_range = if self.rich_series {
                    hub.rich_series_time_range(store, &self.timeline, &rich_sources)?
                } else {
                    hub.series_time_range(store, &self.timeline, &paths)?
                }
                .unwrap_or(info.range);
                let duration = if info.time_type == "temporal" {
                    30_000_000_000i64
                } else {
                    900i64
                };
                let default_window = [
                    source_range[0].max(source_range[1].saturating_sub(duration)),
                    source_range[1],
                ];
                let (window, pixels) = self
                    .plot_windows
                    .get(&view.view_id)
                    .copied()
                    .unwrap_or((default_window, 640));
                if let Some(scope) = &scope {
                    let owner = paths.first().context("Empty plot group")?.0;
                    if !scope
                        .due
                        .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                            view_id: recorded_views::delivery_view(view.view_id),
                            entity_idx: owner,
                            class: scene_parts::Class::Series as u16,
                        })
                    {
                        continue;
                    }
                }
                let rich = if self.rich_series {
                    match hub.rich_series_window(
                        store,
                        &self.timeline,
                        &rich_sources,
                        window,
                        pixels,
                        view.view_id,
                        &mut self.series_registry,
                    ) {
                        Ok(value) => Some(value),
                        Err(error) => {
                            entities.push(panels_session::diagnostic(
                                paths.first().context("Empty plot group")?.0,
                                view.view_id,
                                &view.name,
                                "series",
                                error,
                            ));
                            continue;
                        }
                    }
                } else {
                    None
                };
                let channels = rich.as_ref().map(|rich| json!(rich.channels));
                let diagnostics = rich.as_ref().map(|rich| json!(rich.diagnostics));
                let source_count = rich.as_ref().map(|rich| {
                    rich.channels
                        .iter()
                        .map(|channel| channel.source_count)
                        .sum::<usize>()
                });
                let tile = if let Some(rich) = rich {
                    rich.tile
                } else {
                    hub.series_window(store, &self.timeline, &paths, window, pixels, view.view_id)?
                };
                let payload = if self.wire_minor >= 1 {
                    tile.encode()?
                } else {
                    tile.encode_legacy()?
                };
                let id = blob_id(*b"SERS", &payload);
                let entity_idx = paths.first().context("Empty plot group")?.0;
                blobs.insert(
                    id,
                    Header {
                        fourcc: *b"SERS",
                        minor: self.wire_minor,
                        flags: 0,
                        blob_id: id,
                        entity_idx,
                        payload_len: payload.len() as u32,
                    }
                    .encode(&payload)?,
                );
                entities.push(json!({"entity_idx":entity_idx,"view_id":view.view_id,"kind":"series","blob_ids":[id],"params":{"rate_class":"series","entity_path":paths.first().map(|(_,path)|path.as_str()).unwrap_or("/"),"name":view.name,"units":view.units,"time_type":info.time_type,"window":window,"channels":channels,"diagnostics":diagnostics,"series":paths.iter().map(|(idx,path)|json!({"entity_idx":idx,"name":path})).collect::<Vec<_>>()},"density":{"source":source_count.unwrap_or_else(||tile.series.iter().map(|series|series.times.len()).sum::<usize>()),"delivered":tile.series.iter().map(|series|series.times.len()).sum::<usize>(),"unit":"samples"}}));
            }
        }
        if self.rich_series
            && let Some(layout) = &self.layout
        {
            let mut documents = Vec::new();
            for (view_id, path) in &layout.document_views {
                if !self.subscribed.contains(view_id)
                    || scope.as_ref().is_some_and(|scope| {
                        !scope
                            .due
                            .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                                view_id: recorded_views::delivery_view(*view_id),
                                entity_idx: self.entities[path],
                                class: scene_parts::Class::Logs as u16,
                            })
                    })
                {
                    continue;
                }
                let paths = [(self.entities[path], path.clone())];
                match hub.text_documents_at(store, &self.timeline, self.time, &paths) {
                    Ok(values) => documents.push((*view_id, path, values.into_iter().next())),
                    Err(error) => entities.push(panels_session::diagnostic(
                        self.entities[path],
                        *view_id,
                        path,
                        "logs",
                        error,
                    )),
                }
            }
            documents.sort_by_key(|(_, path, doc)| {
                (
                    doc.as_ref().is_some_and(|doc| doc.sample_time.is_some()),
                    *path,
                )
            });
            let mut document_bytes = 0usize;
            for (view_id, path, document) in documents {
                let bytes = document.as_ref().map_or(0, |document| document.text.len());
                if document_bytes + bytes > 1024 * 1024 {
                    entities.push(panels_session::diagnostic(
                        self.entities[path],
                        view_id,
                        path,
                        "logs",
                        "Visible document budget1MiB exceeded; hide another document",
                    ));
                    continue;
                }
                document_bytes += bytes;
                entities.push(json!({"entity_idx":self.entities[path],"view_id":view_id,"kind":"text_document","blob_ids":[],"params":{"rate_class":"logs","entity_path":path,"document":document}}));
            }
            for (view_id, paths) in &layout.text_log_views {
                if !self.subscribed.contains(view_id) {
                    continue;
                }
                if let Some(path) = paths.first() {
                    entities.push(json!({"entity_idx":self.entities[path],"view_id":view_id,"kind":"text_log","blob_ids":[],"params":{"rate_class":"logs","entity_path":path,"paths":paths,"name":"Recorded logs"}}));
                }
            }
        }
        tensor_session::extract(self, hub, &mut entities, &mut blobs, &mut decimated)?;
        graph_session::extract(self, hub, &mut entities)?;
        audio_session::extract(self, hub, &mut entities, &mut blobs)?;
        geo_session::extract(self, hub, &mut entities)?;
        table_session::extract(self, hub, &mut entities)?;
        {
            let _mapping_work = categorical_session::working_reservation(self, hub)?;
            categorical_session::extract(self, hub, &mut entities)?;
        }
        recorded_views::prepare_parts(
            self,
            hub,
            &mut entities,
            &mut pinholes,
            &mut blobs,
            self.budget
                .checked_sub(retained.points)
                .context("Retained history points exceed budget")?,
            &poses,
        )?;
        if let Some(scope) = &scope {
            entities.retain(|part| {
                scene_parts::SceneParts::key(part).is_ok_and(|key| scope.due.contains(&key))
            });
        }
        if let Some(scope) = &scope {
            for pinhole in self.scene_pinholes.iter() {
                let path = pinhole["entity_path"].as_str().unwrap_or_default();
                if !scope.allows(scene_parts::Class::Depth, path)
                    && !pinholes
                        .iter()
                        .any(|p| p["entity_idx"] == pinhole["entity_idx"])
                {
                    pinholes.push(pinhole.clone());
                }
            }
        }
        if self.selection_enabled {
            selection_session::describe_rates(&mut entities, &self.entity_rates, |class| {
                self.rate_cap(class)
            });
        }
        if self.placement_updates {
            for part in entities
                .iter_mut()
                .filter(|part| part["kind"] == "skeleton")
            {
                let path = part["params"]["entity_path"]
                    .as_str()
                    .unwrap_or_default()
                    .to_owned();
                retained_placements::primitives::mark(&mut part["params"], &poses, &path);
            }
        }
        let mut merged_due = scope.as_ref().map(|scope| scope.due.clone());
        if let Some(due) = merged_due.as_mut().filter(|_| self.placement_updates) {
            let any_transform = due
                .iter()
                .any(|key| key.class == scene_parts::Class::Transforms as u16);
            let retained = self
                .scene_parts
                .values()
                .into_iter()
                .filter(|part| {
                    scene_parts::SceneParts::key(part).is_ok_and(|key| {
                        !due.contains(&key)
                            && (due.contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                                class: scene_parts::Class::Transforms as u16,
                                ..key
                            }) || any_transform
                                && matches!(
                                    part["kind"].as_str(),
                                    Some(
                                        "image"
                                            | "image_overlay"
                                            | "image_overlay_panel"
                                            | "depth_panel"
                                    )
                                ))
                    })
                })
                .collect::<Vec<_>>();
            let refreshed = retained_placements::refresh(
                hub,
                store,
                &self.timeline,
                self.time,
                &retained,
                self.recorded_plan.as_deref(),
                &poses,
                &self.blobs,
            )?;
            blobs.extend(refreshed.blobs);
            for pinhole in refreshed.pinholes {
                pinholes.retain(|old| old["entity_idx"] != pinhole["entity_idx"]);
                pinholes.push(pinhole);
            }

            for part in refreshed.parts {
                let key = scene_parts::SceneParts::key(&part)?;
                if !refreshed
                    .needs_class_hook
                    .contains(&(key.view_id, key.entity_idx))
                {
                    due.insert(key);
                    entities.push(part);
                }
            }
            for (original, reason) in refreshed.invalid {
                if original["params"]["role"] == "pinhole_frustum" {
                    pinholes.retain(|pinhole| pinhole["entity_idx"] != original["entity_idx"]);
                }
                let diagnostic = placement_session::invalidated(&original, reason);
                due.insert(scene_parts::SceneParts::key(&diagnostic)?);
                entities.push(diagnostic);
            }
        }
        if self.placement_updates {
            for part in entities.iter_mut().filter(|part| {
                matches!(part["kind"].as_str(), Some("lines" | "skeleton"))
                    || part["params"]["arrow_radii"] == true
            }) {
                placement_session::line_radius(&mut part["params"], &poses)?;
            }
            placement_session::describe(self, hub, &mut entities)?;
        }
        let mut parts = self.scene_parts.prepare(entities, merged_due.as_ref())?;
        parts.retain_resources(&mut blobs, &self.blobs)?;
        if self.placement_updates {
            let mut current = parts.values();
            placement_admission::reduce(self, hub, &mut current, &mut blobs, &poses)?;
            for part in current
                .iter()
                .filter(|part| !part["params"]["retained_lod_reason"].is_null())
            {
                if let Some(id) = part["entity_idx"].as_u64()
                    && !decimated.contains(&(id as u32))
                {
                    decimated.push(id as u32);
                }
            }
            parts = scene_parts::SceneParts::default().prepare(current, None)?;
            parts.retain_resources(&mut blobs, &self.blobs)?;
        }
        let network_metadata_bytes = if self.network.limit.is_some() {
            let blueprint = if let Some(plan) = &self.recorded_plan {
                Some(
                    plan.wire_for_ids(
                        &self
                            .entities
                            .iter()
                            .map(|(path, id)| (path.clone(), *id))
                            .collect(),
                    )?,
                )
            } else {
                self.layout.as_ref().map(|layout| {
                    layout.subscribed_blueprint(
                        json!(coordinates),
                        &parts.values(),
                        &self.subscribed,
                    )
                })
            };
            serde_json::to_vec(&blueprint)?
                .len()
                .checked_add(serde_json::to_vec(&pinholes)?.len())
                .and_then(|n| n.checked_add(serde_json::to_vec(&density_frames).ok()?.len()))
                .context("Network metadata bound overflow")?
        } else {
            0
        };
        network::prepare(
            self,
            hub,
            &mut parts,
            &mut blobs,
            &mut decimated,
            network_metadata_bytes,
        )?;
        let entities = parts.values();
        graph_session::validate(&entities)?;
        let texture_pixels: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"IMG ") && frame.get(28) != Some(&5))
            .map(|frame| {
                usize::from(u16::from_le_bytes([frame[24], frame[25]]))
                    * usize::from(u16::from_le_bytes([frame[26], frame[27]]))
            })
            .sum();
        ensure!(
            texture_pixels
                .saturating_add(self.video_texture_reservation)
                .saturating_add(self.grid_texture_overlap)
                .saturating_add(self.image_texture_overlap)
                .saturating_add(geo_texture_reservation)
                <= self.texture_pixels,
            "Visible camera, registration and material textures exceed max_texture_px; lower image resolution"
        );
        let mesh_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"MESH"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            mesh_bytes <= 64 * 1024 * 1024,
            "Visible mesh resources exceed shared 64 MiB GPU budget"
        );
        let line_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"LINE"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            line_bytes <= 32 * 1024 * 1024,
            "Visible line resources exceed the shared 32 MiB GPU budget; reduce visible source geometry"
        );
        let depth_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"DPTH"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            depth_bytes <= 8 * 1024 * 1024,
            "Visible DPTH resources exceed8MiBepoch admission (16MiBGPU old/new staging); narrow visible history or reduce depth resolution"
        );
        let aggregate = parts.retained_footprint(&std::collections::BTreeSet::new(), &blobs)?;
        ensure!(
            aggregate.splats <= self.splat.max_splats
                && aggregate.splat_bytes <= self.splat.gpu_bytes,
            "Merged splat geometry/sort exceeds negotiated budget"
        );
        ensure!(
            aggregate.points <= self.budget,
            "Merged live point presentations exceed max_points"
        );
        ensure!(
            aggregate.triangles <= self.triangle_budget,
            "Merged live mesh presentations exceed max_triangles"
        );
        ensure!(
            aggregate.instances <= self.instance_budget,
            "Merged live primitives exceed max_instances"
        );
        ensure!(
            aggregate.volume_bytes <= self.volume.gpu_bytes.saturating_sub(4 * 1024 * 1024),
            "Merged volume resources exceed GPU texture budget"
        );
        let pose_bytes: usize = blobs
            .values()
            .filter(|frame| frame.starts_with(b"POSE"))
            .map(|frame| frame.len() - 24)
            .sum();
        ensure!(
            pose_bytes <= 2 * 1024 * 1024,
            "Merged live poses exceed shared 2 MiB GPU budget"
        );
        let document_bytes: usize = entities
            .iter()
            .filter(|part| part["kind"] == "text_document")
            .filter_map(|part| part["params"]["document"]["text"].as_str())
            .map(str::len)
            .sum();
        ensure!(
            document_bytes <= 1024 * 1024,
            "Merged visible documents exceed shared1MiB budget"
        );
        let entities = coalesce_entities(entities, self.entity_attachments)?;
        ensure!(
            serde_json::to_vec(&entities)?.len() + serde_json::to_vec(&pinholes)?.len()
                < 4 * 1024 * 1024 - 4096,
            "Visible scene metadata exceeds the client 4 MiB control limit; reduce instance or view budgets"
        );
        decimated.sort_unstable();
        decimated.dedup();
        // Retain previous frames while requests for the preceding scene are in flight.
        let current_bytes: usize = blobs.values().map(|bytes| bytes.len()).sum();
        ensure!(
            current_bytes <= 256 * 1024 * 1024,
            "Visible scene exceeds server blob budget"
        );
        let mut retained_bytes = current_bytes;
        let mut recency: Vec<_> = blobs.keys().copied().collect();
        recency.sort_unstable();
        for id in &self.blob_recency {
            if blobs.contains_key(id) {
                continue;
            }
            if let Some(frame) = self.blobs.get(id) {
                if retained_bytes + frame.len() > self.blob_history_limit {
                    continue;
                }
                retained_bytes += frame.len();
                blobs.insert(*id, frame.clone());
                recency.push(*id);
            }
        }
        self.scene_pinholes = Arc::new(pinholes.clone());
        self.scene_parts = Arc::new(parts);
        self.blob_recency = recency;
        self.blobs = Arc::new(blobs);
        let selection_offer = if self.selection_enabled {
            self.selection_offers.capture(
                &self.scene_parts.values(),
                &self.blobs,
                &self.timeline,
                self.time,
            )?
        } else {
            None
        };
        let blueprint = if let Some(plan) = &self.recorded_plan {
            Some(
                plan.wire_for_ids(
                    &self
                        .entities
                        .iter()
                        .map(|(path, id)| (path.clone(), *id))
                        .collect(),
                )?,
            )
        } else {
            self.layout.as_ref().map(|layout| {
                layout.subscribed_blueprint(json!(coordinates), &entities, &self.subscribed)
            })
        };
        if let Some(frame) = audio_session::extent_frame(self, hub)? {
            density_frames.push(frame);
        }
        density_frames.extend([
            blueprint.unwrap_or_else(|| json!({"type":"blueprint","source":"auto","containers":[],"views":[{"view_id":0,"class":"Spatial3D","name":"Local replay","space_origin":"/","view_coordinates":coordinates,"entity_idx":entities.iter().map(|e| e["entity_idx"].clone()).collect::<Vec<_>>()}]})),
        ]);
        if self.multi_view && !self.subscription_announced {
            let mut views = self
                .recorded_plan
                .as_ref()
                .map(|plan| plan.subscribed.iter().copied().collect::<Vec<_>>())
                .unwrap_or_else(|| self.subscribed.iter().copied().collect());
            views.sort_unstable();
            density_frames.push(json!({"type":"subscription","views":views}));
            self.subscription_announced = true;
        }
        density_frames.extend([
            json!({"type":"time","timeline":self.timeline,"t":self.time,"mode":if self.follow_live {"follow_live"} else if self.playback.as_ref().is_some_and(|clock|clock.playing()) {"playing"} else {"paused"},"speed":self.playback.as_ref().map(|clock|clock.speed()).unwrap_or(1.0),"ts_server":now()}),
            json!({"type":"scene","selection_offer":selection_offer,"max_labels":self.label_budget,"max_splats":self.splat.max_splats,"max_splat_sh_degree":self.splat.degree,"splat_gpu_bytes":self.splat.gpu_bytes,"volume_gpu_bytes":self.volume.gpu_bytes,"timeline":self.timeline,"t":self.time,"entities":entities,"pinholes":pinholes,"decimated":decimated,"prefetch":[],"class_rates":{"geo":self.geo.cap,"graphs":self.graph.cap,"points":self.cap,"images":self.image_cap,"depth":self.depth_cap,"meshes":self.mesh_cap,"splats":self.splat.cap,"volumes":self.volume.cap,"transforms":self.transform_cap,"video_transcoded":self.video_transcoded_cap},"min_rate":self.min_rate}),
        ]);
        if self.network.negotiated
            && let Some(scene) = density_frames
                .iter_mut()
                .find(|frame| frame["type"] == "scene")
        {
            scene["network_budget"] = network::summary(self);
        }
        density_frames.extend(self.geo.messages()?);
        Ok(density_frames)
    }
}
