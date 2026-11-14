//! M0 read-path experiments using the pinned upstream Rerun store and transforms.
mod annotations;
#[cfg(feature = "ros")]
pub mod assets;
pub mod audio;
pub mod axes;
pub mod blueprint;
pub mod density;
pub mod depth;
mod depth_decode;
pub mod geo;
pub mod geometry;
pub mod graphs;
#[cfg(feature = "grids")]
pub mod grids;
pub mod image_canvas;
pub mod image_color;
pub mod image_formats;
pub mod image_overlays;
pub mod image_pixels;
pub mod image_sampling;
pub mod images;
#[cfg(feature = "ros")]
pub mod instance_poses;
#[cfg(feature = "ros")]
pub mod labels;
pub mod lazy;
pub mod live;
#[cfg(feature = "ros")]
mod marker_styles;
pub mod meshes;
pub mod navigation;
pub mod normalized_bars;
pub mod normalized_plots;
pub mod normalized_text;
#[cfg(feature = "paging")]
pub mod paging;
pub mod palettes;
mod panel_query;
#[cfg(feature = "ros")]
pub mod pose_fixture;
pub mod pose_options;
pub mod pose_trajectory;
#[cfg(feature = "ros")]
mod posed_solids;
#[cfg(feature = "ros")]
mod posed_wires;
#[cfg(feature = "ros")]
mod primitive_geometry;
pub mod rich_panels_fixture;
pub mod rich_series;
pub mod robotics;
#[cfg(feature = "ros")]
pub mod ros;
mod sampling;
pub mod series;
#[cfg(feature = "ros")]
pub mod skeletons;
pub mod source;
mod source_time_access;
pub mod source_times;
pub mod temporal;
pub mod tensors;
pub mod text_panels;
pub mod video;
#[cfg(feature = "volumes")]
pub mod volumes;
use std::collections::HashMap;

use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_msg::LogMsg;
use re_log_types::{EntityPath, StoreId};
use re_sdk_types::archetypes::{Points3D, Transform3D};
use re_tf::{TransformFrameIdHash, TransformResolutionCache};
use serde::Serialize;

#[derive(Debug, Serialize)]
pub struct Sample {
    pub store_id: String,
    pub timeline: String,
    pub time: i64,
    pub entity: String,
    pub point_count: Option<usize>,
    pub target_from_entity: Option<[f64; 12]>,
    pub transform_error: Option<String>,
}

#[derive(Debug, Serialize)]
pub struct CatalogEntry {
    pub store_id: String,
    pub recording: bool,
    pub timelines: Vec<String>,
    pub entities: Vec<String>,
}

pub struct Recording {
    #[cfg(feature = "ros")]
    pub(crate) import_resource_root: Option<std::path::PathBuf>,
    #[cfg(feature = "splats")]
    splat_cache: splats::cache::Cache,
    pub(crate) tensor_ranges: tensors::RangeCache,
    #[cfg(feature = "volumes")]
    pub(crate) volume_cache: volumes::cache::VolumeCache,
    pub db: EntityDb,
    pub transforms: TransformResolutionCache,
    pub(crate) density_cache: density::DensityCache,
    pub(crate) video_cache: video::VideoCache,
    #[cfg(feature = "ros")]
    pub(crate) asset_cache: assets::AssetCache,
}

impl Recording {
    /// Keep all source/cache families initialized identically for live and paged queries.
    pub(crate) fn from_db(db: EntityDb) -> Self {
        let transforms = TransformResolutionCache::new(&db);
        Self {
            #[cfg(feature = "ros")]
            import_resource_root: None,
            db,
            transforms,
            #[cfg(feature = "volumes")]
            volume_cache: Default::default(),
            #[cfg(feature = "splats")]
            splat_cache: Default::default(),
            tensor_ranges: Default::default(),
            density_cache: Default::default(),
            video_cache: Default::default(),
            #[cfg(feature = "ros")]
            asset_cache: Default::default(),
        }
    }
}

#[derive(Default)]
pub struct StoreHub {
    recordings: HashMap<StoreId, Recording>,
    blueprints: std::cell::RefCell<blueprint::BlueprintRegistry>,
}

impl StoreHub {
    pub fn ingest(&mut self, message: &LogMsg) -> Result<()> {
        self.ingest_with_events(message).map(|_| ())
    }

    /// Authoritative store events, retained only until live dirtiness has consumed them.
    pub fn ingest_with_events(
        &mut self,
        message: &LogMsg,
    ) -> Result<Vec<re_chunk_store::ChunkStoreEvent>> {
        self.blueprints.get_mut().observe(message)?;
        if matches!(message, LogMsg::BlueprintActivationCommand(_)) {
            return Ok(vec![]);
        }
        let store_id = message.store_id().clone();
        if matches!(message, LogMsg::SetStoreInfo(..)) {
            self.recordings
                .entry(store_id.clone())
                .or_insert_with(|| Recording::from_db(EntityDb::new(store_id.clone())));
        }
        let recording = self
            .recordings
            .get_mut(&store_id)
            .context("Rerun data arrived before SetStoreInfo")?;
        let events = recording.db.add_log_msg(message)?;
        recording.transforms.process_store_events(events.iter());
        Ok(events)
    }

    pub fn recordings(&self) -> impl Iterator<Item = (&StoreId, &Recording)> {
        self.recordings.iter()
    }

    pub fn catalog(&self) -> Vec<CatalogEntry> {
        let mut entries: Vec<_> = self
            .recordings
            .iter()
            .map(|(id, recording)| CatalogEntry {
                store_id: id.to_string(),
                recording: id.is_recording(),
                timelines: recording
                    .db
                    .timelines()
                    .into_keys()
                    .map(|name| name.to_string())
                    .collect(),
                entities: recording
                    .db
                    .sorted_entity_paths()
                    .map(ToString::to_string)
                    .collect(),
            })
            .collect();
        entries.sort_by(|a, b| a.store_id.cmp(&b.store_id));
        entries
    }

    /// Physical source inventory for provenance; not a claim of visualizer support.
    pub fn inventory(&self) -> serde_json::Value {
        let mut stores = Vec::new();
        for (id, recording) in self.recordings() {
            let mut entities =
                std::collections::BTreeMap::<String, std::collections::BTreeSet<String>>::new();
            let engine = recording.db.storage_engine();
            let source = engine.store();
            let schema = source.schema();
            for path in recording.db.sorted_entity_paths() {
                let components = entities.entry(path.to_string()).or_default();
                if let Some(known) = schema.all_components_for_entity(path) {
                    for &component in known {
                        if let Some(descriptor) =
                            schema.entity_component_descriptor(path, component)
                        {
                            components.insert(format!(
                                "{}:{}",
                                descriptor
                                    .archetype
                                    .as_ref()
                                    .map(ToString::to_string)
                                    .unwrap_or_default(),
                                descriptor.component
                            ));
                        }
                    }
                }
            }
            stores.push(serde_json::json!({"store_id": id.to_string(), "recording": id.is_recording(), "entities": entities}));
        }
        stores.sort_by_key(|s| s["store_id"].as_str().unwrap().to_owned());
        serde_json::json!(stores)
    }

    pub fn sample(
        &mut self,
        timeline: &str,
        times: &[i64],
        entities: &[EntityPath],
        target: &EntityPath,
    ) -> Result<Vec<Sample>> {
        ensure!(
            !times.is_empty() && !entities.is_empty(),
            "Specify at least one time and entity"
        );
        let mut recordings: Vec<_> = self
            .recordings
            .iter_mut()
            .filter(|(id, _)| id.is_recording())
            .collect();
        recordings.sort_by_key(|(id, _)| id.to_string());
        ensure!(
            !recordings.is_empty(),
            "Source contains no recording stores"
        );
        let component = Points3D::descriptor_positions().component;
        let mut samples = Vec::new();
        for (id, recording) in recordings {
            let timeline_name = recording
                .db
                .timelines()
                .into_keys()
                .find(|name| name.as_str() == timeline)
                .with_context(|| format!("Timeline {timeline:?} is absent from recording {id}"))?;
            recording.transforms.ensure_timeline_is_initialized(
                recording.db.storage_engine().store(),
                timeline_name,
            );
            for &time in times {
                let query = LatestAtQuery::new(timeline_name, time);
                let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
                for entity in entities {
                    let result = recording.db.latest_at(&query, entity, [component]);
                    let point_count = result
                        .component_batch_raw(component)
                        .map(|array| array.len());
                    let (_, transform) = forest
                        .transform_from_to(
                            TransformFrameIdHash::from_entity_path(target),
                            std::iter::once(TransformFrameIdHash::from_entity_path(entity)),
                            &|_| 1.0,
                        )
                        .next()
                        .context("TransformForest returned no result")?;
                    let (target_from_entity, transform_error) = match transform {
                        Ok(transform) => (Some(transform.target_from_source.to_cols_array()), None),
                        Err(error) => (None, Some(error.to_string())),
                    };
                    samples.push(Sample {
                        store_id: id.to_string(),
                        timeline: timeline.to_owned(),
                        time,
                        entity: entity.to_string(),
                        point_count,
                        target_from_entity,
                        transform_error,
                    });
                }
            }
        }
        Ok(samples)
    }
}

/// Three entities at three times, with static parent and changing child transforms.
pub fn deterministic_fixture() -> Result<Vec<LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_m0_fixture").memory()?;
    recording.log_static("world", &Transform3D::from_translation([10.0, 20.0, 30.0]))?;
    for frame in 0..3_i64 {
        recording.set_time_sequence("frame", frame * 10);
        for (index, name) in ["world/a", "world/b", "world/c"].iter().enumerate() {
            let count = (frame as usize + 1) * (index + 1);
            let points: Vec<[f32; 3]> = (0..count)
                .map(|point| [point as f32, index as f32, 0.0])
                .collect();
            recording.log(*name, &Points3D::new(points))?;
            recording.log(
                *name,
                &Transform3D::from_translation([frame as f32, index as f32, 1.0]),
            )?;
        }
    }
    recording.flush_blocking()?;
    Ok(storage.take())
}

pub fn open_rrd(path: &std::path::Path) -> Result<StoreHub> {
    let file = std::fs::File::open(path).with_context(|| format!("Opening {}", path.display()))?;
    decode_rrd(std::io::BufReader::new(file))
}

pub fn decode_rrd(reader: impl std::io::BufRead) -> Result<StoreHub> {
    let decoder = re_log_encoding::rrd::Decoder::<LogMsg>::decode_eager(reader)?;
    let mut hub = StoreHub::default();
    for message in decoder {
        hub.ingest(&message?)?;
    }
    ensure!(
        !hub.recordings.is_empty(),
        "RRD contains no store metadata (empty, invalid, or truncated input)"
    );
    Ok(hub)
}

pub fn write_fixture(path: &std::path::Path) -> Result<()> {
    let messages = deterministic_fixture()?;
    let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::write(path, bytes).with_context(|| format!("Writing {}", path.display()))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn entities() -> Vec<EntityPath> {
        ["world/a", "world/b", "world/c"]
            .map(EntityPath::from)
            .to_vec()
    }

    #[test]
    fn points_and_hierarchical_transforms_follow_latest_at() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let samples = hub.sample("frame", &[0, 10, 20], &entities(), &EntityPath::root())?;
        assert_eq!(samples.len(), 9);
        for (index, sample) in samples.iter().enumerate() {
            let frame = index / 3;
            let entity = index % 3;
            assert_eq!(sample.point_count, Some((frame + 1) * (entity + 1)));
            let matrix = sample
                .target_from_entity
                .context("fixture transform must resolve")?;
            assert_eq!(
                &matrix[9..12],
                &[10.0 + frame as f64, 20.0 + entity as f64, 31.0]
            );
        }
        let between = hub.sample("frame", &[5, 15], &entities(), &EntityPath::root())?;
        assert_eq!(between[0].point_count, Some(1));
        assert_eq!(between[3].point_count, Some(2));
        Ok(())
    }

    #[test]
    fn replayed_messages_do_not_duplicate_points() -> Result<()> {
        let mut hub = StoreHub::default();
        let messages = deterministic_fixture()?;
        for message in messages.iter().chain(messages.iter()) {
            hub.ingest(message)?;
        }
        let samples = hub.sample("frame", &[20], &entities(), &EntityPath::root())?;
        assert_eq!(
            samples.iter().map(|s| s.point_count).collect::<Vec<_>>(),
            vec![Some(3), Some(6), Some(9)]
        );
        Ok(())
    }

    #[test]
    fn invalid_rrd_and_unknown_timeline_fail_explicitly() -> Result<()> {
        assert!(decode_rrd(std::io::Cursor::new(b"not an rrd")).is_err());
        let mut hub = StoreHub::default();
        for message in deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        assert!(
            hub.sample("typo", &[0], &entities(), &EntityPath::root())
                .is_err()
        );
        Ok(())
    }

    #[test]
    fn lazy_store_materializes_only_one_entity() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("fixture.rrd");
        write_fixture(&path)?;
        let result =
            futures::executor::block_on(lazy::sample(&path, "frame", 10, &"world/b".into()))?;
        assert_eq!(result.point_count, Some(4));
        assert_eq!(
            result.loaded_entity_paths,
            vec![EntityPath::from("world/b").to_string()]
        );
        assert!(result.loaded_chunks > 0 && result.loaded_chunks < result.manifest_chunks as u64);
        Ok(())
    }
}

pub mod placement_refresh;
#[cfg(feature = "splats")]
pub mod splats;

pub mod selection;

pub use sampling::with_entity_rate_overrides;
mod scheduled_forest;
#[cfg(feature = "tables")]
pub mod tables;
pub mod transform_clock;

pub mod bar_charts;
pub mod state_timeline;

pub mod line_radii;

pub mod navigation_pose;

pub mod go2_source;
