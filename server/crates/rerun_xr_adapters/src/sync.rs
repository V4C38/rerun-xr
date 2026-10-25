//! Bounded link-group broker and optional pinned desktop cursor transport.
use crate::links::{
    Authority, ClockIntent, Cursor, Links, Playback, PlaybackMode, PlaybackSpeed, Update,
};
use anyhow::{Result, ensure};
use std::{
    collections::BTreeMap,
    sync::{Arc, Mutex},
    time::Duration,
};
use tokio::sync::watch;

struct State {
    links: Links,
    clients: BTreeMap<u64, watch::Sender<Option<Update>>>,
    next_client: u64,
}
#[derive(Clone)]
pub struct Broker(Arc<Mutex<State>>);
pub struct Member {
    id: u64,
    broker: Broker,
    pub updates: watch::Receiver<Option<Update>>,
}
impl Default for Broker {
    fn default() -> Self {
        Self(Arc::new(Mutex::new(State {
            links: Links::default(),
            clients: BTreeMap::new(),
            next_client: 0,
        })))
    }
}
impl Broker {
    pub fn register(&self) -> Result<Member> {
        let mut state = self
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        ensure!(state.clients.len() < 64, "Link client limit reached");
        state.next_client = state
            .next_client
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Link identity exhausted"))?;
        let id = state.next_client;
        let (tx, updates) = watch::channel(None);
        state.clients.insert(id, tx);
        Ok(Member {
            id,
            broker: self.clone(),
            updates,
        })
    }
    fn fanout(state: &State, update: &Update) {
        for id in &update.recipients {
            if let Some(tx) = state.clients.get(id) {
                tx.send_replace(Some(update.clone()));
            }
        }
    }
    fn desktop_snapshot(&self) -> Result<Option<(Update, Authority, Option<bool>)>> {
        let state = self
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        Ok(state.links.desktop_snapshot().map(|(u, a)| {
            let play = u.playback.map(|p| p.mode != PlaybackMode::Paused);
            (u, a, play)
        }))
    }

    fn observe(&self, name: &str, revision: u64, cursor: Cursor) -> Result<()> {
        let mut state = self
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        if let Some(update) = state.links.observe_desktop(name, revision, cursor)? {
            Self::fanout(&state, &update);
        }
        Ok(())
    }
}
impl Member {
    pub fn allows_client_intent(&self) -> Result<bool> {
        let state = self
            .broker
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        Ok(state.links.allows_client_intent(self.id))
    }
    pub fn join(
        &self,
        name: String,
        cursor: Cursor,
        authority: Authority,
        desktop: bool,
        play: bool,
    ) -> Result<Update> {
        self.join_clock(name, cursor, authority, desktop, Playback::from_play(play))
    }
    pub fn join_clock(
        &self,
        name: String,
        cursor: Cursor,
        authority: Authority,
        desktop: bool,
        playback: Playback,
    ) -> Result<Update> {
        let mut state = self
            .broker
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        let update = state
            .links
            .join_clock(self.id, name, cursor, authority, desktop, playback)?;
        Broker::fanout(&state, &update);
        Ok(update)
    }
    pub fn publish(&self, cursor: Cursor, play: bool) -> Result<Option<Update>> {
        self.publish_clock(cursor, Playback::from_play(play))
    }
    pub fn publish_clock(&self, cursor: Cursor, playback: Playback) -> Result<Option<Update>> {
        let mut state = self
            .broker
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        let update = state.links.publish_clock(self.id, cursor, playback)?;
        if let Some(update) = &update {
            Broker::fanout(&state, update);
        }
        Ok(update)
    }
    pub fn join_intent(
        &self,
        name: String,
        intent: ClockIntent,
        authority: Authority,
        desktop: bool,
    ) -> Result<Update> {
        let mut state = self
            .broker
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        let update = state
            .links
            .join_intent(self.id, name, intent, authority, desktop)?;
        Broker::fanout(&state, &update);
        Ok(update)
    }
    pub fn publish_intent(&self, intent: ClockIntent) -> Result<Option<Update>> {
        let mut state = self
            .broker
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Link lock poisoned"))?;
        let update = state.links.publish_intent(self.id, intent)?;
        if let Some(update) = &update {
            Broker::fanout(&state, update);
        }
        Ok(update)
    }
    pub fn leave(&self) {
        if let Ok(mut state) = self.broker.0.lock() {
            state.links.leave(self.id);
            if let Some(tx) = state.clients.get(&self.id) {
                tx.send_replace(None);
            }
        }
    }
}
impl Drop for Member {
    fn drop(&mut self) {
        if let Ok(mut state) = self.broker.0.lock() {
            state.links.leave(self.id);
            state.clients.remove(&self.id);
        }
    }
}

/// Current cursor resolved from trusted source metadata and the original shared anchor.
/// Sampled mirroring uses native play=false because pinned Viewer has no speed/follow API.
pub struct DesktopCursor {
    pub time: i64,
    pub native_play: bool,
    pub sampled: bool,
}
pub type DesktopResolver = Arc<dyn Fn(&Update) -> Result<DesktopCursor> + Send + Sync>;
fn exact_cursor(update: &Update) -> Result<DesktopCursor> {
    let p = update
        .playback
        .ok_or_else(|| anyhow::anyhow!("No explicit playback intent"))?;
    ensure!(
        p.mode != PlaybackMode::FollowLive
            && (p.mode != PlaybackMode::Playing || p.speed == PlaybackSpeed::Normal),
        "Sampled desktop mirroring needs a source clock resolver"
    );
    Ok(DesktopCursor {
        time: update.cursor.time,
        native_play: p.mode == PlaybackMode::Playing,
        sampled: false,
    })
}
pub struct Desktop {
    status: watch::Sender<bool>,
    stop: watch::Sender<bool>,
    task: Option<tokio::task::JoinHandle<()>>,
    pub available: watch::Receiver<bool>,
}
impl Desktop {
    /// Explicit source-to-desktop StoreIDs. The caller binds this configuration to
    /// the intended source file; a matching recording UUID alone proves nothing.
    pub fn connect_mapped(
        broker: Broker,
        endpoint: String,
        mapping: BTreeMap<String, String>,
    ) -> Result<Self> {
        Self::connect_resolved(broker, endpoint, mapping, Arc::new(exact_cursor))
    }
    pub fn connect_resolved(
        broker: Broker,
        endpoint: String,
        mapping: BTreeMap<String, String>,
        resolver: DesktopResolver,
    ) -> Result<Self> {
        ensure!(
            !mapping.is_empty() && mapping.len() <= 32,
            "Explicit desktop source mappings required (maximum 32)"
        );
        let mut destinations = std::collections::BTreeSet::new();
        for (source, desktop) in &mapping {
            ensure!(
                !source.is_empty()
                    && source.len() <= 4096
                    && !source.contains('\0')
                    && !desktop.is_empty()
                    && desktop.len() <= 4096
                    && !desktop.contains('\0'),
                "Invalid desktop source mapping"
            );
            ensure!(
                destinations.insert(desktop),
                "Ambiguous desktop source mapping"
            );
        }
        Ok(Self::connect_with_mapping(
            broker, endpoint, mapping, resolver,
        ))
    }
    fn connect_with_mapping(
        broker: Broker,
        endpoint: String,
        mapping: BTreeMap<String, String>,
        resolver: DesktopResolver,
    ) -> Self {
        let (stop, mut stopping) = watch::channel(false);
        let (status, available) = watch::channel(false);
        let worker_status = status.clone();
        let task = tokio::spawn(async move {
            let mut client = None;
            let mut pushed = None;
            let mut last_rpc = None::<std::time::Instant>;
            let mut tick = tokio::time::interval(Duration::from_millis(100));
            tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
            loop {
                tokio::select! {_ = stopping.changed()=>break,_=tick.tick()=>{}}
                if client.is_none() {
                    match crate::viewer::ViewerClient::connect(endpoint.clone()).await {
                        Ok(value) => {
                            client = Some(value);
                            pushed = None;
                            worker_status.send_replace(true);
                        }
                        Err(_) => {
                            worker_status.send_replace(false);
                            continue;
                        }
                    }
                }
                let Ok(Some((snapshot, authority, play))) = broker.desktop_snapshot() else {
                    continue;
                };
                let Some(desktop_store) = mapping.get(&snapshot.cursor.store_id) else {
                    // Source IDs remapped by desktop application namespaces require
                    // an explicit host mapping. Never infer identity from a UUID.
                    worker_status.send_replace(false);
                    continue;
                };
                if last_rpc.is_some_and(|at| at.elapsed() < Duration::from_millis(100)) {
                    continue;
                }
                let transport = client.as_mut().expect("Connected above");
                let result: Result<()> = async {
                    if authority == Authority::Clients {
                        let resolved = resolver(&snapshot)?;
                        if resolved.sampled || pushed != Some(snapshot.revision) {
                            // Every outgoing playback value was explicit at join/publish;
                            // desktop polling never guesses it from cursor motion.
                            ensure!(
                                play.is_some(),
                                "No explicit playback intent for this revision"
                            );
                            last_rpc = Some(std::time::Instant::now());
                            let ack = transport
                                .set_cursor(
                                    desktop_store.clone(),
                                    snapshot.cursor.timeline.clone(),
                                    resolved.time,
                                    resolved.native_play,
                                )
                                .await?;
                            ensure!(
                                ack.time.is_some_and(|t| t.time == resolved.time),
                                "Desktop did not accept exact cursor"
                            );
                            pushed = Some(snapshot.revision);
                        }
                    } else {
                        last_rpc = Some(std::time::Instant::now());
                        let observed = transport.state().await?;
                        let recording = observed
                            .recordings
                            .iter()
                            .find(|r| &r.store_id == desktop_store)
                            .ok_or_else(|| {
                                anyhow::anyhow!("Linked original recording not open in desktop")
                            })?;
                        let cursor = recording
                            .current_time
                            .as_ref()
                            .ok_or_else(|| anyhow::anyhow!("Desktop cursor unavailable"))?;
                        let timeline = cursor
                            .timeline
                            .as_ref()
                            .ok_or_else(|| anyhow::anyhow!("Desktop timeline unavailable"))?;
                        let time = cursor
                            .time
                            .as_ref()
                            .ok_or_else(|| anyhow::anyhow!("Desktop time unavailable"))?;
                        broker.observe(
                            &snapshot.group,
                            snapshot.revision,
                            Cursor {
                                store_id: snapshot.cursor.store_id.clone(),
                                timeline: timeline.name.clone(),
                                time: time.time,
                            },
                        )?;
                    }
                    Ok(())
                }
                .await;
                if result.is_ok() {
                    worker_status.send_replace(true);
                }
                if result.is_err() {
                    client = None;
                    worker_status.send_replace(false);
                }
            }
            worker_status.send_replace(false);
        });
        Self {
            status,
            stop,
            task: Some(task),
            available,
        }
    }
    pub async fn shutdown(mut self) {
        self.stop.send_replace(true);
        if let Some(task) = self.task.take() {
            let _ = task.await;
        }
    }
}
impl Drop for Desktop {
    fn drop(&mut self) {
        self.status.send_replace(false);
        self.stop.send_replace(true);
        if let Some(task) = self.task.take() {
            task.abort();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn cursor(t: i64) -> Cursor {
        Cursor {
            store_id: "Recording:original".into(),
            timeline: "timestamp".into(),
            time: t,
        }
    }
    #[test]
    fn delayed_commit_and_late_join_preserve_original_shared_anchor() -> Result<()> {
        let broker = Broker::default();
        let owner = broker.register()?;
        let peer = broker.register()?;
        let anchor = std::time::Instant::now() - Duration::from_secs(7);
        let playback = Playback {
            mode: PlaybackMode::Playing,
            speed: crate::links::PlaybackSpeed::Half,
        };
        let joined = owner.join_intent(
            "delayed".into(),
            ClockIntent {
                cursor: cursor(123),
                playback,
                anchor,
            },
            Authority::Clients,
            false,
        )?;
        assert_eq!(joined.anchor, anchor);
        let late = peer.join_intent(
            "delayed".into(),
            ClockIntent {
                cursor: cursor(999),
                playback: Playback::from_play(false),
                anchor: std::time::Instant::now(),
            },
            Authority::Clients,
            false,
        )?;
        assert_eq!(late.anchor, anchor);
        assert_eq!(late.cursor.time, 123);
        assert_eq!(late.revision, joined.revision);
        assert!(
            owner
                .publish_intent(ClockIntent {
                    cursor: cursor(123),
                    playback,
                    anchor
                })?
                .is_none()
        );
        let sought_anchor = anchor + Duration::from_secs(2);
        let sought = owner
            .publish_intent(ClockIntent {
                cursor: cursor(123),
                playback,
                anchor: sought_anchor,
            })?
            .unwrap();
        assert!(sought.revision > joined.revision);
        assert_eq!(sought.anchor, sought_anchor);
        assert_eq!(
            peer.updates.borrow().as_ref().unwrap().anchor,
            sought_anchor
        );
        assert!(
            peer.publish_intent(ClockIntent {
                cursor: sought.cursor,
                playback,
                anchor: sought.anchor
            })?
            .is_none()
        );
        Ok(())
    }
    #[test]
    fn bounded_latest_only_fanout_and_disconnect_cleanup() -> Result<()> {
        let broker = Broker::default();
        let first = broker.register()?;
        let second = broker.register()?;
        first.join("robot".into(), cursor(0), Authority::Clients, false, false)?;
        second.join("robot".into(), cursor(9), Authority::Clients, false, false)?;
        for t in 1..10000 {
            first.publish(cursor(t), true)?;
        }
        assert_eq!(second.updates.borrow().as_ref().unwrap().cursor.time, 9999);
        let mut wrong = cursor(0);
        wrong.store_id = "other".into();
        assert!(
            second
                .join("robot".into(), wrong, Authority::Clients, false, false)
                .is_err()
        );
        first.publish(cursor(i64::MAX), false)?;
        assert_eq!(
            second.updates.borrow().as_ref().unwrap().cursor.time,
            i64::MAX
        );
        drop(first);
        second.leave();
        assert!(second.updates.borrow().is_none());
        assert!(broker.0.lock().unwrap().links.desktop_snapshot().is_none());
        Ok(())
    }
    #[test]
    fn paused_cursor_play_changes_are_explicit_revisioned_intents() -> Result<()> {
        let broker = Broker::default();
        let member = broker.register()?;
        let joined = member.join("desktop".into(), cursor(0), Authority::Clients, true, false)?;
        let changed = member.publish(cursor(0), true)?.unwrap();
        assert!(changed.revision > joined.revision);
        assert!(changed.push_desktop);
        assert_eq!(broker.desktop_snapshot()?.unwrap().2, Some(true));
        assert!(member.publish(cursor(0), true)?.is_none());
        Ok(())
    }
    #[test]
    fn desktop_authority_no_echo_and_old_revision_cannot_replace_new_group() -> Result<()> {
        let broker = Broker::default();
        let member = broker.register()?;
        let old = member.join("desktop".into(), cursor(0), Authority::Desktop, true, false)?;
        assert!(member.publish(cursor(1), true).is_err());
        member.leave();
        let new = member.join(
            "desktop".into(),
            cursor(10),
            Authority::Desktop,
            true,
            false,
        )?;
        broker.observe("desktop", old.revision, cursor(4))?;
        assert_eq!(member.updates.borrow().as_ref().unwrap().cursor.time, 10);
        broker.observe("desktop", new.revision, cursor(20))?;
        assert_eq!(member.updates.borrow().as_ref().unwrap().cursor.time, 20);
        Ok(())
    }
    #[test]
    fn client_only_groups_share_all_modes_and_speeds_without_cursor_motion_or_echo() -> Result<()> {
        use crate::links::{PlaybackMode, PlaybackSpeed};
        let broker = Broker::default();
        let first = broker.register()?;
        let mut second = broker.register()?;
        first.join(
            "shared".into(),
            cursor(9007199254740993),
            Authority::Clients,
            false,
            false,
        )?;
        second.join("shared".into(), cursor(0), Authority::Clients, false, false)?;
        let mut previous = second.updates.borrow_and_update().clone().unwrap().revision;
        for mode in [
            PlaybackMode::Playing,
            PlaybackMode::FollowLive,
            PlaybackMode::Paused,
        ] {
            for speed in [
                PlaybackSpeed::Half,
                PlaybackSpeed::Normal,
                PlaybackSpeed::Double,
                PlaybackSpeed::Triple,
                PlaybackSpeed::Quintuple,
                PlaybackSpeed::Tenfold,
            ] {
                let playback = Playback { mode, speed };
                let update = first
                    .publish_clock(cursor(9007199254740993), playback)?
                    .unwrap();
                assert!(update.revision > previous);
                assert!(!update.push_desktop);
                assert_eq!(update.playback, Some(playback));
                assert!(second.updates.has_changed()?);
                let received = second.updates.borrow_and_update().clone().unwrap();
                assert_eq!(received, update);
                // Importing a received state can never cause another revision.
                assert!(second.publish_clock(received.cursor, playback)?.is_none());
                assert!(!second.updates.has_changed()?);
                previous = update.revision;
            }
        }
        let late = broker.register()?;
        let joined = late.join("shared".into(), cursor(-2), Authority::Clients, false, true)?;
        assert_eq!(joined.revision, previous);
        assert_eq!(
            joined.playback,
            Some(Playback {
                mode: PlaybackMode::Paused,
                speed: PlaybackSpeed::Tenfold
            })
        );
        Ok(())
    }
    #[test]
    fn desktop_observation_is_cursor_only_after_playing_client_group() -> Result<()> {
        let broker = Broker::default();
        let member = broker.register()?;
        member.join_clock(
            "clients".into(),
            cursor(1),
            Authority::Clients,
            true,
            Playback {
                mode: PlaybackMode::FollowLive,
                speed: crate::links::PlaybackSpeed::Double,
            },
        )?;
        member.leave();
        let joined = member.join("desktop".into(), cursor(0), Authority::Desktop, true, true)?;
        assert!(joined.playback.is_none());
        broker.observe("desktop", joined.revision, cursor(2))?;
        let update = member.updates.borrow().clone().unwrap();
        assert!(update.playback.is_none());
        assert!(!update.push_desktop);
        assert!(member.publish(cursor(2), true).is_err());
        Ok(())
    }
    #[tokio::test]
    async fn sampled_desktop_uses_source_resolver_without_native_speed_claim() -> Result<()> {
        use re_protos::viewer_control::v1alpha1::viewer_control_service_server::ViewerControlServiceServer;
        use tokio_stream::wrappers::TcpListenerStream;
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let address = listener.local_addr()?;
        let mock = crate::viewer::tests::Mock::default();
        let received = mock.cursors.clone();
        let task = tokio::spawn(
            tonic::transport::Server::builder()
                .add_service(ViewerControlServiceServer::new(mock))
                .serve_with_incoming(TcpListenerStream::new(listener)),
        );
        let broker = Broker::default();
        let member = broker.register()?;
        let anchor = std::time::Instant::now() - Duration::from_secs(2);
        member.join_intent(
            "sampled".into(),
            ClockIntent {
                cursor: cursor(100),
                playback: Playback {
                    mode: PlaybackMode::Playing,
                    speed: PlaybackSpeed::Half,
                },
                anchor,
            },
            Authority::Clients,
            true,
        )?;
        let calls = Arc::new(std::sync::atomic::AtomicU64::new(0));
        let counted = calls.clone();
        let desktop = Desktop::connect_resolved(
            broker,
            format!("http://{address}"),
            BTreeMap::from([(
                "Recording:original".into(),
                "Recording:source:exact-id".into(),
            )]),
            Arc::new(move |u| {
                assert_eq!(u.anchor, anchor);
                assert_eq!(u.cursor.time, 100);
                counted.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
                Ok(DesktopCursor {
                    time: 100 + (u.anchor.elapsed().as_millis() / 2) as i64,
                    native_play: false,
                    sampled: true,
                })
            }),
        )?;
        tokio::time::timeout(Duration::from_secs(3), async {
            while received.lock().unwrap().len() < 3 {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        let rows = received.lock().unwrap().clone();
        assert!(
            rows.iter()
                .all(|r| r.play == Some(false) && r.time.is_some_and(|v| v.time >= 1100))
        );
        assert!(
            rows.windows(2)
                .all(|w| w[1].time.unwrap().time > w[0].time.unwrap().time)
        );
        assert!(calls.load(std::sync::atomic::Ordering::Relaxed) >= 3);
        desktop.shutdown().await;
        task.abort();
        Ok(())
    }
    #[tokio::test]
    async fn real_rpc_transport_coalesces_latest_cursor_explicit_play_and_desktop_no_echo()
    -> Result<()> {
        use re_protos::viewer_control::v1alpha1::viewer_control_service_server::ViewerControlServiceServer;
        use tokio_stream::wrappers::TcpListenerStream;
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let address = listener.local_addr()?;
        let mock = crate::viewer::tests::Mock::default();
        let received = mock.cursors.clone();
        let task = tokio::spawn(
            tonic::transport::Server::builder()
                .add_service(ViewerControlServiceServer::new(mock))
                .serve_with_incoming(TcpListenerStream::new(listener)),
        );
        let broker = Broker::default();
        let member = broker.register()?;
        let source = |time| Cursor {
            store_id: "Recording:original-app:exact-id".into(),
            timeline: "timestamp".into(),
            time,
        };
        member.join("robot".into(), source(0), Authority::Clients, true, false)?;
        let desktop = Desktop::connect_mapped(
            broker,
            format!("http://{address}"),
            BTreeMap::from([(
                "Recording:original-app:exact-id".into(),
                "Recording:source:exact-id".into(),
            )]),
        )?;
        let status = desktop.available.clone();
        tokio::time::timeout(Duration::from_secs(5), async {
            while received.lock().unwrap().is_empty() {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        for t in 1..10000 {
            member.publish(source(t), false)?;
        }
        let exact = 9_007_199_254_740_993;
        member.publish(source(exact), false)?;
        tokio::time::timeout(Duration::from_secs(5), async {
            while received
                .lock()
                .unwrap()
                .last()
                .is_none_or(|r| r.time.is_none_or(|t| t.time != exact))
            {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        member.publish(source(exact), true)?;
        tokio::time::timeout(Duration::from_secs(5), async {
            while received
                .lock()
                .unwrap()
                .last()
                .is_none_or(|r| r.play != Some(true))
            {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        assert!(
            received
                .lock()
                .unwrap()
                .iter()
                .all(|r| r.store_id.as_deref() == Some("Recording:source:exact-id"))
        );
        let count = received.lock().unwrap().len();
        assert!(
            count < 20,
            "Speculative intents must coalesce, not queue ten thousand RPCs"
        );
        member.leave();
        member.join("desktop".into(), source(0), Authority::Desktop, true, false)?;
        tokio::time::timeout(Duration::from_secs(5), async {
            while member
                .updates
                .borrow()
                .as_ref()
                .is_none_or(|u| u.cursor.time != exact)
            {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await?;
        assert_eq!(
            received.lock().unwrap().len(),
            count,
            "Desktop observations must not echo SetTimeCursor"
        );
        assert_eq!(
            member.updates.borrow().as_ref().unwrap().cursor.store_id,
            "Recording:original-app:exact-id"
        );
        assert!(member.updates.borrow().as_ref().unwrap().playback.is_none());
        assert!(*status.borrow());
        desktop.shutdown().await;
        assert!(!*status.borrow());
        task.abort();
        Ok(())
    }
}
