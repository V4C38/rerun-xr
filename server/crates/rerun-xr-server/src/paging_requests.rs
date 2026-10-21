//! Separately requested panel pages retain the same bounded rich-panel semantics
//! as eager replay. Merely displaying a log panel never loads this history.
use crate::{ClientSession, panels_session};
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::paging::{
    budget::PageTicket,
    plan::{PageEntity, PagePlan},
    snapshot::PageCache,
    source::PagedSource,
};
use serde_json::Value;
use std::{collections::BTreeSet, sync::Arc};
pub async fn textlog(
    source: Arc<PagedSource>,
    client: ClientSession,
    request: panels_session::TextLogRequest,
    ticket: PageTicket,
) -> Result<Value> {
    ticket.check()?;
    let mut metadata = source.metadata()?;
    let compiled = source.with_metadata(&mut metadata, &ticket, |hub| {
        ensure!(
            client.store.as_deref() == Some(request.store_id.as_str())
                && client.timeline == request.timeline,
            "Stale log source/timeline"
        );
        let layout = client.layout.as_ref().context("No log layout")?;
        ensure!(
            client.visible && client.subscribed.contains(&request.view_id),
            "Log panel is hidden"
        );
        let paths = layout
            .text_log_views
            .iter()
            .find(|(id, _)| *id == request.view_id)
            .map(|(_, paths)| paths)
            .context("Unknown log view")?;
        ensure!(paths.len() <= 256, "Log source membership exceeds bound");
        let range = hub
            .timeline_info(&request.store_id)?
            .into_iter()
            .find(|timeline| timeline.name == request.timeline)
            .context("Unknown log timeline")?
            .range;
        PagePlan {
            store: request.store_id.clone(),
            timeline: request.timeline.clone(),
            cursor: request.t,
            entities: paths
                .iter()
                .map(|path| PageEntity {
                    path: path.clone(),
                    spatial: false,
                    range: Some(range),
                    sample_times: vec![],
                })
                .collect(),
            origins: BTreeSet::new(),
            class_caps: vec![10],
        }
        .compile(&source, hub, &ticket)
    })?;
    let mut cache = PageCache::new(source.clone(), 256 * 1024 * 1024)?;
    let mut snapshot = cache.prepare(&compiled, &ticket).await?;
    // Existing source APIs cap log scans at100k rows/32MiB, output256rows/1MiB.
    // Reserve conversion maps/strings before the bounded source call. Overlarge
    // histories fail explicitly, preserving eager compatibility limits.
    let conversion = source.budget.reserve(128 * 1024 * 1024)?;
    tokio::task::spawn_blocking(move || {
        let _conversion = conversion;
        snapshot.run(|hub| client.textlog(hub, &request))
    })
    .await?
}
