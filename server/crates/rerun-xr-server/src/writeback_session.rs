//! Per-WebSocket robot controls. This state is intentionally outside transactional scene clones.
use crate::ClientSession;
use anyhow::{Context, Result, ensure};
use rerun_xr_adapters::{actor, control};
use serde_json::{Value, json};
use tokio::sync::{mpsc, watch};

pub(crate) struct Writeback {
    feedback_poll: std::time::Instant,
    navigation: Option<rerun_xr_adapters::navigation::NavigationFrame>,
    handle: actor::Handle,
    client: actor::Client,
    sequence: control::Sequence,
    normal: Option<(u64, tokio::task::JoinHandle<()>)>,
    stop: Option<(u64, tokio::task::JoinHandle<()>)>,
    generation: u64,
    tx: mpsc::Sender<Completion>,
    pub(crate) rx: mpsc::Receiver<Completion>,
    pub(crate) status: watch::Receiver<bool>,
}
pub(crate) struct Completion {
    generation: u64,
    stop: bool,
    frame: Value,
}
impl Writeback {
    pub(crate) fn new(
        handle: actor::Handle,
        navigation: Option<rerun_xr_adapters::navigation::NavigationFrame>,
    ) -> Result<Self> {
        let (tx, rx) = mpsc::channel(2);
        if let Some(mapping) = &navigation {
            mapping.validate()?;
        }
        Ok(Self {
            feedback_poll: std::time::Instant::now() - std::time::Duration::from_secs(1),
            navigation,
            client: handle.register()?,
            status: handle.subscribe(),
            handle,
            sequence: Default::default(),
            normal: None,
            stop: None,
            generation: 0,
            tx,
            rx,
        })
    }
    pub(crate) fn capability(&self) -> Value {
        if self.handle.connected() {
            json!({"available":true,"configured":true,"reason":null,"kinds":if self.navigation.is_some(){vec!["click","twist","stop","heartbeat"]}else{vec!["twist","stop","heartbeat"]},"target":"dimos","goal_feedback":self.feedback_capability()})
        } else {
            json!({"available":false,"configured":true,"reason":"DimOS transport disconnected","kinds":[],"target":"dimos","goal_feedback":self.feedback_capability()})
        }
    }
    fn feedback_capability(&self) -> Option<Value> {
        let n = self.navigation.as_ref()?;
        let feedback = n.feedback.as_ref()?;
        let mut value = serde_json::to_value(feedback).ok()?;
        value["store_id"] = json!(n.store_id);
        value["space_origin"] = json!(n.space_origin);
        value["frame_id"] = json!(n.frame_id);
        value["planner_from_origin"] = json!(n.planner_from_origin);
        Some(value)
    }
    pub(crate) fn feedback_policy(
        &mut self,
        session: &ClientSession,
    ) -> Result<(
        String,
        rerun_xr_adapters::navigation::NavigationFeedback,
        String,
    )> {
        ensure!(
            self.feedback_poll.elapsed() >= std::time::Duration::from_millis(200),
            "Goal pose observation limited to 5 Hz"
        );
        self.feedback_poll = std::time::Instant::now();
        let navigation = self
            .navigation
            .as_ref()
            .context("Navigation calibration unavailable")?;
        let feedback = navigation
            .feedback
            .as_ref()
            .context("Goal pose feedback not configured")?;
        ensure!(
            session.store.as_deref() == Some(navigation.store_id.as_str())
                && session.timeline == feedback.timeline,
            "Goal pose feedback source differs from configured exact recording/timeline"
        );
        Ok((
            navigation.store_id.clone(),
            feedback.clone(),
            navigation.frame_id.clone(),
        ))
    }
    /// Source switches revoke this client immediately; a different controller retains its lease.
    pub(crate) fn reset_source(&mut self) -> Result<()> {
        self.client.disconnect();
        if let Some((_, task)) = self.normal.take() {
            task.abort();
        }
        if let Some((_, task)) = self.stop.take() {
            task.abort();
        }
        self.generation = self
            .generation
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Writeback epoch exhausted"))?;
        self.client = self.handle.register()?;
        while self.rx.try_recv().is_ok() {}
        Ok(())
    }
    pub(crate) fn request(
        &mut self,
        session: &ClientSession,
        request: control::Request,
        timestamp_ms: u64,
    ) -> Result<()> {
        self.sequence.admit(&request)?;
        let prepared = request.prepare(timestamp_ms, |request_id, offer_id| {
            let hit = session.validated_selection_hit(request_id, offer_id)?;
            self.navigation
                .as_ref()
                .ok_or_else(|| {
                    anyhow::anyhow!("Click requires explicit host navigation calibration")
                })?
                .resolve(
                    session.store.as_deref().unwrap_or(""),
                    &hit.space_origin,
                    hit.pos,
                )
        })?;
        let stopping = prepared.kind == "stop";
        ensure!(
            if stopping {
                self.stop.is_none()
            } else {
                self.normal.is_none() && self.stop.is_none()
            },
            "Previous command delivery is pending"
        );
        if stopping {
            // Global Stop is intentional; invalidate every pre-stop queue stamp before spawning.
            self.handle.stop_all();
            self.generation = self
                .generation
                .checked_add(1)
                .ok_or_else(|| anyhow::anyhow!("Writeback epoch exhausted"))?;
        }
        let client = self.client.clone();
        let tx = self.tx.clone();
        let generation = self.generation;
        // Stamp admission now: a not-yet-polled task must never become new motion after Stop.
        let delivery = client.send(prepared.message);
        let task = tokio::spawn(async move {
            let result = delivery.await;
            let frame = json!({"type":"writeback","request_id":prepared.request_id,"kind":prepared.kind,"ok":result.is_ok(),"reason":result.err().map(|error|error.to_string())});
            let _ = tx
                .send(Completion {
                    generation,
                    stop: stopping,
                    frame,
                })
                .await;
        });
        if stopping {
            self.stop = Some((generation, task));
        } else {
            self.normal = Some((generation, task));
        }
        Ok(())
    }
    pub(crate) fn complete(&mut self, completion: Completion) -> Option<Value> {
        let slot = if completion.stop {
            &mut self.stop
        } else {
            &mut self.normal
        };
        if slot
            .as_ref()
            .is_some_and(|(generation, _)| *generation == completion.generation)
        {
            *slot = None;
        }
        let mut frame = completion.frame;
        if completion.generation != self.generation {
            frame["ok"] = json!(false);
            frame["reason"] = json!("Command invalidated by a newer Stop");
        }
        Some(frame)
    }
}
impl Drop for Writeback {
    fn drop(&mut self) {
        self.client.disconnect();
        if let Some((_, task)) = self.normal.take() {
            task.abort();
        }
        if let Some((_, task)) = self.stop.take() {
            task.abort();
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::selection_session::{Hit, Select};
    use futures::{SinkExt, StreamExt};
    use rerun_xr_ingest::StoreHub;
    use std::time::Duration;
    use tokio_tungstenite::tungstenite::Message;
    async fn received(rx: &mut mpsc::Receiver<Value>) -> Result<Value> {
        tokio::time::timeout(Duration::from_secs(2), rx.recv())
            .await?
            .ok_or_else(|| anyhow::anyhow!("DimOS mock closed"))
    }
    #[tokio::test]
    async fn original_validated_scene_hit_reaches_real_adapter_and_source_reset_revokes_clones()
    -> Result<()> {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
        let endpoint = format!("ws://{}/ws", listener.local_addr()?);
        let (tx, mut rx) = mpsc::channel(8);
        let mock = tokio::spawn(async move {
            let (tcp, _) = listener.accept().await.unwrap();
            let mut ws = tokio_tungstenite::accept_async(tcp).await.unwrap();
            while let Some(Ok(message)) = ws.next().await {
                match message {
                    Message::Text(text) => {
                        tx.send(serde_json::from_str(&text).unwrap()).await.unwrap();
                    }
                    Message::Ping(bytes) => {
                        ws.send(Message::Pong(bytes)).await.unwrap();
                    }
                    _ => {}
                }
            }
        });
        let adapter = actor::Adapter::connect(endpoint)?;
        let mut status = adapter.subscribe();
        tokio::time::timeout(Duration::from_secs(2), async {
            while !*status.borrow_and_update() {
                status.changed().await.unwrap();
            }
        })
        .await?;
        assert_eq!(received(&mut rx).await?["type"], "stop");
        let mut hub = StoreHub::default();
        for msg in rerun_xr_ingest::deterministic_fixture()? {
            hub.ingest(&msg)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let mut session = ClientSession::default();
        session.activate(&hub, store)?;
        session.selection_enabled = true;
        session.scene(&mut hub)?;
        let part = session
            .scene_parts
            .values()
            .into_iter()
            .find(|p| p["kind"] == "points")
            .unwrap();
        let offer = session.selection_offers.latest_id().unwrap();
        session.selection(
            &hub,
            Select {
                request_id: 71,
                offer_id: Some(offer),
                view_id: part["view_id"].as_u64().unwrap() as u32,
                entity_idx: part["entity_idx"].as_u64().unwrap() as u32,
                entity_path: part["params"]["entity_path"].as_str().unwrap().into(),
                space_origin: Some("/".into()),
                sample_time: session.time,
                hit: Some(Hit {
                    kind: "point".into(),
                    primitive_index: 0,
                    pose_index: 0,
                    blob_id: part["blob_ids"][0].as_u64().unwrap(),
                    pos: [10., 20., 31.],
                }),
                rate_class: None,
            },
        )?;
        let mut control = Writeback::new(
            adapter.handle(),
            Some(rerun_xr_adapters::navigation::NavigationFrame {
                feedback: None,
                store_id: session.store.clone().unwrap(),
                space_origin: "/".into(),
                frame_id: "world".into(),
                planner_from_origin: [
                    1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
                ],
            }),
        )?;
        control.request(
            &session,
            control::Request::Click {
                request_id: 1,
                selection_request_id: 71,
                offer_id: offer,
            },
            5000,
        )?;
        let click = received(&mut rx).await?;
        assert_eq!(click["type"], "click");
        assert_eq!(click["entity_path"], "world");
        assert_eq!(click["x"], 10.);
        assert_eq!(click["y"], 20.);
        assert_eq!(click["z"], 31.);
        let completion = control.rx.recv().await.unwrap();
        assert_eq!(control.complete(completion).unwrap()["ok"], true);
        assert!(
            control
                .request(
                    &session,
                    control::Request::Click {
                        request_id: 2,
                        selection_request_id: 72,
                        offer_id: offer
                    },
                    5000
                )
                .is_err()
        );
        // A queued explicit seek/view change has already invalidated the desired
        // credentials, although its old complete scene is still presented.
        let mut pending = session.clone();
        pending.selection_offers.clear();
        assert!(
            control
                .request(
                    &pending,
                    control::Request::Click {
                        request_id: 3,
                        selection_request_id: 71,
                        offer_id: offer
                    },
                    5000
                )
                .unwrap_err()
                .to_string()
                .contains("invalidated")
        );
        control.request(
            &session,
            control::Request::Twist {
                request_id: 4,
                linear: [0.1, 0., 0.],
                angular: [0.; 3],
            },
            5000,
        )?;
        assert_eq!(received(&mut rx).await?["type"], "twist");
        let completion = control.rx.recv().await.unwrap();
        assert_eq!(control.complete(completion).unwrap()["ok"], true);
        let retained = control.client.clone();
        control.reset_source()?;
        assert_eq!(received(&mut rx).await?["type"], "stop");
        assert!(
            retained
                .send(rerun_xr_adapters::dimos::Message::twist(
                    [1., 0., 0.],
                    [0.; 3]
                )?)
                .await
                .is_err()
        );
        // Both requests enter on the same owner turn; neither spawned delivery
        // task can run before the Stop synchronously revokes the older stamp.
        control.request(
            &session,
            control::Request::Twist {
                request_id: 5,
                linear: [0.5, 0., 0.],
                angular: [0.; 3],
            },
            5000,
        )?;
        control.request(&session, control::Request::Stop { request_id: 6 }, 5000)?;
        assert_eq!(received(&mut rx).await?["type"], "stop");
        let mut outcomes = std::collections::BTreeMap::new();
        for _ in 0..2 {
            let completion = tokio::time::timeout(Duration::from_secs(2), control.rx.recv())
                .await?
                .unwrap();
            let result = control.complete(completion).unwrap();
            outcomes.insert(
                result["request_id"].as_u64().unwrap(),
                result["ok"].as_bool().unwrap(),
            );
        }
        assert_eq!(outcomes.get(&5), Some(&false));
        assert_eq!(outcomes.get(&6), Some(&true));
        assert!(
            tokio::time::timeout(Duration::from_millis(100), rx.recv())
                .await
                .is_err()
        );
        drop(control);
        adapter.shutdown().await;
        mock.abort();
        Ok(())
    }
}
