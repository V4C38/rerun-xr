//! Source diagnostics are regular recorded entities, so filters/visibility/clears apply.
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes::TextDocument, components::Text};
pub fn reason(db: &EntityDb, query: &LatestAtQuery, path: &EntityPath) -> Option<String> {
    let descriptor = TextDocument::descriptor_text().component;
    let latest = db.latest_at(query, path, [descriptor]);
    let values = latest.component_batch::<Text>(descriptor)?;
    let text = values.first()?.0.as_str();
    if text.len() > 64 * 1024 {
        return None;
    }
    let value: serde_json::Value = serde_json::from_str(text).ok()?;
    if !matches!(
        value["kind"].as_str()?,
        "ros_channel_card" | "ros_marker_diagnostic" | "ros_author_calibration"
    ) {
        return None;
    }
    let reason = value["reason"].as_str()?;
    Some(
        format!(
            "ROS {}{}: {}",
            value["topic"].as_str().unwrap_or("source"),
            value["schema"]
                .as_str()
                .map(|s| format!(" ({s})"))
                .unwrap_or_default(),
            reason
        )
        .chars()
        .take(4096)
        .collect(),
    )
}

pub fn provenance(
    db: &EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Option<serde_json::Value> {
    for name in [
        super::SOURCE_COMPONENT,
        super::marker_geometry::MARKER_COMPONENT,
    ] {
        let component = re_types_core::ComponentIdentifier::from(name);
        let latest = db.latest_at(query, path, [component]);
        if let Some(values) = latest.component_batch::<Text>(component)
            && let Some(text) = values
                .first()
                .map(|v| v.0.as_str())
                .filter(|text| text.len() <= 64 * 1024)
            && let Ok(value) = serde_json::from_str::<serde_json::Value>(text)
        {
            return Some(value);
        }
    }
    None
}
