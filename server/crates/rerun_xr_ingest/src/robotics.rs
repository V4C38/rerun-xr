//! First robotics geometry subset. Unsupported data stays visible as a diagnostic card.
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use re_tf::TransformFrameIdHash;
use rerun_xr_protocol::instances::{Instance, Instances, Pose, Primitive};
use rerun_xr_protocol::lines::{LineRadii, LineTile};
use std::collections::BTreeSet;

pub struct AuxiliaryEntity {
    pub rate_class: &'static str,
    /// Source and first-N delivered primitive instances, before transport splitting.
    pub instance_counts: Option<[usize; 2]>,
    /// Optional canonical tree placement. LINE/INST may bake local POSE but never tree W.
    pub root_from_geometry: Option<[f64; 12]>,
    pub capsules: Option<rerun_xr_protocol::capsules::Capsules>,
    pub path: String,
    pub archetypes: Vec<String>,
    pub provenance: Option<serde_json::Value>,
    pub lines: Option<LineTile>,
    pub mesh: Option<rerun_xr_protocol::meshes::MeshTile>,
    pub instances: Vec<Instances>,
    pub reason: Option<String>,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
}
pub(crate) fn transform(matrix: &[f64; 12], p: [f32; 3]) -> [f32; 3] {
    std::array::from_fn(|i| {
        (matrix[i] * p[0] as f64
            + matrix[3 + i] * p[1] as f64
            + matrix[6 + i] * p[2] as f64
            + matrix[9 + i]) as f32
    })
}
fn rotate(p: [f32; 3], q: [f32; 4]) -> Result<[f32; 3]> {
    let norm = q.iter().map(|v| v * v).sum::<f32>().sqrt();
    ensure!(norm.is_finite() && norm > 1e-6, "Invalid box quaternion");
    let [x, y, z, w] = q.map(|v| v / norm);
    let u = [x, y, z];
    let dot = u.iter().zip(p).map(|(a, b)| a * b).sum::<f32>();
    let cross = [
        y * p[2] - z * p[1],
        z * p[0] - x * p[2],
        x * p[1] - y * p[0],
    ];
    Ok(std::array::from_fn(|i| {
        2. * dot * u[i] + (2. * w * w - 1.) * p[i] + 2. * w * cross[i]
    }))
}
pub(crate) fn uniform_radius(values: &[c::Radius]) -> Result<(f32, bool)> {
    if values.is_empty() {
        return Ok((1.5, true));
    }
    ensure!(
        values.iter().all(|v| v == &values[0]),
        "Varying line radii are not supported yet"
    );
    let value = values[0];
    let (radius, screen) = if let Some(v) = value.scene_units() {
        (v, false)
    } else {
        (value.ui_points().context("Invalid line radius")?, true)
    };
    ensure!(radius.is_finite() && radius > 0., "Invalid line radius");
    Ok((radius, screen))
}
/// Pinned Lines3D radii are per-strip; missing values clamp to the last, extras truncate.
/// A total-point-sized SDK array is never reinterpreted as endpoint data.
fn strip_radii(
    values: &[c::Radius],
    count: usize,
    scale: f32,
) -> Result<(f32, bool, Option<LineRadii>)> {
    let mut radii = Vec::with_capacity(count);
    for i in 0..count {
        let value = values
            .get(i)
            .or_else(|| values.last())
            .copied()
            .unwrap_or_default();
        let raw = if let Some(world) = value.scene_units() {
            world * scale
        } else {
            -value.ui_points().context("Invalid line radius")?
        };
        ensure!(raw.is_finite(), "Non-finite line radius");
        radii.push(raw);
    }
    let first = radii.first().copied().unwrap_or(-1.5);
    if first.abs() > 0. && radii.iter().all(|v| v.to_bits() == first.to_bits()) {
        Ok((first.abs(), first.is_sign_negative(), None))
    } else {
        Ok((1., false, Some(LineRadii::Strips(radii))))
    }
}
pub(crate) fn styled_colour(
    path: &EntityPath,
    index: usize,
    colors: &[c::Color],
    classes: &[c::ClassId],
    context: Option<&c::AnnotationContext>,
) -> [u8; 4] {
    let class = classes.get(index).or_else(|| classes.last()).map(|v| v.0.0);
    let info = class.and_then(|class| crate::annotations::info(context, class, None));
    colors
        .get(index)
        .or_else(|| colors.last())
        .map(|v| v.0.0.to_be_bytes())
        .or_else(|| info.and_then(|v| v.color).map(|v| v.0.to_be_bytes()))
        .or_else(|| info.map(|v| crate::annotations::auto_color(v.id)))
        .or_else(|| class.map(crate::annotations::auto_color))
        .unwrap_or_else(|| crate::annotations::entity_color(path))
}

impl StoreHub {
    pub fn auxiliary_at(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        point_paths: &BTreeSet<String>,
    ) -> Result<Vec<AuxiliaryEntity>> {
        self.auxiliary_at_with_caps(store, timeline, time, point_paths, 10, 2)
    }

    pub fn auxiliary_at_with_caps(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        point_paths: &BTreeSet<String>,
        geometry_cap: u32,
        mesh_cap: u32,
    ) -> Result<Vec<AuxiliaryEntity>> {
        self.auxiliary_at_impl(
            store,
            timeline,
            time,
            point_paths,
            geometry_cap,
            mesh_cap,
            None,
            &BTreeSet::new(),
            None,
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn auxiliary_at_with_options(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        point_paths: &BTreeSet<String>,
        geometry_cap: u32,
        mesh_cap: u32,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<AuxiliaryEntity>> {
        options.validate()?;
        self.auxiliary_at_impl(
            store,
            timeline,
            time,
            point_paths,
            geometry_cap,
            mesh_cap,
            Some(options),
            &BTreeSet::new(),
            None,
        )
    }
    /// Suppress only ordinary panel parts actually extracted by this negotiated
    /// client. Legacy clients and source diagnostic cards keep their cards.
    #[allow(clippy::too_many_arguments)]
    pub fn auxiliary_at_with_panel_paths(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        point_paths: &BTreeSet<String>,
        geometry_cap: u32,
        mesh_cap: u32,
        options: Option<&crate::pose_options::GeometryOptions>,
        converted_panels: &BTreeSet<String>,
    ) -> Result<Vec<AuxiliaryEntity>> {
        if let Some(options) = options {
            options.validate()?;
        }
        self.auxiliary_at_impl(
            store,
            timeline,
            time,
            point_paths,
            geometry_cap,
            mesh_cap,
            options,
            converted_panels,
            None,
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub(crate) fn auxiliary_at_exact_sample(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        archetype: &str,
        sample: i64,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<AuxiliaryEntity>> {
        options.validate()?;
        self.auxiliary_at_impl(
            store,
            timeline,
            cursor,
            &BTreeSet::new(),
            10,
            2,
            Some(options),
            &BTreeSet::new(),
            Some((archetype, sample)),
        )
    }
    #[allow(clippy::too_many_arguments)]
    fn auxiliary_at_impl(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        point_paths: &BTreeSet<String>,
        geometry_cap: u32,
        mesh_cap: u32,
        options: Option<&crate::pose_options::GeometryOptions>,
        converted_panels: &BTreeSet<String>,
        history: Option<(&str, i64)>,
    ) -> Result<Vec<AuxiliaryEntity>> {
        ensure!(
            (1..=10).contains(&geometry_cap) && (1..=2).contains(&mesh_cap),
            "Invalid auxiliary rate caps"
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
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, time);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        let geometry_world = |world: [f64; 12], archetype: &str| {
            if options.is_some_and(|options| options.canonical_placements)
                && archetype != "rerun.archetypes.Mesh3D"
            {
                crate::pose_options::IDENTITY
            } else {
                world
            }
        };
        let first_world = |world: [f64; 12], path: &EntityPath| {
            options
                .map(|options| {
                    crate::pose_options::compose(&world, options.first(&path.to_string()))
                })
                .unwrap_or(world)
        };
        let mut output = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if options
                .and_then(|o| o.visible_paths.as_ref())
                .is_some_and(|visible| !visible.contains(&path.to_string()))
            {
                continue;
            }
            let mut archetypes: BTreeSet<String> = recording
                .source_descriptors(path)
                .into_iter()
                .filter(|d| {
                    recording
                        .db
                        .latest_at(&query, path, [d.component])
                        .component_batch_raw(d.component)
                        .is_some_and(|v| !v.is_empty())
                })
                .filter_map(|d| d.archetype.map(|a| a.to_string()))
                .filter(|name| {
                    !matches!(
                        name.as_str(),
                        "rerun.archetypes.Transform3D"
                            | "rerun.archetypes.ViewCoordinates"
                            | "rerun.archetypes.Clear"
                            | "rerun.archetypes.RecordingInfo"
                            | "rerun.archetypes.AnnotationContext"
                            | "rerun.archetypes.CoordinateFrame"
                    )
                })
                .collect();
            if point_paths.contains(&path.to_string()) {
                archetypes.remove("rerun.archetypes.Points3D");
            }
            // These parts have independent source extractors and may coexist on
            // this stable entity path. Auxiliary geometry must not reject them.
            for name in [
                "rerun.archetypes.Points3D",
                "rerun.archetypes.Image",
                "rerun.archetypes.EncodedImage",
                "rerun.archetypes.EncodedDepthImage",
                "rerun.archetypes.VideoStream",
                "rerun.archetypes.AssetVideo",
                "rerun.archetypes.VideoFrameReference",
                "rerun.archetypes.DepthImage",
                "rerun.archetypes.SegmentationImage",
                "rerun.archetypes.Pinhole",
                "rerun.archetypes.Scalars",
                "rerun.archetypes.Points2D",
                "rerun.archetypes.Boxes2D",
                "rerun.archetypes.LineStrips2D",
                "rerun.archetypes.Arrows2D",
                "rerun.archetypes.Ellipses2D",
                "rerun.archetypes.SeriesLines",
                "rerun.archetypes.SeriesPoints",
                "rerun.archetypes.InstancePoses3D",
            ] {
                archetypes.remove(name);
            }
            if converted_panels.contains(&path.to_string()) {
                archetypes.remove("rerun.archetypes.Measurements");
                archetypes.remove("rerun.archetypes.TextLog");
                #[cfg(feature = "ros")]
                let generated_card =
                    crate::ros::cards::reason(&recording.db, &query, path).is_some();
                #[cfg(not(feature = "ros"))]
                let generated_card = false;
                if !generated_card {
                    archetypes.remove("rerun.archetypes.TextDocument");
                }
            }
            #[cfg(feature = "ros")]
            archetypes.remove("rerun.archetypes.Asset3D");
            #[cfg(feature = "grids")]
            for name in ["rerun.archetypes.GridMap", "rerun.archetypes.VoxelGridMap"] {
                archetypes.remove(name);
            }
            let supported = [
                "rerun.archetypes.Mesh3D",
                "rerun.archetypes.LineStrips3D",
                "rerun.archetypes.Arrows3D",
                "rerun.archetypes.Boxes3D",
                "rerun.archetypes.Ellipsoids3D",
                "rerun.archetypes.Cylinders3D",
                "rerun.archetypes.Capsules3D",
                crate::axes::ARCHETYPE,
            ];
            let unknown = archetypes
                .iter()
                .filter(|name| !supported.contains(&name.as_str()))
                .cloned()
                .collect::<Vec<_>>();
            if !unknown.is_empty()
                && options
                    .and_then(|o| o.primitive_paths.as_ref())
                    .is_none_or(|paths| paths.contains(&path.to_string()))
            {
                let reason = format!(
                    "Archetype not implemented in local viewer: {}",
                    unknown.join(", ")
                );
                #[cfg(feature = "ros")]
                let reason =
                    crate::ros::cards::reason(&recording.db, &query, path).unwrap_or(reason);
                output.push(AuxiliaryEntity {
                    rate_class: "points",
                    instance_counts: None,
                    root_from_geometry: None,
                    capsules: None,
                    provenance: None,
                    path: path.to_string(),
                    archetypes: unknown,
                    lines: None,
                    mesh: None,
                    instances: Vec::new(),
                    reason: Some(reason),
                    sample_time: time,
                    source_hz: 0.,
                    delivered_hz: 0.,
                });
            }
            for archetype in supported
                .into_iter()
                .filter(|name| archetypes.contains(*name))
            {
                if history.is_some_and(|(selected, _)| selected != archetype) {
                    continue;
                }
                let allowed = options.and_then(|options| {
                    if archetype == "rerun.archetypes.Mesh3D" {
                        options.mesh_paths.as_ref()
                    } else {
                        options.primitive_paths.as_ref()
                    }
                });
                if allowed.is_some_and(|paths| !paths.contains(&path.to_string())) {
                    continue;
                }
                let archetypes = BTreeSet::from([archetype.to_owned()]);
                let primary = if archetypes.contains("rerun.archetypes.Mesh3D") {
                    Some((a::Mesh3D::descriptor_vertex_positions().component, mesh_cap))
                } else if archetypes.contains("rerun.archetypes.LineStrips3D") {
                    Some((a::LineStrips3D::descriptor_strips().component, geometry_cap))
                } else if archetypes.contains("rerun.archetypes.Arrows3D") {
                    Some((a::Arrows3D::descriptor_vectors().component, geometry_cap))
                } else if archetypes.contains("rerun.archetypes.Boxes3D") {
                    Some((a::Boxes3D::descriptor_half_sizes().component, geometry_cap))
                } else if archetypes.contains("rerun.archetypes.Ellipsoids3D") {
                    Some((
                        a::Ellipsoids3D::descriptor_half_sizes().component,
                        geometry_cap,
                    ))
                } else if archetypes.contains("rerun.archetypes.Capsules3D") {
                    Some((a::Capsules3D::descriptor_lengths().component, geometry_cap))
                } else if archetypes.contains("rerun.archetypes.Cylinders3D") {
                    Some((a::Cylinders3D::descriptor_lengths().component, geometry_cap))
                } else {
                    None
                };
                let primary = if archetype == crate::axes::ARCHETYPE {
                    let length = a::TransformAxes3D::descriptor_axis_length().component;
                    let current = recording.db.latest_at(&query, path, [length]);
                    Some((
                        if current.component_batch::<c::AxisLength>(length).is_some() {
                            length
                        } else {
                            a::TransformAxes3D::descriptor_show_frame().component
                        },
                        geometry_cap,
                    ))
                } else {
                    primary
                };
                let sampled = if let Some((_, time)) = history {
                    crate::sampling::Sample {
                        time,
                        source_hz: 0.,
                        delivered_hz: 0.,
                    }
                } else if let Some((component, cap)) = primary {
                    let request = crate::sampling::SamplingQuery {
                        rate_class: if archetype == "rerun.archetypes.Mesh3D" {
                            "meshes"
                        } else {
                            "points"
                        },
                        timeline: name,
                        cursor: time,
                        cap,
                        temporal,
                    };
                    let Some(sampled) =
                        crate::sampling::sample(recording, &request, path, component)?
                    else {
                        continue;
                    };
                    sampled
                } else {
                    crate::sampling::Sample {
                        time,
                        source_hz: 0.,
                        delivered_hz: 0.,
                    }
                };
                // Geometry samples independently from current-cursor transforms and visibility.
                let query = LatestAtQuery::new(name, sampled.time);
                let frame_query = LatestAtQuery::new(
                    name,
                    if options.is_some() {
                        time
                    } else {
                        sampled.time
                    },
                );
                if archetype == crate::axes::ARCHETYPE {
                    let extracted = crate::axes::presentation(
                        &recording.db,
                        &query,
                        &LatestAtQuery::new(name, time),
                        path,
                        &forest,
                        &recording.transforms,
                        options,
                    );
                    match extracted {
                        Ok(Some(value)) => output.push(AuxiliaryEntity {
                            rate_class: "points",
                            instance_counts: Some([value.source_frames, value.axis_frames.len()]),
                            root_from_geometry: None,
                            capsules: None,
                            path: path.to_string(),
                            archetypes: vec![archetype.into()],
                            provenance: Some(serde_json::to_value(&value)?),
                            lines: Some(crate::axes::tile(value.axis_length)?),
                            mesh: None,
                            instances: vec![],
                            reason: (!value.diagnostics.is_empty())
                                .then(|| value.diagnostics.join("; ")),
                            sample_time: sampled.time,
                            source_hz: sampled.source_hz,
                            delivered_hz: sampled.delivered_hz,
                        }),
                        Ok(None) => {}
                        Err(error) => output.push(AuxiliaryEntity {
                            rate_class: "points",
                            instance_counts: None,
                            root_from_geometry: None,
                            capsules: None,
                            path: path.to_string(),
                            archetypes: vec![archetype.into()],
                            provenance: None,
                            lines: None,
                            mesh: None,
                            instances: vec![],
                            reason: Some(error.to_string()),
                            sample_time: sampled.time,
                            source_hz: sampled.source_hz,
                            delivered_hz: sampled.delivered_hz,
                        }),
                    }
                    continue;
                }
                #[cfg(feature = "ros")]
                if let Some(options) = options
                    && matches!(
                        archetype,
                        "rerun.archetypes.Boxes3D"
                            | "rerun.archetypes.Ellipsoids3D"
                            | "rerun.archetypes.Cylinders3D"
                            | "rerun.archetypes.Capsules3D"
                    )
                {
                    let extracted = (|| -> Result<_> {
                        let current = LatestAtQuery::new(name, time);
                        let (_, resolved) = forest
                            .transform_from_to(
                                forest.default_target_frame(),
                                std::iter::once(source_frame(&recording.db, &current, path)),
                                &|_| 1.,
                            )
                            .next()
                            .context("Missing posed primitive frame")?;
                        crate::posed_solids::extract_styled(
                            &recording.db,
                            &query,
                            &frame_query,
                            path,
                            &geometry_world(
                                resolved?.target_from_source.to_cols_array(),
                                archetype,
                            ),
                            archetype,
                            options,
                        )
                    })();
                    match extracted {
                        Ok(Some(batch)) => {
                            let reason = batch.reason;
                            let counts = Some([batch.source_count, batch.delivered_count]);
                            for wires in batch.wires {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: counts,
                                    root_from_geometry: None,
                                    capsules: None,
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    provenance: None,
                                    lines: Some(wires),
                                    mesh: None,
                                    instances: vec![],
                                    reason: reason.clone(),
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            if !batch.instances.is_empty() {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: counts,
                                    root_from_geometry: None,
                                    capsules: None,
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    provenance: None,
                                    lines: None,
                                    mesh: None,
                                    instances: batch.instances,
                                    reason: reason.clone(),
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            if !batch.capsules.0.is_empty() {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: counts,
                                    root_from_geometry: None,
                                    capsules: Some(batch.capsules),
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    provenance: None,
                                    lines: None,
                                    mesh: None,
                                    instances: vec![],
                                    reason: reason.clone(),
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            if let Some(mesh) = batch.mesh {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: counts,
                                    root_from_geometry: None,
                                    capsules: None,
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    provenance: None,
                                    lines: None,
                                    mesh: Some(mesh),
                                    instances: vec![],
                                    reason,
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            continue;
                        }
                        Err(error) if error.is::<rerun_xr_scene::MeshBudgetError>() => {
                            return Err(error);
                        }
                        Err(error) => {
                            output.push(AuxiliaryEntity {
                                rate_class: "points",
                                instance_counts: None,
                                root_from_geometry: None,
                                capsules: None,
                                path: path.to_string(),
                                archetypes: vec![archetype.into()],
                                provenance: None,
                                lines: None,
                                mesh: None,
                                instances: vec![],
                                reason: Some(error.to_string()),
                                sample_time: sampled.time,
                                source_hz: sampled.source_hz,
                                delivered_hz: sampled.delivered_hz,
                            });
                            continue;
                        }
                        Ok(None) => {}
                    }
                }
                #[cfg(feature = "ros")]
                if matches!(
                    archetype,
                    "rerun.archetypes.Boxes3D"
                        | "rerun.archetypes.Ellipsoids3D"
                        | "rerun.archetypes.Cylinders3D"
                ) {
                    let solid = (|| -> Result<_> {
                        let (_, resolved) = forest
                            .transform_from_to(
                                forest.default_target_frame(),
                                std::iter::once(source_frame(&recording.db, &frame_query, path)),
                                &|_| 1.,
                            )
                            .next()
                            .context("Missing primitive transform")?;
                        crate::primitive_geometry::extract_solid(
                            &recording.db,
                            &query,
                            path,
                            &first_world(
                                geometry_world(
                                    resolved?.target_from_source.to_cols_array(),
                                    archetype,
                                ),
                                path,
                            ),
                            archetype,
                        )
                    })();
                    match solid {
                        Ok(Some(batch)) => {
                            if !batch.instances.instances.is_empty() {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: None,
                                    root_from_geometry: None,
                                    capsules: None,
                                    provenance: None,
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    lines: None,
                                    mesh: None,
                                    instances: vec![batch.instances],
                                    reason: None,
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            if let Some(mesh) = batch.mesh {
                                output.push(AuxiliaryEntity {
                                    rate_class: "points",
                                    instance_counts: None,
                                    root_from_geometry: None,
                                    capsules: None,
                                    provenance: None,
                                    path: path.to_string(),
                                    archetypes: vec![archetype.into()],
                                    lines: None,
                                    mesh: Some(mesh),
                                    instances: vec![],
                                    reason: None,
                                    sample_time: sampled.time,
                                    source_hz: sampled.source_hz,
                                    delivered_hz: sampled.delivered_hz,
                                });
                            }
                            continue;
                        }
                        Err(error) => {
                            output.push(AuxiliaryEntity {
                                rate_class: "points",
                                instance_counts: None,
                                root_from_geometry: None,
                                capsules: None,
                                provenance: None,
                                path: path.to_string(),
                                archetypes: vec![archetype.into()],
                                lines: None,
                                mesh: None,
                                instances: vec![],
                                reason: Some(error.to_string()),
                                sample_time: sampled.time,
                                source_hz: sampled.source_hz,
                                delivered_hz: sampled.delivered_hz,
                            });
                            continue;
                        }
                        Ok(None) => {}
                    }
                }
                if archetypes.contains("rerun.archetypes.Mesh3D") {
                    let mut root_from_geometry = None;
                    let extracted = (|| {
                        let (_, resolved) = forest
                            .transform_from_to(
                                forest.default_target_frame(),
                                std::iter::once(source_frame(&recording.db, &frame_query, path)),
                                &|_| 1.,
                            )
                            .next()
                            .context("Missing mesh transform")?;
                        let world =
                            geometry_world(resolved?.target_from_source.to_cols_array(), archetype);
                        let canonical = options.is_some_and(|options| options.canonical_meshes);
                        root_from_geometry = canonical.then_some(world);
                        crate::meshes::extract(
                            &recording.db,
                            &query,
                            path,
                            &if canonical {
                                crate::pose_options::IDENTITY
                            } else {
                                world
                            },
                        )
                    })();
                    let (mesh, reason) = match extracted {
                        Ok(Some(tile)) => (Some(tile), None),
                        Ok(None) => continue,
                        Err(error) => (None, Some(error.to_string())),
                    };
                    output.push(AuxiliaryEntity {
                        rate_class: "meshes",
                        instance_counts: None,
                        root_from_geometry,
                        capsules: None,
                        provenance: None,
                        path: path.to_string(),
                        archetypes: archetypes.into_iter().collect(),
                        lines: None,
                        mesh,
                        instances: Vec::new(),
                        reason,
                        sample_time: sampled.time,
                        source_hz: sampled.source_hz,
                        delivered_hz: sampled.delivered_hz,
                    });
                    continue;
                }
                #[cfg(feature = "ros")]
                if archetypes.contains("rerun.archetypes.Arrows3D")
                    && let Some(style) = crate::ros::cards::provenance(&recording.db, &query, path)
                        .and_then(|value| value.get("arrow").cloned())
                {
                    let extracted = (|| -> Result<rerun_xr_protocol::meshes::MeshTile> {
                        let (_, resolved) = forest
                            .transform_from_to(
                                forest.default_target_frame(),
                                std::iter::once(source_frame(&recording.db, &frame_query, path)),
                                &|_| 1.,
                            )
                            .next()
                            .context("Missing marker arrow transform")?;
                        let vector = a::Arrows3D::descriptor_vectors().component;
                        let origin = a::Arrows3D::descriptor_origins().component;
                        let color = a::Arrows3D::descriptor_colors().component;
                        let latest = recording
                            .db
                            .latest_at(&query, path, [vector, origin, color]);
                        let vectors = latest
                            .component_batch::<c::Vector3D>(vector)
                            .unwrap_or_default();
                        ensure!(vectors.len() == 1, "ROS arrow must have one source vector");
                        let origin = latest
                            .component_batch::<c::Position3D>(origin)
                            .and_then(|v| v.first().map(|p| p.0.0))
                            .unwrap_or([0.; 3]);
                        let rgba = latest
                            .component_batch::<c::Color>(color)
                            .and_then(|v| v.first().map(|c| c.0.0.to_be_bytes()))
                            .unwrap_or([255; 4]);
                        crate::marker_styles::arrow_mesh(
                            origin,
                            vectors[0].0.0,
                            &first_world(
                                geometry_world(
                                    resolved?.target_from_source.to_cols_array(),
                                    archetype,
                                ),
                                path,
                            ),
                            &style,
                            rgba,
                        )
                    })();
                    let (mesh, reason) = match extracted {
                        Ok(mesh) if !mesh.indices.is_empty() => (Some(mesh), None),
                        Ok(_) => continue,
                        Err(error) => (None, Some(error.to_string())),
                    };
                    output.push(AuxiliaryEntity {
                        rate_class: "points",
                        instance_counts: None,
                        root_from_geometry: None,
                        capsules: None,
                        path: path.to_string(),
                        archetypes: archetypes.into_iter().collect(),
                        provenance: None,
                        lines: None,
                        mesh,
                        instances: vec![],
                        reason,
                        sample_time: sampled.time,
                        source_hz: sampled.source_hz,
                        delivered_hz: sampled.delivered_hz,
                    });
                    continue;
                }
                if archetypes.contains("rerun.archetypes.Arrows3D") {
                    let extracted = (|| -> Result<Vec<Instances>> {
                        let (_, resolved) = forest
                            .transform_from_to(
                                forest.default_target_frame(),
                                std::iter::once(source_frame(&recording.db, &frame_query, path)),
                                &|_| 1.,
                            )
                            .next()
                            .context("Missing arrow transform")?;
                        extract_arrows(
                            &recording.db,
                            &query,
                            path,
                            &first_world(
                                geometry_world(
                                    resolved?.target_from_source.to_cols_array(),
                                    archetype,
                                ),
                                path,
                            ),
                            options.is_some_and(|o| o.world_arrows),
                        )
                    })();
                    let (instances, reason) = match extracted {
                        Ok(v) => (v, None),
                        Err(e) => (Vec::new(), Some(e.to_string())),
                    };
                    output.push(AuxiliaryEntity {
                        rate_class: "points",
                        instance_counts: None,
                        root_from_geometry: None,
                        capsules: None,
                        provenance: None,
                        path: path.to_string(),
                        archetypes: archetypes.into_iter().collect(),
                        lines: None,
                        mesh: None,
                        instances,
                        reason,
                        sample_time: sampled.time,
                        source_hz: sampled.source_hz,
                        delivered_hz: sampled.delivered_hz,
                    });
                    continue;
                }
                let mut fill_mesh = rerun_xr_protocol::meshes::MeshTile::default();
                let generated_reason = std::cell::Cell::new(None::<String>);
                let extract = (|| -> Result<Option<LineTile>> {
                    let (_, resolved) = forest
                        .transform_from_to(
                            forest.default_target_frame(),
                            std::iter::once(source_frame(&recording.db, &frame_query, path)),
                            &|_| 1.,
                        )
                        .next()
                        .context("Missing transform")?;
                    let matrix = first_world(
                        geometry_world(resolved?.target_from_source.to_cols_array(), archetype),
                        path,
                    );
                    if archetypes.contains("rerun.archetypes.LineStrips3D") {
                        let strips = a::LineStrips3D::descriptor_strips().component;
                        let colours = a::LineStrips3D::descriptor_colors().component;
                        let radii = a::LineStrips3D::descriptor_radii().component;
                        let classes = a::LineStrips3D::descriptor_class_ids().component;
                        let latest =
                            recording
                                .db
                                .latest_at(&query, path, [strips, colours, radii, classes]);
                        let Some(values) = latest.component_batch::<c::LineStrip3D>(strips) else {
                            return Ok(None);
                        };
                        if values.is_empty() {
                            return Ok(None);
                        }
                        let colours = latest
                            .component_batch::<c::Color>(colours)
                            .unwrap_or_default();
                        let radii = latest
                            .component_batch::<c::Radius>(radii)
                            .unwrap_or_default();
                        let classes = latest
                            .component_batch::<c::ClassId>(classes)
                            .unwrap_or_default();
                        let context = crate::annotations::inherited(&recording.db, &query, path);
                        let (radius, screen_space, radii) =
                            strip_radii(&radii, values.len(), radius_scale(&matrix))?;
                        let tile = LineTile {
                            radii,
                            strips: values
                                .iter()
                                .map(|s| s.0.iter().map(|p| transform(&matrix, p.0)).collect())
                                .collect(),
                            colours: (0..values.len())
                                .map(|i| {
                                    styled_colour(path, i, &colours, &classes, context.as_ref())
                                })
                                .collect(),
                            radius,
                            screen_space,
                        };
                        #[cfg(feature = "ros")]
                        {
                            let component: re_types_core::ComponentIdentifier =
                                crate::ros::marker_geometry::LINE_COLORS_COMPONENT.into();
                            let colors = recording
                                .db
                                .latest_at(&query, path, [component])
                                .component_batch::<c::Color>(component)
                                .unwrap_or_default()
                                .into_iter()
                                .map(|color| color.0.0.to_be_bytes())
                                .collect::<Vec<_>>();
                            if !colors.is_empty()
                                && let Some(gradient) =
                                    crate::marker_styles::gradient_lines(&tile, &colors)?
                            {
                                if gradient.source_segments > gradient.delivered_segments {
                                    generated_reason.set(Some(format!(
                                        "Deterministic gradient segment reduction: {} of {} source segments",
                                        gradient.delivered_segments, gradient.source_segments
                                    )));
                                }
                                fill_mesh = gradient.mesh;
                                return Ok(None);
                            }
                        }
                        tile.encode_minor1()?;
                        return Ok(Some(tile));
                    }
                    if archetypes.contains("rerun.archetypes.Boxes3D") {
                        let sizes = a::Boxes3D::descriptor_half_sizes().component;
                        let centers = a::Boxes3D::descriptor_centers().component;
                        let rotations = a::Boxes3D::descriptor_quaternions().component;
                        let axes = a::Boxes3D::descriptor_rotation_axis_angles().component;
                        let colours = a::Boxes3D::descriptor_colors().component;
                        let radii = a::Boxes3D::descriptor_radii().component;
                        let fill = a::Boxes3D::descriptor_fill_mode().component;
                        let classes_component = a::Boxes3D::descriptor_class_ids().component;
                        let latest = recording.db.latest_at(
                            &query,
                            path,
                            [
                                sizes,
                                centers,
                                rotations,
                                axes,
                                colours,
                                radii,
                                fill,
                                classes_component,
                            ],
                        );
                        let Some(sizes) = latest.component_batch::<c::HalfSize3D>(sizes) else {
                            return Ok(None);
                        };
                        if sizes.is_empty() {
                            return Ok(None);
                        }
                        let centers = latest
                            .component_batch::<c::Translation3D>(centers)
                            .unwrap_or_default();
                        let rotations = latest
                            .component_batch::<c::RotationQuat>(rotations)
                            .unwrap_or_default();
                        let axes = latest
                            .component_batch::<c::RotationAxisAngle>(axes)
                            .unwrap_or_default();
                        let colours = latest
                            .component_batch::<c::Color>(colours)
                            .unwrap_or_default();
                        let radii = latest
                            .component_batch::<c::Radius>(radii)
                            .unwrap_or_default();
                        let fills = latest
                            .component_batch::<c::FillMode>(fill)
                            .unwrap_or_default();
                        let fill_mode = fills.first().copied().unwrap_or_default();
                        let classes = latest
                            .component_batch::<c::ClassId>(classes_component)
                            .unwrap_or_default();
                        let annotations =
                            crate::annotations::inherited(&recording.db, &frame_query, path);
                        let count = [sizes.len(), centers.len(), rotations.len(), axes.len()]
                            .into_iter()
                            .max()
                            .unwrap_or(0);
                        ensure!(
                            count <= 1_000_000,
                            "Box source exceeds one million instances"
                        );
                        let radius_values = if radii.is_empty() {
                            vec![c::Radius::new_ui_points(0.5)]
                        } else {
                            radii
                        };
                        let (radius, screen_space, variable) =
                            strip_radii(&radius_values, count, 1.)?;
                        let mut tile = LineTile {
                            radii: None,
                            strips: Vec::new(),
                            colours: Vec::new(),
                            radius,
                            screen_space,
                        };
                        for i in 0..count {
                            let size = sizes.get(i).or_else(|| sizes.last()).unwrap();
                            let center = centers
                                .get(i)
                                .or_else(|| centers.last())
                                .map(|v| v.0.0)
                                .unwrap_or([0.; 3]);
                            let mut rotation = rotations
                                .get(i)
                                .or_else(|| rotations.last())
                                .map(|v| v.0.xyzw())
                                .unwrap_or([0., 0., 0., 1.]);
                            let original_quaternion = rotation;
                            if let Some(axis) = axes.get(i).or_else(|| axes.last()) {
                                rotation = [0., 0., 0., 1.];
                                let angle = axis.0.angle.radians;
                                let length =
                                    axis.0.axis.0.iter().map(|v| v * v).sum::<f32>().sqrt();
                                ensure!(
                                    angle.is_finite() && (length > 0. || angle == 0.),
                                    "Invalid axis-angle box rotation"
                                );
                                if angle != 0. {
                                    let s = (angle * 0.5).sin() / length;
                                    rotation = [
                                        axis.0.axis.0[0] * s,
                                        axis.0.axis.0[1] * s,
                                        axis.0.axis.0[2] * s,
                                        (angle * 0.5).cos(),
                                    ];
                                }
                            }
                            if axes.get(i).or_else(|| axes.last()).is_some() {
                                let [x, y, z, w] = rotation;
                                let [a, b, c, d] = original_quaternion;
                                rotation = [
                                    w * a + x * d + y * c - z * b,
                                    w * b - x * c + y * d + z * a,
                                    w * c + x * b - y * a + z * d,
                                    w * d - x * a - y * b - z * c,
                                ];
                            }
                            let mut corners = [[0.; 3]; 8];
                            for (corner, p) in corners.iter_mut().enumerate() {
                                let local = std::array::from_fn(|a| {
                                    size.0.0[a].abs()
                                        * if corner & (1 << a) == 0 { -1. } else { 1. }
                                });
                                let rotated = rotate(local, rotation)?;
                                *p = transform(
                                    &matrix,
                                    std::array::from_fn(|a| rotated[a] + center[a]),
                                );
                            }
                            let rgba =
                                styled_colour(path, i, &colours, &classes, annotations.as_ref());
                            if fill_mode.has_solid() {
                                let offset = fill_mesh.positions.len() as u32;
                                fill_mesh.positions.extend(corners);
                                let mut color = rgba;
                                if fill_mode == c::FillMode::TransparentFillMajorWireframe {
                                    color[3] /= 4;
                                }
                                fill_mesh.colours.extend([color; 8]);
                                for face in [
                                    [0, 2, 3, 1],
                                    [4, 5, 7, 6],
                                    [0, 1, 5, 4],
                                    [2, 6, 7, 3],
                                    [0, 4, 6, 2],
                                    [1, 3, 7, 5],
                                ] {
                                    fill_mesh.indices.extend([
                                        face[0] + offset,
                                        face[1] + offset,
                                        face[2] + offset,
                                        face[0] + offset,
                                        face[2] + offset,
                                        face[3] + offset,
                                    ]);
                                }
                            }
                            if !fill_mode.has_wireframe() {
                                continue;
                            }
                            for corner in 0..8 {
                                for axis in 0..3 {
                                    let other = corner ^ (1 << axis);
                                    if corner < other {
                                        tile.strips.push(vec![corners[corner], corners[other]]);
                                        tile.colours.push(rgba);
                                    }
                                }
                            }
                        }
                        if tile.strips.is_empty() {
                            return Ok(None);
                        }
                        if let Some(LineRadii::Strips(values)) = variable {
                            tile.radii = Some(LineRadii::Strips(
                                values
                                    .into_iter()
                                    .flat_map(|value| std::iter::repeat_n(value, 12))
                                    .collect(),
                            ));
                        }
                        tile.encode_minor1()?;
                        return Ok(Some(tile));
                    }
                    anyhow::bail!(
                        "Archetype not implemented in local viewer: {}",
                        archetypes.iter().cloned().collect::<Vec<_>>().join(", ")
                    );
                })();
                let (lines, reason) = match extract {
                    Ok(Some(tile)) => (Some(tile), None),
                    Ok(None) => (None, generated_reason.take()),
                    Err(error) => {
                        fill_mesh = rerun_xr_protocol::meshes::MeshTile::default();
                        (None, Some(error.to_string()))
                    }
                };
                if !fill_mesh.indices.is_empty() {
                    output.push(AuxiliaryEntity {
                        rate_class: "points",
                        instance_counts: None,
                        root_from_geometry: None,
                        capsules: None,
                        provenance: None,
                        path: path.to_string(),
                        archetypes: vec![archetype.to_owned()],
                        lines: None,
                        mesh: Some(fill_mesh),
                        instances: Vec::new(),
                        reason: reason.clone(),
                        sample_time: sampled.time,
                        source_hz: sampled.source_hz,
                        delivered_hz: sampled.delivered_hz,
                    });
                    if lines.is_none() {
                        continue;
                    }
                }
                if lines.is_none() && reason.is_none() {
                    continue;
                }
                output.push(AuxiliaryEntity {
                    rate_class: "points",
                    instance_counts: None,
                    root_from_geometry: None,
                    capsules: None,
                    provenance: None,
                    path: path.to_string(),
                    archetypes: archetypes.into_iter().collect(),
                    lines,
                    mesh: None,
                    instances: Vec::new(),
                    reason,
                    sample_time: sampled.time,
                    source_hz: sampled.source_hz,
                    delivered_hz: sampled.delivered_hz,
                });
            }
        }
        if options.is_some_and(|options| options.canonical_placements) {
            for entity in &mut output {
                if entity
                    .archetypes
                    .iter()
                    .any(|name| name == crate::axes::ARCHETYPE)
                    || entity.root_from_geometry.is_some()
                    || (entity.lines.is_none()
                        && entity.instances.is_empty()
                        && entity.mesh.is_none())
                {
                    continue;
                }
                let path = EntityPath::from(entity.path.as_str());
                let (_, resolved) = forest
                    .transform_from_to(
                        forest.default_target_frame(),
                        std::iter::once(source_frame(
                            &recording.db,
                            &LatestAtQuery::new(name, time),
                            &path,
                        )),
                        &|_| 1.,
                    )
                    .next()
                    .context("Missing canonical primitive placement")?;
                entity.root_from_geometry = Some(resolved?.target_from_source.to_cols_array());
            }
        }
        #[cfg(feature = "ros")]
        for entity in &mut output {
            if entity.provenance.is_none() {
                entity.provenance = crate::ros::cards::provenance(
                    &recording.db,
                    &LatestAtQuery::new(name, entity.sample_time),
                    &EntityPath::from(entity.path.as_str()),
                );
            }
        }
        Ok(output)
    }
}

pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_robotics_fixture").memory()?;
    recording.log_static("world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    for frame in [0, 10, 20] {
        recording.set_time_sequence("frame", frame);
        for (i, name) in ["a", "b", "c"].iter().enumerate() {
            recording.log(
                format!("world/{name}"),
                &a::Points3D::new(
                    (0..(i + 1) * (frame as usize / 10 + 1)).map(|p| [p as f32, i as f32, 0.]),
                ),
            )?;
        }
        recording.log(
            "world/trajectory",
            &a::LineStrips3D::new([vec![[0., 0., 0.], [1., 1., 0.], [2., 1., 0.]]])
                .with_colors([0xff0000ff_u32]),
        )?;
        recording.log(
            "world/box",
            &a::Boxes3D::from_half_sizes([[1., 2., 3.]])
                .with_centers([[0., 1., 2.]])
                .with_quaternions([re_sdk_types::encodings::Quaternion::from_xyzw([
                    0., 0., 0., 1.,
                ])]),
        )?;
        recording.log(
            "notes",
            &a::TextDocument::new("Visible unsupported document card"),
        )?;
        if frame == 10 {
            recording.log(
                "world/a",
                &a::TextDocument::new("Additional archetype on a point entity"),
            )?;
        }
    }
    recording.flush_blocking()?;
    Ok(storage.take())
}

/// Pinned Rerun uses the geometric mean of affine-axis lengths for scene radii.
pub(crate) fn radius_scale(matrix: &[f64; 12]) -> f32 {
    (0..3)
        .map(|axis| {
            (0..3)
                .map(|row| matrix[axis * 3 + row].powi(2))
                .sum::<f64>()
                .sqrt()
        })
        .product::<f64>()
        .cbrt() as f32
}

/// CoordinateFrame changes an entity's reference frame, independently of hierarchy.
pub(crate) fn source_frame(
    db: &re_entity_db::EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> TransformFrameIdHash {
    explicit_source_frame(db, query, path)
        .unwrap_or_else(|| TransformFrameIdHash::from_entity_path(path))
}
fn explicit_source_frame(
    db: &re_entity_db::EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Option<TransformFrameIdHash> {
    let query = crate::transform_clock::query_for(query, path);
    let component = a::CoordinateFrame::descriptor_frame().component;
    db.latest_at(&query, path, [component])
        .component_batch::<c::TransformFrameId>(component)
        .and_then(|values| {
            values
                .first()
                .filter(|frame| !frame.as_str().is_empty())
                .map(TransformFrameIdHash::new)
        })
}
/// Pinned re_view_spatial/shared_fallbacks.rs SpatialInformation target-frame fallback:
/// an explicit origin CoordinateFrame wins; otherwise all explicit CoordinateFrames
/// must resolve to one root (promoting pinhole roots into their 3D parent tree).
/// Canonical resources share a recording-wide world across view/class extraction.
/// Considering the full recording is deliberately conservative for filtered views:
/// disconnected roots retain the implicit origin and therefore truthful NoPath errors.
/// No root is selected merely because it exists in the transform registry.
pub(crate) fn default_target_frame(
    db: &re_entity_db::EntityDb,
    query: &LatestAtQuery,
    forest: &TransformForest,
) -> TransformFrameIdHash {
    let implicit = TransformFrameIdHash::from_entity_path(&EntityPath::root());
    if let Some(explicit) = explicit_source_frame(db, query, &EntityPath::root()) {
        return explicit;
    }
    let mut found = None;
    for path in db.sorted_entity_paths() {
        let Some(frame) = explicit_source_frame(db, query, path) else {
            continue;
        };
        let Some(info) = forest.root_from_frame(frame) else {
            continue;
        };
        let root = forest
            .pinhole_tree_root_info(info.root)
            .map_or(info.root, |p| p.parent_tree_root);
        // Preserve missing-frame diagnostics: a registry-only name is not evidence
        // of a recorded named TF tree, and must not displace valid implicit data.
        if !forest.has_recorded_transform_tree(root) {
            continue;
        }
        if found.is_some_and(|old| old != root) {
            return implicit;
        }
        found = Some(root);
    }
    found.unwrap_or(implicit)
}

fn extract_arrows(
    db: &re_entity_db::EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
    matrix: &[f64; 12],
    world_arrows: bool,
) -> Result<Vec<Instances>> {
    let vectors = a::Arrows3D::descriptor_vectors().component;
    let origins = a::Arrows3D::descriptor_origins().component;
    let colors = a::Arrows3D::descriptor_colors().component;
    let radii = a::Arrows3D::descriptor_radii().component;
    let classes = a::Arrows3D::descriptor_class_ids().component;
    let latest = db.latest_at(query, path, [vectors, origins, colors, radii, classes]);
    let vectors = latest
        .component_batch::<c::Vector3D>(vectors)
        .unwrap_or_default();
    let origins = latest
        .component_batch::<c::Position3D>(origins)
        .unwrap_or_default();
    let colors = latest
        .component_batch::<c::Color>(colors)
        .unwrap_or_default();
    let radii = latest
        .component_batch::<c::Radius>(radii)
        .unwrap_or_default();
    let classes = latest
        .component_batch::<c::ClassId>(classes)
        .unwrap_or_default();
    let context = crate::annotations::inherited(db, query, path);
    // Native Rerun clamps each optional per-arrow component to its last value.
    // Radius space is per instance, so partition immutable homogeneous INST batches.
    let mut batches = [
        Instances {
            world_arrow: false,
            primitive: Primitive::Cylinder,
            screen_space: false,
            instances: Vec::new(),
        },
        Instances {
            world_arrow: false,
            primitive: Primitive::Cone,
            screen_space: false,
            instances: Vec::new(),
        },
        Instances {
            world_arrow: false,
            primitive: Primitive::Cylinder,
            screen_space: true,
            instances: Vec::new(),
        },
        Instances {
            world_arrow: false,
            primitive: Primitive::Cone,
            screen_space: true,
            instances: Vec::new(),
        },
    ];
    batches[0].world_arrow = world_arrows;
    batches[1].world_arrow = world_arrows;
    for (index, vector) in vectors.iter().enumerate() {
        let origin = origins
            .get(index)
            .or_else(|| origins.last())
            .map(|v| v.0.0)
            .unwrap_or([0.; 3]);
        let end = transform(matrix, std::array::from_fn(|i| origin[i] + vector.0.0[i]));
        let origin = transform(matrix, origin);
        let vector: [f32; 3] = std::array::from_fn(|i| end[i] - origin[i]);
        let length = vector.iter().map(|v| v * v).sum::<f32>().sqrt();
        ensure!(length.is_finite(), "Invalid arrow vector");
        if length == 0. {
            continue;
        }
        let direction = vector.map(|v| v / length);
        // Unit cylinder and cone are aligned along +Z, with base at Z=0.
        let quaternion = if direction[2] < -0.999999 {
            [1., 0., 0., 0.]
        } else {
            let q = [-direction[1], direction[0], 0., 1. + direction[2]];
            let norm = q.iter().map(|v| v * v).sum::<f32>().sqrt();
            q.map(|v| v / norm)
        };
        let radius = radii.get(index).or_else(|| radii.last());
        let screen_space = radius.is_none_or(|r| r.scene_units().is_none());
        let radius = radius
            .map(|r| r.scene_units().or_else(|| r.ui_points()).unwrap_or(1.5))
            .unwrap_or(1.5);
        ensure!(radius.is_finite() && radius >= 0., "Invalid arrow radius");
        if radius == 0. {
            continue;
        }
        let offset = if screen_space { 2 } else { 0 };
        let (before, after) = batches.split_at_mut(offset + 1);
        let shafts = &mut before[offset];
        let heads = &mut after[0];
        let rgba = styled_colour(path, index, &colors, &classes, context.as_ref());
        if screen_space || world_arrows {
            let radius = if screen_space {
                radius
            } else {
                radius * radius_scale(matrix)
            };
            if radius == 0. {
                continue;
            }
            let instance = Instance {
                pose: Pose {
                    position: origin,
                    quaternion,
                    scale: [radius, radius, length],
                },
                rgba,
            };
            shafts.instances.push(instance.clone());
            heads.instances.push(instance);
            continue;
        }
        let scale = radius_scale(matrix);
        let radius = radius * scale;
        let head_length = (radius * 4.).min(length * 0.75);
        let shaft_length = length - head_length;

        if shaft_length > 0. {
            shafts.instances.push(Instance {
                pose: Pose {
                    position: origin,
                    quaternion,
                    scale: [radius, radius, shaft_length],
                },
                rgba,
            });
        }
        heads.instances.push(Instance {
            pose: Pose {
                position: std::array::from_fn(|i| origin[i] + direction[i] * shaft_length),
                quaternion,
                scale: [head_length * 0.5, head_length * 0.5, head_length],
            },
            rgba,
        });
    }
    for batch in &batches {
        batch.encode()?;
    }
    Ok(batches
        .into_iter()
        .filter(|batch| !batch.instances.is_empty())
        .collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn auxiliary_rate_grids_respect_clears_static_precedence_and_reverse_seeks() -> Result<()> {
        let (recording, storage) =
            re_sdk::RecordingStreamBuilder::new("auxiliary_rates").memory()?;
        let mesh = |x: f32| a::Mesh3D::new([[x, 0., 0.], [x + 1., 0., 0.], [x, 1., 0.]]);
        recording.log_static("world/static", &mesh(99.))?;
        for t in 0..=30 {
            recording.set_time_sequence("frame", t);
            if t == 5 {
                recording.log("world", &a::Clear::recursive())?;
            }
            if t == 0 || t >= 7 {
                recording.log("world/mesh", &mesh(t as f32))?;
                recording.log(
                    "world/line",
                    &a::LineStrips3D::new([[[t as f32, 0., 0.], [t as f32, 1., 0.]]]),
                )?;
            }
            recording.log("world/static", &mesh(t as f32))?;
        }
        recording.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        for (cursor, expected_mesh, expected_line) in [
            (4, Some(0), Some(3)),
            (5, None, None),
            (6, None, None),
            (13, Some(7), Some(12)),
            (16, Some(15), Some(15)),
            (13, Some(7), Some(12)),
            (4, Some(0), Some(3)),
        ] {
            let entities =
                hub.auxiliary_at_with_caps(&id, "frame", cursor, &BTreeSet::new(), 10, 2)?;
            let m = entities.iter().find(|e| e.path == "/world/mesh");
            assert_eq!(m.map(|e| e.sample_time), expected_mesh);
            if let Some(m) = m {
                assert_eq!(m.delivered_hz, 2.);
                assert!(m.source_hz > 2.);
                assert_eq!(
                    m.mesh.as_ref().unwrap().positions[0][0],
                    expected_mesh.unwrap() as f32
                );
            }
            let line = entities.iter().find(|e| e.path == "/world/line");
            assert_eq!(line.map(|e| e.sample_time), expected_line);
            let static_mesh = entities.iter().find(|e| e.path == "/world/static").unwrap();
            assert_eq!(static_mesh.mesh.as_ref().unwrap().positions[0][0], 99.);
            assert_eq!(static_mesh.source_hz, 0.);
            assert_eq!(static_mesh.delivered_hz, 0.);
        }
        // Lowering mesh cap changes the grid without touching geometry's cap.
        let entities = hub.auxiliary_at_with_caps(&id, "frame", 29, &BTreeSet::new(), 10, 1)?;
        assert_eq!(
            entities
                .iter()
                .find(|e| e.path == "/world/mesh")
                .unwrap()
                .sample_time,
            7
        );
        assert_eq!(
            entities
                .iter()
                .find(|e| e.path == "/world/line")
                .unwrap()
                .sample_time,
            27
        );
        Ok(())
    }

    #[test]
    fn boxes_lines_and_unknown_archetypes_retain_root_coordinates() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let (_, points) = hub.points_at(&id, "frame", 0, 10)?;
        let aux = hub.auxiliary_at(
            &id,
            "frame",
            0,
            &points.iter().map(|p| p.path.clone()).collect(),
        )?;
        assert_eq!(aux.len(), 4);
        let box_tile = aux
            .iter()
            .find(|e| e.path == "/world/box" && e.lines.is_some())
            .unwrap()
            .lines
            .as_ref()
            .unwrap();
        assert_eq!(box_tile.strips.len(), 12);
        assert_eq!(box_tile.strips[0][0], [9., 19., 29.]);
        let line = aux
            .iter()
            .find(|e| e.path == "/world/trajectory")
            .unwrap()
            .lines
            .as_ref()
            .unwrap();
        assert_eq!(line.strips[0][1], [11., 21., 30.]);
        assert_eq!(line.colours[0], [255, 0, 0, 255]);
        assert!(
            aux.iter()
                .find(|e| e.path == "/notes")
                .unwrap()
                .reason
                .as_ref()
                .unwrap()
                .contains("TextDocument")
        );
        Ok(())
    }
}

#[cfg(all(test, feature = "ros"))]
mod mixed_tests {
    use super::*;
    #[test]
    fn compatible_point_mesh_and_solids_share_source_path_with_independent_rate_classes()
    -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("mixed_geometry_source_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log("world/mixed", &a::Points3D::new([[0., 0., 0.]]))?;
        rec.log(
            "world/mixed",
            &a::Mesh3D::new([[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]])
                .with_triangle_indices([[0, 1, 2]]),
        )?;
        rec.log(
            "world/mixed",
            &a::Boxes3D::from_half_sizes([[1., 2., 3.]]).with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "world/mixed",
            &a::Ellipsoids3D::from_half_sizes([[2., 3., 4.]]).with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "world/mixed",
            &a::Cylinders3D::from_lengths_and_radii([4.], [2.]).with_fill_mode(c::FillMode::Solid),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let (_, points) = hub.points_at(&id, "frame", 0, 10)?;
        assert!(points.iter().any(|p| p.path == "/world/mixed"));
        let point_paths = points.iter().map(|p| p.path.clone()).collect();
        let aux = hub.auxiliary_at_with_caps(&id, "frame", 0, &point_paths, 10, 2)?;
        let parts = aux
            .iter()
            .filter(|v| v.path == "/world/mixed")
            .collect::<Vec<_>>();
        assert_eq!(parts.len(), 4);
        assert!(
            parts.iter().all(|v| v.reason.is_none()),
            "{:?}",
            parts.iter().map(|v| &v.reason).collect::<Vec<_>>()
        );
        assert_eq!(parts.iter().filter(|v| v.mesh.is_some()).count(), 1);
        let primitives = parts
            .iter()
            .flat_map(|v| v.instances.iter().map(|v| v.primitive as u8))
            .collect::<BTreeSet<_>>();
        assert_eq!(primitives, BTreeSet::from([0, 1, 3]));
        Ok(())
    }
}
