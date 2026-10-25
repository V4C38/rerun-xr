//! AssetAudio presentation preparation is transactional; the decoder actor is synchronized AFTER commit.
use super::*;
use rerun_xr_audio::{AudioReader, cache::AudioState};
use rerun_xr_ingest::audio::AudioAsset;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::OnceLock,
};
#[derive(Clone)]
struct Epoch {
    identity: String,
    origin: i64,
    epoch: u64,
}
#[derive(Clone)]
struct Encoded {
    id: u64,
    frame: Arc<Vec<u8>>,
    frames: usize,
}
#[derive(Clone)]
struct Wave {
    window: [u64; 2],
    id: u64,
    frame: Arc<Vec<u8>>,
    count: usize,
}
#[derive(Clone, Default)]
pub struct State {
    pub enabled: bool,
    pub coordinator: Option<Arc<audio_coordinator::Coordinator>>,
    pub session: Option<Arc<audio_coordinator::Session>>,
    pub reservation: Option<Arc<audio_coordinator::VoiceReservation>>,
    pub submit_error: Option<String>,
    pub playback_extent: Option<[i64; 2]>,
    pub error: Option<String>,
    pub sources: BTreeMap<(u32, u32), AudioAsset>,
    epochs: BTreeMap<(u32, u32), Epoch>,
    next_epoch: u64,
    encoded: BTreeMap<(String, i64, u32), Encoded>,
    waves: BTreeMap<String, Wave>,
    pub windows: BTreeMap<(u32, u32), [u64; 2]>,
    pub sequence: u64,
    pub delivery_revision: u64,
    seek_generation: u64,
}
impl State {
    pub fn reset(&mut self) {
        self.seek_generation = self.seek_generation.saturating_add(1);
        self.sources.clear();
        self.reservation = None;
        self.submit_error = None;
        self.playback_extent = None;
        self.epochs.clear();
        self.encoded.clear();
        self.waves.clear();
        self.windows.clear();
        self.delivery_revision = 0;
    }
    pub fn invalidate(&mut self) {
        self.seek_generation = self.seek_generation.saturating_add(1);
        self.epochs.clear();
    }
    pub fn inherit_delivery(&mut self, previous: &Self) {
        self.coordinator = previous.coordinator.clone();
        self.session = previous.session.clone();
        self.reservation = previous.reservation.clone();
        self.error = previous.error.clone();
        self.submit_error = previous.submit_error.clone();
        self.sources = previous.sources.clone();
        self.encoded = previous.encoded.clone();
        self.waves = previous.waves.clone();
        self.playback_extent = previous.playback_extent;
        self.next_epoch = self.next_epoch.max(previous.next_epoch);
        self.sequence = self.sequence.max(previous.sequence);
        self.delivery_revision = previous.delivery_revision;
        if self.seek_generation == previous.seek_generation {
            self.epochs = previous.epochs.clone();
        }
    }
    pub fn estimated_bytes(&self) -> u64 {
        self.encoded
            .values()
            .map(|v| v.frame.len() as u64)
            .sum::<u64>()
            + self
                .sources
                .values()
                .filter_map(|s| s.blob.as_ref())
                .map(|b| b.0.len() as u64)
                .sum::<u64>()
            + self
                .waves
                .values()
                .map(|v| v.frame.len() as u64)
                .sum::<u64>()
    }
}
fn shared() -> Result<Arc<audio_coordinator::Coordinator>> {
    static SHARED: OnceLock<std::sync::Mutex<std::sync::Weak<audio_coordinator::Coordinator>>> =
        OnceLock::new();
    let mut shared = SHARED
        .get_or_init(|| std::sync::Mutex::new(std::sync::Weak::new()))
        .lock()
        .map_err(|_| anyhow::anyhow!("Audio coordinator poisoned"))?;
    if let Some(owner) = shared.upgrade() {
        return Ok(owner);
    }
    let root = std::env::var_os("RERUN_XR_AUDIO_CACHE")
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("RERUN_XR_BUILDS").map(|r| PathBuf::from(r).join("audio-cache"))
        })
        .unwrap_or_else(|| std::env::temp_dir().join("rerun-xr-audio-cache"));
    let owner = audio_coordinator::Coordinator::start(root, rerun_xr_audio::cache::worker_path()?)?;
    *shared = Arc::downgrade(&owner);
    Ok(owner)
}
pub fn negotiate(state: &mut State) {
    match shared() {
        Ok(c) => {
            state.session = Some(Arc::new(c.session()));
            state.coordinator = Some(c);
        }
        Err(e) => state.error = Some(e.to_string()),
    }
}
fn volume(settings: &Value) -> Result<f32> {
    let value = &settings["AudioPlayback"]["volume"];
    let value = value.as_array().and_then(|v| v.first()).unwrap_or(value);
    if value.is_null() {
        return Ok(1.);
    }
    let v = value
        .as_f64()
        .context("Invalid recorded AudioPlayback.volume")?;
    ensure!(
        v.is_finite() && (0.0..=1.0).contains(&v),
        "AudioPlayback.volume must be0..1"
    );
    Ok(v as f32)
}
fn derived_end(origin: i64, reader: &AudioReader) -> Result<i64> {
    let m = &reader.manifest;
    let duration = (i128::from(m.source_frames) * 1_000_000_000 + i128::from(m.source_rate) - 1)
        / i128::from(m.source_rate);
    i64::try_from(i128::from(origin) + duration).context("Audio clip end overflows source clock")
}
fn strip_unsupported(parts: &mut Vec<Value>) {
    parts.retain_mut(|p| {
        if p["kind"] != "unsupported"
            || !p["params"]["reason"]
                .as_str()
                .is_some_and(|r| r.starts_with("Archetype not implemented in local viewer: "))
        {
            return true;
        }
        let Some(types) = p["params"]["archetypes"].as_array() else {
            return true;
        };
        let retained = types
            .iter()
            .filter(|v| v.as_str() != Some("rerun.archetypes.AssetAudio"))
            .cloned()
            .collect::<Vec<_>>();
        if retained.len() == types.len() {
            return true;
        }
        if retained.is_empty() {
            return false;
        }
        p["params"]["reason"] = json!(format!(
            "Archetype not implemented in local viewer: {}",
            retained
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join(", ")
        ));
        p["params"]["archetypes"] = json!(retained);
        true
    });
}
pub fn extract(
    client: &mut ClientSession,
    hub: &StoreHub,
    parts: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
) -> Result<()> {
    if !client.audio.enabled {
        if !client.visible {
            return Ok(());
        }
        let mut missing = Vec::new();
        if let Some(layout) = &client.layout {
            for view in &layout.data_views {
                if view.class == "Audio" && client.subscribed.contains(&view.view_id) {
                    missing.push((view.view_id, view.path.clone()));
                }
            }
        } else if let Some(store) = client.store.as_deref() {
            let inventory = hub.inventory();
            if let Some(entities) = inventory
                .as_array()
                .into_iter()
                .flatten()
                .find(|v| v["store_id"].as_str() == Some(store))
                .and_then(|v| v["entities"].as_object())
            {
                for (path, descriptors) in entities {
                    if descriptors.as_array().into_iter().flatten().any(|v| {
                        v.as_str()
                            .is_some_and(|d| d.starts_with("rerun.archetypes.AssetAudio:"))
                    }) {
                        missing.push((0, path.clone()));
                        if missing.len() == 9 {
                            break;
                        }
                    }
                }
            }
        }
        for (index, (view, path)) in missing.into_iter().enumerate() {
            if let Some(&entity) = client.entities.get(&path) {
                parts.push(json!({"view_id":view,"entity_idx":entity,"kind":"unsupported","blob_ids":[],"params":{"entity_path":path,"rate_class":"audio","reason":if index<8{"AssetAudio requires negotiated minor1 multi_view and audio_pcm; original encoded source retained"}else{"Additional AssetAudio sources exceed the8-card legacy limit; all source paths remain in recording metadata"}}}));
            }
        }
        return Ok(());
    }
    strip_unsupported(parts);
    let Some(layout) = &client.layout else {
        return Ok(());
    };
    let store = client.store.as_deref().context("No audio recording")?;
    let views = layout
        .data_views
        .iter()
        .filter(|v| v.class == "Audio" && client.subscribed.contains(&v.view_id))
        .cloned()
        .collect::<Vec<_>>();
    ensure!(views.len() <= 8, "Audio source/voice budget is8");
    if !views.is_empty() && client.audio.coordinator.is_none() && client.audio.error.is_none() {
        negotiate(&mut client.audio);
    }
    client.audio.delivery_revision = client
        .audio
        .coordinator
        .as_ref()
        .map_or(0, |c| c.revision());
    let mut active = BTreeSet::new();
    let mut encoded_active = BTreeSet::new();
    let mut clip_end = None::<i64>;
    for view in views {
        let Some(&entity) = client.entities.get(&view.path) else {
            continue;
        };
        let delivery = recorded_views::delivery_view(view.view_id);
        let key = (delivery, entity);
        active.insert(key);
        if client.extraction_scope.as_ref().is_some_and(|scope| {
            !scope
                .due
                .contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: delivery,
                    entity_idx: entity,
                    class: scene_parts::Class::Audio as u16,
                })
        }) {
            continue;
        }
        let sources = hub.audio_assets_at(
            store,
            &client.timeline,
            client.time,
            &[(entity, view.path.clone())],
        )?;
        let Some(source) = sources.into_iter().next() else {
            client.audio.sources.remove(&key);
            client.audio.epochs.remove(&key);
            continue;
        };
        client.audio.sources.insert(key, source.clone());
        let status = if let Some(reason) = &source.reason {
            AudioState::Failed(reason.clone())
        } else if let Some(error) = &client.audio.error {
            AudioState::Failed(error.clone())
        } else {
            client
                .audio
                .coordinator
                .as_ref()
                .map(|c| c.state(&source.identity))
                .unwrap_or(AudioState::Preparing)
        };
        let reason = match &status {
            AudioState::Preparing => Some(
                client
                    .audio
                    .submit_error
                    .clone()
                    .unwrap_or_else(|| "Preparing bounded audio PCM/waveform cache".to_owned()),
            ),
            AudioState::Failed(error) => Some(error.clone()),
            AudioState::Ready(_) => None,
        };
        if let Some(reason) = reason {
            parts.push(json!({"view_id":view.view_id,"entity_idx":entity,"kind":"panel_diagnostic","blob_ids":[],"params":{"entity_path":view.path,"rate_class":"audio","audio_preparing":matches!(status,AudioState::Preparing),"reason":reason}}));
            continue;
        }
        let AudioState::Ready(reader) = status else {
            unreachable!()
        };
        let origin = source
            .sample_time
            .context("Audio has no temporal source row")?;
        let end = derived_end(origin, &reader)?;
        clip_end = Some(clip_end.map_or(end, |v| v.max(end)));
        if client
            .audio
            .epochs
            .get(&key)
            .is_none_or(|e| e.identity != source.identity || e.origin != origin)
        {
            client.audio.next_epoch = client
                .audio
                .next_epoch
                .checked_add(1)
                .context("Audio epoch exhausted")?;
            client.audio.epochs.insert(
                key,
                Epoch {
                    identity: source.identity.clone(),
                    origin,
                    epoch: client.audio.next_epoch,
                },
            );
        }
        let epoch = client.audio.epochs[&key].epoch;
        let m = &reader.manifest;
        let output_frame = if client.time <= origin {
            0
        } else if client.time >= end {
            m.output_frames.saturating_sub(1)
        } else {
            ((i128::from(client.time) - i128::from(origin)) * 48_000 / 1_000_000_000) as u64
        };
        let chunk = (output_frame / 48_000) as u32;
        let count = m.output_frames.div_ceil(48_000) as u32;
        let mut chunks = Vec::new();
        let mut ids = Vec::new();
        for index in chunk..(chunk + 3).min(count) {
            let cache_key = (source.identity.clone(), origin, index);
            encoded_active.insert(cache_key.clone());
            let encoded = if let Some(v) = client.audio.encoded.get(&cache_key) {
                v.clone()
            } else {
                let samples = reader.pcm_chunk(index)?;
                let frames = samples.len() / 2;
                let time = i64::try_from(i128::from(origin) + i128::from(index) * 1_000_000_000)?;
                let payload = rerun_xr_protocol::audio::PcmTile {
                    channels: 2,
                    t_start: time,
                    samples,
                }
                .encode()?;
                let id = blob_id(*b"PCM ", &payload);
                let frame = Header {
                    fourcc: *b"PCM ",
                    minor: 1,
                    flags: 0,
                    blob_id: id,
                    entity_idx: entity,
                    payload_len: payload.len().try_into()?,
                }
                .encode(&payload)?;
                let encoded = Encoded {
                    id,
                    frame: Arc::new(frame),
                    frames,
                };
                client.audio.encoded.insert(cache_key, encoded.clone());
                encoded
            };
            blobs
                .entry(encoded.id)
                .or_insert_with(|| encoded.frame.as_ref().clone().into());
            ids.push(encoded.id);
            chunks.push(json!({"index":index,"blob_id":encoded.id,"frames":encoded.frames}));
        }
        let window = client
            .audio
            .windows
            .get(&key)
            .copied()
            .unwrap_or([0, m.source_frames]);
        ensure!(
            window[0] < window[1] && window[1] <= m.source_frames,
            "Audio window outside asset"
        );
        let wave_key = format!(
            "{}:{delivery}:{entity}:{}:{}",
            source.identity, window[0], window[1]
        );
        let wave = if let Some(w) = client.audio.waves.get(&wave_key) {
            w.clone()
        } else {
            let buckets = reader.waveform(window[0], window[1], 640)?;
            let count = buckets.len();
            let payload = rerun_xr_protocol::series::SeriesTile {
                view_id: delivery,
                series: vec![rerun_xr_protocol::series::Series {
                    series_idx: entity,
                    times: buckets.iter().map(|b| b.first_frame as i64).collect(),
                    min: buckets.iter().map(|b| b.min).collect(),
                    max: buckets.iter().map(|b| b.max).collect(),
                    values: None,
                    band: None,
                    breaks: None,
                }],
            }
            .encode()?;
            let id = blob_id(*b"SERS", &payload);
            let frame = Header {
                fourcc: *b"SERS",
                minor: 1,
                flags: 0,
                blob_id: id,
                entity_idx: entity,
                payload_len: payload.len().try_into()?,
            }
            .encode(&payload)?;
            let wave = Wave {
                window,
                id,
                frame: Arc::new(frame),
                count,
            };
            client.audio.waves.insert(wave_key, wave.clone());
            wave
        };
        // Native source rate remains zero for a static AssetAudio row. PCM transport
        // is a separate fixed demand; lookahead/shared views are one stream, not three.
        let cadence = client
            .playback
            .as_ref()
            .filter(|clock| clock.playing() && client.time >= origin && client.time < end)
            .map_or(0.0, |clock| clock.speed().abs());
        let delivery_stream = rerun_xr_audio::delivery::PcmDeliveryStream::new(
            &source.identity,
            origin,
            cadence,
            ids.clone(),
        )?;
        ids.push(wave.id);
        blobs
            .entry(wave.id)
            .or_insert_with(|| wave.frame.as_ref().clone().into());
        parts.push(json!({"view_id":view.view_id,"entity_idx":entity,"kind":"audio","blob_ids":ids,"params":{"entity_path":view.path,"rate_class":"audio","sample_time":origin,"delivery_streams":[delivery_stream],"audio":{"version":1,"epoch":epoch,"source_identity":source.identity,"source_row_id":source.source_row_id,"source_start":origin,"source_end":end,"source_frames":m.source_frames,"source_rate":m.source_rate,"source_channels":m.source_channels,"nonfinite_samples":m.nonfinite_samples,"skipped_packets":m.skipped_packets,"output_frames":m.output_frames,"codec":m.codec,"media_type":source.media_type.unwrap_or_default(),"volume":volume(&view.settings)?,"window":wave.window,"waveform_blob_id":wave.id,"waveform_count":wave.count,"waveform_time_basis":"original_source_sample_frames","chunks":chunks,"extent_source":"derived decoded clip; source timeline inventory unchanged"}},"rate":{"source_hz":0,"delivered_hz":0}}));
    }
    client.audio.sources.retain(|key, _| active.contains(key));
    client.audio.epochs.retain(|key, _| active.contains(key));
    client.audio.windows.retain(|key, _| active.contains(key));
    let count = client
        .audio
        .sources
        .values()
        .filter(|s| s.blob.is_some())
        .count();
    if client
        .audio
        .reservation
        .as_ref()
        .is_none_or(|r| r.count != count)
        && let Some(session) = &client.audio.session
    {
        client.audio.reservation = Some(session.prepare(count)?);
    }
    if let Some(scope) = &client.extraction_scope {
        for part in client
            .scene_parts
            .values()
            .iter()
            .filter(|p| p["kind"] == "audio")
        {
            let key = scene_parts::SceneParts::key(part)?;
            if scope.due.contains(&key) || !active.contains(&(key.view_id, key.entity_idx)) {
                continue;
            }
            let audio = &part["params"]["audio"];
            if let (Some(identity), Some(origin), Some(chunks)) = (
                audio["source_identity"].as_str(),
                audio["source_start"].as_i64(),
                audio["chunks"].as_array(),
            ) {
                for chunk in chunks {
                    if let Some(index) = chunk["index"].as_u64() {
                        encoded_active.insert((identity.to_owned(), origin, index.try_into()?));
                    }
                }
            }
        }
    }
    client
        .audio
        .encoded
        .retain(|key, _| encoded_active.contains(key));
    // Bound control history even during repeated pan/zoom; source identity/frame windows are immutable.
    while client.audio.waves.len() > 16 {
        let key = client.audio.waves.keys().next().cloned().unwrap();
        client.audio.waves.remove(&key);
    }
    ensure!(
        client.audio.encoded.len() <= 32
            && client
                .audio
                .encoded
                .values()
                .map(|v| v.frame.len())
                .sum::<usize>()
                <= 8 * 1024 * 1024,
        "Audio PCM cache budget exceeded"
    );
    if let Some(end) = clip_end {
        extend_playback(client, hub, end)?;
    }
    Ok(())
}
fn extend_playback(client: &mut ClientSession, hub: &StoreHub, end: i64) -> Result<()> {
    let Some(info) = hub
        .timeline_info(client.store.as_deref().context("No audio store")?)?
        .into_iter()
        .find(|v| v.name == client.timeline)
    else {
        return Ok(());
    };
    let bounds = [
        info.range[0],
        info.range[1]
            .max(end)
            .max(client.audio.playback_extent.map_or(info.range[1], |b| b[1])),
    ];
    client.audio.playback_extent = Some(bounds);
    let now = std::time::Instant::now();
    if let Some(clock) = &mut client.playback {
        clock.update_bounds(bounds, now)?;
    }
    Ok(())
}
pub fn targets(client: &mut ClientSession) -> Result<Vec<Value>> {
    if !client.audio.enabled {
        return Ok(vec![]);
    }
    client.audio.sequence = client
        .audio
        .sequence
        .checked_add(1)
        .context("Audio target sequence exhausted")?;
    let seq = client.audio.sequence;
    let (t, playing, speed) = if client.follow_live {
        (client.time, true, 1.)
    } else if let Some(clock) = &client.playback {
        let mut clock = clock.clone();
        let t = clock.cursor(std::time::Instant::now());
        (t, clock.playing(), clock.speed())
    } else {
        (client.time, false, 1.)
    };
    Ok(client.audio.epochs.iter().map(|(&(view_id,entity_idx),epoch)|json!({"type":"audio_target","view_id":view_id,"entity_idx":entity_idx,"epoch":epoch.epoch,"seq":seq,"t":t,"playing":playing&&client.visible,"speed":speed})).collect())
}

#[derive(Clone, Debug, serde::Deserialize)]
#[serde(deny_unknown_fields)]
pub struct WindowRequest {
    pub view_id: u32,
    pub entity_idx: u32,
    pub first_frame: u64,
    pub end_frame: u64,
}
pub fn window(client: &mut ClientSession, request: WindowRequest) -> Result<()> {
    ensure!(client.audio.enabled, "Audio was not negotiated");
    let key = (request.view_id, request.entity_idx);
    ensure!(
        client.subscribed.contains(&request.view_id),
        "Audio view is hidden"
    );
    let source = client
        .audio
        .sources
        .get(&key)
        .context("Unknown audio source/view")?;
    let coordinator = client
        .audio
        .coordinator
        .as_ref()
        .context("Audio decoder unavailable")?;
    let AudioState::Ready(reader) = coordinator.state(&source.identity) else {
        anyhow::bail!("Audio is not ready");
    };
    ensure!(
        request.first_frame < request.end_frame
            && request.end_frame <= reader.manifest.source_frames,
        "Audio waveform window outside source"
    );
    client
        .audio
        .windows
        .insert(key, [request.first_frame, request.end_frame]);
    Ok(())
}
pub fn bounds(client: &ClientSession, timeline: &str, native: [i64; 2]) -> [i64; 2] {
    if timeline == client.timeline {
        client
            .audio
            .playback_extent
            .map_or(native, |b| [native[0], native[1].max(b[1])])
    } else {
        native
    }
}
pub fn extent_frame(client: &ClientSession, hub: &StoreHub) -> Result<Option<Value>> {
    let Some(range) = client.audio.playback_extent else {
        return Ok(None);
    };
    let info = hub
        .timeline_info(client.store.as_deref().context("No audio store")?)?
        .into_iter()
        .find(|v| v.name == client.timeline)
        .context("No audio timeline")?;
    Ok(Some(
        json!({"type":"audio_extent","timeline":client.timeline,"range":range,"native_range":info.range,"source":"derived_audio"}),
    ))
}
pub fn scope(client: &ClientSession) -> scene_parts::ExtractionScope {
    let mut scope = scene_parts::ExtractionScope::default();
    if let Some(layout) = &client.layout {
        for view in &layout.data_views {
            if view.class == "Audio"
                && client.subscribed.contains(&view.view_id)
                && let Some(&entity) = client.entities.get(&view.path)
            {
                scope.due.insert(rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: view.view_id,
                    entity_idx: entity,
                    class: scene_parts::Class::Audio as u16,
                });
                scope
                    .paths_by_class
                    .entry(scene_parts::Class::Audio)
                    .or_default()
                    .insert(view.path.clone());
            }
        }
    }
    scope
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn paged_residency_counts_audio_encoding_and_waveform_caches() -> Result<()> {
        let hub = StoreHub::default();
        let mut client = ClientSession::default();
        let baseline = paging_session::retained_application_bytes(&client, &hub)?;
        client.audio.encoded.insert(
            ("source".into(), 1, 0),
            Encoded {
                id: 7,
                frame: Arc::new(vec![0; 123]),
                frames: 1,
            },
        );
        client.audio.waves.insert(
            "source".into(),
            Wave {
                window: [0, 1],
                id: 8,
                frame: Arc::new(vec![0; 77]),
                count: 1,
            },
        );
        assert_eq!(
            paging_session::retained_application_bytes(&client, &hub)?,
            baseline + 200
        );
        client.audio.reset();
        assert_eq!(
            paging_session::retained_application_bytes(&client, &hub)?,
            baseline
        );
        Ok(())
    }
    #[test]
    fn legacy_client_gets_explicit_asset_card_without_starting_decoder() -> Result<()> {
        let mut hub = StoreHub::default();
        for row in rerun_xr_ingest::audio::fixture()? {
            hub.ingest(&row)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store)?;
        client.scene(&mut hub)?;
        assert!(client.audio.coordinator.is_none());
        let raw = client.scene_parts.values();
        assert!(raw.iter().any(|p| {
            p["kind"] == "unsupported"
                && p["params"]["reason"]
                    .as_str()
                    .is_some_and(|v| v.contains("AssetAudio"))
        }));
        assert!(client.blobs.values().all(|b| !b.starts_with(b"PCM ")));
        Ok(())
    }
    #[test]
    fn paged_delivery_inherits_extent_but_never_revives_pre_seek_epoch() {
        let mut published = State {
            next_epoch: 9,
            sequence: 44,
            playback_extent: Some([11, 99]),
            ..State::default()
        };
        published.epochs.insert(
            (1, 2),
            Epoch {
                identity: "source".into(),
                origin: 11,
                epoch: 9,
            },
        );
        let mut desired = State::default();
        desired.windows.insert((1, 2), [40, 80]);
        desired.inherit_delivery(&published);
        assert_eq!(desired.playback_extent, Some([11, 99]));
        assert_eq!(desired.epochs[&(1, 2)].epoch, 9);
        assert_eq!(desired.windows[&(1, 2)], [40, 80]);
        desired.invalidate();
        desired.inherit_delivery(&published);
        assert!(desired.epochs.is_empty());
        assert_eq!(desired.next_epoch, 9);
        assert_eq!(desired.sequence, 44);
    }
}
