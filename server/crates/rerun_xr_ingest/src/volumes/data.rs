//! Pure bounded-output resampling; original source may exceed output voxel cap.
//! Physical extent is invariant and finer source axes are reduced first.
use anyhow::{Result, ensure};
use half::f16;
use rerun_xr_protocol::volumes::{
    FORMAT_F16, FORMAT_R16, MAX_F16_VOLUME_VOXELS, VolumeTile, maximum_voxels,
};
#[derive(Clone, Copy)]
pub enum Samples<'a> {
    Bits(&'a [u16]),
    Half(&'a [f16]),
}
impl Samples<'_> {
    pub fn len(self) -> usize {
        match self {
            Self::Bits(v) => v.len(),
            Self::Half(v) => v.len(),
        }
    }
    pub fn is_empty(self) -> bool {
        self.len() == 0
    }
    pub fn bits(self, index: usize) -> u16 {
        match self {
            Self::Bits(v) => v[index],
            Self::Half(v) => v[index].to_bits(),
        }
    }
}
pub struct Input<'a> {
    pub dimensions: [usize; 3],
    pub voxel_size: [f32; 3],
    pub values: Samples<'a>,
    pub value_range: [f32; 2],
}
fn count(dimensions: [usize; 3]) -> Option<usize> {
    dimensions
        .into_iter()
        .try_fold(1usize, |n, v| n.checked_mul(v))
}
/// No invented256-axis limit: caller supplies negotiated device3D texture limit.
pub fn dimensions(
    source: [usize; 3],
    voxel_size: [f32; 3],
    cap: usize,
    max_edge: usize,
) -> Result<[usize; 3]> {
    ensure!(
        !source.contains(&0)
            && (1..=MAX_F16_VOLUME_VOXELS).contains(&cap)
            && (1..=65535).contains(&max_edge),
        "Invalid volume dimensions/budget"
    );
    ensure!(
        voxel_size.iter().all(|v| v.is_finite() && *v > 0.),
        "Invalid volume voxel size"
    );
    if count(source).is_some_and(|n| n <= cap) && source.iter().all(|n| *n <= max_edge) {
        return Ok(source);
    }
    let extent = std::array::from_fn::<_, 3, _>(|a| source[a] as f64 * f64::from(voxel_size[a]));
    ensure!(
        extent.iter().all(|v| v.is_finite()),
        "Volume physical extent overflow"
    );
    let at = |spacing: f64| {
        std::array::from_fn(|a| {
            ((extent[a] / spacing).floor() as usize)
                .max(1)
                .min(source[a])
                .min(max_edge)
        })
    };
    let mut low = 0.;
    let mut high = extent.into_iter().fold(0f64, f64::max);
    for _ in 0..80 {
        let middle = (low + high) * 0.5;
        let candidate = at(middle);
        if count(candidate).is_some_and(|n| n <= cap) {
            high = middle
        } else {
            low = middle
        }
    }
    let out = at(high);
    ensure!(
        count(out).is_some_and(|n| n <= cap),
        "Volume budget cannot preserve presence"
    );
    Ok(out)
}
fn normalized(value: f32, range: [f32; 2]) -> u16 {
    if !value.is_finite() || value < range[0] || value > range[1] {
        return 0;
    }
    (((value - range[0]) / (range[1] - range[0])).clamp(0., 1.) * 65535.).round() as u16
}
fn average(input: &Input<'_>, target: [usize; 3], xyz: [usize; 3]) -> f32 {
    let lo = std::array::from_fn::<_, 3, _>(|a| {
        xyz[a] as f64 * input.dimensions[a] as f64 / target[a] as f64
    });
    let hi = std::array::from_fn::<_, 3, _>(|a| {
        (xyz[a] + 1) as f64 * input.dimensions[a] as f64 / target[a] as f64
    });
    let mut sum = 0.;
    let mut weights = 0.;
    for z in lo[2].floor() as usize..hi[2].ceil() as usize {
        for y in lo[1].floor() as usize..hi[1].ceil() as usize {
            for x in lo[0].floor() as usize..hi[0].ceil() as usize {
                let index = (z.min(input.dimensions[2] - 1) * input.dimensions[1]
                    + y.min(input.dimensions[1] - 1))
                    * input.dimensions[0]
                    + x.min(input.dimensions[0] - 1);
                let point = [x, y, z];
                let weight = (0..3)
                    .map(|a| ((point[a] + 1) as f64).min(hi[a]) - (point[a] as f64).max(lo[a]))
                    .product::<f64>();
                sum += f64::from(f16::from_bits(input.values.bits(index)).to_f32()) * weight;
                weights += weight;
            }
        }
    }
    (sum / weights) as f32
}
pub fn convert(
    input: Input<'_>,
    target: [usize; 3],
    format: u8,
    colormap: u8,
    gamma: f32,
    optical_density: f32,
) -> Result<VolumeTile> {
    ensure!(
        input.voxel_size.iter().all(|v| v.is_finite() && *v > 0.)
            && input.value_range.iter().all(|v| v.is_finite())
            && gamma.is_finite()
            && gamma > 0.
            && optical_density.is_finite()
            && optical_density >= 0.
            && (1..=12).contains(&colormap),
        "Invalid volume calibration/transfer metadata"
    );
    ensure!(
        format != FORMAT_R16 || input.value_range[0] < input.value_range[1],
        "Legacy normalized Volume3D requires increasing range; negotiate volume_f16 for pinned equal/descending range semantics"
    );
    ensure!(
        count(input.dimensions) == Some(input.values.len()) && !input.dimensions.contains(&0),
        "Invalid source volume texel count"
    );
    ensure!(
        !target.contains(&0)
            && count(target).is_some_and(|n| n <= maximum_voxels(format, 1))
            && target
                .iter()
                .zip(input.dimensions)
                .all(|(n, s)| *n <= s && *n <= 65535),
        "Invalid delivered volume dimensions"
    );
    ensure!(
        format == FORMAT_F16 || format == FORMAT_R16,
        "Unsupported volume encoding"
    );
    let mut values = Vec::with_capacity(count(target).unwrap());
    if target == input.dimensions && format == FORMAT_F16 {
        values.extend((0..input.values.len()).map(|i| input.values.bits(i)))
    } else {
        for z in 0..target[2] {
            for y in 0..target[1] {
                for x in 0..target[0] {
                    let value = if target == input.dimensions {
                        f16::from_bits(input.values.bits((z * target[1] + y) * target[0] + x))
                            .to_f32()
                    } else {
                        average(&input, target, [x, y, z])
                    };
                    values.push(if format == FORMAT_F16 {
                        f16::from_f32(value).to_bits()
                    } else {
                        normalized(value, input.value_range)
                    });
                }
            }
        }
    }
    let voxel_size = std::array::from_fn(|a| {
        (f64::from(input.voxel_size[a]) * input.dimensions[a] as f64 / target[a] as f64) as f32
    });
    let tile = VolumeTile {
        dimensions: target.map(|v| v as u16),
        format,
        colormap,
        voxel_size,
        value_range: input.value_range,
        gamma,
        optical_density,
        values,
    };
    tile.encode_minor(if format == FORMAT_F16 { 1 } else { 0 })?;
    Ok(tile)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn anisotropic_plan_never_upsamples_and_preserves_budget() {
        let source = [256, 256, 256];
        let out = dimensions(source, [1., 1., 5.], 2_097_152, 2048).unwrap();
        assert!(count(out).unwrap() <= 2_097_152);
        assert_eq!(out[2], 256);
        assert!(out[0] < 128 && out[1] < 128);
        assert_eq!(
            dimensions([1000000, 1, 1], [1.; 3], 16777216, 2048).unwrap(),
            [2048, 1, 1]
        );
    }
    #[test]
    fn fractional_box_average_and_extent_are_independent_of_axis_order() {
        let values = (0..12)
            .map(|v| f16::from_f32(v as f32).to_bits())
            .collect::<Vec<_>>();
        let out = convert(
            Input {
                dimensions: [3, 2, 2],
                voxel_size: [1., 2., 3.],
                values: Samples::Bits(&values),
                value_range: [0., 12.],
            },
            [2, 1, 1],
            2,
            1,
            1.,
            1.,
        )
        .unwrap();
        assert_eq!(out.voxel_size, [1.5, 4., 6.]);
        assert!((f16::from_bits(out.values[0]).to_f32() - 4.833333).abs() < 0.004);
        assert!((f16::from_bits(out.values[1]).to_f32() - 6.166667).abs() < 0.004);
    }
    #[test]
    fn full_resolution_raw_f16_preserves_nan_signedzero_and_infinity_bits() {
        let values = [0x8000, 0x7e01, 0x7c00, 0xfc00];
        let out = convert(
            Input {
                dimensions: [2, 2, 1],
                voxel_size: [1.; 3],
                values: Samples::Bits(&values),
                value_range: [0., 1.],
            },
            [2, 2, 1],
            2,
            5,
            3.,
            1.,
        )
        .unwrap();
        assert_eq!(out.values, values);
    }
    #[test]
    fn legacy_out_of_range_values_are_transparent_density_not_saturated_opaque() {
        let values = [
            f16::from_f32(-1.).to_bits(),
            f16::from_f32(0.5).to_bits(),
            f16::from_f32(2.).to_bits(),
        ];
        let out = convert(
            Input {
                dimensions: [3, 1, 1],
                voxel_size: [1.; 3],
                values: Samples::Bits(&values),
                value_range: [0., 1.],
            },
            [3, 1, 1],
            1,
            5,
            3.,
            1.,
        )
        .unwrap();
        assert_eq!(out.values, [0, 32768, 0]);
    }
}
