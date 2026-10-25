//! Finite-file source owner and latest-request-wins extraction worker. No page
//! I/O or geometry extraction runs while the shared metadata hub is locked.
use crate::{ClientSession, StoreHub};
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::paging::{
    budget::{PageBudget, PageCharge, PageGeneration, PageTicket},
    plan::{CompiledPage, PageEntity, PagePlan},
    snapshot::{PageCache, QuerySnapshot},
    source::{PagedSource, PagingLimits, PagingProgress},
};
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet},
    path::PathBuf,
    sync::{Arc, Mutex},
};
use tokio::sync::{mpsc, watch};
pub struct FileOwner {
    pub metadata: Arc<Mutex<StoreHub>>,
    pub progress: Arc<Mutex<PagingProgress>>,
    ready: Mutex<Option<Arc<PagedSource>>>,
    finished: std::sync::atomic::AtomicBool,
    generation: PageGeneration,
    ticket: PageTicket,
}
impl FileOwner {
    #[cfg(test)]
    pub fn start(path: PathBuf, cache: PathBuf, budget: Arc<PageBudget>) -> Arc<Self> {
        Self::start_with_limits(path, cache, budget, PagingLimits::default())
    }
    pub fn start_with_limits(
        path: PathBuf,
        cache: PathBuf,
        budget: Arc<PageBudget>,
        limits: PagingLimits,
    ) -> Arc<Self> {
        Self::start_with_policy(path, cache, budget, limits, true)
    }
    pub(crate) fn start_preparation(
        path: PathBuf,
        cache: PathBuf,
        budget: Arc<PageBudget>,
        limits: PagingLimits,
        allow_eager: bool,
    ) -> Arc<Self> {
        Self::start_with_policy(path, cache, budget, limits, allow_eager)
    }
    fn start_with_policy(
        path: PathBuf,
        cache: PathBuf,
        budget: Arc<PageBudget>,
        limits: PagingLimits,
        allow_eager: bool,
    ) -> Arc<Self> {
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let owner = Arc::new(Self {
            metadata: Arc::new(Mutex::new(StoreHub::default())),
            progress: Arc::new(Mutex::new(PagingProgress {
                phase: "opening",
                ..Default::default()
            })),
            ready: Mutex::new(None),
            finished: std::sync::atomic::AtomicBool::new(false),
            generation,
            ticket,
        });
        let worker = owner.clone();
        tokio::spawn(async move {
            let result = async {
                let source = PagedSource::open(
                    &path,
                    &cache,
                    budget,
                    limits,
                    &worker.ticket,
                    worker.progress.clone(),
                )
                .await?;
                let hub = if let Some(source) = &source {
                    let mut metadata = source.metadata()?;
                    source.with_metadata(&mut metadata, &worker.ticket, |hub| {
                        for store in hub.catalog().into_iter().filter(|entry| entry.recording) {
                            for timeline in hub
                                .timeline_info(&store.store_id)?
                                .into_iter()
                                .filter(|timeline| timeline.navigation.is_none())
                            {
                                hub.timeline_density(
                                    &store.store_id,
                                    &timeline.name,
                                    rerun_xr_ingest::density::DEFAULT_BINS,
                                )?;
                            }
                        }
                        Ok(())
                    })?;
                    metadata
                } else {
                    ensure!(
                        allow_eager,
                        "Footerless RRD preparation requires explicitly enabled eager compatibility"
                    );
                    let path = path.clone();
                    tokio::task::spawn_blocking(move || rerun_xr_ingest::open_rrd(&path)).await??
                };
                *worker
                    .metadata
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Paged metadata poisoned"))? = hub;
                *worker
                    .ready
                    .lock()
                    .map_err(|_| anyhow::anyhow!("Paged readiness poisoned"))? = source;
                Ok::<_, anyhow::Error>(())
            }
            .await;
            let mut progress = worker.progress.lock().unwrap_or_else(|p| p.into_inner());
            match result {
                Ok(()) => {
                    progress.phase = if worker.ready.lock().unwrap().is_some() {
                        "ready"
                    } else {
                        "eager_compatibility"
                    };
                }
                Err(error) => {
                    progress.phase = "failed";
                    progress.reason = Some(format!("{error:#}").chars().take(4096).collect());
                }
            }
            worker
                .finished
                .store(true, std::sync::atomic::Ordering::Release);
        });
        owner
    }
    pub fn finished(&self) -> bool {
        self.finished.load(std::sync::atomic::Ordering::Acquire)
    }
    pub fn source(&self) -> Option<Arc<PagedSource>> {
        self.ready.lock().unwrap_or_else(|p| p.into_inner()).clone()
    }
    pub fn state(&self) -> Value {
        let mut progress = self
            .progress
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .clone();
        if let Some(source) = self.source() {
            progress.resident_bytes = source.budget.used();
            progress.peak_bytes = source.budget.peak();
        }
        json!({"type":"replay_state","state":if progress.phase=="failed"{"failed"}else if self.finished(){"ready"}else{"loading"},"mode":if self.source().is_some(){"paged"}else if progress.phase=="eager_compatibility"{"eager"}else{"discovering"},"progress":progress})
    }
    pub fn with_metadata<T>(
        &self,
        operation: impl FnOnce(&mut StoreHub) -> Result<T>,
    ) -> Result<T> {
        ensure!(
            self.finished(),
            "Finite source is still preparing its replay index"
        );
        let mut hub = self
            .metadata
            .lock()
            .map_err(|_| anyhow::anyhow!("Paged metadata poisoned"))?;
        if let Some(source) = self.source() {
            source.with_metadata(&mut hub, &self.ticket, operation)
        } else {
            operation(&mut hub)
        }
    }
    pub(crate) fn source_ticket(&self) -> PageTicket {
        self.ticket.clone()
    }
    pub fn cancel(&self) {
        self.generation.cancel();
    }
}
#[derive(Clone)]
pub struct Job {
    revision: u64,
    pub ticket: PageTicket,
    pub candidate: ClientSession,
    pub plan: CompiledPage,
    pub leading: Vec<Value>,
    cursor_intent: bool,
    replan: bool,
}
pub struct Prepared {
    revision: u64,
    pub ticket: PageTicket,
    pub candidate: ClientSession,
    pub frames: Vec<Value>,
    snapshot: QuerySnapshot,
    memory: Arc<PageCharge>,
}
pub struct Completed {
    pub network_request: Option<u64>,
    pub rate_request: Option<u64>,
    pub ticket: PageTicket,
    pub result: Result<Prepared>,
}
#[derive(Clone)]
struct PendingCursor {
    store: Option<String>,
    timeline: String,
    time: i64,
    activation: u64,
    revision: u64,
}
impl PendingCursor {
    fn same_source(&self, client: &ClientSession) -> bool {
        self.store == client.store
            && self.timeline == client.timeline
            && self.activation == client.activation_generation
    }
}
pub struct Worker {
    pub owner: Arc<FileOwner>,
    commands: watch::Sender<Option<Arc<Job>>>,
    pub results: mpsc::Receiver<Completed>,
    pub prefetch: watch::Receiver<Option<Arc<crate::paging_prefetch::Prefetched>>>,
    published: watch::Sender<Option<std::sync::Weak<PageCharge>>>,
    generation: PageGeneration,
    ticket: PageTicket,
    desired: Option<ClientSession>,
    requested_revision: u64,
    committed_revision: u64,
    explicit_job: Option<Arc<Job>>,
    pending_cursor: Option<PendingCursor>,
    active: Option<QuerySnapshot>,
    active_memory: Option<Arc<PageCharge>>,
    committed: Arc<Mutex<Option<ClientSession>>>,
    reset_video: bool,
}
impl Worker {
    pub fn new(owner: Arc<FileOwner>) -> Result<Self> {
        let source = owner.source().context("Source has no paged recording")?;
        let (tx, mut commands) = watch::channel::<Option<Arc<Job>>>(None);
        let (results, receiver) = mpsc::channel(1);
        let (prefetch, prefetch_receiver) = watch::channel(None);
        let (published, mut publication) =
            watch::channel::<Option<std::sync::Weak<PageCharge>>>(None);
        let generation = PageGeneration::default();
        let ticket = generation.next();
        let worker_source = source.clone();
        let worker_owner = owner.clone();
        let committed = Arc::new(Mutex::new(None::<ClientSession>));
        let latest = committed.clone();
        tokio::spawn(async move {
            let cache_allowance = source
                .limits
                .chunk_bytes
                .max(256 * 1024 * 1024)
                .min(source.budget.limit());
            let mut cache =
                PageCache::new(source, cache_allowance).expect("Validated page allowance");
            let mut speculation_diagnostic = false;
            while commands.changed().await.is_ok() {
                // Cancellation-only controls also release optional hints.
                prefetch.send_if_modified(|value| value.take().is_some());
                let Some(job) = commands.borrow_and_update().clone() else {
                    continue;
                };
                let ticket = job.ticket.clone();
                let mut planned_job = job.clone();
                let mut _network_retry_memory = None;
                let result = loop {
                    let job = planned_job.clone();
                    let result = async {
                    ticket.check()?;
                    // The latest completed delivery may be newer than the queued
                    // cursor. Its retained shape rows must be materialized before
                    // inheritance, rather than guessed from current source pages.
                    let mut delivery = job.candidate.clone();
                    if let Some(previous) = latest.lock()
                        .map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))?.as_ref() {
                        inherit_delivery(&mut delivery, previous);
                    }
                    let mut plan = if job.replan {worker_owner.with_metadata(|hub|plan(&job.candidate,hub,&worker_source))?}else{job.plan.clone()};
                    worker_owner.with_metadata(|hub| crate::paging_placements::augment(
                        &delivery, hub, &worker_source, &mut plan, &ticket))?;
                    let reconstruction_started = std::time::Instant::now();
                    let mut snapshot = cache.prepare(&plan, &ticket).await?;
                    // The metadata preflight cannot read Clear payloads. Resolve
                    // them in the admitted snapshot, then load the exact corrected
                    // owner grid (e.g. the first Transform after a reduced-grid clear).
                    let prior_chunks = plan.chunks.clone();
                    snapshot.run(|hub| crate::paging_placements::augment(
                        &delivery, hub, &worker_source, &mut plan, &ticket))?;
                    if plan.chunks != prior_chunks {
                        drop(snapshot);
                        snapshot = cache.prepare(&plan, &ticket).await?;
                    }
                    if std::env::var_os("RERUN_XR_PAGING_TRACE").is_some() {
                        eprintln!("Paged admission: used={} source_pages={} cached_pages={} working={} previous_application={}", worker_source.budget.used(), snapshot.resident_chunk_bytes(), cache.resident_bytes(), working_admission(&snapshot, &job.candidate)?, latest.lock().map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))?.as_ref().and_then(|client| client.paging_lease.as_ref()).map_or(0, |lease| lease.bytes()));
                    }
                    if std::env::var_os("RERUN_XR_REPLAY_TRACE").is_some() {
                        eprintln!("ReplayStage reconstruction cursor={} elapsed_us={}", job.candidate.time, reconstruction_started.elapsed().as_micros());
                    }
                    let memory = cache
                        .reserve_working(working_admission(&snapshot, &job.candidate)?, &ticket)?;
                    let job = job.clone();
                    let source = worker_source.clone();
                    let latest = latest.clone();
                    tokio::task::spawn_blocking(move || {
                        let mut candidate = job.candidate.clone();
                        candidate.network.paged_sampling=true;
                        // Historical wire frames are optional. Bound them to a small
                        // share of the source budget so sustained playback cannot
                        // consume the arena needed by the next complete scene.
                        // Current visible frames retain their independent hard cap.
                        candidate.blob_history_limit = candidate.blob_history_limit.min(
                            (source.budget.limit() / 32).min(256 * 1024 * 1024) as usize);
                        if let Some(previous) = latest
                            .lock()
                            .map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))?
                            .as_ref()
                        {
                            inherit_delivery(&mut candidate, previous);
                        }
                        let conversion_started = std::time::Instant::now();
                        let working=crate::network::WorkingArena::new(memory);
                        candidate.network.working=Some(working.clone());
                        let mut frames = job.leading.clone();
                        frames.extend(
                            snapshot.run(|hub| scene_admitted(&mut candidate, hub, &source))?,
                        );
                        candidate.network.working=None;
                        let mut memory=working.finish()?;
                        if std::env::var_os("RERUN_XR_REPLAY_TRACE").is_some() {
                            eprintln!("ReplayStage conversion cursor={} elapsed_us={}", candidate.time, conversion_started.elapsed().as_micros());
                        }
                        candidate.extraction_scope = None;
                        candidate.network.paged_sampling=false;
                        candidate.graph.advance_only = false;
                        job.ticket.check()?;
                        let retained = retained_application_bytes(&candidate, &snapshot.hub)?;
                        ensure!(
                            retained <= memory.bytes(),
                            "Converted scene exceeds its admitted working set"
                        );
                        let arena=Arc::get_mut(&mut memory).context("Unpublished application lease is shared")?;
                        arena.shrink_to(retained)?;
                        candidate.blobs.admit(arena)?;
                        candidate.paging_lease = Some(memory.clone());
                        Ok(Prepared {
                            revision: job.revision,
                            ticket: job.ticket.clone(),
                            candidate,
                            frames,
                            snapshot,
                            memory,
                        })
                    })
                    .await?
                  }.await;
                    if let Err(error) = &result
                        && (error.is::<rerun_xr_ingest::paging::budget::PageAdmissionError>()
                            || error.to_string().contains("Network working memory limit"))
                        && let Some(account) = &planned_job.candidate.network.account
                        && account.outbound_pending()
                    {
                        // A writer owns releasable bytes. Wait on its actual lease return;
                        // a cloned watch receiver observes cancellation without consuming
                        // the authoritative latest request from the outer worker loop.
                        let mut obsolete = commands.clone();
                        tokio::select! {_=account.wait_for_release()=>{},_=obsolete.changed()=>{}}
                        continue;
                    }
                    if let Err(error) = &result
                        && crate::network::paged_retry_allowed(&planned_job.candidate, error)
                    {
                        // Account the replacement Job before cloning its owned caches.
                        // The previous private snapshot has already been dropped.
                        let bytes = match worker_owner.with_metadata(|hub| {
                            retained_application_bytes(&planned_job.candidate, hub)
                        }) {
                            Ok(bytes) => bytes,
                            Err(error) => break Err(error),
                        };
                        let charge = match cache.reserve_working(bytes, &ticket) {
                            Ok(charge) => charge,
                            Err(error) => break Err(error),
                        };
                        let mut next = (*planned_job).clone();
                        if crate::network::reduce_paged(&mut next.candidate) {
                            next.plan = match worker_owner
                                .with_metadata(|hub| plan(&next.candidate, hub, &worker_source))
                            {
                                Ok(plan) => plan,
                                Err(error) => break Err(error),
                            };
                            planned_job = Arc::new(next);
                            _network_retry_memory = Some(charge);
                            continue;
                        }
                    }
                    break result;
                };
                let result = result.and_then(|prepared| {
                    let headroom = crate::network::delivery_headroom(&prepared.candidate)?;
                    if headroom > 0
                        && let Some(account) = &prepared.candidate.network.account
                    {
                        let missing = account.workspace_missing(headroom);
                        if missing > 0 {
                            account.grow_workspace(cache.reserve_working(missing, &ticket)?);
                        }
                    }
                    Ok(prepared)
                });
                let publication_lease =
                    result.as_ref().ok().map(|prepared| prepared.memory.clone());
                let speculative = result
                    .as_ref()
                    .ok()
                    .filter(|prepared| prepared.candidate.replay_prefetch)
                    .map(|prepared| (prepared.candidate.clone(), prepared.frames.clone()));
                if ticket.check().is_err() {
                    continue;
                }
                let network_request = job.candidate.network.request_id.filter(|id| {
                    latest.lock().ok().and_then(|state| {
                        state.as_ref().and_then(|client| client.network.request_id)
                    }) != Some(*id)
                });
                if results
                    .send(Completed {
                        network_request,
                        rate_request: job
                            .leading
                            .iter()
                            .find(|frame| frame["type"] == "rate")
                            .and_then(|frame| frame["request_id"].as_u64()),
                        ticket,
                        result,
                    })
                    .await
                    .is_err()
                {
                    break;
                }
                // Sending into the result queue does not release the old socket
                // presentation. Await its commit/discard acknowledgement before
                // either another current query or optional speculation can reserve.
                if let Some(lease) = publication_lease {
                    let weak = Arc::downgrade(&lease);
                    if publication
                        .wait_for(|value| {
                            value
                                .as_ref()
                                .is_some_and(|value| std::sync::Weak::ptr_eq(value, &weak))
                        })
                        .await
                        .is_err()
                    {
                        break;
                    }
                }
                if let Some((base, primary)) = speculative {
                    match crate::paging_prefetch::prepare(
                        &worker_owner,
                        &mut cache,
                        &job,
                        &base,
                        &primary,
                        &commands,
                    )
                    .await
                    {
                        Ok(Some(batch)) => {
                            prefetch.send_replace(Some(Arc::new(batch)));
                        }
                        Err(error)
                            if error.is::<rerun_xr_ingest::paging::budget::PageCancelled>() => {}
                        Err(error) if !speculation_diagnostic => {
                            eprintln!("Paged speculation deferred: {error:#}");
                            speculation_diagnostic = true;
                        }
                        _ => {}
                    }
                }
            }
        });
        Ok(Self {
            owner,
            commands: tx,
            results: receiver,
            prefetch: prefetch_receiver,
            published,
            generation,
            ticket,
            desired: None,
            requested_revision: 0,
            committed_revision: 0,
            explicit_job: None,
            pending_cursor: None,
            active: None,
            active_memory: None,
            committed,
            reset_video: false,
        })
    }
    /// Explicit seeks, source/view changes and manual budgets invalidate older
    /// extraction. Validation and page-plan construction precede cancellation.
    pub fn submit(&mut self, candidate: ClientSession, leading: Vec<Value>) -> Result<()> {
        self.offer(candidate, leading, true, true)
    }
    pub fn submit_controls(
        &mut self,
        candidate: ClientSession,
        leading: Vec<Value>,
        cursor_intent: bool,
    ) -> Result<()> {
        self.offer(candidate, leading, true, cursor_intent)
    }
    /// Playback offers replace only the one waiting target. They do not cancel
    /// the running query every 33ms: that would starve any extraction taking
    /// longer than a display tick, leaving a large recording permanently blank.
    pub fn advance(&mut self, candidate: ClientSession, leading: Vec<Value>) -> Result<()> {
        self.offer(candidate, leading, false, false)
    }
    pub fn desired(&self) -> Option<&ClientSession> {
        self.desired.as_ref()
    }
    pub fn has_active_front(&self) -> bool {
        self.active.is_some()
    }
    /// Stop on the committed epoch without another source/working reservation.
    /// Old jobs lose their tickets; queued settings remain desired, never falsely
    /// become part of the visible scene. A pending explicit seek retains its target.
    pub fn pause_front(&mut self, front: &ClientSession) -> Result<()> {
        ensure!(self.active.is_some(), "No admitted visible front to pause");
        let mut committed = self
            .committed
            .lock()
            .map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))?;
        let previous = committed.as_ref().context("No committed replay state")?;
        ensure!(
            previous.store == front.store
                && previous.timeline == front.timeline
                && previous.time == front.time
                && previous.activation_generation == front.activation_generation,
            "Pause differs from committed visible epoch"
        );
        ensure!(
            front
                .playback
                .as_ref()
                .is_some_and(|clock| !clock.playing())
                && !front.follow_live,
            "Pause front clock is not stopped"
        );
        let pending_explicit = self.explicit_job.clone();
        let revision = self
            .requested_revision
            .checked_add(1)
            .context("Replay request revision exhausted")?;
        let mut desired = pending_explicit
            .as_ref()
            .map(|job| job.candidate.clone())
            .or_else(|| self.desired.clone())
            .unwrap_or_else(|| front.clone());
        if desired.store == front.store
            && desired.timeline == front.timeline
            && desired.activation_generation == front.activation_generation
        {
            if pending_explicit
                .as_ref()
                .is_none_or(|job| !job.cursor_intent)
            {
                desired.time = front.time;
            }
            desired.link_intent = front.link_intent;
        }
        let cursor_target = self
            .pending_cursor
            .as_ref()
            .filter(|target| target.same_source(&desired))
            .cloned();
        if let Some(target) = &cursor_target {
            desired.time = target.time;
        }
        crate::control_request::freeze_at_front(&mut desired)?;
        self.ticket = self.generation.next();
        self.requested_revision = revision;
        if let Some(previous) = pending_explicit {
            let pending = Arc::new(Job {
                revision,
                ticket: self.ticket.clone(),
                candidate: desired.clone(),
                plan: previous.plan.clone(),
                cursor_intent: cursor_target.is_some(),
                replan: !previous.cursor_intent || previous.candidate.time != desired.time,
                leading: previous
                    .leading
                    .iter()
                    .filter(|frame| {
                        !matches!(frame["type"].as_str(), Some("time" | "audio_target"))
                    })
                    .cloned()
                    .collect(),
            });
            if let Some(target) = &mut self.pending_cursor {
                target.revision = revision;
            }
            self.explicit_job = Some(pending.clone());
            self.commands.send_replace(Some(pending));
        } else {
            self.explicit_job = None;
            self.committed_revision = revision;
            if self
                .pending_cursor
                .as_ref()
                .is_some_and(|target| revision >= target.revision)
            {
                self.pending_cursor = None;
            }
            self.commands.send_replace(None);
        }
        self.desired = Some(desired);
        *committed = Some(front.clone());
        Ok(())
    }
    pub fn presentation_current(&self) -> bool {
        self.desired.is_some()
            && self.active.is_some()
            && self.requested_revision == self.committed_revision
    }
    pub fn ticket(&self) -> PageTicket {
        self.ticket.clone()
    }
    pub fn request_video_reset(&mut self) {
        self.reset_video = true;
    }
    pub fn take_video_reset(&mut self) -> bool {
        std::mem::take(&mut self.reset_video)
    }
    pub fn reject(&mut self) {
        self.ticket = self.generation.next();
        self.desired = None;
        self.explicit_job = None;
        self.pending_cursor = None;
        self.reset_video = false;
        self.commands.send_replace(None);
    }
    /// Commit both presentation data and its page loans atomically. Ancillary
    /// video/source requests continue against this exact per-client snapshot,
    /// never a different client's visible pages or the virtual metadata hub.
    pub fn commit(&mut self, prepared: Prepared) -> Result<(ClientSession, Vec<Value>)> {
        if let Err(error) = prepared.ticket.check() {
            let weak = Arc::downgrade(&prepared.memory);
            drop(prepared);
            self.published.send_replace(Some(weak));
            return Err(error);
        }
        let Prepared {
            revision,
            candidate,
            frames,
            mut snapshot,
            memory,
            ..
        } = prepared;
        snapshot.renew_lease(self.owner.ticket.clone())?;
        *self
            .committed
            .lock()
            .map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))? =
            Some(candidate.clone());
        self.committed_revision = revision;
        if self
            .pending_cursor
            .as_ref()
            .is_some_and(|target| revision >= target.revision)
        {
            self.pending_cursor = None;
        }
        if self
            .explicit_job
            .as_ref()
            .is_some_and(|pending| revision >= pending.revision)
        {
            self.explicit_job = None;
        }
        self.active = Some(snapshot);
        self.active_memory = Some(memory);
        Ok((candidate, frames))
    }
    /// Called after the socket replaces its current model, before any awaited
    /// sends. Speculation must not reserve against both old and new models.
    pub fn publication_ready(&self) {
        self.published
            .send_replace(self.active_memory.as_ref().map(Arc::downgrade));
    }
    pub fn discard(&self, completed: Completed) {
        let weak = completed
            .result
            .as_ref()
            .ok()
            .map(|prepared| Arc::downgrade(&prepared.memory));
        drop(completed);
        if let Some(weak) = weak {
            self.published.send_replace(Some(weak));
        }
    }
    pub fn synchronize_selection(&mut self, client: &ClientSession) -> Result<()> {
        let mut committed = self
            .committed
            .lock()
            .map_err(|_| anyhow::anyhow!("Committed replay state poisoned"))?;
        if let Some(previous) = committed
            .as_mut()
            .filter(|previous| previous.store == client.store)
        {
            previous
                .selection_offers
                .inherit_replay(&client.selection_offers);
        }
        if let Some(desired) = self
            .desired
            .as_mut()
            .filter(|desired| desired.store == client.store)
        {
            desired
                .selection_offers
                .inherit_replay(&client.selection_offers);
        }
        Ok(())
    }
    pub fn active_page_loan(&self, paths: &[&str]) -> Result<(u64, Arc<dyn Send + Sync>)> {
        let snapshot = self
            .active
            .as_ref()
            .context("Paged presentation is not ready")?;
        Ok(snapshot.page_loan_for(paths))
    }
    pub fn with_active<T>(
        &mut self,
        operation: impl FnOnce(&mut StoreHub) -> Result<T>,
    ) -> Result<T> {
        self.active
            .as_mut()
            .context("Paged presentation is not ready")?
            .run(operation)
    }
    fn offer(
        &mut self,
        mut candidate: ClientSession,
        leading: Vec<Value>,
        supersede: bool,
        cursor_intent: bool,
    ) -> Result<()> {
        let source = self.owner.source().context("Paged source not ready")?;
        let plan = self
            .owner
            .with_metadata(|hub| plan(&candidate, hub, &source))?;
        if supersede || self.ticket.check().is_err() {
            self.ticket = self.generation.next();
        }
        // Queued targets carry controls, not an older 256MiB wire cache. The
        // actual worker inherits delivery history from the latest committed
        // model immediately before extraction, retaining its matching lease.
        candidate.blobs = Arc::new(crate::shared_blob::BlobMap::new());
        candidate.blob_recency.clear();
        candidate.scene_parts = Arc::new(Default::default());
        candidate.scene_pinholes = Arc::new(Vec::new());
        candidate.volume_encoded.clear();
        candidate.tensor_encoded.clear();
        candidate.paging_lease = None;
        let revision = self
            .requested_revision
            .checked_add(1)
            .context("Replay request revision exhausted")?;
        let mut desired = candidate.clone();
        // Extraction scope and derived graph ticks belong to one job, never to
        // the persistent control target copied by later seeks/playback requests.
        desired.extraction_scope = None;
        desired.graph.advance_only = false;
        self.desired = Some(desired);
        self.requested_revision = revision;
        let job = Arc::new(Job {
            revision,
            ticket: self.ticket.clone(),
            candidate,
            plan,
            leading,
            cursor_intent,
            replan: false,
        });
        if supersede {
            if cursor_intent {
                self.pending_cursor = Some(PendingCursor {
                    store: job.candidate.store.clone(),
                    timeline: job.candidate.timeline.clone(),
                    time: job.candidate.time,
                    activation: job.candidate.activation_generation,
                    revision,
                });
            }
            self.explicit_job = Some(job.clone());
        }
        self.commands.send_replace(Some(job));
        Ok(())
    }
    pub fn cancel(&self) {
        self.generation.cancel();
    }
}
impl Drop for Worker {
    fn drop(&mut self) {
        self.generation.cancel();
    }
}
pub(crate) fn plan(
    client: &ClientSession,
    hub: &mut StoreHub,
    source: &PagedSource,
) -> Result<CompiledPage> {
    if let Some(plan) = recorded_plan(client, hub, source)? {
        return Ok(plan);
    }
    let store = client.store.as_ref().context("No paged recording")?;
    let source_paths = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.store_id == *store)
        .context("Unknown paged recording")?
        .entities;
    let spatial = client.visible && (client.layout.is_none() || client.subscribed.contains(&0));
    let mut paths = BTreeMap::<String, PageEntity>::new();
    let (_, recording) = hub
        .recordings()
        .find(|(id, _)| id.to_string() == *store)
        .context("Missing source metadata")?;
    if spatial {
        for path in &source_paths {
            let path_key = re_log_types::EntityPath::parse_forgiving(path);
            let engine = recording.db.storage_engine();
            let schema = engine.store().schema();
            let spatial_source = schema
                .all_components_for_entity(&path_key)
                .into_iter()
                .flatten()
                .filter_map(|&component| schema.entity_component_descriptor(&path_key, component))
                .any(|descriptor| {
                    if descriptor.component.as_str() == "rerunxr.ros_source" {
                        return true;
                    }
                    let name = descriptor
                        .archetype
                        .as_ref()
                        .map(ToString::to_string)
                        .unwrap_or_default();
                    [
                        "Points3D",
                        "Mesh3D",
                        "Asset3D",
                        "Boxes3D",
                        "Ellipsoids3D",
                        "Capsules3D",
                        "Cylinders3D",
                        "Cones3D",
                        "Arrows3D",
                        "LineStrips3D",
                        "GridMap",
                        "VoxelGridMap",
                        "Volume3D",
                        "GaussianSplats3D",
                        "AssetSplat3D",
                        "Pinhole",
                        "DepthImage",
                        "EncodedDepthImage",
                        "Text3D",
                        "Image",
                        "EncodedImage",
                        "SegmentationImage",
                        "VideoStream",
                        "AssetVideo",
                        "VideoFrameReference",
                    ]
                    .iter()
                    .any(|kind| name.ends_with(&format!(".{kind}")))
                });
            if spatial_source {
                paths.insert(
                    path.clone(),
                    PageEntity {
                        path: path.clone(),
                        spatial: true,
                        range: None,
                        sample_times: vec![],
                    },
                );
            }
        }
    }
    if client.visible
        && let Some(layout) = &client.layout
    {
        for view in &layout.data_views {
            if client.subscribed.contains(&view.view_id) {
                paths.entry(view.path.clone()).or_insert(PageEntity {
                    path: view.path.clone(),
                    spatial: false,
                    range: if view.class == "Map" {
                        client
                            .recorded_plan
                            .as_ref()
                            .and_then(|p| {
                                p.views
                                    .get(&crate::recorded_views::delivery_view(view.view_id))
                            })
                            .and_then(|v| v.entity_ranges.get(&view.path))
                            .copied()
                            .flatten()
                    } else {
                        None
                    },
                    sample_times: vec![],
                });
            }
        }
        for (view, path) in layout
            .image_views
            .iter()
            .chain(&layout.depth_views)
            .chain(&layout.video_views)
        {
            if client.subscribed.contains(view) {
                paths.entry(path.clone()).or_insert(PageEntity {
                    path: path.clone(),
                    spatial: false,
                    range: None,
                    sample_times: vec![],
                });
            }
        }
        for view in &layout.plot_views {
            if !client.subscribed.contains(&view.view_id) {
                continue;
            }
            let info = hub
                .timeline_info(store)?
                .into_iter()
                .find(|info| info.name == client.timeline)
                .context("Missing plot timeline")?;
            let sources = view
                .paths
                .iter()
                .map(|path| (client.entities[path], path.clone()))
                .collect::<Vec<_>>();
            let range = if client.rich_series {
                let rich = hub.rich_plot_sources(store, &sources)?;
                hub.rich_series_time_range(store, &client.timeline, &rich)?
            } else {
                hub.series_time_range(store, &client.timeline, &sources)?
            }
            .unwrap_or(info.range);
            let duration = if info.time_type == "temporal" {
                30_000_000_000
            } else {
                900
            };
            let default = [range[0].max(range[1].saturating_sub(duration)), range[1]];
            let window = client
                .plot_windows
                .get(&view.view_id)
                .map(|value| value.0)
                .unwrap_or(default);
            for path in &view.paths {
                let entity = paths.entry(path.clone()).or_insert(PageEntity {
                    path: path.clone(),
                    spatial: false,
                    range: None,
                    sample_times: vec![],
                });
                entity.range = Some(match entity.range {
                    Some(previous) => [previous[0].min(window[0]), previous[1].max(window[1])],
                    None => window,
                });
            }
        }
        // Log scene parts contain metadata only. Their independently bounded
        // textlog_request queries select log pages; never load the whole log
        // history merely because its panel is visible.
        for (view, path) in &layout.document_views {
            if client.subscribed.contains(view) {
                paths.entry(path.clone()).or_insert(PageEntity {
                    path: path.clone(),
                    spatial: false,
                    range: None,
                    sample_times: vec![],
                });
            }
        }
    }
    // Scope filtering remains authoritative during partial M4 source delivery.
    if let Some(scope) = &client.extraction_scope {
        paths.retain(|path, _| {
            scope
                .paths_by_class
                .values()
                .any(|allowed| allowed.contains(path))
        });
    }
    // Auto image canvases also own sibling overlays under their calibrated
    // camera, or descendants under an image/imageless canvas origin. They must
    // be paged independently of the image byte row, but only for visible panels.
    if client.visible {
        let engine = recording.db.storage_engine();
        let schema = engine.store().schema();
        let mut receivers = client
            .image_origins
            .iter()
            .filter(|origin| {
                client.layout.as_ref().is_none_or(|layout| {
                    layout
                        .image_views
                        .iter()
                        .any(|(id, path)| client.subscribed.contains(id) && path == *origin)
                })
            })
            .cloned()
            .collect::<BTreeSet<_>>();
        if let Some(layout) = &client.layout {
            receivers.extend(
                layout
                    .video_views
                    .iter()
                    .filter(|(id, _)| client.subscribed.contains(id))
                    .map(|(_, path)| path.clone()),
            );
        }
        let calibrated = receivers
            .into_iter()
            .map(|origin| {
                let mut at = Some(re_log_types::EntityPath::parse_forgiving(&origin));
                while let Some(path) = at {
                    if schema
                        .all_components_for_entity(&path)
                        .is_some_and(|components| {
                            components.contains(
                                &re_sdk_types::archetypes::Pinhole::descriptor_image_from_camera()
                                    .component,
                            )
                        })
                    {
                        return path.to_string();
                    }
                    at = path.parent();
                }
                origin
            })
            .collect::<BTreeSet<_>>();
        for path in &source_paths {
            if !calibrated.iter().any(|origin| {
                origin == "/"
                    || path == origin
                    || path
                        .strip_prefix(origin)
                        .is_some_and(|tail| tail.starts_with('/'))
            }) {
                continue;
            }
            let key = re_log_types::EntityPath::parse_forgiving(path);
            let overlay = schema
                .all_components_for_entity(&key)
                .into_iter()
                .flatten()
                .filter_map(|&component| schema.entity_component_descriptor(&key, component))
                .filter_map(|descriptor| descriptor.archetype)
                .any(|name| {
                    [
                        "Points2D",
                        "Boxes2D",
                        "LineStrips2D",
                        "Arrows2D",
                        "Ellipses2D",
                    ]
                    .iter()
                    .any(|kind| name.as_str() == format!("rerun.archetypes.{kind}"))
                });
            if overlay {
                paths.entry(path.clone()).or_insert(PageEntity {
                    path: path.clone(),
                    spatial: false,
                    range: None,
                    sample_times: vec![],
                });
            }
        }
    }
    compile_plan(
        PagePlan {
            store: store.clone(),
            timeline: client.timeline.clone(),
            cursor: client.time,
            entities: paths
                .into_values()
                .filter(|entity| allows_prefetch_path(client, &entity.path))
                .collect(),
            origins: BTreeSet::new(),
            class_caps: paging_caps(client),
        },
        client,
        hub,
        source,
    )
}

fn compile_plan(
    mut plan: PagePlan,
    client: &ClientSession,
    hub: &StoreHub,
    source: &PagedSource,
) -> Result<CompiledPage> {
    let temporal = hub
        .timeline_info(&plan.store)?
        .into_iter()
        .find(|info| info.name == plan.timeline)
        .context("Unknown override timeline")?
        .time_type
        == "temporal";
    for entity in &mut plan.entities {
        for ((path, class), _) in client
            .entity_rates
            .all()
            .range((entity.path.clone(), String::new())..)
            .take_while(|((path, _), _)| path == &entity.path)
        {
            let effective = client
                .entity_rates
                .effective(path, class, client.rate_cap(class)?);
            let time = if temporal {
                rerun_xr_scene::temporal_sample(plan.cursor, effective, f64::MAX)?
            } else {
                rerun_xr_scene::sequence_sample(plan.cursor, effective, 30)?
            };
            entity.sample_times.push(time);
        }
        entity.sample_times.sort_unstable();
        entity.sample_times.dedup();
    }
    let ticket = PageGeneration::default().next();
    let mut compiled = plan.compile(source, hub, &ticket)?;
    let _mapping_plan = if crate::categorical_session::mapping_query_required(client) {
        Some(source.budget.reserve(32 * 1024 * 1024)?)
    } else {
        None
    };
    for required in crate::categorical_session::mapping_requirements(client, hub)? {
        let extra = source.component_mapping_page_plan(
            hub,
            &plan.store,
            &plan.timeline,
            plan.cursor,
            &required.path,
            &required.instruction,
            &required.targets,
            required.state_window,
            &ticket,
        )?;
        for (store, chunks) in extra.chunks {
            let target = compiled.chunks.entry(store).or_default();
            target.extend(chunks);
            ensure!(
                target.len() <= 65536,
                "Mapped page aggregate chunk allowance exceeded"
            );
        }
        compiled.dependency_paths.extend(extra.dependency_paths);
    }
    for (path, binding, window) in crate::categorical_session::state_requirements(client, hub)? {
        let extra = source.state_timeline_page_plan(
            hub,
            &plan.store,
            &plan.timeline,
            plan.cursor,
            &path,
            binding.as_deref(),
            window,
            &ticket,
        )?;
        for (store, chunks) in extra.chunks {
            let target = compiled.chunks.entry(store).or_default();
            target.extend(chunks);
            ensure!(
                target.len() <= 65536,
                "State page aggregate chunk allowance exceeded"
            );
        }
        // The extraction plan already owns view membership; shape/clear pages are dependencies only.
        compiled.dependency_paths.extend(extra.dependency_paths);
    }
    Ok(compiled)
}

fn scene_admitted(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    source: &PagedSource,
) -> Result<Vec<Value>> {
    const SLOTS: usize = (128 * 1024 * 1024) / (48 + 16384 * 16);
    let configured = client.budget;
    let configured_poses = client.pose_budget;
    let base = client.clone();
    let playing = client
        .playback
        .as_ref()
        .is_some_and(|clock| clock.playing());
    let mut quota = configured;
    let mut pose_quota = configured_poses;
    for _ in 0..32 {
        let mut trial = base.clone();
        trial.budget = quota;
        trial.pose_budget = pose_quota;
        let mut frames = trial.scene(hub)?;
        let mut fixed = BTreeSet::new();
        let mut dynamic = BTreeSet::new();
        for part in trial
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| part["kind"] == "points")
        {
            let path = part["params"]["entity_path"]
                .as_str()
                .context("Point admission has no source identity")?;
            let changing = point_bytes_change(&trial, hub, source, path)?;
            let target = if playing && changing {
                &mut dynamic
            } else {
                &mut fixed
            };
            for id in part["blob_ids"]
                .as_array()
                .context("Invalid point references")?
            {
                target.insert(id.as_u64().context("Invalid point reference")?);
            }
        }
        fixed.retain(|id| !dynamic.contains(id));
        let copies = if playing { 2 } else { 1 };
        let needed = fixed
            .len()
            .checked_add(dynamic.len() * copies)
            .context("Point slot admission overflow")?;
        let (pose_count, pose_bytes) = pose_residency(&trial, source, playing)?;
        let poses_fit = pose_count <= 32768 && pose_bytes <= 2 * 1024 * 1024;
        if needed <= SLOTS && poses_fit {
            trial.budget = configured;
            trial.pose_budget = configured_poses;
            for frame in &mut frames {
                if frame["type"] == "scene" {
                    frame["point_slots"] = json!({"capacity":SLOTS,"static":fixed.len(),"dynamic":dynamic.len(),"epoch_copies":copies,"admitted_point_budget":quota,"configured_point_budget":configured,"admitted_poses_per_entity":pose_quota,"configured_poses_per_entity":configured_poses,"reserved_pose_count":pose_count,"reserved_pose_bytes":pose_bytes});
                }
            }
            *client = trial;
            return Ok(frames);
        }
        if needed > SLOTS {
            ensure!(
                quota > 1,
                "Visible point presence plus complete-epoch overlap cannot fit {SLOTS} GPU tile slots"
            );
            quota = (quota / 2).max(1);
        }
        if !poses_fit {
            ensure!(
                pose_quota > 1,
                "Visible pose presence plus complete point-epoch overlap cannot fit 32768 poses/2MiB"
            );
            pose_quota = (pose_quota / 2).max(1);
        }
    }
    anyhow::bail!("Point slot admission did not converge")
}
fn pose_residency(
    client: &ClientSession,
    source: &PagedSource,
    playing: bool,
) -> Result<(usize, usize)> {
    let store = client.store.as_ref().context("No pose source")?;
    let mut ids = BTreeMap::<u64, bool>::new();
    for part in client.scene_parts.values() {
        let path = part["params"]["entity_path"].as_str().unwrap_or_default();
        let retained = playing
            && part["kind"] == "points"
            && source
                .index
                .entries_for(store, path, &client.timeline)
                .any(|entry| {
                    entry.key.component.starts_with("InstancePoses3D:")
                        && !entry.key.component.ends_with("#nonempty")
                });
        for id in part["resource_blob_ids"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_u64)
        {
            if client
                .blobs
                .get(&id)
                .is_some_and(|bytes| bytes.starts_with(b"POSE"))
            {
                ids.entry(id)
                    .and_modify(|old| *old |= retained)
                    .or_insert(retained);
            }
        }
    }
    let (mut poses, mut bytes) = (0usize, 0usize);
    for (id, retained) in ids {
        let frame = &client.blobs[&id];
        let header = rerun_xr_protocol::Header::decode(frame)?;
        let payload = rerun_xr_protocol::poses::PosePayload::decode(
            &frame[rerun_xr_protocol::HEADER_SIZE..],
            header.minor,
        )?;
        let count = match payload {
            rerun_xr_protocol::poses::PosePayload::Trs(values) => values.0.len(),
            rerun_xr_protocol::poses::PosePayload::Affine(values) => values.len(),
        }
        .max(1);
        let copies = if retained { 2 } else { 1 };
        poses = poses
            .checked_add(count * copies)
            .context("Pose overlap count overflow")?;
        bytes = bytes
            .checked_add(header.payload_len as usize * copies)
            .context("Pose overlap byte overflow")?;
    }
    Ok((poses, bytes))
}

fn point_bytes_change(
    client: &ClientSession,
    hub: &StoreHub,
    source: &PagedSource,
    path: &str,
) -> Result<bool> {
    use re_sdk_types::archetypes as a;
    let store = client.store.as_ref().context("No point source")?;
    let (_, recording) = hub
        .recordings()
        .find(|(id, _)| id.to_string() == *store)
        .context("Missing point source")?;
    let engine = recording.db.storage_engine();
    let p = re_log_types::EntityPath::parse_forgiving(path);
    let components = [
        a::Points3D::descriptor_positions().component,
        a::Points3D::descriptor_colors().component,
        a::Points3D::descriptor_radii().component,
        a::Points3D::descriptor_class_ids().component,
    ];
    for component in components {
        if !engine.store().entity_has_static_component(&p, component)
            && source
                .index
                .entry(&rerun_xr_ingest::paging::index::TimeKey {
                    store: store.clone(),
                    entity: path.into(),
                    timeline: client.timeline.clone(),
                    component: component.to_string(),
                })
                .is_some()
        {
            return Ok(true);
        }
    }
    let context = a::AnnotationContext::descriptor_context().component;
    let mut ancestor = Some(p);
    while let Some(path) = ancestor {
        if engine.store().entity_has_static_component(&path, context) {
            break;
        }
        if source
            .index
            .entry(&rerun_xr_ingest::paging::index::TimeKey {
                store: store.clone(),
                entity: path.to_string(),
                timeline: client.timeline.clone(),
                component: context.to_string(),
            })
            .is_some()
        {
            return Ok(true);
        }
        if !client.instance_poses
            && source
                .index
                .entries_for(store, &path.to_string(), &client.timeline)
                .any(|entry| entry.key.component.starts_with("Transform3D:"))
        {
            return Ok(true);
        }
        ancestor = path.parent();
    }
    Ok(false)
}

/// Reserve before query conversion. Source pages/indexes are separately charged;
/// this covers geometry copies, bounded control/encoding arenas, 256MiB wire
/// history and each active converted cache family. The old committed model keeps
/// its own lease until atomic commit. Admission failure leaves it unchanged.
pub(crate) fn working_admission(snapshot: &QuerySnapshot, client: &ClientSession) -> Result<u64> {
    let mut bytes = (384u64 * 1024 * 1024)
        .checked_add(
            snapshot
                .resident_chunk_bytes()
                .checked_mul(4)
                .context("Source conversion reservation overflow")?,
        )
        .context("Source working reservation overflow")?;
    let store = client.store.as_ref().context("Missing source recording")?;
    let (_, recording) = snapshot
        .hub
        .recordings()
        .find(|(id, _)| id.to_string() == *store)
        .context("Missing snapshot source")?;
    let engine = recording.db.storage_engine();
    let schema = engine.store().schema();
    let mut asset = false;
    let mut video = false;
    let mut volume = false;
    let mut splat = false;
    for path in recording.db.sorted_entity_paths() {
        if !snapshot.visible_paths.contains(&path.to_string()) {
            continue;
        }
        if let Some(components) = schema.all_components_for_entity(path) {
            for &component in components {
                if let Some(archetype) = schema
                    .entity_component_descriptor(path, component)
                    .and_then(|descriptor| descriptor.archetype)
                {
                    match archetype.as_str() {
                        "rerun.archetypes.Asset3D" => asset = true,
                        "rerun.archetypes.AssetVideo" | "rerun.archetypes.VideoStream" => {
                            video = true
                        }
                        "rerun.archetypes.Volume3D" => volume = true,
                        "rerun.archetypes.GaussianSplats3D" => splat = true,
                        _ => {}
                    }
                }
            }
        }
    }
    // Cache hard caps plus temporary native parser/decoder work. Reservations
    // are process-global even for simultaneous sessions on different recordings.
    for (enabled, allowance) in [(asset, 320u64), (video, 384), (volume, 128), (splat, 128)] {
        if enabled {
            bytes = bytes
                .checked_add(allowance * 1024 * 1024)
                .context("Converted cache admission overflow")?;
        }
    }
    Ok(bytes)
}
pub(super) fn retained_application_bytes(client: &ClientSession, hub: &StoreHub) -> Result<u64> {
    retained_application_bytes_with_blobs(client, hub, &client.blobs)
}
pub(super) fn retained_application_bytes_with_blobs(
    client: &ClientSession,
    hub: &StoreHub,
    blobs: &crate::shared_blob::BlobMap,
) -> Result<u64> {
    let blobs = blobs.uncharged_bytes()?;
    let grid = client
        .grid_cache
        .lock()
        .map_err(|_| anyhow::anyhow!("Grid cache poisoned"))?
        .resident_bytes() as u64;
    let encoded = client
        .volume_encoded
        .values()
        .map(|(_, bytes)| bytes.len())
        .chain(
            client
                .tensor_encoded
                .values()
                .map(|entry| entry.frame.len()),
        )
        .try_fold(0u64, |sum, length| sum.checked_add(length as u64))
        .context("Converted encoding cache size overflow")?;
    blobs
        .checked_add(encoded)
        .and_then(|bytes| bytes.checked_add(grid))
        .and_then(|bytes| {
            client
                .graph
                .estimated_bytes()
                .checked_mul(4)
                .and_then(|graph| bytes.checked_add(graph))
        })
        .and_then(|bytes| bytes.checked_add(client.geo.estimated_bytes().saturating_mul(2)))
        .and_then(|bytes| bytes.checked_add(client.audio.estimated_bytes()))
        .and_then(|bytes| bytes.checked_add(client.selection_offers.estimated_bytes()))
        .and_then(|bytes| bytes.checked_add(hub.live_cache_bytes()))
        .and_then(|bytes| bytes.checked_add(64 * 1024 * 1024))
        .context("Paged application residency overflow")
}

pub(crate) fn inherit_delivery(candidate: &mut ClientSession, previous: &ClientSession) {
    if candidate.store != previous.store
        || candidate.activation_generation != previous.activation_generation
    {
        // Fresh activation never imports old presentations/ACK flags/credentials.
        // Credential IDs still increase even if desired state predates a published scene.
        candidate
            .selection_offers
            .inherit_serial(&previous.selection_offers);
        return;
    }
    candidate
        .selection_offers
        .inherit_replay(&previous.selection_offers);
    if candidate.timeline == previous.timeline {
        candidate.audio.inherit_delivery(&previous.audio);
    }
    candidate.blobs = previous.blobs.clone();
    candidate.blob_recency = previous.blob_recency.clone();
    candidate.subscription_announced = previous.subscription_announced;
    candidate.scene_parts = previous.scene_parts.clone();
    candidate.scene_pinholes = previous.scene_pinholes.clone();
    candidate.image_epochs = previous.image_epochs.clone();
    candidate.volume_epochs = previous.volume_epochs.clone();
    candidate.splat_epochs = previous.splat_epochs.clone();
    candidate
        .geo
        .inherit_delivery(&previous.geo, &candidate.subscribed);
    candidate.graph.layouts = previous.graph.layouts.clone();
    candidate.graph.last_advance = previous.graph.last_advance.clone();
    candidate.volume_encoded = previous.volume_encoded.clone();
    candidate.tensor_epochs = previous.tensor_epochs.clone();
    candidate.tensor_encoded = previous.tensor_encoded.clone();
    candidate.last_density = previous.last_density.clone();
    candidate.series_registry = previous.series_registry.clone();
    candidate.paging_lease = previous.paging_lease.clone();
}

fn recorded_plan(
    client: &ClientSession,
    hub: &mut StoreHub,
    source: &PagedSource,
) -> Result<Option<CompiledPage>> {
    let Some(layout) = client
        .layout
        .as_ref()
        .filter(|layout| layout.recorded.is_some())
    else {
        return Ok(None);
    };
    let store = client.store.as_ref().context("No recorded source")?;
    let subscribed = if client.visible {
        client.subscribed.iter().copied().collect::<BTreeSet<_>>()
    } else {
        BTreeSet::new()
    };
    let mut planned = hub
        .recorded_view_plan(
            store,
            &client.timeline,
            client.time,
            &subscribed,
            &layout.view_state,
        )?
        .context("Missing recorded view plan")?;
    if client.audio.enabled {
        planned.enable_provider("Audio")?;
    }
    if client.tensor_slices {
        planned.enable_provider("Tensor")?;
    }
    if client.geo.enabled {
        planned.enable_provider("Map")?;
    }
    if client.graph.enabled {
        planned.enable_provider("Graph")?;
    }
    if client.categories.states_enabled {
        planned.enable_provider("StateTimeline")?;
    }
    if client.categories.bars_enabled {
        planned.enable_provider("BarChart")?;
    }
    let mut entities = Vec::new();
    let mut origins = BTreeSet::new();
    for (id, view) in &planned.views {
        if !planned.subscribed.contains(id) {
            continue;
        }
        // At this phase the virtual graph has no TF pages yet. A missing origin
        // in `view.reason` is a dependency to load, not evidence the authored
        // view is invalid. Static unsupported-class reasons remain authoritative.
        if view.view.reason.is_some()
            && !(client.tensor_slices && view.view.wire_class == "Tensor"
                || client.graph.enabled && view.view.wire_class == "Graph"
                || client.geo.enabled && view.view.wire_class == "Map"
                || client.categories.states_enabled && view.view.wire_class == "StateTimeline"
                || client.categories.bars_enabled && view.view.wire_class == "BarChart"
                || client.audio.enabled && view.view.wire_class == "Audio")
        {
            continue;
        }
        let class = view.view.wire_class.as_str();
        if matches!(class, "TextLog") {
            continue;
        }
        let spatial = class == "Spatial3D";
        if matches!(class, "Spatial3D" | "Spatial2D") {
            origins.insert(view.view.origin.to_string());
        }
        let series_window = if class == "TimeSeries" {
            if let Some((window, _)) = client.plot_windows.get(id) {
                Some(*window)
            } else if view.window.is_some() {
                view.window
            } else {
                let paths = view
                    .members
                    .iter()
                    .map(|path| (client.entities[path], path.clone()))
                    .collect::<Vec<_>>();
                let info = hub
                    .timeline_info(store)?
                    .into_iter()
                    .find(|timeline| timeline.name == client.timeline)
                    .context("Unknown recorded plot timeline")?;
                let range = if client.rich_series {
                    let sources = hub.rich_plot_sources(store, &paths)?;
                    hub.rich_series_time_range(store, &client.timeline, &sources)?
                } else {
                    hub.series_time_range(store, &client.timeline, &paths)?
                }
                .unwrap_or(info.range);
                let duration = if info.time_type == "temporal" {
                    30_000_000_000
                } else {
                    900
                };
                Some([range[0].max(range[1].saturating_sub(duration)), range[1]])
            }
        } else {
            None
        };
        for path in &view.members {
            let range = if class == "TimeSeries" {
                series_window
            } else if spatial {
                view.entity_ranges.get(path).copied().flatten()
            } else {
                None
            };
            // Keep disjoint per-view history intervals disjoint. Coalescing them
            // into an enclosing range could load hours of hidden source rows.
            entities.push(PageEntity {
                path: path.clone(),
                spatial,
                range,
                sample_times: vec![],
            });
        }
    }
    entities.retain(|entity| allows_prefetch_path(client, &entity.path));
    compile_plan(
        PagePlan {
            store: store.clone(),
            timeline: client.timeline.clone(),
            cursor: client.time,
            entities,
            origins,
            class_caps: paging_caps(client),
        },
        client,
        hub,
        source,
    )
    .map(Some)
}

fn allows_prefetch_path(client: &ClientSession, path: &str) -> bool {
    client.extraction_scope.as_ref().is_none_or(|scope| {
        scope
            .paths_by_class
            .values()
            .any(|paths| paths.contains(path))
    })
}

/// Speculation uses only grids of the classes actually requested. Loading a
/// point path at unrelated mesh/image grid times can otherwise triple its
/// page set and defeat a deliberately bounded lookahead window.
fn paging_caps(client: &ClientSession) -> Vec<u32> {
    use crate::scene_parts::Class;
    if let Some(scope) = &client.extraction_scope
        && !scope.paths_by_class.is_empty()
        && scope
            .paths_by_class
            .keys()
            .all(|class| matches!(class, Class::Points | Class::Images | Class::Depth))
    {
        return scope
            .paths_by_class
            .keys()
            .map(|class| match class {
                Class::Points => client.cap,
                Class::Images => client.image_cap,
                Class::Depth => client.depth_cap,
                _ => unreachable!(),
            })
            .collect::<BTreeSet<_>>()
            .into_iter()
            .collect();
    }
    vec![
        client.cap,
        client.image_cap,
        client.depth_cap,
        client.mesh_cap,
        client.transform_cap,
        client.volume.cap,
        client.splat.cap,
        client.video_transcoded_cap,
        client.graph.cap,
        client.geo.cap,
    ]
    .into_iter()
    .collect::<BTreeSet<_>>()
    .into_iter()
    .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;
    async fn fixture() -> Result<(tempfile::TempDir, Arc<FileOwner>, ClientSession, [i64; 2])> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("synthetic.rrd");
        let messages = rerun_xr_ingest::deterministic_fixture()?;
        std::fs::write(
            &path,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let owner = FileOwner::start(
            path,
            directory.path().join("cache"),
            PageBudget::new(1024 * 1024 * 1024)?,
        );
        tokio::time::timeout(Duration::from_secs(30), async {
            while !owner.finished() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await?;
        ensure!(
            owner.source().is_some(),
            "Source did not prepare: {}",
            owner.state()
        );
        let (client, range) = owner.with_metadata(|hub| {
            let store = hub
                .catalog()
                .into_iter()
                .find(|entry| entry.recording)
                .context("No recording")?
                .store_id;
            let mut client = ClientSession::default();
            client.activate(hub, store.clone())?;
            let info = hub
                .timeline_info(&store)?
                .into_iter()
                .find(|info| info.name == client.timeline)
                .context("No timeline")?;
            Ok((client, info.range))
        })?;
        Ok((directory, owner, client, range))
    }
    async fn result(worker: &mut Worker) -> Result<Prepared> {
        tokio::time::timeout(Duration::from_secs(30), worker.results.recv())
            .await?
            .context("Worker stopped")?
            .result
    }
    #[tokio::test]
    async fn pause_front_needs_no_arena_fences_late_playback_and_preserves_explicit_controls()
    -> Result<()> {
        let (_directory, owner, mut client, range) = fixture().await?;
        client
            .playback
            .as_mut()
            .unwrap()
            .set_playing(true, std::time::Instant::now());
        let mut worker = Worker::new(owner.clone())?;
        worker.submit(client, vec![])?;
        let prepared = result(&mut worker).await?;
        let (front, _) = worker.commit(prepared)?;
        worker.publication_ready();
        let mut future = front.clone();
        future.time = range[1];
        worker.advance(future, vec![])?;
        let late = result(&mut worker).await?;
        let source = owner.source().unwrap();
        let pressure = source
            .budget
            .reserve(source.budget.limit() - source.budget.used())?;
        assert!(source.budget.reserve(1).is_err());
        let before = source.budget.used();
        let mut paused = front.clone();
        crate::control_request::freeze_at_front(&mut paused)?;
        worker.pause_front(&paused)?;
        assert!(
            source.budget.used() <= before,
            "Pause reserved a fresh conversion arena"
        );
        let ack = crate::control_request::paused_time(&paused);
        assert_eq!(ack["mode"], "paused");
        assert_eq!(ack["t"], front.time);
        assert!(worker.presentation_current());
        assert_eq!(worker.desired().unwrap().time, front.time);
        assert!(
            !worker
                .desired()
                .unwrap()
                .playback
                .as_ref()
                .unwrap()
                .playing()
        );
        assert!(
            worker.commit(late).is_err(),
            "Old playing frame published after paused acknowledgement"
        );
        assert_eq!(
            worker.committed.lock().unwrap().as_ref().unwrap().time,
            front.time
        );
        drop(pressure);
        let mut settings = paused.clone();
        settings.cap = 7;
        settings.time = range[0] + (range[1] - range[0]) / 2;
        let explicit_time = settings.time;
        let pending_ack = serde_json::json!({"type":"rate","request_id":42});
        worker.submit(
            settings,
            vec![
                pending_ack.clone(),
                serde_json::json!({"type":"time","mode":"playing"}),
                serde_json::json!({"type":"audio_target","playing":true}),
            ],
        )?;
        worker.request_video_reset();
        let late = result(&mut worker).await?;
        let mut automatic = worker.desired().unwrap().clone();
        automatic.time = range[1];
        worker.advance(automatic, vec![])?;
        worker.pause_front(&paused)?;
        assert!(!worker.presentation_current());
        assert_eq!(worker.desired().unwrap().cap, 7);
        assert_eq!(
            worker.desired().unwrap().time,
            explicit_time,
            "Pause discarded an explicit seek target"
        );
        assert!(worker.commit(late).is_err());
        let prepared = result(&mut worker).await?;
        let (committed, frames) = worker.commit(prepared)?;
        assert_eq!(committed.cap, 7);
        assert_eq!(committed.time, explicit_time);
        assert!(!committed.playback.as_ref().unwrap().playing());
        assert!(frames.contains(&pending_ack));
        assert!(!frames.iter().any(
            |frame| frame["type"] == "time" && frame["mode"] == "playing"
                || frame["type"] == "audio_target" && frame["playing"] == true
        ));
        assert!(
            frames
                .iter()
                .any(|f| f["type"] == "time" && f["mode"] == "paused")
        );
        worker.publication_ready();
        let mut settings = committed.clone();
        settings.time = range[1];
        settings.cap = 8;
        worker.submit_controls(settings, vec![pending_ack.clone()], false)?;
        let late = result(&mut worker).await?;
        let mut automatic = worker.desired().unwrap().clone();
        automatic.time = range[1];
        worker.advance(automatic, vec![])?;
        worker.pause_front(&committed)?;
        assert_eq!(
            worker.desired().unwrap().time,
            committed.time,
            "Settings-only Pause jumped to an unadmitted future cursor"
        );
        assert!(worker.commit(late).is_err());
        let prepared = result(&mut worker).await?;
        let (settings_front, frames) = worker.commit(prepared)?;
        assert_eq!(settings_front.time, committed.time);
        assert_eq!(settings_front.cap, 8);
        assert!(frames.contains(&pending_ack));
        assert!(!settings_front.playback.as_ref().unwrap().playing());
        worker.publication_ready();
        let target = range[0] + (range[1] - range[0]) / 3;
        let mut seek = settings_front.clone();
        seek.time = target;
        worker.submit(seek, vec![])?;
        let late = result(&mut worker).await?;
        let mut advance = worker.desired().unwrap().clone();
        advance.time = range[1];
        worker.advance(advance, vec![])?;
        let mut rate = worker.desired().unwrap().clone();
        rate.cap = 9;
        worker.submit_controls(rate, vec![pending_ack.clone()], false)?;
        worker.pause_front(&settings_front)?;
        assert_eq!(
            worker.desired().unwrap().time,
            target,
            "Later settings lost a pending manual seek"
        );
        assert!(worker.commit(late).is_err());
        let prepared = result(&mut worker).await?;
        let (compound, frames) = worker.commit(prepared)?;
        assert_eq!(compound.time, target);
        assert_eq!(compound.cap, 9);
        assert!(frames.contains(&pending_ack));
        worker.publication_ready();
        let mut seek = compound.clone();
        seek.time = range[0];
        seek.playback
            .as_mut()
            .unwrap()
            .set_playing(true, std::time::Instant::now());
        worker.submit(seek, vec![])?;
        let first = result(&mut worker).await?;
        worker.commit(first)?;
        worker.publication_ready();
        let mut continuation = worker.desired().unwrap().clone();
        continuation.time = range[1];
        worker.advance(continuation, vec![])?;
        let prepared = result(&mut worker).await?;
        let (mut continuation, _) = worker.commit(prepared)?;
        worker.publication_ready();
        crate::control_request::freeze_at_front(&mut continuation)?;
        worker.pause_front(&continuation)?;
        assert_eq!(
            worker.desired().unwrap().time,
            range[1],
            "Pause rewound an already committed continuation to an expired seek intent"
        );
        Ok(())
    }
    #[tokio::test]
    async fn explicit_seek_rejects_stale_prepared_result_and_hidden_pages_load_nothing()
    -> Result<()> {
        let (_directory, owner, client, range) = fixture().await?;
        let mut worker = Worker::new(owner.clone())?;
        worker.submit(client.clone(), vec![])?;
        let stale = result(&mut worker).await?;
        let mut newest = client.clone();
        newest.time = range[1];
        worker.submit(newest, vec![])?;
        assert!(
            worker.commit(stale).is_err(),
            "Stale frame published after an explicit seek"
        );
        let prepared = result(&mut worker).await?;
        let (committed, frames) = worker.commit(prepared)?;
        assert_eq!(committed.time, range[1]);
        assert!(frames.iter().any(|frame| frame["type"] == "scene"));
        worker.publication_ready();
        let mut hidden = committed;
        hidden.visible = false;
        hidden.subscribed.clear();
        worker.submit(hidden, vec![])?;
        let prepared = result(&mut worker).await?;
        assert_eq!(
            prepared.snapshot.resident_chunk_bytes(),
            0,
            "Hidden view still reads source geometry"
        );
        worker.commit(prepared)?;
        assert!(owner.source().unwrap().budget.used() <= owner.source().unwrap().budget.limit());
        Ok(())
    }
    #[tokio::test]
    async fn playback_coalesces_waiting_targets_without_starving_completed_frames() -> Result<()> {
        let (_directory, owner, client, range) = fixture().await?;
        let mut worker = Worker::new(owner)?;
        worker.submit(client.clone(), vec![])?;
        let first = result(&mut worker).await?;
        let mut next = client;
        next.time = range[1];
        worker.advance(next, vec![])?;
        // A display tick must not invalidate work that took longer than one tick.
        let (committed, _) = worker.commit(first)?;
        assert_eq!(committed.time, range[0]);
        assert!(
            tokio::time::timeout(Duration::from_millis(30), worker.results.recv())
                .await
                .is_err(),
            "Next extraction overlapped an unpublished presentation"
        );
        worker.publication_ready();
        assert_eq!(worker.desired().unwrap().time, range[1]);
        let prepared = result(&mut worker).await?;
        let (committed, _) = worker.commit(prepared)?;
        assert_eq!(committed.time, range[1]);
        Ok(())
    }
    #[tokio::test]
    async fn paused_prefetch_is_bounded_and_matches_authoritative_future_content() -> Result<()> {
        let (_directory, owner, mut client, range) = fixture().await?;
        client.replay_prefetch = true;
        let mut worker = Worker::new(owner)?;
        worker.submit(client, vec![])?;
        let prepared = result(&mut worker).await?;
        let (current, _) = worker.commit(prepared)?;
        assert!(
            tokio::time::timeout(Duration::from_millis(30), worker.prefetch.changed())
                .await
                .is_err(),
            "Speculation started before publication released the previous scene"
        );
        worker.publication_ready();
        tokio::time::timeout(Duration::from_secs(30), worker.prefetch.changed()).await??;
        let prefetched = worker
            .prefetch
            .borrow_and_update()
            .clone()
            .context("Prefetch worker stopped")?;
        assert!(prefetched.matches(&current));
        assert!(!prefetched.blobs.is_empty() && prefetched.blobs.len() <= 16);
        assert!(
            prefetched
                .blobs
                .values()
                .map(|bytes| bytes.len())
                .sum::<usize>()
                <= 8 * 1024 * 1024
        );
        let expected = prefetched.blobs.clone();
        let mut next = current;
        next.time = (range[0] + 10).min(range[1]);
        worker.submit(next, vec![])?;
        let future = result(&mut worker).await?;
        let (future, _) = worker.commit(future)?;
        let common = expected
            .iter()
            .filter(|(id, bytes)| future.blobs.get(id).is_some_and(|actual| actual == *bytes))
            .count();
        assert!(
            common > 0,
            "Speculative source resources differ from the ordinary future query"
        );
        assert!(
            !prefetched.matches(&future),
            "Stale anchor remained publishable after seek"
        );
        assert!(
            worker.prefetch.borrow_and_update().is_none(),
            "Old speculative resources stayed resident during authoritative extraction"
        );
        let weak = Arc::downgrade(&prefetched);
        drop(prefetched);
        assert!(
            weak.upgrade().is_none(),
            "Prefetch channel retained an invalidated lease"
        );
        worker.publication_ready();
        tokio::time::timeout(Duration::from_secs(30), worker.prefetch.changed()).await??;
        let newest = worker
            .prefetch
            .borrow()
            .clone()
            .context("No replacement prefetch")?;
        assert!(
            newest.matches(&future),
            "Unread previous hint prevented the newest stable anchor from publishing"
        );
        Ok(())
    }
    #[tokio::test]
    async fn recorded_graph_provider_pages_static_topology_and_hidden_views_release_it()
    -> Result<()> {
        use re_log_types::EntityPath;
        use re_sdk_types::{
            archetypes as a,
            blueprint::{archetypes as b, components as bc},
            encodings as e,
        };
        fn uuid(n: u8) -> e::Uuid {
            let mut bytes = [0; 16];
            bytes[6] = 0x40;
            bytes[8] = 0x80;
            bytes[15] = n;
            e::Uuid { bytes }
        }
        let temp = tempfile::tempdir()?;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("paged-graph-regression").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static("/network/static", &a::GraphNodes::new(["a", "b", "c"]))?;
        rec.flush_blocking()?;
        rec.log_static(
            "/network/static",
            &a::GraphEdges::new([("a", "b"), ("b", "c")]),
        )?;
        rec.flush_blocking()?;
        for time in [0, 3_000_000_000] {
            rec.set_time("frame", re_log_types::TimeCell::from_duration_nanos(time));
            rec.log("/network/temporal", &a::GraphNodes::new(["x", "y"]))?;
            rec.flush_blocking()?;
            rec.log("/network/temporal", &a::GraphEdges::new([("x", "y")]))?;
            rec.flush_blocking()?;
        }
        rec.set_time(
            "frame",
            re_log_types::TimeCell::from_duration_nanos(2_000_000_000),
        );
        rec.log("/network/temporal", &a::Clear::recursive())?;
        rec.flush_blocking()?;
        let (bp, blueprint) = re_sdk::RecordingStreamBuilder::new("paged-graph-regression")
            .blueprint()
            .memory()?;
        let view = EntityPath::from(format!("/view/{}", uuid(1)));
        bp.log_static(
            view.clone(),
            &b::ViewBlueprint::new("Graph").with_space_origin("/"),
        )?;
        bp.log_static(
            view.join(&"ViewContents".into()),
            &b::ViewContents::new(["+ /network/**"]),
        )?;
        bp.log_static(
            EntityPath::from(format!("/container/{}", uuid(2))),
            &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal).with_contents([&view]),
        )?;
        bp.log_static(
            "/viewport",
            &b::ViewportBlueprint::new()
                .with_root_container(uuid(2))
                .with_auto_layout(false),
        )?;
        bp.flush_blocking()?;
        let messages = blueprint.take();
        let blueprint_id = messages[0].store_id().clone();
        rec.send_blueprint(
            messages,
            re_sdk::external::re_log_msg::BlueprintActivationCommand {
                blueprint_id,
                make_active: true,
                make_default: true,
            },
        );
        rec.flush_blocking()?;
        let file = temp.path().join("graph.rrd");
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(memory.take().iter().map(Ok))?,
        )?;
        let owner = FileOwner::start(
            file,
            temp.path().join("cache"),
            PageBudget::new(1024 * 1024 * 1024)?,
        );
        tokio::time::timeout(Duration::from_secs(30), async {
            while !owner.finished() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await?;
        ensure!(
            owner.source().is_some(),
            "Graph source failed: {}",
            owner.state()
        );
        let client = owner.with_metadata(|hub| {
            let store = hub
                .catalog()
                .into_iter()
                .find(|s| s.recording)
                .context("No graph source")?
                .store_id;
            let mut client = ClientSession {
                wire_minor: 1,
                multi_view: true,
                recorded_blueprints: true,
                ..Default::default()
            };
            client.graph.enabled = true;
            client.activate(hub, store)?;
            Ok(client)
        })?;
        let mut worker = Worker::new(owner)?;
        let mut client = client;
        for (time, nodes, edges) in [
            (0, 5, 3),
            (2_000_000_000, 3, 2),
            (3_000_000_000, 5, 3),
            (0, 5, 3),
        ] {
            client.time = time;
            worker.submit(client.clone(), vec![])?;
            assert!(!worker.presentation_current());
            let prepared = result(&mut worker).await?;
            assert!(
                prepared.snapshot.resident_chunk_bytes() > 0,
                "Negotiated graph provider loaded no topology pages"
            );
            let (committed, frames) = worker.commit(prepared)?;
            client = committed;
            assert!(worker.presentation_current());
            let scene = frames
                .iter()
                .find(|v| v["type"] == "scene")
                .context("No graph scene")?;
            let graph = scene["entities"]
                .as_array()
                .context("No entities")?
                .iter()
                .find(|p| p["kind"] == "graph")
                .context("No graph part")?;
            assert_eq!(
                graph["params"]["graph"]["nodes"].as_array().unwrap().len(),
                nodes,
                "Graph nodes at {time}"
            );
            assert_eq!(
                graph["params"]["graph"]["edges"].as_array().unwrap().len(),
                edges,
                "Graph edges at {time}"
            );
            worker.publication_ready();
            let mut derived = client.clone();
            derived.graph.advance_only = true;
            worker.advance(derived, vec![])?;
            assert!(
                !worker.presentation_current(),
                "Derived tick must wait for pending source work"
            );
            let next = worker.desired().unwrap();
            assert!(
                !next.graph.advance_only && next.extraction_scope.is_none(),
                "Derived job flags leaked into the next seek"
            );
            client = next.clone();
            let prepared = result(&mut worker).await?;
            worker.commit(prepared)?;
            assert!(worker.presentation_current());
            worker.publication_ready();
        }
        worker.publication_ready();
        client.visible = false;
        client.subscribed.clear();
        worker.submit(client, vec![])?;
        assert_eq!(
            result(&mut worker).await?.snapshot.resident_chunk_bytes(),
            0
        );
        Ok(())
    }
    #[tokio::test]
    async fn network_rate_cut_replans_exact_older_depth_dependency() -> Result<()> {
        use re_sdk_types::archetypes as a;
        const BASE: i64 = 1_700_000_000_000_000_001;
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("network-rate.rrd");
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("synthetic_network_rate_dependency").memory()?;
        rec.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([320., 320.], [320., 240.]),
        )?;
        for frame in 0..=10u16 {
            rec.set_time(
                "recording",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                    BASE + i64::from(frame) * 100_000_000,
                ),
            );
            rec.log(
                "camera/depth",
                &a::DepthImage::from_gray16(
                    (1000 + frame).to_le_bytes().repeat(320 * 240),
                    [320, 240],
                )
                .with_meter(1000.),
            )?;
            rec.flush_blocking()?; // one source chunk per frame, not accidental co-residency
        }
        let messages = storage.take();
        std::fs::write(
            &path,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        if let Some(export) = std::env::var_os("RERUN_XR_NETWORK_FIXTURE") {
            std::fs::copy(&path, std::path::PathBuf::from(export))?;
        }
        let owner = FileOwner::start(
            path,
            directory.path().join("cache"),
            PageBudget::new(1024 * 1024 * 1024)?,
        );
        tokio::time::timeout(Duration::from_secs(30), async {
            while !owner.finished() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await?;
        let source = owner.source().context("Source preparation failed")?;
        let mut client = owner.with_metadata(|hub| {
            let store = hub
                .catalog()
                .into_iter()
                .find(|e| e.recording)
                .context("No source")?
                .store_id;
            let mut client = ClientSession::default();
            client.activate(hub, store)?;
            client.timeline = "recording".into();
            client.time = BASE + 750_000_000;
            client.wire_minor = 1;
            client.typed_depth = true;
            client.network.negotiated = true;
            client.budget(None, Some(json!({"max_bitrate_mbps":2})))?;
            Ok(client)
        })?;
        let app = crate::App {
            adapters: Default::default(),
            geo_tiles: None,
            paged: Some(owner.clone()),
            hub: owner.metadata.clone(),
            auto_layout: false,
            live: None,
            token: Arc::new("network-source-test-local-only-token".into()),
        };
        let account = crate::network::Account::new(&app)?;
        client.network.admission = Some(account.outbound());
        client.network.account = Some(account);
        let initial = owner.with_metadata(|hub| plan(&client, hub, &source))?;
        let mut worker = Worker::new(owner.clone())?;
        worker.submit(client.clone(), vec![])?;
        let prepared = result(&mut worker).await?;
        assert_eq!(prepared.candidate.depth_cap, 1);
        assert!(prepared.candidate.network.reductions > 0);
        assert!(!prepared.candidate.network.paged_sampling);
        let final_plan = owner.with_metadata(|hub| plan(&prepared.candidate, hub, &source))?;
        assert_ne!(
            initial.chunks, final_plan.chunks,
            "Rate cut reused the old dependency plan"
        );
        let scene = prepared
            .frames
            .iter()
            .find(|f| f["type"] == "scene")
            .context("No scene")?;
        let depth = scene["entities"]
            .as_array()
            .context("No entities")?
            .iter()
            .find(|e| e["kind"] == "depth")
            .context("No depth")?;
        assert_eq!(depth["params"]["sample_time"], BASE);
        let id = depth["blob_ids"][0].as_u64().context("No depth blob")?;
        let tile = rerun_xr_protocol::depth::ScalarDepthTile::decode(
            &prepared.candidate.blobs[&id][24..],
            1,
        )?;
        assert_eq!(&tile.values[..2], &1000u16.to_le_bytes());
        let (committed, _) = worker.commit(prepared)?;
        worker.publication_ready();
        client = committed;
        crate::network::budget(
            &mut client,
            crate::network::BudgetRequest {
                request_id: 1,
                max_bitrate_mbps: json!(120),
            },
        )?;
        assert_eq!(
            client.depth_cap, 5,
            "Raised budget did not restore requested source rate before planning"
        );
        owner.cancel();
        Ok(())
    }
}
