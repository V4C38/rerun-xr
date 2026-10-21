//! Global decoder actor. No codec/file work runs under StoreHub's mutex or a socket executor.
use anyhow::{Context as _, Result, ensure};
use rerun_xr_audio::cache::{AudioCache, AudioState};
use rerun_xr_ingest::audio::AudioAsset;
use std::{
    collections::{BTreeMap, BTreeSet},
    path::PathBuf,
    sync::{
        Arc, Mutex, Weak,
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc::{self, SyncSender},
    },
    thread::JoinHandle,
    time::Duration,
};
const MAX_QUEUED_BYTES: u64 = 128 * 1024 * 1024;
static NEXT_SESSION: AtomicU64 = AtomicU64::new(1);
static NEXT_RESERVATION: AtomicU64 = AtomicU64::new(1);
#[derive(Clone)]
pub struct Job {
    pub consumer: String,
    pub asset: AudioAsset,
    pub source_guard: Option<Arc<dyn Send + Sync>>,
}
#[derive(Default)]
struct Admission {
    sessions: BTreeMap<u64, BTreeMap<String, String>>,
    queued_bytes: u64,
    committed: BTreeMap<u64, usize>,
    pending: BTreeMap<(u64, u64), usize>,
}
struct QueueCharge {
    admission: Weak<Mutex<Admission>>,
    bytes: u64,
}
impl Drop for QueueCharge {
    fn drop(&mut self) {
        if let Some(admission) = self.admission.upgrade()
            && let Ok(mut a) = admission.lock()
        {
            a.queued_bytes = a.queued_bytes.saturating_sub(self.bytes);
        }
    }
}
struct Command {
    session: u64,
    jobs: Vec<Job>,
    _charge: QueueCharge,
}
#[derive(Default)]
struct Shared {
    states: BTreeMap<String, AudioState>,
    error: Option<String>,
    revision: u64,
    retry: BTreeSet<String>,
}
pub struct Coordinator {
    sender: Option<SyncSender<Command>>,
    admission: Arc<Mutex<Admission>>,
    shared: Arc<Mutex<Shared>>,
    stop: Arc<AtomicBool>,
    thread: Mutex<Option<JoinHandle<()>>>,
}
impl Coordinator {
    pub fn start(root: PathBuf, worker: PathBuf) -> Result<Arc<Self>> {
        let (sender, receiver) = mpsc::sync_channel::<Command>(2);
        let admission = Arc::new(Mutex::new(Admission::default()));
        let shared = Arc::new(Mutex::new(Shared::default()));
        let stop = Arc::new(AtomicBool::new(false));
        let a = admission.clone();
        let s = shared.clone();
        let cancelled = stop.clone();
        let thread = std::thread::Builder::new()
            .name("audio-cache-owner".into())
            .spawn(move || {
                let result = (|| -> Result<()> {
                    let mut cache = AudioCache::new(root, worker)?;
                    let mut guards = BTreeMap::<String, Arc<dyn Send + Sync>>::new();
                    while !cancelled.load(Ordering::Acquire) {
                        match receiver.recv_timeout(Duration::from_millis(20)) {
                            Ok(command) => {
                                let visible=a.lock().map_err(|_|anyhow::anyhow!("Audio admission poisoned"))?.sessions.values().flat_map(|v|v.keys().cloned()).collect::<BTreeSet<_>>();cache.retain_consumers(&visible)?;
                        for job in &command.jobs {
                                    let active = a
                                        .lock()
                                        .map_err(|_| anyhow::anyhow!("Audio admission poisoned"))?
                                        .sessions
                                        .get(&command.session)
                                        .is_some_and(|v| {
                                            v.get(&job.consumer) == Some(&job.asset.identity)
                                        });
                                    if !active {
                                        continue;
                                    }
                                    if let Some(blob) = &job.asset.blob {
                                        if let Some(guard) = &job.source_guard {
                                            guards
                                                .entry(job.asset.identity.clone())
                                                .or_insert_with(|| guard.clone());
                                        }
                                        if let Err(e)=cache.request(&job.consumer,&job.asset.identity,&blob.0,job.asset.media_type.as_deref()){
                                let mut shared=s.lock().map_err(|_|anyhow::anyhow!("Audio state poisoned"))?;
                                let retryable=matches!(e.downcast_ref::<rerun_xr_audio::cache::CachePressure>(),Some(rerun_xr_audio::cache::CachePressure::Queue))||matches!(e.downcast_ref::<rerun_xr_audio::cache::CachePressure>(),Some(rerun_xr_audio::cache::CachePressure::Disk))&&(cache.helper_active()||cache.pending_count()>0);
                                let was_preparing=matches!(shared.states.get(&job.asset.identity),Some(AudioState::Preparing));
                                if retryable{shared.retry.insert(job.asset.identity.clone());shared.states.insert(job.asset.identity.clone(),AudioState::Preparing);}else{shared.retry.remove(&job.asset.identity);shared.states.insert(job.asset.identity.clone(),AudioState::Failed(e.to_string().chars().take(1024).collect()));}
                                if !retryable||!was_preparing{shared.revision=shared.revision.wrapping_add(1);}guards.remove(&job.asset.identity);
                            }else{s.lock().map_err(|_|anyhow::anyhow!("Audio state poisoned"))?.retry.remove(&job.asset.identity);}
                                    }
                                }
                            }
                            Err(mpsc::RecvTimeoutError::Timeout) => {}
                            Err(mpsc::RecvTimeoutError::Disconnected) => break,
                        }
                        let bindings = a
                            .lock()
                            .map_err(|_| anyhow::anyhow!("Audio admission poisoned"))?
                            .sessions
                            .values()
                            .flat_map(|v| v.iter().map(|(k, v)| (k.clone(), v.clone())))
                            .collect::<BTreeMap<_, _>>();
                        let consumers = bindings.keys().cloned().collect::<BTreeSet<_>>();
                        cache.retain_consumers(&consumers)?;
                        let identities = bindings.values().cloned().collect::<BTreeSet<_>>();
                        let mut state = s
                            .lock()
                            .map_err(|_| anyhow::anyhow!("Audio state poisoned"))?;
                        state.states.retain(|id, _| identities.contains(id));state.retry.retain(|id|identities.contains(id));
                        for id in &identities {
                            if let Some(value) = cache.lookup(id) {
                                let finished = !matches!(value, AudioState::Preparing);
                                if finished {
                                    guards.remove(id);
                                }
                                let changed = match (state.states.get(id), &value) {
                                    (Some(AudioState::Ready(_)), AudioState::Ready(_)) => false,
                                    (Some(AudioState::Preparing), AudioState::Preparing) => false,
                                    (Some(AudioState::Failed(a)), AudioState::Failed(b)) => a != b,
                                    _ => true,
                                };
                                if changed {
                                    state.revision = state.revision.wrapping_add(1);
                                }
                                state.states.insert(id.clone(), value);
                            }
                        }
                        guards.retain(|id, _| identities.contains(id));
                    }
                    // Cache drop kills/reaps the sole helper; dropping guards releases source/working loans.
                    Ok(())
                })();
                if let Err(error) = result
                    && let Ok(mut state) = s.lock()
                {
                    state.error = Some(error.to_string().chars().take(1024).collect());
                    state.states.clear();
                    state.revision = state.revision.wrapping_add(1);
                }
            })?;
        Ok(Arc::new(Self {
            sender: Some(sender),
            admission,
            shared,
            stop,
            thread: Mutex::new(Some(thread)),
        }))
    }
    pub fn session(self: &Arc<Self>) -> Session {
        Session {
            owner: self.clone(),
            id: NEXT_SESSION.fetch_add(1, Ordering::Relaxed),
            closed: AtomicBool::new(false),
        }
    }
    pub fn revision(&self) -> u64 {
        self.shared.lock().map(|s| s.revision).unwrap_or(u64::MAX)
    }
    pub fn state(&self, identity: &str) -> AudioState {
        match self.shared.lock() {
            Ok(s) => {
                if let Some(error) = &s.error {
                    AudioState::Failed(error.clone())
                } else {
                    s.states
                        .get(identity)
                        .cloned()
                        .unwrap_or(AudioState::Preparing)
                }
            }
            Err(_) => AudioState::Failed("Audio coordinator unavailable".into()),
        }
    }
}
impl Drop for Coordinator {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        self.sender.take();
        if let Ok(thread) = self.thread.get_mut()
            && let Some(thread) = thread.take()
        {
            let _ = thread.join();
        }
    }
}
/// A candidate lease does not alter published bindings or start a decoder.
pub struct VoiceReservation {
    owner: Arc<Coordinator>,
    session: u64,
    token: u64,
    pub count: usize,
    committed: AtomicBool,
}
impl VoiceReservation {
    pub fn commit(&self) -> Result<()> {
        if self.committed.load(Ordering::Acquire) {
            return Ok(());
        }
        let mut a = self
            .owner
            .admission
            .lock()
            .map_err(|_| anyhow::anyhow!("Audio admission poisoned"))?;
        ensure!(
            a.pending.remove(&(self.session, self.token)) == Some(self.count),
            "Audio voice reservation expired"
        );
        a.committed.insert(self.session, self.count);
        self.committed.store(true, Ordering::Release);
        Ok(())
    }
}
impl Drop for VoiceReservation {
    fn drop(&mut self) {
        if !self.committed.load(Ordering::Acquire)
            && let Ok(mut a) = self.owner.admission.lock()
        {
            a.pending.remove(&(self.session, self.token));
        }
    }
}
fn admitted_voices(a: &Admission) -> usize {
    let mut counts = a.committed.clone();
    for ((session, _), n) in &a.pending {
        counts
            .entry(*session)
            .and_modify(|old| *old = (*old).max(*n))
            .or_insert(*n);
    }
    counts.values().sum()
}
pub struct Session {
    owner: Arc<Coordinator>,
    id: u64,
    closed: AtomicBool,
}
impl Session {
    pub fn prepare(&self, count: usize) -> Result<Arc<VoiceReservation>> {
        ensure!(
            !self.closed.load(Ordering::Acquire),
            "Audio session is closed"
        );
        ensure!(count <= 8, "Audio voice budget exceeded");
        let token = NEXT_RESERVATION.fetch_add(1, Ordering::Relaxed);
        let mut a = self
            .owner
            .admission
            .lock()
            .map_err(|_| anyhow::anyhow!("Audio admission poisoned"))?;
        ensure!(
            a.pending.len() < 64,
            "Audio pending reservation budget exceeded"
        );
        a.pending.insert((self.id, token), count);
        if admitted_voices(&a) > 8 {
            a.pending.remove(&(self.id, token));
            anyhow::bail!("Global audio voice budget exceeded (8)");
        }
        Ok(Arc::new(VoiceReservation {
            owner: self.owner.clone(),
            session: self.id,
            token,
            count,
            committed: AtomicBool::new(false),
        }))
    }
    pub fn id(&self) -> u64 {
        self.id
    }
    pub fn consumer(&self, view: u32, entity: u32) -> String {
        format!("{}:{view}:{entity}", self.id)
    }
    /// Source guards must own the actual source page loans and conservative helper working charge.
    /// Admission/queue errors leave the prior published bindings untouched.
    pub fn synchronize(&self, jobs: Vec<Job>) -> Result<bool> {
        ensure!(
            !self.closed.load(Ordering::Acquire),
            "Audio session is closed"
        );
        ensure!(jobs.len() <= 8, "Audio voice budget exceeded");
        let bindings = jobs
            .iter()
            .map(|j| (j.consumer.clone(), j.asset.identity.clone()))
            .collect::<BTreeMap<_, _>>();
        ensure!(bindings.len() == jobs.len(), "Duplicate audio consumer");
        ensure!(
            jobs.iter()
                .all(|j| j.consumer.starts_with(&format!("{}:", self.id))
                    && j.consumer.len() <= 256
                    && j.asset.blob.as_ref().is_none_or(
                        |b| !b.0.is_empty() && b.0.len() as u64 <= rerun_xr_audio::MAX_ENCODED
                    )),
            "Invalid audio work"
        );
        let retry = self
            .owner
            .shared
            .lock()
            .map_err(|_| anyhow::anyhow!("Audio state poisoned"))?
            .retry
            .clone();
        let mut a = self
            .owner
            .admission
            .lock()
            .map_err(|_| anyhow::anyhow!("Audio admission poisoned"))?;
        if a.sessions.get(&self.id) == Some(&bindings)
            && !bindings.values().any(|id| retry.contains(id))
            || bindings.is_empty() && !a.sessions.contains_key(&self.id)
        {
            return Ok(false);
        }
        ensure!(
            a.committed.get(&self.id).copied().unwrap_or(0) >= bindings.len(),
            "Audio bindings require a committed voice reservation"
        );
        if bindings.is_empty() {
            a.sessions.remove(&self.id);
            return Ok(true);
        }
        let old = a.sessions.get(&self.id);
        let jobs = jobs
            .into_iter()
            .filter(|j| {
                old.is_none_or(|v| v.get(&j.consumer) != Some(&j.asset.identity))
                    || retry.contains(&j.asset.identity)
            })
            .collect::<Vec<_>>();
        if jobs.is_empty() {
            a.sessions.insert(self.id, bindings);
            return Ok(true);
        }
        let mut seen = BTreeSet::new();
        let bytes = jobs
            .iter()
            .filter(|j| seen.insert(j.asset.identity.clone()))
            .filter_map(|j| j.asset.blob.as_ref())
            .map(|b| b.0.len() as u64)
            .sum::<u64>();
        ensure!(
            a.queued_bytes
                .checked_add(bytes)
                .is_some_and(|v| v <= MAX_QUEUED_BYTES),
            "Audio staging byte budget exceeded (128MiB)"
        );
        a.queued_bytes += bytes;
        let command = Command {
            session: self.id,
            jobs,
            _charge: QueueCharge {
                admission: Arc::downgrade(&self.owner.admission),
                bytes,
            },
        };
        // Failure drops the charge only after releasing Admission, avoiding a Drop mutex deadlock.
        let send = self
            .owner
            .sender
            .as_ref()
            .context("Audio coordinator closed")?
            .try_send(command);
        if send.is_ok() {
            a.sessions.insert(self.id, bindings);
            drop(a);
            Ok(true)
        } else {
            drop(a);
            drop(send);
            anyhow::bail!("Audio staging queue is full")
        }
    }
}
impl Session {
    pub fn retrying(&self, identity: &str) -> bool {
        self.owner
            .shared
            .lock()
            .map(|s| s.retry.contains(identity))
            .unwrap_or(false)
    }
    pub fn close(&self) {
        if !self.closed.swap(true, Ordering::AcqRel)
            && let Ok(mut a) = self.owner.admission.lock()
        {
            a.sessions.remove(&self.id);
            a.committed.remove(&self.id);
            a.pending.retain(|(session, _), _| *session != self.id);
        }
    }
}
impl Drop for Session {
    fn drop(&mut self) {
        self.close();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn failed_candidates_preserve_published_global_voice_admission() -> Result<()> {
        // No helper/thread is needed to verify transaction reservations.
        let (sender, _receiver) = mpsc::sync_channel(2);
        let owner = Arc::new(Coordinator {
            sender: Some(sender),
            admission: Arc::new(Mutex::new(Admission::default())),
            shared: Arc::new(Mutex::new(Shared::default())),
            stop: Arc::new(AtomicBool::new(false)),
            thread: Mutex::new(None),
        });
        let a = owner.session();
        let b = owner.session();
        let old = a.prepare(6)?;
        old.commit()?;
        let candidate = a.prepare(8)?;
        assert!(b.prepare(1).is_err());
        drop(candidate);
        let one = b.prepare(2)?;
        one.commit()?;
        assert_eq!(admitted_voices(&owner.admission.lock().unwrap()), 8);
        let smaller = a.prepare(1)?;
        assert!(
            b.prepare(3).is_err(),
            "unpublished reduction must not release old voices"
        );
        smaller.commit()?;
        let grow = b.prepare(7)?;
        grow.commit()?;
        assert_eq!(admitted_voices(&owner.admission.lock().unwrap()), 8);
        a.close();
        assert!(a.prepare(1).is_err());
        b.close();
        assert_eq!(admitted_voices(&owner.admission.lock().unwrap()), 0);
        Ok(())
    }
}
