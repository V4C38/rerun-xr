//! Complete Volume3D source family. Values retain raw f16 bits for negotiated
//! minor1; legacy normalizedR16 is an explicitly lossy compatibility path.
pub mod budget;
pub mod cache;
pub mod data;
pub mod export;
use crate::scheduled_forest::TransformForest;
use crate::{
    Recording, StoreHub,
    sampling::{Sample, SamplingQuery},
};
use anyhow::{Context, Result, ensure};
use glam::{DAffine3, DQuat, DVec3};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::{Archetype as _, archetypes as a, components as c, encodings::TensorBuffer};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::volumes::{FORMAT_F16, FORMAT_R16, VolumeTile, maximum_voxels};
use std::{
    collections::{BTreeMap, BTreeSet},
    hash::{Hash, Hasher},
    sync::Arc,
};
pub struct VolumeEntity {
    pub path: String,
    pub tile: Option<Arc<VolumeTile>>,
    pub cache_key: u64,
    pub source_dimensions: [usize; 3],
    pub world_from_volume: [f32; 16],
    /// Archetype local calibration and original physical extent, excluding W and instance poses.
    pub entity_from_volume: [f64; 12],
    pub bounds_min: [f32; 3],
    pub bounds_max: [f32; 3],
    pub sample_time: i64,
    pub source_sample_time: Option<i64>,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub static_data: bool,
    pub density_method: String,
    pub reason: Option<String>,
}
pub struct VolumeCandidate {
    pub path: String,
    pub candidate: Option<budget::Candidate>,
    pub reason: Option<String>,
}
fn sample(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
) -> Result<Option<Sample>> {
    let fields = a::Volume3D::all_components();
    let drivers = fields
        .iter()
        .map(|field| (path.clone(), field.component))
        .collect::<Vec<_>>();
    crate::image_sampling::sample_driven(
        recording,
        request,
        path,
        a::Volume3D::descriptor_values().component,
        &drivers,
    )
}
fn shape(values: &c::TensorData) -> Result<[usize; 3]> {
    let dims = values.0.shape();
    ensure!(
        dims.len() == 3,
        "Volume3D values require exactly [z,y,x] dimensions"
    );
    let dims = [
        usize::try_from(dims[2])?,
        usize::try_from(dims[1])?,
        usize::try_from(dims[0])?,
    ];
    ensure!(
        !dims.contains(&0) && dims.iter().all(|n| *n <= u32::MAX as usize),
        "Invalid Volume3D source dimensions"
    );
    let count = dims
        .into_iter()
        .try_fold(1usize, |n, v| n.checked_mul(v))
        .context("Volume3D source dimensions overflow")?;
    let TensorBuffer::F16(bits) = &values.0.buffer else {
        anyhow::bail!("Volume3D only supports original f16 tensor data")
    };
    ensure!(bits.len() == count, "Volume3D tensor length mismatch");
    Ok(dims)
}
/// Pinned TensorStats finite-range plus gpu_bridge::data_range_heuristic for f16.
fn range(values: &[half::f16]) -> [f32; 2] {
    let mut min = f32::INFINITY;
    let mut max = f32::NEG_INFINITY;
    for v in values.iter().map(|v| v.to_f32()).filter(|v| v.is_finite()) {
        min = min.min(v);
        max = max.max(v);
    }
    if !min.is_finite() || !max.is_finite() {
        [-65504., 65504.]
    } else if min >= 0. && max <= 1. {
        [0., 1.]
    } else if min >= 0. && max <= 255. {
        [0., 255.]
    } else if min == max {
        [min - 1., max + 1.]
    } else {
        [min, max]
    }
}
fn identity(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: &Sample,
    size: [f32; 3],
) -> Result<(u64, bool)> {
    let fields = a::Volume3D::all_components();
    let latest = recording.db.latest_at(
        &LatestAtQuery::new(name, sampled.time),
        path,
        fields.iter().map(|f| f.component),
    );
    let mut h = std::collections::hash_map::DefaultHasher::new();
    Hash::hash(path, &mut h);
    size.map(f32::to_bits).hash(&mut h);
    let mut static_data = true;
    for field in fields.iter() {
        if let Some(index) = latest
            .get(field.component)
            .and_then(|chunk| chunk.index(Some(&name)))
        {
            if index.0 != TimeInt::STATIC {
                static_data = false;
            }
            // Local pose changes affect presentation but not texture identity.
            if field.component != a::Volume3D::descriptor_translation().component
                && field.component != a::Volume3D::descriptor_quaternion().component
            {
                Hash::hash(&field.component, &mut h);
                index.hash(&mut h);
            }
        }
    }
    Ok((h.finish(), static_data))
}
impl StoreHub {
    pub fn volume_candidates_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        visible: &BTreeSet<String>,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<VolumeCandidate>> {
        options.validate()?;
        ensure!((1..=2).contains(&cap), "Volume rate cap must be 1..2Hz");
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            rate_class: "volumes",
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let mut candidates = Vec::new();
        let components = a::Volume3D::all_components();
        let field = a::Volume3D::descriptor_values().component;
        let size = a::Volume3D::descriptor_voxel_size().component;
        for path in recording.db.sorted_entity_paths().filter(|p| {
            visible.contains(&p.to_string())
                && options
                    .visible_paths
                    .as_ref()
                    .is_none_or(|paths| paths.contains(&p.to_string()))
        }) {
            let Some(sampled) = sample(recording, &request, path)? else {
                continue;
            };
            let result = (|| -> Result<_> {
                let latest = recording.db.latest_at(
                    &LatestAtQuery::new(name, sampled.time),
                    path,
                    components.iter().map(|field| field.component),
                );
                let values = latest
                    .component_batch::<c::TensorData>(field)
                    .context("Missing volume tensor")?;
                let values = values.first().context("Empty volume tensor")?;
                let source_dimensions = shape(values)?;
                let size = latest
                    .component_batch::<c::VoxelSize>(size)
                    .and_then(|v| v.first().copied())
                    .map_or([1.; 3], |v| v.0.0);
                ensure!(
                    size.iter().all(|v| v.is_finite() && *v > 0.),
                    "Invalid Volume3D voxel size"
                );
                let gamma = latest
                    .component_batch::<c::GammaCorrection>(
                        a::Volume3D::descriptor_gamma().component,
                    )
                    .and_then(|v| v.first().copied())
                    .unwrap_or_default()
                    .0
                    .0;
                let density = latest
                    .component_batch::<c::OpticalDensity>(
                        a::Volume3D::descriptor_optical_density().component,
                    )
                    .and_then(|v| v.first().copied())
                    .unwrap_or_default()
                    .0
                    .0;
                ensure!(
                    gamma.is_finite() && gamma > 0. && density.is_finite() && density >= 0.,
                    "Invalid Volume3D gamma or optical density"
                );
                if let Some(value_range) = latest
                    .component_batch::<c::ValueRange>(
                        a::Volume3D::descriptor_value_range().component,
                    )
                    .and_then(|v| v.first().copied())
                {
                    let r = value_range.0.0.map(|v| v as f32);
                    ensure!(
                        r.iter().all(|v| v.is_finite()),
                        "Volume3D value range must remain finite after GPU f32 conversion"
                    );
                }
                let translation = latest
                    .component_batch::<c::Translation3D>(
                        a::Volume3D::descriptor_translation().component,
                    )
                    .and_then(|v| v.first().copied())
                    .map_or([0.; 3], |v| v.0.0);
                let quaternion = latest
                    .component_batch::<c::RotationQuat>(
                        a::Volume3D::descriptor_quaternion().component,
                    )
                    .and_then(|v| v.first().copied())
                    .map_or([0., 0., 0., 1.], |v| v.0.0);
                calibration(
                    recording,
                    name,
                    time,
                    path,
                    source_dimensions,
                    size,
                    options,
                    translation,
                    quaternion,
                )?;
                let (source_identity, static_data) =
                    identity(recording, name, path, &sampled, size)?;
                Ok(budget::Candidate {
                    source_identity,
                    source_dimensions,
                    voxel_size: size,
                    static_data,
                })
            })();
            candidates.push(match result {
                Ok(candidate) => VolumeCandidate {
                    path: path.to_string(),
                    candidate: Some(candidate),
                    reason: None,
                },
                Err(error) => VolumeCandidate {
                    path: path.to_string(),
                    candidate: None,
                    reason: Some(error.to_string()),
                },
            });
        }
        Ok(candidates)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn volumes_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_voxels: usize,
        max_edge: usize,
        format: u8,
        options: &crate::pose_options::GeometryOptions,
        quotas: &BTreeMap<String, [usize; 3]>,
    ) -> Result<Vec<VolumeEntity>> {
        options.validate()?;
        ensure!(
            (1..=2).contains(&cap)
                && (1..=maximum_voxels(format, 1)).contains(&max_voxels)
                && (1..=65535).contains(&max_edge),
            "Invalid volume rate/density budget"
        );
        ensure!(
            format == FORMAT_F16 || format == FORMAT_R16,
            "Invalid volume representation"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            rate_class: "volumes",
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let paths = recording
            .db
            .sorted_entity_paths()
            .cloned()
            .collect::<Vec<_>>();
        let mut entities = Vec::new();
        for path in paths {
            if options
                .visible_paths
                .as_ref()
                .is_some_and(|v| !v.contains(&path.to_string()))
            {
                continue;
            }
            let Some(sampled) = sample(recording, &request, &path)? else {
                continue;
            };
            let mut entity = VolumeEntity {
                path: path.to_string(),
                tile: None,
                cache_key: 0,
                source_dimensions: [0; 3],
                world_from_volume: [0.; 16],
                entity_from_volume: [0.; 12],
                bounds_min: [0.; 3],
                bounds_max: [0.; 3],
                sample_time: sampled.time,
                source_sample_time: None,
                source_hz: sampled.source_hz,
                delivered_hz: sampled.delivered_hz,
                static_data: sampled.source_hz == 0.,
                density_method: "fractional 3D box average preserving physical extent".into(),
                reason: None,
            };
            if let Err(error) = extract(
                recording,
                name,
                time,
                &path,
                &sampled,
                max_voxels,
                max_edge,
                format,
                options,
                quotas.get(&path.to_string()).copied(),
                &mut entity,
            ) {
                entity.reason = Some(error.to_string());
            }
            entities.push(entity);
        }
        Ok(entities)
    }
}
#[allow(clippy::too_many_arguments)]
fn extract(
    recording: &mut Recording,
    name: TimelineName,
    cursor: i64,
    path: &EntityPath,
    sampled: &Sample,
    max_voxels: usize,
    max_edge: usize,
    format: u8,
    options: &crate::pose_options::GeometryOptions,
    quota: Option<[usize; 3]>,
    entity: &mut VolumeEntity,
) -> Result<()> {
    let fields = a::Volume3D::all_components();
    let latest = recording.db.latest_at(
        &LatestAtQuery::new(name, sampled.time),
        path,
        fields.iter().map(|f| f.component),
    );
    let values = latest
        .component_batch::<c::TensorData>(a::Volume3D::descriptor_values().component)
        .context("Missing volume tensor")?;
    entity.source_sample_time = latest
        .get(a::Volume3D::descriptor_values().component)
        .and_then(|chunk| chunk.index(Some(&name)))
        .and_then(|(time, _)| (time != TimeInt::STATIC).then_some(time.as_i64()));
    let tensor = values.first().context("Empty volume tensor")?;
    let source = shape(tensor)?;
    let TensorBuffer::F16(values) = &tensor.0.buffer else {
        unreachable!("shape already validates datatype")
    };
    let voxel_size = latest
        .component_batch::<c::VoxelSize>(a::Volume3D::descriptor_voxel_size().component)
        .and_then(|v| v.first().copied())
        .map_or([1.; 3], |v| v.0.0);
    let value_range = latest
        .component_batch::<c::ValueRange>(a::Volume3D::descriptor_value_range().component)
        .and_then(|v| v.first().copied())
        .map_or_else(|| range(values.as_ref()), |v| v.0.0.map(|v| v as f32));
    let gamma = latest
        .component_batch::<c::GammaCorrection>(a::Volume3D::descriptor_gamma().component)
        .and_then(|v| v.first().copied())
        .unwrap_or_default()
        .0
        .0;
    let optical_density = latest
        .component_batch::<c::OpticalDensity>(a::Volume3D::descriptor_optical_density().component)
        .and_then(|v| v.first().copied())
        .unwrap_or_default()
        .0
        .0;
    let colormap = latest
        .component_batch::<c::Colormap>(a::Volume3D::descriptor_colormap().component)
        .and_then(|v| v.first().copied())
        .unwrap_or(c::Colormap::Turbo) as u8;
    let translation = latest
        .component_batch::<c::Translation3D>(a::Volume3D::descriptor_translation().component)
        .and_then(|v| v.first().copied())
        .map_or([0.; 3], |v| v.0.0);
    let quaternion = latest
        .component_batch::<c::RotationQuat>(a::Volume3D::descriptor_quaternion().component)
        .and_then(|v| v.first().copied())
        .map_or([0., 0., 0., 1.], |v| v.0.0);
    ensure!(
        voxel_size.iter().all(|v| v.is_finite() && *v > 0.),
        "Volume3D voxel size must be positive and finite"
    );
    let target = quota.context("Volume source has no aggregate texture admission")?;
    ensure!(
        target.iter().all(|v| *v <= max_edge)
            && target
                .into_iter()
                .try_fold(1usize, |n, v| n.checked_mul(v))
                .is_some_and(|n| n <= max_voxels),
        "Volume quota exceeds negotiated limits"
    );
    let (source_identity, static_data) = identity(recording, name, path, sampled, voxel_size)?;
    entity.static_data = static_data;
    entity.source_dimensions = source;
    let poses = options.instances(&path.to_string()).len();
    if poses > 1 {
        note(
            entity,
            format!(
                "Volume3D uses the first of {poses} InstancePoses3D poses, matching the pinned viewer"
            ),
        );
    }
    entity.entity_from_volume =
        local_volume(source, voxel_size, translation, quaternion)?.to_cols_array();
    let (matrix, bounds_min, bounds_max) = calibration(
        recording,
        name,
        cursor,
        path,
        source,
        voxel_size,
        options,
        translation,
        quaternion,
    )?;
    entity.world_from_volume = matrix;
    entity.bounds_min = bounds_min;
    entity.bounds_max = bounds_max;
    let mut hash = std::collections::hash_map::DefaultHasher::new();
    source_identity.hash(&mut hash);
    target.hash(&mut hash);
    format.hash(&mut hash);
    let key = hash.finish();
    entity.cache_key = key;
    let tile = if let Some(cached) = recording.volume_cache.get(key) {
        cached
    } else {
        let tile = Arc::new(data::convert(
            data::Input {
                dimensions: source,
                voxel_size,
                values: data::Samples::Half(values.as_ref()),
                value_range,
            },
            target,
            format,
            colormap,
            gamma,
            optical_density,
        )?);
        recording.volume_cache.insert(key, Arc::clone(&tile));
        tile
    };
    if target == source {
        entity.density_method = "original f16 texels".into();
    } else {
        note(
            entity,
            format!(
                "Volume density reduced {:?} to {:?} to satisfy texture admission",
                source, target
            ),
        );
    }
    if format == FORMAT_R16 {
        note(entity,"Legacy normalizedR16 quantization; out-of-range and nonfinite samples map to transparent density".into());
    }
    entity.tile = Some(tile);
    Ok(())
}
#[allow(clippy::too_many_arguments, clippy::type_complexity)]
fn calibration(
    recording: &Recording,
    name: TimelineName,
    cursor: i64,
    path: &EntityPath,
    source: [usize; 3],
    voxel_size: [f32; 3],
    options: &crate::pose_options::GeometryOptions,
    translation: [f32; 3],
    quaternion: [f32; 4],
) -> Result<([f32; 16], [f32; 3], [f32; 3])> {
    let query = LatestAtQuery::new(name, cursor);
    let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
    let frame = crate::robotics::source_frame(&recording.db, &query, path);
    let (_, world) = forest
        .transform_from_to(
            TransformFrameIdHash::from_entity_path(&EntityPath::root()),
            std::iter::once(frame),
            &|_| 1.,
        )
        .next()
        .context("Missing volume transform result")?;
    let world = world
        .with_context(|| format!("Cannot resolve volume {path} into root frame"))?
        .target_from_source;
    let world = DAffine3::from_cols_array(&world.to_cols_array());
    let matrix = world
        * DAffine3::from_cols_array(options.first(&path.to_string()))
        * local_volume(source, voxel_size, translation, quaternion)?;
    ensure!(
        matrix.is_finite() && matrix.matrix3.determinant() != 0.,
        "Volume transform is singular or nonfinite"
    );
    let matrix4 = glam::DMat4::from(matrix).to_cols_array().map(|v| v as f32);
    ensure!(
        matrix4.iter().all(|v| v.is_finite())
            && glam::Mat4::from_cols_array(&matrix4).inverse().is_finite(),
        "Volume transform exceeds renderer precision/range"
    );
    let mut minimum = DVec3::splat(f64::INFINITY);
    let mut maximum = DVec3::splat(f64::NEG_INFINITY);
    for corner in 0..8 {
        let p = matrix.transform_point3(DVec3::new(
            (corner & 1) as f64,
            ((corner >> 1) & 1) as f64,
            ((corner >> 2) & 1) as f64,
        ));
        minimum = minimum.min(p);
        maximum = maximum.max(p);
    }
    Ok((
        matrix4,
        minimum.to_array().map(|v| v as f32),
        maximum.to_array().map(|v| v as f32),
    ))
}
#[cfg(test)]
mod tests;

fn note(entity: &mut VolumeEntity, message: String) {
    if let Some(reason) = &mut entity.reason {
        reason.push_str("; ");
        reason.push_str(&message);
    } else {
        entity.reason = Some(message);
    }
}

fn local_volume(
    source: [usize; 3],
    voxel_size: [f32; 3],
    translation: [f32; 3],
    quaternion: [f32; 4],
) -> Result<DAffine3> {
    let rotation = DQuat::from_array(quaternion.map(f64::from));
    ensure!(
        translation.iter().all(|v| v.is_finite())
            && rotation.is_finite()
            && rotation.length_squared() > 0.,
        "Invalid Volume3D local pose"
    );
    let local = DAffine3::from_rotation_translation(
        rotation.normalize(),
        DVec3::from_array(translation.map(f64::from)),
    );
    let extent = DVec3::from_array(std::array::from_fn(|axis| {
        source[axis] as f64 * f64::from(voxel_size[axis])
    }));
    Ok(local * DAffine3::from_scale(extent))
}

impl StoreHub {
    /// Transform-only refresh of an already presented immutable volume epoch. No scalar query,
    /// resampling, serialization or inverse-world reconstruction occurs on this path.
    pub fn volume_transform_at(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        local: &[f64; 12],
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<([f32; 16], [f32; 3], [f32; 3])> {
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown volume recording")?;
        let name = recording
            .query_timelines()
            .keys()
            .find(|n| n.as_str() == timeline)
            .copied()
            .context("Unknown volume timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, cursor);
        let path: EntityPath = path.into();
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        let frame = crate::robotics::source_frame(&recording.db, &query, &path);
        let (_, world) = forest
            .transform_from_to(
                TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                std::iter::once(frame),
                &|_| 1.,
            )
            .next()
            .context("Missing volume transform")?;
        let world = world
            .context("Cannot resolve volume into root frame")?
            .target_from_source;
        let matrix = DAffine3::from_cols_array(&world.to_cols_array())
            * DAffine3::from_cols_array(options.first(&path.to_string()))
            * DAffine3::from_cols_array(local);
        ensure!(
            matrix.is_finite() && matrix.matrix3.determinant() != 0.,
            "Volume transform is nonfinite or singular"
        );
        let raw = glam::DMat4::from(matrix).to_cols_array().map(|v| v as f32);
        ensure!(
            glam::Mat4::from_cols_array(&raw).inverse().is_finite(),
            "Volume transform exceeds display precision"
        );
        let mut lo = DVec3::splat(f64::INFINITY);
        let mut hi = DVec3::splat(f64::NEG_INFINITY);
        for i in 0..8 {
            let p = matrix.transform_point3(DVec3::new(
                (i & 1) as f64,
                ((i >> 1) & 1) as f64,
                ((i >> 2) & 1) as f64,
            ));
            lo = lo.min(p);
            hi = hi.max(p);
        }
        Ok((
            raw,
            lo.to_array().map(|v| v as f32),
            hi.to_array().map(|v| v as f32),
        ))
    }
}
