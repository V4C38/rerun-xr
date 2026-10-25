//! Source grid admission, shared immutable resources and view-independent draw metadata.
use super::*;
use rerun_xr_ingest::grids::{
    GridEntity, GridGeometryKey, GridPayload, GridRequest, GridVoxelCandidate,
    allocate_voxel_triangle_budget,
};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Default)]
pub struct Plan {
    pub voxels: Vec<GridVoxelCandidate>,
    pub rasters: Vec<GridEntity>,
    pub texture_budget: usize,
    pub raster_triangles: usize,
}

impl Plan {
    pub fn replaces(&self, entity: &rerun_xr_ingest::robotics::AuxiliaryEntity) -> bool {
        !entity.archetypes.is_empty()
            && entity.archetypes.iter().all(|kind| {
                kind == "rerun.archetypes.GridMap"
                    || kind == "rerun.archetypes.VoxelGridMap"
                    || kind == "rerun.archetypes.Boxes3D"
                        && self.voxels.iter().any(|candidate| {
                            candidate.path == entity.path && candidate.source_kind == "Boxes3D"
                        })
            })
    }
}

/// Rasters have a fixed two-triangle cost per bounded texture tile. Voxel
/// candidates are inspected without generating full meshes before admission.
pub fn raster_candidates(
    client: &ClientSession,
    hub: &StoreHub,
    visible: bool,
    options: &rerun_xr_ingest::pose_options::GeometryOptions,
) -> Result<Vec<rerun_xr_ingest::grids::GridRasterCandidate>> {
    if !visible {
        return Ok(Vec::new());
    }
    hub.grid_raster_candidates_at(&GridRequest {
        store: client.store.as_deref().context("No recording")?,
        timeline: &client.timeline,
        time: client.time,
        mesh_hz: client.mesh_cap,
        max_triangles: client.triangle_budget,
        voxel_triangle_quotas: None,
        max_texture_pixels: client.texture_pixels,
        raster_quotas: None,
        visible_paths: options.visible_paths.as_ref(),
    })
}
pub fn prepare(
    client: &ClientSession,
    hub: &mut StoreHub,
    visible: bool,
    texture_budget: usize,
    options: &rerun_xr_ingest::pose_options::GeometryOptions,
    raster_quotas: Option<&BTreeMap<String, usize>>,
) -> Result<Plan> {
    if !visible {
        return Ok(Plan::default());
    }
    let store = client.store.as_deref().context("No active recording")?;
    let request = GridRequest {
        store,
        timeline: &client.timeline,
        time: client.time,
        mesh_hz: client.mesh_cap,
        max_triangles: client.triangle_budget,
        voxel_triangle_quotas: None,
        max_texture_pixels: texture_budget,
        raster_quotas,
        visible_paths: options.visible_paths.as_ref(),
    };
    let cache = Arc::clone(&client.grid_cache);
    let mut cache = cache
        .lock()
        .map_err(|_| anyhow::anyhow!("Grid cache poisoned"))?;
    let voxels = hub.grid_voxel_candidates_at_with_options(&request, &mut cache, options)?;
    let raster_candidates = hub.grid_raster_candidates_at(&request)?;
    let raster_paths = raster_candidates
        .iter()
        .map(|candidate| candidate.path.clone())
        .collect::<BTreeSet<_>>();
    let mixed_minimum = voxels
        .iter()
        .filter(|candidate| raster_paths.contains(&candidate.path))
        .map(|candidate| (candidate.key(), candidate.minimum_triangles))
        .collect::<BTreeMap<_, _>>();
    let raster_request = GridRequest {
        visible_paths: Some(&raster_paths),
        max_triangles: mixed_minimum.values().sum(),
        voxel_triangle_quotas: Some(&mixed_minimum),
        ..request
    };
    let rasters = if raster_paths.is_empty() {
        Vec::new()
    } else {
        hub.grids_at_with_options(&raster_request, &mut cache, options)?
            .into_iter()
            .filter(|entity| entity.source_kind == "GridMap")
            .collect::<Vec<_>>()
    };
    let raster_triangles = rasters
        .iter()
        .filter_map(|entity| match &entity.payload {
            Some(GridPayload::Raster(raster)) => Some(raster.tiles.len() * 2),
            _ => None,
        })
        .sum();
    Ok(Plan {
        voxels,
        rasters,
        texture_budget,
        raster_triangles,
    })
}

/// Joint admission uses each class's complete-presence floor and gives static
/// geometry precedence. Mesh and voxel allocations share one triangle ceiling.
pub fn allocate_with_poses(
    plan: &Plan,
    auxiliary: &[rerun_xr_ingest::robotics::AuxiliaryEntity],
    assets: &[rerun_xr_ingest::assets::AssetEntity],
    budget: usize,
    poses: &pose_session::Plan,
) -> Result<(Vec<usize>, BTreeMap<GridGeometryKey, usize>)> {
    allocate_impl(plan, auxiliary, assets, budget, Some(poses))
}
fn allocate_impl(
    plan: &Plan,
    auxiliary: &[rerun_xr_ingest::robotics::AuxiliaryEntity],
    assets: &[rerun_xr_ingest::assets::AssetEntity],
    budget: usize,
    poses: Option<&pose_session::Plan>,
) -> Result<(Vec<usize>, BTreeMap<GridGeometryKey, usize>)> {
    let mut multipliers = Vec::new();
    let remaining = budget
        .checked_sub(plan.raster_triangles)
        .context("Triangle budget cannot retain GridMap surfaces")?;
    let mut candidates = plan.voxels.clone();
    for (index, entity) in auxiliary
        .iter()
        .filter(|entity| entity.mesh.is_some())
        .enumerate()
    {
        let copies = if entity.root_from_geometry.is_some() {
            poses.map_or(1, |p| p.copies(&entity.path))
        } else {
            1
        };
        multipliers.push(copies);
        let triangles = entity.mesh.as_ref().unwrap().indices.len() / 3 * copies;
        candidates.push(GridVoxelCandidate {
            path: format!("/@mesh/{index}"),
            source_kind: "Mesh3D",
            source_cells: 0,
            static_data: entity.source_hz == 0.,
            minimum_triangles: usize::from(triangles > 0) * copies,
            requested_triangles: triangles,
            reason: None,
        });
    }
    let offset = candidates.len() - plan.voxels.len();
    for (index, (mesh, hz, copies)) in assets
        .iter()
        .flat_map(|asset| {
            asset.meshes.iter().enumerate().map(move |(i, mesh)| {
                let nodes = asset
                    .draws
                    .iter()
                    .filter(|d| d.mesh_index == i)
                    .count()
                    .max(1);
                (
                    mesh,
                    asset.source_hz,
                    nodes * poses.map_or(1, |p| p.copies(&asset.path)),
                )
            })
        })
        .enumerate()
    {
        multipliers.push(copies);
        let triangles = mesh.indices.len() / 3 * copies;
        candidates.push(GridVoxelCandidate {
            path: format!("/@mesh/{}", offset + index),
            source_kind: "Mesh3D",
            source_cells: 0,
            static_data: hz == 0.,
            minimum_triangles: usize::from(triangles > 0) * copies,
            requested_triangles: triangles,
            reason: None,
        });
    }
    let allocations = allocate_voxel_triangle_budget(&candidates, remaining)?;
    let meshes = (0..candidates.len() - plan.voxels.len())
        .map(|index| allocations[&(format!("/@mesh/{index}"), "Mesh3D")] / multipliers[index])
        .collect();
    let voxels = plan
        .voxels
        .iter()
        .map(|candidate| (candidate.key(), allocations[&candidate.key()]))
        .collect();
    Ok((meshes, voxels))
}

pub fn finish(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    plan: Plan,
    options: &rerun_xr_ingest::pose_options::GeometryOptions,
    quotas: &BTreeMap<GridGeometryKey, usize>,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
) -> Result<Vec<Value>> {
    let store = client.store.as_deref().context("No active recording")?;
    let paths = plan
        .voxels
        .iter()
        .map(|candidate| candidate.path.clone())
        .collect::<BTreeSet<_>>();
    let mut entities = plan.rasters;
    if !paths.is_empty() {
        let request = GridRequest {
            store,
            timeline: &client.timeline,
            time: client.time,
            mesh_hz: client.mesh_cap,
            max_triangles: quotas.values().sum(),
            voxel_triangle_quotas: Some(quotas),
            max_texture_pixels: plan.texture_budget,
            raster_quotas: None,
            visible_paths: Some(&paths),
        };
        let cache = Arc::clone(&client.grid_cache);
        let mut cache = cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Grid cache poisoned"))?;
        entities.extend(
            hub.grids_at_with_options(&request, &mut cache, options)?
                .into_iter()
                .filter(|entity| entity.source_kind != "GridMap"),
        );
    }
    let mut output = Vec::new();
    for mut entity in entities {
        if client.wire_minor == 0 {
            entity.payload = None;
            entity.reason = Some("GridMap and voxel presentation require protocol minor 1".into());
        }
        let entity_idx = client.entities[&entity.path];
        let mut ids = Vec::new();
        let mut count = 0;
        let mut source = 0;
        let mut parameters = json!({"entity_path":entity.path,"source_kind":entity.source_kind,
            "sample_time":entity.sample_time,"reason":entity.reason});
        let placement = entity.root_from_geometry;
        let kind = match entity.payload {
            Some(GridPayload::Voxels(voxel)) => {
                let mut bricks = Vec::new();
                for draw in voxel.meshes.draws {
                    let payload = if client.wire_minor >= 1 {
                        draw.mesh.encode_minor1(0)?
                    } else {
                        draw.mesh.encode()?
                    };
                    let id = insert(blobs, *b"MESH", client.wire_minor, entity_idx, payload)?;
                    ids.push(id);
                    bricks.push(json!({"blob_id":id,"coordinate":draw.coordinate}));
                }
                count = voxel.meshes.delivered_cells;
                source = voxel.meshes.source_cells;
                parameters["root_from_grid"] = json!(voxel.root_from_grid);
                parameters["voxel_size"] = json!(voxel.voxel_size);
                parameters["opacity"] = json!(voxel.opacity);
                parameters["bounds_min"] = json!(voxel.bounds_min);
                parameters["bounds_max"] = json!(voxel.bounds_max);
                parameters["bricks"] = json!(bricks);
                parameters["triangles"] = json!(voxel.meshes.triangles);
                parameters["reduction_shift"] = json!(voxel.meshes.reduction_shift);
                parameters["density_method"] =
                    json!("global power-of-two cells; complete 32-cubed greedy bricks");
                "voxel_grid"
            }
            Some(GridPayload::Raster(raster)) => {
                let mut tiles = Vec::new();
                for tile in raster.tiles {
                    let id = insert(
                        blobs,
                        *b"IMG ",
                        1,
                        entity_idx,
                        tile.texture.encode_texture()?,
                    )?;
                    ids.push(id);
                    tiles.push(json!({"blob_id":id,"quad":tile.quad,"uv_rect":tile.uv_rect}));
                }
                count = raster.delivered_pixels;
                source = raster.source_pixels;
                client.grid_texture_overlap += raster
                    .reserved_pixels
                    .saturating_sub(raster.allocated_pixels);
                parameters["quad"] = json!(raster.quad);
                parameters["tiles"] = json!(tiles);
                parameters["opacity"] = json!(raster.opacity);
                parameters["draw_order"] = json!(raster.draw_order);
                parameters["filter_min"] = json!(raster.filter_min);
                parameters["filter_mag"] = json!(raster.filter_mag);
                parameters["source_resolution"] = json!(raster.source_resolution);
                parameters["resolution"] = json!(raster.delivered_resolution);
                parameters["allocated_pixels"] = json!(raster.allocated_pixels);
                parameters["reserved_pixels"] = json!(raster.reserved_pixels);
                parameters["density_method"] = json!(raster.density_method);
                parameters["warning"] = json!(raster.warning);
                "grid_map"
            }
            None => "unsupported",
        };
        if let Some(world) = placement {
            super::placement_session::grid(&mut parameters, &world, options.first(&entity.path))?;
        }
        if count < source || entity.delivered_hz < entity.source_hz {
            decimated.push(entity_idx);
        }
        ids.sort_unstable();
        ids.dedup();
        output.push(json!({"entity_idx":entity_idx,"view_id":0,"kind":kind,"blob_ids":ids,
            "pos":[0,0,0],"quat":[0,0,0,1],"scale":[1,1,1],"params":parameters,
            "rate":{"delivered_hz":entity.delivered_hz,"source_hz":entity.source_hz},
            "density":{"source":source,"delivered":count,"unit":if kind=="voxel_grid" {"voxels"} else {"pixels"}}}));
    }
    Ok(output)
}

fn insert(
    blobs: &mut crate::shared_blob::BlobMap,
    fourcc: [u8; 4],
    minor: u16,
    entity_idx: u32,
    payload: Vec<u8>,
) -> Result<u64> {
    let id = blob_id(fourcc, &payload);
    blobs.entry(id).or_insert(
        Header {
            fourcc,
            minor,
            flags: 0,
            blob_id: id,
            entity_idx,
            payload_len: payload.len().try_into()?,
        }
        .encode(&payload)?
        .into(),
    );
    Ok(id)
}
