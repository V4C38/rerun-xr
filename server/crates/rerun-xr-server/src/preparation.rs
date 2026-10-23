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

/// One original recording and fixed profile. No socket, host credentials, pairing or discovery starts.
pub struct PreparationSource {
    owner: Arc<FileOwner>,
    worker: Option<Worker>,
    client: ClientSession,
    recording: Value,
    resolved_profile: ReplayProfile,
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
        client.budget(Some(profile.rates.clone()), Some(profile.budgets.clone()))?;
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
        })
    }

    pub async fn frame(&mut self, timeline: &str, cursor: i64) -> Result<PreparedFrame> {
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
