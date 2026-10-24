//! Clear-aware, capped Asset3D extraction with immutable CPU model reuse.
use super::*;
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use re_chunk_store::LatestAtQuery;
use re_sdk_types::{archetypes::Asset3D, components as c};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet, VecDeque},
    sync::{Arc, Mutex},
};
const MODEL_CACHE_ENTRIES: usize = 16;
const MODEL_CACHE_BYTES: usize = 64 * 1024 * 1024;
#[derive(Default, Clone)]
pub struct AssetCache(Arc<Mutex<AssetCacheState>>);
#[derive(Default, Clone, Copy, Debug)]
pub struct AssetCacheStats {
    pub entries: usize,
    pub bytes: usize,
    pub loads: usize,
}
struct CachedAsset {
    model: CpuAsset,
    _charge: Option<Arc<crate::paging::budget::PageCharge>>,
}
impl std::ops::Deref for CachedAsset {
    type Target = CpuAsset;
    fn deref(&self) -> &CpuAsset {
        &self.model
    }
}
#[derive(Default)]
struct AssetCacheState {
    entries: BTreeMap<String, Arc<CachedAsset>>,
    bytes: usize,
    recent: VecDeque<String>,
    loads: usize,
    budget: Option<Arc<crate::paging::budget::PageBudget>>,
}
impl AssetCache {
    pub(crate) fn paged(budget: Arc<crate::paging::budget::PageBudget>) -> Self {
        Self(Arc::new(Mutex::new(AssetCacheState {
            budget: Some(budget),
            ..Default::default()
        })))
    }
    #[cfg(test)]
    pub(crate) fn resident_bytes(&self) -> usize {
        self.stats().bytes
    }
    // Paged models carry independent source-budget leases; application leases must
    // not charge their shared allocation again for every detached snapshot.
    pub(crate) fn application_bytes(&self) -> usize {
        let state = self.0.lock().unwrap_or_else(|p| p.into_inner());
        if state.budget.is_some() {
            0
        } else {
            state.bytes
        }
    }
    pub(crate) fn stats(&self) -> AssetCacheStats {
        let state = self.0.lock().unwrap_or_else(|p| p.into_inner());
        AssetCacheStats {
            entries: state.entries.len(),
            bytes: state.bytes,
            loads: state.loads,
        }
    }
    pub(crate) fn clear(&self) {
        self.0.lock().unwrap_or_else(|p| p.into_inner()).clear();
    }
    fn get_or_load(
        &self,
        key: String,
        bytes: &[u8],
        media: Option<&str>,
        base: Option<&Path>,
    ) -> Result<Arc<CachedAsset>> {
        self.0
            .lock()
            .map_err(|_| anyhow::anyhow!("CPU asset cache poisoned"))?
            .get_or_load(key, bytes, media, base)
    }
}
#[derive(Clone, Debug)]
pub struct AssetDraw {
    pub asset_from_mesh: [f64; 12],
    pub mesh_index: usize,
    pub root_from_mesh: [f64; 12],
}
#[derive(Debug)]
pub struct AssetEntity {
    pub root_from_asset: Option<[f64; 12]>,
    pub path: String,
    pub meshes: Vec<MeshTile>,
    pub draws: Vec<AssetDraw>,
    pub bounds_min: Option<[f32; 3]>,
    pub bounds_max: Option<[f32; 3]>,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub reason: Option<String>,
}
fn resident(model: &CpuAsset) -> usize {
    model
        .meshes
        .iter()
        .map(|m| {
            m.positions.len() * 36
                + m.indices.len() * 4
                + m.texture.as_ref().map(|t| t.body.len()).unwrap_or(0)
        })
        .sum::<usize>()
        + model.instances.len() * 104
        + model.warnings.capacity() * std::mem::size_of::<String>()
        + model.warnings.iter().map(String::capacity).sum::<usize>()
}
impl AssetCacheState {
    fn clear(&mut self) {
        self.entries.clear();
        self.recent.clear();
        self.bytes = 0;
    }

    fn get_or_load(
        &mut self,
        key: String,
        bytes: &[u8],
        media: Option<&str>,
        base: Option<&Path>,
    ) -> Result<Arc<CachedAsset>> {
        if let Some(model) = self
            .entries
            .get(&key)
            .filter(|m| m.resources.iter().all(ResourceStamp::current))
            .cloned()
        {
            self.touch(&key);
            return Ok(model);
        }
        if let Some(old) = self.entries.remove(&key) {
            self.bytes = self.bytes.saturating_sub(resident(&old));
            self.recent.retain(|entry| entry != &key);
        }
        self.loads = self.loads.saturating_add(1);
        let model = load(bytes, media, base, &AssetLimits::default())?;
        let size = resident(&model);
        ensure!(
            size <= 256 * 1024 * 1024,
            "CPU asset model exceeds256MiB cache"
        );
        let mut cacheable = size <= MODEL_CACHE_BYTES;
        let charge = if cacheable {
            if let Some(budget) = self.budget.clone() {
                match budget.reserve(size as u64) {
                    Ok(charge) => Some(charge),
                    Err(_) => {
                        self.clear();
                        match budget.reserve(size as u64) {
                            Ok(charge) => Some(charge),
                            Err(_) => {
                                cacheable = false;
                                None
                            }
                        }
                    }
                }
            } else {
                None
            }
        } else {
            None
        };
        let model = Arc::new(CachedAsset {
            model,
            _charge: charge,
        });
        if cacheable {
            self.retain(key, model.clone(), MODEL_CACHE_BYTES)?;
        }
        Ok(model)
    }
    fn touch(&mut self, key: &str) {
        self.recent.retain(|entry| entry != key);
        self.recent.push_back(key.to_owned());
    }
    fn retain(&mut self, key: String, model: Arc<CachedAsset>, byte_limit: usize) -> Result<()> {
        let size = resident(&model);
        // Large previously supported models remain full fidelity and are returned
        // uncached. The existing 256MiB single-model admission bound is unchanged.
        if size > byte_limit {
            return Ok(());
        }
        while self.entries.len() >= MODEL_CACHE_ENTRIES || self.bytes + size > byte_limit {
            let oldest = self
                .recent
                .pop_front()
                .context("CPU asset cache admission failed")?;
            let old = self
                .entries
                .remove(&oldest)
                .context("CPU asset cache recency disagreement")?;
            self.bytes = self.bytes.saturating_sub(resident(&old));
        }
        self.bytes += size;
        self.touch(&key);
        self.entries.insert(key, model);
        Ok(())
    }
}
type PreparedAsset = (
    Vec<MeshTile>,
    Vec<AssetDraw>,
    [f32; 3],
    [f32; 3],
    Vec<String>,
);
impl StoreHub {
    /// An empty visible set suppresses all CPU decoding and geometry extraction.
    #[allow(clippy::too_many_arguments)]
    pub fn assets_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_triangles: usize,
    ) -> Result<Vec<AssetEntity>> {
        self.assets_at_with_frame(store, timeline, cursor, visible, cap, max_triangles, false)
    }
    /// Canonical node draws plus current root W; root bounds remain authoritative.
    /// Callers compose W*pose*asset_from_mesh, never conjugate/invert W.
    #[allow(clippy::too_many_arguments)]
    pub fn assets_at_with_frame(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        visible: Option<&BTreeSet<String>>,
        cap: u32,
        max_triangles: usize,
        canonical: bool,
    ) -> Result<Vec<AssetEntity>> {
        ensure!(
            (1..=2).contains(&cap) && max_triangles > 0 && max_triangles <= 2_000_000,
            "Invalid Asset3D query budgets"
        );
        let temporal = self
            .timeline_info(store)?
            .into_iter()
            .find(|t| t.name == timeline)
            .context("Unknown timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let current = LatestAtQuery::new(name, cursor);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        let mut output = Vec::new();
        let component = Asset3D::descriptor_blob().component;
        for path in recording.db.sorted_entity_paths() {
            if visible.is_some_and(|set| !set.contains(&path.to_string())) {
                continue;
            }
            let Some(sample) = crate::sampling::sample(
                recording,
                &crate::sampling::SamplingQuery {
                    rate_class: "meshes",
                    timeline: name,
                    cursor,
                    cap,
                    temporal,
                },
                path,
                component,
            )?
            else {
                continue;
            };
            let query = LatestAtQuery::new(name, sample.time);
            let media = Asset3D::descriptor_media_type().component;
            let factor = Asset3D::descriptor_albedo_factor().component;
            let latest = recording
                .db
                .latest_at(&query, path, [component, media, factor]);
            let mut root_from_asset = None;
            let mut entity = AssetEntity {
                root_from_asset: None,
                path: path.to_string(),
                meshes: Vec::new(),
                draws: Vec::new(),
                bounds_min: None,
                bounds_max: None,
                sample_time: sample.time,
                source_hz: sample.source_hz,
                delivered_hz: sample.delivered_hz,
                reason: None,
            };
            let result = (|| -> Result<PreparedAsset> {
                let blobs = latest
                    .component_batch::<c::Blob>(component)
                    .context("Asset3D blob missing")?;
                ensure!(blobs.len() == 1, "Asset3D requires one blob");
                let bytes: &[u8] = &blobs[0].0;
                let media_values = latest
                    .component_batch::<c::MediaType>(media)
                    .unwrap_or_default();
                ensure!(
                    media_values.len() <= 1,
                    "Asset3D requires uniform media type"
                );
                let media = media_values.first().map(|v| v.0.as_str());
                let metadata = crate::ros::cards::provenance(&recording.db, &query, path);
                let base = metadata
                    .as_ref()
                    .and_then(|m| m["mesh_resolved"].as_str())
                    .map(Path::new)
                    .and_then(Path::parent)
                    .or(recording.import_resource_root.as_deref());
                let mut hash = Sha256::new();
                hash.update(bytes);
                hash.update(media.unwrap_or("").as_bytes());
                if let Some(base) = base {
                    hash.update(base.to_string_lossy().as_bytes());
                }
                let key = format!("{:x}", hash.finalize());
                let model = recording.asset_cache.get_or_load(key, bytes, media, base)?;
                let (_, world) = forest
                    .transform_from_to(
                        forest.default_target_frame(),
                        std::iter::once(crate::robotics::source_frame(
                            &recording.db,
                            &current,
                            path,
                        )),
                        &|_| 1.,
                    )
                    .next()
                    .context("Missing Asset3D frame")?;
                let matrix = world?.target_from_source.to_cols_array();
                root_from_asset = canonical.then_some(matrix);
                let used: BTreeSet<usize> = model
                    .instances
                    .iter()
                    .map(|instance| instance.mesh_index)
                    .collect();
                let remap: BTreeMap<usize, usize> = used
                    .iter()
                    .enumerate()
                    .map(|(new, &old)| (old, new))
                    .collect();
                let mut meshes = used
                    .iter()
                    .map(|&index| model.meshes[index].clone())
                    .collect::<Vec<_>>();
                let mut draws = model
                    .instances
                    .iter()
                    .map(|instance| AssetDraw {
                        asset_from_mesh: instance.asset_from_mesh,
                        mesh_index: remap[&instance.mesh_index],
                        root_from_mesh: compose(&matrix, &instance.asset_from_mesh),
                    })
                    .collect::<Vec<_>>();
                let factors = latest
                    .component_batch::<c::AlbedoFactor>(factor)
                    .unwrap_or_default();
                ensure!(factors.len() <= 1, "Asset3D factor must be uniform");
                if let Some(factor) = factors.first() {
                    let color = factor.0.0.to_be_bytes();
                    let embedded = metadata
                        .as_ref()
                        .and_then(|m| m["mesh_use_embedded_materials"].as_bool());
                    for mesh in &mut meshes {
                        if embedded == Some(false) {
                            mesh.texture = None;
                            mesh.colours.fill([255; 4]);
                            mesh.albedo_factor = color;
                        } else if embedded == Some(true) {
                            mesh.albedo_factor = std::array::from_fn(|i| {
                                if i == 3 {
                                    ((mesh.albedo_factor[i] as u32 * color[i] as u32 + 127) / 255)
                                        as u8
                                } else {
                                    multiply_srgb(mesh.albedo_factor[i], color[i])
                                }
                            });
                        } else {
                            mesh.albedo_factor = color;
                        }
                    }
                }
                let total = meshes.iter().map(|m| m.indices.len() / 3).sum::<usize>();
                if total > max_triangles {
                    if max_triangles < meshes.len() {
                        return Err(rerun_xr_scene::MeshBudgetError {
                            requested_triangles: max_triangles,
                            retained_triangles: meshes.len(),
                        }
                        .into());
                    }
                    let quotas = rerun_xr_scene::density_quotas(
                        &meshes
                            .iter()
                            .map(|mesh| mesh.indices.len() / 3)
                            .collect::<Vec<_>>(),
                        max_triangles,
                    )?;
                    meshes = meshes
                        .iter()
                        .zip(quotas)
                        .map(|(mesh, quota)| rerun_xr_scene::simplify_mesh(mesh, quota))
                        .collect::<Result<Vec<_>>>()?;
                }
                let (min, max) = draw_bounds(&meshes, &draws)?;
                if canonical {
                    for draw in &mut draws {
                        draw.root_from_mesh = draw.asset_from_mesh;
                    }
                }
                Ok((meshes, draws, min, max, model.warnings.clone()))
            })();
            match result {
                Ok((meshes, draws, min, max, warnings)) => {
                    if !warnings.is_empty() {
                        entity.reason = Some(warnings.join("; ").chars().take(4096).collect());
                    }
                    entity.root_from_asset = root_from_asset;
                    entity.meshes = meshes;
                    entity.draws = draws;
                    entity.bounds_min = Some(min);
                    entity.bounds_max = Some(max);
                }
                Err(error) if error.is::<rerun_xr_scene::MeshBudgetError>() => return Err(error),
                Err(error) => entity.reason = Some(error.to_string()),
            }
            output.push(entity);
        }
        Ok(output)
    }
}
fn draw_bounds(meshes: &[MeshTile], draws: &[AssetDraw]) -> Result<([f32; 3], [f32; 3])> {
    let boxes = meshes
        .iter()
        .map(|mesh| {
            let min = std::array::from_fn::<_, 3, _>(|axis| {
                mesh.positions
                    .iter()
                    .map(|p| p[axis])
                    .fold(f32::INFINITY, f32::min)
            });
            let max = std::array::from_fn::<_, 3, _>(|axis| {
                mesh.positions
                    .iter()
                    .map(|p| p[axis])
                    .fold(f32::NEG_INFINITY, f32::max)
            });
            (min, max)
        })
        .collect::<Vec<_>>();
    let mut min = [f32::INFINITY; 3];
    let mut max = [f32::NEG_INFINITY; 3];
    for draw in draws {
        let (lo, hi) = boxes
            .get(draw.mesh_index)
            .context("Invalid asset draw mesh index")?;
        ensure!(
            draw.root_from_mesh.iter().all(|v| v.is_finite()),
            "Nonfinite asset draw matrix"
        );
        for bits in 0..8 {
            let corner = std::array::from_fn(|axis| {
                f64::from(if bits & (1 << axis) == 0 {
                    lo[axis]
                } else {
                    hi[axis]
                })
            });
            let transformed = point(&draw.root_from_mesh, corner).map(|v| v as f32);
            ensure!(
                transformed.iter().all(|v| v.is_finite()),
                "Asset draw bounds exceed render precision"
            );
            for axis in 0..3 {
                min[axis] = min[axis].min(transformed[axis]);
                max[axis] = max[axis].max(transformed[axis]);
            }
        }
    }
    ensure!(
        min.iter().chain(&max).all(|v| v.is_finite()),
        "Asset has no finite draw bounds"
    );
    Ok((min, max))
}
fn multiply_srgb(a: u8, b: u8) -> u8 {
    let linear = |v: u8| {
        let x = v as f32 / 255.;
        if x <= 0.04045 {
            x / 12.92
        } else {
            ((x + 0.055) / 1.055).powf(2.4)
        }
    };
    linear_factor([linear(a) * linear(b), 0., 0., 1.])[0]
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn paged_cache_leases_follow_models_across_snapshot_clones_and_clear() -> Result<()> {
        let budget = crate::paging::budget::PageBudget::new(1024 * 1024)?;
        let cache = AssetCache::paged(budget.clone());
        let snapshot = cache.clone();
        let bytes = b"v 0 0 0\nv 0 1 0\nv 0 0 1\nf 1 2 3\n";
        let first = cache.get_or_load("original".into(), bytes, Some("model/obj"), None)?;
        let size = resident(&first);
        assert_eq!(budget.used(), size as u64);
        assert_eq!(
            cache.application_bytes(),
            0,
            "source-charged models must not be charged again per snapshot"
        );
        let second = snapshot.get_or_load("original".into(), bytes, Some("model/obj"), None)?;
        assert!(Arc::ptr_eq(&first, &second));
        assert_eq!(snapshot.stats().loads, 1);
        cache.clear();
        assert_eq!(cache.stats().bytes, 0);
        assert_eq!(
            budget.used(),
            size as u64,
            "borrowed model released its lease early"
        );
        drop(first);
        drop(second);
        assert_eq!(budget.used(), 0);
        let model = snapshot.get_or_load("original".into(), bytes, Some("model/obj"), None)?;
        drop(model);
        assert!(budget.used() > 0);
        drop(cache);
        assert!(budget.used() > 0);
        drop(snapshot);
        assert_eq!(budget.used(), 0);
        let tight = crate::paging::budget::PageBudget::new(1)?;
        let uncached = AssetCache::paged(tight.clone());
        let model = uncached.get_or_load("original".into(), bytes, Some("model/obj"), None)?;
        assert!(
            uncached.stats().entries == 0 && tight.used() == 0 && !model.meshes.is_empty(),
            "optional cache pressure must preserve full original uncached extraction"
        );
        Ok(())
    }
    #[test]
    fn cpu_model_cache_retains_a_complete_arm_and_enforces_lru_byte_limits() -> Result<()> {
        let mut cache = AssetCacheState::default();
        let mut models = Vec::new();
        for i in 0..13 {
            let bytes = format!("v {i} 0 0\nv {i} 1 0\nv {i} 0 1\nf 1 2 3\n").into_bytes();
            let key = format!("model-{i}");
            let model = cache.get_or_load(key.clone(), &bytes, Some("model/obj"), None)?;
            models.push((key, bytes, model));
        }
        assert_eq!(cache.loads, 13);
        for (key, bytes, model) in &models {
            assert!(Arc::ptr_eq(
                model,
                &cache.get_or_load(key.clone(), bytes, Some("model/obj"), None)?
            ));
        }
        assert_eq!(
            cache.loads, 13,
            "unchanged full arm must reuse original CPU models"
        );
        assert_eq!(cache.entries.len(), 13);
        cache.get_or_load(models[0].0.clone(), &models[0].1, Some("model/obj"), None)?;
        for i in 13..17 {
            cache.get_or_load(format!("model-{i}"), &models[0].1, Some("model/obj"), None)?;
        }
        assert_eq!(cache.entries.len(), MODEL_CACHE_ENTRIES);
        assert!(cache.entries.contains_key("model-0"));
        assert!(
            !cache.entries.contains_key("model-1"),
            "evict least recently used, not lexicographic SHA"
        );
        assert!(cache.bytes <= MODEL_CACHE_BYTES);
        let model = models[0].2.clone();
        let size = resident(&model);
        let mut bounded = AssetCacheState::default();
        bounded.retain("first".into(), model.clone(), size)?;
        bounded.retain("second".into(), model.clone(), size)?;
        assert_eq!(bounded.entries.len(), 1);
        assert_eq!(bounded.bytes, size);
        assert!(bounded.entries.contains_key("second"));
        let mut uncached = AssetCacheState::default();
        uncached.retain("large".into(), model.clone(), size - 1)?;
        assert!(uncached.entries.is_empty() && uncached.bytes == 0);
        assert!(
            !model.meshes[0].positions.is_empty(),
            "uncached models retain original geometry"
        );
        Ok(())
    }
    #[test]
    fn named_root_assets_follow_joint_animation_without_a_fabricated_bridge() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("named_root_assets").memory()?;
        rec.log_static("visual", &a::CoordinateFrame::new("joint"))?;
        rec.log_static(
            "visual",
            &a::Asset3D::from_file_contents(super::super::tests::glb(), Some("model/gltf-binary")),
        )?;
        for (time, x) in [(0, 1.), (10, 6.)] {
            rec.set_time_sequence("frame", time);
            rec.log(
                "transforms/joint",
                &a::Transform3D::from_translation([x, 0., 0.])
                    .with_parent_frame("base")
                    .with_child_frame("joint"),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .0
            .to_string();
        let mut initial = None;
        for (time, x) in [(0, 1.), (10, 6.), (0, 1.)] {
            let assets = hub.assets_at_with_frame(&store, "frame", time, None, 2, 1, true)?;
            assert_eq!(assets.len(), 1);
            assert_eq!(assets[0].reason, None);
            let world = assets[0].root_from_asset.unwrap();
            assert_eq!(world[9], x);
            let encoded = assets[0].meshes[0].encode_minor1(0)?;
            if let Some(bytes) = &initial {
                assert_eq!(&encoded, bytes);
            } else {
                initial = Some(encoded);
            }
        }
        // A second disconnected named tree must never be bridged by choosing an
        // arbitrary registry root, even if the mesh visibility filter excludes it.
        rec.set_time_sequence("frame", 20);
        rec.log("other", &a::CoordinateFrame::new("other_child"))?;
        rec.log(
            "transforms/other",
            &a::Transform3D::from_translation([0., 0., 0.])
                .with_parent_frame("other_root")
                .with_child_frame("other_child"),
        )?;
        rec.flush_blocking()?;
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let assets = hub.assets_at_with_frame(&store, "frame", 20, None, 2, 1, true)?;
        assert!(assets[0].reason.is_some());
        assert!(assets[0].meshes.is_empty());
        assert!(
            hub.assets_at_with_frame(&store, "frame", 0, None, 2, 1, true)?[0]
                .reason
                .is_none()
        );
        Ok(())
    }
    #[test]
    #[ignore = "requires original viewer 0.40 URDF recording via RERUN_XR_URDF_RRD"]
    fn original_urdf_visuals_resolve_and_animate_at_selected_seeks() -> Result<()> {
        let path = std::env::var("RERUN_XR_URDF_RRD")?;
        let mut hub = crate::open_rrd(std::path::Path::new(&path))?;
        let (store, visible) = {
            let (id, recording) = hub.recordings().find(|(id, _)| id.is_recording()).unwrap();
            (
                id.to_string(),
                recording
                    .db
                    .sorted_entity_paths()
                    .filter(|p| p.to_string().starts_with("/so_arm100/visual_geometries/"))
                    .map(|p| p.to_string())
                    .collect::<BTreeSet<_>>(),
            )
        };
        type OriginalGeometry = Vec<(String, [f64; 12], Vec<Vec<u8>>)>;
        let mut baseline: Option<OriginalGeometry> = None;
        let mut changed = false;
        for time in [0, 1_000_000_000, 5_000_000_000, 10_000_000_000, 0] {
            let assets = hub.assets_at_with_frame(
                &store,
                "example_time",
                time,
                Some(&visible),
                2,
                2_000_000,
                true,
            )?;
            assert_eq!(assets.len(), 13, "cursor {time}");
            let state = assets
                .iter()
                .map(|asset| {
                    assert_eq!(asset.reason, None, "cursor {time}: {}", asset.path);
                    assert!(!asset.meshes.is_empty() && !asset.draws.is_empty());
                    (
                        asset.path.clone(),
                        asset.root_from_asset.unwrap(),
                        asset
                            .meshes
                            .iter()
                            .map(|m| {
                                let mut geometry = m.clone();
                                geometry.albedo_factor = [255; 4];
                                geometry.encode_minor1(0)
                            })
                            .collect::<Result<Vec<_>>>(),
                    )
                })
                .map(|(path, pose, meshes)| Ok((path, pose, meshes?)))
                .collect::<Result<Vec<_>>>()?;
            if let Some(first) = &baseline {
                for (a, b) in state.iter().zip(first.iter()) {
                    assert_eq!(a.0, b.0);
                    assert!(a.2 == b.2, "geometry changed for {} at {time}", a.0);
                }
                if time == 0 {
                    assert!(state == *first, "reverse seek changed state");
                } else {
                    changed |= state != *first;
                }
            } else {
                baseline = Some(state);
            }
            eprintln!(
                "URDF cursor {time}: 13 drawable visual entities, original geometry retained"
            );
            let cache = &hub
                .recordings()
                .find(|(id, _)| id.is_recording())
                .unwrap()
                .1
                .asset_cache;
            eprintln!(
                "URDF CPU model cache: {} entries, {} bytes, {} total loads",
                cache.stats().entries,
                cache.stats().bytes,
                cache.stats().loads
            );
        }
        assert!(changed, "joint poses must animate");
        Ok(())
    }
    #[test]
    fn assets_follow_cursor_transforms_clears_reverse_and_visibility() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("asset_source_semantics").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("scene", &a::Transform3D::from_translation([0., 0., 0.]))?;
        rec.log(
            "scene/model",
            &a::Asset3D::from_file_contents(super::super::tests::glb(), Some("model/gltf-binary")),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("scene", &a::Transform3D::from_translation([5., 0., 0.]))?;
        rec.set_time_sequence("frame", 12);
        rec.log("scene/model", &a::Clear::flat())?;
        rec.set_time_sequence("frame", 20);
        rec.log(
            "scene/model",
            &a::Asset3D::from_file_contents(super::super::tests::glb(), Some("model/gltf-binary")),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .0
            .to_string();
        for (time, x) in [(0, 2.), (10, 7.), (20, 7.), (0, 2.)] {
            let output = hub.assets_at(&store, "frame", time, None, 2, 1)?;
            assert_eq!(output.len(), 1);
            assert_eq!(output[0].reason, None);
            assert_eq!(
                point(
                    &output[0].draws[0].root_from_mesh,
                    output[0].meshes[0].positions[0].map(f64::from)
                )[0],
                x
            );
            assert_eq!(output[0].meshes[0].positions[0], [0.; 3]);
        }
        let initial = hub.assets_at(&store, "frame", 0, None, 2, 1)?;
        let moved = hub.assets_at(&store, "frame", 10, None, 2, 1)?;
        assert_eq!(initial[0].meshes, moved[0].meshes);
        assert_eq!(
            initial[0].meshes[0].encode_minor1(0)?,
            moved[0].meshes[0].encode_minor1(0)?
        );
        assert_ne!(
            initial[0].draws[0].root_from_mesh,
            moved[0].draws[0].root_from_mesh
        );
        assert_eq!(initial[0].bounds_min, Some([0., 3., 4.]));
        assert_eq!(moved[0].bounds_min, Some([5., 3., 4.]));
        assert_eq!(moved[0].bounds_max, Some([7., 6., 4.]));
        let canonical = hub.assets_at_with_frame(&store, "frame", 10, None, 2, 1, true)?;
        assert_eq!(canonical[0].bounds_min, moved[0].bounds_min);
        assert_eq!(canonical[0].bounds_max, moved[0].bounds_max);
        let world = canonical[0].root_from_asset.unwrap();
        for (local, legacy) in canonical[0].draws.iter().zip(&moved[0].draws) {
            assert_eq!(local.root_from_mesh, local.asset_from_mesh);
            assert_eq!(
                compose(&world, &local.asset_from_mesh),
                legacy.root_from_mesh
            );
        }
        assert!(moved[0].root_from_asset.is_none());
        assert!(hub.assets_at(&store, "frame", 12, None, 2, 1)?.is_empty());
        assert!(
            hub.assets_at(&store, "frame", 10, Some(&BTreeSet::new()), 2, 1)?
                .is_empty()
        );
        assert_eq!(
            hub.recordings()
                .find(|(id, _)| id.is_recording())
                .unwrap()
                .1
                .asset_cache
                .stats()
                .entries,
            1
        );
        Ok(())
    }
    #[test]
    fn impossible_asset_topology_cap_is_a_transactional_query_error() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("asset_topology_admission").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "quad",
            &a::Asset3D::from_file_contents(
                b"v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nf 1 2 3\nf 2 4 3\n".to_vec(),
                Some("model/obj"),
            ),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .unwrap()
            .0
            .to_string();
        let before = hub.assets_at(&store, "frame", 0, None, 2, 2)?;
        let error = hub.assets_at(&store, "frame", 0, None, 2, 1).unwrap_err();
        assert!(error.is::<rerun_xr_scene::MeshBudgetError>());
        let after = hub.assets_at(&store, "frame", 0, None, 2, 2)?;
        assert_eq!(before[0].meshes, after[0].meshes);
        assert_eq!(after[0].meshes[0].indices.len(), 6);
        Ok(())
    }
    #[test]
    fn asset_cache_evicts_and_reloads_changed_local_material() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("paint.mtl");
        std::fs::write(&path, b"newmtl paint\nKd 1 0 0\n")?;
        let obj = b"mtllib paint.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl paint\nf 1 2 3\n";
        let mut cache = AssetCacheState::default();
        let first =
            cache.get_or_load("one".into(), obj, Some("model/obj"), Some(directory.path()))?;
        assert_eq!(first.meshes[0].albedo_factor, [255, 0, 0, 255]);
        std::fs::write(&path, b"newmtl paint\nKd 0.00 1 0\n")?;
        let next =
            cache.get_or_load("one".into(), obj, Some("model/obj"), Some(directory.path()))?;
        assert_eq!(next.meshes[0].albedo_factor, [0, 255, 0, 255]);
        assert!(!Arc::ptr_eq(&first, &next));
        for i in 0..MODEL_CACHE_ENTRIES + 2 {
            cache.get_or_load(
                i.to_string(),
                &super::super::tests::glb(),
                Some("model/gltf-binary"),
                None,
            )?;
        }
        assert_eq!(cache.entries.len(), MODEL_CACHE_ENTRIES);
        assert!(!cache.entries.contains_key("one"));
        assert!(cache.bytes <= MODEL_CACHE_BYTES);
        Ok(())
    }
}
