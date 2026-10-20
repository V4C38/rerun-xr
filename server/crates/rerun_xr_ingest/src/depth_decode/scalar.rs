//! Lossless scalar decoding for negotiated DPTH minor 1. Legacy decoding stays separate.
use super::{LIMIT, dimensions};
use anyhow::{Context, Result, bail, ensure};
use re_sdk_types::encodings::{ChannelDatatype, ColorModel};
use rerun_xr_protocol::depth::{ScalarDatatype, ScalarDepthTile};
use std::{cmp::Ordering, io::Cursor};

pub struct ScalarDecoded {
    pub width: usize,
    pub height: usize,
    pub datatype: ScalarDatatype,
    pub values: Vec<u8>,
    pub meter: f64,
    pub format: String,
    pub finite_range: [f64; 2],
    pub invalid: usize,
}
#[derive(Clone, Copy)]
enum Number {
    Unsigned(u64),
    Signed(i64),
    Float(f64),
}
impl Number {
    fn float(self) -> f64 {
        match self {
            Self::Unsigned(v) => v as f64,
            Self::Signed(v) => v as f64,
            Self::Float(v) => v,
        }
    }
    fn key(self) -> u64 {
        match self {
            Self::Unsigned(v) => v,
            Self::Signed(v) => v as u64,
            Self::Float(v) => v.to_bits(),
        }
    }
    fn compare(self, other: Self) -> Ordering {
        match (self, other) {
            (Self::Unsigned(a), Self::Unsigned(b)) => a.cmp(&b),
            (Self::Signed(a), Self::Signed(b)) => a.cmp(&b),
            _ => self.float().total_cmp(&other.float()),
        }
    }
}
fn half(bits: u16) -> f64 {
    let sign = if bits & 0x8000 == 0 { 1. } else { -1. };
    let exponent = (bits >> 10) & 31;
    let fraction = bits & 1023;
    sign * match exponent {
        0 => f64::from(fraction) * 2f64.powi(-24),
        31 => {
            if fraction == 0 {
                f64::INFINITY
            } else {
                f64::NAN
            }
        }
        _ => (1. + f64::from(fraction) / 1024.) * 2f64.powi(i32::from(exponent) - 15),
    }
}
fn number(datatype: ScalarDatatype, bytes: &[u8]) -> Number {
    use ScalarDatatype::*;
    match datatype {
        U8 => Number::Unsigned(u64::from(bytes[0])),
        I8 => Number::Signed(i64::from(bytes[0] as i8)),
        U16 => Number::Unsigned(u64::from(u16::from_le_bytes(bytes.try_into().unwrap()))),
        I16 => Number::Signed(i64::from(i16::from_le_bytes(bytes.try_into().unwrap()))),
        U32 => Number::Unsigned(u64::from(u32::from_le_bytes(bytes.try_into().unwrap()))),
        I32 => Number::Signed(i64::from(i32::from_le_bytes(bytes.try_into().unwrap()))),
        U64 => Number::Unsigned(u64::from_le_bytes(bytes.try_into().unwrap())),
        I64 => Number::Signed(i64::from_le_bytes(bytes.try_into().unwrap())),
        F16 => Number::Float(half(u16::from_le_bytes(bytes.try_into().unwrap()))),
        F32 => Number::Float(f64::from(f32::from_le_bytes(bytes.try_into().unwrap()))),
        F64 => Number::Float(f64::from_le_bytes(bytes.try_into().unwrap())),
    }
}
impl ScalarDecoded {
    fn finish(
        width: u32,
        height: u32,
        datatype: ScalarDatatype,
        values: Vec<u8>,
        meter: f64,
        format: String,
    ) -> Result<Self> {
        ensure!(
            meter.is_finite() && meter > 0.,
            "Depth meter must be finite and positive"
        );
        ensure!(
            values.len()
                == dimensions(width, height, datatype.byte_width())? * datatype.byte_width(),
            "Scalar depth buffer length mismatch"
        );
        let mut min = f64::INFINITY;
        let mut max = f64::NEG_INFINITY;
        let mut invalid = 0;
        for b in values.chunks_exact(datatype.byte_width()) {
            let v = number(datatype, b).float();
            if v.is_finite() {
                min = min.min(v);
                max = max.max(v);
            }
            let z = v / meter;
            if !(z > 0. && z < f64::from(f32::MAX)) {
                invalid += 1;
            }
        }
        // The viewer falls back to the datatype range for an all-nonfinite image.
        if !min.is_finite() {
            let bound = match datatype {
                ScalarDatatype::F16 => 65504.,
                ScalarDatatype::F32 => f64::from(f32::MAX),
                _ => f64::MAX,
            };
            min = -bound;
            max = bound;
        }
        Ok(Self {
            width: width as usize,
            height: height as usize,
            datatype,
            values,
            meter,
            format,
            finite_range: [min, max],
            invalid,
        })
    }
    pub fn value(&self, index: usize) -> f64 {
        let size = self.datatype.byte_width();
        number(
            self.datatype,
            &self.values[index * size..(index + 1) * size],
        )
        .float()
    }
    /// Keep original bits, including signed/nonfinite values. Positive-finite lower median;
    /// ties use the smallest original index. Without any cloud-valid sample, retain the
    /// block's first sample for meaningful 2D scalar semantics rather than manufacturing zero.
    // Large reductions use fixed-memory radix selection instead of allocating an
    // index for every source pixel. All admitted samples are positive, so numeric
    // order equals unsigned integer / positive IEEE bit order.
    fn large_representative(&self, x: usize, y: usize, stride: usize) -> usize {
        let size = self.datatype.byte_width();
        let indices = || {
            (y..(y + stride).min(self.height)).flat_map(|row| {
                (x..(x + stride).min(self.width)).map(move |col| row * self.width + col)
            })
        };
        let valid_key = |i: usize| {
            let n = number(self.datatype, &self.values[i * size..(i + 1) * size]);
            let z = n.float() / self.meter;
            (z > 0. && z < f64::from(f32::MAX)).then(|| n.key())
        };
        let count = indices().filter(|&i| valid_key(i).is_some()).count();
        if count == 0 {
            return y * self.width + x;
        }
        let mut rank = (count - 1) / 2;
        let mut mask = 0u64;
        let mut prefix = 0u64;
        for shift in (0..8).rev().map(|b| b * 8) {
            let mut histogram = [0usize; 256];
            for i in indices() {
                if let Some(key) = valid_key(i).filter(|key| key & mask == prefix) {
                    histogram[((key >> shift) & 255) as usize] += 1;
                }
            }
            let mut bucket = 0;
            while rank >= histogram[bucket] {
                rank -= histogram[bucket];
                bucket += 1;
            }
            mask |= 255u64 << shift;
            prefix |= (bucket as u64) << shift;
        }
        indices().find(|&i| valid_key(i) == Some(prefix)).unwrap()
    }
    pub fn reduce(&self, stride: usize) -> Result<ScalarDepthTile> {
        ensure!(stride > 0, "Depth stride must be positive");
        let size = self.datatype.byte_width();
        let width = self.width.div_ceil(stride);
        let height = self.height.div_ceil(stride);
        let mut values = Vec::with_capacity(width * height * size);
        let mut indices = Vec::with_capacity(width * height);
        let mut block = Vec::new();
        for y in (0..self.height).step_by(stride) {
            for x in (0..self.width).step_by(stride) {
                if (stride.min(self.width - x)) * (stride.min(self.height - y)) > 4096 {
                    let selected = self.large_representative(x, y, stride);
                    values.extend_from_slice(&self.values[selected * size..(selected + 1) * size]);
                    indices.push(selected as u32);
                    continue;
                }
                block.clear();
                for row in y..(y + stride).min(self.height) {
                    for col in x..(x + stride).min(self.width) {
                        let index = row * self.width + col;
                        let v = self.value(index) / self.meter;
                        if v > 0. && v < f64::from(f32::MAX) {
                            block.push(index);
                        }
                    }
                }
                let selected = if block.is_empty() {
                    y * self.width + x
                } else {
                    block.sort_unstable_by(|&a, &b| {
                        number(self.datatype, &self.values[a * size..(a + 1) * size])
                            .compare(number(
                                self.datatype,
                                &self.values[b * size..(b + 1) * size],
                            ))
                            .then(a.cmp(&b))
                    });
                    let median = block[(block.len() - 1) / 2];
                    let value = number(
                        self.datatype,
                        &self.values[median * size..(median + 1) * size],
                    );
                    *block
                        .iter()
                        .filter(|&&i| {
                            number(self.datatype, &self.values[i * size..(i + 1) * size])
                                .compare(value)
                                == Ordering::Equal
                        })
                        .min()
                        .unwrap()
                };
                values.extend_from_slice(&self.values[selected * size..(selected + 1) * size]);
                indices.push(selected as u32);
            }
        }
        Ok(ScalarDepthTile {
            width: width as u16,
            height: height as u16,
            datatype: self.datatype,
            meter: self.meter,
            values,
            source_indices: (stride > 1).then_some(indices),
        })
    }
}
pub fn raw_scalar(
    bytes: &[u8],
    format: &re_sdk_types::components::ImageFormat,
    meter: f64,
) -> Result<ScalarDecoded> {
    ensure!(
        format.0.pixel_format.is_none() && format.color_model() == ColorModel::L,
        "Depth requires grayscale numeric samples"
    );
    use ChannelDatatype as C;
    use ScalarDatatype as S;
    let datatype = match format.datatype() {
        C::U8 => S::U8,
        C::I8 => S::I8,
        C::U16 => S::U16,
        C::I16 => S::I16,
        C::U32 => S::U32,
        C::I32 => S::I32,
        C::U64 => S::U64,
        C::I64 => S::I64,
        C::F16 => S::F16,
        C::F32 => S::F32,
        C::F64 => S::F64,
    };
    ensure!(
        bytes.len()
            == dimensions(format.0.width, format.0.height, datatype.byte_width())?
                * datatype.byte_width(),
        "Scalar depth buffer length mismatch"
    );
    ScalarDecoded::finish(
        format.0.width,
        format.0.height,
        datatype,
        bytes.to_vec(),
        meter,
        format!("raw-{:?}", datatype).to_lowercase(),
    )
}
pub fn encoded_scalar(bytes: &[u8], media: Option<&str>, meter: f64) -> Result<ScalarDecoded> {
    ensure!(bytes.len() <= LIMIT, "Encoded depth source exceeds 64 MiB");
    let sniff = if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
        Some("image/png")
    } else if bytes.starts_with(b"II\x2a\0")
        || bytes.starts_with(b"MM\0\x2a")
        || bytes.starts_with(b"II\x2b\0")
        || bytes.starts_with(b"MM\0\x2b")
    {
        Some("image/tiff")
    } else {
        None
    };
    if let (Some(declared), Some(actual)) = (media, sniff) {
        ensure!(
            declared == actual,
            "Depth media type conflicts with container signature"
        );
    }
    match media
        .or(sniff)
        .context("Unknown encoded depth; RVL requires explicit application/rvl media type")?
    {
        "image/png" => {
            // Existing strict PNG validation/decompression is byte-exact for U8/U16.
            let d = super::encoded(bytes, Some("image/png"), meter as f32)?;
            let datatype = if d.format == "png-u8" {
                ScalarDatatype::U8
            } else {
                ScalarDatatype::U16
            };
            let values = if datatype == ScalarDatatype::U8 {
                d.values.into_iter().map(|v| v as u8).collect()
            } else {
                d.values.into_iter().flat_map(u16::to_le_bytes).collect()
            };
            ScalarDecoded::finish(
                d.width as u32,
                d.height as u32,
                datatype,
                values,
                meter,
                d.format,
            )
        }
        "application/rvl" => {
            let m = re_rvl::RosRvlMetadata::parse(bytes)?;
            dimensions(m.width, m.height, 4)?;
            ensure!(
                m.depth_quant_a.is_finite() && m.depth_quant_b.is_finite() && m.depth_quant_a >= 0.,
                "Invalid RVL quantization parameters"
            );
            let v = re_rvl::decode_rvl_with_quantization(bytes, &m)?;
            let (datatype, values, name) = if m.has_quantization() {
                (
                    ScalarDatatype::F32,
                    v.into_iter().flat_map(f32::to_le_bytes).collect(),
                    "rvl-inverse-f32",
                )
            } else {
                (
                    ScalarDatatype::U16,
                    v.into_iter()
                        .flat_map(|v| (v as u16).to_le_bytes())
                        .collect(),
                    "rvl-u16",
                )
            };
            ScalarDecoded::finish(m.width, m.height, datatype, values, meter, name.into())
        }
        "image/tiff" => {
            use tiff::decoder::{Decoder, DecodingResult as R, Limits};
            let mut limits = Limits::default();
            limits.decoding_buffer_size = LIMIT;
            limits.intermediate_buffer_size = LIMIT;
            let mut d = Decoder::new(Cursor::new(bytes))?.with_limits(limits);
            let (w, h) = d.dimensions()?;
            ensure!(
                d.find_tag_unsigned::<u32>(tiff::tags::Tag::Orientation)?
                    .unwrap_or(1)
                    == 1,
                "Unsupported TIFF orientation; expected top-left"
            );
            ensure!(
                d.get_tag_u32(tiff::tags::Tag::PhotometricInterpretation)? == 1,
                "Unsupported TIFF photometric layout; expected BlackIsZero grayscale"
            );
            let bits = match d.colortype()? {
                tiff::ColorType::Gray(bits) if matches!(bits, 8 | 16 | 32 | 64) => bits,
                _ => bail!("Unsupported TIFF layout; expected scalar grayscale"),
            };
            dimensions(w, h, usize::from(bits) / 8)?;
            ensure!(!d.more_images(), "Multiple TIFF images are unsupported");
            macro_rules! convert {
                ($v:expr,$kind:ident) => {
                    (
                        ScalarDatatype::$kind,
                        $v.into_iter()
                            .flat_map(|v| v.to_le_bytes())
                            .collect::<Vec<u8>>(),
                    )
                };
            }
            let (datatype, values) = match d.read_image()? {
                R::U8(v) => (ScalarDatatype::U8, v),
                R::I8(v) => (ScalarDatatype::I8, v.into_iter().map(|v| v as u8).collect()),
                R::U16(v) => convert!(v, U16),
                R::I16(v) => convert!(v, I16),
                R::U32(v) => convert!(v, U32),
                R::I32(v) => convert!(v, I32),
                R::U64(v) => convert!(v, U64),
                R::I64(v) => convert!(v, I64),
                R::F16(v) => (
                    ScalarDatatype::F16,
                    v.into_iter()
                        .flat_map(|v| v.to_bits().to_le_bytes())
                        .collect(),
                ),
                R::F32(v) => convert!(v, F32),
                R::F64(v) => convert!(v, F64),
            };
            ScalarDecoded::finish(
                w,
                h,
                datatype,
                values,
                meter,
                format!("tiff-{:?}", datatype).to_lowercase(),
            )
        }
        other => bail!("Unsupported depth media type: {other}"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn all_numeric_datatypes_preserve_original_bits_and_statistics() -> Result<()> {
        use ChannelDatatype as C;
        let samples = [
            (C::U8, vec![0, 255]),
            (C::I8, vec![255, 127]),
            (
                C::U16,
                [0u16, 65535]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect(),
            ),
            (
                C::I16,
                [-12i16, 300]
                    .into_iter()
                    .flat_map(i16::to_le_bytes)
                    .collect(),
            ),
            (
                C::U32,
                [0u32, u32::MAX]
                    .into_iter()
                    .flat_map(u32::to_le_bytes)
                    .collect(),
            ),
            (
                C::I32,
                [-123i32, 567]
                    .into_iter()
                    .flat_map(i32::to_le_bytes)
                    .collect(),
            ),
            (
                C::U64,
                [u64::MAX - 1, u64::MAX]
                    .into_iter()
                    .flat_map(u64::to_le_bytes)
                    .collect(),
            ),
            (
                C::I64,
                [i64::MIN, i64::MAX]
                    .into_iter()
                    .flat_map(i64::to_le_bytes)
                    .collect(),
            ),
            (
                C::F16,
                [0xbc00u16, 0x3800]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect(),
            ),
            (
                C::F32,
                [-2.5f32, 0.00001]
                    .into_iter()
                    .flat_map(f32::to_le_bytes)
                    .collect(),
            ),
            (
                C::F64,
                [-4.25f64, 1000000.123]
                    .into_iter()
                    .flat_map(f64::to_le_bytes)
                    .collect(),
            ),
        ];
        for (datatype, bytes) in samples {
            let format = re_sdk_types::components::ImageFormat::depth([2, 1], datatype);
            let decoded = raw_scalar(&bytes, &format, 2.)?;
            let tile = decoded.reduce(1)?;
            assert_eq!(tile.values, bytes);
            assert!(tile.source_indices.is_none());
            assert_eq!(tile.meter, 2.);
            assert_eq!(ScalarDepthTile::decode(&tile.encode()?, 1)?, tile);
        }
        Ok(())
    }
    #[test]
    fn reductions_keep_exact_representative_and_large_integer_order() -> Result<()> {
        let bytes = [u64::MAX, u64::MAX - 2, u64::MAX - 1, u64::MAX - 1]
            .into_iter()
            .flat_map(u64::to_le_bytes)
            .collect::<Vec<_>>();
        let decoded = raw_scalar(
            &bytes,
            &re_sdk_types::components::ImageFormat::depth([2, 2], ChannelDatatype::U64),
            1.,
        )?;
        let reduced = decoded.reduce(2)?;
        assert_eq!(reduced.values, (u64::MAX - 1).to_le_bytes());
        assert_eq!(reduced.source_indices, Some(vec![2]));
        let bytes = [14665u16, 14790, 14790, 14790]
            .into_iter()
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        let decoded = raw_scalar(
            &bytes,
            &re_sdk_types::components::ImageFormat::depth([2, 2], ChannelDatatype::U16),
            5000.,
        )?;
        assert_eq!(decoded.reduce(2)?.source_indices, Some(vec![1]));
        Ok(())
    }
    #[test]
    fn large_median_uses_bounded_scratch_and_exact_tie_coordinate() -> Result<()> {
        let values = (0u64..6400)
            .rev()
            .flat_map(u64::to_le_bytes)
            .collect::<Vec<_>>();
        let source = raw_scalar(
            &values,
            &re_sdk_types::components::ImageFormat::depth([80, 80], ChannelDatatype::U64),
            1.,
        )?;
        let tile = source.reduce(80)?;
        assert_eq!(tile.values, 3200u64.to_le_bytes());
        assert_eq!(tile.source_indices, Some(vec![3199]));
        Ok(())
    }
    #[test]
    fn panels_retain_negative_and_nonfinite_samples_without_cloud_quantization() -> Result<()> {
        let bits = [
            (-2.5f32).to_bits(),
            f32::NAN.to_bits(),
            f32::INFINITY.to_bits(),
            (-0.0f32).to_bits(),
        ];
        let bytes = bits
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect::<Vec<_>>();
        let decoded = raw_scalar(
            &bytes,
            &re_sdk_types::components::ImageFormat::depth([2, 2], ChannelDatatype::F32),
            1.,
        )?;
        assert_eq!(decoded.invalid, 4);
        assert_eq!(decoded.finite_range, [-2.5, 0.]);
        assert_eq!(decoded.reduce(1)?.values, bytes);
        assert_eq!(decoded.reduce(2)?.values, (-2.5f32).to_le_bytes());
        let f = encoded_scalar(
            include_bytes!("../../../../../tests/fixtures/depth-formats/f32.tiff"),
            None,
            1.,
        )?;
        assert_eq!(f.datatype, ScalarDatatype::F32);
        assert!(f.value(2) > 2.5005 && f.value(2) < 2.5007);
        Ok(())
    }
}
