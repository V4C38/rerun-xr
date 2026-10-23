//! One bounded writer per connection. It owns the sink; the source/control reader
//! remains independent while immutable bytes pace. Drop aborts and releases every
//! queued lease. Legacy send() waits for its actual sink write exactly as before.
use super::{
    policy::{Limit, Pacer},
    segments,
};
use anyhow::{Result, anyhow, ensure};
use axum::extract::ws::{Message, WebSocket as AxumSocket};
use futures::{
    SinkExt, StreamExt,
    stream::{SplitSink, SplitStream},
};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, AtomicU64, Ordering},
};
use std::time::{Duration, Instant};
use tokio::sync::{Notify, OwnedSemaphorePermit, Semaphore, mpsc, oneshot};
use tokio::task::JoinHandle;
const CONTROL_BYTES: usize = 8 * 1024 * 1024;
const DATA_BYTES: usize = 128 * 1024 * 1024 + 64 * 1024;
const BLOB_BYTES: usize = 64 * 1024 * 1024 + 24;
pub type Lease = Box<dyn Send + Sync>;
pub type Admission = Arc<dyn Fn(usize, bool) -> Result<Lease> + Send + Sync>;
struct Pending {
    message: Message,
    epoch: u64,
    blob_epoch: Option<u64>,
    live: Option<Arc<AtomicBool>>,
    _permit: Arc<OwnedSemaphorePermit>,
    _blob_permit: Option<Arc<OwnedSemaphorePermit>>,
    _lease: Option<Arc<Lease>>,
    ack: Option<oneshot::Sender<std::result::Result<(), String>>>,
}
struct Shared {
    started: Instant,
    streams: Mutex<std::collections::BTreeMap<u32, Arc<AtomicBool>>>,
    enabled: AtomicBool,
    zstd: AtomicBool,
    epoch: AtomicU64,
    blob_epoch: AtomicU64,
    limit: AtomicU64,
    wire: AtomicU64,
    messages: AtomicU64,
    segments: AtomicU64,
    queued: AtomicU64,
    peak: AtomicU64,
    error: Mutex<Option<String>>,
    done: Notify,
    changed: Notify,
    admission: Mutex<Option<Admission>>,
}
struct Active {
    pending: Pending,
    offset: usize,
    id: u64,
    started: bool,
    compression: Option<super::compression::Job>,
    compression_done: bool,
}
pub struct WebSocket {
    reader: SplitStream<AxumSocket>,
    control: mpsc::Sender<Pending>,
    data: mpsc::Sender<Pending>,
    control_bytes: Arc<Semaphore>,
    data_bytes: Arc<Semaphore>,
    blob_bytes: Arc<Semaphore>,
    shared: Arc<Shared>,
    writer: JoinHandle<()>,
}
impl WebSocket {
    pub fn new(socket: AxumSocket) -> Self {
        let (sink, reader) = socket.split();
        let (control, cr) = mpsc::channel(64);
        let (data, dr) = mpsc::channel(128);
        let shared = Arc::new(Shared {
            started: Instant::now(),
            streams: Mutex::new(std::collections::BTreeMap::new()),
            enabled: AtomicBool::new(false),
            zstd: AtomicBool::new(false),
            epoch: AtomicU64::new(0),
            blob_epoch: AtomicU64::new(0),
            limit: AtomicU64::new(8_000_000),
            wire: AtomicU64::new(0),
            messages: AtomicU64::new(0),
            segments: AtomicU64::new(0),
            queued: AtomicU64::new(0),
            peak: AtomicU64::new(0),
            error: Mutex::new(None),
            done: Notify::new(),
            changed: Notify::new(),
            admission: Mutex::new(None),
        });
        let state = shared.clone();
        let writer = tokio::spawn(async move {
            let result = write(sink, cr, dr, &state).await;
            let queued = state.queued.swap(0, Ordering::AcqRel);
            if let Err(error) = result {
                eprintln!("Network writer failed (queued_bytes={queued}): {error}");
                *state.error.lock().unwrap() = Some(error.to_string());
            }
            state.done.notify_waiters();
        });
        Self {
            reader,
            control,
            data,
            control_bytes: Arc::new(Semaphore::new(CONTROL_BYTES)),
            data_bytes: Arc::new(Semaphore::new(DATA_BYTES)),
            blob_bytes: Arc::new(Semaphore::new(BLOB_BYTES)),
            shared,
            writer,
        }
    }
    pub fn configure(&self, limit: Limit, admission: Option<Admission>) {
        *self.shared.admission.lock().unwrap() = admission;
        self.shared.limit.store(limit.0, Ordering::Release);
        self.shared.enabled.store(true, Ordering::Release);
        self.shared.changed.notify_one();
    }
    pub fn configure_compression(&self, enabled: bool, admission: Option<Admission>) {
        if enabled {
            *self.shared.admission.lock().unwrap() = admission;
        }
        self.shared.zstd.store(enabled, Ordering::Release);
    }
    pub fn network_enabled(&self) -> bool {
        self.shared.enabled.load(Ordering::Acquire)
    }
    pub fn stop_stream(&self, id: u32) {
        if let Some(live) = self.shared.streams.lock().unwrap().remove(&id) {
            live.store(false, Ordering::Release);
            self.shared.changed.notify_one();
        }
    }
    fn packet_live(&self, message: &Message) -> Result<Option<Arc<AtomicBool>>> {
        if let Message::Binary(bytes) = message
            && bytes.starts_with(b"VSMP")
        {
            ensure!(bytes.len() >= 40, "Invalid internal video packet");
            let id = u32::from_le_bytes(bytes[24..28].try_into()?);
            let mut streams = self.shared.streams.lock().unwrap();
            ensure!(
                streams.contains_key(&id) || streams.len() < 8,
                "Native stream transport admission exceeds8"
            );
            return Ok(Some(
                streams
                    .entry(id)
                    .or_insert_with(|| Arc::new(AtomicBool::new(true)))
                    .clone(),
            ));
        }
        Ok(None)
    }
    pub fn cancel_blobs(&self) {
        self.shared.blob_epoch.fetch_add(1, Ordering::AcqRel);
        self.shared.changed.notify_one();
    }
    pub fn advance_epoch(&self) {
        self.shared.epoch.fetch_add(1, Ordering::AcqRel);
        self.shared.changed.notify_one();
    }
    pub fn elapsed_seconds(&self) -> f64 {
        self.shared.started.elapsed().as_secs_f64()
    }
    pub fn counters(&self) -> (u64, u64, u64, u64, u64) {
        (
            self.shared.wire.load(Ordering::Acquire),
            self.shared.messages.load(Ordering::Acquire),
            self.shared.segments.load(Ordering::Acquire),
            self.shared.queued.load(Ordering::Acquire),
            self.shared.peak.load(Ordering::Acquire),
        )
    }
    fn writer_error(&self) -> anyhow::Error {
        let reason = self
            .shared
            .error
            .lock()
            .unwrap()
            .clone()
            .unwrap_or_else(|| "writer task ended".into());
        anyhow!("Network writer stopped: {reason}")
    }
    pub async fn recv(&mut self) -> Option<std::result::Result<Message, axum::Error>> {
        if self.writer.is_finished() {
            return None;
        }
        tokio::select! {message=self.reader.next()=>message,_=self.shared.done.notified()=>None}
    }
    fn lease(&self, bytes: usize, control: bool) -> Result<Option<Lease>> {
        self.shared
            .admission
            .lock()
            .unwrap()
            .as_ref()
            .map(|admit| {
                admit(
                    bytes
                        .checked_mul(2)
                        .and_then(|n| n.checked_add(256))
                        .ok_or_else(|| anyhow!("Network queue allocation overflow"))?,
                    control,
                )
            })
            .transpose()
    }
    fn account(&self, n: usize) {
        let now = self.shared.queued.fetch_add(n as u64, Ordering::AcqRel) + n as u64;
        self.shared.peak.fetch_max(now, Ordering::AcqRel);
    }
    /// Blob requests defer explicitly instead of waiting in the receive loop for a
    /// large queued frame; the client retries against the same immutable identity.
    pub fn try_blob(&self, bytes: &[u8]) -> Result<bool> {
        ensure!(
            bytes.len() <= 64 * 1024 * 1024 + 24,
            "Binary exceeds frame limit"
        );
        let Ok(blob_permit) = self
            .blob_bytes
            .clone()
            .try_acquire_many_owned(bytes.len() as u32)
        else {
            return Ok(false);
        };
        let Ok(permit) = self
            .data_bytes
            .clone()
            .try_acquire_many_owned(bytes.len() as u32)
        else {
            return Ok(false);
        };
        let lease = match self.lease(bytes.len(), false) {
            Ok(value) => value,
            Err(_) => return Ok(false),
        };
        let n = bytes.len();
        let item = Pending {
            message: Message::Binary(bytes.to_vec().into()),
            blob_epoch: Some(self.shared.blob_epoch.load(Ordering::Acquire)),
            live: None,
            epoch: self.shared.epoch.load(Ordering::Acquire),
            _permit: Arc::new(permit),
            _blob_permit: Some(Arc::new(blob_permit)),
            _lease: lease.map(Arc::new),
            ack: None,
        };
        self.account(n);
        if self.data.try_send(item).is_err() {
            self.shared.queued.fetch_sub(n as u64, Ordering::AcqRel);
            return Ok(false);
        }
        Ok(true)
    }
    pub async fn send(&mut self, message: Message) -> Result<()> {
        let n = size(&message);
        let data = matches!(message, Message::Binary(_));
        let bound = if data { DATA_BYTES } else { CONTROL_BYTES };
        ensure!(n <= bound, "Network message exceeds queue bound");
        let permit = if data {
            self.data_bytes.clone()
        } else {
            self.control_bytes.clone()
        }
        .acquire_many_owned(n as u32)
        .await?;
        let lease = self.lease(n, !data)?;
        let enabled = self.shared.enabled.load(Ordering::Acquire);
        let (tx, rx) = oneshot::channel();
        let live = self.packet_live(&message)?;
        let item = Pending {
            message,
            blob_epoch: None,
            live,
            epoch: self.shared.epoch.load(Ordering::Acquire),
            _permit: Arc::new(permit),
            _blob_permit: None,
            _lease: lease.map(Arc::new),
            ack: (!enabled || !data).then_some(tx),
        };
        self.account(n);
        let result = if data {
            self.data.send(item).await
        } else {
            self.control.send(item).await
        };
        if result.is_err() {
            self.shared.queued.fetch_sub(n as u64, Ordering::AcqRel);
            return Err(self.writer_error());
        }
        if !enabled || !data {
            rx.await
                .map_err(|_| self.writer_error())?
                .map_err(|e| anyhow!(e))?;
        }
        Ok(())
    }
    /// EOF belongs behind this stream's packets, never ahead on priority controls.
    pub async fn video_end(&mut self, id: u32, message: Message) -> Result<()> {
        if !self.network_enabled() {
            return self.send(message).await;
        }
        let n = size(&message);
        ensure!(n <= 8192, "Video EOF control exceeds bound");
        let permit = self.data_bytes.clone().acquire_many_owned(n as u32).await?;
        let lease = self.lease(n, true)?;
        let live = self.shared.streams.lock().unwrap().get(&id).cloned();
        let item = Pending {
            message,
            blob_epoch: None,
            live,
            epoch: self.shared.epoch.load(Ordering::Acquire),
            _permit: Arc::new(permit),
            _blob_permit: None,
            _lease: lease.map(Arc::new),
            ack: None,
        };
        self.account(n);
        if self.data.send(item).await.is_err() {
            self.shared.queued.fetch_sub(n as u64, Ordering::AcqRel);
            return Err(self.writer_error());
        }
        Ok(())
    }
    pub async fn close(&mut self) -> Result<()> {
        self.advance_epoch();
        self.send(Message::Close(None)).await
    }
}
impl Drop for WebSocket {
    fn drop(&mut self) {
        self.writer.abort();
    }
}
fn size(m: &Message) -> usize {
    match m {
        Message::Text(v) => v.len(),
        Message::Binary(v) | Message::Ping(v) | Message::Pong(v) => v.len(),
        Message::Close(value) => value.as_ref().map_or(0, |v| 2 + v.reason.len()),
    }
}
fn finish(mut active: Active, state: &Shared, result: std::result::Result<(), String>) {
    state
        .queued
        .fetch_sub(size(&active.pending.message) as u64, Ordering::AcqRel);
    if let Some(ack) = active.pending.ack.take() {
        let _ = ack.send(result);
    }
}
async fn write(
    mut sink: SplitSink<AxumSocket, Message>,
    mut control: mpsc::Receiver<Pending>,
    mut data: mpsc::Receiver<Pending>,
    state: &Shared,
) -> Result<()> {
    let start = Instant::now();
    let mut pacer =
        Pacer::new(Limit(state.limit.load(Ordering::Acquire)), 0.).map_err(|e| anyhow!(e))?;
    let mut current_limit = state.limit.load(Ordering::Acquire);
    let mut data_active: Option<Active> = None;
    let mut control_active: Option<Active> = None;
    let mut identity = 0u64;
    loop {
        if control_active.is_none()
            && let Ok(item) = control.try_recv()
        {
            identity = identity
                .checked_add(1)
                .ok_or_else(|| anyhow!("Network transfer ID exhausted"))?;
            control_active = Some(Active {
                pending: item,
                offset: 0,
                id: identity,
                started: false,
                compression: None,
                compression_done: false,
            });
        }
        if data_active.is_none()
            && let Ok(item) = data.try_recv()
        {
            identity = identity
                .checked_add(1)
                .ok_or_else(|| anyhow!("Network transfer ID exhausted"))?;
            data_active = Some(Active {
                pending: item,
                offset: 0,
                id: identity,
                started: false,
                compression: None,
                compression_done: false,
            });
        }
        if control_active.is_none() && data_active.is_none() {
            tokio::select! {biased;item=control.recv()=>if let Some(item)=item{identity+=1;control_active=Some(Active{pending:item,offset:0,id:identity,started:false,compression:None,compression_done:false});}else{break},item=data.recv()=>if let Some(item)=item{identity+=1;data_active=Some(Active{pending:item,offset:0,id:identity,started:false,compression:None,compression_done:false});}else{break},_=state.changed.notified()=>{}}
            continue;
        }
        if control_active.is_none()
            && let Some(active) = data_active.as_mut()
        {
            let stale = active.pending.epoch != state.epoch.load(Ordering::Acquire)
                || active
                    .pending
                    .blob_epoch
                    .is_some_and(|e| e != state.blob_epoch.load(Ordering::Acquire))
                || active
                    .pending
                    .live
                    .as_ref()
                    .is_some_and(|v| !v.load(Ordering::Acquire));
            if !stale && !active.compression_done && state.zstd.load(Ordering::Acquire) {
                if active.compression.is_none() {
                    if let Message::Binary(bytes) = &active.pending.message {
                        if bytes.len() >= 280
                            && bytes.get(4).is_some_and(|minor| *minor <= 1)
                            && bytes.get(5) == Some(&0)
                            && bytes.get(6..8) == Some(&[0, 0])
                        {
                            let pin = super::compression::Pin::new(
                                active.pending._permit.clone(),
                                active.pending._blob_permit.clone(),
                                active.pending._lease.clone(),
                            );
                            active.compression = Some(super::compression::Job::start(
                                bytes.clone(),
                                pin,
                                state.admission.lock().unwrap().clone(),
                            ));
                        } else {
                            active.compression_done = true;
                        }
                    } else {
                        active.compression_done = true;
                    }
                }
                if let Some(job) = active.compression.as_mut() {
                    tokio::select! {biased;
                        item=control.recv()=>{if let Some(item)=item {identity+=1;control_active=Some(Active{pending:item,offset:0,id:identity,started:false,compression:None,compression_done:true});}else{break;}}
                        _=state.changed.notified()=>{}
                        result=job.complete()=>{
                            let mut prepared=result?;
                                if let Some(bytes)=prepared.frame.take() {let before=size(&active.pending.message);let after=bytes.len();active.pending.message=Message::Binary(bytes.into());state.queued.fetch_sub((before-after)as u64,Ordering::AcqRel);}
                            active.compression_done=true;active.compression=None;
                        }
                    }
                    continue;
                }
            }
        }
        let target = if control_active.is_some() {
            &mut control_active
        } else {
            &mut data_active
        };
        let active = target.as_mut().unwrap();
        if (active
            .pending
            .blob_epoch
            .is_some_and(|epoch| epoch != state.blob_epoch.load(Ordering::Acquire))
            || active.pending.epoch != state.epoch.load(Ordering::Acquire)
            || active
                .pending
                .live
                .as_ref()
                .is_some_and(|live| !live.load(Ordering::Acquire)))
            && state.enabled.load(Ordering::Acquire)
        {
            let blob = match &active.pending.message {
                Message::Binary(bytes) if bytes.len() >= 24 && &bytes[..4] != b"VSMP" => {
                    Some(u64::from_le_bytes(bytes[8..16].try_into().unwrap()))
                }
                _ => None,
            };
            if active.started || blob.is_some() {
                let cancel = serde_json::json!({"type":"network_cancel","transfer_id":active.id,"started":active.started,"blob_id":blob});
                let text = serde_json::to_string(&cancel)? + "\n";
                short_write(
                    &mut sink,
                    Message::Text(text.into()),
                    state,
                    &mut pacer,
                    start,
                )
                .await?;
            }
            finish(target.take().unwrap(), state, Ok(()));
            continue;
        }
        let enabled = state.enabled.load(Ordering::Acquire);
        let latest = state.limit.load(Ordering::Acquire);
        if latest != current_limit && latest > 0 {
            pacer
                .set_limit(Limit(latest), start.elapsed().as_secs_f64())
                .map_err(|e| anyhow!(e))?;
            current_limit = latest;
        }
        let (text, bytes) = match &active.pending.message {
            Message::Text(text) => (true, text.as_bytes()),
            Message::Binary(bytes) => (false, bytes.as_ref()),
            _ => {
                let active = target.take().unwrap();
                short_write(
                    &mut sink,
                    active.pending.message.clone(),
                    state,
                    &mut pacer,
                    start,
                )
                .await?;
                finish(active, state, Ok(()));
                continue;
            }
        };
        let segmented = enabled && (bytes.len() > segments::CHUNK_BYTES || !text);
        let end = if segmented {
            (active.offset + segments::CHUNK_BYTES).min(bytes.len())
        } else {
            bytes.len()
        };
        let frame = if segmented {
            Message::Binary(segments::encode(active.id, text, bytes, active.offset)?.into())
        } else {
            active.pending.message.clone()
        };
        let wire = wire_size(&frame);
        if enabled && latest > 0 {
            let delay = pacer
                .delay(wire, start.elapsed().as_secs_f64())
                .map_err(|e| anyhow!(e))?;
            if delay > 0. {
                if control_active.is_none() {
                    tokio::select! {biased;item=control.recv()=>{if let Some(item)=item{identity+=1;control_active=Some(Active{pending:item,offset:0,id:identity,started:false,compression:None,compression_done:false});}continue},_=state.changed.notified()=>continue,_=tokio::time::sleep(Duration::from_secs_f64(delay))=>{}}
                } else {
                    tokio::select! {_=state.changed.notified()=>continue,_=tokio::time::sleep(Duration::from_secs_f64(delay))=>{}}
                }
            }
        }
        // No source/hub lock is held by the writer. Exactly one bounded16KiB frame copy.
        tokio::time::timeout(Duration::from_secs(2), sink.send(frame))
            .await
            .map_err(|_| anyhow!("Network peer stalled"))??;
        if enabled && latest > 0 {
            pacer
                .sent(wire, start.elapsed().as_secs_f64())
                .map_err(|e| anyhow!(e))?;
        }
        state.wire.fetch_add(wire as u64, Ordering::AcqRel);
        state.messages.fetch_add(1, Ordering::AcqRel);
        if segmented {
            state.segments.fetch_add(1, Ordering::AcqRel);
        }
        let target = if control_active.is_some() {
            &mut control_active
        } else {
            &mut data_active
        };
        let active = target.as_mut().unwrap();
        active.offset = end;
        active.started = segmented;
        if end == size(&active.pending.message) {
            finish(target.take().unwrap(), state, Ok(()));
        }
    }
    sink.close().await?;
    Ok(())
}

fn wire_size(message: &Message) -> usize {
    let n = size(message);
    n + if n <= 125 {
        2
    } else if n <= 65535 {
        4
    } else {
        10
    }
}
async fn short_write(
    sink: &mut SplitSink<AxumSocket, Message>,
    message: Message,
    state: &Shared,
    pacer: &mut Pacer,
    start: Instant,
) -> Result<()> {
    let n = wire_size(&message);
    let limit = state.limit.load(Ordering::Acquire);
    let paced = state.enabled.load(Ordering::Acquire) && limit > 0;
    if paced {
        pacer
            .set_limit(Limit(limit), start.elapsed().as_secs_f64())
            .map_err(|e| anyhow!(e))?;
        let delay = pacer
            .delay(n, start.elapsed().as_secs_f64())
            .map_err(|e| anyhow!(e))?;
        if delay > 0. {
            tokio::time::sleep(Duration::from_secs_f64(delay)).await;
        }
    }
    tokio::time::timeout(Duration::from_secs(2), sink.send(message))
        .await
        .map_err(|_| anyhow!("Network peer stalled"))??;
    if paced {
        pacer
            .sent(n, start.elapsed().as_secs_f64())
            .map_err(|e| anyhow!(e))?;
    }
    state.wire.fetch_add(n as u64, Ordering::AcqRel);
    state.messages.fetch_add(1, Ordering::AcqRel);
    Ok(())
}
