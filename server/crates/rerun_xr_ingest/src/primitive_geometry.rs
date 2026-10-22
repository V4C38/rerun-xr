//! Solid primitives use INST whenever an affine can be represented exactly by
//! a pose. Sheared/singular affines use the same unit geometry baked into MESH;
//! geometry sampling stays owned by the source class, not the transport kind.
use anyhow::{Result, ensure};
use rerun_xr_protocol::{
    instances::{Instance, Pose, Primitive},
    meshes::MeshTile,
};

pub enum Solid {
    Instance(Instance),
    Mesh(MeshTile),
}
fn point(m: &[f64; 12], p: [f64; 3]) -> [f32; 3] {
    std::array::from_fn(|i| (m[i] * p[0] + m[3 + i] * p[1] + m[6 + i] * p[2] + m[9 + i]) as f32)
}
fn quaternion(m: &[f64; 9]) -> [f32; 4] {
    let trace = m[0] + m[4] + m[8];
    let q = if trace > 0. {
        let s = (trace + 1.).sqrt() * 2.;
        [
            (m[5] - m[7]) / s,
            (m[6] - m[2]) / s,
            (m[1] - m[3]) / s,
            0.25 * s,
        ]
    } else if m[0] > m[4] && m[0] > m[8] {
        let s = (1. + m[0] - m[4] - m[8]).sqrt() * 2.;
        [
            0.25 * s,
            (m[3] + m[1]) / s,
            (m[6] + m[2]) / s,
            (m[5] - m[7]) / s,
        ]
    } else if m[4] > m[8] {
        let s = (1. + m[4] - m[0] - m[8]).sqrt() * 2.;
        [
            (m[3] + m[1]) / s,
            0.25 * s,
            (m[7] + m[5]) / s,
            (m[6] - m[2]) / s,
        ]
    } else {
        let s = (1. + m[8] - m[0] - m[4]).sqrt() * 2.;
        [
            (m[6] + m[2]) / s,
            (m[7] + m[5]) / s,
            0.25 * s,
            (m[1] - m[3]) / s,
        ]
    };
    let norm = q.iter().map(|v| v * v).sum::<f64>().sqrt();
    q.map(|v| (v / norm) as f32)
}
/// `affine` maps the canonical primitive directly into recording coordinates.
/// Box/ellipsoid span [-1,1]; cylinder/cone have unit radius and Z in [0,1].
pub fn build(primitive: Primitive, affine: [f64; 12], rgba: [u8; 4]) -> Result<Solid> {
    ensure!(
        affine.iter().all(|v| v.is_finite()),
        "Nonfinite primitive affine"
    );
    let mut lengths = std::array::from_fn::<_, 3, _>(|a| {
        (0..3)
            .map(|i| affine[3 * a + i].powi(2))
            .sum::<f64>()
            .sqrt()
    });
    let basis = std::array::from_fn::<_, 9, _>(|i| affine[i] / lengths[i / 3]);
    let orthogonal = lengths.iter().all(|v| *v > 0.)
        && (0..3).all(|a| {
            (a + 1..3).all(|b| {
                (0..3)
                    .map(|i| basis[3 * a + i] * basis[3 * b + i])
                    .sum::<f64>()
                    .abs()
                    < 128. * f64::EPSILON
            })
        });
    if orthogonal {
        let mut basis = basis;
        let determinant = basis[0] * (basis[4] * basis[8] - basis[7] * basis[5])
            - basis[3] * (basis[1] * basis[8] - basis[7] * basis[2])
            + basis[6] * (basis[1] * basis[5] - basis[4] * basis[2]);
        if determinant < 0. {
            lengths[0] = -lengths[0];
            for value in &mut basis[..3] {
                *value = -*value;
            }
        }
        let instance = Instance {
            pose: Pose {
                position: point(&affine, [0.; 3]),
                quaternion: quaternion(&basis),
                scale: lengths.map(|v| v as f32),
            },
            rgba,
        };
        instance.pose.validate()?;
        return Ok(Solid::Instance(instance));
    }
    let mut mesh = unit_mesh(primitive)?;
    for p in &mut mesh.positions {
        *p = point(&affine, p.map(f64::from));
    }
    mesh.colours = vec![rgba; mesh.positions.len()];
    mesh.encode()?;
    Ok(Solid::Mesh(mesh))
}
pub(crate) fn unit_mesh(primitive: Primitive) -> Result<MeshTile> {
    let mut mesh = MeshTile::default();
    if primitive == Primitive::Box {
        mesh.positions = (0..8)
            .map(|i| std::array::from_fn(|a| if i & (1 << a) == 0 { -1. } else { 1. }))
            .collect();
        for f in [
            [0, 2, 3, 1],
            [4, 5, 7, 6],
            [0, 1, 5, 4],
            [2, 6, 7, 3],
            [0, 4, 6, 2],
            [1, 3, 7, 5],
        ] {
            mesh.indices.extend([f[0], f[1], f[2], f[0], f[2], f[3]]);
        }
    } else {
        ensure!(
            matches!(
                primitive,
                Primitive::Ellipsoid | Primitive::Cylinder | Primitive::Cone
            ),
            "Unsupported solid primitive"
        );
        let rings = if primitive == Primitive::Ellipsoid {
            16
        } else {
            1
        };
        let segments = 24;
        for ring in 0..=rings {
            let t = ring as f32 / rings as f32;
            let (r, z) = if primitive == Primitive::Ellipsoid {
                (
                    (t * std::f32::consts::PI).sin(),
                    -(t * std::f32::consts::PI).cos(),
                )
            } else {
                (
                    if primitive == Primitive::Cone {
                        1. - t
                    } else {
                        1.
                    },
                    t,
                )
            };
            for s in 0..segments {
                let angle = s as f32 * std::f32::consts::TAU / segments as f32;
                mesh.positions.push([r * angle.cos(), r * angle.sin(), z]);
            }
        }
        for ring in 0..rings {
            for s in 0..segments {
                let a = ring * segments + s;
                let b = ring * segments + (s + 1) % segments;
                let c = (ring + 1) * segments + (s + 1) % segments;
                let d = (ring + 1) * segments + s;
                mesh.indices.extend([a, b, c, a, c, d]);
            }
        }
        if rings == 1 {
            let base = mesh.positions.len() as u32;
            mesh.positions.extend([[0., 0., 0.], [0., 0., 1.]]);
            for s in 0..segments {
                mesh.indices.extend([base, (s + 1) % segments, s]);
                if primitive == Primitive::Cylinder {
                    mesh.indices
                        .extend([base + 1, segments + s, segments + (s + 1) % segments]);
                }
            }
        }
    }
    Ok(mesh)
}

pub struct SolidBatch {
    pub instances: rerun_xr_protocol::instances::Instances,
    pub mesh: Option<MeshTile>,
}
/// Read clear-aware standard SDK solid archetypes without replacing their source
/// identities. Wireframe modes remain handled by the existing geometry path.
pub fn extract_solid(
    db: &re_entity_db::EntityDb,
    query: &re_chunk_store::LatestAtQuery,
    path: &re_log_types::EntityPath,
    matrix: &[f64; 12],
    archetype: &str,
) -> Result<Option<SolidBatch>> {
    use re_sdk_types::{archetypes as a, components as c};
    let (primitive, sizes, lengths, radii, centers, rotations, axes, colors, fill) = match archetype
    {
        "rerun.archetypes.Boxes3D" => (
            Primitive::Box,
            Some(a::Boxes3D::descriptor_half_sizes().component),
            None,
            None,
            a::Boxes3D::descriptor_centers().component,
            a::Boxes3D::descriptor_quaternions().component,
            a::Boxes3D::descriptor_rotation_axis_angles().component,
            a::Boxes3D::descriptor_colors().component,
            a::Boxes3D::descriptor_fill_mode().component,
        ),
        "rerun.archetypes.Ellipsoids3D" => (
            Primitive::Ellipsoid,
            Some(a::Ellipsoids3D::descriptor_half_sizes().component),
            None,
            None,
            a::Ellipsoids3D::descriptor_centers().component,
            a::Ellipsoids3D::descriptor_quaternions().component,
            a::Ellipsoids3D::descriptor_rotation_axis_angles().component,
            a::Ellipsoids3D::descriptor_colors().component,
            a::Ellipsoids3D::descriptor_fill_mode().component,
        ),
        "rerun.archetypes.Cylinders3D" => (
            Primitive::Cylinder,
            None,
            Some(a::Cylinders3D::descriptor_lengths().component),
            Some(a::Cylinders3D::descriptor_radii().component),
            a::Cylinders3D::descriptor_centers().component,
            a::Cylinders3D::descriptor_quaternions().component,
            a::Cylinders3D::descriptor_rotation_axis_angles().component,
            a::Cylinders3D::descriptor_colors().component,
            a::Cylinders3D::descriptor_fill_mode().component,
        ),
        _ => return Ok(None),
    };
    let components = [
        sizes,
        lengths,
        radii,
        Some(centers),
        Some(rotations),
        Some(axes),
        Some(colors),
        Some(fill),
    ]
    .into_iter()
    .flatten()
    .collect::<Vec<_>>();
    let latest = db.latest_at(query, path, components);
    let fills = latest
        .component_batch::<c::FillMode>(fill)
        .unwrap_or_default();
    if fills.first().copied().unwrap_or_default() != c::FillMode::Solid {
        return Ok(None);
    }
    let half_sizes = sizes
        .and_then(|id| latest.component_batch::<c::HalfSize3D>(id))
        .unwrap_or_default();
    let lengths = lengths
        .and_then(|id| latest.component_batch::<c::Length>(id))
        .unwrap_or_default();
    let radii = radii
        .and_then(|id| latest.component_batch::<c::Radius>(id))
        .unwrap_or_default();
    let shape_count = if primitive == Primitive::Cylinder {
        lengths.len().max(radii.len())
    } else {
        half_sizes.len()
    };
    ensure!(
        shape_count <= 1_000_000,
        "Primitive source exceeds one million instance admission limit"
    );
    let centers = latest
        .component_batch::<c::Translation3D>(centers)
        .unwrap_or_default();
    let rotations = latest
        .component_batch::<c::RotationQuat>(rotations)
        .unwrap_or_default();
    let axes = latest
        .component_batch::<c::RotationAxisAngle>(axes)
        .unwrap_or_default();
    let colors = latest
        .component_batch::<c::Color>(colors)
        .unwrap_or_default();
    let count = [shape_count, centers.len(), rotations.len(), axes.len()]
        .into_iter()
        .max()
        .unwrap_or(0);
    ensure!(
        count <= 1_000_000,
        "Primitive source exceeds one million instance admission limit"
    );
    let class_component = match primitive {
        Primitive::Box => a::Boxes3D::descriptor_class_ids().component,
        Primitive::Ellipsoid => a::Ellipsoids3D::descriptor_class_ids().component,
        _ => a::Cylinders3D::descriptor_class_ids().component,
    };
    let classes = db
        .latest_at(query, path, [class_component])
        .component_batch::<c::ClassId>(class_component)
        .unwrap_or_default();
    let context = crate::annotations::inherited(db, query, path);
    let marker = crate::ros::cards::provenance(db, query, path);
    let cylinder_radii = marker
        .as_ref()
        .and_then(|value| value["cylinder_radii"].as_array())
        .filter(|v| v.len() == 2)
        .and_then(|v| Some([v[0].as_f64()?, v[1].as_f64()?]));
    let mut result = SolidBatch {
        instances: rerun_xr_protocol::instances::Instances {
            world_arrow: false,
            primitive,
            screen_space: false,
            instances: vec![],
        },
        mesh: None,
    };
    for i in 0..count {
        let center = centers
            .get(i)
            .or_else(|| centers.last())
            .map(|v| v.0.0.map(f64::from))
            .unwrap_or([0.; 3]);
        let mut rotation = rotations
            .get(i)
            .or_else(|| rotations.last())
            .map(|v| v.0.xyzw().map(f64::from))
            .unwrap_or([0., 0., 0., 1.]);
        let original_rotation = rotation;
        let has_axis = axes.get(i).or_else(|| axes.last()).is_some();
        if let Some(axis) = axes.get(i).or_else(|| axes.last()) {
            rotation = [0., 0., 0., 1.];
            let angle = f64::from(axis.0.angle.radians);
            let axis = axis.0.axis.0.map(f64::from);
            let length = axis.iter().map(|v| v * v).sum::<f64>().sqrt();
            ensure!(
                angle.is_finite() && (length > 0. || angle == 0.),
                "Invalid primitive axis-angle"
            );
            if angle != 0. {
                let s = (angle * 0.5).sin() / length;
                rotation = [axis[0] * s, axis[1] * s, axis[2] * s, (angle * 0.5).cos()];
            }
        }
        let mut local = crate::ros::tf::rigid(center, rotation)?;
        if has_axis {
            local = crate::ros::tf::compose(
                &local,
                &crate::ros::tf::rigid([0.; 3], original_rotation)?,
            );
        }
        let scale = if primitive == Primitive::Cylinder {
            let length = lengths
                .get(i)
                .or_else(|| lengths.last())
                .map(|v| f64::from(v.0.0))
                .unwrap_or(1.);
            let radius = radii
                .get(i)
                .or_else(|| radii.last())
                .map(|v| v.scene_units().map(f64::from))
                .unwrap_or(Some(1.))
                .ok_or_else(|| anyhow::anyhow!("Cylinder radius must use scene units"))?;
            let radii = cylinder_radii.unwrap_or([radius; 2]);
            for a in 0..3 {
                local[9 + a] -= local[6 + a] * length * 0.5;
            }
            [radii[0], radii[1], length]
        } else {
            half_sizes
                .get(i)
                .or_else(|| half_sizes.last())
                .map(|v| v.0.0.map(f64::from))
                .unwrap_or([0.; 3])
        };
        for a in 0..3 {
            for row in 0..3 {
                local[3 * a + row] *= scale[a];
            }
        }
        let rgba = crate::robotics::styled_colour(path, i, &colors, &classes, context.as_ref());
        match build(primitive, crate::ros::tf::compose(matrix, &local), rgba)? {
            Solid::Instance(instance) => result.instances.instances.push(instance),
            Solid::Mesh(mesh) => {
                let target = result.mesh.get_or_insert_with(MeshTile::default);
                let offset = u32::try_from(target.positions.len())?;
                target.positions.extend(mesh.positions);
                target.colours.extend(mesh.colours);
                target
                    .indices
                    .extend(mesh.indices.into_iter().map(|v| v + offset));
                target.encode()?;
            }
        }
    }
    result.instances.encode()?;
    Ok(Some(result))
}

#[cfg(test)]
mod source_tests {
    use super::*;
    use re_sdk_types::{AnyValues, archetypes as a, components as c};
    #[test]
    fn standard_solid_source_queries_preserve_poses_colors_cylinder_scale_and_clears() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("solid_source_query_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "boxes",
            &a::Boxes3D::from_half_sizes([[1., 2., 3.], [4., 5., 6.]])
                .with_centers([[2., 3., 4.]])
                .with_colors([0x10203040u32, 0x50607080])
                .with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "sphere",
            &a::Ellipsoids3D::from_half_sizes([[1., 2., 3.]]).with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "cylinder",
            &a::Cylinders3D::from_lengths_and_radii([4.], [2.])
                .with_centers([[1., 2., 3.]])
                .with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "cylinder",
            &AnyValues::default().with_component::<c::Text>(
                crate::ros::marker_geometry::MARKER_COMPONENT,
                [r#"{"source":"rerun-xr-lens","cylinder_radii":[2,3]}"#],
            ),
        )?;
        rec.set_time_sequence("frame", 1);
        rec.log("cylinder", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let (_, recording) = hub
            .recordings
            .iter()
            .find(|(id, _)| id.is_recording())
            .unwrap();
        let timeline = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == "frame")
            .unwrap();
        let query = re_chunk_store::LatestAtQuery::new(timeline, 0);
        let identity = crate::ros::tf::identity();
        let boxes = extract_solid(
            &recording.db,
            &query,
            &"boxes".into(),
            &identity,
            "rerun.archetypes.Boxes3D",
        )?
        .unwrap();
        assert_eq!(boxes.instances.instances.len(), 2);
        assert_eq!(boxes.instances.instances[0].pose.position, [2., 3., 4.]);
        assert_eq!(boxes.instances.instances[1].pose.scale, [4., 5., 6.]);
        assert_eq!(boxes.instances.instances[0].rgba, [16, 32, 48, 64]);
        let sphere = extract_solid(
            &recording.db,
            &query,
            &"sphere".into(),
            &identity,
            "rerun.archetypes.Ellipsoids3D",
        )?
        .unwrap();
        assert_eq!(sphere.instances.primitive, Primitive::Ellipsoid);
        assert_eq!(sphere.instances.instances[0].pose.scale, [1., 2., 3.]);
        let cylinder = extract_solid(
            &recording.db,
            &query,
            &"cylinder".into(),
            &identity,
            "rerun.archetypes.Cylinders3D",
        )?
        .unwrap();
        assert_eq!(cylinder.instances.instances[0].pose.position, [1., 2., 1.]);
        assert_eq!(cylinder.instances.instances[0].pose.scale, [2., 3., 4.]);
        let cleared = re_chunk_store::LatestAtQuery::new(timeline, 1);
        assert!(
            extract_solid(
                &recording.db,
                &cleared,
                &"cylinder".into(),
                &identity,
                "rerun.archetypes.Cylinders3D"
            )?
            .is_none()
        );
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn small_authored_shear_is_not_silently_decomposed_to_trs() -> Result<()> {
        let affine = [1., 0., 0., 0.0000005, 1., 0., 0., 0., 1., 0., 0., 0.];
        assert!(matches!(
            build(Primitive::Box, affine, [255; 4])?,
            Solid::Mesh(_)
        ));
        Ok(())
    }
    #[test]
    fn instances_preserve_reflection_rotation_scale_opacity_and_translation() {
        let Solid::Instance(i) = build(
            Primitive::Ellipsoid,
            [0., -2., 0., -3., 0., 0., 0., 0., 4., 10., 20., 30.],
            [1, 2, 3, 64],
        )
        .unwrap() else {
            panic!("orthogonal primitive was not instanced")
        };
        assert_eq!(i.pose.position, [10., 20., 30.]);
        assert_eq!(i.pose.scale, [-2., 3., 4.]);
        assert_eq!(i.rgba, [1, 2, 3, 64]);
        i.pose.validate().unwrap();
        let q = i.pose.quaternion;
        assert!((q[2].abs() - std::f32::consts::FRAC_1_SQRT_2).abs() < 1e-6);
    }
    #[test]
    fn shear_and_zero_axes_bake_exact_geometry_without_inventing_pose() {
        let affine = [2., 0., 0., 1., 3., 0., 0., 0., 4., 10., 20., 30.];
        let Solid::Mesh(mesh) = build(Primitive::Box, affine, [255; 4]).unwrap() else {
            panic!("shear cannot use TRS")
        };
        assert_eq!(mesh.positions[0], [7., 17., 26.]);
        assert_eq!(mesh.positions[7], [13., 23., 34.]);
        assert_eq!(mesh.indices.len(), 36);
        let Solid::Mesh(mesh) = build(Primitive::Ellipsoid, [0.; 12], [255; 4]).unwrap() else {
            panic!("singular should bake")
        };
        assert!(mesh.positions.iter().all(|p| *p == [0.; 3]));
        assert!(build(Primitive::Cylinder, [f64::NAN; 12], [255; 4]).is_err());
    }
}
