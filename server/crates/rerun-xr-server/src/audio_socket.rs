//! Called by both socket transports only after their candidate scene has committed.
use super::*;
#[derive(Default)]
pub struct Runtime {
    session: Option<Arc<audio_coordinator::Session>>,
    revision: u64,
    last_refresh: Option<std::time::Instant>,
    last_attempt: Option<std::time::Instant>,
    submitted: std::collections::BTreeMap<String, String>,
}
impl Runtime {
    pub fn blocked(&mut self, client: &mut ClientSession, reason: String) {
        self.last_attempt = Some(std::time::Instant::now());
        client.audio.submit_error = Some(reason);
    }

    pub fn needs_source_guard(&self, client: &ClientSession) -> bool {
        let Some(session) = &client.audio.session else {
            return false;
        };
        if self
            .last_attempt
            .is_some_and(|t| t.elapsed() < Duration::from_millis(200))
        {
            return false;
        }
        client
            .audio
            .sources
            .iter()
            .any(|(&(view, entity), source)| {
                source.blob.is_some()
                    && (session.retrying(&source.identity)
                        || self.submitted.get(&session.consumer(view, entity))
                            != Some(&source.identity))
            })
    }
    pub fn synchronize(
        &mut self,
        client: &mut ClientSession,
        source_guard: Option<Arc<dyn Send + Sync>>,
    ) -> Result<bool> {
        if !client.audio.enabled {
            return Ok(false);
        }
        let Some(session) = client.audio.session.clone() else {
            return Ok(false);
        };
        if !client.visible
            && client
                .audio
                .reservation
                .as_ref()
                .is_none_or(|r| r.count != 0)
        {
            client.audio.reservation = Some(session.prepare(0)?);
        }
        if let Some(reservation) = &client.audio.reservation {
            reservation.commit()?;
        }
        if self.session.as_ref().is_none_or(|s| s.id() != session.id()) {
            if let Some(old) = self.session.take() {
                old.close();
            }
            self.session = Some(session.clone());
        }
        self.revision = self.revision.max(client.audio.delivery_revision);
        let now = std::time::Instant::now();
        let mut changed = false;
        if self
            .last_attempt
            .is_none_or(|last| now.duration_since(last) >= Duration::from_millis(200))
        {
            self.last_attempt = Some(now);
            let jobs = client
                .audio
                .sources
                .iter()
                .filter(|(_, source)| client.visible && source.blob.is_some())
                .map(|(&(view, entity), asset)| audio_coordinator::Job {
                    consumer: session.consumer(view, entity),
                    asset: asset.clone(),
                    source_guard: source_guard.clone(),
                })
                .collect();
            let error = session.synchronize(jobs).err().map(|e| e.to_string());
            if error.is_none() {
                self.submitted = client
                    .audio
                    .sources
                    .iter()
                    .filter(|(_, s)| client.visible && s.blob.is_some())
                    .map(|(&(v, e), s)| (session.consumer(v, e), s.identity.clone()))
                    .collect();
            }
            if error != client.audio.submit_error {
                client.audio.submit_error = error;
                changed = true;
            }
        }
        if let Some(coordinator) = &client.audio.coordinator {
            let revision = coordinator.revision();
            if revision != self.revision
                && self
                    .last_refresh
                    .is_none_or(|last| now.duration_since(last) >= Duration::from_millis(200))
            {
                self.last_refresh = Some(now);
                changed = true;
            }
        }
        Ok(changed)
    }
}
impl Drop for Runtime {
    fn drop(&mut self) {
        if let Some(session) = self.session.take() {
            session.close();
        }
    }
}

struct PagedGuard {
    _pages: Arc<dyn Send + Sync>,
    _working: Arc<rerun_xr_ingest::paging::budget::PageCharge>,
}
pub fn paged_guard(
    runtime: &Runtime,
    client: &ClientSession,
    owner: &paging_session::FileOwner,
    worker: Option<&paging_session::Worker>,
) -> Result<Option<Arc<dyn Send + Sync>>> {
    if !client.visible || !runtime.needs_source_guard(client) {
        return Ok(None);
    }
    let (Some(source), Some(worker)) = (owner.source(), worker) else {
        return Ok(None);
    };
    let paths = client
        .audio
        .sources
        .values()
        .filter(|s| s.blob.is_some())
        .map(|s| s.path.as_str())
        .collect::<Vec<_>>();
    let (_, pages) = worker.active_page_loan(&paths)?;
    let working = source
        .budget
        .reserve(rerun_xr_audio::worker::HOST_RESERVATION)?;
    Ok(Some(Arc::new(PagedGuard {
        _pages: pages,
        _working: working,
    })))
}
