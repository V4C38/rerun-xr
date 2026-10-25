//! Optional, current-first speculation. One bounded extraction at a time, at
//! most16 immutable resources/8MiB. Source pages and conversion remain charged
//! to the same process budget; failure never replaces authoritative state.
use crate::{
    ClientSession,
    paging_session::{FileOwner, Job},
};
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::paging::{
    budget::{PageCharge, PageTicket},
    prefetch::{PrefetchMode, PrefetchRequest},
    snapshot::PageCache,
};
use serde_json::{Value, json};
use std::{collections::HashSet, sync::Arc};
pub const MAX_BYTES: u64 = 8 * 1024 * 1024;
pub struct Prefetched {
    pub ticket: PageTicket,
    pub store: String,
    pub timeline: String,
    pub anchor: i64,
    pub blobs: crate::shared_blob::BlobMap,
    pub _lease: Arc<PageCharge>,
}
impl Prefetched {
    pub fn control(&self) -> Value {
        let mut sizes = self
            .blobs
            .iter()
            .map(|(&id, bytes)| (id, bytes.len()))
            .collect::<Vec<_>>();
        sizes.sort_unstable();
        json!({"type":"prefetch","store_id":self.store,"timeline":self.timeline,"t":self.anchor,"resources":sizes.into_iter().map(|(blob_id,bytes)|json!({"blob_id":blob_id,"bytes":bytes})).collect::<Vec<_>>()})
    }
    pub fn matches(&self, client: &ClientSession) -> bool {
        self.ticket.check().is_ok()
            && client.store.as_ref() == Some(&self.store)
            && client.timeline == self.timeline
            && client.time == self.anchor
    }
}
fn ids(frames: &[Value]) -> HashSet<u64> {
    fn part(value: &Value, result: &mut HashSet<u64>) {
        for field in ["blob_ids", "resource_blob_ids"] {
            result.extend(
                value[field]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_u64),
            );
        }
        for attachment in value["attachments"].as_array().into_iter().flatten() {
            part(attachment, result);
        }
    }
    let mut result = HashSet::new();
    for frame in frames.iter().filter(|frame| frame["type"] == "scene") {
        for entity in frame["entities"].as_array().into_iter().flatten() {
            part(entity, &mut result)
        }
    }
    result
}
pub async fn prepare(
    owner: &Arc<FileOwner>,
    cache: &mut PageCache,
    job: &Job,
    base: &ClientSession,
    primary: &[Value],
    commands: &tokio::sync::watch::Receiver<Option<Arc<Job>>>,
) -> Result<Option<Prefetched>> {
    let trace = std::env::var_os("RERUN_XR_PAGING_TRACE").is_some();
    if commands.has_changed().unwrap_or(true) {
        return Ok(None);
    }
    let source = owner.source().context("No finite source")?;
    let store = base.store.clone().context("No active recording")?;
    let info = owner
        .with_metadata(|hub| hub.timeline_info(&store))?
        .into_iter()
        .find(|info| info.name == base.timeline)
        .context("No source timeline")?;
    let request = PrefetchRequest {
        cursor: base.time,
        range: info.range,
        temporal: info.time_type == "temporal",
        playback_rate: 30,
        cap: base.cap.max(base.image_cap).max(base.depth_cap),
        source_hz: 0.,
        mode: if base.playback.as_ref().is_some_and(|clock| clock.playing()) {
            PrefetchMode::Playing
        } else {
            PrefetchMode::Paused
        },
        limit: 16,
    };
    let mut scope = crate::scene_parts::ExtractionScope::default();
    for part in base.scene_parts.values() {
        let class = crate::scene_parts::Class::of(&part);
        if !matches!(
            class,
            crate::scene_parts::Class::Points
                | crate::scene_parts::Class::Images
                | crate::scene_parts::Class::Depth
        ) {
            continue;
        }
        let Some(path) = part["params"]["entity_path"].as_str() else {
            continue;
        };
        if source
            .index
            .entries_for(&store, path, &base.timeline)
            .next()
            .is_none()
        {
            continue;
        }
        scope
            .due
            .insert(crate::scene_parts::SceneParts::key(&part)?);
        scope
            .paths_by_class
            .entry(class)
            .or_default()
            .insert(path.to_owned());
    }
    if scope.due.is_empty() {
        if trace {
            eprintln!(
                "Paged prefetch: no supported temporal source parts at {}",
                base.time
            );
        }
        return Ok(None);
    }
    let times = rerun_xr_ingest::paging::prefetch_source::visible_times(
        &source,
        &job.plan,
        request,
        &job.ticket,
    )?;
    if trace {
        eprintln!(
            "Paged prefetch: {} source parts, {} candidate times at {}",
            scope.due.len(),
            times.len(),
            base.time
        );
    }
    if times.is_empty() {
        return Ok(None);
    }
    let mut lease = source.budget.reserve(MAX_BYTES + 8192)?;
    let primary_ids = ids(primary);
    let mut blobs = crate::shared_blob::BlobMap::new();
    let mut bytes = 0u64;
    // A pending current query always wins. Large/native conversion families
    // defer to the authoritative pipeline instead of speculative work stealing
    // its decoder, cache or memory envelope.
    for time in times {
        job.ticket.check()?;
        if commands.has_changed().unwrap_or(true) {
            break;
        }
        let mut candidate = base.clone();
        candidate.time = time;
        candidate.extraction_scope = Some(scope.clone());
        let plan =
            owner.with_metadata(|hub| super::paging_session::plan(&candidate, hub, &source))?;
        let mut snapshot = cache.prepare(&plan, &job.ticket).await?;
        if snapshot.resident_chunk_bytes() > 4 * 1024 * 1024 {
            if trace {
                eprintln!(
                    "Paged prefetch: deferred {} source bytes at {time}",
                    snapshot.resident_chunk_bytes()
                );
            }
            continue;
        }
        let admission = super::paging_session::working_admission(&snapshot, &candidate)?;
        if admission > 416 * 1024 * 1024 {
            if trace {
                eprintln!("Paged prefetch: deferred {admission} working bytes at {time}");
            }
            continue;
        }
        let working = cache.reserve_working(admission, &job.ticket)?;
        let work = job.ticket.clone();
        let (candidate, frames, working) = tokio::task::spawn_blocking(move || -> Result<_> {
            let frames = snapshot.run(|hub| candidate.scene(hub))?;
            work.check()?;
            Ok((candidate, frames, working))
        })
        .await??;
        let mut future = ids(&frames).into_iter().collect::<Vec<_>>();
        future.sort_unstable();
        for id in future {
            if primary_ids.contains(&id) || blobs.contains_key(&id) {
                continue;
            }
            let Some(frame) = candidate.blobs.get(&id) else {
                continue;
            };
            let size = frame.len() as u64;
            if blobs.len() >= 16 || bytes.checked_add(size).is_none_or(|sum| sum > MAX_BYTES) {
                continue;
            }
            bytes += size;
            blobs.insert(id, frame.clone());
        }
        drop(frames);
        drop(candidate);
        drop(working);
        if blobs.len() >= 16 || bytes == MAX_BYTES {
            break;
        }
    }
    job.ticket.check()?;
    if trace {
        eprintln!(
            "Paged prefetch: retained {} frames / {bytes} bytes at {}",
            blobs.len(),
            base.time
        );
    }
    if blobs.is_empty() {
        return Ok(None);
    }
    ensure!(
        bytes <= MAX_BYTES && blobs.len() <= 16,
        "Speculative encoded resource bound exceeded"
    );
    Arc::get_mut(&mut lease)
        .context("Unpublished speculative lease shared")?
        .shrink_to(bytes + 8192)?;
    Ok(Some(Prefetched {
        ticket: job.ticket.clone(),
        store,
        timeline: base.timeline.clone(),
        anchor: base.time,
        blobs,
        _lease: lease,
    }))
}
