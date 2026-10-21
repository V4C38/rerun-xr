//! Decoder-credit reads and fallback jobs own separate bounded source-page loans.
use crate::{ClientSession, paging_session::FileOwner};
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::paging::{
    budget::PageCharge,
    snapshot::{PageCache, QuerySnapshot},
};
use std::sync::Arc;
#[derive(Default)]
pub(crate) struct VideoPages {
    cache: Option<PageCache>,
    native: Option<Arc<PageCharge>>,
    native_bytes: u64,
}
struct DecodeLoan {
    _pages: Arc<dyn Send + Sync>,
    _active: Arc<dyn Send + Sync>,
    _work: Arc<PageCharge>,
}
pub(crate) struct VideoRead {
    pub snapshot: Option<QuerySnapshot>,
    pub loan: Arc<dyn Send + Sync>,
}
impl VideoPages {
    /// Queued encoded samples survive the individual ACK/source query. Their
    /// maximum copy/wire overlap is charged for the entire active stream set.
    pub fn configure(&mut self, owner: &FileOwner, client: &ClientSession) -> Result<()> {
        let Some(source) = owner.source() else {
            return Ok(());
        };
        let bytes = (client.native_videos.len() as u64)
            .checked_mul(24 * 1024 * 1024)
            .context("Native queue admission overflow")?;
        if bytes != self.native_bytes {
            let next = if bytes == 0 {
                None
            } else {
                Some(source.budget.reserve(bytes)?)
            };
            self.native = next;
            self.native_bytes = bytes;
        }
        if client.native_videos.is_empty() && client.fallback_videos.is_empty() {
            self.cache = None;
        }
        Ok(())
    }
    #[allow(clippy::too_many_arguments)]
    pub async fn prepare(
        &mut self,
        owner: &FileOwner,
        client: &ClientSession,
        path: &str,
        from: Option<usize>,
        fallback: bool,
        source_time: i64,
        active: (u64, Arc<dyn Send + Sync>),
    ) -> Result<Option<VideoRead>> {
        let Some(source) = owner.source() else {
            return Ok(None);
        };
        let ticket = owner.source_ticket();
        // Charge bounded packet-query sets and overlapping manifest results
        // through page preparation; they are not part of the encoded queue.
        let _planning = source.budget.reserve(16 * 1024 * 1024)?;
        let plan = owner.with_metadata(|metadata| {
            source.video_page_plan(
                metadata,
                client.time,
                client.store.as_deref().context("No video source")?,
                &client.timeline,
                path,
                source_time,
                from,
                fallback,
                &ticket,
            )
        })?;
        if self.cache.is_none() {
            self.cache = Some(PageCache::new(
                source.clone(),
                source.budget.limit().min(256 * 1024 * 1024),
            )?)
        }
        let snapshot = if let Some(plan) = plan {
            Some(
                self.cache
                    .as_mut()
                    .expect("configured")
                    .prepare(&plan, &ticket)
                    .await?,
            )
        } else {
            None
        };
        let pages = snapshot.as_ref().map_or_else(
            || Arc::new(()) as Arc<dyn Send + Sync>,
            QuerySnapshot::page_loan,
        );
        let page_bytes = snapshot
            .as_ref()
            .map_or(0, QuerySnapshot::resident_chunk_bytes);
        // Fallback owns up to64MiB encoded samples plus native decoder/output
        // work; source-derived model copies may outlive either query snapshot.
        let bytes = if fallback {
            128u64
                .checked_mul(1024 * 1024)
                .and_then(|bytes| {
                    active
                        .0
                        .checked_add(page_bytes)
                        .and_then(|source| source.checked_mul(4))
                        .and_then(|source| bytes.checked_add(source))
                })
                .context("JPEG job admission overflow")?
        } else {
            65536
        };
        ensure!(
            bytes <= source.budget.limit(),
            "Video job working set exceeds shared replay memory allowance"
        );
        let work = source.budget.reserve(bytes)?;
        Ok(Some(VideoRead {
            snapshot,
            loan: Arc::new(DecodeLoan {
                _pages: pages,
                _active: active.1,
                _work: work,
            }),
        }))
    }
}
