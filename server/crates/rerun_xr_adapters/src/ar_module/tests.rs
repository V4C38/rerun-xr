use super::*;
use futures::{SinkExt, StreamExt};
use serde_json::json;
use tokio::net::TcpListener;
use tokio_tungstenite::tungstenite::Message;

struct Harness {
    client: Client,
    incoming: mpsc::UnboundedReceiver<(String, Value)>,
    outgoing: mpsc::UnboundedSender<(String, Vec<Value>)>,
    task: tokio::task::JoinHandle<()>,
}
impl Drop for Harness {
    fn drop(&mut self) {
        self.task.abort();
    }
}
impl Harness {
    async fn start() -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let url = format!("ws://{}/ws", listener.local_addr().unwrap());
        let (incoming, events) = mpsc::unbounded_channel();
        let (outgoing, mut responses) = mpsc::unbounded_channel::<(String, Vec<Value>)>();
        let task = tokio::spawn(async move {
            let (tcp, _) = listener.accept().await.unwrap();
            let mut control = tokio_tungstenite::accept_async(tcp).await.unwrap();
            let text = control.next().await.unwrap().unwrap().into_text().unwrap();
            let hello: Value = serde_json::from_str(&text).unwrap();
            assert_eq!(hello["protocol_version"], 2);
            let body = json!({"type":"hello","protocol_version":2,"client_id":"test-controller","odom_reference_id":"odom-1","bulk_epoch":"assets-1","bulk_url":"/bulk","bulk_token":"a".repeat(64),"resume_token":"b".repeat(64),"time_sync":{"ts_client":hello["ts_client"],"ts_server":hello["ts_client"]},"robot":{"display_name":"Go2","body_bounds_m":[0.7,0.5,0.55],"footprint_m":[0.7,0.5],"base_height_m":0.33,"odom_scale_correction_factor":1.25},"localization":{"providers":["fiducial_marker"]},"capabilities":{"lidar":{"available":true},"navigation":{"available":true,"nav_goal":{"available":true,"preview":false},"nav_joystick":{"available":true}},"localization":{"available":true},"estop":{"available":true},"agent":{"available":false},"manipulation":{"available":false},"object_detection":{"available":false}}});
            control
                .send(Message::Text(
                    (body.to_string() + "\n" + &state(1, None).to_string() + "\n").into(),
                ))
                .await
                .unwrap();
            let (tcp, _) = listener.accept().await.unwrap();
            let mut bulk = tokio_tungstenite::accept_async(tcp).await.unwrap();
            let pair: Value =
                serde_json::from_str(&bulk.next().await.unwrap().unwrap().into_text().unwrap())
                    .unwrap();
            assert_eq!(pair["client_id"], "test-controller");
            assert_eq!(pair["token"], "a".repeat(64));
            bulk.send(Message::Text(
                "{\"type\":\"bulk_hello\",\"protocol_version\":2,\"epoch\":\"assets-1\"}\n".into(),
            ))
            .await
            .unwrap();
            loop {
                tokio::select! {
                    frame=control.next()=> {
                        let Some(Ok(Message::Text(text)))=frame else {break;};
                        for line in text.lines(){if incoming.send(("control".into(),serde_json::from_str(line).unwrap())).is_err(){return;}}
                    },
                    frame=bulk.next()=> {
                        let Some(Ok(frame))=frame else {break;};
                        match frame {
                            Message::Text(text)=>for line in text.lines(){if incoming.send(("bulk".into(),serde_json::from_str(line).unwrap())).is_err(){return;}},
                            Message::Pong(_)=>{let _=incoming.send(("bulk".into(),json!({"type":"test_pong"})));},
                            Message::Close(_)=>break,
                            _=>{},
                        }
                    },
                    reply=responses.recv()=> {
                        let Some((lane,records))=reply else {return;};
                        let socket=if lane=="bulk"{&mut bulk}else{&mut control};
                        if records.len()==1 && records[0]["type"]=="test_ping" {if socket.send(Message::Ping(vec![1,2,3].into())).await.is_err(){return;}continue;}
                        let text=records.iter().map(|r|r.to_string()+"\n").collect::<String>();
                        if socket.send(Message::Text(text.into())).await.is_err(){return;}
                    },
                }
            }
        });
        let client = Client::connect(&url, "headset-1").await.unwrap();
        Self {
            client,
            incoming: events,
            outgoing,
            task,
        }
    }
    async fn message(&mut self, kind: &str, action: Option<&str>) -> Value {
        tokio::time::timeout(Duration::from_secs(3), async {
            loop {
                let (_, body) = self.incoming.recv().await.unwrap();
                if body["type"] == kind && action.is_none_or(|a| body["action"] == a) {
                    return body;
                }
            }
        })
        .await
        .unwrap()
    }
    fn reply(&self, request: &Value, revision: u64, lease: Option<&str>) {
        let mut result = json!({"type":"interaction_result","request_id":request["request_id"],"epoch":"interaction-1","revision":revision,"status":"accepted","code":"ok"});
        if let Some(lease) = lease {
            result["lease_id"] = json!(lease);
        }
        self.outgoing
            .send(("control".into(), vec![result]))
            .unwrap();
    }
    async fn ready_candidate(&mut self, id: &str) -> Value {
        let client = self.client.clone();
        let candidate = id.to_owned();
        let task = tokio::spawn(async move {
            client
                .candidate(
                    &candidate,
                    "right-hand",
                    [1., 2., 0., 0.5],
                    7,
                    Duration::from_secs(10),
                )
                .await
        });
        let acquire = self.message("interaction_request", Some("acquire")).await;
        self.reply(&acquire, 2, Some("lease-1"));
        let release = self.message("interaction_request", Some("release")).await;
        assert_eq!(release["sequence"], 1);
        assert_eq!(release["position"], json!([1., 2., 0.]));
        self.reply(&release, 3, Some("lease-1"));
        task.await.unwrap().unwrap();
        acquire
    }
}
async fn wait_snapshot(client: &Client, predicate: impl Fn(&Snapshot) -> bool) -> Snapshot {
    let mut status = client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            let snapshot = status.borrow().clone();
            assert!(snapshot.connected, "{:?}", snapshot.failure);
            if predicate(&snapshot) {
                return snapshot;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap()
}

fn state(revision: u64, authority: Option<Value>) -> Value {
    json!({"type":"interaction_state","epoch":"interaction-1","revision":revision,"mode":"manual","motion_busy":false,"authority":authority,"targets":[],"preview":null,"active_goal":null})
}

fn committed(revision: u64, x: f64, y: f64, yaw: f64) -> Value {
    let mut snapshot = state(revision, None);
    snapshot["active_goal"] = json!({"pose":[x,y,0.,yaw],"path_poses":[],"ts":revision});
    snapshot["targets"] = json!([{"domain":"navigation","phase":"committed","position":[x,y,0.],"orientation":[0.,0.,(yaw/2.).sin(),(yaw/2.).cos()]}]);
    snapshot
}

#[test]
fn authoritative_goal_timestamps_keep_exact_python_float_identity() {
    for text in [
        "1794754791.9680698",
        "1794754791.9680696",
        "1794754791.9680693",
    ] {
        let expected: f64 = text.parse().unwrap();
        let value: Value = serde_json::from_str(text).unwrap();
        assert_eq!(value.as_f64().unwrap().to_bits(), expected.to_bits());
        let encoded = serde_json::to_string(&value).unwrap();
        assert_eq!(
            encoded.parse::<f64>().unwrap().to_bits(),
            expected.to_bits()
        );
    }
}

#[tokio::test]
async fn plans_without_motion_and_confirms_exactly_once_with_original_pose() {
    let mut h = Harness::start().await;
    h.ready_candidate("destination-1").await;
    assert!(h.client.confirm("destination-1", 8).await.is_err());
    let client = h.client.clone();
    let confirm = tokio::spawn(async move { client.confirm("destination-1", 7).await });
    let request = h.message("interaction_request", Some("confirm")).await;
    assert_eq!(request["lease_id"], "lease-1");
    assert_eq!(request["sequence"], 2);
    assert_eq!(request["position"], json!([1., 2., 0.]));
    h.reply(&request, 4, None);
    confirm.await.unwrap().unwrap();

    // An own route update advances shared revision without superseding execution.
    h.outgoing
        .send((
            "control".into(),
            vec![committed(4, 1., 2., 0.5), committed(5, 1., 2., 0.5)],
        ))
        .unwrap();
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().confirmed_goal.is_some() {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert_eq!(
        h.client.snapshot().confirmed_goal.unwrap()["pose"],
        json!([1., 2., 0., 0.5])
    );
    assert_eq!(h.client.snapshot().confirmed_goal_revision, 4);
    assert!(!h.client.snapshot().confirmed_target_superseded);
    // Foreign supersession and a restored identical target arrive in one batch.
    // The transient takeover must remain visible to a slower host poller.
    h.outgoing
        .send((
            "control".into(),
            vec![committed(6, -1., -2., 0.), committed(7, 1., 2., 0.5)],
        ))
        .unwrap();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().confirmed_target_superseded {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert_eq!(
        h.client.snapshot().last_active_goal.unwrap()["pose"],
        json!([1., 2., 0., 0.5])
    );
    assert_eq!(h.client.snapshot().confirmed_goal_revision, 4);
    assert!(h.client.confirm("destination-1", 7).await.is_err());
    assert!(
        h.client
            .candidate(
                "destination-1",
                "right-hand",
                [1., 2., 0., 0.],
                7,
                Duration::from_secs(1)
            )
            .await
            .is_err()
    );
    let client = h.client.clone();
    let stop = tokio::spawn(async move { client.stop().await });
    h.message("estop_request", None).await;
    stop.await.unwrap().unwrap();
}

#[tokio::test]
async fn upstream_navigation_cancellation_retires_owned_execution_without_estop() {
    let mut h = Harness::start().await;
    h.ready_candidate("cancelled-goal").await;
    let client = h.client.clone();
    let confirm = tokio::spawn(async move { client.confirm("cancelled-goal", 7).await });
    let request = h.message("interaction_request", Some("confirm")).await;
    h.reply(&request, 4, None);
    confirm.await.unwrap().unwrap();
    h.outgoing
        .send((
            "control".into(),
            vec![
                committed(4, 1., 2., 0.5),
                json!({"type":"state","nav":{"state":"idle","outcome":null}}),
            ],
        ))
        .unwrap();
    wait_snapshot(&h.client, |s| {
        s.confirmed_goal.is_some() && s.nav_sequence > 0
    })
    .await;
    assert!(
        h.client.snapshot().owns_motion,
        "Idle alone cannot retire an active goal"
    );
    // Goal retirement alone is not a measured stop. Require a subsequent
    // navigation update, as emitted by the current production controller.
    h.outgoing
        .send(("control".into(), vec![state(5, None)]))
        .unwrap();
    wait_snapshot(&h.client, |s| {
        s.interaction.as_ref().is_some_and(|i| i["revision"] == 5)
    })
    .await;
    assert!(h.client.snapshot().owns_motion);
    h.outgoing
        .send((
            "control".into(),
            vec![json!({"type":"state","nav":{"state":"idle","outcome":null}})],
        ))
        .unwrap();
    let retired = wait_snapshot(&h.client, |s| !s.owns_motion).await;
    assert!(retired.confirmed_target_superseded);
    assert!(
        retired.safety.is_none(),
        "Cancellation must not invent an E-stop latch"
    );
    h.client.retire_owned().await.unwrap();
    h.client.shutdown().await.unwrap();
    while let Ok(Some((_, message))) =
        tokio::time::timeout(Duration::from_millis(100), h.incoming.recv()).await
    {
        assert_ne!(message["type"], "estop_request");
        assert_ne!(message["type"], "resume_operation_request");
        assert_ne!(message["action"], "confirm");
    }
}

#[tokio::test]
#[ignore = "requires RERUN_XR_TEST_ARMODULE from an isolated current ARModule fixture"]
async fn current_armodule_navigation_cancellation_contract() {
    let url = std::env::var("RERUN_XR_TEST_ARMODULE").unwrap();
    assert!(url.starts_with("ws://127.0.0.1:"));
    let owner = Client::connect(&url, "XR cancellation contract")
        .await
        .unwrap();
    wait_snapshot(&owner, |s| s.interaction.is_some()).await;
    owner
        .candidate(
            "cancel-contract",
            "gaze",
            [1., 2., 0., 0.5],
            1,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    owner.confirm("cancel-contract", 1).await.unwrap();
    let active = wait_snapshot(&owner, |s| {
        s.confirmed_goal.is_some()
            && s.owns_motion
            && s.nav
                .as_ref()
                .is_some_and(|nav| nav["state"] == "following_path")
    })
    .await;
    let (mut observer, _) = tokio_tungstenite::connect_async(&url).await.unwrap();
    observer
        .send(Message::Text(
            json!({"type":"hello_request","protocol_version":2,"ts_client":1.})
                .to_string()
                .into(),
        ))
        .await
        .unwrap();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            let text = observer.next().await.unwrap().unwrap().into_text().unwrap();
            if text
                .lines()
                .any(|line| serde_json::from_str::<Value>(line).unwrap()["type"] == "hello")
            {
                break;
            }
        }
    })
    .await
    .unwrap();
    observer
        .send(Message::Text(
            json!({"type":"interaction_request","request_id":"peer-cancel",
        "action":"cancel_navigation","epoch":active.interaction.as_ref().unwrap()["epoch"],
        "goal_ts":active.interaction.as_ref().unwrap()["active_goal"]["ts"]})
            .to_string()
            .into(),
        ))
        .await
        .unwrap();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            let text = observer.next().await.unwrap().unwrap().into_text().unwrap();
            for line in text.lines() {
                let result: Value = serde_json::from_str(line).unwrap();
                if result["type"] == "interaction_result" && result["request_id"] == "peer-cancel" {
                    assert_eq!(result["status"], "accepted", "{result}");
                    return;
                }
            }
        }
    })
    .await
    .unwrap();
    let retired = wait_snapshot(&owner, |s| !s.owns_motion && s.confirmed_target_superseded).await;
    assert_eq!(retired.nav.unwrap()["state"], "idle");
    assert!(retired.safety.is_some_and(|safety| !safety.stopped));
    owner.shutdown().await.unwrap();
    observer.close(None).await.unwrap();
}

#[tokio::test]
async fn cancel_before_grant_retires_late_lease_without_releasing_a_goal() {
    let mut h = Harness::start().await;
    let client = h.client.clone();
    let candidate = tokio::spawn(async move {
        client
            .candidate("late", "gaze", [0.; 4], 1, Duration::from_secs(3))
            .await
    });
    let acquisition = h.message("interaction_request", Some("acquire")).await;
    h.client.cancel().await.unwrap();
    assert!(candidate.await.unwrap().is_err());
    let cancelled = h
        .message("interaction_request", Some("cancel_acquire"))
        .await;
    assert_eq!(cancelled["acquisition_id"], acquisition["acquisition_id"]);
    h.reply(&acquisition, 2, Some("late-lease"));
    let cancel = h.message("interaction_request", Some("cancel")).await;
    assert_eq!(cancel["lease_id"], "late-lease");
    assert!(h.client.confirm("late", 1).await.is_err());
}

#[tokio::test]
async fn renews_released_planning_lease_and_expiry_cancels_without_execution() {
    let mut h = Harness::start().await;
    let client = h.client.clone();
    let candidate = tokio::spawn(async move {
        client
            .candidate("expires", "gaze", [0.; 4], 1, Duration::from_millis(450))
            .await
    });
    let acquisition = h.message("interaction_request", Some("acquire")).await;
    h.reply(&acquisition, 2, Some("lease-1"));
    let release = h.message("interaction_request", Some("release")).await;
    h.reply(&release, 3, Some("lease-1"));
    candidate.await.unwrap().unwrap();
    let renew = h.message("interaction_request", Some("renew")).await;
    assert_eq!(renew["lease_id"], "lease-1");
    // Successful renews intentionally have no result in production.
    let cancel = h.message("interaction_request", Some("cancel")).await;
    assert_eq!(cancel["lease_id"], "lease-1");
    assert!(h.client.confirm("expires", 1).await.is_err());
}

#[tokio::test]
async fn assembles_advertised_bulk_route_and_ignores_old_revisions() {
    let mut h = Harness::start().await;
    let reference = json!({"epoch":"assets-1","id":"route:active_goal","revision":"abc"});
    let mut interaction = state(4, None);
    interaction["active_goal"] =
        json!({"type":"nav_goal","pose":[2.,3.,0.,0.],"ts":2.,"route_ref":reference});
    h.outgoing
        .send(("control".into(), vec![interaction]))
        .unwrap();
    let get = h.message("bulk_get", None).await;
    assert_eq!(get["kind"], "route");
    let record = |part, points| json!({"type":"bulk_record","kind":"route","epoch":"assets-1","id":"route:active_goal","revision":"abc","part":part,"parts":2,"data":{"points":points}});
    h.outgoing
        .send((
            "bulk".into(),
            vec![
                record(0, json!([[0., 0., 0., 0.]])),
                record(0, json!([[0., 0., 0., 0.]])),
                record(1, json!([[2., 3., 0., 0.]])),
                record(0, json!([[0., 0., 0., 0.]])),
                record(1, json!([[2., 3., 0., 0.]])),
            ],
        ))
        .unwrap();
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().interaction.as_ref().is_some_and(|s| {
                s["active_goal"]["path_poses"]
                    .as_array()
                    .is_some_and(|p| p.len() == 2)
            }) {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    h.outgoing
        .send(("control".into(), vec![state(3, None)]))
        .unwrap();
    // The ordered stream barrier confirms the stale snapshot was processed.
    h.ready_candidate("after-route").await;
    assert_eq!(h.client.snapshot().interaction.unwrap()["revision"], 4);
}

#[tokio::test]
async fn automatic_bulk_prefix_precedes_control_reference_without_losing_parts() {
    let mut h = Harness::start().await;
    let reference = json!({"epoch":"assets-1","id":"route:preview","revision":"early"});
    let part = |n, points| json!({"type":"bulk_record","kind":"route","epoch":"assets-1","id":"route:preview","revision":"early","part":n,"parts":2,"data":{"points":points}});
    h.outgoing
        .send(("bulk".into(), vec![part(0, json!([[0., 0., 0., 0.]]))]))
        .unwrap();
    h.outgoing
        .send(("bulk".into(), vec![json!({"type":"test_ping"})]))
        .unwrap();
    // Pong fences actual parsing of the preceding bulk frame, independently of
    // control-lane ordering and executor timing.
    h.message("test_pong", None).await;
    let mut control = state(4, None);
    control["preview"] = json!({"pose":[1.,2.,0.,0.],"route_ref":reference});
    h.outgoing.send(("control".into(), vec![control])).unwrap();
    h.message("bulk_get", None).await;
    h.outgoing
        .send((
            "bulk".into(),
            vec![
                part(1, json!([[1., 2., 0., 0.]])),
                part(0, json!([[0., 0., 0., 0.]])),
                part(1, json!([[1., 2., 0., 0.]])),
            ],
        ))
        .unwrap();
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            assert!(status.borrow().connected, "{:?}", status.borrow().failure);
            if status.borrow().interaction.as_ref().is_some_and(|s| {
                s["preview"]["path_poses"]
                    .as_array()
                    .is_some_and(|v| v.len() == 2)
            }) {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    h.ready_candidate("still-live-after-early-and-repeated-bulk")
        .await;
}

#[tokio::test]
async fn lost_control_never_reconnects_or_replays_and_rejects_bad_destinations() {
    let h = Harness::start().await;
    assert!(
        h.client
            .candidate(
                "invalid",
                "gaze",
                [f64::NAN, 0., 0., 0.],
                1,
                Duration::from_secs(1)
            )
            .await
            .is_err()
    );
    let client = h.client.clone();
    let mut status = client.subscribe();
    h.task.abort();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if !status.borrow().connected {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    let error = client.confirm("anything", 1).await.unwrap_err();
    let failure = error
        .downcast_ref::<Failure>()
        .expect("Closed actor retains typed cause");
    assert!(matches!(failure.code, FailureCode::ActorClosed));
    assert!(!failure.message.is_empty() && failure.message.len() <= 512);
}

/// Run through upstream_contract.py against the unchanged upstream production server,
/// authority controller and ARModule callbacks. Only native robot ports are simulated.
#[tokio::test]
#[ignore = "requires RERUN_XR_TEST_ARMODULE from upstream_contract.py"]
async fn unchanged_armodule_contract() {
    let url = std::env::var("RERUN_XR_TEST_ARMODULE").expect("Run upstream_contract.py");
    let owner = Client::connect(&url, "owner").await.unwrap();
    let observer = Client::connect(&url, "competitor").await.unwrap();
    assert_ne!(
        owner.snapshot().hello.unwrap().client_id,
        observer.snapshot().hello.unwrap().client_id
    );
    for client in [&owner, &observer] {
        let mut status = client.subscribe();
        tokio::time::timeout(Duration::from_secs(2), async {
            loop {
                if status.borrow().interaction.is_some() {
                    break;
                }
                status.changed().await.unwrap();
            }
        })
        .await
        .unwrap();
    }
    owner
        .candidate(
            "cancel-first",
            "gaze",
            [1., 2., 0., 0.],
            7,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    assert!(
        observer
            .candidate(
                "blocked",
                "gaze",
                [3., 4., 0., 0.],
                8,
                Duration::from_secs(3)
            )
            .await
            .is_err()
    );
    // Hold the released lease beyond its 500ms duration; renewals have no ACKs.
    tokio::time::sleep(Duration::from_millis(650)).await;
    let owner_id = owner.snapshot().hello.unwrap().client_id;
    owner
        .retire_owned()
        .await
        .unwrap_or_else(|e| panic!("{e:#}; backend {:?}", owner.snapshot()));
    wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    assert_eq!(owner.snapshot().hello.unwrap().client_id, owner_id);
    // Retiring a released planning draft frees authority without closing either
    // client or executing the discarded destination.
    observer
        .candidate(
            "after-owner-draft-retirement",
            "gaze",
            [3., 4., 0., 0.],
            8,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    observer.retire_owned().await.unwrap();
    wait_snapshot(&observer, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    owner
        .candidate(
            "execute-once",
            "gaze",
            [1., 2., 0., 0.5],
            7,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    owner.confirm("execute-once", 7).await.unwrap();
    assert_eq!(
        owner.snapshot().last_confirmation.unwrap()["status"],
        "accepted"
    );
    assert!(owner.confirm("execute-once", 7).await.is_err());
    let mut status = owner.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().confirmed_goal.is_some() {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    wait_snapshot(&owner, |s| {
        s.nav
            .as_ref()
            .is_some_and(|nav| nav["state"] == "following_path")
    })
    .await;
    // Base navigation does not set interaction.motion_busy (that flag is arm
    // state). A second client can therefore hold a planning lease while this
    // already-confirmed native path continues. Retiring that draft must only
    // cancel its lease, never stop the first client's motion.
    observer
        .candidate(
            "draft-beside-active-owner",
            "gaze",
            [3., 4., 0., 0.],
            8,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    wait_snapshot(&owner, |s| {
        s.interaction.as_ref().is_some_and(|v| {
            v["authority"]["client_id"] == observer.snapshot().hello.as_ref().unwrap().client_id
        })
    })
    .await;
    assert!(!observer.snapshot().owns_motion);
    observer.retire_owned().await.unwrap();
    wait_snapshot(&observer, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    let retained = wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    assert_eq!(
        retained.interaction.as_ref().unwrap()["active_goal"]["pose"],
        json!([1., 2., 0., 0.5])
    );
    assert_eq!(retained.nav.as_ref().unwrap()["state"], "following_path");
    // A passive source/view reset must leave the owner's accepted motion intact,
    // keep the observer's connection, and never turn into a global Stop.
    let observer_id = observer.snapshot().hello.unwrap().client_id;
    observer.retire_owned().await.unwrap();
    assert!(observer.snapshot().connected);
    assert_eq!(observer.snapshot().hello.unwrap().client_id, observer_id);
    // The host calls shutdown on observer teardown; this must share Drop's ownership
    // guard instead of issuing a global estop that interrupts the owner's path.
    let passive_shutdown = Client::connect(&url, "passive explicit shutdown")
        .await
        .unwrap();
    wait_snapshot(&passive_shutdown, |s| s.interaction.is_some()).await;
    passive_shutdown
        .candidate(
            "draft-at-passive-shutdown",
            "gaze",
            [5., 6., 0., 0.],
            9,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    let passive_id = passive_shutdown.snapshot().hello.unwrap().client_id;
    wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"]["client_id"] == passive_id)
    })
    .await;
    assert!(!passive_shutdown.snapshot().owns_motion);
    passive_shutdown.shutdown().await.unwrap();
    drop(passive_shutdown);
    wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    // Legacy last-handle Drop with a released planning draft follows the same
    // ownership rule as explicit teardown and never promotes a draft to motion.
    let passive_drop = Client::connect(&url, "passive draft Drop").await.unwrap();
    wait_snapshot(&passive_drop, |s| s.interaction.is_some()).await;
    passive_drop
        .candidate(
            "draft-at-passive-drop",
            "gaze",
            [7., 8., 0., 0.],
            10,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    let passive_id = passive_drop.snapshot().hello.unwrap().client_id;
    wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"]["client_id"] == passive_id)
    })
    .await;
    assert!(!passive_drop.snapshot().owns_motion);
    drop(passive_drop);
    let retained = wait_snapshot(&owner, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["authority"].is_null())
    })
    .await;
    assert_eq!(
        retained.interaction.as_ref().unwrap()["active_goal"]["pose"],
        json!([1., 2., 0., 0.5])
    );
    assert_eq!(retained.nav.as_ref().unwrap()["state"], "following_path");
    // Passive observer loss must not stop another controller's accepted motion.
    drop(observer);
    tokio::time::sleep(Duration::from_millis(1200)).await;
    assert!(
        owner
            .snapshot()
            .interaction
            .as_ref()
            .is_some_and(|s| !s["active_goal"].is_null())
    );
    let observer = Client::connect(&url, "remaining observer").await.unwrap();
    let mut status = observer.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().interaction.is_some() {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    // Owned source/view reset does stop motion, but keeps this exact connection
    // available for a fresh bounded draft and a new explicit confirmation.
    owner.retire_owned().await.unwrap();
    assert!(owner.snapshot().connected);
    assert_eq!(owner.snapshot().hello.unwrap().client_id, owner_id);
    wait_snapshot(&observer, |s| {
        s.interaction
            .as_ref()
            .is_some_and(|v| v["active_goal"].is_null())
    })
    .await;
    if owner.snapshot().safety.is_some() {
        let stopped = wait_snapshot(&owner, |snapshot| {
            snapshot
                .safety
                .as_ref()
                .is_some_and(|safety| safety.stopped && safety.can_resume)
        })
        .await;
        let epoch = stopped.interaction.as_ref().unwrap()["epoch"]
            .as_str()
            .unwrap()
            .to_owned();
        let stop_id = stopped.safety.as_ref().unwrap().stop_id.clone().unwrap();
        // The fixture operator explicitly authorizes a fresh mission after Stop;
        // this is never part of candidate creation or reconnection behavior.
        assert!(
            owner
                .candidate(
                    "blocked-while-latched",
                    "gaze",
                    [1., 2., 0., 0.],
                    7,
                    Duration::from_secs(1)
                )
                .await
                .is_err()
        );
        owner.resume(&epoch, &stop_id).await.unwrap();
    }
    owner
        .candidate(
            "after-owned-motion-retirement",
            "gaze",
            [1., 2., 0., 0.5],
            7,
            Duration::from_secs(3),
        )
        .await
        .unwrap();
    owner
        .confirm("after-owned-motion-retirement", 7)
        .await
        .unwrap();
    wait_snapshot(&owner, |s| s.confirmed_goal.is_some() && s.owns_motion).await;
    // Explicit owner shutdown (the host's teardown path) must stop its own path even
    // while another observer remains, independently of native last-client handling.
    assert!(owner.snapshot().owns_motion);
    let shutdown_started = std::time::Instant::now();
    owner.shutdown().await.unwrap();
    assert!(
        shutdown_started.elapsed() < Duration::from_millis(200),
        "Owned shutdown hit the250ms ownership barrier timeout instead of reading the real snapshot"
    );
    drop(owner);
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status
                .borrow()
                .interaction
                .as_ref()
                .is_some_and(|s| s["active_goal"].is_null())
            {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    observer.shutdown().await.unwrap();
}

#[tokio::test]
async fn explicit_passive_shutdown_never_sends_global_stop_for_shared_goal() {
    let mut h = Harness::start().await;
    h.outgoing
        .send(("control".into(), vec![committed(4, 9., 8., 0.)]))
        .unwrap();
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status
                .borrow()
                .interaction
                .as_ref()
                .is_some_and(|s| s["revision"] == 4)
            {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert!(!h.client.snapshot().owns_motion);
    h.client.shutdown().await.unwrap();
    tokio::time::timeout(Duration::from_secs(2), async {
        while let Some((_, record)) = h.incoming.recv().await {
            assert_ne!(
                record["type"], "estop_request",
                "Passive shutdown stopped shared foreign motion"
            );
        }
    })
    .await
    .unwrap();
}

#[tokio::test]
async fn shutdown_snapshot_barrier_consumes_queued_foreign_supersession_before_stop() {
    let mut h = Harness::start().await;
    h.ready_candidate("owner").await;
    let client = h.client.clone();
    let confirm = tokio::spawn(async move { client.confirm("owner", 7).await });
    let request = h.message("interaction_request", Some("confirm")).await;
    h.reply(&request, 4, None);
    confirm.await.unwrap().unwrap();
    h.outgoing
        .send(("control".into(), vec![committed(4, 1., 2., 0.5)]))
        .unwrap();
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().confirmed_goal.is_some() {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert!(h.client.snapshot().owns_motion);
    let client = h.client.clone();
    let shutdown = tokio::spawn(async move { client.shutdown().await });
    let barrier = h.message("interaction_request", Some("snapshot")).await;
    let response = json!({"type":"interaction_result","request_id":barrier["request_id"],"epoch":"interaction-1","revision":5,"status":"accepted","code":"snapshot"});
    // The actor was still the owner before shutdown. Its server barrier now
    // supplies the later foreign target in the same control batch, before the
    // decision ACK; the actual upstream contract exercises ACK-before-state.
    h.outgoing
        .send(("control".into(), vec![committed(5, 9., 8., 0.), response]))
        .unwrap();
    shutdown.await.unwrap().unwrap();
    assert!(!h.client.snapshot().owns_motion);
    tokio::time::timeout(Duration::from_secs(2), async {
        while let Some((_, record)) = h.incoming.recv().await {
            assert_ne!(
                record["type"], "estop_request",
                "Queued foreign goal was stopped by stale teardown ownership"
            );
        }
    })
    .await
    .unwrap();
}

#[tokio::test]
async fn abandoned_unacknowledged_confirmation_never_stops_later_foreign_commit() {
    let mut h = Harness::start().await;
    h.ready_candidate("unacknowledged-owner").await;
    let client = h.client.clone();
    let confirmation = tokio::spawn(async move { client.confirm("unacknowledged-owner", 7).await });
    // The native command may have been delivered, but its own result is absent.
    // Later ordered foreign execution must retire that uncertainty before the
    // caller disappears or the confirmation watchdog runs.
    h.message("interaction_request", Some("confirm")).await;
    let mut status = h.client.subscribe();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if status.borrow().owns_motion {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    h.outgoing
        .send(("control".into(), vec![committed(5, 9., 8., 0.)]))
        .unwrap();
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            let snapshot = status.borrow().clone();
            if !snapshot.owns_motion
                && snapshot
                    .interaction
                    .as_ref()
                    .is_some_and(|s| s["revision"] == 5)
            {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    confirmation.abort();
    assert!(confirmation.await.unwrap_err().is_cancelled());
    tokio::time::timeout(Duration::from_secs(2), async {
        loop {
            if !status.borrow().connected {
                break;
            }
            status.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert!(!h.client.snapshot().owns_motion);
    tokio::time::timeout(Duration::from_secs(2), async {
        while let Some((_, record)) = h.incoming.recv().await {
            assert_ne!(
                record["type"], "estop_request",
                "A missing old confirm result stopped the newer foreign goal"
            );
        }
    })
    .await
    .unwrap();
}

fn safety_state(stopped: bool, can_resume: bool, stop_id: Option<&str>) -> Value {
    let mut safety = json!({"stopped":stopped,"can_resume":can_resume});
    if let Some(id) = stop_id {
        safety["stop_id"] = json!(id);
    }
    json!({"type":"state","nav":{"state":"idle","outcome":null},"safety":safety})
}
async fn safety_harness() -> Harness {
    let mut harness = Harness::start().await;
    let initial = harness
        .message("interaction_request", Some("snapshot"))
        .await;
    harness.reply(&initial, 1, None);
    harness.message("state_request", None).await;
    harness
        .outgoing
        .send((
            "control".into(),
            vec![safety_state(true, true, Some("stop-a"))],
        ))
        .unwrap();
    wait_snapshot(&harness.client, |snapshot| {
        snapshot
            .safety
            .as_ref()
            .is_some_and(|safety| safety.stopped)
    })
    .await;
    harness
}
async fn resume_probe(harness: &mut Harness, fresh: Value) {
    let request = harness
        .message("interaction_request", Some("snapshot"))
        .await;
    harness.reply(&request, 1, None);
    harness.message("state_request", None).await;
    harness
        .outgoing
        .send(("control".into(), vec![state(1, None), fresh]))
        .unwrap();
}
async fn no_resume_or_goal(harness: &mut Harness) {
    let result = tokio::time::timeout(Duration::from_millis(120), async {
        while let Some((_, record)) = harness.incoming.recv().await {
            assert_ne!(
                record["type"], "resume_operation_request",
                "An invalid/stale action emitted Resume"
            );
            assert_ne!(
                record["action"], "confirm",
                "Resume replayed a navigation goal"
            );
            assert_ne!(
                record["action"], "acquire",
                "A latched operation acquired planning authority"
            );
        }
    })
    .await;
    assert!(result.is_err());
}
#[tokio::test]
async fn explicit_resume_requires_fresh_canonical_unlatch_and_never_replays_navigation() {
    let mut harness = safety_harness().await;
    assert!(
        harness
            .client
            .candidate(
                "latched",
                "gaze",
                [1., 2., 0., 0.],
                1,
                Duration::from_secs(1)
            )
            .await
            .is_err()
    );
    no_resume_or_goal(&mut harness).await;
    let client = harness.client.clone();
    let resume = tokio::spawn(async move { client.resume("interaction-1", "stop-a").await });
    resume_probe(&mut harness, safety_state(true, true, Some("stop-a"))).await;
    let wire = harness.message("resume_operation_request", None).await;
    assert_eq!(
        wire,
        json!({"type":"resume_operation_request","epoch":"interaction-1","stop_id":"stop-a"})
    );
    assert!(
        !resume.is_finished(),
        "Transport delivery was mistaken for canonical Resume success"
    );
    harness
        .outgoing
        .send((
            "control".into(),
            vec![safety_state(true, false, Some("stop-a"))],
        ))
        .unwrap();
    tokio::task::yield_now().await;
    assert!(!resume.is_finished());
    harness
        .outgoing
        .send(("control".into(), vec![safety_state(false, false, None)]))
        .unwrap();
    resume.await.unwrap().unwrap();
    assert!(!harness.client.snapshot().safety.unwrap().stopped);
    no_resume_or_goal(&mut harness).await;
}
#[tokio::test]
async fn fresh_safety_probe_and_new_stop_supersede_stale_resume_without_retry() {
    let mut harness = safety_harness().await;
    assert!(harness.client.resume("old-epoch", "stop-a").await.is_err());
    assert!(
        harness
            .client
            .resume("interaction-1", "old-stop")
            .await
            .is_err()
    );
    let client = harness.client.clone();
    let denied = tokio::spawn(async move { client.resume("interaction-1", "stop-a").await });
    resume_probe(&mut harness, safety_state(true, false, Some("stop-a"))).await;
    assert!(denied.await.unwrap().is_err());
    no_resume_or_goal(&mut harness).await;
    harness
        .outgoing
        .send((
            "control".into(),
            vec![safety_state(true, true, Some("stop-a"))],
        ))
        .unwrap();
    wait_snapshot(&harness.client, |snapshot| {
        snapshot
            .safety
            .as_ref()
            .is_some_and(|safety| safety.can_resume)
    })
    .await;
    let client = harness.client.clone();
    let resume = tokio::spawn(async move { client.resume("interaction-1", "stop-a").await });
    resume_probe(&mut harness, safety_state(true, true, Some("stop-a"))).await;
    harness.message("resume_operation_request", None).await;
    harness
        .outgoing
        .send((
            "control".into(),
            vec![
                safety_state(true, true, Some("stop-b")),
                safety_state(false, false, None),
            ],
        ))
        .unwrap();
    assert!(
        resume.await.unwrap().is_err(),
        "A later unlatch hid the intervening newer Stop"
    );
    no_resume_or_goal(&mut harness).await;
}
#[tokio::test]
async fn source_retirement_during_fresh_resume_probe_prevents_late_delivery() {
    use std::sync::atomic::{AtomicBool, Ordering};
    let mut harness = safety_harness().await;
    let valid = Arc::new(AtomicBool::new(true));
    let guard = valid.clone();
    let client = harness.client.clone();
    let resume = tokio::spawn(async move {
        client
            .resume_guarded(
                "interaction-1",
                "stop-a",
                Arc::new(move || guard.load(Ordering::Acquire)),
            )
            .await
    });
    let request = harness
        .message("interaction_request", Some("snapshot"))
        .await;
    valid.store(false, Ordering::Release);
    harness.reply(&request, 1, None);
    harness
        .outgoing
        .send((
            "control".into(),
            vec![safety_state(true, true, Some("stop-a"))],
        ))
        .unwrap();
    assert!(resume.await.unwrap().is_err());
    no_resume_or_goal(&mut harness).await;
}
#[tokio::test]
async fn failed_guarded_resume_delivery_discards_control_socket_without_later_flush() {
    use std::sync::atomic::{AtomicUsize, Ordering};
    let mut harness = safety_harness().await;
    let checks = Arc::new(AtomicUsize::new(usize::MAX));
    let guard = checks.clone();
    let client = harness.client.clone();
    let resume = tokio::spawn(async move {
        client
            .resume_guarded(
                "interaction-1",
                "stop-a",
                Arc::new(move || {
                    guard
                        .fetch_update(Ordering::AcqRel, Ordering::Acquire, |left| {
                            Some(left.saturating_sub(1))
                        })
                        .unwrap()
                        > 1
                }),
            )
            .await
    });
    let request = harness
        .message("interaction_request", Some("snapshot"))
        .await;
    harness.reply(&request, 1, None);
    harness.message("state_request", None).await;
    harness
        .outgoing
        .send(("control".into(), vec![state(2, None)]))
        .unwrap();
    wait_snapshot(&harness.client, |snapshot| {
        snapshot
            .interaction
            .as_ref()
            .is_some_and(|s| s["revision"] == 2)
    })
    .await;
    // The next canonical safety record passes admission, then its socket poll
    // observes retirement. Even this conservative delivery-error case must close
    // the TCP connection, rather than leave a Sink buffer for a later heartbeat.
    checks.store(2, Ordering::Release);
    harness
        .outgoing
        .send((
            "control".into(),
            vec![safety_state(true, true, Some("stop-a"))],
        ))
        .unwrap();
    let error = resume.await.unwrap().unwrap_err().to_string();
    assert!(error.contains("delivery uncertain"), "{error}");
    let mut snapshots = harness.client.subscribe();
    tokio::time::timeout(Duration::from_secs(1), async {
        while snapshots.borrow().connected {
            snapshots.changed().await.unwrap();
        }
    })
    .await
    .unwrap();
    assert!(
        harness
            .client
            .snapshot()
            .error
            .unwrap()
            .contains("control socket discarded")
    );
    tokio::time::timeout(Duration::from_secs(1), async {
        while let Some((_, record)) = harness.incoming.recv().await {
            assert_ne!(
                record["type"], "resume_operation_request",
                "Retired Resume was flushed after delivery failed"
            );
            assert_ne!(
                record["type"], "estop_request",
                "Uncertain Resume emitted an unrelated Stop"
            );
        }
    })
    .await
    .expect("The poisoned control socket must close, not remain available for another write");
}

#[tokio::test]
async fn explicit_stop_preempts_resume_confirmation_and_legacy_backend_has_no_resume() {
    let mut harness = safety_harness().await;
    let client = harness.client.clone();
    let resume = tokio::spawn(async move { client.resume("interaction-1", "stop-a").await });
    resume_probe(&mut harness, safety_state(true, true, Some("stop-a"))).await;
    harness.message("resume_operation_request", None).await;
    let client = harness.client.clone();
    let stop = tokio::spawn(async move { client.stop().await });
    harness.message("estop_request", None).await;
    stop.await.unwrap().unwrap();
    assert!(resume.await.unwrap().is_err());
    no_resume_or_goal(&mut harness).await;
    let mut legacy = Harness::start().await;
    assert!(
        legacy
            .client
            .resume("interaction-1", "stop-a")
            .await
            .is_err()
    );
    no_resume_or_goal(&mut legacy).await;
}

#[tokio::test]
async fn canonical_latch_release_does_not_restore_pre_stop_motion_ownership() {
    let mut harness = Harness::start().await;
    harness.ready_candidate("pre-stop-goal").await;
    let client = harness.client.clone();
    let confirm = tokio::spawn(async move { client.confirm("pre-stop-goal", 7).await });
    let request = harness
        .message("interaction_request", Some("confirm"))
        .await;
    harness.reply(&request, 4, None);
    confirm.await.unwrap().unwrap();
    harness
        .outgoing
        .send(("control".into(), vec![committed(4, 1., 2., 0.5)]))
        .unwrap();
    wait_snapshot(&harness.client, |snapshot| snapshot.owns_motion).await;
    harness
        .outgoing
        .send((
            "control".into(),
            vec![
                state(5, None),
                safety_state(true, false, Some("stop-a")),
                safety_state(false, false, None),
            ],
        ))
        .unwrap();
    wait_snapshot(&harness.client, |snapshot| {
        snapshot
            .safety
            .as_ref()
            .is_some_and(|safety| !safety.stopped)
            && !snapshot.owns_motion
    })
    .await;
    assert!(harness.client.confirm("pre-stop-goal", 7).await.is_err());
    no_resume_or_goal(&mut harness).await;
}
#[test]
fn canonical_safety_schema_rejects_invalid_latch_and_stop_identity_combinations() {
    for value in [
        json!({"stopped":true,"can_resume":true}),
        json!({"stopped":false,"can_resume":true}),
        json!({"stopped":false,"can_resume":false,"stop_id":"stale"}),
        json!({"stopped":true,"can_resume":false,"stop_id":" "}),
    ] {
        let safety: SafetyState = serde_json::from_value(value).unwrap();
        assert!(safety.validate().is_err());
    }
    let safety: SafetyState =
        serde_json::from_value(json!({"stopped":true,"can_resume":false,"stop_id":"canonical"}))
            .unwrap();
    safety.validate().unwrap();
}
