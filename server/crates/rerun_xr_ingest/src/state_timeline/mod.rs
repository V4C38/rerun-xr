//! Bounded categorical state intervals, matching pinned Rerun phase construction.
//! Source query/paging and presentation modules retain original entity/lane identities.
#[cfg(feature = "paging")]
mod paged;
mod source;
use anyhow::{Context, Result, ensure};
use serde::Serialize;
pub use source::{StateGroup, StatePanel, StateStyleOverride};
pub const MAX_LANES: usize = 128;
pub const MAX_EVENTS: usize = 32768;
pub const MAX_LABEL_BYTES: usize = 4096;
pub const MAX_TEXT_BYTES: usize = 2 * 1024 * 1024;
#[derive(Clone, Debug)]
pub struct StateRow {
    pub time: i64,
    pub row_id: u128,
    pub labels: Vec<Option<String>>,
}
#[derive(Clone, Debug)]
pub struct Configuration {
    pub value: String,
    pub label: Option<String>,
    pub rgba: Option<[u8; 4]>,
    pub visible: bool,
}
#[derive(Clone, Debug, Serialize, PartialEq)]
pub struct PhaseContent {
    pub value: String,
    pub label: String,
    pub rgba: [u8; 4],
}
fn is_false(value: &bool) -> bool {
    !*value
}
#[derive(Clone, Debug, Serialize, PartialEq)]
pub struct Phase {
    #[serde(skip_serializing_if = "is_false")]
    pub source_static: bool,
    /// Original transition row identity; display clipping never creates a new source row.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source_row_id: Option<String>,
    /// Draw bounds clipped to the requested window, in exact timeline units.
    pub start: i64,
    pub end: i64,
    /// Unclipped original transition bounds; None end means ongoing.
    pub source_start: Option<i64>,
    pub source_end: Option<i64>,
    pub content: Option<PhaseContent>,
}
#[derive(Clone, Debug, Serialize)]
pub struct Lane {
    pub source_instance: u32,
    pub phases: Vec<Phase>,
}
const PALETTE: [[u8; 4]; 8] = [
    [76, 175, 80, 255],
    [255, 183, 77, 255],
    [66, 165, 245, 255],
    [239, 83, 80, 255],
    [171, 71, 188, 255],
    [38, 198, 218, 255],
    [255, 241, 118, 255],
    [141, 110, 99, 255],
];
pub fn color_for_value(value: &str) -> [u8; 4] {
    PALETTE[re_log_types::hash::Hash64::hash(value).hash64() as usize % PALETTE.len()]
}
fn content(value: String, configuration: &[Configuration]) -> Option<PhaseContent> {
    if let Some(style) = configuration.iter().find(|entry| entry.value == value) {
        return style.visible.then(|| PhaseContent {
            label: style
                .label
                .as_ref()
                .filter(|label| !label.is_empty())
                .cloned()
                .unwrap_or_else(|| value.clone()),
            rgba: style.rgba.unwrap_or_else(|| color_for_value(&value)),
            value,
        });
    }
    Some(PhaseContent {
        label: value.clone(),
        rgba: color_for_value(&value),
        value,
    })
}
/// Rows include the original latest-before bootstrap and first-after row. Clears
/// are original (time,RowId) events and never synthetic per-lane source rows.
pub fn lanes(
    rows: &[StateRow],
    clears: &[(i64, u128)],
    configuration: &[Configuration],
    instance_count: usize,
    window: [i64; 2],
) -> Result<Vec<Lane>> {
    lanes_with_provenance(rows, clears, configuration, instance_count, window, false)
}
pub fn lanes_with_provenance(
    rows: &[StateRow],
    clears: &[(i64, u128)],
    configuration: &[Configuration],
    instance_count: usize,
    window: [i64; 2],
    provenance: bool,
) -> Result<Vec<Lane>> {
    ensure!(window[0] <= window[1], "Reversed state window");
    ensure!(
        (1..=MAX_LANES).contains(&instance_count),
        "State lane bound exceeded"
    );
    ensure!(
        rows.len()
            .checked_add(clears.len())
            .is_some_and(|n| n <= MAX_EVENTS),
        "State event bound exceeded; narrow visible window"
    );
    ensure!(
        configuration.len() <= 1024,
        "State configuration exceeds bounded control table"
    );
    let mut input_bytes = 0usize;
    for row in rows {
        ensure!(
            row.labels.len() <= MAX_LANES,
            "State source array exceeds lane bound"
        );
        for label in row.labels.iter().flatten() {
            ensure!(
                label.len() <= MAX_LABEL_BYTES,
                "State source text exceeds bounded label"
            );
            input_bytes = input_bytes
                .checked_add(label.len())
                .ok_or_else(|| anyhow::anyhow!("State source text overflow"))?;
            ensure!(
                input_bytes <= MAX_TEXT_BYTES,
                "State source text budget exceeded; narrow window"
            );
        }
    }
    let mut config_bytes = 0usize;
    for entry in configuration {
        config_bytes = config_bytes
            .checked_add(entry.value.len() + entry.label.as_ref().map_or(0, String::len))
            .ok_or_else(|| anyhow::anyhow!("State configuration text overflow"))?;
        ensure!(
            config_bytes <= MAX_TEXT_BYTES,
            "State configuration text exceeds aggregate budget"
        );
        ensure!(
            entry.value.len() <= MAX_LABEL_BYTES
                && entry
                    .label
                    .as_ref()
                    .is_none_or(|s| s.len() <= MAX_LABEL_BYTES),
            "State configuration label exceeds limit"
        );
    }
    let mut result = Vec::with_capacity(instance_count);
    let mut phase_total = 0usize;
    let mut output_bytes = 0usize;
    for instance in 0..instance_count {
        let mut events = rows
            .iter()
            .map(|row| {
                (
                    row.time,
                    row.row_id,
                    row.labels
                        .get(instance)
                        .cloned()
                        .flatten()
                        .filter(|label| !label.is_empty()),
                )
            })
            .chain(clears.iter().map(|&(t, id)| (t, id, None)))
            .collect::<Vec<_>>();
        events.sort_by_key(|(time, id, _)| (*time, *id));
        let mut phases: Vec<(i64, u128, Option<String>)> = Vec::new();
        for (time, row_id, event) in events {
            if let Some(last) = phases.last_mut()
                && last.0 == time
            {
                last.1 = row_id;
                last.2 = event;
                continue;
            }
            if event.is_none() && phases.last().is_none_or(|(_, _, last)| last.is_none()) {
                continue;
            }
            if let (Some((_, _, Some(previous))), Some(next)) = (phases.last(), &event)
                && previous == next
            {
                continue;
            }
            phases.push((time, row_id, event));
        }
        if phases.first().is_some_and(|(_, _, value)| value.is_none()) {
            phases.remove(0);
        }
        let mut output = Vec::new();
        for (i, (source_start, row_id, value)) in phases.iter().enumerate() {
            let source_end = phases.get(i + 1).map(|(time, _, _)| *time);
            if *source_start > window[1] || source_end.is_some_and(|end| end <= window[0]) {
                continue;
            }
            let start = (*source_start).max(window[0]);
            let end = source_end.unwrap_or(window[1]).min(window[1]);
            let content = value
                .clone()
                .and_then(|value| content(value, configuration));
            if let Some(content) = &content {
                output_bytes = output_bytes
                    .checked_add(content.value.len() + content.label.len())
                    .ok_or_else(|| anyhow::anyhow!("State output text overflow"))?;
                ensure!(
                    output_bytes <= MAX_TEXT_BYTES,
                    "State response text budget exceeded; narrow window"
                );
            }
            let source_row_id = provenance.then(|| re_chunk::RowId::from_u128(*row_id).to_string());
            output_bytes = output_bytes
                .checked_add(source_row_id.as_ref().map_or(0, String::len))
                .context("State provenance text overflow")?;
            ensure!(
                output_bytes <= MAX_TEXT_BYTES,
                "State response provenance exceeds text budget"
            );
            output.push(Phase {
                source_static: provenance && *source_start == i64::MIN,
                source_row_id,
                start,
                end,
                source_start: Some(*source_start),
                source_end,
                content,
            });
        }
        phase_total = phase_total
            .checked_add(output.len())
            .ok_or_else(|| anyhow::anyhow!("State phase count overflow"))?;
        ensure!(
            phase_total <= MAX_EVENTS,
            "State phase response exceeds bound; narrow window or lane selection"
        );
        result.push(Lane {
            source_instance: instance as u32,
            phases: output,
        });
    }
    Ok(result)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn row(time: i64, id: u128, values: &[Option<&str>]) -> StateRow {
        StateRow {
            time,
            row_id: id,
            labels: values.iter().map(|v| v.map(str::to_owned)).collect(),
        }
    }
    #[test]
    fn exact_original_boundaries_bootstrap_null_clear_and_independent_lanes() -> Result<()> {
        let rows = [
            row(-10, 1, &[Some("idle"), Some("ready")]),
            row(5, 2, &[Some("run"), None]),
            row(12, 3, &[Some("run"), Some("")]),
            row(25, 4, &[Some("stop"), Some("done")]),
        ];
        let a = lanes(&rows, &[(15, 5)], &[], 2, [0, 20])?;
        assert_eq!(
            a[0].phases
                .iter()
                .map(|v| (
                    v.start,
                    v.end,
                    v.source_start,
                    v.source_end,
                    v.content.as_ref().map(|v| v.value.as_str())
                ))
                .collect::<Vec<_>>(),
            [
                (0, 5, Some(-10), Some(5), Some("idle")),
                (5, 15, Some(5), Some(15), Some("run")),
                (15, 20, Some(15), Some(25), None)
            ]
        );
        assert_eq!(a[1].phases.len(), 2);
        assert_eq!(a[1].phases[1].start, 5);
        assert!(a[1].phases[1].content.is_none());
        Ok(())
    }
    #[test]
    fn duplicate_rows_configuration_first_match_gaps_and_short_defaults() -> Result<()> {
        let rows = [
            row(0, 1, &[Some("a")]),
            row(3, 2, &[Some("b")]),
            row(3, 4, &[Some("a")]),
            row(4, 5, &[Some("hidden")]),
        ];
        let config = [
            Configuration {
                value: "a".into(),
                label: Some("".into()),
                rgba: Some([1, 2, 3, 4]),
                visible: true,
            },
            Configuration {
                value: "a".into(),
                label: Some("wrong last".into()),
                rgba: None,
                visible: false,
            },
            Configuration {
                value: "hidden".into(),
                label: None,
                rgba: None,
                visible: false,
            },
        ];
        let a = lanes(&rows, &[], &config, 1, [0, 10])?;
        assert_eq!(a[0].phases[0].content.as_ref().unwrap().label, "a");
        assert_eq!(a[0].phases[0].content.as_ref().unwrap().rgba, [1, 2, 3, 4]);
        assert!(a[0].phases.last().unwrap().content.is_none());
        assert_eq!(color_for_value("a"), color_for_value("a"));
        Ok(())
    }
    #[test]
    fn empty_windows_keep_lanes_and_i64_endpoints_never_overflow() -> Result<()> {
        let a = lanes(&[], &[], &[], 3, [i64::MIN, i64::MAX])?;
        assert_eq!(a.len(), 3);
        assert!(a.iter().all(|v| v.phases.is_empty()));
        let b = lanes(
            &[row(i64::MIN, 1, &[Some("on")]), row(i64::MAX, 2, &[None])],
            &[],
            &[],
            1,
            [i64::MIN, i64::MAX],
        )?;
        assert_eq!(b[0].phases[0].source_end, Some(i64::MAX));
        Ok(())
    }
}
