//! One host decoder at a time. The scene owns immutable completed JPEGs; source
//! indices are prepared under the hub lock, and decoding always runs outside it.
use super::*;
use rerun_xr_ingest::video::{VideoDecodeJob, VideoEntity, VideoJpeg};
use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Clone)]
pub struct FallbackVideo {
    pub entity_idx: u32,
    pub source: VideoEntity,
    pub cache_key: String,
    pub image_pixels: usize,
}
#[derive(Default)]
pub struct Snapshot {
    pub frames: HashMap<String, Arc<VideoJpeg>>,
    pub last: HashMap<u32, Arc<VideoJpeg>>,
    pub errors: HashMap<String, String>,
}
struct Running {
    cancel: Arc<AtomicBool>,
    epoch: u64,
    entity_idx: u32,
    key: String,
}
pub struct Completion {
    epoch: u64,
    entity_idx: u32,
    key: String,
    result: std::result::Result<VideoJpeg, String>,
}
pub struct VideoTranscodes {
    tx: tokio::sync::mpsc::Sender<Completion>,
    pub rx: tokio::sync::mpsc::Receiver<Completion>,
    running: Option<Running>,
    epoch: u64,
    source: Option<(String, String)>,
    snapshot: Arc<Snapshot>,
    last_entity: Option<u32>,
    source_loan: Option<Arc<dyn Send + Sync>>,
}
impl Default for VideoTranscodes {
    fn default() -> Self {
        let (tx, rx) = tokio::sync::mpsc::channel(2);
        Self {
            tx,
            rx,
            running: None,
            epoch: 0,
            source: None,
            snapshot: Arc::new(Snapshot::default()),
            last_entity: None,
            source_loan: None,
        }
    }
}
impl Drop for VideoTranscodes {
    fn drop(&mut self) {
        if let Some(running) = &self.running {
            running.cancel.store(true, Ordering::Relaxed);
        }
    }
}
impl VideoTranscodes {
    /// The worker captures this opaque loan before any source buffer escapes
    /// its query snapshot. Eager callers do not need a loan.
    pub fn set_source_loan(&mut self, loan: Option<Arc<dyn Send + Sync>>) {
        self.source_loan = loan;
    }
    pub fn next_source_path(&self, client: &ClientSession) -> Option<String> {
        if self.running.is_some() {
            return None;
        }
        client
            .fallback_videos
            .iter()
            .filter(|video| {
                !self.snapshot.frames.contains_key(&video.cache_key)
                    && !self.snapshot.errors.contains_key(&video.cache_key)
            })
            .min_by_key(|video| {
                (
                    self.last_entity
                        .is_some_and(|last| video.entity_idx <= last),
                    video.entity_idx,
                )
            })
            .map(|video| video.source.path.clone())
    }
    pub fn snapshot(&self) -> Arc<Snapshot> {
        self.snapshot.clone()
    }
    pub fn complete(&mut self, completion: Completion) {
        let Some(running) = self.running.take() else {
            return;
        };
        if running.epoch != completion.epoch
            || running.entity_idx != completion.entity_idx
            || running.key != completion.key
        {
            self.running = Some(running);
            return;
        }
        if completion.epoch != self.epoch || running.cancel.load(Ordering::Relaxed) {
            return;
        }
        let mut snapshot = Snapshot {
            frames: self.snapshot.frames.clone(),
            last: self.snapshot.last.clone(),
            errors: self.snapshot.errors.clone(),
        };
        match completion.result {
            Ok(frame) => {
                let frame = Arc::new(frame);
                // Keep at most 16 MiB of encoded completed resources. Active last
                // frames are retained first and old seek-cache entries evicted.
                snapshot.last.insert(completion.entity_idx, frame.clone());
                snapshot.frames.insert(completion.key, frame);
                let mut keys = snapshot.frames.keys().cloned().collect::<Vec<_>>();
                keys.sort();
                let mut bytes: usize = snapshot
                    .frames
                    .values()
                    .map(|frame| frame.tile.body.len())
                    .sum();
                for key in keys {
                    if bytes <= 16 * 1024 * 1024 {
                        break;
                    }
                    if snapshot.last.values().any(|last| last.cache_key == key) {
                        continue;
                    }
                    if let Some(frame) = snapshot.frames.remove(&key) {
                        bytes -= frame.tile.body.len();
                    }
                }
            }
            Err(reason) => {
                if snapshot.errors.len() >= 64 {
                    snapshot.errors.clear();
                }
                snapshot.errors.insert(completion.key, reason);
            }
        }
        self.snapshot = Arc::new(snapshot);
    }
    pub fn synchronize(
        &mut self,
        hub: &mut StoreHub,
        client: &ClientSession,
        reset: bool,
    ) -> Result<()> {
        rerun_xr_ingest::with_entity_rate_overrides(client.entity_rates.all(), || {
            self.synchronize_source(hub, client, reset)
        })
    }
    fn synchronize_source(
        &mut self,
        hub: &mut StoreHub,
        client: &ClientSession,
        reset: bool,
    ) -> Result<()> {
        let source = client
            .store
            .as_ref()
            .map(|store| (store.clone(), client.timeline.clone()));
        if reset || source != self.source {
            self.epoch = self
                .epoch
                .checked_add(1)
                .context("Video transcode epoch exhausted")?;
            if let Some(running) = &self.running {
                running.cancel.store(true, Ordering::Relaxed);
            }
            self.snapshot = Arc::new(Snapshot {
                frames: self.snapshot.frames.clone(),
                last: HashMap::new(),
                errors: HashMap::new(),
            });
        }
        self.source = source;
        let active: HashSet<_> = client
            .fallback_videos
            .iter()
            .map(|video| video.entity_idx)
            .collect();
        if self
            .snapshot
            .last
            .keys()
            .any(|entity| !active.contains(entity))
        {
            self.snapshot = Arc::new(Snapshot {
                frames: self.snapshot.frames.clone(),
                last: self
                    .snapshot
                    .last
                    .iter()
                    .filter(|(entity, _)| active.contains(entity))
                    .map(|(entity, frame)| (*entity, frame.clone()))
                    .collect(),
                errors: self.snapshot.errors.clone(),
            });
        }
        if let Some(running) = &self.running {
            if !active.contains(&running.entity_idx) {
                running.cancel.store(true, Ordering::Relaxed);
            }
            return Ok(());
        }
        let mut wanted = client
            .fallback_videos
            .iter()
            .filter(|video| {
                !self.snapshot.frames.contains_key(&video.cache_key)
                    && !self.snapshot.errors.contains_key(&video.cache_key)
            })
            .collect::<Vec<_>>();
        wanted.sort_by_key(|video| {
            (
                self.last_entity
                    .is_some_and(|last| video.entity_idx <= last),
                video.entity_idx,
            )
        });
        let Some(video) = wanted.first() else {
            return Ok(());
        };
        let job: Result<VideoDecodeJob> = hub.video_decode_job(
            client.store.as_deref().context("No transcode source")?,
            &client.timeline,
            &video.source.path,
            client.time,
            client.video_transcoded_cap,
            video.image_pixels,
            4096,
            64 * 1024 * 1024,
        );
        let cancel = Arc::new(AtomicBool::new(false));
        let epoch = self.epoch;
        let entity_idx = video.entity_idx;
        let key = video.cache_key.clone();
        let tx = self.tx.clone();
        let worker_cancel = cancel.clone();
        let worker_key = key.clone();
        let source_loan = self.source_loan.clone();
        tokio::task::spawn_blocking(move || {
            let _source_loan = source_loan;
            let result = job
                .and_then(|job| {
                    ensure!(
                        job.cache_key == worker_key,
                        "Transcode source changed during preparation"
                    );
                    job.jpeg(&worker_cancel, Duration::from_secs(20))
                })
                .map_err(|error| error.to_string());
            let _ = tx.blocking_send(Completion {
                epoch,
                entity_idx,
                key: worker_key,
                result,
            });
        });
        self.running = Some(Running {
            cancel,
            epoch,
            entity_idx,
            key,
        });
        self.last_entity = Some(entity_idx);
        Ok(())
    }
}
