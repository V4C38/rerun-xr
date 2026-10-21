//! A query-only clock for timeless recordings. No source chunks, row times or RowIds are changed.
use serde::Serialize;
pub const STATIC_TIMELINE: &str = "@static_navigation";
#[derive(Debug, Clone, Serialize)]
pub struct NavigationClock {
    pub kind: &'static str,
    pub source: &'static str,
    pub label: &'static str,
    pub playback: bool,
    pub stepping: bool,
}
impl NavigationClock {
    pub fn static_recording() -> Self {
        Self {
            kind: "static",
            source: "derived_ui",
            label: "Static recording · navigation only",
            playback: false,
            stepping: false,
        }
    }
}
impl crate::Recording {
    /// Existing extractors need a query TimelineName even for static latest-at lookups.
    /// This map is temporary query context; EntityDb's original clock inventory stays empty.
    pub(crate) fn query_timelines(
        &self,
    ) -> std::collections::BTreeMap<re_log_types::TimelineName, re_log_types::Timeline> {
        let mut timelines = self.db.timelines();
        if timelines.is_empty() {
            let clock = re_log_types::Timeline::new_sequence(STATIC_TIMELINE);
            timelines.insert(*clock.name(), clock);
        }
        timelines
    }
}
