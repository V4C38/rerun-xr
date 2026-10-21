//! Status holds at most one4MiB encoded scene per connection. Rate pages borrow
//! RawValue records instead of constructing another full scene DOM/history.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::{Value, value::RawValue};
use std::{
    borrow::Cow,
    collections::BTreeMap,
    io::{self, Write},
    sync::{Arc, Mutex, Weak},
    time::{Duration, Instant},
};
const SCENE_BYTES: usize = 4 * 1024 * 1024;
const MAX_CLIENTS: usize = 16;
#[derive(Clone, Serialize, Default)]
pub struct Memory {
    pub charged_bytes: u64,
    pub peak_bytes: u64,
    pub limit_bytes: u64,
}
#[derive(Clone, Serialize, Default)]
pub struct Source {
    pub source_id: String,
    pub name: String,
    pub mode: String,
    pub stores: Vec<String>,
    pub store_count: usize,
}
#[derive(Clone, Serialize, Debug, PartialEq, Eq)]
pub struct Admission {
    pub classification: &'static str,
    pub limit_bytes: u64,
    pub resident_bytes: u64,
    pub requested_bytes: u64,
    pub minimum_persistent_bytes: u64,
}
impl Admission {
    pub fn new(limit: u64, resident: u64, requested: u64, minimum_persistent: u64) -> Self {
        // Only classify an impossible admission when a known persistent floor
        // proves it. Current residency can contain temporary conversion leases.
        let impossible = requested
            .checked_add(minimum_persistent)
            .is_none_or(|need| need > limit);
        Self {
            classification: if impossible {
                "budget_too_small"
            } else {
                "shared_budget_pressure"
            },
            limit_bytes: limit,
            resident_bytes: resident,
            requested_bytes: requested,
            minimum_persistent_bytes: minimum_persistent,
        }
    }
}
#[derive(Clone, Serialize)]
pub struct ClientSummary {
    pub id: u64,
    pub name: String,
    pub authenticated: bool,
    pub scene_bytes: usize,
    pub scene_revision: u64,
    pub reason: Option<String>,
    pub admission: Option<Admission>,
}
#[derive(Serialize)]
pub struct Summary {
    pub sources: Vec<Source>,
    pub memory: Memory,
    pub clients: Vec<ClientSummary>,
    pub active_limit: usize,
    pub status_bytes: usize,
}
struct Client {
    summary: ClientSummary,
    scene: Option<Arc<[u8]>>,
    last_scene: Option<Instant>,
}
#[derive(Default)]
struct State {
    sources: Vec<Source>,
    memory: Memory,
    clients: BTreeMap<u64, Client>,
    next: u64,
}
pub type MemoryMeter = Arc<dyn Fn() -> Option<Memory> + Send + Sync>;
#[derive(Default)]
pub struct StatusRegistry {
    state: Mutex<State>,
    publication: Mutex<()>,
    memory_meter: Mutex<Option<MemoryMeter>>,
    network_lease: Mutex<Option<Arc<dyn Send + Sync>>>,
}
pub struct ClientRegistration {
    id: u64,
    registry: Arc<StatusRegistry>,
}
#[derive(Clone)]
pub struct ClientSink {
    id: u64,
    registry: Weak<StatusRegistry>,
}
impl Drop for ClientRegistration {
    fn drop(&mut self) {
        if let Ok(mut state) = self.registry.state.lock() {
            state.clients.remove(&self.id);
        }
    }
}
impl ClientRegistration {
    pub fn sink(&self) -> ClientSink {
        ClientSink {
            id: self.id,
            registry: Arc::downgrade(&self.registry),
        }
    }
    pub fn id(&self) -> u64 {
        self.id
    }
    pub fn authenticate(&self, name: &str) -> Result<()> {
        let mut state = self
            .registry
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        let client = state
            .clients
            .get_mut(&self.id)
            .context("Connection expired")?;
        ensure!(
            name.len() <= 128 && !name.chars().any(char::is_control),
            "Invalid client name"
        );
        client.summary.name = name.into();
        client.summary.authenticated = true;
        Ok(())
    }
}
impl StatusRegistry {
    pub fn retain_network_lease(&self, lease: Arc<dyn Send + Sync>) {
        let mut target = self
            .network_lease
            .lock()
            .unwrap_or_else(|poison| poison.into_inner());
        assert!(
            target.is_none(),
            "Network reservation must be installed once before serving"
        );
        *target = Some(lease);
    }

    pub fn acquire(self: &Arc<Self>) -> Result<ClientRegistration> {
        let mut state = self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        ensure!(
            state.clients.len() < MAX_CLIENTS,
            "Host has16active connections; close one and retry"
        );
        let id = state
            .next
            .checked_add(1)
            .context("Connection ID overflow")?;
        state.next = id;
        state.clients.insert(
            id,
            Client {
                summary: ClientSummary {
                    id,
                    name: "Connecting".into(),
                    authenticated: false,
                    scene_bytes: 0,
                    scene_revision: 0,
                    reason: None,
                    admission: None,
                },
                scene: None,
                last_scene: None,
            },
        );
        Ok(ClientRegistration {
            id,
            registry: self.clone(),
        })
    }
    pub fn update_source(&self, sources: Vec<Source>, memory: Memory) -> Result<()> {
        ensure!(
            sources.len() <= 64
                && sources.iter().all(|source| source.name.len() <= 256
                    && source.source_id.len() <= 128
                    && source.mode.len() <= 32
                    && source.store_count >= source.stores.len()
                    && source.stores.len() <= 256
                    && source.stores.iter().all(|store| store.len() <= 256)),
            "Source status exceeds bounds"
        );
        ensure!(
            memory.charged_bytes <= memory.peak_bytes && memory.peak_bytes <= memory.limit_bytes,
            "Invalid shared memory status"
        );
        let mut state = self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        state.sources = sources;
        state.memory = memory;
        Ok(())
    }
    pub fn active_count(&self) -> Result<usize> {
        Ok(self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?
            .clients
            .len())
    }
    pub fn set_memory_meter(&self, meter: MemoryMeter) -> Result<()> {
        *self
            .memory_meter
            .lock()
            .map_err(|_| anyhow::anyhow!("Status meter poisoned"))? = Some(meter);
        Ok(())
    }
    pub fn summary(&self) -> Result<Summary> {
        let meter = self
            .memory_meter
            .lock()
            .map_err(|_| anyhow::anyhow!("Status meter poisoned"))?
            .clone();
        let memory = meter.and_then(|meter| meter());
        let state = self
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        Ok(Summary {
            sources: state.sources.clone(),
            memory: memory.unwrap_or_else(|| state.memory.clone()),
            clients: state
                .clients
                .values()
                .map(|client| client.summary.clone())
                .collect(),
            active_limit: MAX_CLIENTS,
            status_bytes: state
                .clients
                .values()
                .map(|client| client.summary.scene_bytes)
                .sum(),
        })
    }
    pub fn rates(&self, id: u64, offset: usize, limit: usize) -> Result<RatePage> {
        ensure!(
            offset <= 65536 * 33 && (1..=128).contains(&limit),
            "Invalid rate page"
        );
        let scene = {
            let state = self
                .state
                .lock()
                .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
            state
                .clients
                .get(&id)
                .context("Connection expired")?
                .scene
                .clone()
        };
        let Some(scene) = scene else {
            return Ok(RatePage {
                client_id: id,
                total: 0,
                offset,
                rows: vec![],
            });
        };
        let frame: Scene<'_> = serde_json::from_slice(&scene)?;
        ensure!(
            frame.entities.len() <= 65536,
            "Source scene entity count exceeds status bound"
        );
        let mut rows = Vec::with_capacity(limit);
        let mut total = 0;
        for raw in frame.entities {
            let entity: Entity<'_> = serde_json::from_str(raw.get())?;
            append_rate(&entity, None, offset, limit, &mut total, &mut rows)?;
            ensure!(
                entity.attachments.len() <= 32,
                "Source attachment count exceeds bound"
            );
            for raw in &entity.attachments {
                let part: Entity<'_> = serde_json::from_str(raw.get())?;
                append_rate(&part, Some(&entity), offset, limit, &mut total, &mut rows)?;
            }
        }
        Ok(RatePage {
            client_id: id,
            total,
            offset,
            rows,
        })
    }
}
struct Bounded(Vec<u8>);
impl Write for Bounded {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if self
            .0
            .len()
            .checked_add(bytes.len())
            .is_none_or(|size| size > SCENE_BYTES)
        {
            return Err(io::Error::other("Status scene exceeds4MiB"));
        }
        self.0.extend_from_slice(bytes);
        Ok(bytes.len())
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}
impl ClientSink {
    pub fn admission(&self, admission: Admission) -> Result<()> {
        let Some(registry) = self.registry.upgrade() else {
            return Ok(());
        };
        let mut state = registry
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        if let Some(client) = state.clients.get_mut(&self.id) {
            client.summary.reason=Some(if admission.classification == "budget_too_small" { "The requested working set plus reserved network memory cannot fit this budget; reduce public caps or configure a larger budget." } else { "Shared memory admission deferred or rejected while existing work remains charged; the current complete scene is retained." }.into());
            client.summary.admission = Some(admission);
        }
        Ok(())
    }
    pub fn publish(&self, frames: &[Value], now: Instant) -> Result<()> {
        let Some(registry) = self.registry.upgrade() else {
            return Ok(());
        };
        // One global 4MiB encoding scratch; old snapshots stay immutable for bounded HTTP readers.
        let _publication = registry
            .publication
            .lock()
            .map_err(|_| anyhow::anyhow!("Status publication poisoned"))?;
        if let Some(catalog) = frames
            .iter()
            .rev()
            .find(|frame| frame["type"] == "recordings")
            .and_then(|frame| frame["recordings"].as_array())
        {
            let stores: Vec<String> = catalog
                .iter()
                .filter_map(|row| row["store_id"].as_str())
                .take(256)
                .filter(|id| id.len() <= 256)
                .map(str::to_owned)
                .collect();
            let mut state = registry
                .state
                .lock()
                .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
            if let Some(source) = state.sources.first_mut() {
                source.store_count = catalog.len();
                source.stores = stores;
            }
        }
        let due = {
            let state = registry
                .state
                .lock()
                .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
            state.clients.get(&self.id).is_some_and(|client| {
                client.last_scene.is_none_or(|last| {
                    now.saturating_duration_since(last) >= Duration::from_millis(500)
                })
            })
        };
        if !due {
            return Ok(());
        }
        let Some(frame) = frames.iter().rev().find(|frame| frame["type"] == "scene") else {
            return Ok(());
        };
        let mut output = Bounded(Vec::with_capacity(4096));
        serde_json::to_writer(&mut output, frame)?;
        let bytes: Arc<[u8]> = output.0.into();
        let mut state = registry
            .state
            .lock()
            .map_err(|_| anyhow::anyhow!("Status poisoned"))?;
        if let Some(client) = state.clients.get_mut(&self.id) {
            client.summary.reason = None;
            client.summary.admission = None;
            client.summary.scene_revision = client.summary.scene_revision.saturating_add(1);
            client.summary.scene_bytes = bytes.len();
            client.scene = Some(bytes);
            client.last_scene = Some(now);
        }
        Ok(())
    }
}
#[derive(Deserialize)]
struct Scene<'a> {
    #[serde(borrow, default)]
    entities: Vec<&'a RawValue>,
}
#[derive(Deserialize)]
struct Entity<'a> {
    #[serde(default)]
    entity_idx: Option<u32>,
    #[serde(default)]
    view_id: Option<u32>,
    #[serde(default)]
    kind: Option<&'a str>,
    #[serde(borrow, default)]
    params: Option<&'a RawValue>,
    #[serde(default)]
    rate: Option<Rate>,
    #[serde(borrow, default)]
    attachments: Vec<&'a RawValue>,
}
#[derive(Deserialize)]
struct Params<'a> {
    #[serde(borrow, default)]
    entity_path: Option<Cow<'a, str>>,
    #[serde(borrow, default)]
    rate_class: Option<Cow<'a, str>>,
    #[serde(default)]
    sample_time: Option<i64>,
}
#[derive(Deserialize)]
struct Rate {
    source_hz: f64,
    delivered_hz: f64,
}
#[derive(Serialize)]
pub struct RateRow {
    pub entity_idx: u32,
    pub view_id: u32,
    pub entity_path: String,
    pub rate_class: String,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub sample_time: Option<String>,
}
#[derive(Serialize)]
pub struct RatePage {
    pub client_id: u64,
    pub total: usize,
    pub offset: usize,
    pub rows: Vec<RateRow>,
}
fn append_rate(
    entity: &Entity<'_>,
    parent: Option<&Entity<'_>>,
    offset: usize,
    limit: usize,
    total: &mut usize,
    rows: &mut Vec<RateRow>,
) -> Result<()> {
    let Some(rate) = &entity.rate else {
        return Ok(());
    };
    ensure!(
        rate.source_hz.is_finite()
            && rate.source_hz >= 0.
            && rate.delivered_hz.is_finite()
            && rate.delivered_hz >= 0.,
        "Nonfinite source rate"
    );
    let ordinal = *total;
    *total = total.checked_add(1).context("Rate row overflow")?;
    if ordinal < offset || rows.len() >= limit {
        return Ok(());
    }
    let params = entity
        .params
        .or_else(|| parent.and_then(|entity| entity.params))
        .context("Source identity missing")?;
    let params: Params<'_> = serde_json::from_str(params.get())?;
    let path = params
        .entity_path
        .as_deref()
        .context("Source entity path missing")?;
    ensure!(path.len() <= 4096, "Source entity path exceeds bound");
    let class = params
        .rate_class
        .as_deref()
        .or(entity.kind)
        .unwrap_or("unknown");
    ensure!(class.len() <= 64, "Invalid rate class");
    rows.push(RateRow {
        entity_idx: entity
            .entity_idx
            .or_else(|| parent.and_then(|entity| entity.entity_idx))
            .context("Source entity index missing")?,
        view_id: entity
            .view_id
            .or_else(|| parent.and_then(|entity| entity.view_id))
            .unwrap_or(0),
        entity_path: path.into(),
        rate_class: class.into(),
        source_hz: rate.source_hz,
        delivered_hz: rate.delivered_hz,
        sample_time: params.sample_time.map(|time| time.to_string()),
    });
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn admission_uses_known_persistent_floor_not_transient_residency() {
        let mib = 1024 * 1024;
        let small = Admission::new(512 * mib, 170 * mib, 413 * mib, 96 * mib);
        assert_eq!(small.classification, "shared_budget_pressure");
        let impossible = Admission::new(512 * mib, 170 * mib, 433 * mib, 96 * mib);
        assert_eq!(impossible.classification, "budget_too_small");
        assert_eq!(
            Admission::new(u64::MAX, 0, u64::MAX, 1).classification,
            "budget_too_small"
        );
        let status = Arc::new(StatusRegistry::default());
        let registration = status.acquire().unwrap();
        registration.sink().admission(impossible).unwrap();
        assert!(status.summary().unwrap().clients[0].reason.is_some());
        registration
            .sink()
            .publish(
                &[serde_json::json!({"type":"scene","entities":[]})],
                Instant::now(),
            )
            .unwrap();
        assert!(status.summary().unwrap().clients[0].admission.is_none());
    }
    use serde_json::json;
    #[test]
    fn admission_release_and_paged_rates_are_bounded_and_preserve_untrusted_paths_and_i64()
    -> Result<()> {
        let registry = Arc::new(StatusRegistry::default());
        let mut clients = Vec::new();
        for _ in 0..16 {
            clients.push(registry.acquire()?);
        }
        assert!(registry.acquire().is_err());
        let client = clients.pop().unwrap();
        let id = client.id();
        client.authenticate("headset")?;
        let entities=(0..2000).map(|index|json!({"entity_idx":index,"view_id":3,"kind":"points","params":{"entity_path":format!("/untrusted/<script>\"{index}</script>"),"rate_class":"points","sample_time":1792330155551222001i64},"rate":{"source_hz":30.,"delivered_hz":10.},"attachments":[{"kind":"mesh","params":{"entity_path":"/same","rate_class":"meshes"},"rate":{"source_hz":5.,"delivered_hz":2.}}]})).collect::<Vec<_>>();
        client.sink().publish(
            &[json!({"type":"scene","entities":entities})],
            Instant::now(),
        )?;
        let page = registry.rates(id, 123, 128)?;
        assert_eq!(page.total, 4000);
        assert_eq!(page.rows.len(), 128);
        assert_eq!(
            page.rows[1].sample_time.as_deref(),
            Some("1792330155551222001")
        );
        assert!(page.rows[1].entity_path.contains("<script>"));
        assert!(page.rows[0].rate_class == "meshes");
        assert!(registry.rates(id, 0, 129).is_err());
        drop(client);
        assert!(registry.rates(id, 0, 1).is_err());
        assert!(registry.acquire().is_ok());
        Ok(())
    }
    #[test]
    fn network_reservation_outlives_host_while_a_session_retains_status() -> Result<()> {
        struct Reservation(Arc<std::sync::atomic::AtomicUsize>);
        impl Drop for Reservation {
            fn drop(&mut self) {
                self.0.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            }
        }
        let released = Arc::new(std::sync::atomic::AtomicUsize::new(0));
        let registry = Arc::new(StatusRegistry::default());
        registry.retain_network_lease(Arc::new(Reservation(released.clone())));
        let client = registry.acquire()?;
        registry.set_memory_meter(Arc::new(|| {
            Some(Memory {
                charged_bytes: 123,
                peak_bytes: 456,
                limit_bytes: 1024,
            })
        }))?;
        assert_eq!(registry.summary()?.memory.charged_bytes, 123);
        drop(registry);
        assert_eq!(released.load(std::sync::atomic::Ordering::SeqCst), 0);
        drop(client);
        assert_eq!(released.load(std::sync::atomic::Ordering::SeqCst), 1);
        Ok(())
    }
    #[test]
    fn oversize_status_publication_is_transactional() -> Result<()> {
        let registry = Arc::new(StatusRegistry::default());
        let client = registry.acquire()?;
        let now = Instant::now();
        client
            .sink()
            .publish(&[json!({"type":"scene","entities":[]})], now)?;
        let bytes = registry.summary()?.status_bytes;
        assert!(
            client
                .sink()
                .publish(
                    &[json!({"type":"scene","entities":[],"oversized":"x".repeat(SCENE_BYTES)})],
                    now + Duration::from_secs(1)
                )
                .is_err()
        );
        assert_eq!(registry.summary()?.status_bytes, bytes);
        Ok(())
    }
}
