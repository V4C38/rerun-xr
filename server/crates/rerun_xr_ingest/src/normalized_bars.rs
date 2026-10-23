//! Full source vectors for arbitrary offline BarChart windows. Conversion matches native f64 bars.
use crate::{
    StoreHub,
    normalized_plots::{ComponentRow, Rows},
    panel_query as q,
};
use anyhow::{Context, Result, ensure};
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use serde::Serialize;

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct BarSource {
    pub entity_idx: u32,
    pub path: String,
}
#[derive(Clone, Debug, Serialize)]
pub struct BarDescriptor {
    pub entity_idx: u32,
    pub entity_path: String,
    pub component: String,
    pub encoding: String,
    pub default_rgba: [u8; 4],
}
impl StoreHub {
    pub fn visit_normalized_bar_components(
        &self,
        store: &str,
        timeline: &str,
        sources: &[BarSource],
        window: [i64; 2],
        mut visitor: impl FnMut(BarDescriptor, &mut Rows<'_>) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            sources.len() <= 64 && window[0] <= window[1],
            "Invalid normalized bar query"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown normalized bar recording")?;
        let timeline = recording
            .query_timelines()
            .into_keys()
            .find(|n| n.as_str() == timeline)
            .context("Unknown normalized bar timeline")?;
        for source in sources {
            let path = EntityPath::from(source.path.as_str());
            let descriptor = |component: String, encoding: &str| BarDescriptor {
                entity_idx: source.entity_idx,
                entity_path: source.path.clone(),
                component,
                encoding: encoding.into(),
                default_rgba: crate::bar_charts::source::auto_color(&path),
            };
            for (component, is_values) in [
                (a::BarChart::descriptor_values().component, true),
                (a::BarChart::descriptor_abscissa().component, false),
            ] {
                let rows = q::rows::<c::TensorData>(
                    &recording.db,
                    timeline,
                    &path,
                    component,
                    window,
                    true,
                )?;
                let mut rows = rows.into_iter().map(|((time, id), values)| {
                    let tensor = values.first().map(|v| &v.0);
                    let count = if let Some(tensor) = tensor {
                        if is_values {
                            crate::bar_charts::source::validate(tensor)?
                        } else {
                            crate::bar_charts::source::len(&tensor.buffer)
                        }
                    } else {
                        0
                    };
                    ensure!(
                        count <= crate::bar_charts::MAX_SOURCE_BARS,
                        "Normalized bar vector exceeds one million cells"
                    );
                    let mut bytes = Vec::with_capacity(8 + count * 8);
                    bytes.extend((count as u32).to_le_bytes());
                    bytes.extend(u32::from(tensor.is_some()).to_le_bytes());
                    if let Some(tensor) = tensor {
                        for i in 0..count {
                            bytes.extend(
                                crate::bar_charts::source::scalar(&tensor.buffer, i).to_le_bytes(),
                            );
                        }
                    }
                    Ok(ComponentRow {
                        time,
                        row_id: id.as_u128(),
                        values: bytes,
                    })
                });
                visitor(descriptor(component.to_string(), "f64_tensor"), &mut rows)?;
            }
            let component = a::BarChart::descriptor_widths().component;
            let mut widths =
                q::rows::<c::Length>(&recording.db, timeline, &path, component, window, true)?
                    .into_iter()
                    .map(|((time, id), values)| {
                        ensure!(
                            values.len() <= crate::bar_charts::MAX_SOURCE_BARS,
                            "Normalized bar widths exceed bound"
                        );
                        let mut bytes = Vec::with_capacity(4 + values.len() * 8);
                        bytes.extend((values.len() as u32).to_le_bytes());
                        for v in values {
                            bytes.extend(f64::from(v.0.0).to_le_bytes());
                        }
                        Ok(ComponentRow {
                            time,
                            row_id: id.as_u128(),
                            values: bytes,
                        })
                    });
            visitor(descriptor(component.to_string(), "f64"), &mut widths)?;
            let component = a::BarChart::descriptor_color().component;
            let mut colors =
                q::rows::<c::Color>(&recording.db, timeline, &path, component, window, true)?
                    .into_iter()
                    .map(|((time, id), values)| {
                        let mut bytes = Vec::with_capacity(4 + values.len() * 4);
                        bytes.extend(u32::try_from(values.len())?.to_le_bytes());
                        for v in values {
                            bytes.extend(v.0.0.to_be_bytes());
                        }
                        Ok(ComponentRow {
                            time,
                            row_id: id.as_u128(),
                            values: bytes,
                        })
                    });
            visitor(descriptor(component.to_string(), "rgba8"), &mut colors)?;
            let mut clears = q::clears(&recording.db, timeline, &path, window)?
                .into_iter()
                .map(|(time, id)| {
                    Ok(ComponentRow {
                        time,
                        row_id: id.as_u128(),
                        values: vec![1, 0, 0, 0, 1],
                    })
                });
            visitor(
                descriptor("RerunXR:effective_clear".into(), "bool"),
                &mut clears,
            )?;
        }
        Ok(())
    }
}
