//! Bounded source-component extraction for prepared interactive plots.
//! Uses the same indexed row/clear queries as rich_series; no window-specific styling is baked in.
use crate::{
    StoreHub, panel_query as q,
    rich_series::{PlotKind, PlotSource},
};
use anyhow::{Context, Result, ensure};
use re_entity_db::EntityDb;
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{archetypes, components as c};
use re_types_core::{Component, ComponentIdentifier};
use serde::Serialize;

#[derive(Clone, Debug, Serialize)]
pub struct ComponentDescriptor {
    pub entity_idx: u32,
    pub entity_path: String,
    pub source_kind: PlotKind,
    pub component: String,
    pub encoding: String,
    pub default_rgba: [u8; 4],
}
pub struct ComponentRow {
    pub time: i64,
    pub row_id: u128,
    pub values: Vec<u8>,
}
pub type Rows<'a> = dyn Iterator<Item = Result<ComponentRow>> + 'a;
const MAX_BYTES: usize = 8 * 1024 * 1024;

#[allow(clippy::too_many_arguments)]
fn emit<C: Component + Clone>(
    db: &EntityDb,
    timeline: TimelineName,
    path: &EntityPath,
    component: ComponentIdentifier,
    window: [i64; 2],
    bootstrap: bool,
    source: &PlotSource,
    encoding: &str,
    encode: impl Fn(C, &mut Vec<u8>) -> Result<()>,
    visitor: &mut impl FnMut(ComponentDescriptor, &mut Rows<'_>) -> Result<()>,
) -> Result<()> {
    let rows = q::rows::<C>(db, timeline, path, component, window, bootstrap)?;
    let descriptor = ComponentDescriptor {
        entity_idx: source.entity_idx,
        entity_path: source.path.clone(),
        source_kind: source.kind,
        component: component.to_string(),
        encoding: encoding.into(),
        default_rgba: crate::annotations::entity_color(path),
    };
    let mut rows = rows.into_iter().map(|((time, row_id), values)| {
        let mut bytes = u32::try_from(values.len())?.to_le_bytes().to_vec();
        for value in values {
            encode(value, &mut bytes)?;
            ensure!(bytes.len() <= MAX_BYTES, "Normalized plot row exceeds8MiB");
        }
        Ok(ComponentRow {
            time,
            row_id: row_id.as_u128(),
            values: bytes,
        })
    });
    visitor(descriptor, &mut rows)
}
fn text(value: &str, bytes: &mut Vec<u8>) -> Result<()> {
    ensure!(
        value.len() <= 4096,
        "Plot text exceeds normalized string bound"
    );
    bytes.extend((value.len() as u32).to_le_bytes());
    bytes.extend(value.as_bytes());
    Ok(())
}
impl StoreHub {
    #[allow(clippy::too_many_arguments)]
    pub fn visit_normalized_plot_components(
        &self,
        store: &str,
        timeline: &str,
        sources: &[PlotSource],
        window: [i64; 2],
        mut visitor: impl FnMut(ComponentDescriptor, &mut Rows<'_>) -> Result<()>,
    ) -> Result<()> {
        ensure!(
            window[0] <= window[1] && sources.len() <= 64,
            "Invalid normalized plot query"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown normalized plot recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown normalized plot timeline")?;
        for source in sources {
            let path = EntityPath::from(source.path.as_str());
            let measured = source.kind == PlotKind::Measurements;
            let prefix = if measured {
                "Measurements"
            } else if source.kind == PlotKind::Points {
                "SeriesPoints"
            } else {
                "SeriesLines"
            };
            let values = if measured {
                archetypes::Measurements::descriptor_values().component
            } else {
                archetypes::Scalars::descriptor_scalars().component
            };
            macro_rules! stream {
                ($ty:ty,$component:expr,$bootstrap:expr,$encoding:expr,$encode:expr) => {
                    emit::<$ty>(
                        &recording.db,
                        name,
                        &path,
                        $component,
                        window,
                        $bootstrap,
                        source,
                        $encoding,
                        $encode,
                        &mut visitor,
                    )?;
                };
            }
            stream!(
                c::Scalar,
                values,
                false,
                "f64",
                |v: c::Scalar, b: &mut Vec<u8>| {
                    b.extend(v.0.0.to_le_bytes());
                    Ok(())
                }
            );
            stream!(
                c::Color,
                q::component(prefix, "colors"),
                true,
                "rgba8",
                |v: c::Color, b: &mut Vec<u8>| {
                    b.extend(v.0.to_array());
                    Ok(())
                }
            );
            stream!(
                c::StrokeWidth,
                q::component(prefix, "widths"),
                true,
                "f32",
                |v: c::StrokeWidth, b: &mut Vec<u8>| {
                    b.extend(v.0.0.to_le_bytes());
                    Ok(())
                }
            );
            stream!(
                c::Name,
                q::component(prefix, "names"),
                true,
                "utf8",
                |v: c::Name, b: &mut Vec<u8>| text(v.0.as_str(), b)
            );
            stream!(
                c::Unit,
                q::component(prefix, "units"),
                true,
                "utf8",
                |v: c::Unit, b: &mut Vec<u8>| text(v.0.as_str(), b)
            );
            stream!(
                c::Visible,
                q::component(prefix, "visible_series"),
                true,
                "bool",
                |v: c::Visible, b: &mut Vec<u8>| {
                    b.push(u8::from(bool::from(v.0)));
                    Ok(())
                }
            );
            stream!(
                c::InterpolationMode,
                q::component(prefix, "interpolation_mode"),
                true,
                "u8",
                |v: c::InterpolationMode, b: &mut Vec<u8>| {
                    b.push(v as u8);
                    Ok(())
                }
            );
            stream!(
                c::AggregationPolicy,
                q::component(prefix, "aggregation_policy"),
                true,
                "u8",
                |v: c::AggregationPolicy, b: &mut Vec<u8>| {
                    b.push(v as u8);
                    Ok(())
                }
            );
            stream!(
                c::MarkerShape,
                q::component(prefix, "markers"),
                true,
                "u8",
                |v: c::MarkerShape, b: &mut Vec<u8>| {
                    b.push(v as u8);
                    Ok(())
                }
            );
            stream!(
                c::MarkerSize,
                q::component(prefix, "marker_sizes"),
                true,
                "f32",
                |v: c::MarkerSize, b: &mut Vec<u8>| {
                    b.extend(v.0.0.to_le_bytes());
                    Ok(())
                }
            );
            if measured {
                stream!(
                    c::Variance,
                    archetypes::Measurements::descriptor_variances().component,
                    false,
                    "f64",
                    |v: c::Variance, b: &mut Vec<u8>| {
                        b.extend(v.0.0.to_le_bytes());
                        Ok(())
                    }
                );
            }
            let descriptor = ComponentDescriptor {
                entity_idx: source.entity_idx,
                entity_path: source.path.clone(),
                source_kind: source.kind,
                component: "RerunXR:effective_clear".into(),
                encoding: "bool".into(),
                default_rgba: crate::annotations::entity_color(&path),
            };
            let mut clear = q::clears(&recording.db, name, &path, window)?
                .into_iter()
                .map(|(time, row)| {
                    Ok(ComponentRow {
                        time,
                        row_id: row.as_u128(),
                        values: vec![1, 0, 0, 0, 1],
                    })
                });
            visitor(descriptor, &mut clear)?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::BTreeMap;
    type Streams = BTreeMap<(u32, String, String), BTreeMap<(i64, u128), Vec<u8>>>;
    fn collect(
        hub: &StoreHub,
        store: &str,
        sources: &[PlotSource],
        window: [i64; 2],
        out: &mut Streams,
    ) -> Result<()> {
        hub.visit_normalized_plot_components(
            store,
            "recording",
            sources,
            window,
            |descriptor, rows| {
                let stream = out
                    .entry((
                        descriptor.entity_idx,
                        descriptor.component,
                        descriptor.encoding,
                    ))
                    .or_default();
                for row in rows {
                    let row = row?;
                    if let Some(previous) =
                        stream.insert((row.time, row.row_id), row.values.clone())
                    {
                        assert_eq!(previous, row.values, "Bootstrap changed a source row");
                    }
                }
                Ok(())
            },
        )
    }
    #[test]
    fn actual_sdk_normalized_rows_preserve_paged_styles_variance_gaps_and_clears() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in crate::rich_panels_fixture::fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let sources = [
            PlotSource {
                entity_idx: 7,
                path: "/signals/pressure".into(),
                kind: PlotKind::Measurements,
            },
            PlotSource {
                entity_idx: 8,
                path: "/signals/lines".into(),
                kind: PlotKind::Scalars,
            },
            PlotSource {
                entity_idx: 9,
                path: "/signals/points".into(),
                kind: PlotKind::Points,
            },
        ];
        let base = crate::rich_panels_fixture::BASE;
        let step = 10_000_003;
        let mut whole = Streams::new();
        collect(
            &hub,
            &store,
            &sources,
            [base, base + 159 * step],
            &mut whole,
        )?;
        let mut paged = Streams::new();
        for first in [0, 40, 80, 120] {
            collect(
                &hub,
                &store,
                &sources,
                [base + first * step, base + (first + 39) * step],
                &mut paged,
            )?;
        }
        assert_eq!(whole, paged);
        let data = &whole[&(8, "Scalars:scalars".into(), "f64".into())];
        assert_eq!(data.len(), 160);
        let (_, bytes) = data
            .iter()
            .find(|((t, _), _)| *t == base + 32 * step)
            .unwrap();
        assert!(f64::from_le_bytes(bytes[4..12].try_into()?).is_nan());
        let colors = &whole[&(8, "SeriesLines:colors".into(), "rgba8".into())];
        assert_eq!(
            &colors.first_key_value().unwrap().1[4..8],
            &[0xff, 0x30, 0x30, 0xff]
        );
        let clear = &whole[&(8, "RerunXR:effective_clear".into(), "bool".into())];
        assert_eq!(clear.len(), 1);
        assert_eq!(clear.first_key_value().unwrap().0.0, base + 80 * step);
        let static_names = &whole[&(9, "SeriesPoints:names".into(), "utf8".into())];
        assert!(static_names.keys().all(|(t, _)| *t == i64::MIN));
        // At an empty interior window, styling bootstraps but measurements/variance do not.
        let mut interior = Streams::new();
        collect(
            &hub,
            &store,
            &sources[..1],
            [base + 10 * step + 1, base + 10 * step + 2],
            &mut interior,
        )?;
        assert!(interior[&(7, "Measurements:values".into(), "f64".into())].is_empty());
        assert!(interior[&(7, "Measurements:variances".into(), "f64".into())].is_empty());
        assert_eq!(
            interior[&(7, "Measurements:names".into(), "utf8".into())].len(),
            1
        );
        Ok(())
    }
}
