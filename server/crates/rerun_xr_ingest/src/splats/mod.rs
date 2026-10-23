//! GaussianSplats3D extraction. Immutable source geometry is shared across all
//! affine instance copies; rendered copies consume aggregate density admission.
pub mod bounds;
pub mod budget;
pub mod cache;
pub mod data;
pub mod export;
use crate::scheduled_forest::TransformForest;
use crate::{
    Recording, StoreHub,
    pose_options::GeometryOptions,
    sampling::{Sample, SamplingQuery},
};
use anyhow::{Context, Result, ensure};
use glam::DAffine3;
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::{Archetype as _, archetypes as a, components as c};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::splats::Splat;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub struct SplatCandidate {
    pub path: String,
    pub source_count: usize,
    pub copies: usize,
    pub source_degree: u8,
    pub static_data: bool,
    pub source_identity: u64,
    pub transform_identity: u64,
    pub reason: Option<String>,
}
#[derive(Clone)]
pub struct SplatEntity {
    pub path: String,
    pub source_indices: std::sync::Arc<Vec<usize>>,
    pub tiles: Vec<std::sync::Arc<Vec<u8>>>,
    pub source_count: usize,
    pub delivered_count: usize,
    pub rendered_count: usize,
    pub source_degree: u8,
    pub delivered_degree: u8,
    pub world_from_splats: Vec<[f32; 16]>,
    pub local_interest_min: [f32; 3],
    pub local_interest_max: [f32; 3],
    pub fit_bounds_min: [f32; 3],
    pub fit_bounds_max: [f32; 3],
    pub local_bounds_min: [f32; 3],
    pub local_bounds_max: [f32; 3],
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
fn sampled(
    recording: &Recording,
    request: &SamplingQuery,
    path: &EntityPath,
) -> Result<Option<Sample>> {
    let fields = a::GaussianSplats3D::all_components();
    let drivers = fields
        .iter()
        .map(|f| (path.clone(), f.component))
        .collect::<Vec<_>>();
    crate::image_sampling::sample_driven(
        recording,
        request,
        path,
        a::GaussianSplats3D::descriptor_centers().component,
        &drivers,
    )
}
fn frame(
    recording: &Recording,
    name: TimelineName,
    cursor: i64,
    path: &EntityPath,
    options: &GeometryOptions,
    degree: u8,
) -> Result<Vec<[f32; 16]>> {
    let query = LatestAtQuery::new(name, cursor);
    let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
    let source = crate::robotics::source_frame(&recording.db, &query, path);
    let (_, world) = forest
        .transform_from_to(
            TransformFrameIdHash::from_entity_path(&EntityPath::root()),
            std::iter::once(source),
            &|_| 1.,
        )
        .next()
        .context("Missing splat transform")?;
    let world = world
        .context("Cannot resolve splat frame into root")?
        .target_from_source;
    let world = DAffine3::from_cols_array(&world.to_cols_array());
    let mut matrices = Vec::new();
    for pose in options.instances(&path.to_string()) {
        let m = world * DAffine3::from_cols_array(pose);
        ensure!(m.is_finite(), "Nonfinite splat affine");
        let m = glam::DMat4::from(m).to_cols_array().map(|v| v as f32);
        ensure!(
            m.iter().all(|v| v.is_finite()),
            "Splat affine exceeds renderer precision"
        );
        // A rank-deficient affine still has a well-defined covariance and AA
        // floor at degree0. SH requires an inverse object-space camera ray.
        let matrix = glam::Mat4::from_cols_array(&m);
        if degree > 0 && (matrix.determinant() == 0. || !matrix.inverse().is_finite()) {
            continue;
        }
        matrices.push(m);
    }
    ensure!(
        !matrices.is_empty(),
        "No invertible source pose remains for object-space spherical harmonics"
    );
    Ok(matrices)
}
impl StoreHub {
    #[allow(clippy::too_many_arguments)]
    pub fn splat_candidates_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_degree: u8,
        visible: &BTreeSet<String>,
        options: &GeometryOptions,
    ) -> Result<Vec<SplatCandidate>> {
        use std::hash::{Hash, Hasher};
        options.validate()?;
        ensure!((1..=5).contains(&cap), "Splat rate must be1..5Hz");
        ensure!(max_degree <= 3, "Spherical harmonics degree must be0..3");
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = r.query_timelines();
        let (&name, def) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            rate_class: "splats",
            timeline: name,
            cursor: time,
            cap,
            temporal: def.typ().is_temporal(),
        };
        r.transforms
            .ensure_timeline_is_initialized(r.db.storage_engine().store(), name);
        let fields = a::GaussianSplats3D::all_components();
        let mut result = Vec::new();
        for p in r.db.sorted_entity_paths().filter(|p| {
            visible.contains(&p.to_string())
                && options
                    .visible_paths
                    .as_ref()
                    .is_none_or(|v| v.contains(&p.to_string()))
        }) {
            let Some(s) = sampled(r, &request, p)? else {
                continue;
            };
            let latest = r.db.latest_at(
                &LatestAtQuery::new(name, s.time),
                p,
                fields.iter().map(|f| f.component),
            );
            let field = a::GaussianSplats3D::descriptor_centers().component;
            let source_count = usize::try_from(
                latest
                    .get(field)
                    .context("Missing splat centers")?
                    .num_instances(field),
            )?;
            let degree = latest
                .component_batch::<c::SphericalHarmonicsDegree>(
                    a::GaussianSplats3D::descriptor_spherical_harmonics_degree().component,
                )
                .and_then(|v| v.first().copied())
                .map_or(3, |v| v.0.0.min(3) as u8);
            let sh_field = a::GaussianSplats3D::descriptor_sh_coefficients().component;
            let degree = if latest
                .get(sh_field)
                .map_or(0, |c| c.num_instances(sh_field))
                == 0
            {
                0
            } else {
                degree
            };
            let mut hash = std::collections::hash_map::DefaultHasher::new();
            Hash::hash(p, &mut hash);
            let mut static_data = true;
            for f in fields.iter() {
                if let Some(index) = latest
                    .get(f.component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                {
                    index.hash(&mut hash);
                    if index.0 != TimeInt::STATIC {
                        static_data = false;
                    }
                }
            }
            let transformed = frame(r, name, time, p, options, degree.min(max_degree));
            let mut transform_hash = std::collections::hash_map::DefaultHasher::new();
            if let Ok(matrices) = &transformed {
                for m in matrices {
                    m.map(f32::to_bits).hash(&mut transform_hash);
                }
            }
            result.push(SplatCandidate {
                path: p.to_string(),
                source_count,
                copies: transformed.as_ref().map_or(1, Vec::len),
                source_degree: degree,
                static_data,
                source_identity: hash.finish(),
                transform_identity: transform_hash.finish(),
                reason: transformed.err().map(|e| e.to_string()),
            });
        }
        Ok(result)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn splats_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_degree: u8,
        options: &GeometryOptions,
        quotas: &BTreeMap<String, usize>,
        view: Option<data::ImportanceView>,
    ) -> Result<Vec<SplatEntity>> {
        options.validate()?;
        ensure!(
            (1..=5).contains(&cap) && max_degree <= 3,
            "Invalid splat rate/SH degree"
        );
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = r.query_timelines();
        let (&name, def) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            rate_class: "splats",
            timeline: name,
            cursor: time,
            cap,
            temporal: def.typ().is_temporal(),
        };
        r.transforms
            .ensure_timeline_is_initialized(r.db.storage_engine().store(), name);
        let fields = a::GaussianSplats3D::all_components();
        let paths: Vec<_> =
            r.db.sorted_entity_paths()
                .filter(|p| {
                    quotas.contains_key(&p.to_string())
                        && options
                            .visible_paths
                            .as_ref()
                            .is_none_or(|v| v.contains(&p.to_string()))
                })
                .cloned()
                .collect();
        let mut entities = Vec::new();
        for path in paths {
            if quotas.get(&path.to_string()) == Some(&0) {
                continue;
            }
            let Some(s) = sampled(r, &request, &path)? else {
                continue;
            };
            let mut e = SplatEntity {
                path: path.to_string(),
                source_indices: Default::default(),
                tiles: vec![],
                source_count: 0,
                delivered_count: 0,
                rendered_count: 0,
                source_degree: 0,
                delivered_degree: 0,
                world_from_splats: vec![],
                local_interest_min: [0.; 3],
                local_interest_max: [0.; 3],
                fit_bounds_min: [0.; 3],
                fit_bounds_max: [0.; 3],
                local_bounds_min: [0.; 3],
                local_bounds_max: [0.; 3],
                bounds_min: [0.; 3],
                bounds_max: [0.; 3],
                sample_time: s.time,
                source_sample_time: None,
                source_hz: s.source_hz,
                delivered_hz: s.delivered_hz,
                static_data: s.source_hz == 0.,
                density_method: if view.is_some() {
                    "opacity times projected ellipse area"
                } else {
                    "opacity times 3D standard-deviation volume (camera unavailable)"
                }
                .into(),
                reason: None,
            };
            let result = (|| -> Result<()> {
                let latest = r.db.latest_at(
                    &LatestAtQuery::new(name, s.time),
                    &path,
                    fields.iter().map(|f| f.component),
                );
                e.source_sample_time = latest
                    .get(a::GaussianSplats3D::descriptor_centers().component)
                    .and_then(|chunk| chunk.index(Some(&name)))
                    .and_then(|(t, _)| (t != TimeInt::STATIC).then_some(t.as_i64()));
                e.source_degree = latest
                    .component_batch::<c::SphericalHarmonicsDegree>(
                        a::GaussianSplats3D::descriptor_spherical_harmonics_degree().component,
                    )
                    .and_then(|v| v.first().copied())
                    .map_or(3, |v| v.0.0.min(3) as u8);
                let sh_field = a::GaussianSplats3D::descriptor_sh_coefficients().component;
                if latest
                    .get(sh_field)
                    .map_or(0, |c| c.num_instances(sh_field))
                    == 0
                {
                    e.source_degree = 0;
                }
                e.delivered_degree = e.source_degree.min(max_degree);
                let n = rerun_xr_protocol::splats::coefficients(e.delivered_degree);
                e.world_from_splats = frame(r, name, time, &path, options, e.delivered_degree)?;
                if e.world_from_splats.len() < options.instances(&path.to_string()).len() {
                    e.reason=Some("Singular source poses omitted because nonzero SH requires an object-space inverse; valid peers are preserved".into());
                }
                let keep = *quotas
                    .get(&path.to_string())
                    .context("Missing aggregate splat admission")?;
                use std::hash::{Hash, Hasher};
                let mut h = std::collections::hash_map::DefaultHasher::new();
                Hash::hash(&path, &mut h);
                keep.hash(&mut h);
                e.delivered_degree.hash(&mut h);
                for field in fields.iter() {
                    if let Some(index) = latest
                        .get(field.component)
                        .and_then(|c| c.index(Some(&name)))
                    {
                        index.hash(&mut h);
                        if index.0 != TimeInt::STATIC {
                            e.static_data = false;
                        }
                    }
                }
                if view.is_some() {
                    for m in &e.world_from_splats {
                        m.map(f32::to_bits).hash(&mut h);
                    }
                }
                if let Some(v) = view {
                    v.view_from_object.map(f64::to_bits).hash(&mut h);
                    v.focal.map(f64::to_bits).hash(&mut h);
                    v.tan_half_fov.map(f64::to_bits).hash(&mut h);
                }
                let key = h.finish();
                if let Some(mut cached) = r.splat_cache.get(key) {
                    cached.sample_time = e.sample_time;
                    cached.source_hz = e.source_hz;
                    cached.delivered_hz = e.delivered_hz;
                    cached.world_from_splats = std::mem::take(&mut e.world_from_splats);
                    (cached.bounds_min, cached.bounds_max) = transformed_bounds(
                        cached.local_bounds_min,
                        cached.local_bounds_max,
                        &cached.world_from_splats,
                    );
                    (cached.fit_bounds_min, cached.fit_bounds_max) = transformed_bounds(
                        cached.local_interest_min,
                        cached.local_interest_max,
                        &cached.world_from_splats,
                    );
                    e = cached;
                    return Ok(());
                }
                let centers = latest
                    .component_batch::<c::Position3D>(
                        a::GaussianSplats3D::descriptor_centers().component,
                    )
                    .context("Missing splat centers")?;
                e.source_count = centers.len();
                let scales = latest
                    .component_batch::<c::Scale3D>(
                        a::GaussianSplats3D::descriptor_scales().component,
                    )
                    .unwrap_or_default();
                let quaternions = latest
                    .component_batch::<c::RotationQuat>(
                        a::GaussianSplats3D::descriptor_quaternions().component,
                    )
                    .unwrap_or_default();
                let colors = latest
                    .component_batch::<c::Color>(a::GaussianSplats3D::descriptor_colors().component)
                    .unwrap_or_default();
                let sh = if max_degree > 0 {
                    latest
                        .component_batch::<c::SphericalHarmonics3Rgb>(
                            a::GaussianSplats3D::descriptor_sh_coefficients().component,
                        )
                        .unwrap_or_default()
                } else {
                    vec![]
                };
                let fallback = crate::annotations::entity_color(&path);
                let mut source = Vec::with_capacity(centers.len());
                for (i, p) in centers.iter().enumerate() {
                    let scale = scales
                        .get(i)
                        .or_else(|| scales.last())
                        .map_or([0.01; 3], |v| v.0.0.map(f32::abs));
                    let mut q = quaternions
                        .get(i)
                        .or_else(|| quaternions.last())
                        .map_or([0., 0., 0., 1.], |v| v.0.0);
                    let len = q.iter().map(|x| x * x).sum::<f32>();
                    if !len.is_finite() || len <= 0. {
                        q = [0., 0., 0., 1.];
                    }
                    let rgba = colors
                        .get(i)
                        .or_else(|| colors.last())
                        .map_or(fallback, |v| v.to_array());
                    let coeff = sh.get(i).or_else(|| sh.last()).map_or_else(
                        || vec![[0.; 3]; n],
                        |v| {
                            v.0.0[..n]
                                .iter()
                                .map(|rgb| rgb.map(|v| v.to_f32()))
                                .collect()
                        },
                    );
                    source.push(Splat {
                        center: p.0.0,
                        scale,
                        quaternion: q,
                        rgba,
                        sh: coeff,
                    });
                }
                ensure!(
                    keep > 0 && keep <= data::MAX_SPLATS,
                    "Invalid admitted source splat count"
                );
                let views: Vec<_> = view
                    .map(|v| {
                        let view = glam::DMat4::from_cols_array(&v.view_from_object);
                        e.world_from_splats
                            .iter()
                            .map(|m| data::ImportanceView {
                                view_from_object: (view
                                    * glam::DMat4::from_cols_array(&m.map(f64::from)))
                                .to_cols_array(),
                                focal: v.focal,
                                tan_half_fov: v.tan_half_fov,
                            })
                            .collect()
                    })
                    .unwrap_or_default();
                let reduced = data::reduce_for_views(&source, keep, e.delivered_degree, &views)?;
                e.delivered_count = reduced.delivered_count;
                if e.delivered_count < keep.min(source.len()) {
                    e.reason = Some(format!(
                        "{} splats omitted because their center, scale or selected SH coefficients cannot be represented finitely",
                        keep.min(source.len()) - e.delivered_count
                    ));
                }
                e.rendered_count = e
                    .delivered_count
                    .checked_mul(e.world_from_splats.len())
                    .context("Splat rendered count overflow")?;
                ensure!(
                    e.rendered_count <= data::MAX_SPLATS,
                    "Splat pose copies exceed aggregate rendered cap"
                );
                let mut min = glam::Vec3::splat(f32::INFINITY);
                let mut max = glam::Vec3::splat(f32::NEG_INFINITY);
                let has_opaque = reduced
                    .source_indices
                    .iter()
                    .any(|&i| source[i].rgba[3] >= 5);
                for &index in &reduced.source_indices {
                    let splat = &source[index];
                    if has_opaque && splat.rgba[3] < 5 {
                        continue;
                    }
                    let p = glam::Vec3::from_array(splat.center);
                    min = min.min(p);
                    max = max.max(p);
                }
                if min.is_finite() {
                    e.local_bounds_min = min.to_array();
                    e.local_bounds_max = max.to_array();
                    (e.bounds_min, e.bounds_max) = transformed_bounds(
                        e.local_bounds_min,
                        e.local_bounds_max,
                        &e.world_from_splats,
                    );
                }
                let (lo, hi) =
                    bounds::region(&source).unwrap_or((e.local_bounds_min, e.local_bounds_max));
                e.local_interest_min = lo;
                e.local_interest_max = hi;
                (e.fit_bounds_min, e.fit_bounds_max) =
                    transformed_bounds(lo, hi, &e.world_from_splats);
                ensure!(
                    e.bounds_min
                        .iter()
                        .chain(e.bounds_max.iter())
                        .chain(e.fit_bounds_min.iter())
                        .chain(e.fit_bounds_max.iter())
                        .all(|v| v.is_finite())
                        && (0..3).all(|a| (e.bounds_max[a] - e.bounds_min[a]).is_finite()),
                    "Splat bounds exceed renderer precision"
                );
                e.source_indices = std::sync::Arc::new(reduced.source_indices);
                e.tiles = reduced.tiles.into_iter().map(std::sync::Arc::new).collect();
                r.splat_cache.insert(key, &e);
                Ok(())
            })();
            if let Err(err) = result {
                e.tiles.clear();
                e.reason = Some(err.to_string());
            }
            entities.push(e);
        }
        Ok(entities)
    }
}

#[cfg(test)]
mod tests;

/// Conservative exact affine transform of a source center AABB, valid with reflection and shear.
pub fn transformed_bounds(lo: [f32; 3], hi: [f32; 3], poses: &[[f32; 16]]) -> ([f32; 3], [f32; 3]) {
    let mut min = glam::Vec3::splat(f32::INFINITY);
    let mut max = glam::Vec3::splat(f32::NEG_INFINITY);
    for pose in poses {
        let m = glam::Mat4::from_cols_array(pose);
        for i in 0..8 {
            let p = m.transform_point3(glam::Vec3::from_array(std::array::from_fn(|a| {
                if i & (1 << a) == 0 { lo[a] } else { hi[a] }
            })));
            min = min.min(p);
            max = max.max(p);
        }
    }
    (min.to_array(), max.to_array())
}
impl StoreHub {
    pub fn splat_transforms_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        path: &str,
        degree: u8,
        options: &GeometryOptions,
    ) -> Result<Vec<[f32; 16]>> {
        options.validate()?;
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = r.query_timelines();
        let (&name, _) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        r.transforms
            .ensure_timeline_is_initialized(r.db.storage_engine().store(), name);
        frame(r, name, time, &EntityPath::from(path), options, degree)
    }
}
