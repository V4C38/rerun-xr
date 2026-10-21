//! Own the upstream receiver and async runtime for the complete live-source lifetime.
mod application;
use super::store::{LiveOptions, LiveRetention, RecordingUpdate};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
pub use application::{ApplicationArena, ApplicationCharge};
use re_log_channel::{DataSourceMessage, LogReceiver, RecvTimeoutError, SmartMessagePayload};
use re_log_types::StoreId;
use std::{
    sync::{
        Arc, Condvar, Mutex,
        atomic::{AtomicBool, AtomicU64, Ordering},
    },
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
#[derive(Clone, Debug, Eq, PartialEq)]
pub enum SourceState {
    Connecting,
    Streaming,
    Reconnecting,
    Closed,
    Failed,
    ResyncRequired,
}
#[derive(Clone, Debug)]
pub struct SourceStatus {
    /// Unknown for a remote proxy: the pinned wire protocol does not advertise prior GC.
    pub upstream_history_complete: Option<bool>,
    pub transport_ready: bool,
    pub state: SourceState,
    pub revision: u64,
    pub reconnects: u64,
    pub log_messages: u64,
    pub queue_messages: usize,
    pub queue_high_water: usize,
    pub error: Option<String>,
}
pub struct LiveSnapshot {
    pub source: SourceStatus,
    pub recordings: Vec<RecordingUpdate>,
}
struct Shared {
    stop: AtomicBool,
    wake: (Mutex<()>, Condvar),
    status: Mutex<SourceStatus>,
    retention: Mutex<LiveRetention>,
    next_application: AtomicU64,
}
pub struct LiveSource {
    hub: Arc<Mutex<StoreHub>>,
    shared: Arc<Shared>,
    worker: Option<JoinHandle<()>>,
    server_stop: Option<re_grpc_server::shutdown::Signal>,
}
#[derive(Clone)]
pub struct LiveSourceHandle {
    hub: Arc<Mutex<StoreHub>>,
    shared: Arc<Shared>,
}

/// Caller-owned caches and extraction staging share the same process budget as all live stores.
/// Dropping a socket lease releases its reservation, without keeping the source worker alive.
pub struct LiveApplicationLease {
    source: LiveSourceHandle,
    id: u64,
}
impl LiveApplicationLease {
    pub fn update(&mut self, bytes: u64) -> Result<()> {
        let source = self.source.clone();
        let mut hub = source
            .hub
            .lock()
            .map_err(|_| anyhow::anyhow!("StoreHub poisoned"))?;
        self.update_with_hub(&mut hub, bytes)
    }
    /// The caller already owns this source's StoreHub lock. No recursive lock.
    fn update_with_hub(&self, hub: &mut StoreHub, bytes: u64) -> Result<()> {
        let mut retention = self.source.shared.retention.lock().unwrap();
        let previous = retention.application_bytes.get(&self.id).copied();
        ensure!(
            previous.is_some() || retention.application_bytes.len() < 64,
            "Live application session count exceeds64"
        );
        let total = retention
            .application_bytes
            .iter()
            .filter(|(id, _)| **id != self.id)
            .try_fold(retention.base_external_bytes, |n, (_, bytes)| {
                n.checked_add(*bytes)
            })
            .and_then(|n| n.checked_add(bytes))
            .context("Live application residency overflow")?;
        ensure!(
            total
                .checked_add(retention.options.max_message_bytes)
                .is_some_and(|n| n < retention.options.memory_limit),
            "Live application caches/staging exceed the shared memory limit; reduce negotiated budgets or increase --live-memory-mib"
        );
        let old_external = retention.options.external_bytes;
        let old_cache_bytes = hub.live_residency_cache_bytes();
        retention.options.external_bytes = total;
        if let Err(error) = retention.reserve_global(hub, 0) {
            retention.options.external_bytes = old_external;
            // GC may already have trimmed history before discovering a protected-data floor.
            let mut status = self.source.shared.status.lock().unwrap();
            status.revision = status.revision.saturating_add(1);
            return Err(error);
        }
        retention.application_bytes.insert(self.id, bytes);
        if previous != Some(bytes) || hub.live_residency_cache_bytes() != old_cache_bytes {
            let mut status = self.source.shared.status.lock().unwrap();
            status.revision = status.revision.saturating_add(1);
        }
        Ok(())
    }
}
impl Drop for LiveApplicationLease {
    fn drop(&mut self) {
        let mut retention = self
            .source
            .shared
            .retention
            .lock()
            .unwrap_or_else(|p| p.into_inner());
        if let Some(bytes) = retention.application_bytes.remove(&self.id) {
            retention.options.external_bytes = retention
                .options
                .external_bytes
                .saturating_sub(bytes)
                .max(retention.base_external_bytes);
        }
    }
}

impl Shared {
    fn transition(&self, state: SourceState, error: Option<String>) {
        let mut status = self.status.lock().unwrap_or_else(|p| p.into_inner());
        status.state = state;
        status.error = error;
        status.revision = status.revision.saturating_add(1);
    }
    fn set_ready(&self, ready: bool) {
        if ready && self.stop.load(Ordering::Acquire) {
            return;
        }
        let mut status = self.status.lock().unwrap_or_else(|p| p.into_inner());
        if status.transport_ready != ready {
            status.transport_ready = ready;
            status.revision = status.revision.saturating_add(1);
        }
    }
    fn wait(&self, delay: Duration) {
        let lock = self.wake.0.lock().unwrap_or_else(|p| p.into_inner());
        let _guard = self
            .wake
            .1
            .wait_timeout_while(lock, delay, |_| !self.stop.load(Ordering::Acquire))
            .unwrap_or_else(|p| p.into_inner());
    }
}
impl LiveSource {
    pub fn connect(uri: String, hub: Arc<Mutex<StoreHub>>, options: LiveOptions) -> Result<Self> {
        let input = re_data_source::LogDataSource::from_uri(
            re_log_msg::FileSource::Cli,
            &uri,
            &re_data_source::FromUriOptions {
                accept_extensionless_http: true,
            },
        )
        .context("Unsupported live source URI")?;
        let re_data_source::LogDataSource::RedapProxy(uri) = input else {
            anyhow::bail!(
                "Connect requires a Rerun message-proxy URI; use recorded Open/load for files, HTTP and authenticated catalogs"
            );
        };
        let max_bytes = options.max_message_bytes;
        Self::start(hub, options, true, move |runtime, ready| {
            super::proxy::stream(runtime, uri.clone(), max_bytes, ready)
        })
    }
    /// A local SDK ingest endpoint. Proxy history is disabled: StoreHub is the single retention owner.
    pub fn serve(
        address: std::net::SocketAddr,
        hub: Arc<Mutex<StoreHub>>,
        options: LiveOptions,
    ) -> Result<(Self, std::net::SocketAddr)> {
        let listener = re_grpc_server::ServerListener::bind(address)?;
        let address = listener.local_addr();
        let mut listener = Some(listener);
        let (stop, shutdown) = re_grpc_server::shutdown::shutdown();
        let mut shutdown = Some(shutdown);
        let max_bytes = options.max_message_bytes;
        let mut owner = Self::start(hub, options, false, move |runtime, ready| {
            let _entered = runtime.enter();
            let receiver = super::proxy::serve(
                runtime,
                listener.take().context("Serve cannot reopen")?,
                max_bytes,
                shutdown.take().context("Serve shutdown already taken")?,
            )?;
            ready();
            Ok(receiver)
        })?;
        owner.server_stop = Some(stop);
        Ok((owner, address))
    }
    /// SDK/Serve-owned receiver. The producer/server remains owned by the caller until close.
    pub fn from_receiver(
        receiver: LogReceiver,
        hub: Arc<Mutex<StoreHub>>,
        options: LiveOptions,
    ) -> Result<Self> {
        let mut receiver = Some(receiver);
        Self::start(hub, options, false, move |_, ready| {
            ready();
            receiver.take().context("Receiver cannot reopen")
        })
    }
    fn start<F>(
        hub: Arc<Mutex<StoreHub>>,
        options: LiveOptions,
        reconnect: bool,
        mut open: F,
    ) -> Result<Self>
    where
        F: FnMut(&tokio::runtime::Runtime, Arc<dyn Fn() + Send + Sync>) -> Result<LogReceiver>
            + Send
            + 'static,
    {
        options.validate()?;
        ensure!(
            hub.lock()
                .map_err(|_| anyhow::anyhow!("StoreHub poisoned"))?
                .recordings()
                .next()
                .is_none(),
            "Live owner must attach to an empty hub; recorded replay uses load()"
        );
        let shared = Arc::new(Shared {
            stop: AtomicBool::new(false),
            wake: (Mutex::new(()), Condvar::new()),
            status: Mutex::new(SourceStatus {
                transport_ready: false,
                upstream_history_complete: if reconnect { None } else { Some(true) },
                state: SourceState::Connecting,
                revision: 1,
                reconnects: 0,
                log_messages: 0,
                queue_messages: 0,
                queue_high_water: 0,
                error: None,
            }),
            retention: Mutex::new(LiveRetention::new(options)?),
            next_application: AtomicU64::new(1),
        });
        let worker_shared = shared.clone();
        let worker_hub = hub.clone();
        let worker = thread::Builder::new()
            .name("rerun-xr-live-source".into())
            .spawn(move || {
                let result = (|| -> Result<()> {
                    let runtime = tokio::runtime::Builder::new_multi_thread()
                        .worker_threads(2)
                        .enable_all()
                        .build()?;
                    let mut backoff = re_backoff::BackoffGenerator::new(
                        Duration::from_millis(100),
                        Duration::from_secs(5),
                    )
                    .map_err(anyhow::Error::msg)?;
                    let mut connected_once = false;
                    'connections: loop {
                        if worker_shared.stop.load(Ordering::Acquire) {
                            break;
                        }
                        if connected_once {
                            if let Err(error) =
                                worker_shared.retention.lock().unwrap().begin_reconnect()
                            {
                                worker_shared.transition(
                                    SourceState::ResyncRequired,
                                    Some(error.to_string()),
                                );
                                break;
                            }
                            let mut status = worker_shared.status.lock().unwrap();
                            status.reconnects = status.reconnects.saturating_add(1);
                            drop(status);
                            worker_shared.transition(SourceState::Reconnecting, None);
                        }
                        worker_shared.set_ready(false);
                        let connected = worker_shared.clone();
                        let ready: Arc<dyn Fn() + Send + Sync> =
                            Arc::new(move || connected.set_ready(true));
                        let receiver = match open(&runtime, ready) {
                            Ok(receiver) => receiver,
                            Err(error) => {
                                if !reconnect {
                                    return Err(error);
                                }
                                worker_shared
                                    .transition(SourceState::Reconnecting, Some(error.to_string()));
                                worker_shared.wait(backoff.gen_next().jittered());
                                continue;
                            }
                        };
                        connected_once = true;
                        loop {
                            if worker_shared.stop.load(Ordering::Acquire) {
                                break 'connections;
                            }
                            {
                                let mut status = worker_shared.status.lock().unwrap();
                                status.queue_messages = receiver.len();
                                status.queue_high_water =
                                    status.queue_high_water.max(receiver.len());
                            }
                            match receiver.recv_timeout(Duration::from_millis(25)) {
                                Ok(message) => match message.payload {
                                    SmartMessagePayload::Msg(DataSourceMessage::LogMsg(
                                        message,
                                    )) => {
                                        // Never block close behind a scene extraction waiting on the shared hub.
                                        let mut hub = loop {
                                            match worker_hub.try_lock() {
                                                Ok(hub) => break hub,
                                                Err(std::sync::TryLockError::WouldBlock) => {
                                                    if worker_shared.stop.load(Ordering::Acquire) {
                                                        break 'connections;
                                                    }
                                                    worker_shared.wait(Duration::from_millis(2));
                                                }
                                                Err(_) => anyhow::bail!("Live StoreHub poisoned"),
                                            }
                                        };
                                        let mut retention = worker_shared.retention.lock().unwrap();
                                        hub.ingest_live(&message, &mut retention)?;
                                        drop(retention);
                                        drop(hub);
                                        let mut status = worker_shared.status.lock().unwrap();
                                        status.log_messages = status.log_messages.saturating_add(1);
                                        drop(status);
                                        worker_shared.transition(SourceState::Streaming, None);
                                        backoff.reset();
                                    }
                                    SmartMessagePayload::Msg(
                                        DataSourceMessage::RrdManifest(..)
                                        | DataSourceMessage::RrdManifestComplete(..)
                                        | DataSourceMessage::ViewerControl(_)
                                        | DataSourceMessage::DefaultBlueprintRegistration(_),
                                    ) => {}
                                    SmartMessagePayload::Msg(DataSourceMessage::TableMsg(_)) => {
                                        anyhow::bail!(
                                            "Live table source unsupported; recording retained"
                                        )
                                    }
                                    SmartMessagePayload::Flush { on_flush_done } => on_flush_done(),
                                    SmartMessagePayload::Quit(error) => {
                                        if error.as_ref().is_some_and(|error| {
                                            error.is::<super::proxy::FatalProxyError>()
                                        }) {
                                            anyhow::bail!(
                                                "Live source rejected payload before admission: {}",
                                                error.unwrap()
                                            );
                                        }
                                        if !reconnect {
                                            if let Some(error) = error {
                                                anyhow::bail!("Live source failed: {error}");
                                            }
                                            break 'connections;
                                        }
                                        worker_shared.transition(
                                            SourceState::Reconnecting,
                                            error.map(|e| e.to_string()),
                                        );
                                        break;
                                    }
                                },
                                Err(RecvTimeoutError::Timeout) => {}
                                Err(RecvTimeoutError::Disconnected) => {
                                    if !reconnect {
                                        break 'connections;
                                    }
                                    break;
                                }
                            }
                        }
                        worker_shared.wait(backoff.gen_next().jittered());
                    }
                    // Abort any network read/reconnect tasks before this owner exits.
                    runtime.shutdown_timeout(Duration::from_millis(250));
                    Ok(())
                })();
                worker_shared.set_ready(false);
                match result {
                    Ok(()) => {
                        if worker_shared.status.lock().unwrap().state != SourceState::ResyncRequired
                        {
                            worker_shared.transition(SourceState::Closed, None);
                        }
                    }
                    Err(error) => {
                        worker_shared.transition(SourceState::Failed, Some(format!("{error:#}")))
                    }
                }
            })?;
        Ok(Self {
            hub,
            shared,
            worker: Some(worker),
            server_stop: None,
        })
    }
    pub fn handle(&self) -> LiveSourceHandle {
        LiveSourceHandle {
            hub: self.hub.clone(),
            shared: self.shared.clone(),
        }
    }
    pub fn status(&self) -> SourceStatus {
        self.handle().status()
    }
    pub fn snapshot(&self) -> Result<LiveSnapshot> {
        self.handle().snapshot()
    }
    pub fn entity_index(&self, store: &StoreId, path: &re_log_types::EntityPath) -> Option<u32> {
        self.handle().entity_index(store, path)
    }
    pub fn acknowledge(&self, store: &StoreId, revision: u64) -> bool {
        self.handle().acknowledge(store, revision)
    }
    pub fn set_external_bytes(&self, bytes: u64) -> Result<()> {
        self.handle().set_external_bytes(bytes)
    }
    pub fn request_close(&self) {
        self.handle().request_close();
    }
    pub fn close(&mut self) -> Result<Duration> {
        let started = Instant::now();
        self.request_close();
        if let Some(stop) = self.server_stop.take() {
            stop.stop();
        }
        if let Some(worker) = self.worker.take() {
            worker
                .join()
                .map_err(|_| anyhow::anyhow!("Live source worker panicked"))?;
        }
        Ok(started.elapsed())
    }
}
impl LiveSourceHandle {
    pub fn status(&self) -> SourceStatus {
        self.shared
            .status
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .clone()
    }
    pub fn snapshot(&self) -> Result<LiveSnapshot> {
        let hub = self
            .hub
            .lock()
            .map_err(|_| anyhow::anyhow!("StoreHub poisoned"))?;
        let retention = self.shared.retention.lock().unwrap();
        Ok(LiveSnapshot {
            source: self.status(),
            recordings: retention.snapshots(&hub),
        })
    }
    /// Consumer-specific bounded dirty scope; source identity and retention facts share one snapshot.
    pub fn snapshot_since(
        &self,
        revisions: &std::collections::BTreeMap<StoreId, u64>,
    ) -> Result<LiveSnapshot> {
        let hub = self
            .hub
            .lock()
            .map_err(|_| anyhow::anyhow!("StoreHub poisoned"))?;
        let retention = self.shared.retention.lock().unwrap();
        let mut recordings = retention.snapshots(&hub);
        for update in &mut recordings {
            update.dirty = retention.stores[&update.store_id]
                .dirty
                .snapshot_since(revisions.get(&update.store_id).copied().unwrap_or(0));
        }
        Ok(LiveSnapshot {
            source: self.status(),
            recordings,
        })
    }
    pub fn entity_index(&self, store: &StoreId, path: &re_log_types::EntityPath) -> Option<u32> {
        self.shared
            .retention
            .lock()
            .unwrap()
            .stores
            .get(store)?
            .entity_ids
            .get(path)
    }
    /// Only after every active follow-live session has transactionally prepared and accepted delivery.
    /// A newer event keeps the accumulated dirty scope pending despite an older acknowledgement.
    pub fn acknowledge(&self, store: &StoreId, revision: u64) -> bool {
        self.shared
            .retention
            .lock()
            .unwrap()
            .acknowledge(store, revision)
    }
    /// Charged shared source residency (not RSS). Reads bounded store statistics;
    /// it performs no source queries, chunk scans, GC, or scene conversion.
    pub fn memory_usage(&self) -> Result<(u64, u64)> {
        let hub = self
            .hub
            .try_lock()
            .map_err(|_| anyhow::anyhow!("Source memory statistics are busy"))?;
        let retention = self
            .shared
            .retention
            .try_lock()
            .map_err(|_| anyhow::anyhow!("Source memory statistics are busy"))?;
        let chunks = hub
            .recordings
            .values()
            .try_fold(0u64, |total, recording| {
                total.checked_add(
                    recording
                        .db
                        .storage_engine()
                        .store()
                        .stats()
                        .total()
                        .total_size_bytes,
                )
            })
            .context("Live chunk accounting overflow")?;
        let used = chunks
            .checked_add(retention.options.external_bytes)
            .and_then(|total| total.checked_add(hub.live_residency_cache_bytes()))
            .context("Live shared accounting overflow")?;
        Ok((used, retention.options.memory_limit))
    }
    pub fn reserve_application(&self, bytes: u64) -> Result<LiveApplicationLease> {
        let id = self
            .shared
            .next_application
            .fetch_update(Ordering::Relaxed, Ordering::Relaxed, |id| id.checked_add(1))
            .map_err(|_| anyhow::anyhow!("Live application identity exhausted"))?;
        let mut lease = LiveApplicationLease {
            source: self.clone(),
            id,
        };
        lease.update(bytes)?;
        Ok(lease)
    }
    /// Caller-owned decoded/blob/model cache residency must be refreshed before subsequent admission.
    pub fn set_external_bytes(&self, bytes: u64) -> Result<()> {
        let mut retention = self.shared.retention.lock().unwrap();
        ensure!(
            bytes >= retention.options.fixed_external_floor()?
                && bytes < retention.options.memory_limit,
            "External residency must include live queue/decoder/bookkeeping floor and fit memory limit"
        );
        let total = retention
            .application_bytes
            .values()
            .try_fold(bytes, |n, application| n.checked_add(*application))
            .context("Live application residency overflow")?;
        ensure!(
            total < retention.options.memory_limit,
            "Live external and application residency exceed memory limit"
        );
        retention.base_external_bytes = bytes;
        retention.options.external_bytes = total;
        Ok(())
    }
    pub fn request_close(&self) {
        self.shared.set_ready(false);
        self.shared.stop.store(true, Ordering::Release);
        self.shared.wake.1.notify_all();
    }
}
impl Drop for LiveSource {
    fn drop(&mut self) {
        let _ = self.close();
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn wait(source: &LiveSource, predicate: impl Fn(&SourceStatus) -> bool) -> Result<()> {
        let until = Instant::now() + Duration::from_secs(10);
        while Instant::now() < until {
            let status = source.status();
            if predicate(&status) {
                return Ok(());
            }
            ensure!(
                status.state != SourceState::Failed,
                "Source failed: {:?}",
                status.error
            );
            thread::sleep(Duration::from_millis(5));
        }
        anyhow::bail!("Live source condition timed out: {:?}", source.status())
    }
    #[test]
    fn application_leases_share_memory_atomically_and_drop_without_owning_worker() -> Result<()> {
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut source, _) =
            LiveSource::serve("127.0.0.1:0".parse()?, hub, LiveOptions::default())?;
        let base = source
            .shared
            .retention
            .lock()
            .unwrap()
            .options
            .external_bytes;
        let mut first = source.handle().reserve_application(32 * 1024 * 1024)?;
        let second = source.handle().reserve_application(64 * 1024 * 1024)?;
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .options
                .external_bytes,
            base + 96 * 1024 * 1024
        );
        assert_eq!(source.handle().memory_usage()?.0, base + 96 * 1024 * 1024);
        assert_eq!(
            source.handle().memory_usage()?.1,
            LiveOptions::default().memory_limit
        );
        first.update(64 * 1024 * 1024)?;
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .options
                .external_bytes,
            base + 128 * 1024 * 1024
        );
        assert!(first.update(2 * 1024 * 1024 * 1024).is_err());
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .options
                .external_bytes,
            base + 128 * 1024 * 1024
        );
        drop(second);
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .options
                .external_bytes,
            base + 64 * 1024 * 1024
        );
        source.close()?;
        assert_eq!(first.source.status().state, SourceState::Closed);
        drop(first);
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .options
                .external_bytes,
            base
        );
        Ok(())
    }
    #[test]
    fn actual_sdk_grpc_serve_and_connect_keep_receiving_after_startup_and_close_workers()
    -> Result<()> {
        let served_hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut served, address) = LiveSource::serve(
            "127.0.0.1:0".parse()?,
            served_hub.clone(),
            LiveOptions::default(),
        )?;
        let connected_hub = Arc::new(Mutex::new(StoreHub::default()));
        let mut connected = LiveSource::connect(
            format!("rerun+http://{address}/proxy"),
            connected_hub.clone(),
            LiveOptions::default(),
        )?;
        // Give the actual read_messages RPC time to attach before the history-free producer.
        wait(&connected, |s| s.transport_ready)?;
        let rec = re_sdk::RecordingStreamBuilder::new("m4_actual_sdk_network_loopback")
            .connect_grpc_opts(format!("rerun+http://{address}/proxy"))?;
        for frame in 0..4 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world/points",
                &re_sdk_types::archetypes::Points3D::new([[frame as f32, 1., 2.]]),
            )?;
            rec.flush_blocking()?;
            thread::sleep(Duration::from_millis(30));
        }
        wait(&served, |s| s.log_messages >= 5)?;
        wait(&connected, |s| s.log_messages >= 5)?;
        let left = served.snapshot()?;
        let right = connected.snapshot()?;
        assert_eq!(left.recordings[0].store_id, right.recordings[0].store_id);
        for hub in [&served_hub, &connected_hub] {
            let samples = hub.lock().unwrap().sample(
                "frame",
                &[3],
                &["world/points".into()],
                &re_log_types::EntityPath::root(),
            )?;
            assert_eq!(samples[0].point_count, Some(1));
        }
        let previous = connected.status().log_messages;
        rec.set_time_sequence("frame", 9);
        rec.log(
            "world/points",
            &re_sdk_types::archetypes::Points3D::new([[9., 1., 2.], [9., 3., 4.]]),
        )?;
        rec.flush_blocking()?;
        wait(&connected, |s| s.log_messages > previous)?;
        let samples = connected_hub.lock().unwrap().sample(
            "frame",
            &[9],
            &["world/points".into()],
            &re_log_types::EntityPath::root(),
        )?;
        assert_eq!(samples[0].point_count, Some(2));
        assert!(connected.close()? < Duration::from_secs(2));
        assert!(served.close()? < Duration::from_secs(2));
        assert_eq!(connected.status().state, SourceState::Closed);
        assert_eq!(served.status().state, SourceState::Closed);
        Ok(())
    }
    #[test]
    fn shutdown_cancels_waiting_store_lock_without_leaking_worker() -> Result<()> {
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (tx, rx) = re_log_channel::log_channel(re_log_channel::LogSource::Sdk);
        let mut source = LiveSource::from_receiver(rx, hub.clone(), LiveOptions::default())?;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("m4_close_while_store_busy").memory()?;
        rec.log(
            "points",
            &re_sdk_types::archetypes::Points3D::new([[0., 0., 0.]]),
        )?;
        rec.flush_blocking()?;
        let _busy = hub.lock().unwrap();
        for message in memory.take() {
            tx.send(DataSourceMessage::LogMsg(message))
                .map_err(|_| anyhow::anyhow!("Receiver closed"))?;
        }
        thread::sleep(Duration::from_millis(50));
        assert!(source.close()? < Duration::from_secs(1));
        assert_eq!(source.status().state, SourceState::Closed);
        Ok(())
    }
}
#[cfg(test)]
mod bounded_network_tests {
    use super::*;
    #[test]
    fn grpc_write_rejects_encoded_packet_above_limit_before_source_admission() -> Result<()> {
        use re_protos::{
            log_msg::v1alpha1::{ArrowMsg, LogMsg, log_msg::Msg},
            sdk_comms::v1alpha1::{
                WriteMessagesRequest, message_proxy_service_client::MessageProxyServiceClient,
            },
        };
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut source, address) = LiveSource::serve(
            "127.0.0.1:0".parse()?,
            hub.clone(),
            LiveOptions {
                max_message_bytes: 1024,
                ..Default::default()
            },
        )?;
        let runtime = tokio::runtime::Builder::new_current_thread()
            .enable_all()
            .build()?;
        runtime.block_on(async {
            let mut client = MessageProxyServiceClient::new(
                tonic::transport::Endpoint::new(format!("http://{address}"))?
                    .connect()
                    .await?,
            );
            let request = WriteMessagesRequest {
                log_msg: Some(LogMsg {
                    msg: Some(Msg::ArrowMsg(ArrowMsg {
                        payload: vec![37u8; 4096].into(),
                        ..Default::default()
                    })),
                }),
            };
            let error = client
                .write_messages(futures::stream::iter([request]))
                .await
                .unwrap_err();
            ensure!(
                matches!(
                    error.code(),
                    tonic::Code::OutOfRange | tonic::Code::ResourceExhausted
                ),
                "Wrong oversize rejection: {error}"
            );
            Ok::<_, anyhow::Error>(())
        })?;
        assert!(hub.lock().unwrap().recordings().next().is_none());
        assert_eq!(source.status().log_messages, 0);
        assert!(source.close()? < Duration::from_secs(2));
        Ok(())
    }
    #[test]
    fn grpc_read_expansion_or_frame_limit_is_terminal_not_an_endless_reconnect() -> Result<()> {
        let served_hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut server, address) =
            LiveSource::serve("127.0.0.1:0".parse()?, served_hub, LiveOptions::default())?;
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let mut reader = LiveSource::connect(
            format!("rerun+http://{address}/proxy"),
            hub.clone(),
            LiveOptions {
                max_message_bytes: 1024,
                ..Default::default()
            },
        )?;
        let ready_deadline = Instant::now() + Duration::from_secs(10);
        while !reader.status().transport_ready && Instant::now() < ready_deadline {
            thread::sleep(Duration::from_millis(5));
        }
        ensure!(reader.status().transport_ready, "Reader did not attach");
        let rec = re_sdk::RecordingStreamBuilder::new("m4_bounded_real_sdk_proxy_read")
            .connect_grpc_opts(format!("rerun+http://{address}/proxy"))?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "points",
            &re_sdk_types::archetypes::Points3D::new(
                (0..4096).map(|n| [(n as f32).sin(), (n as f32).cos(), n as f32]),
            ),
        )?;
        rec.flush_blocking()?;
        let until = Instant::now() + Duration::from_secs(10);
        while reader.status().state != SourceState::Failed && Instant::now() < until {
            thread::sleep(Duration::from_millis(10));
        }
        let status = reader.status();
        assert_eq!(status.state, SourceState::Failed, "{status:?}");
        assert_eq!(status.reconnects, 0);
        assert!(
            reader
                .snapshot()?
                .recordings
                .iter()
                .all(|r| r.dirty.entities.is_empty())
        );
        assert!(reader.close()? < Duration::from_secs(2));
        assert!(server.close()? < Duration::from_secs(2));
        Ok(())
    }
}
#[cfg(test)]
mod reconnect_network_tests {
    use super::*;
    use re_log_encoding::ToTransport;
    fn until(predicate: impl Fn() -> bool) -> Result<()> {
        let deadline = Instant::now() + Duration::from_secs(10);
        while Instant::now() < deadline {
            if predicate() {
                return Ok(());
            }
            thread::sleep(Duration::from_millis(5));
        }
        anyhow::bail!("Reconnect condition timed out")
    }
    fn send(address: std::net::SocketAddr, messages: &[re_log_msg::LogMsg]) -> Result<()> {
        use re_protos::sdk_comms::v1alpha1::{
            WriteMessagesRequest, message_proxy_service_client::MessageProxyServiceClient,
        };
        let requests: Vec<_> = messages
            .iter()
            .map(|m| {
                Ok(WriteMessagesRequest {
                    log_msg: Some(
                        m.to_transport(re_log_encoding::rrd::Compression::LZ4)?
                            .into(),
                    ),
                })
            })
            .collect::<Result<_>>()?;
        tokio::runtime::Builder::new_current_thread()
            .enable_all()
            .build()?
            .block_on(async {
                let channel = tonic::transport::Endpoint::new(format!("http://{address}"))?
                    .connect()
                    .await?;
                MessageProxyServiceClient::new(channel)
                    .write_messages(futures::stream::iter(requests))
                    .await?;
                Ok(())
            })
    }
    #[test]
    fn actual_network_reconnect_replays_original_chunkids_once_and_keeps_new_rows() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("m4_exact_network_reconnect").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "sensor",
            &re_sdk_types::archetypes::Points3D::new([[1., 0., 0.]]),
        )?;
        rec.flush_blocking()?;
        let original = storage.take();
        let chunks = original
            .iter()
            .filter(|m| matches!(m, re_log_msg::LogMsg::ArrowMsg(..)))
            .count();
        assert!(chunks > 0);
        let (mut upstream, address) = LiveSource::serve(
            "127.0.0.1:0".parse()?,
            Arc::new(Mutex::new(StoreHub::default())),
            LiveOptions::default(),
        )?;
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let mut reader = LiveSource::connect(
            format!("rerun+http://{address}/proxy"),
            hub.clone(),
            LiveOptions::default(),
        )?;
        until(|| reader.status().transport_ready)?;
        send(address, &original)?;
        until(|| reader.status().log_messages >= original.len() as u64)?;
        let store = reader.snapshot()?.recordings[0].store_id.clone();
        upstream.close()?;
        let (mut replacement, _) = LiveSource::serve(
            address,
            Arc::new(Mutex::new(StoreHub::default())),
            LiveOptions::default(),
        )?;
        until(|| reader.status().reconnects > 0 && reader.status().transport_ready)?;
        send(address, &original)?;
        until(|| {
            reader.snapshot().is_ok_and(|s| {
                s.recordings
                    .iter()
                    .any(|r| r.duplicate_chunks >= chunks as u64)
            })
        })?;
        assert_eq!(reader.snapshot()?.recordings[0].store_id, store);
        rec.set_time_sequence("frame", 1);
        rec.log(
            "sensor",
            &re_sdk_types::archetypes::Points3D::new([[2., 0., 0.], [3., 0., 0.]]),
        )?;
        rec.flush_blocking()?;
        send(address, &storage.take())?;
        until(|| {
            hub.lock()
                .unwrap()
                .sample(
                    "frame",
                    &[1],
                    &["sensor".into()],
                    &re_log_types::EntityPath::root(),
                )
                .is_ok_and(|s| s[0].point_count == Some(2))
        })?;
        let snapshot = reader.snapshot()?;
        assert_eq!(snapshot.recordings[0].duplicate_chunks, chunks as u64);
        assert!(snapshot.source.reconnects > 0);
        assert_eq!(snapshot.source.state, SourceState::Streaming);
        reader.close()?;
        replacement.close()?;
        Ok(())
    }
    #[test]
    fn actual_disconnect_after_dedup_expiry_requires_resync_and_retains_recording() -> Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("m4_network_expired_resume").memory()?;
        for frame in 0..4 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "sensor",
                &re_sdk_types::archetypes::Points3D::new([[frame as f32, 0., 0.]]),
            )?;
            rec.flush_blocking()?;
        }
        let messages = memory.take();
        assert!(
            messages
                .iter()
                .filter(|m| matches!(m, re_log_msg::LogMsg::ArrowMsg(..)))
                .count()
                > 1
        );
        let (mut upstream, address) = LiveSource::serve(
            "127.0.0.1:0".parse()?,
            Arc::new(Mutex::new(StoreHub::default())),
            LiveOptions::default(),
        )?;
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let mut reader = LiveSource::connect(
            format!("rerun+http://{address}/proxy"),
            hub,
            LiveOptions {
                dedup_chunks: 1,
                ..Default::default()
            },
        )?;
        until(|| reader.status().transport_ready)?;
        send(address, &messages)?;
        until(|| reader.status().log_messages >= messages.len() as u64)?;
        let before = reader.snapshot()?;
        assert!(before.recordings[0].resync_required);
        upstream.close()?;
        until(|| reader.status().state == SourceState::ResyncRequired)?;
        let after = reader.snapshot()?;
        assert_eq!(after.recordings[0].store_id, before.recordings[0].store_id);
        assert_eq!(
            after.recordings[0]
                .timelines
                .iter()
                .map(|t| t.range)
                .collect::<Vec<_>>(),
            before.recordings[0]
                .timelines
                .iter()
                .map(|t| t.range)
                .collect::<Vec<_>>()
        );
        reader.close()?;
        assert_eq!(reader.status().state, SourceState::ResyncRequired);
        Ok(())
    }
}
