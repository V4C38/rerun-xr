//! Marker endpoint gradients use existing MESH vertex colors. This is still
//! geometry-class sampling; transport choice never changes the 10Hz class cap.
use anyhow::{Result, ensure};
use rerun_xr_protocol::{lines::LineTile, meshes::MeshTile};
pub struct GradientMesh {
    pub mesh: MeshTile,
    pub source_segments: usize,
    pub delivered_segments: usize,
}
pub fn gradient_lines(tile: &LineTile, colors: &[[u8; 4]]) -> Result<Option<GradientMesh>> {
    let points = tile.strips.iter().map(Vec::len).sum::<usize>();
    ensure!(
        points == colors.len(),
        "Marker line vertex color count mismatch"
    );
    let mut offset = 0;
    let mut varying = false;
    for strip in &tile.strips {
        let values = &colors[offset..offset + strip.len()];
        varying |= values.iter().any(|v| *v != values[0]);
        offset += strip.len();
    }
    if !varying {
        return Ok(None);
    }
    ensure!(
        !tile.screen_space,
        "Per-vertex screen-space gradients require a camera-dependent line renderer"
    );
    let total = tile
        .strips
        .iter()
        .map(|s| s.len().saturating_sub(1))
        .sum::<usize>();
    let keep = total.min(4096);
    let mut mesh = MeshTile::default();
    let mut source_index = 0;
    let mut next = 0;
    let mut offset = 0;
    for (strip_index, strip) in tile.strips.iter().enumerate() {
        let radius = match &tile.radii {
            None => tile.radius,
            Some(rerun_xr_protocol::lines::LineRadii::Strips(values)) => values[strip_index],
            Some(rerun_xr_protocol::lines::LineRadii::Points(_)) => {
                anyhow::bail!("Per-point gradient tubes are not a native SDK line style")
            }
        };
        ensure!(
            radius.is_sign_positive(),
            "Per-vertex screen-space gradients require a camera-dependent line renderer"
        );
        for index in 0..strip.len().saturating_sub(1) {
            if next < keep && source_index == next * total / keep {
                tube(
                    &mut mesh,
                    strip[index],
                    strip[index + 1],
                    colors[offset + index],
                    colors[offset + index + 1],
                    radius,
                )?;
                next += 1;
            }
            source_index += 1;
        }
        offset += strip.len();
    }
    if mesh.indices.is_empty() {
        return Ok(None);
    }
    mesh.encode()?;
    Ok(Some(GradientMesh {
        mesh,
        source_segments: total,
        delivered_segments: keep,
    }))
}
/// ROS arrow dimensions are independent: shaft radius, head radius and head
/// length cannot be reconstructed from the SDK's generic radius/head ratio.
/// Original elliptical radial basis preserves roll before any world affine.
pub fn arrow_mesh(
    origin: [f32; 3],
    vector: [f32; 3],
    world: &[f64; 12],
    style: &serde_json::Value,
    rgba: [u8; 4],
) -> Result<MeshTile> {
    use rerun_xr_protocol::instances::Primitive;
    let v = glam::DVec3::from_array(vector.map(f64::from));
    let length = v.length();
    ensure!(length.is_finite(), "Invalid marker arrow length");
    if length == 0. {
        return Ok(MeshTile::default());
    }
    let direction = v / length;
    let read = |name: &str| -> Result<[f64; 2]> {
        let values = style[name]
            .as_array()
            .filter(|a| a.len() == 2)
            .ok_or_else(|| anyhow::anyhow!("Invalid arrow radii"))?;
        let a = values[0]
            .as_f64()
            .ok_or_else(|| anyhow::anyhow!("Invalid arrow radius"))?;
        let b = values[1]
            .as_f64()
            .ok_or_else(|| anyhow::anyhow!("Invalid arrow radius"))?;
        ensure!(
            [a, b].iter().all(|v| v.is_finite() && *v >= 0.),
            "Invalid arrow radius"
        );
        Ok([a, b])
    };
    let shaft = read("shaft_radius")?;
    let head = read("head_radius")?;
    let head_length = style["head_length"]
        .as_f64()
        .ok_or_else(|| anyhow::anyhow!("Invalid arrow head length"))?;
    ensure!(
        head_length.is_finite() && head_length >= 0.,
        "Invalid arrow head length"
    );
    let head_length = head_length.min(length);
    let shaft_length = length - head_length;
    let (x, y) = if let Some(basis) = style["radial_basis"].as_array() {
        ensure!(basis.len() == 2, "Invalid arrow radial basis");
        let read_basis = |value: &serde_json::Value| -> Result<glam::DVec3> {
            let values = value
                .as_array()
                .filter(|v| v.len() == 3)
                .ok_or_else(|| anyhow::anyhow!("Invalid arrow radial basis"))?;
            let mut result = [0.; 3];
            for i in 0..3 {
                result[i] = values[i]
                    .as_f64()
                    .ok_or_else(|| anyhow::anyhow!("Invalid arrow radial basis"))?;
            }
            ensure!(
                result.iter().all(|v| v.is_finite()),
                "Nonfinite arrow radial basis"
            );
            Ok(glam::DVec3::from_array(result))
        };
        (read_basis(&basis[0])?, read_basis(&basis[1])?)
    } else {
        let helper = if direction.z.abs() < 0.9 {
            glam::DVec3::Z
        } else {
            glam::DVec3::Y
        };
        let x = helper.cross(direction).normalize();
        (x, direction.cross(x))
    };
    let mut result = MeshTile::default();
    for (primitive, radii, segment_length, offset) in [
        (Primitive::Cylinder, shaft, shaft_length, 0.),
        (Primitive::Cone, head, head_length, shaft_length),
    ] {
        if segment_length == 0. || radii == [0.; 2] {
            continue;
        }
        let p = glam::DVec3::from_array(origin.map(f64::from)) + direction * offset;
        let cols = [x * radii[0], y * radii[1], direction * segment_length, p];
        let affine = std::array::from_fn(|i| cols[i / 3][i % 3]);
        let affine = crate::ros::tf::compose(world, &affine);
        let mut part = crate::primitive_geometry::unit_mesh(primitive)?;
        for point in &mut part.positions {
            *point = crate::ros::tf::point(&affine, point.map(f64::from)).map(|v| v as f32);
        }
        let offset = u32::try_from(result.positions.len())?;
        result
            .colours
            .extend(std::iter::repeat_n(rgba, part.positions.len()));
        result.positions.extend(part.positions);
        result
            .indices
            .extend(part.indices.into_iter().map(|v| v + offset));
    }
    if !result.indices.is_empty() {
        result.encode()?;
    }
    Ok(result)
}
fn tube(
    mesh: &mut MeshTile,
    start: [f32; 3],
    end: [f32; 3],
    a: [u8; 4],
    b: [u8; 4],
    radius: f32,
) -> Result<()> {
    ensure!(
        radius.is_finite() && radius > 0.,
        "Invalid gradient line radius"
    );
    let d = std::array::from_fn::<_, 3, _>(|i| end[i] - start[i]);
    let length = d.iter().map(|v| v * v).sum::<f32>().sqrt();
    ensure!(length.is_finite(), "Gradient line exceeds render precision");
    if length == 0. {
        return Ok(());
    }
    let d = d.map(|v| v / length);
    let helper = if d[2].abs() < 0.9 {
        [0., 0., 1.]
    } else {
        [0., 1., 0.]
    };
    let cross = |a: [f32; 3], b: [f32; 3]| {
        [
            a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0],
        ]
    };
    let u = cross(d, helper);
    let norm = u.iter().map(|v| v * v).sum::<f32>().sqrt();
    let u = u.map(|v| v / norm);
    let v = cross(d, u);
    let base = u32::try_from(mesh.positions.len())?;
    const N: u32 = 16;
    for (position, color) in [(start, a), (end, b)] {
        for i in 0..N {
            let angle = i as f32 * std::f32::consts::TAU / N as f32;
            let p = std::array::from_fn(|axis| {
                position[axis] + radius * (u[axis] * angle.cos() + v[axis] * angle.sin())
            });
            mesh.positions.push(p);
            mesh.colours.push(color);
        }
    }
    mesh.positions.extend([start, end]);
    mesh.colours.extend([a, b]);
    for i in 0..N {
        let j = (i + 1) % N;
        mesh.indices.extend([
            base + i,
            base + j,
            base + N + j,
            base + i,
            base + N + j,
            base + N + i,
        ]);
        mesh.indices.extend([
            base + 2 * N,
            base + j,
            base + i,
            base + 2 * N + 1,
            base + N + i,
            base + N + j,
        ]);
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn marker_arrow_preserves_distinct_dimensions_roll_and_world_shear() -> Result<()> {
        let style = serde_json::json!({"shaft_radius":[0.1,0.2],"head_radius":[0.3,0.4],"head_length":0.5,"radial_basis":[[0.,1.,0.],[0.,0.,1.]]});
        let world = [2., 0., 0., 0.5, 1., 0., 0., 0., 1., 10., 20., 30.];
        let mesh = arrow_mesh([0.; 3], [2., 0., 0.], &world, &style, [1, 2, 3, 128])?;
        let lo = std::array::from_fn::<_, 3, _>(|a| {
            mesh.positions
                .iter()
                .map(|p| p[a])
                .fold(f32::INFINITY, f32::min)
        });
        let hi = std::array::from_fn::<_, 3, _>(|a| {
            mesh.positions
                .iter()
                .map(|p| p[a])
                .fold(f32::NEG_INFINITY, f32::max)
        });
        for (actual, expected) in lo
            .into_iter()
            .chain(hi)
            .zip([9.95, 19.7, 29.6, 14., 20.3, 30.4])
        {
            assert!(
                (actual - expected).abs() < 0.00001,
                "{actual} != {expected}"
            );
        }
        assert!(mesh.colours.iter().all(|v| *v == [1, 2, 3, 128]));
        mesh.encode()?;
        let mut invalid = style;
        invalid["shaft_radius"] = serde_json::json!([-1., 1.]);
        assert!(arrow_mesh([0.; 3], [2., 0., 0.], &world, &invalid, [255; 4]).is_err());
        Ok(())
    }
    #[test]
    fn gradients_retain_both_endpoint_rgba_and_uniform_lines_keep_legacy_transport() -> Result<()> {
        let tile = LineTile {
            radii: None,
            strips: vec![vec![[0., 0., 0.], [1., 0., 0.]]],
            colours: vec![[255, 0, 0, 32]],
            radius: 0.1,
            screen_space: false,
        };
        assert!(gradient_lines(&tile, &[[255, 0, 0, 32]; 2])?.is_none());
        let result = gradient_lines(&tile, &[[255, 0, 0, 32], [0, 255, 0, 255]])?.unwrap();
        assert_eq!(result.source_segments, 1);
        assert_eq!(result.delivered_segments, 1);
        assert!(
            result.mesh.colours[..16]
                .iter()
                .all(|v| *v == [255, 0, 0, 32])
        );
        assert!(
            result.mesh.colours[16..32]
                .iter()
                .all(|v| *v == [0, 255, 0, 255])
        );
        assert_eq!(result.mesh.positions[32], [0.; 3]);
        assert_eq!(result.mesh.positions[33], [1., 0., 0.]);
        result.mesh.encode()?;
        assert!(gradient_lines(&tile, &[[0; 4]]).is_err());
        Ok(())
    }
}
