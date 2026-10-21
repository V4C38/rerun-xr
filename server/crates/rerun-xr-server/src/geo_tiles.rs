//! Current viewport only. Cancellation owns workers until they exit; queued bodies are charged.
use super::*;
use rerun_xr_geo::{
    projection::TilePlacement,
    tiles::{Config, GeoTileFetcher, MemoryLease, Reservation},
};
use std::collections::BTreeMap;
use tokio_util::sync::CancellationToken;
const WIRE_BYTES: u64 = 32 * 1024 * 1024;
#[derive(Clone)]
pub struct Encoded {
    pub bytes: Arc<Vec<u8>>,
    pub pixels: usize,
    _lease: MemoryLease,
    _pool: Arc<WireCharge>,
}
struct WireBudget {
    used: std::sync::atomic::AtomicU64,
}
struct WireCharge {
    owner: Arc<WireBudget>,
    bytes: u64,
}
impl Drop for WireCharge {
    fn drop(&mut self) {
        self.owner
            .used
            .fetch_sub(self.bytes, std::sync::atomic::Ordering::AcqRel);
    }
}
impl WireBudget {
    fn reserve(self: &Arc<Self>, bytes: u64) -> Result<Arc<WireCharge>> {
        let mut old = self.used.load(std::sync::atomic::Ordering::Acquire);
        loop {
            ensure!(
                old.checked_add(bytes)
                    .is_some_and(|next| next <= WIRE_BYTES),
                "Map encoded transfer arena is32MiB"
            );
            match self.used.compare_exchange_weak(
                old,
                old + bytes,
                std::sync::atomic::Ordering::AcqRel,
                std::sync::atomic::Ordering::Acquire,
            ) {
                Ok(_) => {
                    return Ok(Arc::new(WireCharge {
                        owner: self.clone(),
                        bytes,
                    }));
                }
                Err(next) => old = next,
            }
        }
    }
}
#[derive(Clone)]
pub struct Service {
    pub fetcher: GeoTileFetcher,
    reserve: Reservation,
    pool: Arc<WireBudget>,
    offline: bool,
    mapbox: bool,
    network: bool,
}
impl Service {
    pub fn new(config: Config) -> Result<Arc<Self>> {
        Ok(Arc::new(Self {
            offline: config.offline.is_some(),
            mapbox: config.mapbox_token.is_some(),
            network: config.network,
            reserve: config.reserve.clone(),
            fetcher: GeoTileFetcher::new(config)?,
            pool: Arc::new(WireBudget {
                used: std::sync::atomic::AtomicU64::new(0),
            }),
        }))
    }
    pub fn background(&self) -> geo_session::Background {
        geo_session::Background {
            effective: self.offline.then(|| {
                self.fetcher
                    .effective_provider(rerun_xr_geo::tiles::Provider::OpenStreetMap)
            }),
            attribution: self.offline.then(|| {
                self.fetcher
                    .attribution(rerun_xr_geo::tiles::Provider::OpenStreetMap)
            }),
            unavailable: (!self.network && !self.offline).then(|| {
                "Map backgrounds disabled (--no-map-tiles); geographic features remain visible"
                    .into()
            }),
            mapbox: self.mapbox,
        }
    }
    async fn tile(
        &self,
        payload: &geo_session::Payload,
        tile: TilePlacement,
        cancel: &CancellationToken,
    ) -> Result<(geo_session::Tile, u64, Encoded)> {
        let data = self
            .fetcher
            .fetch(payload.requested_provider, tile.key(), cancel)
            .await?;
        ensure!(!cancel.is_cancelled(), "Map viewport cancelled");
        let amount = (data.bytes.len() as u64)
            .checked_mul(2)
            .and_then(|n| n.checked_add(128))
            .context("Map transfer size overflow")?;
        let pool = self.pool.reserve(amount)?;
        let lease = (self.reserve)(amount)?;
        let body = rerun_xr_protocol::images::ImageTile {
            width: data.width,
            height: data.height,
            format: data.format,
            body: data.bytes.to_vec(),
        }
        .encode()?;
        let id = blob_id(*b"IMG ", &body);
        let bytes = Header {
            fourcc: *b"IMG ",
            minor: 1,
            flags: 0,
            blob_id: id,
            entity_idx: 0,
            payload_len: body.len() as u32,
        }
        .encode(&body)?;
        Ok((
            geo_session::Tile {
                z: tile.z,
                x: tile.x,
                y: tile.y,
                wrap: tile.wrap,
                blob_id: id,
            },
            id,
            Encoded {
                bytes: Arc::new(bytes),
                pixels: usize::from(data.width) * usize::from(data.height),
                _lease: lease,
                _pool: pool,
            },
        ))
    }
}
struct Task {
    key: String,
    cancel: CancellationToken,
    handle: tokio::task::JoinHandle<()>,
}
pub struct Completion {
    view: u32,
    key: String,
    tiles: Vec<geo_session::Tile>,
    encoded: BTreeMap<u64, Encoded>,
    reason: Option<String>,
}
pub struct Jobs {
    service: Option<Arc<Service>>,
    tasks: BTreeMap<u32, Task>,
    tx: tokio::sync::mpsc::Sender<Completion>,
    pub rx: tokio::sync::mpsc::Receiver<Completion>,
}
impl Jobs {
    pub fn new(service: Option<Arc<Service>>) -> Self {
        let (tx, rx) = tokio::sync::mpsc::channel(8);
        Self {
            service,
            tasks: BTreeMap::new(),
            tx,
            rx,
        }
    }
    pub fn sync(&mut self, state: &geo_session::State) -> Result<()> {
        self.tasks.retain(|view, task| {
            let keep = !task.cancel.is_cancelled()
                && state
                    .payloads
                    .get(view)
                    .is_some_and(|p| p.tile_key().ok().as_ref() == Some(&task.key));
            if !keep {
                task.cancel.cancel();
            }
            keep || !task.handle.is_finished()
        });
        let Some(service) = &self.service else {
            return Ok(());
        };
        for (view, payload) in &state.payloads {
            if state.pixel_limit < 256 * 256
                || state.background.unavailable.is_some()
                || payload.requested_provider != rerun_xr_geo::tiles::Provider::OpenStreetMap
                    && !state.background.mapbox
                    && state.background.effective.is_none()
            {
                continue;
            }
            let key = payload.tile_key()?;
            if self.tasks.contains_key(view) {
                continue;
            }
            let wanted = payload.viewport()?.tiles()?;
            if payload.tiles.len() == wanted.len() {
                continue;
            }
            let cancel = CancellationToken::new();
            let tx = self.tx.clone();
            let service = service.clone();
            let payload = payload.clone();
            let view = *view;
            let task_key = key.clone();
            let task_cancel = cancel.clone();
            let handle = tokio::spawn(async move {
                let mut result = Completion {
                    view,
                    key,
                    tiles: Vec::new(),
                    encoded: BTreeMap::new(),
                    reason: None,
                };
                for tile in wanted {
                    match service.tile(&payload, tile, &cancel).await {
                        Ok((tile, id, encoded)) => {
                            result.tiles.push(tile);
                            result.encoded.insert(id, encoded);
                        }
                        Err(error) => {
                            if cancel.is_cancelled() {
                                return;
                            }
                            result.reason = Some(geo_session::bounded_reason(error.to_string()));
                            break;
                        }
                    }
                }
                tokio::select! {_ =cancel.cancelled()=>{},_ =tx.send(result)=>{}}
            });
            self.tasks.insert(
                view,
                Task {
                    key: task_key,
                    cancel: task_cancel,
                    handle,
                },
            );
        }
        Ok(())
    }
    pub fn pending_cleanup(&self) -> bool {
        self.tasks.values().any(|t| t.cancel.is_cancelled())
    }
    pub fn retry(&mut self, view: u32) {
        if let Some(task) = self.tasks.get(&view) {
            task.cancel.cancel();
        }
    }
    pub fn complete(
        &mut self,
        state: &mut geo_session::State,
        result: Completion,
        pending_limit: usize,
    ) -> Result<bool> {
        let Some(task) = self.tasks.get(&result.view) else {
            return Ok(false);
        };
        if task.key != result.key {
            return Ok(false);
        } // Keep terminal job entry: no busy retries after refusal.
        let wanted = state
            .payloads
            .get(&result.view)
            .is_some_and(|p| p.tile_key().ok().as_ref() == Some(&result.key));
        if !wanted {
            return Ok(false);
        }
        let mut encoded = state.encoded.clone();
        encoded.extend(result.encoded);
        let active = state
            .payloads
            .values()
            .flat_map(|p| p.required())
            .chain(result.tiles.iter().map(|t| t.blob_id))
            .collect::<HashSet<_>>();
        encoded.retain(|id, _| active.contains(id));
        if encoded.values().map(|e| e.pixels).sum::<usize>() > state.pixel_limit.min(pending_limit)
        {
            let previous = state
                .payloads
                .get(&result.view)
                .map(|p| p.tiles.clone())
                .unwrap_or_default();
            return state.set_tiles(result.view,&result.key,previous,Some("Visible map backgrounds exceed the negotiated texture share (at most4Mpixel); hide another map or reduce its viewport".into()));
        }
        if state.set_tiles(result.view, &result.key, result.tiles, result.reason)? {
            state.encoded = encoded;
            Ok(true)
        } else {
            Ok(false)
        }
    }
}
impl Drop for Jobs {
    fn drop(&mut self) {
        for task in self.tasks.values() {
            task.cancel.cancel();
        }
    }
}

/// Service is lazy: recordings without a Map never reserve tile memory or contact a provider.
pub fn configure(
    args: &Args,
    paged: Option<Arc<paging_session::FileOwner>>,
    live: Option<rerun_xr_ingest::live::owner::LiveSourceHandle>,
) -> Result<Option<Arc<Service>>> {
    let cache = args.map_tile_cache.clone().or_else(|| {
        std::env::var_os("RERUN_XR_BUILDS").and_then(|p| {
            PathBuf::from(p)
                .parent()
                .map(|p| p.join("Caches/map-tiles"))
        })
    });
    let Some(cache) = cache else { return Ok(None) };
    ensure!(
        cache.is_absolute(),
        "Map tile cache must be an absolute external path"
    );
    let reserve: Reservation = if let Some(owner) = paged {
        Arc::new(move |bytes| {
            let source = owner.source().context("Map source is still preparing")?;
            Ok(source.budget.reserve(bytes)? as MemoryLease)
        })
    } else if let Some(source) = live {
        Arc::new(move |bytes| Ok(Arc::new(source.reserve_application(bytes)?) as MemoryLease))
    } else {
        return Ok(None);
    };
    Service::new(Config {
        cache,
        offline: args.map_tile_directory.clone(),
        network: !args.no_map_tiles,
        mapbox_token: std::env::var("RERUN_MAPBOX_ACCESS_TOKEN")
            .ok()
            .filter(|v| !v.is_empty()),
        user_agent: args.map_user_agent.clone(),
        reserve,
        osm_template: args.map_tile_url.clone(),
    })
    .map(Some)
}
pub fn background(service: Option<&Service>) -> geo_session::Background {
    service.map_or_else(||geo_session::Background{unavailable:Some("Map backgrounds require an available shared paged/live source budget; geographic features remain visible".into()),..Default::default()},Service::background)
}

#[cfg(test)]
mod tests {
    include!("geo_tiles_tests.rs");
}
