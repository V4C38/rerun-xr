//! Pinned proc-mesh joining: max cardinality, repeated LAST values, no Cartesian product.
use crate::{
    pose_options::{Affine, GeometryOptions, IDENTITY, compose},
    primitive_geometry::{Solid, build},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use rerun_xr_protocol::{
    capsules::{CapsuleInstance, Capsules},
    instances::{Instances, Primitive},
    lines::LineTile,
    meshes::MeshTile,
};
#[derive(Default)]
pub struct PosedSolids {
    pub wires: Vec<LineTile>,
    pub instances: Vec<Instances>,
    pub capsules: Capsules,
    pub mesh: Option<MeshTile>,
    pub source_count: usize,
    pub delivered_count: usize,
    pub reason: Option<String>,
    pub bounds_min: Option<[f32; 3]>,
    pub bounds_max: Option<[f32; 3]>,
    pub label_anchors: Vec<[f32; 3]>,
}
fn last<T>(values: &[T], index: usize) -> Option<&T> {
    values.get(index).or_else(|| values.last())
}
fn merge(target: &mut Option<MeshTile>, mesh: MeshTile) -> Result<()> {
    let target = target.get_or_insert_with(MeshTile::default);
    let offset = u32::try_from(target.positions.len())?;
    target.colours.extend(mesh.colours);
    target.positions.extend(mesh.positions);
    target
        .indices
        .extend(mesh.indices.into_iter().map(|i| i + offset));
    Ok(())
}
fn mesh_admit(target: &mut PosedSolids, mesh: MeshTile, quota: usize) -> Result<()> {
    if quota == 0 {
        return Err(rerun_xr_scene::MeshBudgetError {
            requested_triangles: 0,
            retained_triangles: 1,
        }
        .into());
    }
    let mesh = if mesh.indices.len() / 3 > quota {
        rerun_xr_scene::simplify_mesh(&mesh, quota)?
    } else {
        mesh
    };
    merge(&mut target.mesh, mesh)
}
fn add(target: &mut PosedSolids, kind: Primitive, value: Solid, quota: usize) -> Result<()> {
    match value {
        Solid::Instance(value) => {
            if let Some(batch) = target.instances.iter_mut().find(|b| b.primitive == kind) {
                batch.instances.push(value);
            } else {
                target.instances.push(Instances {
                    world_arrow: false,
                    primitive: kind,
                    screen_space: false,
                    instances: vec![value],
                });
            }
        }
        Solid::Mesh(mesh) => mesh_admit(target, mesh, quota)?,
    }
    Ok(())
}
fn clean(value: f32) -> f64 {
    if value.is_finite() && value > 0. {
        f64::from(value)
    } else {
        0.
    }
}
/// Mesh fallback uses the SAME normalized ratio as the negotiated GPU path.
fn capsule_mesh(world: &Affine, radius: f64, ratio: f64, rgba: [u8; 4]) -> Result<MeshTile> {
    let mut mesh = MeshTile::default();
    const N: u32 = 24;
    const H: u32 = 8;
    // Duplicate equators give an exact straight body and independently spherical caps.
    for hemisphere in 0..2 {
        for ring in 0..=H {
            let angle = (ring as f64 / H as f64) * std::f64::consts::FRAC_PI_2;
            let (r, z) = if hemisphere == 0 {
                (angle.sin(), -angle.cos())
            } else {
                (angle.cos(), ratio + angle.sin())
            };
            for segment in 0..N {
                let a = segment as f64 / N as f64 * std::f64::consts::TAU;
                let p = [r * a.cos() * radius, r * a.sin() * radius, z * radius];
                let p = std::array::from_fn(|row| {
                    world[row] * p[0]
                        + world[3 + row] * p[1]
                        + world[6 + row] * p[2]
                        + world[9 + row]
                });
                ensure!(
                    p.iter()
                        .all(|v: &f64| v.is_finite() && v.abs() <= f32::MAX as f64),
                    "Capsule bounds exceed render precision"
                );
                mesh.positions.push(p.map(|v| v as f32));
                mesh.colours.push(rgba);
            }
        }
    }
    let rings = 2 * (H + 1);
    for ring in 0..rings - 1 {
        for s in 0..N {
            let a = ring * N + s;
            let b = ring * N + (s + 1) % N;
            let c = (ring + 1) * N + (s + 1) % N;
            let d = (ring + 1) * N + s;
            mesh.indices.extend([a, b, c, a, c, d]);
        }
    }
    mesh.encode()?;
    Ok(mesh)
}
fn record_bounds(
    out: &mut PosedSolids,
    world: &Affine,
    min: [f64; 3],
    max: [f64; 3],
) -> Result<()> {
    for corner in 0..8 {
        let p = std::array::from_fn::<_, 3, _>(|a| {
            if corner & (1 << a) == 0 {
                min[a]
            } else {
                max[a]
            }
        });
        let world = std::array::from_fn::<_, 3, _>(|r| {
            world[r] * p[0] + world[3 + r] * p[1] + world[6 + r] * p[2] + world[9 + r]
        });
        ensure!(
            world
                .iter()
                .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
            "Primitive bounds exceed render precision"
        );
        let p = world.map(|v| v as f32);
        let lo = out.bounds_min.get_or_insert(p);
        let hi = out.bounds_max.get_or_insert(p);
        for a in 0..3 {
            lo[a] = lo[a].min(p[a]);
            hi[a] = hi[a].max(p[a]);
        }
    }
    Ok(())
}
#[allow(clippy::too_many_arguments)]
fn append_wires(
    out: &mut PosedSolids,
    styles: &mut std::collections::BTreeMap<(u32, bool), usize>,
    template: &crate::posed_wires::Template,
    matrix: &Affine,
    ratio: f32,
    rgba: [u8; 4],
    radius: f32,
    screen: bool,
) -> Result<()> {
    let next = out.wires.len();
    let index = *styles.entry((radius.to_bits(), screen)).or_insert_with(|| {
        out.wires.push(LineTile {
            radii: (radius == 0.).then(|| rerun_xr_protocol::lines::LineRadii::Strips(vec![])),
            strips: vec![],
            colours: vec![],
            radius: if radius == 0. { 1. } else { radius },
            screen_space: screen && radius != 0.,
        });
        next
    });
    let tile = &mut out.wires[index];
    for strip in &template.strips {
        let mut points = Vec::with_capacity(strip.len());
        for vertex in strip {
            let mut p = vertex.position;
            if vertex.top {
                p[2] += ratio;
            }
            let world = std::array::from_fn::<_, 3, _>(|a| {
                matrix[a] * f64::from(p[0])
                    + matrix[3 + a] * f64::from(p[1])
                    + matrix[6 + a] * f64::from(p[2])
                    + matrix[9 + a]
            });
            ensure!(
                world
                    .iter()
                    .all(|v| v.is_finite() && v.abs() <= f64::from(f32::MAX)),
                "Primitive wire exceeds render precision"
            );
            points.push(world.map(|v| v as f32));
        }
        tile.strips.push(points);
        tile.colours.push(rgba);
        if let Some(rerun_xr_protocol::lines::LineRadii::Strips(values)) = &mut tile.radii {
            values.push(if screen { -radius } else { radius });
        }
    }
    Ok(())
}
/// All geometry remains under the current W. Per-archetype translation, axis-angle,
/// quaternion and dimensions follow W * pose[i] * center[i] * axis[i] * quat[i] * size[i].
#[cfg(test)]
pub fn extract(
    db: &EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
    world: &Affine,
    archetype: &str,
    options: &GeometryOptions,
) -> Result<Option<PosedSolids>> {
    extract_impl(db, query, query, path, world, archetype, options, false)
}
/// Geometry epochs and current annotation inheritance have independent clocks.
#[allow(clippy::too_many_arguments)]
pub fn extract_styled(
    db: &EntityDb,
    query: &LatestAtQuery,
    styles: &LatestAtQuery,
    path: &EntityPath,
    world: &Affine,
    archetype: &str,
    options: &GeometryOptions,
) -> Result<Option<PosedSolids>> {
    extract_impl(db, query, styles, path, world, archetype, options, false)
}
pub fn bounds(
    db: &EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
    world: &Affine,
    archetype: &str,
    options: &GeometryOptions,
) -> Result<Option<PosedSolids>> {
    extract_impl(db, query, query, path, world, archetype, options, true)
}
#[allow(clippy::too_many_arguments)]
fn extract_impl(
    db: &EntityDb,
    query: &LatestAtQuery,
    styles: &LatestAtQuery,
    path: &EntityPath,
    world: &Affine,
    archetype: &str,
    options: &GeometryOptions,
    bounds_only: bool,
) -> Result<Option<PosedSolids>> {
    let (kind, sizes, lengths, radii, centers, axes, quats, colors, fill, classes) = match archetype
    {
        "rerun.archetypes.Boxes3D" => (
            Primitive::Box,
            Some(a::Boxes3D::descriptor_half_sizes().component),
            None,
            None,
            a::Boxes3D::descriptor_centers().component,
            a::Boxes3D::descriptor_rotation_axis_angles().component,
            a::Boxes3D::descriptor_quaternions().component,
            a::Boxes3D::descriptor_colors().component,
            a::Boxes3D::descriptor_fill_mode().component,
            a::Boxes3D::descriptor_class_ids().component,
        ),
        "rerun.archetypes.Ellipsoids3D" => (
            Primitive::Ellipsoid,
            Some(a::Ellipsoids3D::descriptor_half_sizes().component),
            None,
            None,
            a::Ellipsoids3D::descriptor_centers().component,
            a::Ellipsoids3D::descriptor_rotation_axis_angles().component,
            a::Ellipsoids3D::descriptor_quaternions().component,
            a::Ellipsoids3D::descriptor_colors().component,
            a::Ellipsoids3D::descriptor_fill_mode().component,
            a::Ellipsoids3D::descriptor_class_ids().component,
        ),
        "rerun.archetypes.Cylinders3D" => (
            Primitive::Cylinder,
            None,
            Some(a::Cylinders3D::descriptor_lengths().component),
            Some(a::Cylinders3D::descriptor_radii().component),
            a::Cylinders3D::descriptor_centers().component,
            a::Cylinders3D::descriptor_rotation_axis_angles().component,
            a::Cylinders3D::descriptor_quaternions().component,
            a::Cylinders3D::descriptor_colors().component,
            a::Cylinders3D::descriptor_fill_mode().component,
            a::Cylinders3D::descriptor_class_ids().component,
        ),
        "rerun.archetypes.Capsules3D" => (
            Primitive::Capsule,
            None,
            Some(a::Capsules3D::descriptor_lengths().component),
            Some(a::Capsules3D::descriptor_radii().component),
            a::Capsules3D::descriptor_translations().component,
            a::Capsules3D::descriptor_rotation_axis_angles().component,
            a::Capsules3D::descriptor_quaternions().component,
            a::Capsules3D::descriptor_colors().component,
            a::Capsules3D::descriptor_fill_mode().component,
            a::Capsules3D::descriptor_class_ids().component,
        ),
        _ => return Ok(None),
    };
    let stroke = match kind {
        Primitive::Box => a::Boxes3D::descriptor_radii().component,
        Primitive::Ellipsoid => a::Ellipsoids3D::descriptor_line_radii().component,
        Primitive::Cylinder => a::Cylinders3D::descriptor_line_radii().component,
        Primitive::Capsule => a::Capsules3D::descriptor_line_radii().component,
        _ => unreachable!(),
    };
    let mut components = vec![centers, axes, quats, colors, fill, classes, stroke];
    components.extend([sizes, lengths, radii].into_iter().flatten());
    let latest = db.latest_at(query, path, components);
    let fill = latest
        .component_batch::<c::FillMode>(fill)
        .and_then(|v| v.first().copied())
        .unwrap_or_default();
    let wire_template = (!bounds_only && fill.has_wireframe())
        .then(|| crate::posed_wires::Template::new(kind, fill));
    let stroke_radii = latest
        .component_batch::<c::Radius>(stroke)
        .unwrap_or_default();
    let mut wire_styles = std::collections::BTreeMap::new();
    let sizes = sizes
        .and_then(|id| latest.component_batch::<c::HalfSize3D>(id))
        .unwrap_or_default();
    let lengths = lengths
        .and_then(|id| latest.component_batch::<c::Length>(id))
        .unwrap_or_default();
    let radii = radii
        .and_then(|id| latest.component_batch::<c::Radius>(id))
        .unwrap_or_default();
    let shape_count = if matches!(kind, Primitive::Capsule | Primitive::Cylinder) {
        lengths.len().max(radii.len())
    } else {
        sizes.len()
    };
    if shape_count == 0 {
        return Ok(None);
    }
    let centers = latest
        .component_batch::<c::Translation3D>(centers)
        .unwrap_or_default();
    let axes = latest
        .component_batch::<c::RotationAxisAngle>(axes)
        .unwrap_or_default();
    let quats = latest
        .component_batch::<c::RotationQuat>(quats)
        .unwrap_or_default();
    let colors = latest
        .component_batch::<c::Color>(colors)
        .unwrap_or_default();
    let classes = latest
        .component_batch::<c::ClassId>(classes)
        .unwrap_or_default();
    let annotations = crate::annotations::inherited(db, styles, path);
    let marker = crate::ros::cards::provenance(db, query, path);
    let cylinder_radii = marker
        .as_ref()
        .and_then(|v| v["cylinder_radii"].as_array())
        .filter(|v| v.len() == 2)
        .and_then(|v| Some([v[0].as_f64()?, v[1].as_f64()?]));

    let poses = options.instances(&path.to_string());
    let source_count = [
        shape_count,
        centers.len(),
        axes.len(),
        quats.len(),
        poses.len(),
    ]
    .into_iter()
    .max()
    .unwrap();
    ensure!(
        source_count <= 1_000_000,
        "Primitive source exceeds admission"
    );
    let wire_limit = wire_template.as_ref().map_or(usize::MAX, |template| {
        (16 * 1024 * 1024 - 20) / (template.bytes + 20)
    });
    ensure!(
        wire_limit > 0,
        "Wire budget cannot retain one complete primitive"
    );
    let keep = source_count.min(options.max_instances).min(wire_limit);
    let mut out = PosedSolids {
        source_count,
        delivered_count: keep,
        ..Default::default()
    };
    if keep < source_count {
        out.reason = Some(format!(
            "Primitive instances reduced from {source_count} to first {keep} by instance/wire residency admission"
        ));
    }
    let mesh_quota = options.max_mesh_triangles / keep.max(1);
    for i in 0..keep {
        let mut local = IDENTITY;
        if let Some(center) = last(&centers, i) {
            local[9..].copy_from_slice(&center.0.0.map(f64::from));
        }
        // Both axis-angle and quaternion are meaningful and compose in this order upstream.
        if let Some(axis) = last(&axes, i) {
            let angle = f64::from(axis.0.angle.radians);
            let axis = glam::DVec3::from_array(axis.0.axis.0.map(f64::from));
            ensure!(
                angle.is_finite() && axis.is_finite(),
                "Invalid primitive axis angle"
            );
            if angle != 0. {
                let axis = axis
                    .try_normalize()
                    .context("Zero primitive rotation axis")?;
                local = compose(
                    &local,
                    &glam::DAffine3::from_quat(glam::DQuat::from_axis_angle(axis, angle))
                        .to_cols_array(),
                );
            }
        }
        if let Some(q) = last(&quats, i) {
            let q = glam::DQuat::from_array(q.0.xyzw().map(f64::from));
            ensure!(
                q.is_finite() && q.length_squared() > 0.,
                "Invalid primitive quaternion"
            );
            local = compose(
                &local,
                &glam::DAffine3::from_quat(q.normalize()).to_cols_array(),
            );
        }
        local = compose(&compose(world, last(poses, i).unwrap()), &local);
        ensure!(
            local[9..]
                .iter()
                .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
            "Primitive anchor exceeds render precision"
        );
        out.label_anchors
            .push([local[9] as f32, local[10] as f32, local[11] as f32]);

        let class = last(&classes, i).map(|v| v.0.0);
        let info =
            class.and_then(|class| crate::annotations::info(annotations.as_ref(), class, None));
        let wire_rgba = last(&colors, i)
            .map(|v| v.0.0.to_be_bytes())
            .or_else(|| info.and_then(|v| v.color).map(|v| v.0.to_be_bytes()))
            .or_else(|| info.map(|v| crate::annotations::auto_color(v.id)))
            .or_else(|| class.map(crate::annotations::auto_color))
            .unwrap_or_else(|| crate::annotations::entity_color(path));
        let mut rgba = wire_rgba;
        if fill == c::FillMode::TransparentFillMajorWireframe {
            rgba[3] /= 4;
        }
        let (stroke, screen) = if let Some(value) = last(&stroke_radii, i) {
            if let Some(v) = value.scene_units() {
                (v, false)
            } else {
                (
                    value
                        .ui_points()
                        .context("Invalid primitive stroke radius")?,
                    true,
                )
            }
        } else {
            (0.5, true)
        };
        ensure!(
            stroke.is_finite() && stroke >= 0.,
            "Invalid primitive stroke radius"
        );
        if kind == Primitive::Capsule {
            let radius = clean(last(&radii, i).copied().unwrap_or_default().0.0);
            if radius == 0. {
                continue;
            }
            // Reproduce pinned f32 clean/divide/round semantics, not f64 re-evaluation.
            let raw_length = last(&lengths, i).copied().unwrap_or_default().0.0;
            let raw_ratio = raw_length / (radius as f32);
            let ratio = clean(raw_ratio);
            let ratio = ((ratio as f32 * 16.).round() / 16.) as f64;
            ensure!(
                ratio.is_finite(),
                "Capsule displayed ratio exceeds render precision"
            );
            record_bounds(
                &mut out,
                &local,
                [-radius, -radius, -radius],
                [radius, radius, radius * (ratio + 1.)],
            )?;
            if bounds_only {
                continue;
            }
            let scaled = compose(
                &local,
                &[radius, 0., 0., 0., radius, 0., 0., 0., radius, 0., 0., 0.],
            );
            if let Some(template) = &wire_template {
                append_wires(
                    &mut out,
                    &mut wire_styles,
                    template,
                    &scaled,
                    ratio as f32,
                    wire_rgba,
                    stroke,
                    screen,
                )?;
            }
            if !fill.has_solid() {
                continue;
            }
            if options.capsule_dimensions
                && ratio <= f32::MAX as f64
                && let Solid::Instance(value) = build(Primitive::Box, scaled, rgba)?
            {
                out.capsules.0.push(CapsuleInstance {
                    pose: value.pose,
                    rgba,
                    length_ratio: ratio as f32,
                });
                continue;
            }
            mesh_admit(
                &mut out,
                capsule_mesh(&local, radius, ratio, rgba)?,
                mesh_quota,
            )?;
            continue;
        }
        let scale = if kind == Primitive::Cylinder {
            let length = f64::from(last(&lengths, i).copied().unwrap_or_default().0.0);
            ensure!(length.is_finite(), "Nonfinite cylinder length");
            let radius = clean(last(&radii, i).copied().unwrap_or_default().0.0);
            for row in 0..3 {
                local[9 + row] -= local[6 + row] * length * 0.5;
            }
            let radii = cylinder_radii.unwrap_or([radius; 2]);
            ensure!(
                radii.iter().all(|r| r.is_finite()),
                "Nonfinite cylinder radius"
            );
            [radii[0], radii[1], length]
        } else {
            last(&sizes, i).unwrap().0.0.map(f64::from)
        };
        let scale = [
            scale[0], 0., 0., 0., scale[1], 0., 0., 0., scale[2], 0., 0., 0.,
        ];
        let scaled = compose(&local, &scale);
        record_bounds(
            &mut out,
            &scaled,
            if kind == Primitive::Cylinder {
                [-1., -1., 0.]
            } else {
                [-1.; 3]
            },
            [1.; 3],
        )?;
        if bounds_only {
            continue;
        }
        if let Some(template) = &wire_template {
            append_wires(
                &mut out,
                &mut wire_styles,
                template,
                &scaled,
                0.,
                wire_rgba,
                stroke,
                screen,
            )?;
        }
        if fill.has_solid() {
            add(&mut out, kind, build(kind, scaled, rgba)?, mesh_quota)?;
        }
    }
    Ok(Some(out))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn procedural_world_stroke_is_root_units_while_geometry_uses_full_nonuniform_pose() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("pinned_procedural_wire_radius").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "box",
            &a::Boxes3D::from_half_sizes([[1.; 3]])
                .with_centers([[0.; 3], [1., 0., 0.]])
                .with_fill_mode(c::FillMode::MajorWireframe)
                .with_radii([
                    c::Radius::new_scene_units(0.2),
                    c::Radius::new_ui_points(2.),
                ]),
        )?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let record = &hub
            .recordings
            .iter()
            .find(|(store, _)| store.is_recording())
            .unwrap()
            .1;
        let timeline = record
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == "frame")
            .unwrap();
        let query = LatestAtQuery::new(timeline, 0);
        let world = [2., 0., 0., 0., 3., 0., 0., 0., 4., 10., 0., 0.];
        let local = [5., 0., 0., 0., 6., 0., 0., 0., 7., 0., 0., 0.];
        let mut options = GeometryOptions {
            canonical_meshes: true,
            ..Default::default()
        };
        options.poses.insert("/box".into(), vec![local]);
        let batch = extract(
            &record.db,
            &query,
            &EntityPath::from("box"),
            &world,
            "rerun.archetypes.Boxes3D",
            &options,
        )?
        .unwrap();
        assert_eq!(batch.wires.len(), 2);
        // Pinned proc_mesh_vis bakes transformed positions and leaves the line
        // batch's world_from_obj=IDENTITY; recorded scene radius is not scaled.
        let world_stroke = batch.wires.iter().find(|wire| !wire.screen_space).unwrap();
        assert_eq!(world_stroke.radius, 0.2);
        assert_eq!(world_stroke.strips[0][0], [0., -18., -28.]);
        assert_eq!(
            batch
                .wires
                .iter()
                .find(|wire| wire.screen_space)
                .unwrap()
                .radius,
            2.
        );
        Ok(())
    }
    #[test]
    fn every_primitive_keeps_wire_only_and_default_transparent_fill_under_zip_poses() -> Result<()>
    {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("primitive_fill_mode_pose_fixture").memory()?;
        rec.set_time_sequence("frame", 0);
        let colors = [0x10203080u32, 0x405060ff];
        for (name, fill) in [
            ("default", c::FillMode::TransparentFillMajorWireframe),
            ("wire", c::FillMode::MajorWireframe),
            ("dense", c::FillMode::DenseWireframe),
        ] {
            rec.log(
                format!("{name}/box"),
                &a::Boxes3D::from_half_sizes([[1., 2., 3.]])
                    .with_centers([[0., 0., 0.], [0., 1., 0.]])
                    .with_colors(colors)
                    .with_fill_mode(fill),
            )?;
            rec.log(
                format!("{name}/ellipsoid"),
                &a::Ellipsoids3D::from_half_sizes([[1., 2., 3.]])
                    .with_centers([[0., 0., 0.], [0., 1., 0.]])
                    .with_colors(colors)
                    .with_fill_mode(fill),
            )?;
            rec.log(
                format!("{name}/cylinder"),
                &a::Cylinders3D::from_lengths_and_radii([2.], [0.5])
                    .with_centers([[0., 0., 0.], [0., 1., 0.]])
                    .with_colors(colors)
                    .with_fill_mode(fill),
            )?;
            rec.log(
                format!("{name}/capsule"),
                &a::Capsules3D::from_lengths_and_radii([2.], [0.5])
                    .with_translations([[0., 0., 0.], [0., 1., 0.]])
                    .with_colors(colors)
                    .with_fill_mode(fill),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let record = &hub
            .recordings
            .iter()
            .find(|(store, _)| store.to_string() == id)
            .unwrap()
            .1;
        let timeline = record
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == "frame")
            .unwrap();
        let query = LatestAtQuery::new(timeline, 0);
        let world = [1., 0., 0., 0.5, 1., 0., 0., 0., 1., 10., 0., 0.];
        let mut options = GeometryOptions {
            canonical_meshes: true,
            capsule_dimensions: true,
            ..Default::default()
        };
        let mut shifted = IDENTITY;
        shifted[9] = 100.;
        for style in ["default", "wire", "dense"] {
            for (name, kind) in [
                ("box", "Boxes3D"),
                ("ellipsoid", "Ellipsoids3D"),
                ("cylinder", "Cylinders3D"),
                ("capsule", "Capsules3D"),
            ] {
                let path = EntityPath::from(format!("{style}/{name}"));
                options
                    .poses
                    .insert(path.to_string(), vec![IDENTITY, shifted]);
                let batch = extract(
                    &record.db,
                    &query,
                    &path,
                    &world,
                    &format!("rerun.archetypes.{kind}"),
                    &options,
                )?
                .unwrap();
                assert_eq!((batch.source_count, batch.delivered_count), (2, 2));
                assert!(!batch.wires.is_empty(), "{style}/{name}");
                let wire = &batch.wires[0];
                wire.encode()?;
                assert!(wire.screen_space);
                assert_eq!(wire.radius, 0.5);
                assert!(
                    wire.colours.contains(&[16, 32, 48, 128])
                        && wire.colours.contains(&[64, 80, 96, 255])
                );
                let points = wire.strips.iter().flatten().collect::<Vec<_>>();
                assert!(
                    points.iter().any(|p| p[0] < 20.) && points.iter().any(|p| p[0] > 100.),
                    "zip placement lost {style}/{name}"
                );
                if style == "default" {
                    assert!(batch.mesh.is_some(), "shear must use exact filled MESH");
                    assert!(
                        batch
                            .mesh
                            .as_ref()
                            .unwrap()
                            .colours
                            .iter()
                            .all(|c| c[3] == 32 || c[3] == 63)
                    );
                } else {
                    assert!(
                        batch.mesh.is_none()
                            && batch.instances.is_empty()
                            && batch.capsules.0.is_empty(),
                        "wire-only emitted a solid"
                    );
                }
                if name == "box" {
                    assert_eq!(wire.strips.len(), 24);
                }
            }
        }
        Ok(())
    }
    #[test]
    fn source_zip_clamps_last_components_and_capsule_dimensions_are_optional() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("posed_shapes_join").memory()?;
        rec.log_static("world", &a::Transform3D::from_translation([10., 0., 0.]))?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "world/boxes",
            &a::Boxes3D::from_half_sizes([[1., 2., 3.], [4., 5., 6.]])
                .with_centers([[1., 0., 0.], [2., 0., 0.], [3., 0., 0.]])
                .with_colors([0xff0000ff_u32, 0x00ff00ff])
                .with_fill_mode(c::FillMode::Solid),
        )?;
        rec.log(
            "world/capsules",
            &a::Capsules3D::from_lengths_and_radii([1., 2.], [0.25])
                .with_fill_mode(c::FillMode::Solid),
        )?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for msg in storage.take() {
            hub.ingest(&msg)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|c| c.recording)
            .unwrap()
            .store_id;
        let mut options = GeometryOptions {
            canonical_meshes: true,
            capsule_dimensions: true,
            ..Default::default()
        };
        let mut p = IDENTITY;
        p[9] = 10.;
        let mut q = IDENTITY;
        q[9] = 20.;
        options.poses.insert("/world/boxes".into(), vec![p, q]);
        options.poses.insert("/world/capsules".into(), vec![p, q]);
        let output =
            hub.auxiliary_at_with_options(&id, "frame", 0, &Default::default(), 10, 2, &options)?;
        let boxes = output
            .iter()
            .find(|e| e.path == "/world/boxes" && !e.instances.is_empty())
            .unwrap();
        let instances = &boxes.instances[0].instances;
        assert_eq!(instances.len(), 3); // max3, NEVER2×3
        assert_eq!(
            instances
                .iter()
                .map(|i| i.pose.position[0])
                .collect::<Vec<_>>(),
            [21., 32., 33.]
        );
        assert_eq!(instances[2].pose.scale, [4., 5., 6.]);
        assert_eq!(instances[2].rgba, [0, 255, 0, 255]);
        let capsules = output.iter().find_map(|e| e.capsules.as_ref()).unwrap();
        assert_eq!(
            capsules
                .0
                .iter()
                .map(|i| i.length_ratio)
                .collect::<Vec<_>>(),
            [4., 8.]
        );
        assert_eq!(capsules.0[0].pose.scale, [0.25; 3]);
        options.capsule_dimensions = false;
        let fallback =
            hub.auxiliary_at_with_options(&id, "frame", 0, &Default::default(), 10, 2, &options)?;
        assert!(fallback.iter().all(|e| e.capsules.is_none()));
        assert!(
            fallback
                .iter()
                .any(|e| e.path == "/world/capsules" && e.mesh.is_some())
        );
        options.poses.insert("/world/boxes".into(), vec![]);
        let cleared =
            hub.auxiliary_at_with_options(&id, "frame", 0, &Default::default(), 10, 2, &options)?;
        let boxes = cleared
            .iter()
            .find(|e| e.path == "/world/boxes" && !e.instances.is_empty())
            .unwrap();
        assert_eq!(
            boxes.instances[0]
                .instances
                .iter()
                .map(|i| i.pose.position[0])
                .collect::<Vec<_>>(),
            [11., 12., 13.]
        );
        options.max_instances = 1;
        let limited =
            hub.auxiliary_at_with_options(&id, "frame", 0, &Default::default(), 10, 2, &options)?;
        let boxes = limited
            .iter()
            .find(|e| e.path == "/world/boxes" && !e.instances.is_empty())
            .unwrap();
        assert_eq!(boxes.instances[0].instances.len(), 1);
        assert!(boxes.reason.as_ref().unwrap().contains("first 1"));
        Ok(())
    }
    #[test]
    fn capsule_mesh_has_exact_equators_and_finite_singular_bounds() -> Result<()> {
        let world = [0., 0., 0., 0.5, 2., 0., 0., 0., 3., 10., 20., 30.];
        let mesh = capsule_mesh(&world, 0.25, 8., [255, 0, 0, 128])?;
        let min = std::array::from_fn::<_, 3, _>(|a| {
            mesh.positions
                .iter()
                .map(|p| p[a])
                .fold(f32::INFINITY, f32::min)
        });
        let max = std::array::from_fn::<_, 3, _>(|a| {
            mesh.positions
                .iter()
                .map(|p| p[a])
                .fold(f32::NEG_INFINITY, f32::max)
        });
        assert_eq!(min, [9.875, 19.5, 29.25]);
        assert_eq!(max, [10.125, 20.5, 36.75]);
        assert!(mesh.positions.iter().any(|p| p[2] == 30.));
        assert!(mesh.positions.iter().any(|p| p[2] == 36.));
        mesh.encode()?;
        Ok(())
    }
}
