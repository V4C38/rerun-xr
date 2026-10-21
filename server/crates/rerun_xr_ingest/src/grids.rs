//! GridMap raster surfaces and sparse 32³ greedy-meshed voxel bricks.
//! Bricks contain local cell coordinates: immutable mesh bytes do not depend on entity/view/pose.
mod budgets;
mod extract;
mod greedy;
mod raster;
mod sampling;
pub(crate) mod uniform;
pub use crate::palettes;
pub use budgets::{
    GridGeometryKey, GridRasterCandidate, GridVoxelCandidate, allocate_raster_budget,
    allocate_voxel_triangle_budget,
};
pub use extract::Voxels;
pub use greedy::{BrickCoord, BrickDraw, GridCache, VoxelCells, VoxelMeshes, mesh_voxels};
pub use raster::{GridRaster, GridRasterTile, RgbaRaster, rgba_raster};

use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_tf::TransformFrameIdHash;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub enum GridPayload {
    Voxels(Voxels),
    Raster(GridRaster),
}
#[derive(Clone, Debug)]
pub struct GridEntity {
    pub path: String,
    pub root_from_geometry: Option<[f64; 12]>,
    pub source_kind: &'static str,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub payload: Option<GridPayload>,
    pub reason: Option<String>,
}
pub struct GridRequest<'a> {
    pub store: &'a str,
    pub timeline: &'a str,
    pub time: i64,
    pub mesh_hz: u32,
    /// Aggregate triangles remaining after ordinary Mesh3D/Asset3D allocations.
    pub max_triangles: usize,
    pub voxel_triangle_quotas: Option<&'a BTreeMap<GridGeometryKey, usize>>,
    /// Aggregate raster residency left after non-grid image/material/video reservations.
    pub max_texture_pixels: usize,
    /// Optional preallocated per-path epoch quotas. Temporal rasters charge twice.
    pub raster_quotas: Option<&'a BTreeMap<String, usize>>,
    /// Omitted paths are not queried, converted, or entered into the meshing cache.
    pub visible_paths: Option<&'a BTreeSet<String>>,
}
impl crate::StoreHub {
    pub fn grids_at(
        &mut self,
        request: &GridRequest<'_>,
        cache: &mut GridCache,
    ) -> Result<Vec<GridEntity>> {
        self.grids_at_with_options(
            request,
            cache,
            &crate::pose_options::GeometryOptions::default(),
        )
    }
    /// Pinned grid visualizers use the first entity-local instance pose only.
    /// Canonical mesh/point repetition does not apply to raster or voxel grids.
    pub fn grids_at_with_options(
        &mut self,
        request: &GridRequest<'_>,
        cache: &mut GridCache,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<GridEntity>> {
        options.validate()?;
        ensure!(
            (1..=2).contains(&request.mesh_hz),
            "Grid class rate must be 1..=2Hz"
        );
        ensure!(
            request.max_texture_pixels <= rerun_xr_protocol::images::MAX_TEXTURE_PIXELS,
            "Invalid aggregate grid density budgets"
        );
        let voxel_candidates =
            self.grid_voxel_candidates_at_with_options(request, cache, options)?;
        let triangle_quotas = match request.voxel_triangle_quotas {
            Some(quotas) => quotas.clone(),
            None => allocate_voxel_triangle_budget(&voxel_candidates, request.max_triangles)?,
        };
        budgets::validate_triangle_quotas(
            &voxel_candidates,
            &triangle_quotas,
            request.max_triangles,
        )?;
        let candidates = self.grid_raster_candidates_at(request)?;
        let raster_quotas = match request.raster_quotas {
            Some(quotas) => quotas.clone(),
            None => allocate_raster_budget(&candidates, request.max_texture_pixels)?,
        };
        budgets::validate_quotas(&candidates, &raster_quotas, request.max_texture_pixels)?;
        let temporal = self
            .timeline_info(request.store)?
            .into_iter()
            .find(|timeline| timeline.name == request.timeline)
            .context("Unknown grid timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.is_recording() && id.to_string() == request.store)
            .context("Unknown grid recording")?;
        let timeline = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == request.timeline)
            .context("Unknown grid timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), timeline);
        let current = LatestAtQuery::new(timeline, request.time);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &current);
        let mut entities = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if request
                .visible_paths
                .is_some_and(|visible| !visible.contains(&path.to_string()))
            {
                continue;
            }
            for kind in ["VoxelGridMap", "GridMap", "Boxes3D"] {
                if kind == "Boxes3D"
                    && options
                        .poses
                        .get(&path.to_string())
                        .is_some_and(|poses| !poses.is_empty())
                {
                    continue;
                }
                let Some(sample) = sampling::sample(
                    recording,
                    &crate::sampling::SamplingQuery {
                        rate_class: "meshes",
                        timeline,
                        cursor: request.time,
                        cap: request.mesh_hz,
                        temporal,
                    },
                    path,
                    kind,
                )?
                else {
                    continue;
                };
                let sampled = LatestAtQuery::new(timeline, sample.time);
                let mut root_from_geometry = None;
                let extracted: Result<Option<GridPayload>> = (|| {
                    let (_, transform) = forest
                        .transform_from_to(
                            TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                            std::iter::once(crate::robotics::source_frame(
                                &recording.db,
                                &current,
                                path,
                            )),
                            &|_| 1.,
                        )
                        .next()
                        .context("Missing grid transform")?;
                    let world = transform?.target_from_source.to_cols_array();
                    let matrix = if options.canonical_placements {
                        root_from_geometry = Some(world);
                        crate::pose_options::IDENTITY
                    } else {
                        crate::pose_options::compose(&world, options.first(&path.to_string()))
                    };
                    if kind == "VoxelGridMap" {
                        Ok(extract::extract_voxels(
                            &recording.db,
                            &sampled,
                            &current,
                            path,
                            matrix,
                            triangle_quotas
                                .get(&(path.to_string(), kind))
                                .copied()
                                .unwrap_or(0)
                                .max(12),
                            cache,
                        )?
                        .map(GridPayload::Voxels))
                    } else if kind == "Boxes3D" {
                        Ok(uniform::extract_uniform(
                            recording,
                            &sampled,
                            path,
                            request.store,
                            matrix,
                            triangle_quotas
                                .get(&(path.to_string(), kind))
                                .copied()
                                .unwrap_or(0)
                                .max(12),
                            cache,
                        )?
                        .map(GridPayload::Voxels))
                    } else {
                        let raster = raster::extract_raster(
                            &recording.db,
                            &sampled,
                            &current,
                            path,
                            matrix,
                            *raster_quotas
                                .get(&path.to_string())
                                .context("Missing raster quota")?,
                        )?;
                        Ok(raster.map(|mut raster| {
                            raster.temporal_overlap = candidates
                                .iter()
                                .find(|candidate| candidate.path == path.to_string())
                                .is_some_and(|candidate| !candidate.static_data);
                            raster.reserved_pixels = raster.allocated_pixels
                                * if raster.temporal_overlap { 2 } else { 1 };
                            GridPayload::Raster(raster)
                        }))
                    }
                })();
                let (payload, reason) = match extracted {
                    Ok(Some(payload)) => (Some(payload), None),
                    Ok(None) => continue,
                    Err(error) => (None, Some(error.to_string())),
                };
                entities.push(GridEntity {
                    root_from_geometry,
                    path: path.to_string(),
                    source_kind: kind,
                    sample_time: sample.time,
                    source_hz: sample.source_hz,
                    delivered_hz: sample.delivered_hz,
                    payload,
                    reason,
                });
            }
        }
        Ok(entities)
    }
}
#[cfg(test)]
mod tests;
