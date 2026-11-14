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
fn state(revision: u64, authority: Option<Value>) -> Value {
    json!({"type":"interaction_state","epoch":"interaction-1","revision":revision,"mode":"manual","motion_busy":false,"authority":authority,"targets":[],"preview":null,"active_goal":null})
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
    let committed = |revision: u64, x: f64, y: f64, yaw: f64| {
        let mut snapshot = state(revision, None);
        snapshot["active_goal"] = json!({"pose":[x,y,0.,yaw],"path_poses":[],"ts":revision});
        snapshot["targets"] = json!([{"domain":"navigation","phase":"committed","position":[x,y,0.],"orientation":[0.,0.,(yaw/2.).sin(),(yaw/2.).cos()]}]);
        snapshot
    };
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
    owner
        .cancel()
        .await
        .unwrap_or_else(|e| panic!("{e:#}; backend {:?}", owner.snapshot()));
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
    // Owner Drop must send Stop even while another client remains connected;
    // upstream last-client handling therefore cannot make this test pass.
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
