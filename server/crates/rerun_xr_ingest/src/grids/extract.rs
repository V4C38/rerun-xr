use super::{GridCache, VoxelCells, VoxelMeshes, mesh_voxels, palettes};
use anyhow::{Result, ensure};
use glam::{DAffine3, DQuat, DVec3};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
#[derive(Clone, Debug)]
pub struct Voxels {
    pub meshes: VoxelMeshes,
    pub root_from_grid: [f64; 12],
    pub voxel_size: [f64; 3],
    pub opacity: f32,
    pub bounds_min: [f64; 3],
    pub bounds_max: [f64; 3],
}
/// Archetype-local pose is distinct from the entity's current transform. Quaternion wins over axis-angle.
pub(crate) fn pose(
    translation: Option<[f32; 3]>,
    quaternion: Option<[f32; 4]>,
    axis: Option<c::RotationAxisAngle>,
) -> Result<DAffine3> {
    let translation = DVec3::from_array(translation.unwrap_or([0.; 3]).map(f64::from));
    ensure!(translation.is_finite(), "Nonfinite grid translation");
    let rotation = if let Some(q) = quaternion {
        let q = DQuat::from_xyzw(
            f64::from(q[0]),
            f64::from(q[1]),
            f64::from(q[2]),
            f64::from(q[3]),
        );
        ensure!(
            q.is_finite() && q.length_squared() > 1e-12,
            "Invalid grid quaternion"
        );
        q.normalize()
    } else if let Some(axis) = axis {
        let angle = f64::from(axis.0.angle.radians);
        let direction = DVec3::from_array(axis.0.axis.0.map(f64::from));
        ensure!(
            angle.is_finite()
                && direction.is_finite()
                && (angle == 0. || direction.length_squared() > 1e-12),
            "Invalid grid axis-angle"
        );
        if angle == 0. {
            DQuat::IDENTITY
        } else {
            DQuat::from_axis_angle(direction.normalize(), angle)
        }
    } else {
        DQuat::IDENTITY
    };
    Ok(DAffine3::from_rotation_translation(rotation, translation))
}
pub(crate) fn palette(id: u8) -> Result<palettes::Colormap> {
    use palettes::Colormap::*;
    Ok(match id {
        1 => Grayscale,
        2 => Inferno,
        3 => Magma,
        4 => Plasma,
        5 => Turbo,
        6 => Viridis,
        7 => CyanToYellow,
        8 => Spectral,
        9 => Twilight,
        10 => RvizMap,
        11 => RvizCostmap,
        12 => Costmap,
        _ => anyhow::bail!("Unsupported grid colormap"),
    })
}
pub(crate) fn rendered_bounds(
    meshes: &VoxelMeshes,
    root: &DAffine3,
    size: [f64; 3],
) -> Result<Option<([f64; 3], [f64; 3])>> {
    let mut min = DVec3::splat(f64::INFINITY);
    let mut max = DVec3::splat(f64::NEG_INFINITY);
    let mut any = false;
    for draw in &meshes.draws {
        let origin = DVec3::from_array(draw.coordinate.map(|value| f64::from(value) * 32.));
        for position in &draw.mesh.positions {
            let local =
                (origin + DVec3::from_array(position.map(f64::from))) * DVec3::from_array(size);
            let point = root.transform_point3(local);
            ensure!(
                point.is_finite() && point.abs().max_element() <= f64::from(f32::MAX),
                "Reduced voxel bounds exceed renderer coordinate range"
            );
            min = min.min(point);
            max = max.max(point);
            any = true;
        }
    }
    Ok(any.then_some((min.to_array(), max.to_array())))
}
pub(super) type VoxelData = (VoxelCells, [f64; 3], usize);
pub(super) fn read_cells(
    db: &EntityDb,
    data: &LatestAtQuery,
    path: &EntityPath,
) -> Result<Option<VoxelData>> {
    let indices = a::VoxelGridMap::descriptor_voxel_indices().component;
    let size = a::VoxelGridMap::descriptor_voxel_size().component;
    let values = a::VoxelGridMap::descriptor_values().component;
    let colors = a::VoxelGridMap::descriptor_colors().component;
    let range = a::VoxelGridMap::descriptor_value_range().component;
    let map = a::VoxelGridMap::descriptor_colormap().component;
    let components = db.latest_at(data, path, [indices, size, values, colors, range, map]);
    let Some(indices) = components
        .component_batch::<c::VoxelIndex>(indices)
        .filter(|values| !values.is_empty())
    else {
        return Ok(None);
    };
    let sizes = components
        .component_batch::<c::VoxelSize>(size)
        .unwrap_or_default();
    ensure!(sizes.len() <= 1, "Voxel size must be uniform");
    let voxel_size = sizes
        .first()
        .map(|value| value.0.0.map(f64::from))
        .unwrap_or([0.01; 3]);
    ensure!(
        voxel_size
            .iter()
            .all(|value| value.is_finite() && *value > 0.),
        "Voxel size must be finite and positive"
    );
    let colors = components
        .component_batch::<c::Color>(colors)
        .unwrap_or_default();
    let values = components
        .component_batch::<c::VoxelValue>(values)
        .unwrap_or_default();
    let ranges = components
        .component_batch::<c::ValueRange>(range)
        .unwrap_or_default();
    let maps = components
        .component_batch::<c::Colormap>(map)
        .unwrap_or_default();
    ensure!(
        ranges.len() <= 1 && maps.len() <= 1,
        "Voxel palette and value range must be uniform"
    );
    let palette = palette(maps.first().copied().unwrap_or(c::Colormap::Turbo) as u8)?;
    let range = ranges
        .first()
        .map(|value| value.0.0.map(|value| value as f32))
        .unwrap_or([0., 1.]);
    let span = range[1] - range[0];
    let fallback = crate::annotations::entity_color(path);
    let mut cells = VoxelCells::new();
    for (index, position) in indices.iter().enumerate() {
        let color = if !colors.is_empty() {
            colors[index.min(colors.len() - 1)].0.0.to_be_bytes()
        } else if !values.is_empty() {
            let value = values[index.min(values.len() - 1)].0.0;
            let t = if span.is_finite() && span > 0. {
                (value - range[0]) / span
            } else {
                0.5
            };
            palettes::colormap_srgba(palette, t)
        } else {
            fallback
        };
        cells.insert(position.0.0, color);
    }
    Ok(Some((cells, voxel_size, indices.len())))
}
pub(crate) fn extract_voxels(
    db: &EntityDb,
    data: &LatestAtQuery,
    current: &LatestAtQuery,
    path: &EntityPath,
    root_from_entity: [f64; 12],
    limit: usize,
    cache: &mut GridCache,
) -> Result<Option<Voxels>> {
    let Some((cells, voxel_size, source_count)) = read_cells(db, data, path)? else {
        return Ok(None);
    };
    let translation = a::VoxelGridMap::descriptor_translation().component;
    let quaternion = a::VoxelGridMap::descriptor_quaternion().component;
    let axis = a::VoxelGridMap::descriptor_rotation_axis_angle().component;
    let opacity = a::VoxelGridMap::descriptor_opacity().component;
    let components = db.latest_at(current, path, [translation, quaternion, axis, opacity]);
    let translation = components
        .component_batch::<c::Translation3D>(translation)
        .unwrap_or_default();
    let quaternion = components
        .component_batch::<c::RotationQuat>(quaternion)
        .unwrap_or_default();
    let axis = components
        .component_batch::<c::RotationAxisAngle>(axis)
        .unwrap_or_default();
    let opacity = components
        .component_batch::<c::Opacity>(opacity)
        .unwrap_or_default();
    ensure!(
        translation.len() <= 1 && quaternion.len() <= 1 && axis.len() <= 1 && opacity.len() <= 1,
        "Grid pose and opacity must be uniform"
    );
    let opacity = opacity.first().map(|value| value.0.0).unwrap_or(1.);
    ensure!(opacity.is_finite(), "Nonfinite voxel opacity");
    let root_from_grid = DAffine3::from_cols_array(&root_from_entity)
        * pose(
            translation.first().map(|value| value.0.0),
            quaternion.first().map(|value| value.0.xyzw()),
            axis.first().copied(),
        )?;
    ensure!(root_from_grid.is_finite(), "Nonfinite voxel transform");
    let (mut min, mut max) = (DVec3::splat(f64::INFINITY), DVec3::splat(f64::NEG_INFINITY));
    for index in cells.keys() {
        let lo = DVec3::from_array(index.map(f64::from)) * DVec3::from_array(voxel_size);
        let hi = lo + DVec3::from_array(voxel_size);
        for corner in 0..8 {
            let p = root_from_grid.transform_point3(DVec3::new(
                if corner & 1 == 0 { lo.x } else { hi.x },
                if corner & 2 == 0 { lo.y } else { hi.y },
                if corner & 4 == 0 { lo.z } else { hi.z },
            ));
            ensure!(
                p.is_finite() && p.abs().max_element() <= f64::from(f32::MAX),
                "Voxel bounds exceed renderer coordinate range"
            );
            min = min.min(p);
            max = max.max(p);
        }
    }
    let mut meshes = mesh_voxels(&cells, limit, cache)?;
    meshes.source_cells = source_count;
    let voxel_size = voxel_size.map(|size| size * (1u64 << meshes.reduction_shift) as f64);
    if let Some((lo, hi)) = rendered_bounds(&meshes, &root_from_grid, voxel_size)? {
        min = DVec3::from_array(lo);
        max = DVec3::from_array(hi);
    }
    Ok(Some(Voxels {
        meshes,
        root_from_grid: root_from_grid.to_cols_array(),
        voxel_size,
        opacity: opacity.clamp(0., 1.),
        bounds_min: min.to_array(),
        bounds_max: max.to_array(),
    }))
}
