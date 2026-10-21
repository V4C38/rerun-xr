//! Grid geometry-driving components share one deterministic rate grid. Poses
//! and opacity are presentation metadata and intentionally remain current.
use crate::{Recording, sampling::SamplingQuery};
use anyhow::Result;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::archetypes as a;
use re_sdk_types::archetypes;
use std::collections::BTreeSet;
pub(super) struct Sample {
    pub time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub static_data: bool,
}
pub(super) fn sample(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
    kind: &str,
) -> Result<Option<Sample>> {
    let SamplingQuery {
        rate_class: class,
        timeline: name,
        cursor: time,
        cap,
        temporal,
    } = *request;
    let cap = crate::sampling::entity_cap(path, cap, class);
    let query = LatestAtQuery::new(name, time);
    let components = match kind {
        "VoxelGridMap" => vec![
            a::VoxelGridMap::descriptor_voxel_indices().component,
            a::VoxelGridMap::descriptor_voxel_size().component,
            a::VoxelGridMap::descriptor_colors().component,
            a::VoxelGridMap::descriptor_values().component,
            a::VoxelGridMap::descriptor_value_range().component,
            a::VoxelGridMap::descriptor_colormap().component,
        ],
        "GridMap" => vec![
            a::GridMap::descriptor_data().component,
            a::GridMap::descriptor_format().component,
            a::GridMap::descriptor_colormap().component,
        ],
        _ => vec![
            a::Boxes3D::descriptor_centers().component,
            a::Boxes3D::descriptor_half_sizes().component,
            a::Boxes3D::descriptor_quaternions().component,
            a::Boxes3D::descriptor_rotation_axis_angles().component,
            a::Boxes3D::descriptor_colors().component,
            a::Boxes3D::descriptor_class_ids().component,
            a::Boxes3D::descriptor_fill_mode().component,
        ],
    };
    let component = components[0];
    let at_cursor = recording
        .db
        .latest_at(&query, path, components.iter().copied());
    if at_cursor
        .component_batch_raw(component)
        .is_none_or(|array| array.is_empty())
    {
        return Ok(None);
    }
    let present = |component| {
        at_cursor
            .component_batch_raw(component)
            .is_some_and(|array| !array.is_empty())
    };
    let voxel_colors =
        kind == "VoxelGridMap" && present(a::VoxelGridMap::descriptor_colors().component);
    let voxel_values =
        kind == "VoxelGridMap" && present(a::VoxelGridMap::descriptor_values().component);
    let grid_palette = kind == "GridMap"
        && at_cursor
            .component_batch::<re_sdk_types::components::ImageFormat>(
                a::GridMap::descriptor_format().component,
            )
            .and_then(|formats| formats.first().copied())
            .is_some_and(|format| {
                format.0.pixel_format.is_none()
                    && format.color_model() == re_sdk_types::encodings::ColorModel::L
            });
    let box_colors = kind == "Boxes3D" && present(a::Boxes3D::descriptor_colors().component);
    let box_classes = kind == "Boxes3D" && present(a::Boxes3D::descriptor_class_ids().component);
    let box_quat = kind == "Boxes3D" && present(a::Boxes3D::descriptor_quaternions().component);
    let mut drivers = Vec::new();
    for component in components {
        if kind == "GridMap"
            && !grid_palette
            && component == a::GridMap::descriptor_colormap().component
        {
            continue;
        }
        if kind == "VoxelGridMap"
            && !voxel_values
            && [
                a::VoxelGridMap::descriptor_value_range().component,
                a::VoxelGridMap::descriptor_colormap().component,
            ]
            .contains(&component)
        {
            continue;
        }
        if voxel_colors
            && [
                a::VoxelGridMap::descriptor_values().component,
                a::VoxelGridMap::descriptor_value_range().component,
                a::VoxelGridMap::descriptor_colormap().component,
            ]
            .contains(&component)
        {
            continue;
        }
        if box_colors && component == a::Boxes3D::descriptor_class_ids().component {
            continue;
        }
        if box_quat && component == a::Boxes3D::descriptor_rotation_axis_angles().component {
            continue;
        }
        if at_cursor
            .get(component)
            .and_then(|chunk| chunk.index(Some(&name)))
            .is_none_or(|(t, _)| t != TimeInt::STATIC)
        {
            drivers.push((path.clone(), component));
        }
    }
    if kind == "Boxes3D" && !box_colors && box_classes {
        let context = a::AnnotationContext::descriptor_context().component;
        let mut ancestor = Some(path.clone());
        while let Some(current) = ancestor {
            let value = recording.db.latest_at(&query, &current, [context]);
            if value
                .component_batch_raw(context)
                .is_some_and(|array| !array.is_empty())
            {
                if value
                    .get(context)
                    .and_then(|chunk| chunk.index(Some(&name)))
                    .is_none_or(|(t, _)| t != TimeInt::STATIC)
                {
                    drivers.push((current, context));
                }
                break;
            }
            ancestor = current.parent();
        }
    }
    let mut times = BTreeSet::new();
    for (driver_path, driver_component) in drivers {
        for chunk in recording
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.entity_path() == &driver_path)
        {
            times.extend(
                chunk
                    .iter_component_indices(name, driver_component)
                    .map(|(t, _)| t)
                    .filter(|t| *t != TimeInt::STATIC)
                    .map(|t| t.as_i64()),
            );
        }
    }
    let static_data = times.is_empty();
    let source_hz = if static_data || times.len() < 2 {
        0.0
    } else {
        let duration = (*times.last().unwrap() as i128 - *times.first().unwrap() as i128) as f64;
        (times.len() - 1) as f64 / duration * if temporal { 1e9 } else { 30.0 }
    };
    let mut sample_time = if temporal {
        rerun_xr_scene::temporal_sample(time, cap, source_hz)?
    } else if source_hz > cap as f64 {
        rerun_xr_scene::sequence_sample(time, cap, 30)?
    } else {
        time
    };
    if let Some(&first) = times
        .first()
        .filter(|&&first| first > sample_time && first <= time)
    {
        // Presence starts at the first row, even before the first complete rate-grid cell.
        sample_time = first;
    }
    if sample_time < time {
        let cursor_query = LatestAtQuery::new(name, time);
        // Rerun applies clears in its query cache. Sampling an older time must not bypass
        // a clear at the real cursor or reuse a sample from the previous entity lifetime.
        let clear_component = archetypes::Clear::descriptor_is_recursive().component;
        let mut ancestor = Some(path.clone());
        let mut clear_time = None::<i64>;
        while let Some(current) = ancestor {
            let clear = recording
                .db
                .latest_at(&cursor_query, &current, [clear_component]);
            let recursive = clear
                .component_batch::<re_types_core::components::ClearIsRecursive>(clear_component)
                .is_some_and(|values| {
                    values.first().is_some_and(|v| {
                        *v == re_types_core::components::ClearIsRecursive(true.into())
                    })
                });
            if (current == *path || recursive)
                && let Some((t, _)) = clear
                    .get(clear_component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                && t != TimeInt::STATIC
                && t.as_i64() > sample_time
            {
                clear_time = Some(clear_time.map_or(t.as_i64(), |old| old.max(t.as_i64())));
            }
            ancestor = current.parent();
        }
        if let Some(cleared_at) = clear_time {
            let first_after_clear = times.range(cleared_at..=time).find(|&&candidate| {
                recording
                    .db
                    .latest_at(&LatestAtQuery::new(name, candidate), path, [component])
                    .component_batch_raw(component)
                    .is_some_and(|array| !array.is_empty())
            });
            let Some(&first_after_clear) = first_after_clear else {
                return Ok(None);
            };
            sample_time = first_after_clear;
        }
    }
    if sample_time < time
        && recording
            .db
            .latest_at(&LatestAtQuery::new(name, sample_time), path, [component])
            .component_batch_raw(component)
            .is_none_or(|values| values.is_empty())
    {
        // A clear can precede the grid boundary while its restart follows it.
        // Actual-cursor presence is already known; start this lifetime at its first
        // available component row instead of querying an empty grid cell.
        let Some(&first_visible) = times.range(sample_time..=time).find(|&&candidate| {
            recording
                .db
                .latest_at(&LatestAtQuery::new(name, candidate), path, [component])
                .component_batch_raw(component)
                .is_some_and(|values| !values.is_empty())
        }) else {
            return Ok(None);
        };
        sample_time = first_visible;
    }
    Ok(Some(Sample {
        time: sample_time,
        source_hz,
        delivered_hz: source_hz.min(cap as f64),
        static_data,
    }))
}
