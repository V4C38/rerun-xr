//! Native typed tensors are immutable source inputs; only bounded visible extrema are converted.
use super::{Bar, MAX_SOURCE_BARS, ReducedBars};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{
    Archetype as _, archetypes as a, components as c,
    encodings::{TensorBuffer, TensorData},
};
use serde::Serialize;
#[derive(Clone, Debug, Default)]
pub struct BarStyleOverride {
    pub widths: Option<Vec<f64>>,
    pub rgba: Option<[u8; 4]>,
    pub fallback: bool,
}
#[derive(Clone, Debug, Serialize)]
pub struct SourceComponent {
    pub source_time: Option<i64>,
    pub source_row_id: String,
}
#[derive(Clone, Debug, Serialize)]
pub struct Chart {
    /// Raw vector/style identities also invalidate offline queries when an offscreen bar changes.
    pub source_components: std::collections::BTreeMap<String, SourceComponent>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub instruction_id: Option<String>,
    #[serde(skip_serializing_if = "std::collections::BTreeMap::is_empty")]
    pub component_sources:
        std::collections::BTreeMap<String, crate::blueprint::mapping_query::ComponentProvenance>,
    pub entity_idx: u32,
    pub entity_path: String,
    pub source_time: Option<i64>,
    pub source_row_id: String,
    pub source_dtype: String,
    pub source_value_count: usize,
    pub abscissa_truncated: usize,
    pub rgba: [u8; 4],
    pub x_range: [f64; 2],
    pub y_range: [f64; 2],
    pub reduced: ReducedBars,
}
pub(crate) fn len(buffer: &TensorBuffer) -> usize {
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
pub(crate) fn scalar(buffer: &TensorBuffer, index: usize) -> f64 {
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
        TensorBuffer::F32(v) => v[index] as f64,
        TensorBuffer::F64(v) => v[index],
    }
}
fn dtype(buffer: &TensorBuffer) -> &'static str {
    match buffer {
        TensorBuffer::U8(_) => "U8",
        TensorBuffer::U16(_) => "U16",
        TensorBuffer::U32(_) => "U32",
        TensorBuffer::U64(_) => "U64",
        TensorBuffer::I8(_) => "I8",
        TensorBuffer::I16(_) => "I16",
        TensorBuffer::I32(_) => "I32",
        TensorBuffer::I64(_) => "I64",
        TensorBuffer::F16(_) => "F16",
        TensorBuffer::F32(_) => "F32",
        TensorBuffer::F64(_) => "F64",
    }
}
pub(crate) fn validate(tensor: &TensorData) -> Result<usize> {
    ensure!(tensor.is_vector(), "BarChart values must be a vector");
    let count = tensor
        .shape
        .iter()
        .try_fold(1usize, |n, &s| n.checked_mul(usize::try_from(s).ok()?))
        .context("BarChart shape overflow")?;
    ensure!(
        count == len(&tensor.buffer) && count <= MAX_SOURCE_BARS,
        "BarChart tensor shape/buffer or source cardinality exceeds limit"
    );
    Ok(count)
}
pub(crate) fn auto_color(path: &EntityPath) -> [u8; 4] {
    let val = (path.hash64() % u64::from(u16::MAX)) as u16;
    let golden = (5.0f32.sqrt() - 1.0) / 2.0;
    ecolor::Color32::from(ecolor::Hsva::new(f32::from(val) * golden, 0.85, 0.5, 1.0)).to_array()
}
fn expand(range: [f64; 2]) -> [f64; 2] {
    if range[0] == range[1] {
        let delta = (range[0].abs() * 0.05).max(1.0);
        [range[0] - delta, range[1] + delta]
    } else {
        range
    }
}
impl StoreHub {
    /// Every original row participates (series class); latest-at performs the pinned Clear semantics.
    pub fn bar_charts_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String)],
        x_window: Option<[f64; 2]>,
        pixels: usize,
    ) -> Result<Vec<Chart>> {
        self.bar_charts_at_with_styles(
            store,
            timeline,
            cursor,
            paths,
            x_window,
            pixels,
            &std::collections::BTreeMap::new(),
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn bar_charts_at_with_styles(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String)],
        x_window: Option<[f64; 2]>,
        pixels: usize,
        styles: &std::collections::BTreeMap<String, BarStyleOverride>,
    ) -> Result<Vec<Chart>> {
        self.bar_charts_at_with_mappings(
            store,
            timeline,
            cursor,
            paths,
            x_window,
            pixels,
            styles,
            &std::collections::BTreeMap::new(),
        )
    }
    #[allow(clippy::too_many_arguments)]
    pub fn bar_charts_at_with_mappings(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String)],
        x_window: Option<[f64; 2]>,
        pixels: usize,
        styles: &std::collections::BTreeMap<String, BarStyleOverride>,
        mappings: &std::collections::BTreeMap<
            String,
            crate::blueprint::mapping_query::MappedSource,
        >,
    ) -> Result<Vec<Chart>> {
        ensure!(
            paths.len() <= 16 && (1..=super::MAX_PIXELS).contains(&pixels),
            "Invalid bar panel allocation"
        );
        if let Some(w) = x_window {
            ensure!(
                w.iter().all(|v| v.is_finite()) && w[0] < w[1] && (w[1] - w[0]).is_finite(),
                "Invalid bar x window"
            );
        }
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let mut charts = Vec::new();
        for (id, path) in paths {
            let key = EntityPath::from(path.as_str());
            let descriptor = a::BarChart::descriptor_values().component;
            let query = LatestAtQuery::new(name, cursor);
            let targets = a::BarChart::all_components()
                .iter()
                .map(|d| d.component)
                .collect::<Vec<_>>();
            let result = if let Some(mapped) = mappings.get(path) {
                self.mapped_latest_at(
                    store,
                    &query,
                    &key,
                    &mapped.blueprint,
                    mapped.view()?,
                    &mapped.instruction,
                    &targets,
                )?
            } else {
                crate::blueprint::mapping_query::MappedLatest::native(
                    recording.db.latest_at(&query, &key, targets),
                )
            };
            let values = result
                .component_batch::<c::TensorData>(descriptor)
                .unwrap_or_default();
            let Some(tensor) = values.first().map(|v| &v.0) else {
                continue;
            };
            let count = validate(tensor)?;
            let abscissa = result
                .component_batch::<c::TensorData>(a::BarChart::descriptor_abscissa().component)
                .unwrap_or_default();
            // Pinned default is 0..N; a supplied short abscissa truncates via zip, not broadcast.
            let abscissa = abscissa.first().map(|v| &v.0);
            if let Some(x) = abscissa {
                ensure!(
                    len(&x.buffer) <= MAX_SOURCE_BARS,
                    "Bar abscissa exceeds source limit"
                );
            }
            let effective = count.min(abscissa.map_or(count, |x| len(&x.buffer)));
            let widths = result
                .component_batch::<c::Length>(a::BarChart::descriptor_widths().component)
                .unwrap_or_default();
            ensure!(
                widths.len() <= MAX_SOURCE_BARS,
                "Bar widths exceed source bound"
            );
            let style = styles.get(path);
            let style_widths = style
                .filter(|s| !s.fallback || widths.is_empty())
                .and_then(|s| s.widths.as_ref());
            if let Some(values) = style_widths {
                ensure!(
                    values.len() <= MAX_SOURCE_BARS,
                    "Blueprint bar widths exceed source bound"
                );
            }
            let bar = |i: usize| Bar {
                source_index: i as u32,
                left: abscissa.map_or(i as f64, |x| scalar(&x.buffer, i)),
                width: style_widths.map_or_else(
                    || {
                        widths
                            .get(i.min(widths.len().saturating_sub(1)))
                            .map_or(1.0, |v| f64::from(v.0.0))
                    },
                    |w| {
                        w.get(i.min(w.len().saturating_sub(1)))
                            .copied()
                            .unwrap_or(1.0)
                    },
                ),
                value: scalar(&tensor.buffer, i),
            };
            let mut x_range = [f64::INFINITY, f64::NEG_INFINITY];
            let mut y_range = [0.0f64, 0.0f64];
            for i in 0..effective {
                let b = bar(i);
                if b.valid() {
                    let bounds = b.bounds();
                    x_range[0] = x_range[0].min(bounds[0]);
                    x_range[1] = x_range[1].max(bounds[1]);
                    y_range[0] = y_range[0].min(b.value);
                    y_range[1] = y_range[1].max(b.value);
                }
            }
            if !x_range[0].is_finite() {
                x_range = [0.0, 1.0];
            }
            x_range = expand(x_range);
            y_range = expand(y_range);
            ensure!(
                x_range.iter().chain(y_range.iter()).all(|v| v.is_finite())
                    && (x_range[1] - x_range[0]).is_finite()
                    && (y_range[1] - y_range[0]).is_finite(),
                "Bar range cannot be represented finitely"
            );
            let reduced = super::reduce(
                (0..effective).map(bar),
                effective,
                x_window.unwrap_or(x_range),
                pixels,
            )?;
            let rgba = result
                .component_batch::<c::Color>(a::BarChart::descriptor_color().component)
                .and_then(|v| v.first().copied())
                .map_or_else(|| auto_color(&key), |c| c.0.0.to_be_bytes());
            let rgba = style
                .filter(|s| {
                    !s.fallback
                        || result
                            .component_batch::<c::Color>(a::BarChart::descriptor_color().component)
                            .is_none()
                })
                .and_then(|s| s.rgba)
                .unwrap_or(rgba);
            let index = result
                .get(descriptor)
                .and_then(|c| c.index(Some(&name)))
                .context("Missing bar row identity")?;
            let value_source = result.provenance.get(descriptor.as_str());
            let mut source_components = std::collections::BTreeMap::new();
            for target in a::BarChart::all_components().iter() {
                if let Some((time, row)) = result
                    .get(target.component)
                    .and_then(|c| c.index(Some(&name)))
                {
                    source_components.insert(
                        target.component.to_string(),
                        SourceComponent {
                            source_time: (!time.is_static()).then(|| time.as_i64()),
                            source_row_id: row.to_string(),
                        },
                    );
                }
            }
            charts.push(Chart {
                source_components,
                instruction_id: mappings.get(path).map(|m| m.instruction.id.clone()),
                component_sources: result.provenance.clone(),
                entity_idx: *id,
                entity_path: path.clone(),
                source_time: value_source.map_or_else(
                    || (index.0 != TimeInt::STATIC).then(|| index.0.as_i64()),
                    |p| p.source_time,
                ),
                source_row_id: value_source
                    .map_or_else(|| index.1.to_string(), |p| p.source_row_id.clone()),
                source_dtype: dtype(&tensor.buffer).into(),
                source_value_count: count,
                abscissa_truncated: count - effective,
                rgba,
                x_range,
                y_range,
                reduced,
            });
        }
        Ok(charts)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn tensor(values: Vec<f64>) -> TensorData {
        TensorData::new(vec![values.len() as u64], TensorBuffer::F64(values.into()))
    }
    #[test]
    fn actual_sdk_left_edges_last_width_short_abscissa_negative_and_clear() -> Result<()> {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("bars_source").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time_sequence("frame", 0);
        rec.log(
            "bars",
            &a::BarChart::new(tensor(vec![4.0, -2.0, 8.0, f64::NAN]))
                .with_abscissa(tensor(vec![10.0, -3.0, 2.0, 5.0]))
                .with_widths([2.0, -1.0])
                .with_color([11, 22, 33, 144]),
        )?;
        rec.set_time_sequence("frame", 10);
        rec.log("bars", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in memory.take() {
            hub.ingest(&msg)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let paths = vec![(5, "bars".into())];
        let first = hub.bar_charts_at(&store, "frame", 0, &paths, None, 100)?;
        let c = &first[0];
        assert_eq!(c.rgba, [11, 22, 33, 144]);
        assert_eq!(c.reduced.invalid_count, 1);
        assert_eq!(c.reduced.bars.len(), 3);
        assert_eq!(c.reduced.bars[0].center(), 11.0);
        assert_eq!(c.reduced.bars[1].width, -1.0);
        assert_eq!(c.reduced.bars[2].width, -1.0);
        let mut styles = std::collections::BTreeMap::from([(
            "bars".to_owned(),
            BarStyleOverride {
                widths: Some(vec![4.0, -2.0]),
                rgba: Some([70, 80, 90, 123]),
                fallback: false,
            },
        )]);
        let styled =
            hub.bar_charts_at_with_styles(&store, "frame", 0, &paths, None, 100, &styles)?;
        assert_eq!(styled[0].rgba, [70, 80, 90, 123]);
        assert_eq!(styled[0].reduced.bars[0].width, 4.0);
        assert_eq!(styled[0].reduced.bars[2].width, -2.0);
        styles.get_mut("bars").unwrap().fallback = true;
        assert_eq!(
            serde_json::to_value(&first)?,
            serde_json::to_value(
                hub.bar_charts_at_with_styles(&store, "frame", 0, &paths, None, 100, &styles)?
            )?
        );

        assert!(
            hub.bar_charts_at(&store, "frame", 10, &paths, None, 100)?
                .is_empty()
        );
        assert_eq!(
            serde_json::to_value(&first)?,
            serde_json::to_value(hub.bar_charts_at(&store, "frame", 0, &paths, None, 100)?)?
        );
        Ok(())
    }
}
#[cfg(all(test, feature = "volumes"))]
mod numeric_tests {
    use super::*;
    #[test]
    fn sdk_all_eleven_native_types_static_sources_and_short_abscissa() -> Result<()> {
        let buffers = vec![
            TensorBuffer::U8(vec![1u8, 2, 3].into()),
            TensorBuffer::U16(vec![1u16, 2, 3].into()),
            TensorBuffer::U32(vec![1u32, 2, 3].into()),
            TensorBuffer::U64(vec![1u64, 2, u64::MAX].into()),
            TensorBuffer::I8(vec![-1i8, 2, 3].into()),
            TensorBuffer::I16(vec![-1i16, 2, 3].into()),
            TensorBuffer::I32(vec![-1i32, 2, 3].into()),
            TensorBuffer::I64(vec![-1i64, 2, i64::MIN].into()),
            TensorBuffer::F16(
                vec![
                    half::f16::from_f32(-1.5),
                    half::f16::from_f32(2.0),
                    half::f16::NAN,
                ]
                .into(),
            ),
            TensorBuffer::F32(vec![-1.5f32, 2.0, 3.25].into()),
            TensorBuffer::F64(vec![-1.5f64, 2.0, 3.25].into()),
        ];
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("bars_numeric").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time_sequence("frame", 0);
        let expected = buffers
            .iter()
            .map(|b| {
                (
                    dtype(b).to_owned(),
                    (0..len(b)).map(|i| scalar(b, i)).collect::<Vec<_>>(),
                )
            })
            .collect::<Vec<_>>();
        for (i, buffer) in buffers.into_iter().enumerate() {
            rec.log_static(
                format!("type{i}"),
                &a::BarChart::new(TensorData::new(vec![1, 3, 1], buffer)),
            )?;
        }
        rec.log(
            "short",
            &a::BarChart::new(TensorData::new(
                vec![3],
                TensorBuffer::U8(vec![3u8, 4, 5].into()),
            ))
            .with_abscissa(TensorData::new(
                vec![2],
                TensorBuffer::U8(vec![7u8, 9].into()),
            )),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for msg in memory.take() {
            hub.ingest(&msg)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        for (i, (dtype, expected)) in expected.iter().enumerate() {
            let charts = hub.bar_charts_at(
                &store,
                "frame",
                0,
                &[(i as u32, format!("type{i}"))],
                None,
                100,
            )?;
            let chart = &charts[0];
            assert!(chart.source_time.is_none());
            assert_eq!(&chart.source_dtype, dtype);
            for b in &chart.reduced.bars {
                assert_eq!(b.value, expected[b.source_index as usize]);
            }
        }
        let charts = hub.bar_charts_at(&store, "frame", 0, &[(33, "short".into())], None, 100)?;
        assert_eq!(charts[0].reduced.bars.len(), 2);
        assert_eq!(charts[0].reduced.bars[1].left, 9.0);
        Ok(())
    }
}
