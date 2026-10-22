//! One process-wide decoder owner, two pending sources, eight visible consumers.
//! Immutable readers pin ready disk files. Eviction never deletes borrowed/active data.
use crate::{AudioReader, DecodeRequest, MAX_DISK, MAX_ENCODED, SDK_REV, worker::WorkerJob};
use anyhow::{Context as _, Result, ensure};
use std::{
    collections::{BTreeMap, BTreeSet, VecDeque},
    io::Write,
    path::PathBuf,
    sync::Arc,
};
pub const MAX_CACHE_BYTES: u64 = 1024 * 1024 * 1024;
pub const MAX_ENTRIES: usize = 64;
pub const MAX_CONSUMERS: usize = 8;
#[derive(Debug)]
pub enum CachePressure {
    Queue,
    Disk,
}
impl std::fmt::Display for CachePressure {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Queue => write!(f, "Audio decoder queue is full (one active, two waiting)"),
            Self::Disk => write!(
                f,
                "Audio cache budget exhausted; active leases are retained"
            ),
        }
    }
}
impl std::error::Error for CachePressure {}
#[derive(Clone)]
pub enum AudioState {
    Preparing,
    Ready(Arc<AudioReader>),
    Failed(String),
}
struct Entry {
    key: String,
    request: DecodeRequest,
    reader: Option<Arc<AudioReader>>,
    error: Option<String>,
    charge: u64,
    last: u64,
}
struct Running {
    key: String,
    job: WorkerJob,
}
pub struct AudioCache {
    _lock: std::fs::File,
    root: PathBuf,
    worker: PathBuf,
    entries: BTreeMap<String, Entry>,
    identities: BTreeMap<String, String>,
    consumers: BTreeMap<String, String>,
    queue: VecDeque<String>,
    running: Option<Running>,
    charged: u64,
    clock: u64,
}
impl AudioCache {
    pub fn new(root: PathBuf, worker: PathBuf) -> Result<Self> {
        ensure!(
            root.is_absolute() && worker.is_absolute(),
            "Audio cache/worker paths must be absolute"
        );
        std::fs::create_dir_all(&root)?;
        ensure!(
            std::fs::symlink_metadata(&root)?.is_dir(),
            "Audio cache must be an ordinary directory"
        );
        let lock = std::fs::OpenOptions::new()
            .create(true)
            .truncate(false)
            .write(true)
            .open(root.join(".lock"))?;
        #[cfg(unix)]
        {
            use std::os::fd::AsRawFd;
            ensure!(
                unsafe { libc::flock(lock.as_raw_fd(), libc::LOCK_EX | libc::LOCK_NB) } == 0,
                "Audio cache is owned by another host process"
            );
        }
        #[cfg(not(unix))]
        {
            anyhow::bail!("Audio cache locking is currently supported on Unix hosts only");
        }
        let mut cache = Self {
            _lock: lock,
            root,
            worker,
            entries: BTreeMap::new(),
            identities: BTreeMap::new(),
            consumers: BTreeMap::new(),
            queue: VecDeque::new(),
            running: None,
            charged: 0,
            clock: 0,
        };
        cache.recover()?;
        Ok(cache)
    }
    fn recover(&mut self) -> Result<()> {
        for (ordinal, item) in std::fs::read_dir(&self.root)?.enumerate() {
            ensure!(
                ordinal < 128,
                "Audio cache directory inventory exceeds128entries"
            );
            let item = item?;
            let name = item.file_name();
            let name = name.to_str().context("Invalid audio cache entry")?;
            if name == ".lock" {
                continue;
            }
            ensure!(
                name.len() == 64
                    && name.bytes().all(|v| v.is_ascii_hexdigit())
                    && item.file_type()?.is_dir(),
                "Unexpected audio cache entry; use a dedicated owned directory"
            );
            let key = name.to_owned();
            let directory = item.path();
            if let Ok(reader) = AudioReader::open(&directory.join("decoded")) {
                let charge = reader.manifest.disk_bytes;
                self.evict_for(charge)?;
                let hash = reader.manifest.source_hash.clone();
                self.charged += charge;
                let encoded = directory.join("input");
                if encoded.exists() {
                    std::fs::remove_file(&encoded)?;
                }
                self.entries.insert(
                    key.clone(),
                    Entry {
                        key,
                        request: DecodeRequest {
                            encoded,
                            output: directory.join("decoded"),
                            media_type: None,
                            source_hash: hash,
                            max_disk_bytes: MAX_DISK,
                        },
                        reader: Some(Arc::new(reader)),
                        error: None,
                        charge,
                        last: 0,
                    },
                );
            } else {
                std::fs::remove_dir_all(directory)?;
            }
        }
        Ok(())
    }
    pub fn charged_bytes(&self) -> u64 {
        self.charged
    }
    pub fn consumer_count(&self) -> usize {
        self.consumers.len()
    }
    pub fn pending_count(&self) -> usize {
        self.queue.len()
    }
    pub fn helper_active(&self) -> bool {
        self.running.is_some()
    }
    /// The application shares one cache behind its global coordinator, not one per socket.
    /// Call only after candidate voice/scene budget admission. Hash/write is blocking CPU/disk work.
    pub fn request(
        &mut self,
        consumer: &str,
        identity: &str,
        bytes: &[u8],
        media: Option<&str>,
    ) -> Result<AudioState> {
        ensure!(
            !consumer.is_empty()
                && consumer.len() <= 256
                && !identity.is_empty()
                && identity.len() <= 8192,
            "Invalid audio consumer/identity"
        );
        ensure!(
            self.consumers.contains_key(consumer) || self.consumers.len() < MAX_CONSUMERS,
            "Global audio voice budget exceeded (8)"
        );
        ensure!(
            !bytes.is_empty() && bytes.len() as u64 <= MAX_ENCODED,
            "Audio encoded budget exceeded"
        );
        ensure!(
            media.is_none_or(|v| v.len() <= 128),
            "Audio media type exceeds budget"
        );
        self.clock = self.clock.wrapping_add(1);
        if let Some(key) = self.identities.get(identity).cloned() {
            self.consumers.insert(consumer.into(), key.clone());
            let entry = self
                .entries
                .get_mut(&key)
                .context("Audio cache identity missing")?;
            entry.last = self.clock;
            return Ok(state(entry));
        }
        let hash = blake3::hash(bytes).to_hex().to_string();
        let mut h = blake3::Hasher::new();
        h.update(SDK_REV.as_bytes());
        h.update(b"audio-cache-v1-linear48k-bs775");
        h.update(hash.as_bytes());
        h.update(media.unwrap_or("").as_bytes());
        let key = h.finalize().to_hex().to_string();
        if self.entries.contains_key(&key) {
            self.trim_identities();
            let entry = self.entries.get_mut(&key).unwrap();
            ensure!(
                entry.request.source_hash == hash,
                "Audio cache source binding mismatch"
            );
            self.identities.insert(identity.into(), key.clone());
            entry.last = self.clock;
            self.consumers.insert(consumer.into(), key);
            return Ok(state(entry));
        }
        if self.queue.len() >= 2 {
            return Err(CachePressure::Queue.into());
        }
        let charge = MAX_DISK + bytes.len() as u64;
        self.evict_for(charge)?;
        let directory = self.root.join(&key);
        let output = directory.join("decoded");
        let encoded = directory.join("input");
        // Reuse is checksummed and SDK/settings-bound; an incomplete old directory is never a hit.
        let reused = AudioReader::open(&output)
            .ok()
            .filter(|r| r.manifest.source_hash == hash);
        let (reader, reservation) = if let Some(reader) = reused {
            let charge = reader.manifest.disk_bytes;
            self.evict_for(charge)?;
            (Some(Arc::new(reader)), charge)
        } else {
            if directory.exists() {
                std::fs::remove_dir_all(&directory)?;
            }
            std::fs::create_dir(&directory)?;
            let write = (|| -> Result<()> {
                let mut f = std::fs::OpenOptions::new()
                    .create_new(true)
                    .write(true)
                    .open(&encoded)?;
                f.write_all(bytes)?;
                f.sync_all()?;
                Ok(())
            })();
            if let Err(e) = write {
                let _ = std::fs::remove_dir_all(&directory);
                return Err(e);
            }
            (None, charge)
        };
        let request = DecodeRequest {
            encoded,
            output,
            media_type: media.map(str::to_owned),
            source_hash: hash,
            max_disk_bytes: MAX_DISK,
        };
        self.charged += reservation;
        self.entries.insert(
            key.clone(),
            Entry {
                key: key.clone(),
                request,
                reader,
                error: None,
                charge: reservation,
                last: self.clock,
            },
        );
        self.trim_identities();
        self.identities.insert(identity.into(), key.clone());
        self.consumers.insert(consumer.into(), key.clone());
        if self.entries[&key].reader.is_none() {
            self.queue.push_back(key.clone());
        }
        self.poll()?;
        Ok(state(&self.entries[&key]))
    }
    fn trim_identities(&mut self) {
        while self.identities.len() >= MAX_ENTRIES {
            if let Some(key) = self.identities.keys().next().cloned() {
                self.identities.remove(&key);
            }
        }
    }
    fn evict_for(&mut self, additional: u64) -> Result<()> {
        loop {
            if self.entries.len() < MAX_ENTRIES
                && self
                    .charged
                    .checked_add(additional)
                    .is_some_and(|n| n <= MAX_CACHE_BYTES)
            {
                return Ok(());
            }
            let victim = self
                .entries
                .iter()
                .filter(|(key, e)| {
                    !self.consumers.values().any(|k| k == *key)
                        && self.running.as_ref().is_none_or(|r| r.key != **key)
                        && !self.queue.contains(key)
                        && e.reader.as_ref().is_none_or(|r| Arc::strong_count(r) == 1)
                })
                .min_by_key(|(_, e)| e.last)
                .map(|(k, _)| k.clone())
                .ok_or(CachePressure::Disk)?;
            self.remove(&victim)?;
        }
    }
    fn remove(&mut self, key: &str) -> Result<()> {
        let Some(entry) = self.entries.remove(key) else {
            return Ok(());
        };
        self.identities.retain(|_, k| k != key);
        self.charged = self.charged.saturating_sub(entry.charge);
        let directory = self.root.join(&entry.key);
        if directory.exists() {
            std::fs::remove_dir_all(directory)?;
        }
        Ok(())
    }
    /// Supply ALL consumers still published across sessions, after a successful scene transaction.
    /// Last-consumer cancellation kills/reaps active work and removes queued owned inputs.
    pub fn retain_consumers(&mut self, visible: &BTreeSet<String>) -> Result<()> {
        self.consumers.retain(|id, _| visible.contains(id));
        if self
            .running
            .as_ref()
            .is_some_and(|r| !self.consumers.values().any(|k| k == &r.key))
        {
            let mut running = self.running.take().unwrap();
            running.job.cancel();
            self.remove(&running.key)?;
        }
        let cancelled = self
            .queue
            .iter()
            .filter(|key| !self.consumers.values().any(|k| k == *key))
            .cloned()
            .collect::<Vec<_>>();
        self.queue.retain(|key| !cancelled.contains(key));
        for key in cancelled {
            self.remove(&key)?;
        }
        self.poll()
    }
    pub fn release_consumer(&mut self, id: &str) -> Result<()> {
        self.consumers.remove(id);
        let visible = self.consumers.keys().cloned().collect();
        self.retain_consumers(&visible)
    }
    pub fn lookup(&self, identity: &str) -> Option<AudioState> {
        self.identities
            .get(identity)
            .and_then(|k| self.entries.get(k))
            .map(state)
    }
    pub fn poll(&mut self) -> Result<()> {
        let completed = if let Some(running) = &mut self.running {
            match running.job.poll() {
                Ok(None) => None,
                Ok(Some(_)) => Some(Ok(())),
                Err(e) => Some(Err(e.to_string())),
            }
        } else {
            None
        };
        if let Some(result) = completed {
            let running = self.running.take().unwrap();
            let key = running.key;
            let entry = self
                .entries
                .get_mut(&key)
                .context("Audio running cache entry missing")?;
            match result
                .and_then(|()| AudioReader::open(&entry.request.output).map_err(|e| e.to_string()))
            {
                Ok(reader) => {
                    self.charged -= entry.charge;
                    entry.charge = reader.manifest.disk_bytes;
                    self.charged += entry.charge;
                    entry.reader = Some(Arc::new(reader));
                    let _ = std::fs::remove_file(&entry.request.encoded);
                }
                Err(error) => {
                    entry.error = Some(error.chars().take(1024).collect());
                    self.charged -= entry.charge;
                    entry.charge = 1024;
                    self.charged += entry.charge;
                    let _ = std::fs::remove_dir_all(self.root.join(&key));
                }
            }
        }
        if self.running.is_none() {
            while let Some(key) = self.queue.pop_front() {
                let Some(entry) = self.entries.get_mut(&key) else {
                    continue;
                };
                if !self.consumers.values().any(|k| k == &key) {
                    continue;
                }
                match WorkerJob::start(&self.worker, &entry.request) {
                    Ok(job) => {
                        self.running = Some(Running { key, job });
                        break;
                    }
                    Err(e) => {
                        entry.error = Some(e.to_string().chars().take(1024).collect());
                        self.charged -= entry.charge;
                        entry.charge = 1024;
                        self.charged += entry.charge;
                        let _ = std::fs::remove_dir_all(self.root.join(&key));
                    }
                }
            }
        }
        Ok(())
    }
}
fn state(entry: &Entry) -> AudioState {
    if let Some(reader) = &entry.reader {
        AudioState::Ready(reader.clone())
    } else if let Some(error) = &entry.error {
        AudioState::Failed(error.clone())
    } else {
        AudioState::Preparing
    }
}
impl Drop for AudioCache {
    fn drop(&mut self) {
        self.running.take();
        for key in &self.queue {
            let _ = std::fs::remove_dir_all(self.root.join(key));
        }
    }
}
/// Resolve only the installed sibling by default; an explicit path is diagnosed precisely.
pub fn worker_path() -> Result<PathBuf> {
    selected_worker_path(
        &std::env::current_exe()?,
        std::env::var_os("RERUN_XR_AUDIO_WORKER"),
    )
}
fn selected_worker_path(
    host: &std::path::Path,
    override_path: Option<std::ffi::OsString>,
) -> Result<PathBuf> {
    let path = if let Some(p) = override_path {
        PathBuf::from(p)
    } else {
        // macOS may report the invoked Homebrew symlink. Resolve the host first,
        // then use its real installed sibling; never search PATH or the cwd.
        host.canonicalize()?
            .parent()
            .context("Host executable has no parent")?
            .join("rerun-xr-audio-worker")
    };
    ensure!(path.is_absolute(), "RERUN_XR_AUDIO_WORKER must be absolute");
    let m = std::fs::symlink_metadata(&path)
        .context("Missing sibling rerun-xr-audio-worker; install the complete host package")?;
    ensure!(m.is_file(), "Audio worker is not a regular file");
    Ok(path)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[cfg(unix)]
    #[test]
    fn homebrew_symlink_host_selects_real_installed_sibling() -> Result<()> {
        use std::os::unix::fs::symlink;
        let directory = tempfile::tempdir()?;
        let cellar = directory.path().join("Cellar/host/version/bin");
        let prefix = directory.path().join("bin");
        std::fs::create_dir_all(&cellar)?;
        std::fs::create_dir_all(&prefix)?;
        let host = cellar.join("rerun-xr-server");
        let worker = cellar.join("rerun-xr-audio-worker");
        std::fs::write(&host, b"host")?;
        std::fs::write(&worker, b"worker")?;
        let invoked = prefix.join("rerun-xr-server");
        symlink(&host, &invoked)?;
        symlink(&worker, prefix.join("rerun-xr-audio-worker"))?;
        assert_eq!(selected_worker_path(&invoked, None)?, worker);
        assert_eq!(selected_worker_path(&host, None)?, worker);
        std::fs::remove_file(&worker)?;
        assert!(selected_worker_path(&invoked, None).is_err());
        Ok(())
    }
    #[cfg(unix)]
    #[test]
    fn worker_override_keeps_absolute_regular_file_contract() -> Result<()> {
        use std::os::unix::fs::symlink;
        let directory = tempfile::tempdir()?;
        let host = directory.path().join("host");
        let worker = directory.path().join("worker");
        std::fs::write(&host, b"host")?;
        std::fs::write(&worker, b"worker")?;
        assert_eq!(
            selected_worker_path(&host, Some(worker.clone().into_os_string()))?,
            worker
        );
        assert!(selected_worker_path(&host, Some("worker".into())).is_err());
        let alias = directory.path().join("worker-alias");
        symlink(&worker, &alias)?;
        assert!(selected_worker_path(&host, Some(alias.into_os_string())).is_err());
        Ok(())
    }
    #[test]
    fn cache_hard_queue_voice_bounds_and_cancel() -> Result<()> {
        use std::os::unix::fs::PermissionsExt;
        let _serial = crate::worker::TEST_SERIAL.lock().unwrap();
        let d = tempfile::tempdir()?;
        let worker = d.path().join("worker");
        std::fs::write(&worker, "#!/bin/sh\nexec /bin/sleep 20\n")?;
        std::fs::set_permissions(&worker, std::fs::Permissions::from_mode(0o755))?;
        let mut c = AudioCache::new(d.path().join("cache"), worker)?;
        assert!(matches!(
            c.request("v0", "id0", &[1, 2, 3], None)?,
            AudioState::Preparing
        ));
        assert!(matches!(
            c.request("v1", "id1", &[2, 2, 3], None)?,
            AudioState::Preparing
        ));
        assert!(matches!(
            c.request("v2", "id2", &[3, 2, 3], None)?,
            AudioState::Preparing
        ));
        assert!(c.request("v3", "id3", &[4, 2, 3], None).is_err());
        assert_eq!(c.pending_count(), 2);
        assert!(c.helper_active());
        assert!(c.charged_bytes() <= MAX_CACHE_BYTES);
        for i in 3..8 {
            c.request(&format!("v{i}"), "id0", &[1, 2, 3], None)?;
        }
        assert!(c.request("v8", "id0", &[1, 2, 3], None).is_err());
        assert_eq!(c.consumer_count(), 8);
        c.retain_consumers(&BTreeSet::new())?;
        assert_eq!(c.charged_bytes(), 0);
        assert!(!c.helper_active());
        assert_eq!(c.pending_count(), 0);
        Ok(())
    }
}
