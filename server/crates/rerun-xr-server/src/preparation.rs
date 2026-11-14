//! Socket-free access to the same indexed extraction used by host sessions.
//! Media delivery and interactive-query export are separate preparation providers.
use crate::{
    ClientSession,
    paging_session::{FileOwner, Worker},
    playback::PlaybackClock,
};
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::paging::{budget::PageBudget, index::TimeKey, source::PagingLimits};
use rerun_xr_replay::preparation::{PreparedFrame, ReplayProfile, ReplaySelection};
use serde_json::Value;
use std::{
    collections::BTreeSet,
    path::{Path, PathBuf},
    sync::Arc,
    time::{Duration, Instant},
};

pub struct PreparationOptions {
    pub cache: PathBuf,
    pub memory_bytes: u64,
    pub chunk_bytes: u64,
    pub allow_eager: bool,
}

#[derive(Clone, serde::Serialize)]
pub struct PreparedTableView {
    pub view_id: u32,
    pub epoch: String,
    pub source_ids: Vec<u32>,
    pub settings: rerun_xr_ingest::tables::Settings,
    pub paths: Vec<(u32, String)>,
}
pub struct PreparedTableBatch {
    pub candidates: Vec<i64>,
    pub page: rerun_xr_ingest::tables::Page,
}

/// One original recording and fixed profile. No socket, host credentials, pairing or discovery starts.
pub struct PreparationSource {
    owner: Arc<FileOwner>,
    worker: Option<Worker>,
    client: ClientSession,
    recording: Value,
    resolved_profile: ReplayProfile,
    component_cache: Option<rerun_xr_ingest::paging::snapshot::PageCache>,
    frame_started: bool,
}
struct OpeningSource {
    owner: Arc<FileOwner>,
    armed: bool,
}
impl Drop for OpeningSource {
    fn drop(&mut self) {
        if self.armed {
            self.owner.cancel();
        }
    }
}
impl PreparationSource {
    pub async fn open(
        path: &Path,
        store: Option<&str>,
        profile: ReplayProfile,
        options: PreparationOptions,
    ) -> Result<Self> {
        profile.validate()?;
        ensure!(
            path.is_file()
                && path
                    .extension()
                    .is_some_and(|extension| extension.eq_ignore_ascii_case("rrd")),
            "Preparation needs a local RRD file"
        );
        ensure!(
            options.cache.is_absolute(),
            "Preparation cache must be an explicit absolute path"
        );
        ensure!(
            (512 * 1024 * 1024..=16_u64 * 1024 * 1024 * 1024).contains(&options.memory_bytes),
            "Preparation memory must be512..16384MiB"
        );
        let limits = PagingLimits {
            chunk_bytes: options.chunk_bytes,
            ..Default::default()
        };
        let budget = PageBudget::new(options.memory_bytes)?;
        limits.validate(&budget)?;
        let owner = FileOwner::start_preparation(
            path.to_owned(),
            options.cache,
            budget,
            limits,
            options.allow_eager,
        );
        let mut opening = OpeningSource {
            owner: owner.clone(),
            armed: true,
        };
        while !owner.finished() {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
        let state = owner.state();
        ensure!(
            state["state"] != "failed",
            "Source preparation failed: {}",
            state["progress"]["reason"]
        );
        let available = owner.with_metadata(|hub| {
            Ok(hub
                .catalog()
                .into_iter()
                .filter(|entry| entry.recording)
                .map(|entry| entry.store_id)
                .collect::<Vec<_>>())
        })?;
        let store = match store {
            Some(store) => {
                ensure!(
                    available.iter().any(|id| id == store),
                    "Unknown original recording"
                );
                store.to_owned()
            }
            None => {
                ensure!(
                    available.len() == 1,
                    "Specify --store when input contains multiple recordings"
                );
                available
                    .into_iter()
                    .next()
                    .context("No recording in source")?
            }
        };
        let has = |feature: &str| profile.supports(feature);
        let mut client = ClientSession {
            wire_minor: profile.max_minor,
            multi_view: true,
            entity_attachments: true,
            recorded_blueprints: true,
            instance_poses: true,
            placement_updates: true,
            typed_depth: has("typed_depth"),
            rich_series: has("rich_series"),
            tensor_slices: has("tensor_slices"),
            capsule_dimensions: has("capsule_dimensions"),
            line_radii: has("line_radii"),
            transform_axes: has("transform_axes"),
            arrow_radii: has("arrow_radii"),
            min_rate: profile.min_rates,
            blob_history_limit: 0,
            ..Default::default()
        };
        client.splat.enabled = has("splats");
        client.volume.enabled = has("volumes");
        client.volume.raw_f16 = has("volume_f16");
        client.volume.large_f16 = has("large_volume_f16") && client.volume.raw_f16;
        client.graph.enabled = has("graph_panels");
        client.geo.enabled = has("geo_maps");
        client.categories.states_enabled = has("state_timelines");
        client.categories.bars_enabled = has("bar_charts");
        client.categories.mappings_enabled = has("component_mappings");
        client.tables.enabled = has("table_panels");
        // Network shaping is not a preparation profile: preserve its exact source budgets.
        ensure!(
            profile.budgets.get("max_bitrate_mbps").is_none(),
            "Prepared quality cannot contain a network bitrate limit"
        );
        // Offline admission is validated above independently of live/network
        // shaping. Keep the live endpoint's 5 Hz / 76,800-pixel limits unchanged.
        let mut delivery_rates = profile.rates.clone();
        let offline_depth_rate = delivery_rates
            .as_object_mut()
            .expect("validated rate object")
            .remove("depth");
        let mut delivery_budgets = profile.budgets.clone();
        let offline_depth_pixels = delivery_budgets
            .as_object_mut()
            .expect("validated budget object")
            .remove("max_depth_px");
        client.budget(Some(delivery_rates), Some(delivery_budgets))?;
        if let Some(rate) = offline_depth_rate {
            client.depth_cap = rate.as_f64().expect("validated offline depth rate") as u32;
        }
        if let Some(pixels) = offline_depth_pixels {
            client.depth_pixels = pixels.as_u64().expect("validated offline depth pixels") as usize;
        }
        let frames = owner.with_metadata(|hub| client.activate(hub, store))?;
        let recording = frames
            .into_iter()
            .find(|frame| frame["type"] == "recording")
            .context("Missing original recording metadata")?;
        let layout = client.layout.as_ref().context("Missing source layout")?;
        let views = profile
            .selected_views
            .clone()
            .unwrap_or_else(|| layout.known_views());
        let subscribed = views.iter().copied().collect();
        layout.validate_subscriptions(&subscribed)?;
        client.subscribed = subscribed;
        let mut resolved_profile = profile;
        resolved_profile.selected_views = Some(views);
        resolved_profile.rates = serde_json::json!({"points":client.cap,"images":client.image_cap,"meshes":client.mesh_cap,"depth":client.depth_cap,"transforms":client.transform_cap,"graphs":client.graph.cap,"geo":client.geo.cap,"splats":client.splat.cap,"volumes":client.volume.cap,"video_transcoded":client.video_transcoded_cap});
        resolved_profile.budgets = serde_json::json!({"max_points":client.budget,"max_triangles":client.triangle_budget,"max_image_px":client.image_pixels,"max_texture_px":client.texture_pixels,"max_depth_px":client.depth_pixels,"max_instances":client.instance_budget,"max_instance_poses":client.pose_budget,"max_labels":client.label_budget,"max_video_streams":client.video_limit,"max_video_px":client.video_pixels,"max_splats":client.splat.max_splats,"max_splat_sh_degree":client.splat.degree,"max_splat_gpu_bytes":client.splat.gpu_bytes,"max_volume_voxels":client.volume.max_voxels,"max_volume_gpu_bytes":client.volume.gpu_bytes,"max_volume_edge":client.volume.max_edge,"volume_storage_bytes_per_voxel":client.volume.storage});
        resolved_profile.validate()?;
        let worker = owner
            .source()
            .map(|_| Worker::new(owner.clone()))
            .transpose()?;
        opening.armed = false;
        Ok(Self {
            owner,
            worker,
            client,
            recording,
            resolved_profile,
            component_cache: None,
            frame_started: false,
        })
    }

    pub async fn frame(&mut self, timeline: &str, cursor: i64) -> Result<PreparedFrame> {
        ensure!(
            self.component_cache.is_none(),
            "Use a separate preparation source for scene and normalized-component phases"
        );
        let definition = self.recording["timelines"]
            .as_array()
            .context("Missing original timelines")?
            .iter()
            .find(|value| value["name"] == timeline)
            .context("Unknown timeline")?;
        let bounds = [
            definition["range"][0]
                .as_i64()
                .context("Missing timeline minimum")?,
            definition["range"][1]
                .as_i64()
                .context("Missing timeline maximum")?,
        ];
        ensure!(
            cursor >= bounds[0] && cursor <= bounds[1],
            "Cursor outside recording range"
        );
        let mut candidate = self.client.clone();
        candidate.timeline = timeline.to_owned();
        candidate.time = cursor;
        candidate.playback = Some(PlaybackClock::new(
            bounds,
            cursor,
            definition["time_type"] == "temporal",
            Instant::now(),
        )?);
        candidate.follow_live = false;
        self.frame_started = true;
        let frames = if let Some(worker) = &mut self.worker {
            worker.request_video_reset();
            worker.submit(candidate, vec![])?;
            let result = loop {
                let result = worker
                    .results
                    .recv()
                    .await
                    .context("Preparation worker stopped")?;
                if result.ticket.check().is_ok() {
                    break result;
                }
                worker.discard(result);
            };
            match result.result {
                Ok(prepared) => {
                    let (next, frames) = worker.commit(prepared)?;
                    self.client = next;
                    worker.publication_ready();
                    frames
                }
                Err(error) => {
                    worker.reject();
                    return Err(error);
                }
            }
        } else {
            let frames = self
                .owner
                .with_metadata(|hub| candidate.scene_unmetered(hub))?;
            self.client = candidate;
            frames
        };
        let scene = frames
            .iter()
            .rev()
            .find(|frame| frame["type"] == "scene")
            .context("Reference extraction produced no complete scene")?
            .clone();
        let blueprint = frames
            .iter()
            .rev()
            .find(|frame| frame["type"] == "blueprint")
            .context("Reference extraction produced no blueprint")?
            .clone();
        let mut references = BTreeSet::new();
        for part in self.client.scene_parts.iter_values() {
            for field in ["blob_ids", "resource_blob_ids"] {
                for id in part[field].as_array().into_iter().flatten() {
                    references.insert(id.as_u64().context("Invalid prepared resource identity")?);
                }
            }
        }
        let prepared = PreparedFrame::new(
            ReplaySelection {
                store: self.client.store.clone().context("No selected recording")?,
                timeline: timeline.to_owned(),
                cursor,
            },
            blueprint,
            scene,
            self.client.blobs.clone(),
            references,
            frames
                .into_iter()
                .filter(|value| {
                    value["type"] != "scene"
                        && value["type"] != "blueprint"
                        && value["type"] != "time"
                })
                .collect(),
            self.client
                .paging_lease
                .clone()
                .map(|lease| lease as Arc<dyn Send + Sync>),
        )?;
        if let Some(limit) = self.resolved_profile.resource_limits["blob_bytes"].as_u64() {
            ensure!(
                prepared.framed_bytes() <= limit,
                "Prepared resources exceed the fixed framed-byte limit"
            );
        }
        if let Some(limit) =
            self.resolved_profile.resource_limits["max_candidate_metadata_bytes"].as_u64()
        {
            ensure!(
                serde_json::to_vec(&prepared.scene)?.len() as u64 <= limit,
                "Prepared scene metadata exceeds fixed limit"
            );
        }
        Ok(prepared)
    }

    /// Drain owned source workers before opening another preparation phase with a fresh memory budget.
    pub async fn close(self) -> Result<()> {
        let owner = Arc::downgrade(&self.owner);
        drop(self);
        let deadline = Instant::now() + Duration::from_secs(15);
        while owner.strong_count() != 0 {
            ensure!(
                Instant::now() < deadline,
                "Preparation workers did not retire before the next phase"
            );
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
        Ok(())
    }

    pub fn plot_sources(&self) -> Result<Vec<rerun_xr_ingest::rich_series::PlotSource>> {
        let store = self
            .client
            .store
            .as_ref()
            .context("Missing component recording")?;
        let layout = self
            .client
            .layout
            .as_ref()
            .context("Missing component layout")?;
        let paths: Vec<_> = layout
            .plot_views
            .iter()
            .filter(|view| self.client.subscribed.contains(&view.view_id))
            .flat_map(|view| {
                view.paths
                    .iter()
                    .map(|path| (self.client.entities[path], path.clone()))
            })
            .collect::<BTreeSet<_>>()
            .into_iter()
            .collect();
        self.owner
            .with_metadata(|hub| hub.rich_plot_sources(store, &paths))
    }

    pub fn bar_sources(&self) -> Result<Vec<rerun_xr_ingest::normalized_bars::BarSource>> {
        let layout = self.client.layout.as_ref().context("Missing bar layout")?;
        let mut sources = std::collections::BTreeMap::new();
        for view in layout
            .data_views
            .iter()
            .filter(|v| v.class == "BarChart" && self.client.subscribed.contains(&v.view_id))
        {
            if let Some(&entity_idx) = self.client.entities.get(&view.path) {
                sources.insert(
                    entity_idx,
                    rerun_xr_ingest::normalized_bars::BarSource {
                        entity_idx,
                        path: view.path.clone(),
                    },
                );
            }
        }
        Ok(sources.into_values().collect())
    }
    pub fn bar_views(&self) -> Result<Value> {
        let layout = self.client.layout.as_ref().context("Missing bar layout")?;
        let sources=layout.data_views.iter().filter(|v|v.class=="BarChart"&&self.client.subscribed.contains(&v.view_id)).filter_map(|v|self.client.entities.get(&v.path).map(|id|serde_json::json!({"view_id":v.view_id,"entity_idx":id,"entity_path":v.path,"settings":v.settings}))).collect::<Vec<_>>();
        Ok(serde_json::json!({"schema":1,"views":sources}))
    }
    pub async fn visit_bar_components(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        sources: &[rerun_xr_ingest::normalized_bars::BarSource],
        visitor: impl FnMut(
            rerun_xr_ingest::normalized_bars::BarDescriptor,
            &mut rerun_xr_ingest::normalized_plots::Rows<'_>,
        ) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            sources.len() <= 64,
            "Normalize at most64 bar sources per query"
        );
        let allowed = self.bar_sources()?;
        let mut chosen = BTreeSet::new();
        for source in sources {
            ensure!(
                allowed.contains(source) && chosen.insert(source.entity_idx),
                "Invalid/duplicate normalized bar source"
            );
        }
        let paths = sources
            .iter()
            .map(|s| (s.entity_idx, s.path.clone()))
            .collect();
        self.with_component_snapshot(timeline, window, paths, |hub, store| {
            hub.visit_normalized_bar_components(store, timeline, sources, window, visitor)
        })
        .await
    }

    pub fn text_sources(&self) -> Result<Vec<rerun_xr_ingest::normalized_text::TextSource>> {
        use rerun_xr_ingest::normalized_text::{TextKind, TextSource};
        let layout = self
            .client
            .layout
            .as_ref()
            .context("Missing component layout")?;
        let mut sources = std::collections::BTreeMap::new();
        for (view, paths) in &layout.text_log_views {
            if !self.client.subscribed.contains(view) {
                continue;
            }
            for path in paths {
                let id = *self
                    .client
                    .entities
                    .get(path)
                    .context("Missing text source identity")?;
                sources.insert(
                    (id, TextKind::Logs),
                    TextSource {
                        entity_idx: id,
                        path: path.clone(),
                        kind: TextKind::Logs,
                    },
                );
            }
        }
        for (view, path) in &layout.document_views {
            if !self.client.subscribed.contains(view) {
                continue;
            }
            let id = *self
                .client
                .entities
                .get(path)
                .context("Missing document source identity")?;
            sources.insert(
                (id, TextKind::Documents),
                TextSource {
                    entity_idx: id,
                    path: path.clone(),
                    kind: TextKind::Documents,
                },
            );
        }
        Ok(sources.into_values().collect())
    }
    pub async fn visit_text_components(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        sources: &[rerun_xr_ingest::normalized_text::TextSource],
        visitor: impl FnMut(
            rerun_xr_ingest::normalized_text::TextDescriptor,
            &mut rerun_xr_ingest::normalized_plots::Rows<'_>,
        ) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            sources.len() <= 64,
            "Normalize at most64 text sources per query"
        );
        let allowed = self.text_sources()?;
        let mut chosen = BTreeSet::new();
        for source in sources {
            ensure!(
                allowed.contains(source),
                "Text source was not selected by the fixed preparation profile"
            );
            ensure!(
                chosen.insert((source.entity_idx, source.kind)),
                "Duplicate normalized text source"
            );
        }
        let paths = sources
            .iter()
            .map(|s| (s.entity_idx, s.path.clone()))
            .collect::<BTreeSet<_>>()
            .into_iter()
            .collect();
        self.with_component_snapshot(timeline, window, paths, |hub, store| {
            hub.visit_normalized_text_components(store, timeline, sources, window, visitor)
        })
        .await
    }

    /// Normalize one bounded plot-source interval without assembling/rendering a SERS window.
    /// A separate source instance keeps temporary query state and source-memory leases out of scene export.
    pub async fn visit_plot_components(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        sources: &[rerun_xr_ingest::rich_series::PlotSource],
        visitor: impl FnMut(
            rerun_xr_ingest::normalized_plots::ComponentDescriptor,
            &mut rerun_xr_ingest::normalized_plots::Rows<'_>,
        ) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            sources.len() <= 64,
            "Normalize at most64 plot sources per query"
        );
        let allowed = self.plot_sources()?;
        let mut chosen = BTreeSet::new();
        for source in sources {
            ensure!(
                allowed
                    .iter()
                    .any(|candidate| candidate.entity_idx == source.entity_idx
                        && candidate.path == source.path
                        && candidate.kind == source.kind),
                "Component source was not selected by the fixed preparation profile"
            );
            ensure!(
                chosen.insert((source.entity_idx, format!("{:?}", source.kind))),
                "Duplicate normalized source selection"
            );
        }
        let paths: Vec<_> = sources
            .iter()
            .map(|source| (source.entity_idx, source.path.clone()))
            .collect::<BTreeSet<_>>()
            .into_iter()
            .collect();
        self.with_component_snapshot(timeline, window, paths, |hub, store| {
            hub.visit_normalized_plot_components(store, timeline, sources, window, visitor)
        })
        .await
    }

    async fn with_component_snapshot<T>(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        paths: Vec<(u32, String)>,
        operation: impl FnOnce(&mut rerun_xr_ingest::StoreHub, &str) -> Result<T>,
    ) -> Result<T> {
        self.with_component_snapshot_options(timeline, window, paths, false, operation)
            .await
    }

    async fn with_component_snapshot_options<T>(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        paths: Vec<(u32, String)>,
        spatial: bool,
        operation: impl FnOnce(&mut rerun_xr_ingest::StoreHub, &str) -> Result<T>,
    ) -> Result<T> {
        use rerun_xr_ingest::paging::{
            plan::{PageEntity, PagePlan},
            snapshot::PageCache,
        };
        ensure!(
            !self.frame_started,
            "Use a fresh preparation source for normalized components"
        );
        ensure!(
            window[0] <= window[1],
            "Invalid normalized component window"
        );
        let definition = self.recording["timelines"]
            .as_array()
            .context("Missing original timelines")?
            .iter()
            .find(|value| value["name"] == timeline)
            .context("Unknown component timeline")?;
        ensure!(
            window[0]
                >= definition["range"][0]
                    .as_i64()
                    .context("Missing original timeline minimum")?
                && window[1]
                    <= definition["range"][1]
                        .as_i64()
                        .context("Missing original timeline maximum")?,
            "Normalized component window outside recording range"
        );
        let store = self
            .client
            .store
            .clone()
            .context("Missing component recording")?;
        let source = self
            .owner
            .source()
            .context("Normalized component preparation requires indexed source access")?;
        let ticket = self.owner.source_ticket();
        let plan = PagePlan {
            store: store.clone(),
            timeline: timeline.to_owned(),
            cursor: window[0],
            entities: paths
                .iter()
                .map(|(_, path)| PageEntity {
                    path: path.clone(),
                    spatial,
                    range: Some(window),
                    sample_times: vec![],
                })
                .collect(),
            origins: BTreeSet::new(),
            class_caps: vec![30],
        };
        let compiled = self
            .owner
            .with_metadata(|hub| plan.compile(&source, hub, &ticket))?;
        if self.component_cache.is_none() {
            // This source never submitted a scene job, so its idle worker owns no decoded data.
            self.worker.take();
            let allowance = source
                .limits
                .chunk_bytes
                .max(256 * 1024 * 1024)
                .min(source.budget.limit());
            self.component_cache = Some(PageCache::new(source, allowance)?);
        }
        let mut snapshot = self
            .component_cache
            .as_mut()
            .unwrap()
            .prepare(&compiled, &ticket)
            .await?;
        ticket.check()?;
        let working_bytes = crate::paging_session::working_admission(&snapshot, &self.client)?;
        let _working = self
            .component_cache
            .as_mut()
            .unwrap()
            .reserve_working(working_bytes, &ticket)?;
        snapshot.run(|hub| operation(hub, &store))
    }

    /// Original authored table identities, with no socket or source-cell reads.
    pub fn table_views(&self) -> Result<Vec<PreparedTableView>> {
        let mut result = Vec::new();
        let layout = self
            .client
            .layout
            .as_ref()
            .context("Missing table layout")?;
        let ids = layout
            .data_views
            .iter()
            .filter(|v| v.class == "Dataframe" && self.client.subscribed.contains(&v.view_id))
            .map(|v| v.view_id)
            .collect::<BTreeSet<_>>();
        ensure!(
            ids.len() <= crate::table_session::MAX_VIEWS,
            "Table view admission exceeded"
        );
        for id in ids {
            let members = layout
                .data_views
                .iter()
                .filter(|v| v.view_id == id && v.class == "Dataframe")
                .collect::<Vec<_>>();
            let raw = &members[0].settings;
            let paths = members
                .iter()
                .filter_map(|v| {
                    self.client
                        .entities
                        .get(&v.path)
                        .map(|index| (*index, v.path.clone()))
                })
                .collect::<Vec<_>>();
            if paths.is_empty() {
                continue;
            }
            let view_id = crate::recorded_views::delivery_view(id);
            let epoch = crate::table_session::epoch(&self.client, view_id, &paths, raw)?;
            result.push(PreparedTableView {
                view_id,
                epoch,
                source_ids: paths.iter().map(|(id, _)| *id).collect(),
                settings: rerun_xr_ingest::tables::Settings::recorded(raw)?,
                paths,
            });
        }
        Ok(result)
    }

    pub fn table_schema(
        &self,
        timeline: &str,
        view: &PreparedTableView,
        settings: &rerun_xr_ingest::tables::Settings,
    ) -> Result<Vec<rerun_xr_ingest::tables::Column>> {
        self.owner.with_metadata(|hub| {
            hub.table_schema(
                self.client
                    .store
                    .as_deref()
                    .context("Missing table store")?,
                timeline,
                &view.paths,
                settings,
            )
        })
    }

    /// Independent native dataframe conversion with its own bounded page plan.
    /// It never replaces a playback worker generation or borrows scene residency.
    pub async fn table_batch(
        &mut self,
        timeline: &str,
        view: &PreparedTableView,
        settings: &rerun_xr_ingest::tables::Settings,
        request: &rerun_xr_ingest::tables::Request,
    ) -> Result<PreparedTableBatch> {
        use rerun_xr_ingest::paging::snapshot::PageCache;
        ensure!(
            !self.frame_started,
            "Use a fresh source for table preparation"
        );
        let store = self.client.store.clone().context("Missing table store")?;
        let source = self
            .owner
            .source()
            .context("Tables need indexed source access")?;
        let ticket = self.owner.source_ticket();
        let plan = self.owner.with_metadata(|hub| {
            source.table_page_plan(
                hub,
                &store,
                timeline,
                &view.paths,
                settings,
                request,
                &ticket,
            )
        })?;
        if self.component_cache.is_none() {
            self.worker.take();
            let allowance = source
                .limits
                .chunk_bytes
                .max(256 * 1024 * 1024)
                .min(source.budget.limit());
            self.component_cache = Some(PageCache::new(source, allowance)?);
        }
        let mut snapshot = self
            .component_cache
            .as_mut()
            .unwrap()
            .prepare(&plan, &ticket)
            .await?;
        ticket.check()?;
        let working_bytes = 8 * 1024 * 1024; // Same native conversion arena as paging_tables.
        let _working = self
            .component_cache
            .as_mut()
            .unwrap()
            .reserve_working(working_bytes, &ticket)?;
        let page =
            snapshot.run(|hub| hub.table_page(&store, timeline, &view.paths, settings, request))?;
        Ok(PreparedTableBatch {
            candidates: plan.candidates.clone(),
            page,
        })
    }

    /// Stream original source clocks without the historical two-million-timestamp materialization.
    pub fn visit_source_times(
        &self,
        timeline: &str,
        mut visit: impl FnMut(i64) -> Result<()>,
    ) -> Result<()> {
        let definition = self.recording["timelines"]
            .as_array()
            .context("Missing recording timelines")?
            .iter()
            .find(|value| value["name"] == timeline)
            .context("Unknown source timeline")?;
        if definition
            .get("navigation")
            .is_some_and(|value| !value.is_null())
        {
            return Ok(());
        }
        let store = self
            .client
            .store
            .as_deref()
            .context("No selected recording")?;
        if let Some(source) = self.owner.source() {
            let ticket = self.owner.source_ticket();
            let mut previous = None;
            source
                .index
                .rows(&TimeKey::rows(store, timeline), &ticket, |row| {
                    if row.time != i64::MIN && previous != Some(row.time) {
                        visit(row.time)?;
                        previous = Some(row.time);
                    }
                    Ok(())
                })
        } else {
            self.owner.with_metadata(|hub| {
                for time in hub.recorded_times(store, timeline, 2_000_000)? {
                    visit(time)?;
                }
                Ok(())
            })
        }
    }

    pub fn source_sha256(&self) -> Option<String> {
        self.owner
            .source()
            .map(|source| source.source_sha256.clone())
    }
    /// Original source placements across a bounded window; no render-rate clock scope.
    pub async fn pose_trajectory(
        &mut self,
        timeline: &str,
        window: [i64; 2],
        path: &str,
        maximum_gap: i64,
    ) -> Result<Value> {
        let entity = self.recording["entities"]
            .as_array()
            .context("Missing pose source inventory")?
            .iter()
            .find(|e| e["path"] == path)
            .context("Unknown pose source entity")?;
        let index = u32::try_from(
            entity["entity_idx"]
                .as_u64()
                .context("Invalid pose entity identity")?,
        )?;
        self.with_component_snapshot_options(
            timeline,
            window,
            vec![(index, path.to_owned())],
            true,
            |hub, store| hub.pose_trajectory(store, timeline, path, window, maximum_gap),
        )
        .await
    }
    pub fn recording(&self) -> &Value {
        &self.recording
    }
    pub fn resolved_profile(&self) -> &ReplayProfile {
        &self.resolved_profile
    }
    pub fn peak_source_bytes(&self) -> Option<u64> {
        self.owner.source().map(|source| source.budget.peak())
    }
}
impl Drop for PreparationSource {
    fn drop(&mut self) {
        if let Some(worker) = &self.worker {
            worker.cancel();
        }
        self.owner.cancel();
    }
}

#[cfg(test)]
#[path = "preparation_asset_cache_tests.rs"]
mod asset_cache_tests;
