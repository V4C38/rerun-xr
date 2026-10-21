//! CPU wire templates match pinned Rerun proc_mesh.rs (da3164f), MIT/Apache-2.0.
//! Subdivision, octahedral slerp, cap clipping and major/dense topology are retained.
use glam::{Vec3, Vec3A};
use hexasphere::{BaseShape, Subdivided};
use re_sdk_types::components::FillMode;
use rerun_xr_protocol::instances::Primitive;
pub struct Vertex {
    pub position: [f32; 3],
    pub top: bool,
}
pub struct Template {
    pub strips: Vec<Vec<Vertex>>,
    pub bytes: usize,
}
impl Template {
    pub fn new(kind: Primitive, fill: FillMode) -> Self {
        let axes_only = fill.axes_only();
        let subdivisions = match (kind, fill) {
            (Primitive::Ellipsoid, FillMode::DenseWireframe) => 2,
            (Primitive::Ellipsoid, FillMode::MajorWireframe) => 12,
            (Primitive::Ellipsoid, _) => 6,
            (_, FillMode::DenseWireframe) => 3,
            (_, FillMode::MajorWireframe) => 10,
            _ => 4,
        };
        let strips = match kind {
            Primitive::Box => {
                let p: Vec<Vec3> = (0..8)
                    .map(|i| {
                        Vec3::new(
                            if i & 1 == 0 { -1. } else { 1. },
                            if i & 2 == 0 { -1. } else { 1. },
                            if i & 4 == 0 { -1. } else { 1. },
                        )
                    })
                    .collect();
                [
                    [0, 1],
                    [2, 3],
                    [4, 5],
                    [6, 7],
                    [0, 2],
                    [1, 3],
                    [4, 6],
                    [5, 7],
                    [0, 4],
                    [1, 5],
                    [2, 6],
                    [3, 7],
                ]
                .into_iter()
                .map(|edge| vec![p[edge[0]], p[edge[1]]])
                .collect()
            }
            Primitive::Ellipsoid => sphere(subdivisions, axes_only),
            Primitive::Capsule => capsule_wireframe_lines(1., subdivisions, axes_only),
            Primitive::Cylinder => {
                let n = (subdivisions + 1) * 4;
                let mut strips = vec![];
                for z in [0., 1.] {
                    strips.push(
                        (0..=n)
                            .map(|i| {
                                let theta = (i % n) as f32 * std::f32::consts::TAU / n as f32;
                                Vec3::new(theta.cos(), theta.sin(), z)
                            })
                            .collect(),
                    );
                }
                let spokes = if axes_only { 6 } else { n };
                for i in 0..spokes {
                    let a = i as f32 * std::f32::consts::TAU / spokes as f32;
                    let xy = Vec3::new(a.cos(), a.sin(), 0.);
                    strips.push(vec![xy, xy.with_z(1.)]);
                    if !axes_only {
                        strips.push(vec![xy, Vec3::ZERO]);
                        strips.push(vec![xy.with_z(1.), Vec3::Z]);
                    }
                }
                strips
            }
            Primitive::Cone => unreachable!("Cone is not an SDK solid archetype"),
        };
        let strips: Vec<Vec<Vertex>> = strips
            .into_iter()
            .filter(|s| s.len() >= 2)
            .map(|s| {
                s.into_iter()
                    .map(|p| {
                        let top = kind == Primitive::Capsule && p.z >= 1.;
                        let mut position = p.to_array();
                        if top {
                            position[2] -= 1.;
                        }
                        Vertex { position, top }
                    })
                    .collect()
            })
            .collect();
        let bytes = strips.iter().map(|s| 8 + s.len() * 12).sum();
        Self { strips, bytes }
    }
}
fn sphere(subdivisions: usize, axes_only: bool) -> Vec<Vec<Vec3>> {
    let subdiv: Subdivided<(), OctahedronBase> = Subdivided::new(subdivisions, |_| ());
    let mut indices = vec![];
    if axes_only {
        subdiv.get_major_edges_line_indices(&mut indices, 1, |v| v.push(0));
    } else {
        indices = subdiv.get_all_line_indices(1, |v| v.push(0));
    }
    let points = subdiv.raw_points();
    indices
        .split(|&i| i == 0)
        .filter(|s| s.len() >= 2)
        .map(|s| s.iter().map(|&i| points[i as usize - 1].into()).collect())
        .collect()
}
fn capsule_wireframe_lines(length: f32, subdiv: usize, axes_only: bool) -> Vec<Vec<Vec3>> {
    let mut line_strips = Vec::new();

    let n = ((subdiv + 1) * 4).max(3);
    let delta = std::f32::consts::TAU / n as f32;

    let z_top = length;
    let z_bot = 0.0;

    let mut top_loop = Vec::with_capacity(n + 1);
    let mut bottom_loop = Vec::with_capacity(n + 1);
    for i in 0..=n {
        let theta = i as f32 * delta;

        // add top/bottom rim points
        top_loop.push(Vec3::new(theta.cos(), theta.sin(), z_top));
        bottom_loop.push(Vec3::new(theta.cos(), theta.sin(), z_bot));
    }

    line_strips.push(top_loop);
    line_strips.push(bottom_loop);

    // side spokes
    let num_spokes = if axes_only { 4 } else { n };
    let delta_spoke = std::f32::consts::TAU / num_spokes as f32;
    for i in 0..num_spokes {
        let theta = i as f32 * delta_spoke;
        let rim = Vec3::new(theta.cos(), theta.sin(), 0.0);
        line_strips.push(vec![rim.with_z(z_bot), rim.with_z(z_top)]);
    }

    // add the hemispherical caps, by taking a sphere and chopping it in two
    let sphere: Subdivided<(), OctahedronBase> = Subdivided::new(subdiv, |_| ());

    // choose which edges to emit
    let mut tmp = Vec::new();
    let indices: Vec<u32> = if axes_only {
        sphere.get_major_edges_line_indices(&mut tmp, 1, |v| v.push(0));
        tmp
    } else {
        sphere.get_all_line_indices(1, |v| v.push(0))
    };

    // we split the sphere up into strips, each strip ends in point at index 0
    // so we split the indices on index 0.
    let pts = sphere.raw_points();
    for strip in indices.split(|&i| i == 0) {
        let mut prev_top: Option<Vec3> = None;
        let mut prev_bottom: Option<Vec3> = None;

        for &idx in strip {
            let p = pts[idx as usize - 1];
            let v_top = Vec3::new(p.x, p.y, p.z + z_top);
            let v_bottom = Vec3::new(p.x, p.y, p.z);

            if let Some(p0) = prev_top {
                // connect previous top to this top
                if p0.z >= z_top && v_top.z >= z_top {
                    line_strips.push(vec![p0, v_top]);
                }
            }

            if let Some(p0) = prev_bottom {
                // connect previous bottom to this bottom
                if p0.z <= z_bot && v_bottom.z <= z_bot {
                    line_strips.push(vec![p0, v_bottom]);
                }
            }

            prev_top = Some(v_top);
            prev_bottom = Some(v_bottom);
        }
    }

    line_strips
}

#[derive(Clone, Copy, Debug, Default)]
struct OctahedronBase;

impl BaseShape for OctahedronBase {
    fn initial_points(&self) -> Vec<Vec3A> {
        vec![
            Vec3A::NEG_X,
            Vec3A::NEG_Y,
            Vec3A::NEG_Z,
            Vec3A::X,
            Vec3A::Y,
            Vec3A::Z,
        ]
    }

    fn triangles(&self) -> Box<[hexasphere::Triangle]> {
        use hexasphere::Triangle;
        const TRIANGLES: [Triangle; 8] = [
            Triangle::new(0, 2, 1, 1, 4, 0),   // -X-Y-Z face
            Triangle::new(0, 1, 5, 0, 6, 3),   // -X-Y+Z face
            Triangle::new(0, 4, 2, 2, 5, 1),   // -X+Y-Z face
            Triangle::new(0, 5, 4, 3, 7, 2),   // -X+Y+Z face
            Triangle::new(3, 1, 2, 8, 4, 9),   // +X-Y-Z face
            Triangle::new(3, 5, 1, 11, 6, 8),  // +X-Y+Z face
            Triangle::new(3, 2, 4, 9, 5, 10),  // +X+Y-Z face
            Triangle::new(3, 4, 5, 10, 7, 11), // +X+Y+Z face
        ];
        Box::new(TRIANGLES)
    }

    /// The octahedron has 12 edges, which we are arbitrarily numbering as follows:
    ///
    /// 0. -X to -Y
    /// 1. -X to -Z
    /// 2. -X to +Y
    /// 3. -X to +Z
    /// 4. -Z to -Y
    /// 5. -Z to +Y
    /// 6. +Z to -Y
    /// 7. +Z to +Y
    /// 8. +X to -Y
    /// 9. +X to -Z
    /// 10. +X to +Y
    /// 11. +X to +Z
    const EDGES: usize = 12;

    fn interpolate(&self, a: Vec3A, b: Vec3A, p: f32) -> Vec3A {
        hexasphere::interpolation::geometric_slerp(a, b, p)
    }
}
