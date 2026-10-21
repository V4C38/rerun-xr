//! Uniform voxel Boxes3D keep the first recorded lattice anchor, including reverse seeks and clears.
use super::{GridCache, VoxelCells, Voxels, mesh_voxels};
use anyhow::{Context, Result, ensure};
use glam::{DAffine3, DQuat, DVec3};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes::Boxes3D as B, components as c};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub(crate) struct Lattice {
    pub(crate) size: DVec3,
    pub(crate) rotation: DQuat,
    pub(crate) anchor: DVec3,
}
#[derive(Default)]
pub(super) struct LatticeCache {
    entries: BTreeMap<String, Vec<Lattice>>,
    bytes: usize,
}
impl LatticeCache {
    pub(super) fn bytes(&self) -> usize {
        self.bytes
    }
    pub(super) fn clear(&mut self) {
        self.entries.clear();
        self.bytes = 0;
    }
}
fn rotation(quaternion: Option<[f32; 4]>, axis: Option<c::RotationAxisAngle>) -> Result<DQuat> {
    Ok(DQuat::from_mat3(
        &super::extract::pose(None, quaternion, axis)?.matrix3,
    ))
}
pub(crate) fn compatible(a: &Lattice, b: &Lattice) -> bool {
    a.size == b.size && a.rotation.dot(b.rotation).abs() > 1. - 1e-10
}
pub(crate) fn cell(lattice: &Lattice, center: [f32; 3]) -> Option<[i32; 3]> {
    let center = DVec3::from_array(center.map(f64::from));
    if !center.is_finite() {
        return None;
    }
    let coordinate =
        (lattice.rotation.conjugate() * center - lattice.anchor) / lattice.size - DVec3::splat(0.5);
    let rounded = coordinate.round();
    if (coordinate - rounded).abs().max_element() > 0.001
        || rounded.min_element() < f64::from(i32::MIN)
        || rounded.max_element() > f64::from(i32::MAX)
    {
        return None;
    }
    Some(rounded.to_array().map(|value| value as i32))
}
pub(crate) fn candidate(
    db: &re_entity_db::EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Result<Option<(Lattice, Vec<c::Position3D>)>> {
    let fill = B::descriptor_fill_mode().component;
    let styles = db.latest_at(query, path, [fill]);
    let fills = styles
        .component_batch::<c::FillMode>(fill)
        .unwrap_or_default();
    ensure!(fills.len() <= 1, "Boxes3D fill mode must be uniform");
    if fills.first().copied().unwrap_or_default() != c::FillMode::Solid {
        return Ok(None);
    }
    let size = B::descriptor_half_sizes().component;
    let center = B::descriptor_centers().component;
    let quat = B::descriptor_quaternions().component;
    let axis = B::descriptor_rotation_axis_angles().component;
    let result = db.latest_at(query, path, [size, center, quat, axis]);
    let sizes = result
        .component_batch::<c::HalfSize3D>(size)
        .unwrap_or_default();
    let centers = result
        .component_batch::<c::Position3D>(center)
        .unwrap_or_default();
    if sizes.is_empty() || centers.is_empty() {
        return Ok(None);
    }
    let first = sizes[0].0.0;
    if !first.iter().all(|value| value.is_finite() && *value > 0.)
        || sizes.iter().any(|size| size.0.0 != first)
    {
        return Ok(None);
    }
    let quats = result
        .component_batch::<c::RotationQuat>(quat)
        .unwrap_or_default();
    let axes = result
        .component_batch::<c::RotationAxisAngle>(axis)
        .unwrap_or_default();
    let initial = rotation(
        quats.first().map(|value| value.0.xyzw()),
        axes.first().copied(),
    )?;
    for index in 0..centers.len() {
        let q = rotation(
            quats
                .get(index.min(quats.len().saturating_sub(1)))
                .map(|value| value.0.xyzw()),
            axes.get(index.min(axes.len().saturating_sub(1))).copied(),
        )?;
        if q.dot(initial).abs() < 1. - 1e-10 {
            return Ok(None);
        }
    }
    let size = DVec3::from_array(first.map(|value| f64::from(value) * 2.));
    let anchor =
        initial.conjugate() * DVec3::from_array(centers[0].0.0.map(f64::from)) - size * 0.5;
    let lattice = Lattice {
        size,
        rotation: initial,
        anchor,
    };
    if centers
        .iter()
        .any(|center| cell(&lattice, center.0.0).is_none())
    {
        return Ok(None);
    }
    Ok(Some((lattice, centers)))
}
pub(super) type UniformData = (VoxelCells, Lattice, usize);
pub(super) fn read_cells(
    recording: &crate::Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
    store: &str,
    cache: &mut GridCache,
) -> Result<Option<UniformData>> {
    let timeline = query
        .timeline()
        .context("Uniform grid requires a timeline")?;
    let Some((current, centers)) = candidate(&recording.db, query, path)? else {
        return Ok(None);
    };
    let key = format!("{store}:{}", path);
    // A matching cached generation is immutable. On a miss, query the first recorded
    // multi-cell row in this exact size/rotation/phase, regardless of the seek cursor.
    let mut recorded = cache
        .uniform
        .entries
        .get(&key)
        .and_then(|seeds| {
            seeds.iter().find(|seed| {
                compatible(seed, &current)
                    && centers
                        .iter()
                        .all(|center| cell(seed, center.0.0).is_some())
            })
        })
        .cloned();
    #[cfg(feature = "paging")]
    if let Some(scope) = crate::paging::context::current(store) {
        recorded = scope.uniform.find(
            store,
            timeline.as_str(),
            &path.to_string(),
            &current,
            centers[0].0.0,
        )?;
        // A complete source-derived seed catalog is authoritative even on a
        // miss. Resident pages must never redefine the recorded lattice.
        return finish_cells(recording, query, path, recorded, centers);
    }
    if recorded.is_none() {
        let component = B::descriptor_centers().component;
        let times: BTreeSet<_> = recording
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.entity_path() == path)
            .flat_map(|chunk| {
                chunk
                    .iter_component_indices(timeline, component)
                    .map(|(time, _)| time.as_i64())
            })
            .collect();
        for time in times {
            if let Some((seed, rows)) =
                candidate(&recording.db, &LatestAtQuery::new(timeline, time), path)?
                && rows.len() > 1
                && compatible(&seed, &current)
                && centers
                    .iter()
                    .all(|center| cell(&seed, center.0.0).is_some())
            {
                recorded = Some(seed.clone());
                let fresh = !cache.uniform.entries.contains_key(&key);
                let bytes = std::mem::size_of::<Lattice>() * 2
                    + if fresh { key.capacity() + 128 } else { 0 };
                if cache.reserve_metadata(bytes) {
                    cache.uniform.bytes += bytes;
                    cache
                        .uniform
                        .entries
                        .entry(key.clone())
                        .or_default()
                        .push(seed);
                }
                break;
            }
        }
    }
    finish_cells(recording, query, path, recorded, centers)
}
fn finish_cells(
    recording: &crate::Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
    recorded: Option<Lattice>,
    centers: Vec<c::Position3D>,
) -> Result<Option<UniformData>> {
    let Some(lattice) = recorded else {
        return Ok(None);
    };
    let color = B::descriptor_colors().component;
    let classes = B::descriptor_class_ids().component;
    let result = recording.db.latest_at(query, path, [color, classes]);
    let colors = result
        .component_batch::<c::Color>(color)
        .unwrap_or_default();
    let classes = result
        .component_batch::<c::ClassId>(classes)
        .unwrap_or_default();
    let annotations = crate::annotations::inherited(&recording.db, query, path);
    let fallback = crate::annotations::entity_color(path);
    let mut cells = VoxelCells::new();
    for (index, center) in centers.iter().enumerate() {
        let color = colors
            .get(index.min(colors.len().saturating_sub(1)))
            .map(|value| value.0.0.to_be_bytes())
            .or_else(|| {
                classes
                    .get(index.min(classes.len().saturating_sub(1)))
                    .and_then(|class| {
                        crate::annotations::info(annotations.as_ref(), class.0.0, None)
                    })
                    .and_then(|info| info.color)
                    .map(|value| value.0.to_be_bytes())
            })
            .unwrap_or(fallback);
        cells.insert(cell(&lattice, center.0.0).unwrap(), color);
    }
    Ok(Some((cells, lattice, centers.len())))
}
pub(crate) fn extract_uniform(
    recording: &crate::Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
    store: &str,
    root_from_entity: [f64; 12],
    limit: usize,
    cache: &mut GridCache,
) -> Result<Option<Voxels>> {
    let Some((cells, lattice, source_count)) = read_cells(recording, query, path, store, cache)?
    else {
        return Ok(None);
    };
    let root_from_grid = DAffine3::from_cols_array(&root_from_entity)
        * DAffine3::from_rotation_translation(lattice.rotation, lattice.rotation * lattice.anchor);
    let mut min = DVec3::splat(f64::INFINITY);
    let mut max = DVec3::splat(f64::NEG_INFINITY);
    for coordinate in cells.keys() {
        let lo = DVec3::from_array(coordinate.map(f64::from)) * lattice.size;
        let hi = lo + lattice.size;
        for corner in 0..8 {
            let point = root_from_grid.transform_point3(DVec3::new(
                if corner & 1 == 0 { lo.x } else { hi.x },
                if corner & 2 == 0 { lo.y } else { hi.y },
                if corner & 4 == 0 { lo.z } else { hi.z },
            ));
            ensure!(
                point.is_finite() && point.abs().max_element() <= f64::from(f32::MAX),
                "Voxel boxes exceed renderer bounds"
            );
            min = min.min(point);
            max = max.max(point);
        }
    }
    let mut meshes = mesh_voxels(&cells, limit, cache)?;
    meshes.source_cells = source_count;
    let size = lattice.size * (1u64 << meshes.reduction_shift) as f64;
    if let Some((lo, hi)) =
        super::extract::rendered_bounds(&meshes, &root_from_grid, size.to_array())?
    {
        min = DVec3::from_array(lo);
        max = DVec3::from_array(hi);
    }
    Ok(Some(Voxels {
        meshes,
        root_from_grid: root_from_grid.to_cols_array(),
        voxel_size: size.to_array(),
        opacity: 1.,
        bounds_min: min.to_array(),
        bounds_max: max.to_array(),
    }))
}
