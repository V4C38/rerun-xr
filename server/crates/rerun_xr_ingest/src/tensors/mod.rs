//! Numeric tensor slices retain scalar samples for filtering before GPU colormapping.
pub mod selection;
#[cfg(test)]
mod tests;
use crate::{
    StoreHub,
    sampling::{SamplingQuery, sample},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{
    Archetype as _, archetypes as a, components as c,
    encodings::{TensorBuffer, TensorData},
};
use rerun_xr_protocol::scalar_images::{MAX_PIXELS, ScalarImage};
use selection::{Dimension, Resolved, Selection};
/// Bounded statistics over immutable source rows; selected-slice controls never rescan a volume.
#[derive(Default, Clone)]
pub(crate) struct RangeCache(
    std::sync::Arc<std::sync::Mutex<std::collections::BTreeMap<String, [f64; 2]>>>,
);
impl RangeCache {
    pub(crate) fn bytes(&self) -> usize {
        self.0
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .keys()
            .map(|key| key.capacity() + 80)
            .sum()
    }
    pub(crate) fn clear(&self) {
        self.0.lock().unwrap_or_else(|p| p.into_inner()).clear();
    }
    fn range(&self, key: String, tensor: &TensorData) -> [f64; 2] {
        if let Some(range) = self
            .0
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .get(&key)
            .copied()
        {
            return range;
        }
        let range = value_range(tensor);
        let mut cache = self.0.lock().unwrap_or_else(|p| p.into_inner());
        while cache.len() >= 256 {
            cache.pop_first();
        }
        cache.insert(key, range);
        range
    }
}

pub struct TensorSource {
    data: TensorData,
    pub dimensions: Vec<Dimension>,
    pub selection: Resolved,
    pub value_range: [f64; 2],
    pub source_dtype: String,
    pub sample_time: i64,
    pub source_sample_time: Option<i64>,
    pub row_id: String,
    pub source_hz: f64,
    pub delivered_hz: f64,
}
impl TensorSource {
    /// Allocate/convert only after aggregate source/view admission succeeds.
    pub fn image(&self, max_pixels: usize) -> Result<ScalarImage> {
        slice(&self.data, &self.selection, max_pixels)
    }
}

impl StoreHub {
    #[allow(clippy::too_many_arguments)]
    pub fn tensor_source_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        cap: u32,
        path: &str,
        selection: &Selection,
    ) -> Result<Option<TensorSource>> {
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let (name, kind) = recording
            .db
            .timelines()
            .into_iter()
            .find(|(name, _)| name.as_str() == timeline)
            .context("Unknown tensor timeline")?;
        let request = SamplingQuery {
            rate_class: "images",
            timeline: name,
            cursor,
            cap,
            temporal: kind.typ().is_temporal(),
        };
        let path = EntityPath::from(path);
        let descriptor = a::Tensor::descriptor_data().component;
        let Some(sampled) = sample(recording, &request, &path, descriptor)? else {
            return Ok(None);
        };
        let latest = recording.db.latest_at(
            &LatestAtQuery::new(name, sampled.time),
            &path,
            a::Tensor::all_components().iter().map(|d| d.component),
        );
        let batches = latest
            .component_batch::<c::TensorData>(descriptor)
            .context("Missing tensor data")?;
        let tensor = &batches.first().context("Empty tensor data")?.0;
        let dimensions = tensor
            .shape
            .iter()
            .enumerate()
            .map(|(i, &size)| Dimension {
                size,
                name: tensor
                    .names
                    .as_ref()
                    .and_then(|n| n.get(i))
                    .map(ToString::to_string),
            })
            .collect::<Vec<_>>();
        let resolved = selection::resolve(&dimensions, selection)?;
        let count = tensor
            .shape
            .iter()
            .try_fold(1usize, |n, &d| n.checked_mul(d.try_into().ok()?))
            .context("Tensor shape overflow")?;
        ensure!(
            count == buffer_len(&tensor.buffer),
            "Tensor shape and buffer disagree"
        );
        let index = latest
            .get(descriptor)
            .and_then(|chunk| chunk.index(Some(&name)))
            .context("Missing tensor row identity")?;
        let current = recording.db.latest_at(
            &LatestAtQuery::new(name, cursor),
            &path,
            [a::Tensor::descriptor_value_range().component],
        );
        let range = current
            .component_batch::<c::ValueRange>(a::Tensor::descriptor_value_range().component)
            .and_then(|values| values.first().copied())
            .map(|range| range.0.0)
            .unwrap_or_else(|| {
                recording
                    .tensor_ranges
                    .range(format!("{path}/{}", index.1), tensor)
            });
        Ok(Some(TensorSource {
            data: tensor.clone(),
            dimensions,
            selection: resolved,
            value_range: range,
            source_dtype: format!("{:?}", tensor.dtype()),
            sample_time: sampled.time,
            source_sample_time: (index.0 != TimeInt::STATIC).then_some(index.0.as_i64()),
            row_id: index.1.to_string(),
            source_hz: sampled.source_hz,
            delivered_hz: sampled.delivered_hz,
        }))
    }
}
fn buffer_len(buffer: &TensorBuffer) -> usize {
    match buffer {
        TensorBuffer::U8(v) => v.len(),
        TensorBuffer::U16(v) => v.len(),
        TensorBuffer::U32(v) => v.len(),
        TensorBuffer::U64(v) => v.len(),
        TensorBuffer::I8(v) => v.len(),
        TensorBuffer::I16(v) => v.len(),
        TensorBuffer::I32(v) => v.len(),
        TensorBuffer::I64(v) => v.len(),
        TensorBuffer::F16(v) => v.len(),
        TensorBuffer::F32(v) => v.len(),
        TensorBuffer::F64(v) => v.len(),
    }
}
fn scalar(buffer: &TensorBuffer, index: usize) -> f64 {
    match buffer {
        TensorBuffer::U8(v) => v[index] as f64,
        TensorBuffer::U16(v) => v[index] as f64,
        TensorBuffer::U32(v) => v[index] as f64,
        TensorBuffer::U64(v) => v[index] as f64,
        TensorBuffer::I8(v) => v[index] as f64,
        TensorBuffer::I16(v) => v[index] as f64,
        TensorBuffer::I32(v) => v[index] as f64,
        TensorBuffer::I64(v) => v[index] as f64,
        TensorBuffer::F16(v) => v[index].to_f64(),
        TensorBuffer::F32(v) => f64::from(v[index]),
        TensorBuffer::F64(v) => v[index],
    }
}
fn scalar_f32(buffer: &TensorBuffer, index: usize) -> f32 {
    match buffer {
        TensorBuffer::U8(v) => v[index] as f32,
        TensorBuffer::U16(v) => v[index] as f32,
        TensorBuffer::U32(v) => v[index] as f32,
        TensorBuffer::U64(v) => v[index] as f32,
        TensorBuffer::I8(v) => v[index] as f32,
        TensorBuffer::I16(v) => v[index] as f32,
        TensorBuffer::I32(v) => v[index] as f32,
        TensorBuffer::I64(v) => v[index] as f32,
        TensorBuffer::F16(v) => v[index].to_f32(),
        TensorBuffer::F32(v) => v[index],
        TensorBuffer::F64(v) => v[index] as f32,
    }
}
fn value_range(tensor: &TensorData) -> [f64; 2] {
    let mut low = f64::INFINITY;
    let mut high = f64::NEG_INFINITY;
    for i in 0..buffer_len(&tensor.buffer) {
        let v = scalar(&tensor.buffer, i);
        if v.is_finite() {
            low = low.min(v);
            high = high.max(v);
        }
    }
    if !low.is_finite() {
        return [0., 1.];
    }
    let float = matches!(
        tensor.buffer,
        TensorBuffer::F16(_) | TensorBuffer::F32(_) | TensorBuffer::F64(_)
    );
    if float && low >= 0. && high <= 1. {
        [0., 1.]
    } else if low >= 0. && high <= 255. {
        [0., 255.]
    } else if low == high {
        [low - 1., high + 1.]
    } else {
        [low, high]
    }
}
fn slice(tensor: &TensorData, selection: &Resolved, cap: usize) -> Result<ScalarImage> {
    ensure!(
        (1..=MAX_PIXELS).contains(&cap),
        "Invalid tensor pixel budget"
    );
    let mut strides = vec![1usize; tensor.shape.len()];
    let mut count = 1usize;
    for (i, &size) in tensor.shape.iter().enumerate().rev() {
        strides[i] = count;
        count = count
            .checked_mul(size.try_into()?)
            .context("Tensor shape overflow")?;
    }
    ensure!(
        count == buffer_len(&tensor.buffer),
        "Tensor shape and buffer disagree"
    );
    let sw = selection.source_width;
    let sh = selection.source_height;
    ensure!(
        sw.checked_mul(sh).is_some_and(|n| n <= 64 * 1024 * 1024),
        "Tensor slice exceeds bounded source scan"
    );
    let scale = (cap as f64 / (sw as f64 * sh as f64))
        .sqrt()
        .min(1.)
        .min(4096. / sw as f64)
        .min(4096. / sh as f64);
    let mut width = ((sw as f64 * scale).floor() as usize).max(1);
    let mut height = ((sh as f64 * scale).floor() as usize).max(1);
    // Clamping a thin axis to one must not make the other axis exceed the cap.
    if width * height > cap {
        if width >= height {
            width = (cap / height).max(1);
        } else {
            height = (cap / width).max(1);
        }
    }
    let base = selection
        .indices
        .iter()
        .try_fold(0usize, |n, (&d, &i)| -> Result<usize> {
            n.checked_add(
                (i as usize)
                    .checked_mul(strides[d as usize])
                    .context("Tensor index overflow")?,
            )
            .context("Tensor offset overflow")
        })?;
    let offset = |x: usize, y: usize| {
        let axis = |axis: &Option<selection::Axis>, coordinate: usize| {
            axis.as_ref().map_or(0, |a| {
                let length = tensor.shape[a.dimension as usize] as usize;
                (if a.invert {
                    length - 1 - coordinate
                } else {
                    coordinate
                }) * strides[a.dimension as usize]
            })
        };
        base + axis(&selection.width, x) + axis(&selection.height, y)
    };
    let mut values = Vec::with_capacity(width * height * 4);
    for y in 0..height {
        for x in 0..width {
            let value = if width == sw && height == sh {
                scalar_f32(&tensor.buffer, offset(x, y))
            } else {
                let x0 = x as f64 * sw as f64 / width as f64;
                let x1 = (x + 1) as f64 * sw as f64 / width as f64;
                let y0 = y as f64 * sh as f64 / height as f64;
                let y1 = (y + 1) as f64 * sh as f64 / height as f64;
                let mut sum = 0.;
                let mut weight = 0.;
                for sy in y0.floor() as usize..y1.ceil() as usize {
                    for sx in x0.floor() as usize..x1.ceil() as usize {
                        let v = scalar(&tensor.buffer, offset(sx.min(sw - 1), sy.min(sh - 1)));
                        let w = (((sx + 1) as f64).min(x1) - x0.max(sx as f64))
                            * (((sy + 1) as f64).min(y1) - y0.max(sy as f64));
                        if v.is_finite() {
                            sum += v * w;
                            weight += w;
                        }
                    }
                }
                if weight > 0. {
                    (sum / weight) as f32
                } else {
                    f32::NAN
                }
            };
            values.extend(value.to_le_bytes());
        }
    }
    Ok(ScalarImage {
        width: width as u16,
        height: height as u16,
        values,
    })
}
