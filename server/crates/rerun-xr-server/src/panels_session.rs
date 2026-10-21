//! Complete rich panel request boundary. ClientSession owns cloned registries and
//! negotiated extension; this helper never mutates source time or subscription.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::{
    StoreHub,
    text_panels::{LogCursor, LogFilter},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::collections::BTreeSet;
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TextLogRequest {
    pub view_id: u32,
    pub request_id: u64,
    pub store_id: String,
    pub timeline: String,
    pub t: i64,
    pub limit: usize,
    #[serde(default)]
    pub levels: Vec<String>,
    #[serde(default)]
    pub filter: String,
    #[serde(default)]
    pub before: Option<LogCursor>,
    #[serde(default)]
    pub after: Option<LogCursor>,
}
#[allow(clippy::too_many_arguments)]
pub fn textlog(
    hub: &StoreHub,
    request: &TextLogRequest,
    current_store: &str,
    current_timeline: &str,
    window: [i64; 2],
    view_id: u32,
    subscribed: bool,
    paths: &[(u32, String)],
) -> Result<Value> {
    ensure!(
        request.store_id == current_store && request.timeline == current_timeline,
        "Stale log source/timeline"
    );
    ensure!(
        request.view_id == view_id && subscribed,
        "Log panel is hidden or unknown"
    );
    ensure!(
        (1..=256).contains(&request.limit)
            && request.levels.len() <= 32
            && request.filter.len() <= 256,
        "Log page limits exceeded"
    );
    ensure!(
        request.t >= window[0] && request.t <= window[1],
        "Log cursor outside source range"
    );
    let selected = request
        .levels
        .iter()
        .map(|s| s.to_uppercase())
        .collect::<BTreeSet<_>>();
    ensure!(
        selected.len() == request.levels.len()
            && selected.iter().all(|s| !s.is_empty() && s.len() <= 64),
        "Invalid log severity filter"
    );
    let known = paths.iter().map(|(id, _)| *id).collect::<BTreeSet<_>>();
    for cursor in [&request.before, &request.after].into_iter().flatten() {
        ensure!(
            known.contains(&cursor.entity_idx),
            "Log page token references another source"
        );
    }
    let filter = LogFilter {
        levels: selected,
        text: request.filter.clone(),
        paths: BTreeSet::new(),
    };
    let page = hub.text_log_page(
        current_store,
        current_timeline,
        paths,
        window,
        request.t,
        request.before.as_ref(),
        request.after.as_ref(),
        &filter,
        request.limit,
    )?;
    let mut response = serde_json::to_value(page)?;
    let object = response
        .as_object_mut()
        .context("Invalid log page object")?;
    object.insert("type".into(), json!("textlog"));
    object.insert("store_id".into(), json!(current_store));
    object.insert("timeline".into(), json!(current_timeline));
    object.insert("view_id".into(), json!(request.view_id));
    object.insert("request_id".into(), json!(request.request_id));
    ensure!(
        serde_json::to_vec(&response)?.len() <= 2 * 1024 * 1024,
        "Log response exceeds2MiB"
    );
    Ok(response)
}
/// Extract channel classes directly from recorded SDK component descriptors;
/// source-generated ROS cards are not duplicated as ordinary document panels.
pub fn text_sources(hub: &StoreHub, store: &str) -> Result<(Vec<String>, Vec<String>)> {
    let inventory = hub.inventory();
    let recording = inventory
        .as_array()
        .context("Invalid inventory")?
        .iter()
        .find(|v| v["store_id"].as_str() == Some(store))
        .context("Unknown recording")?;
    let entities = recording["entities"]
        .as_object()
        .context("Missing entity inventory")?;
    let (mut logs, mut docs) = (vec![], vec![]);
    for (path, descriptors) in entities {
        let descriptors = descriptors
            .as_array()
            .context("Invalid component inventory")?;
        let contains = |prefix: &str| {
            descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.starts_with(prefix))
        };
        if contains("rerun.archetypes.TextLog:") {
            logs.push(path.clone());
        }
        if contains("rerun.archetypes.TextDocument:")
            && !descriptors
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.ends_with(":rerunxr.ros_source") || d.ends_with(":rerunxr.ros_marker"))
        {
            docs.push(path.clone());
        }
    }
    Ok((logs, docs))
}

/// A source failure is a visible view state, never a fabricated source document.
pub fn diagnostic(
    entity_idx: u32,
    view_id: u32,
    path: &str,
    rate_class: &str,
    error: impl std::fmt::Display,
) -> Value {
    let text = error.to_string();
    let mut end = text.len().min(4096);
    while !text.is_char_boundary(end) {
        end -= 1;
    }
    json!({"entity_idx":entity_idx,"view_id":view_id,"kind":"panel_diagnostic","blob_ids":[],"params":{"rate_class":rate_class,"entity_path":path,"reason":&text[..end]}})
}
