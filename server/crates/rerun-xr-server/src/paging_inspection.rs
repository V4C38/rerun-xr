//! Independent offered-epoch source reads; no playback seek or worker cancellation.
use crate::paging_session::FileOwner;
use anyhow::{Context, Result};
use rerun_xr_ingest::{StoreHub, paging::snapshot::PageCache};
use std::sync::Arc;
/// Membership/offer expiry must be validated by the selection owner first.
/// The caller's offered sample time, not current cursor, selects original rows.
#[allow(clippy::too_many_arguments)]
pub(crate) async fn query<T>(
    owner: &Arc<FileOwner>,
    store: &str,
    timeline: &str,
    sample_time: i64,
    path: &str,
    operation: impl FnOnce(&StoreHub) -> Result<T>,
) -> Result<T> {
    let source = owner.source().context("Inspection source is not paged")?;
    let ticket = owner.source_ticket();
    let plan = owner.with_metadata(|metadata| {
        source.inspection_page_plan(metadata, store, timeline, sample_time, path, &ticket)
    })?;
    let mut cache = PageCache::new(source.clone(), source.budget.limit().min(256 * 1024 * 1024))?;
    let mut snapshot = cache.prepare(&plan, &ticket).await?;
    // Source pages are independently charged by PageCache. The bounded preview
    // DTO/formatting allowance stays admitted through the source call.
    let _preview = source.budget.reserve(2 * 1024 * 1024)?;
    snapshot.run(|hub| operation(hub))
}
