//! Opt-in side channels, separate from cloned scene transactions and physical robot state.
use crate::*;
use rerun_xr_adapters::{
    actor, link_control,
    links::{ClockIntent, Cursor, Playback, PlaybackMode, PlaybackSpeed, Update},
    navigation::NavigationFrame,
    sync::{Broker, Desktop, DesktopCursor},
};
use std::io::Read;
#[derive(Default)]
pub struct Shared {
    pub dimos: Option<actor::Handle>,
    navigation: Option<NavigationFrame>,
    pub broker: Broker,
    desktop: Option<tokio::sync::watch::Receiver<bool>>,
    mapping: std::collections::BTreeMap<String, String>,
}
pub struct Config {
    pub dimos: Option<String>,
    pub navigation: Option<PathBuf>,
    pub desktop: Option<String>,
    pub mapping: Option<PathBuf>,
}
pub struct Owner {
    pub shared: Arc<Shared>,
    dimos: Option<actor::Adapter>,
    desktop: Option<Desktop>,
}
fn config_json<T: serde::de::DeserializeOwned>(path: &PathBuf) -> Result<T> {
    let file = std::fs::File::open(path)?;
    ensure!(
        file.metadata()?.len() <= 1024 * 1024,
        "Adapter configuration exceeds1MiB"
    );
    // Bound the read too, including files growing after metadata was observed.
    let mut bytes = Vec::new();
    std::io::Read::take(file, 1024 * 1024 + 1).read_to_end(&mut bytes)?;
    ensure!(
        bytes.len() <= 1024 * 1024,
        "Adapter configuration exceeds1MiB"
    );
    Ok(serde_json::from_slice(&bytes)?)
}
impl Owner {
    pub fn start(config: Config, hub: Arc<Mutex<StoreHub>>) -> Result<Self> {
        let navigation: Option<NavigationFrame> =
            config.navigation.as_ref().map(config_json).transpose()?;
        if let Some(mapping) = &navigation {
            mapping.validate()?;
        }
        let dimos = config.dimos.map(actor::Adapter::connect).transpose()?;
        let broker = Broker::default();
        let mapping: std::collections::BTreeMap<String, String> = config
            .mapping
            .as_ref()
            .map(config_json)
            .transpose()?
            .unwrap_or_default();
        let desktop = config
            .desktop
            .map(|endpoint| {
                Desktop::connect_resolved(
                    broker.clone(),
                    endpoint,
                    mapping.clone(),
                    Arc::new(move |update| {
                        let hub = hub
                            .lock()
                            .map_err(|_| anyhow::anyhow!("Source metadata lock poisoned"))?;
                        let info = hub
                            .timeline_info(&update.cursor.store_id)?
                            .into_iter()
                            .find(|t| t.name == update.cursor.timeline)
                            .context("Linked source timeline unavailable")?;
                        let state = update
                            .playback
                            .context("Desktop authority is cursor-only")?;
                        let sampled = state.mode == PlaybackMode::FollowLive
                            || (state.mode == PlaybackMode::Playing
                                && state.speed != PlaybackSpeed::Normal);
                        let speed = match state.speed {
                            PlaybackSpeed::Half => 0.5,
                            PlaybackSpeed::Normal => 1.,
                            PlaybackSpeed::Double => 2.,
                        };
                        let time = if state.mode == PlaybackMode::FollowLive {
                            info.range[1]
                        } else {
                            let mut clock = playback::PlaybackClock::from_shared(
                                info.range,
                                update.cursor.time,
                                info.time_type == "temporal",
                                update.anchor,
                                state.mode == PlaybackMode::Playing,
                                speed,
                            )?;
                            clock.cursor(std::time::Instant::now())
                        };
                        Ok(DesktopCursor {
                            time,
                            native_play: state.mode == PlaybackMode::Playing && !sampled,
                            sampled,
                        })
                    }),
                )
            })
            .transpose()?;
        let shared = Arc::new(Shared {
            dimos: dimos.as_ref().map(|v| v.handle()),
            navigation,
            broker,
            desktop: desktop.as_ref().map(|v| v.available.clone()),
            mapping,
        });
        Ok(Self {
            shared,
            dimos,
            desktop,
        })
    }
    pub async fn shutdown(self) {
        // Await the actual actor's final Stop while WebSockets still exist.
        if let Some(owner) = self.dimos {
            owner.handle().stop_all();
            owner.shutdown().await;
        }
        if let Some(owner) = self.desktop {
            owner.shutdown().await;
        }
    }
}
impl Shared {
    pub fn writeback(&self) -> Result<Option<writeback_session::Writeback>> {
        self.dimos
            .clone()
            .map(|h| writeback_session::Writeback::new(h, self.navigation.clone()))
            .transpose()
    }
    pub fn link_capability(&self) -> Value {
        json!({"available":true,"scope":"same host","desktop_available":self.desktop.as_ref().is_some_and(|v|*v.borrow()),"desktop_mapping_required":true,"desktop_modes":"1x playing uses native play; other speeds and follow_live mirror sampled cursors at10Hz; desktop input is cursor-only"})
    }
    pub fn desktop_status(&self) -> Option<tokio::sync::watch::Receiver<bool>> {
        self.desktop.clone()
    }
    pub fn capability_for(&self, store: Option<&str>) -> Value {
        let mut value = self.link_capability();
        value["desktop_available"] = json!(store.is_some_and(|s| self.desktop_available(s)));
        value
    }
    pub fn desktop_available(&self, store: &str) -> bool {
        self.mapping.contains_key(store) && self.desktop.as_ref().is_some_and(|v| *v.borrow())
    }
}
pub struct Link {
    pub controller: link_control::Controller,
    shared: Arc<Shared>,
    source: Option<(String, String)>,
    published: u64,
    pub revision: u64,
    recording_epoch: u64,
    committed_update: Option<Value>,
}
impl Link {
    pub fn new(shared: Arc<Shared>) -> Result<Self> {
        Ok(Self {
            controller: link_control::Controller::new(&shared.broker)?,
            shared,
            source: None,
            published: 0,
            revision: 0,
            recording_epoch: 0,
            committed_update: None,
        })
    }
    pub fn permits_local(&self, request: &Request) -> Result<()> {
        if matches!(request, Request::Time { .. } | Request::Step { .. }) {
            ensure!(
                self.controller.member.allows_client_intent()?,
                "Desktop owns this link cursor; leave group before local navigation"
            );
        }
        Ok(())
    }
    pub fn revoke(&mut self) {
        self.controller.source_changed();
        self.source = None;
        self.committed_update = None;
    }
    /// A queued old group/join fact must not replace an explicit source target
    /// while its page transaction is pending. Commit publishes that intent;
    /// rejection restores the delivered target and permits the group import.
    pub fn can_import(desired: &ClientSession, delivered: &ClientSession) -> bool {
        desired.link_intent == delivered.link_intent
    }
    pub fn imported(&mut self, session: &ClientSession) {
        self.published = session.link_intent;
    }
    pub fn request(
        &mut self,
        session: &ClientSession,
        request_id: u64,
        action: String,
        group: Option<String>,
        authority: Option<String>,
        desktop: Option<bool>,
    ) -> Result<Value> {
        let intent = intent(session)?;
        let available = self.shared.desktop_available(&intent.cursor.store_id);
        let mut frame = json!({"type":"link_request","request_id":request_id,"action":action});
        if let Some(group) = group {
            frame["group"] = json!(group);
        }
        if let Some(authority) = authority {
            frame["authority"] = json!(authority);
        }
        if let Some(desktop) = desktop {
            frame["desktop"] = json!(desktop);
        }
        let result = self.controller.request_intent(frame, intent, available)?;
        self.source = session
            .store
            .as_ref()
            .map(|s| (s.clone(), session.timeline.clone()));
        self.published = session.link_intent;
        self.recording_epoch = session.link_recording_epoch;
        Ok(result)
    }
    /// The issuer already owns this committed clock; reflect authoritative group
    /// metadata without importing it again or preparing the same source pages.
    pub fn take_committed_update(&mut self) -> Option<Value> {
        self.committed_update.take()
    }
    /// Only committed targets reach this point. Derived ticks never create intent IDs.
    pub fn committed(&mut self, session: &ClientSession) -> Result<bool> {
        let source = session
            .store
            .as_ref()
            .map(|s| (s.clone(), session.timeline.clone()));
        let revoked = self.source.is_some()
            && (self.source != source || self.recording_epoch != session.link_recording_epoch);
        if revoked {
            self.controller.source_changed();
            self.source = None;
        }
        self.recording_epoch = session.link_recording_epoch;
        if session.link_intent != self.published {
            self.published = session.link_intent;
            if self.source.is_some()
                && let Some(update) = self.controller.publish_intent(intent(session)?)?
            {
                self.revision = update.revision;
                self.committed_update = Some(link_control::encode(&update));
            }
        }
        Ok(revoked)
    }
}
fn intent(session: &ClientSession) -> Result<ClockIntent> {
    let store_id = session.store.clone().context("No active recording")?;
    let clock = session
        .playback
        .as_ref()
        .context("No authoritative source clock")?;
    let (time, anchor) = clock.anchor();
    let speed = match clock.speed() {
        0.5 => PlaybackSpeed::Half,
        2. => PlaybackSpeed::Double,
        _ => PlaybackSpeed::Normal,
    };
    Ok(ClockIntent {
        cursor: Cursor {
            store_id,
            timeline: session.timeline.clone(),
            time,
        },
        anchor,
        playback: Playback {
            mode: if session.follow_live {
                PlaybackMode::FollowLive
            } else if clock.playing() {
                PlaybackMode::Playing
            } else {
                PlaybackMode::Paused
            },
            speed,
        },
    })
}
pub fn import(session: &mut ClientSession, update: &Update, hub: &StoreHub) -> Result<Vec<Value>> {
    ensure!(
        session.store.as_deref() == Some(&update.cursor.store_id)
            && session.timeline == update.cursor.timeline,
        "Linked source changed"
    );
    let info = hub
        .timeline_info(&update.cursor.store_id)?
        .into_iter()
        .find(|t| t.name == update.cursor.timeline)
        .context("Linked timeline unavailable")?;
    let mut clock = if let Some(p) = update.playback {
        ensure!(
            p.mode != PlaybackMode::FollowLive || session.live_negotiated,
            "Follow-live requires a negotiated live source"
        );
        let speed = match p.speed {
            PlaybackSpeed::Half => 0.5,
            PlaybackSpeed::Normal => 1.,
            PlaybackSpeed::Double => 2.,
        };
        session.follow_live = p.mode == PlaybackMode::FollowLive;
        playback::PlaybackClock::from_shared(
            info.range,
            update.cursor.time,
            info.time_type == "temporal",
            update.anchor,
            p.mode == PlaybackMode::Playing,
            speed,
        )?
    } else {
        // GetViewerState supplies only cursor. Never infer a playback mode or speed.
        session.follow_live = false;
        playback::PlaybackClock::new(
            info.range,
            update.cursor.time,
            info.time_type == "temporal",
            std::time::Instant::now(),
        )?
    };
    session.time = if session.follow_live {
        info.range[1]
    } else {
        clock.cursor(std::time::Instant::now())
    };
    session.playback = Some(clock);
    session.selection_offers.clear();
    Ok(vec![
        json!({"type":"time","timeline":session.timeline,"t":session.time,"mode":if session.follow_live{"follow_live"}else if session.playback.as_ref().is_some_and(|c|c.playing()){"playing"}else{"paused"},"speed":session.playback.as_ref().map_or(1.,|c|c.speed()),"ts_server":now()}),
    ])
}
pub fn local_intent(candidate: &mut ClientSession, request: &Request) -> Result<()> {
    if matches!(request, Request::Recording { .. }) {
        candidate.link_recording_epoch = candidate
            .link_recording_epoch
            .checked_add(1)
            .context("Link source epoch exhausted")?;
    }
    if matches!(
        request,
        Request::Recording { .. } | Request::Time { .. } | Request::Step { .. }
    ) {
        candidate.link_intent = candidate
            .link_intent
            .checked_add(1)
            .context("Link intent sequence exhausted")?;
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn queued_join_fact_waits_for_pending_local_page_commit_or_rejection() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let mut delivered = ClientSession::default();
        delivered.activate(&hub, store)?;
        let shared = Arc::new(Shared::default());
        let mut link = Link::new(shared)?;
        let mut updates = link.controller.member.updates.clone();
        link.request(
            &delivered,
            1,
            "join".into(),
            Some("pending-pages".into()),
            Some("clients".into()),
            Some(false),
        )?;
        assert!(updates.has_changed()?);
        let mut pending = delivered.clone();
        local_intent(&mut pending, &Request::Step { direction: 1 })?;
        pending
            .playback
            .as_mut()
            .unwrap()
            .set_speed(0.5, std::time::Instant::now())?;
        assert!(
            !Link::can_import(&pending, &delivered),
            "old join watch must remain unread while explicit pages prepare"
        );
        // A rejected candidate leaves the original client and must not deadlock imports.
        assert!(Link::can_import(&delivered, &delivered));
        assert!(updates.has_changed()?);
        // Acceptance, rather than source submission, publishes the latest intent.
        assert!(!link.committed(&pending)?);
        let current = updates.borrow_and_update().clone().unwrap();
        assert_eq!(current.revision, link.revision);
        assert!(
            current.revision > 1,
            "pending local intent supersedes old join fact only at commit"
        );
        let metadata = link
            .take_committed_update()
            .expect("issuer metadata is delivered once");
        assert_eq!(metadata["revision"], current.revision);
        assert_eq!(metadata["playback"]["speed"], 0.5);
        assert!(link.take_committed_update().is_none());
        assert!(!link.committed(&pending)?);
        assert!(
            link.take_committed_update().is_none(),
            "derived ticks do not echo intent"
        );
        delivered = pending;
        assert!(Link::can_import(&delivered, &delivered));
        Ok(())
    }
    #[test]
    fn source_clock_import_preserves_exact_anchor_and_local_intent_is_transactional() -> Result<()>
    {
        let mut hub = StoreHub::default();
        for message in rerun_xr_ingest::deterministic_fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        let mut session = ClientSession::default();
        session.activate(&hub, store.clone())?;
        let info = hub
            .timeline_info(&store)?
            .into_iter()
            .find(|i| i.name == session.timeline)
            .unwrap();
        let first = info.range[0];
        let anchor = std::time::Instant::now() - Duration::from_nanos(3);
        let update = Update {
            group: "test".into(),
            revision: 1,
            cursor: Cursor {
                store_id: store,
                timeline: session.timeline.clone(),
                time: first,
            },
            playback: Some(Playback {
                mode: PlaybackMode::Playing,
                speed: PlaybackSpeed::Half,
            }),
            anchor,
            recipients: vec![],
            push_desktop: false,
        };
        import(&mut session, &update, &hub)?;
        assert_eq!(session.playback.as_ref().unwrap().anchor(), (first, anchor));
        assert_eq!(
            session.link_intent, 0,
            "Imported clocks must not become new local intent"
        );
        let mut rejected = session.clone();
        local_intent(&mut rejected, &Request::Step { direction: 1 })?;
        assert_eq!(session.link_intent, 0);
        assert_eq!(rejected.link_intent, 1);
        Ok(())
    }
}
