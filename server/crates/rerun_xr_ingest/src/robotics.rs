//! First robotics geometry subset. Unsupported data stays visible as a diagnostic card.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use re_tf::{TransformForest, TransformFrameIdHash};
use rerun_xr_protocol::lines::LineTile;
use std::collections::BTreeSet;

pub struct AuxiliaryEntity {
    pub path: String,
    pub archetypes: Vec<String>,
    pub lines: Option<LineTile>,
    pub mesh: Option<rerun_xr_protocol::meshes::MeshTile>,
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
fn colour(values: &[c::Color], index: usize, count: usize) -> Result<[u8; 4]> {
    ensure!(
        values.is_empty() || values.len() == 1 || values.len() == count,
        "Unsupported colour cardinality"
    );
    Ok(values
        .get(index)
        .or_else(|| values.first())
        .map(|v| v.0.0.to_be_bytes())
        .unwrap_or([180, 210, 255, 255]))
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
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, time);
        let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
        let mut output = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            let mut archetypes: BTreeSet<String> = recording
                .db
                .storage_engine()
                .store()
                .physical_chunks()
                .filter(|chunk| chunk.entity_path() == path)
                .flat_map(|chunk| {
                    chunk
                        .component_descriptors()
                        .filter(|d| {
                            recording
                                .db
                                .latest_at(&query, path, [d.component])
                                .component_batch_raw(d.component)
                                .is_some_and(|v| !v.is_empty())
                        })
                        .filter_map(|d| d.archetype.as_ref().map(ToString::to_string))
                })
                .filter(|name| {
                    !matches!(
                        name.as_str(),
                        "rerun.archetypes.Transform3D"
                            | "rerun.archetypes.ViewCoordinates"
                            | "rerun.archetypes.Clear"
                            | "rerun.archetypes.RecordingInfo"
                    )
                })
                .collect();
            if point_paths.contains(&path.to_string()) {
                archetypes.remove("rerun.archetypes.Points3D");
                if !archetypes.is_empty() {
                    let reason = format!(
                        "Additional archetypes are not implemented: {}",
                        archetypes.iter().cloned().collect::<Vec<_>>().join(", ")
                    );
                    output.push(AuxiliaryEntity {
                        path: path.to_string(),
                        archetypes: archetypes.into_iter().collect(),
                        lines: None,
                        mesh: None,
                        reason: Some(reason),
                        sample_time: time,
                        source_hz: 0.,
                        delivered_hz: 0.,
                    });
                }
                continue;
            }
            if archetypes.is_empty() {
                continue;
            }
            let primary = if archetypes.contains("rerun.archetypes.Mesh3D") {
                Some((a::Mesh3D::descriptor_vertex_positions().component, mesh_cap))
            } else if archetypes.contains("rerun.archetypes.LineStrips3D") {
                Some((a::LineStrips3D::descriptor_strips().component, geometry_cap))
            } else if archetypes.contains("rerun.archetypes.Boxes3D") {
                Some((a::Boxes3D::descriptor_half_sizes().component, geometry_cap))
            } else {
                None
            };
            let sampled = if let Some((component, cap)) = primary {
                let request = crate::sampling::SamplingQuery {
                    timeline: name,
                    cursor: time,
                    cap,
                    temporal,
                };
                let Some(sampled) = crate::sampling::sample(recording, &request, path, component)?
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
            if archetypes.len() == 1 && archetypes.contains("rerun.archetypes.Mesh3D") {
                let extracted = (|| {
                    let (_, resolved) = forest
                        .transform_from_to(
                            TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                            std::iter::once(TransformFrameIdHash::from_entity_path(path)),
                            &|_| 1.,
                        )
                        .next()
                        .context("Missing mesh transform")?;
                    crate::meshes::extract(
                        &recording.db,
                        &query,
                        path,
                        &resolved?.target_from_source.to_cols_array(),
                    )
                })();
                let (mesh, reason) = match extracted {
                    Ok(Some(tile)) => (Some(tile), None),
                    Ok(None) => continue,
                    Err(error) => (None, Some(error.to_string())),
                };
                output.push(AuxiliaryEntity {
                    path: path.to_string(),
                    archetypes: archetypes.into_iter().collect(),
                    lines: None,
                    mesh,
                    reason,
                    sample_time: sampled.time,
                    source_hz: sampled.source_hz,
                    delivered_hz: sampled.delivered_hz,
                });
                continue;
            }
            let extract = (|| -> Result<Option<LineTile>> {
                ensure!(
                    archetypes.len() == 1,
                    "Multiple archetypes on one entity are not implemented: {}",
                    archetypes.iter().cloned().collect::<Vec<_>>().join(", ")
                );
                let (_, resolved) = forest
                    .transform_from_to(
                        TransformFrameIdHash::from_entity_path(&EntityPath::root()),
                        std::iter::once(TransformFrameIdHash::from_entity_path(path)),
                        &|_| 1.,
                    )
                    .next()
                    .context("Missing transform")?;
                let matrix = resolved?.target_from_source.to_cols_array();
                if archetypes.contains("rerun.archetypes.LineStrips3D") {
                    let strips = a::LineStrips3D::descriptor_strips().component;
                    let colours = a::LineStrips3D::descriptor_colors().component;
                    let radii = a::LineStrips3D::descriptor_radii().component;
                    let latest = recording
                        .db
                        .latest_at(&query, path, [strips, colours, radii]);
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
                    let (radius, screen_space) = uniform_radius(&radii)?;
                    let tile = LineTile {
                        strips: values
                            .iter()
                            .map(|s| s.0.iter().map(|p| transform(&matrix, p.0)).collect())
                            .collect(),
                        colours: (0..values.len())
                            .map(|i| colour(&colours, i, values.len()))
                            .collect::<Result<_>>()?,
                        radius,
                        screen_space,
                    };
                    tile.encode()?;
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
                    let latest = recording.db.latest_at(
                        &query,
                        path,
                        [sizes, centers, rotations, axes, colours, radii, fill],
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
                    ensure!(
                        fills.iter().all(|f| matches!(
                            f,
                            c::FillMode::MajorWireframe | c::FillMode::DenseWireframe
                        )),
                        "Solid and transparent box fills are not implemented"
                    );
                    for len in [centers.len(), rotations.len(), axes.len()] {
                        ensure!(
                            len == 0 || len == 1 || len == sizes.len(),
                            "Box component cardinality mismatch"
                        );
                    }
                    let (radius, screen_space) = uniform_radius(&radii)?;
                    let mut tile = LineTile {
                        strips: Vec::new(),
                        colours: Vec::new(),
                        radius,
                        screen_space,
                    };
                    for (i, size) in sizes.iter().enumerate() {
                        let center = centers
                            .get(i)
                            .or_else(|| centers.first())
                            .map(|v| v.0.0)
                            .unwrap_or([0.; 3]);
                        let mut rotation = rotations
                            .get(i)
                            .or_else(|| rotations.first())
                            .map(|v| v.0.xyzw())
                            .unwrap_or([0., 0., 0., 1.]);
                        if let Some(axis) = axes.get(i).or_else(|| axes.first()) {
                            ensure!(
                                rotations.is_empty(),
                                "Ambiguous box rotation representations"
                            );
                            let angle = axis.0.angle.radians;
                            let length = axis.0.axis.0.iter().map(|v| v * v).sum::<f32>().sqrt();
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
                        let mut corners = [[0.; 3]; 8];
                        for (corner, p) in corners.iter_mut().enumerate() {
                            let local = std::array::from_fn(|a| {
                                size.0.0[a].abs() * if corner & (1 << a) == 0 { -1. } else { 1. }
                            });
                            let rotated = rotate(local, rotation)?;
                            *p =
                                transform(&matrix, std::array::from_fn(|a| rotated[a] + center[a]));
                        }
                        for corner in 0..8 {
                            for axis in 0..3 {
                                let other = corner ^ (1 << axis);
                                if corner < other {
                                    tile.strips.push(vec![corners[corner], corners[other]]);
                                    tile.colours.push(colour(&colours, i, sizes.len())?);
                                }
                            }
                        }
                    }
                    tile.encode()?;
                    return Ok(Some(tile));
                }
                anyhow::bail!(
                    "Archetype not implemented in local viewer: {}",
                    archetypes.iter().cloned().collect::<Vec<_>>().join(", ")
                );
            })();
            let (lines, reason) = match extract {
                Ok(Some(tile)) => (Some(tile), None),
                Ok(None) => continue,
                Err(error) => (None, Some(error.to_string())),
            };
            output.push(AuxiliaryEntity {
                path: path.to_string(),
                archetypes: archetypes.into_iter().collect(),
                lines,
                mesh: None,
                reason,
                sample_time: sampled.time,
                source_hz: sampled.source_hz,
                delivered_hz: sampled.delivered_hz,
            });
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
        assert_eq!(aux.len(), 3);
        let box_tile = aux
            .iter()
            .find(|e| e.path == "/world/box")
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
