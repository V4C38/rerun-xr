//! Current-viewport downloads only; never prefetch public OSM tiles. All I/O is host-side.
//! Disk metadata is bounded independently of bytes; owned body loans keep their byte charges.
use crate::projection::TileKey;
use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, VecDeque},
    path::{Path, PathBuf},
    sync::{
        Arc, Mutex,
        atomic::{AtomicUsize, Ordering},
    },
    time::{Duration, SystemTime, UNIX_EPOCH},
};
use tokio::sync::Semaphore;
use tokio_util::sync::CancellationToken;
pub const SERVICE_MEMORY_BYTES: u64 = 48 * 1024 * 1024;
pub const DISK_BYTES: u64 = 256 * 1024 * 1024;
pub const MAX_TILE_BYTES: usize = 2 * 1024 * 1024;
const BODY_BYTES: usize = 16 * 1024 * 1024;
const MAX_DISK_ENTRIES: usize = 4096;
const SEVEN_DAYS: u64 = 7 * 24 * 60 * 60;
pub type MemoryLease = Arc<dyn Send + Sync>;
pub type Reservation = Arc<dyn Fn(u64) -> Result<MemoryLease> + Send + Sync>;
#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize, Deserialize)]
pub enum Provider {
    OpenStreetMap,
    MapboxStreets,
    MapboxDark,
    MapboxSatellite,
    MapboxLight,
}
impl Provider {
    pub fn attribution(self) -> &'static str {
        match self {
            Self::OpenStreetMap => "© OpenStreetMap contributors · openstreetmap.org/copyright",
            _ => "© Mapbox © OpenStreetMap · mapbox.com/about/maps",
        }
    }
    fn style(self) -> &'static str {
        match self {
            Self::OpenStreetMap => "osm",
            Self::MapboxStreets => "streets-v12",
            Self::MapboxDark => "dark-v11",
            Self::MapboxSatellite => "satellite-v9",
            Self::MapboxLight => "light-v11",
        }
    }
}
#[derive(Clone)]
pub struct Config {
    pub cache: PathBuf,
    pub offline: Option<PathBuf>,
    pub network: bool,
    pub mapbox_token: Option<String>,
    pub user_agent: String,
    pub reserve: Reservation,
    /// Operator configured no-key/self-hosted XYZ source. HTTPS required except test loopback.
    pub osm_template: Option<String>,
}
struct BodyBudget {
    used: AtomicUsize,
    _lease: MemoryLease,
}
struct Charge {
    budget: Arc<BodyBudget>,
    bytes: usize,
}
impl Drop for Charge {
    fn drop(&mut self) {
        self.budget.used.fetch_sub(self.bytes, Ordering::AcqRel);
    }
}
#[derive(Clone)]
pub struct TileData {
    pub bytes: Arc<[u8]>,
    pub width: u16,
    pub height: u16,
    pub format: u8,
    _charge: Arc<Charge>,
}
impl std::fmt::Debug for TileData {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("TileData")
            .field("bytes", &self.bytes.len())
            .field("width", &self.width)
            .field("height", &self.height)
            .field("format", &self.format)
            .finish()
    }
}
#[derive(Clone, Serialize, Deserialize)]
struct Meta {
    namespace: String,
    z: u8,
    x: u32,
    y: u32,
    bytes: u64,
    sha256: String,
    expires: u64,
    etag: Option<String>,
    modified: Option<String>,
    touched: u64,
}
struct Cache {
    root: PathBuf,
    entries: BTreeMap<String, Meta>,
    bytes: u64,
    memory: BTreeMap<String, TileData>,
    lru: VecDeque<String>,
    budget: Arc<BodyBudget>,
}
#[derive(Clone)]
pub struct GeoTileFetcher {
    inner: Arc<Inner>,
}
struct Inner {
    config: Config,
    client: reqwest::Client,
    slots: Arc<Semaphore>,
    cache: Mutex<Option<Cache>>,
    blocked: Mutex<BTreeMap<String, (u64, String)>>,
}
#[derive(Clone, Debug, Serialize)]
pub struct Stats {
    pub body_bytes: usize,
    pub disk_bytes: u64,
    pub disk_entries: usize,
    pub body_cache_entries: usize,
}
#[derive(Clone, Deserialize)]
struct OfflineInfo {
    attribution: String,
    #[serde(default)]
    name: Option<String>,
}
fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}
fn hash(bytes: &[u8]) -> String {
    format!("{:x}", Sha256::digest(bytes))
}
fn check_cancel(cancel: &CancellationToken) -> Result<()> {
    ensure!(!cancel.is_cancelled(), "Map viewport cancelled");
    Ok(())
}
impl GeoTileFetcher {
    pub fn new(config: Config) -> Result<Self> {
        ensure!(
            !config.user_agent.is_empty()
                && config.user_agent.len() <= 256
                && !config.user_agent.chars().any(char::is_control),
            "Invalid map User-Agent"
        );
        if let Some(template) = &config.osm_template {
            ensure!(
                template.len() <= 2048
                    && ["{z}", "{x}", "{y}"].iter().all(|p| template.contains(p)),
                "Map URL template needs z/x/y"
            );
            let url = reqwest::Url::parse(
                &template
                    .replace("{z}", "0")
                    .replace("{x}", "0")
                    .replace("{y}", "0"),
            )?;
            ensure!(
                url.scheme() == "https"
                    || (url.scheme() == "http"
                        && url.host_str().is_some_and(|host| host == "127.0.0.1"
                            || host == "[::1]"
                            || host == "localhost")),
                "Map tile URL must use HTTPS"
            );
            ensure!(
                url.username().is_empty() && url.password().is_none() && url.fragment().is_none(),
                "Map tile URL cannot contain credentials or a fragment"
            );
        }
        let client = reqwest::Client::builder()
            .user_agent(&config.user_agent)
            .redirect(reqwest::redirect::Policy::none())
            .connect_timeout(Duration::from_secs(3))
            .timeout(Duration::from_secs(8))
            .pool_max_idle_per_host(2)
            .build()?;
        Ok(Self {
            inner: Arc::new(Inner {
                config,
                client,
                slots: Arc::new(Semaphore::new(2)),
                cache: Mutex::new(None),
                blocked: Mutex::new(BTreeMap::new()),
            }),
        })
    }
    fn cache<T>(&self, operation: impl FnOnce(&mut Cache) -> Result<T>) -> Result<T> {
        let mut state = self
            .inner
            .cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Map cache poisoned"))?;
        if state.is_none() {
            let lease = (self.inner.config.reserve)(SERVICE_MEMORY_BYTES)?;
            *state = Some(Cache::open(&self.inner.config.cache, lease)?);
        }
        operation(state.as_mut().expect("just initialized"))
    }
    pub fn stats(&self) -> Result<Stats> {
        let cache = self
            .inner
            .cache
            .lock()
            .map_err(|_| anyhow::anyhow!("Map cache poisoned"))?;
        Ok(cache.as_ref().map_or(
            Stats {
                body_bytes: 0,
                disk_bytes: 0,
                disk_entries: 0,
                body_cache_entries: 0,
            },
            |c| Stats {
                body_bytes: c.budget.used.load(Ordering::Acquire),
                disk_bytes: c.bytes,
                disk_entries: c.entries.len(),
                body_cache_entries: c.memory.len(),
            },
        ))
    }
    pub fn attribution(&self, provider: Provider) -> String {
        if let Some(root) = &self.inner.config.offline {
            return offline_info(root)
                .map(|info| info.attribution)
                .unwrap_or_else(|_| "Offline tile attribution unavailable".into());
        }
        provider.attribution().into()
    }
    pub fn effective_provider(&self, provider: Provider) -> String {
        if let Some(root) = &self.inner.config.offline {
            return offline_info(root)
                .ok()
                .and_then(|i| i.name)
                .unwrap_or("Local offline tiles".into());
        }
        format!("{provider:?}")
    }
    pub async fn fetch(
        &self,
        provider: Provider,
        key: TileKey,
        cancel: &CancellationToken,
    ) -> Result<TileData> {
        key.validate()?;
        check_cancel(cancel)?;
        // Two owned blocking workers cover filesystem/image work AND HTTP bodies. Queued
        // viewport futures hold no worker or source body; cancellation releases admission.
        let slot = tokio::select! {_=cancel.cancelled()=>bail!("Map viewport cancelled"),slot=self.inner.slots.clone().acquire_owned()=>slot?};
        let owned = self.clone();
        let cancelled = cancel.clone();
        tokio::task::spawn_blocking(move || {
            let _slot = slot;
            tokio::runtime::Handle::current().block_on(owned.fetch_inner(provider, key, &cancelled))
        })
        .await?
    }
    async fn fetch_inner(
        &self,
        provider: Provider,
        key: TileKey,
        cancel: &CancellationToken,
    ) -> Result<TileData> {
        check_cancel(cancel)?;
        let offline = self.inner.config.offline.as_ref();
        let namespace = if let Some(root) = offline {
            hash(format!("offline:{}:{}", root.display(), offline_record(root)?.1).as_bytes())
        } else {
            hash(
                format!(
                    "{}:{}:{}",
                    provider.style(),
                    self.inner.config.osm_template.as_deref().unwrap_or(""),
                    self.inner
                        .config
                        .mapbox_token
                        .as_deref()
                        .map(|s| hash(s.as_bytes()))
                        .unwrap_or_default()
                )
                .as_bytes(),
            )
        };
        let id = format!("{namespace}-{}-{}-{}", key.z, key.x, key.y);
        let timestamp = now();
        if let Some(data) = self.cache(|cache| cache.hit(&id, timestamp))? {
            return Ok(data);
        }
        if let Some(root) = offline {
            offline_info(root)?;
            let file = root
                .join(key.z.to_string())
                .join(key.x.to_string())
                .join(format!("{}.png", key.y));
            let metadata = std::fs::metadata(&file)
                .context("Offline tile is unavailable at this zoom/location")?;
            ensure!(
                metadata.len() <= MAX_TILE_BYTES as u64,
                "Offline tile exceeds2MiB"
            );
            let bytes = std::fs::read(file)?;
            check_cancel(cancel)?;
            return self.cache(|cache| {
                cache.insert(&id, &namespace, key, bytes, u64::MAX, None, None, true)
            });
        }
        if provider != Provider::OpenStreetMap {
            ensure!(
                self.inner
                    .config
                    .mapbox_token
                    .as_ref()
                    .is_some_and(|token| !token.is_empty()),
                "Mapbox selected without RERUN_MAPBOX_ACCESS_TOKEN; geographic features remain visible"
            );
        }
        ensure!(
            self.inner.config.network,
            "Map downloads disabled (--no-map-tiles); geographic features remain visible"
        );
        if let Some((until, reason)) = self
            .inner
            .blocked
            .lock()
            .map_err(|_| anyhow::anyhow!("Map provider state poisoned"))?
            .get(provider.style())
        {
            ensure!(*until <= timestamp, "{reason}");
        }
        let url = if provider == Provider::OpenStreetMap {
            self.inner
                .config
                .osm_template
                .as_deref()
                .unwrap_or("https://tile.openstreetmap.org/{z}/{x}/{y}.png")
                .replace("{z}", &key.z.to_string())
                .replace("{x}", &key.x.to_string())
                .replace("{y}", &key.y.to_string())
        } else {
            let mut url = reqwest::Url::parse(&format!(
                "https://api.mapbox.com/styles/v1/mapbox/{}/tiles/256/{}/{}/{}",
                provider.style(),
                key.z,
                key.x,
                key.y
            ))?;
            url.query_pairs_mut().append_pair(
                "access_token",
                self.inner
                    .config
                    .mapbox_token
                    .as_deref()
                    .unwrap_or_default(),
            );
            url.into()
        };
        let previous = self.cache(|cache| Ok(cache.entries.get(&id).cloned()))?;
        let mut request = self.inner.client.get(url);
        if let Some(meta) = &previous {
            if let Some(etag) = &meta.etag {
                request = request.header(reqwest::header::IF_NONE_MATCH, etag);
            }
            if let Some(modified) = &meta.modified {
                request = request.header(reqwest::header::IF_MODIFIED_SINCE, modified);
            }
        }
        let response = tokio::select! {_=cancel.cancelled()=>bail!("Map viewport cancelled"),response=request.send()=>response.map_err(|_|anyhow::anyhow!("Map provider unreachable or TLS failed; geographic features remain visible"))?};
        let status = response.status();
        if status == reqwest::StatusCode::TOO_MANY_REQUESTS
            || status == reqwest::StatusCode::FORBIDDEN
        {
            let seconds = response
                .headers()
                .get(reqwest::header::RETRY_AFTER)
                .and_then(|s| s.to_str().ok())
                .and_then(|s| s.parse::<u64>().ok())
                .unwrap_or(60)
                .clamp(1, 600);
            let reason = format!(
                "Map provider refused requests (HTTP{}); retry after{}s",
                status.as_u16(),
                seconds
            );
            self.inner
                .blocked
                .lock()
                .map_err(|_| anyhow::anyhow!("Map provider state poisoned"))?
                .insert(
                    provider.style().into(),
                    (timestamp.saturating_add(seconds), reason.clone()),
                );
            bail!("{reason}");
        }
        let expires = expiry(response.headers(), timestamp);
        let no_store = response
            .headers()
            .get(reqwest::header::CACHE_CONTROL)
            .and_then(|v| v.to_str().ok())
            .is_some_and(|v| {
                v.split(',')
                    .any(|s| s.trim().eq_ignore_ascii_case("no-store"))
            });
        if status == reqwest::StatusCode::NOT_MODIFIED {
            ensure!(
                previous.is_some(),
                "Map provider returned304 without a cached tile"
            );
            return self.cache(|cache| {
                if let Some(meta) = cache.entries.get_mut(&id) {
                    meta.expires = expires;
                    meta.touched = timestamp;
                    cache.save_meta(&id)?;
                }
                cache
                    .hit(&id, timestamp)?
                    .context("Cached map tile is corrupt or missing after revalidation")
            });
        }
        ensure!(
            status.is_success(),
            "Map provider returned HTTP{}; geographic features remain visible",
            status.as_u16()
        );
        ensure!(
            response
                .content_length()
                .is_none_or(|v| v <= MAX_TILE_BYTES as u64),
            "Map provider response exceeds2MiB"
        );
        let etag = header(response.headers(), reqwest::header::ETAG, 512);
        let modified = header(response.headers(), reqwest::header::LAST_MODIFIED, 128);
        let mut response = response;
        let mut bytes = Vec::new();
        while let Some(chunk) = tokio::select! {_=cancel.cancelled()=>bail!("Map viewport cancelled"),chunk=response.chunk()=>chunk.map_err(|_|anyhow::anyhow!("Map response was interrupted"))?}
        {
            ensure!(
                bytes.len() + chunk.len() <= MAX_TILE_BYTES,
                "Map provider response exceeds2MiB"
            );
            bytes.extend_from_slice(&chunk);
        }
        check_cancel(cancel)?;
        self.cache(|cache| {
            cache.insert(
                &id, &namespace, key, bytes, expires, etag, modified, !no_store,
            )
        })
    }
}
fn offline_info(root: &Path) -> Result<OfflineInfo> {
    Ok(offline_record(root)?.0)
}
fn offline_record(root: &Path) -> Result<(OfflineInfo, String)> {
    let file = root.join("tileset.json");
    ensure!(
        std::fs::metadata(&file)?.len() <= 8192,
        "Offline tile attribution exceeds8KiB"
    );
    let bytes = std::fs::read(file)?;
    let info: OfflineInfo = serde_json::from_slice(&bytes)?;
    ensure!(
        !info.attribution.is_empty()
            && info.attribution.len() <= 1024
            && info.name.as_ref().is_none_or(|v| v.len() <= 128),
        "Offline tiles require bounded attribution"
    );
    Ok((info, hash(&bytes)))
}
fn header(
    headers: &reqwest::header::HeaderMap,
    name: reqwest::header::HeaderName,
    max: usize,
) -> Option<String> {
    headers
        .get(name)
        .and_then(|v| v.to_str().ok())
        .filter(|v| v.len() <= max)
        .map(str::to_owned)
}
fn expiry(headers: &reqwest::header::HeaderMap, timestamp: u64) -> u64 {
    if let Some(control) = headers
        .get(reqwest::header::CACHE_CONTROL)
        .and_then(|h| h.to_str().ok())
    {
        if control
            .split(',')
            .any(|s| s.trim().eq_ignore_ascii_case("no-cache"))
        {
            return timestamp;
        }
        for directive in control.split(',') {
            let directive = directive.trim();
            if let Some(seconds) = directive
                .strip_prefix("max-age=")
                .and_then(|v| v.trim_matches('"').parse::<u64>().ok())
            {
                return timestamp.saturating_add(seconds.min(365 * 24 * 60 * 60));
            }
            if directive.eq_ignore_ascii_case("no-cache") {
                return timestamp;
            }
        }
    }
    if let Some(expires) = headers
        .get(reqwest::header::EXPIRES)
        .and_then(|h| h.to_str().ok())
        .and_then(|h| httpdate::parse_http_date(h).ok())
        .and_then(|v| v.duration_since(UNIX_EPOCH).ok())
    {
        return expires.as_secs();
    }
    timestamp.saturating_add(SEVEN_DAYS)
}
impl Cache {
    fn open(root: &Path, lease: MemoryLease) -> Result<Self> {
        std::fs::create_dir_all(root)?;
        let mut cache = Self {
            root: root.into(),
            entries: BTreeMap::new(),
            bytes: 0,
            memory: BTreeMap::new(),
            lru: VecDeque::new(),
            budget: Arc::new(BodyBudget {
                used: AtomicUsize::new(0),
                _lease: lease,
            }),
        };
        let mut count = 0;
        for entry in std::fs::read_dir(root)? {
            let entry = entry?;
            let file = entry.path();
            if file.extension().and_then(|s| s.to_str()) != Some("json") {
                continue;
            }
            count += 1;
            ensure!(
                count <= MAX_DISK_ENTRIES + 1,
                "Map cache metadata exceeds4096; clear the configured cache directory"
            );
            let Some(id) = file
                .file_stem()
                .and_then(|s| s.to_str())
                .filter(|s| s.len() <= 128 && s.bytes().all(|v| v.is_ascii_hexdigit() || v == b'-'))
                .map(str::to_owned)
            else {
                continue;
            };
            let parsed = (|| -> Result<Meta> {
                ensure!(
                    entry.metadata()?.len() <= 4096,
                    "Oversized map cache metadata"
                );
                let meta: Meta = serde_json::from_slice(&std::fs::read(&file)?)?;
                ensure!(
                    meta.bytes <= MAX_TILE_BYTES as u64
                        && meta.sha256.len() == 64
                        && meta.sha256.bytes().all(|v| v.is_ascii_hexdigit())
                        && meta.namespace.len() == 64
                        && meta.namespace.bytes().all(|v| v.is_ascii_hexdigit())
                        && meta.etag.as_ref().is_none_or(|v| v.len() <= 512)
                        && meta.modified.as_ref().is_none_or(|v| v.len() <= 128),
                    "Invalid map cache metadata"
                );
                TileKey {
                    z: meta.z,
                    x: meta.x,
                    y: meta.y,
                }
                .validate()?;
                ensure!(
                    id == format!("{}-{}-{}-{}", meta.namespace, meta.z, meta.x, meta.y),
                    "Map cache key mismatch"
                );
                let body = root.join(format!("{id}.tile"));
                ensure!(
                    std::fs::metadata(body)?.len() == meta.bytes,
                    "Map cache length mismatch"
                );
                Ok(meta)
            })();
            if let Ok(meta) = parsed {
                cache.bytes += meta.bytes;
                cache.entries.insert(id, meta);
            }
        }
        // Remove only this service's orphan bodies/pending publications. Unrelated files are untouched.
        let mut files = 0;
        for entry in std::fs::read_dir(root)? {
            let file = entry?.path();
            files += 1;
            ensure!(
                files <= MAX_DISK_ENTRIES * 4,
                "Map cache file count exceeds bound"
            );
            if file.extension().and_then(|s| s.to_str()) == Some("pending")
                || file.extension().and_then(|s| s.to_str()) == Some("tile")
                    && file.file_stem().and_then(|s| s.to_str()).is_some_and(|id| {
                        id.len() <= 128
                            && id.bytes().all(|v| v.is_ascii_hexdigit() || v == b'-')
                            && !cache.entries.contains_key(id)
                    })
            {
                let _ = std::fs::remove_file(file);
            }
        }
        cache.evict_disk(0)?;
        Ok(cache)
    }
    fn charge(&mut self, bytes: usize) -> Result<Arc<Charge>> {
        while self
            .budget
            .used
            .load(Ordering::Acquire)
            .saturating_add(bytes)
            > BODY_BYTES
        {
            let Some(old) = self.lru.pop_front() else {
                bail!("Map tile bodies exceed16MiB while current presentations retain them")
            };
            self.memory.remove(&old);
        }
        self.budget.used.fetch_add(bytes, Ordering::AcqRel);
        Ok(Arc::new(Charge {
            budget: self.budget.clone(),
            bytes,
        }))
    }
    fn hit(&mut self, id: &str, timestamp: u64) -> Result<Option<TileData>> {
        let Some(meta) = self
            .entries
            .get(id)
            .filter(|m| m.expires > timestamp)
            .cloned()
        else {
            return Ok(None);
        };
        if let Some(entry) = self.entries.get_mut(id)
            && timestamp.saturating_sub(entry.touched) >= 60
        {
            entry.touched = timestamp;
            self.save_meta(id)?;
        }
        if let Some(data) = self.memory.get(id).cloned() {
            self.lru.retain(|key| key != id);
            self.lru.push_back(id.into());
            return Ok(Some(data));
        }
        let bytes = match std::fs::read(self.root.join(format!("{id}.tile"))) {
            Ok(v) if v.len() as u64 == meta.bytes && hash(&v) == meta.sha256 => v,
            _ => {
                self.entries.remove(id);
                self.bytes = self.bytes.saturating_sub(meta.bytes);
                return Ok(None);
            }
        };
        let data = self.data(bytes)?;
        self.memory.insert(id.into(), data.clone());
        self.lru.push_back(id.into());
        Ok(Some(data))
    }
    fn data(&mut self, bytes: Vec<u8>) -> Result<TileData> {
        ensure!(bytes.len() <= MAX_TILE_BYTES, "Map tile exceeds2MiB");
        let mut reader =
            image::ImageReader::new(std::io::Cursor::new(&bytes)).with_guessed_format()?;
        let format = match reader.format() {
            Some(image::ImageFormat::Png) => 2,
            Some(image::ImageFormat::Jpeg) => 1,
            _ => bail!("Map provider must return PNG or JPEG"),
        };
        let mut limits = image::Limits::default();
        limits.max_image_width = Some(512);
        limits.max_image_height = Some(512);
        limits.max_alloc = Some(8 * 1024 * 1024);
        reader.limits(limits);
        let image = reader
            .decode()
            .context("Map provider returned an invalid image")?;
        ensure!(
            image.width() > 0
                && image.height() > 0
                && image.width() <= 512
                && image.height() <= 512,
            "Map tile dimensions exceed512"
        );
        let charge = self.charge(bytes.len())?;
        Ok(TileData {
            width: image.width() as u16,
            height: image.height() as u16,
            format,
            bytes: bytes.into(),
            _charge: charge,
        })
    }
    #[allow(clippy::too_many_arguments)]
    fn insert(
        &mut self,
        id: &str,
        namespace: &str,
        key: TileKey,
        bytes: Vec<u8>,
        expires: u64,
        etag: Option<String>,
        modified: Option<String>,
        persist: bool,
    ) -> Result<TileData> {
        let data = self.data(bytes)?;
        if persist {
            let meta = Meta {
                namespace: namespace.into(),
                z: key.z,
                x: key.x,
                y: key.y,
                bytes: data.bytes.len() as u64,
                sha256: hash(&data.bytes),
                expires,
                etag,
                modified,
                touched: now(),
            };
            if let Some(old) = self.entries.remove(id) {
                self.bytes = self.bytes.saturating_sub(old.bytes);
            }
            self.evict_disk(meta.bytes)?;
            let temporary = self.root.join(format!("{id}.pending"));
            std::fs::write(&temporary, &data.bytes)?;
            std::fs::rename(temporary, self.root.join(format!("{id}.tile")))?;
            self.bytes += meta.bytes;
            self.entries.insert(id.into(), meta);
            self.save_meta(id)?;
            self.memory.insert(id.into(), data.clone());
            self.lru.retain(|s| s != id);
            self.lru.push_back(id.into());
        }
        Ok(data)
    }
    fn save_meta(&self, id: &str) -> Result<()> {
        if let Some(meta) = self.entries.get(id) {
            let temporary = self.root.join(format!("{id}.json.pending"));
            std::fs::write(&temporary, serde_json::to_vec(meta)?)?;
            std::fs::rename(temporary, self.root.join(format!("{id}.json")))?;
        }
        Ok(())
    }
    fn evict_disk(&mut self, incoming: u64) -> Result<()> {
        while self.bytes.saturating_add(incoming) > DISK_BYTES
            || self.entries.len() >= MAX_DISK_ENTRIES
        {
            let Some(old) = self
                .entries
                .iter()
                .min_by_key(|(_, m)| m.touched)
                .map(|(id, _)| id.clone())
            else {
                break;
            };
            if let Some(meta) = self.entries.remove(&old) {
                self.bytes = self.bytes.saturating_sub(meta.bytes);
                let _ = std::fs::remove_file(self.root.join(format!("{old}.tile")));
                let _ = std::fs::remove_file(self.root.join(format!("{old}.json")));
            }
            self.memory.remove(&old);
            self.lru.retain(|id| id != &old);
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests;
