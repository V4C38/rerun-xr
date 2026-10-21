//! Actual SDK → source extraction → prepared-scene selection/rate regressions.
use super::*;
use crate::selection_session::{Hit, Rate, Select};
fn fixture() -> Result<(StoreHub, ClientSession)> {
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
    let mut client = ClientSession::default();
    client.activate(&hub, store)?;
    client.selection_enabled = true;
    client.scene(&mut hub)?;
    Ok((hub, client))
}
fn picked(client: &ClientSession) -> Select {
    let part = client
        .scene_parts
        .values()
        .into_iter()
        .find(|p| p["kind"] == "points")
        .unwrap();
    Select {
        request_id: 71,
        offer_id: client.selection_offers.latest_id(),
        view_id: part["view_id"].as_u64().unwrap() as u32,
        entity_idx: part["entity_idx"].as_u64().unwrap() as u32,
        entity_path: part["params"]["entity_path"].as_str().unwrap().to_owned(),
        space_origin: Some("/".into()),
        sample_time: client.time,
        hit: Some(Hit {
            kind: "point".into(),
            primitive_index: 0,
            pose_index: 0,
            blob_id: part["blob_ids"][0].as_u64().unwrap(),
            pos: [10., 20., 31.],
        }),
        rate_class: None,
    }
}
#[test]
fn actual_selection_source_preview_and_origin_membership() -> Result<()> {
    let (hub, mut client) = fixture()?;
    let request = picked(&client);
    let ack = client.selection(&hub, request.clone())?;
    assert_eq!(ack["request_id"], 71);
    assert_eq!(
        ack["hit"]["index_semantics"],
        "delivered resource primitive; not an original source instance"
    );
    let components = ack["components"].as_array().unwrap();
    assert!(
        components
            .iter()
            .any(|row| row["component"].as_str().unwrap().contains("positions"))
    );
    let mut wrong = request.clone();
    wrong.space_origin = Some("/wrong".into());
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = request.clone();
    wrong.hit.as_mut().unwrap().blob_id = u64::MAX;
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = request.clone();
    wrong.hit.as_mut().unwrap().primitive_index = u32::MAX;
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = request.clone();
    wrong.hit.as_mut().unwrap().pose_index = 1;
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = request.clone();
    wrong.hit.as_mut().unwrap().pos[0] = f64::NAN;
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = request.clone();
    wrong.sample_time = i64::MIN;
    assert!(client.selection(&hub, wrong).is_err());
    client.subscribed.clear();
    assert!(client.selection(&hub, request).is_err());
    Ok(())
}
#[test]
fn entity_rates_are_class_bound_and_transactional() -> Result<()> {
    let (mut hub, mut client) = fixture()?;
    let request = picked(&client);
    let path = request.entity_path;
    let entity = request.entity_idx;
    let ack = client.source_rate(Rate {
        request_id: 1,
        entity_idx: entity,
        rate_class: "points".into(),
        hz: Some(17),
    })?;
    assert_eq!(ack["hz"], 17);
    assert_eq!(ack["effective_hz"], client.cap.min(17));
    client.scene(&mut hub)?;
    let previous = client.clone();
    let mut rejected = client.clone();
    assert!(
        rejected
            .source_rate(Rate {
                request_id: 2,
                entity_idx: entity,
                rate_class: "depth".into(),
                hz: Some(2)
            })
            .is_err()
    );
    assert_eq!(rejected.entity_rates, previous.entity_rates);
    assert!(
        client
            .source_rate(Rate {
                request_id: 3,
                entity_idx: entity,
                rate_class: "points".into(),
                hz: Some(0)
            })
            .is_err()
    );
    assert_eq!(client.entity_rates, previous.entity_rates);
    client.cap = 3;
    client.scene(&mut hub)?;
    assert_eq!(client.entity_rates.desired(&path, "points"), Some(17));
    assert_eq!(
        client.entity_rates.effective(&path, "points", client.cap),
        3
    );
    client.cap = 10;
    client.scene(&mut hub)?;
    assert_eq!(
        client.entity_rates.effective(&path, "points", client.cap),
        10
    );
    client.source_rate(Rate {
        request_id: 4,
        entity_idx: entity,
        rate_class: "points".into(),
        hz: None,
    })?;
    assert_eq!(client.entity_rates.desired(&path, "points"), None);
    // A source override does not weaken normal aggregate presence validation.
    let mut failed = client.clone();
    failed.entity_rates.set(&path, "points", Some(2))?;
    failed.budget(None, Some(json!({"max_points":1})))?;
    assert!(failed.scene(&mut hub).is_err());
    assert_eq!(client.entity_rates.desired(&path, "points"), None);
    Ok(())
}
#[test]
fn old_tile_local_indices_are_not_claimed_as_source_instances() -> Result<()> {
    let (mut hub, mut client) = fixture()?;
    client.time = 20;
    client.scene(&mut hub)?;
    let ack = client.selection(&hub, picked(&client))?;
    let component = ack["components"]
        .as_array()
        .unwrap()
        .iter()
        .find(|row| row["component"].as_str().unwrap().contains("positions"))
        .unwrap();
    assert_eq!(component["preview"], true);
    assert!(component["instance_index"].is_null());
    assert_eq!(
        component["value"].as_array().unwrap().len(),
        component["source_instances"].as_u64().unwrap().min(8) as usize
    );
    Ok(())
}
#[test]
fn malformed_controls_reject_unknown_fields_and_fractional_ids() {
    assert!(
        serde_json::from_value::<Select>(
            json!({"request_id":1.5,"view_id":0,"entity_idx":1,"entity_path":"/x","sample_time":0})
        )
        .is_err()
    );
    assert!(
        serde_json::from_value::<Rate>(
            json!({"request_id":1,"entity_idx":1,"rate_class":"points","hz":2,"cap_hz":2})
        )
        .is_err()
    );
}
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn public_websocket_selection_rate_ack_and_rejected_transaction_recovery() -> Result<()> {
    use futures::{SinkExt, StreamExt};
    use tokio_tungstenite::{connect_async, tungstenite::Message};
    let (mut hub, _) = fixture()?;
    // Use the same production authenticated upgrade/transport path as app clients.
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(std::mem::take(&mut hub))),
        auto_layout: false,
        live: None,
        token: Arc::new("selection-test-token-with-24-chars".into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
    let (mut socket, _) = connect_async(uri).await?;
    macro_rules! send {
        ($value:expr) => {
            socket
                .send(Message::Text(
                    (serde_json::to_string(&$value)? + "\n").into(),
                ))
                .await?
        };
    }
    macro_rules! receive {
        () => {{
            let value = tokio::time::timeout(Duration::from_secs(10), socket.next())
                .await?
                .context("selection reply absent")??;
            serde_json::from_str::<Value>(value.to_text()?)?
        }};
    }
    send!(
        json!({"type":"hello_request","protocol":PROTOCOL,"token":"selection-test-token-with-24-chars","ts_client":1,"extensions":["selection"]})
    );
    let initial = loop {
        let value = receive!();
        ensure!(value["type"] != "error", "{value}");
        if value["type"] == "scene" {
            break value;
        }
    };
    let entity = initial["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|e| e["kind"] == "points")
        .unwrap();
    let id = entity["entity_idx"].as_u64().unwrap();
    let path = entity["params"]["entity_path"].as_str().unwrap();
    let blob = entity["blob_ids"][0].as_u64().unwrap();
    send!(
        json!({"type":"select_request","request_id":71,"offer_id":initial["selection_offer"],"view_id":0,"entity_idx":id,"entity_path":path,"space_origin":"/","sample_time":0,"hit":{"kind":"point","primitive_index":0,"pose_index":0,"blob_id":blob,"pos":[10,20,31]}})
    );
    let ack = receive!();
    assert_eq!(ack["type"], "selection");
    assert_eq!(ack["request_id"], 71);
    assert_eq!(ack["resolved_space_origin"], "/");
    assert!(!ack["components"].as_array().unwrap().is_empty());
    loop {
        if receive!()["type"] == "scene" {
            break;
        }
    }
    send!(
        json!({"type":"rate_request","request_id":72,"entity_idx":id,"rate_class":"points","hz":1})
    );
    let ack = receive!();
    assert_eq!(ack["type"], "rate");
    assert_eq!(ack["effective_hz"], 1);
    let committed = loop {
        let value = receive!();
        if value["type"] == "scene" {
            break value;
        }
    };
    send!(
        json!({"type":"rate_request","request_id":73,"entity_idx":id,"rate_class":"points","hz":0})
    );
    let failed = receive!();
    assert_eq!(failed["type"], "error");
    assert_eq!(failed["code"], "rate_request_failed");
    assert_eq!(failed["request_id"], 73);
    send!(
        json!({"type":"select_request","request_id":74,"view_id":0,"entity_idx":id,"entity_path":path,"sample_time":0})
    );
    let recovered = receive!();
    assert_eq!(recovered["type"], "selection");
    assert_eq!(recovered["rate"]["hz"], 1);
    assert_eq!(
        committed["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["entity_idx"] == id)
            .unwrap()["params"]["entity_rate"]["hz"],
        1
    );
    task.abort();
    Ok(())
}
#[test]
fn captured_hit_survives_advancing_scene_and_retains_original_inspection_cursor() -> Result<()> {
    let (mut hub, mut client) = fixture()?;
    let original = picked(&client);
    let token = original.offer_id.unwrap();
    for frame in 1..=20 {
        client.time = frame;
        client.scene(&mut hub)?;
    }
    let ack = client.selection(&hub, original.clone())?;
    assert_eq!(ack["t"], 0);
    assert_eq!(ack["offer_id"], token);
    assert_eq!(client.time, 20, "selection must not pause or seek playback");
    let hit = client.validated_selection_hit(original.request_id, token)?;
    assert_eq!(hit.space_origin, "/");
    assert_eq!(hit.pos, [10., 20., 31.]);
    assert_eq!(hit.sample_time, 0);
    let position = ack["components"]
        .as_array()
        .unwrap()
        .iter()
        .find(|row| row["component"].as_str().unwrap().ends_with(":positions"))
        .unwrap();
    assert_eq!(
        position["source_instances"], 1,
        "inspection substituted current cursor rows"
    );
    // Explicit seek/subscription changes revoke both pending offers and accepted hits.
    client.selection_offers.clear();
    client.time = 0;
    client.scene(&mut hub)?;
    assert!(client.selection(&hub, original).is_err());
    assert!(
        client
            .validated_selection_hit(hit.request_id, token)
            .is_err()
    );
    Ok(())
}
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn public_playback_accepts_original_offer_and_idempotent_subscription_then_explicit_seek_revokes_it()
-> Result<()> {
    use futures::{SinkExt, StreamExt};
    use tokio_tungstenite::{connect_async, tungstenite::Message};
    let (hub, _) = fixture()?;
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: false,
        live: None,
        token: Arc::new("selection-test-token-with-24-chars".into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let uri = format!("ws://{}/ws", listener.local_addr()?);
    let task = tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
    let (mut socket, _) = connect_async(uri).await?;
    macro_rules! send {
        ($value:expr) => {
            socket
                .send(Message::Text(
                    (serde_json::to_string(&$value)? + "\n").into(),
                ))
                .await?
        };
    }
    macro_rules! receive {
        () => {{
            let value = tokio::time::timeout(Duration::from_secs(10), socket.next())
                .await?
                .context("playback selection reply absent")??;
            serde_json::from_str::<Value>(value.to_text()?)?
        }};
    }
    send!(
        json!({"type":"hello_request","protocol":PROTOCOL,"token":"selection-test-token-with-24-chars","ts_client":1,"extensions":["selection"]})
    );
    let first = loop {
        let value = receive!();
        ensure!(value["type"] != "error", "{value}");
        if value["type"] == "scene" {
            break value;
        }
    };
    let entity = first["entities"]
        .as_array()
        .unwrap()
        .iter()
        .find(|e| e["kind"] == "points")
        .unwrap();
    let token = first["selection_offer"].clone();
    let id = entity["entity_idx"].clone();
    let path = entity["params"]["entity_path"].clone();
    let blob = entity["blob_ids"][0].clone();
    send!(json!({"type":"time_request","mode":"playing"}));
    let advanced = loop {
        let value = receive!();
        ensure!(value["type"] != "error", "{value}");
        if value["type"] == "scene" && value["t"].as_i64().unwrap() >= 10 {
            break value;
        }
    };
    assert_ne!(advanced["selection_offer"], token);
    let hit = json!({"type":"select_request","request_id":201,"offer_id":token,"view_id":0,"entity_idx":id,"entity_path":path,"space_origin":"/","sample_time":0,"hit":{"kind":"point","primitive_index":0,"pose_index":0,"blob_id":blob,"pos":[10,20,31]}});
    send!(json!({"type":"subscribe_request","views":[0]}));
    loop {
        let value = receive!();
        ensure!(value["type"] != "error", "{value}");
        if value["type"] == "scene" {
            break;
        }
    }
    send!(hit.clone());
    let ack = loop {
        let value = receive!();
        ensure!(value["type"] != "error", "{value}");
        if value["type"] == "selection" {
            break value;
        }
    };
    assert_eq!(ack["t"], 0);
    assert_eq!(ack["offer_id"], token);
    let time = loop {
        let value = receive!();
        if value["type"] == "time" {
            break value;
        }
    };
    assert_eq!(
        time["mode"], "playing",
        "selection silently paused ongoing playback"
    );
    assert!(time["t"].as_i64().unwrap() >= 10);
    send!(json!({"type":"time_request","mode":"paused","t":20}));
    loop {
        let value = receive!();
        if value["type"] == "scene" && value["t"] == 20 {
            break;
        }
    }
    let mut invalid = hit;
    invalid["request_id"] = json!(202);
    send!(invalid);
    let rejected = loop {
        let value = receive!();
        if value["type"] == "error" {
            break value;
        }
    };
    assert_eq!(rejected["code"], "selection_request_failed");
    assert_eq!(rejected["request_id"], 202);
    task.abort();
    Ok(())
}
#[test]
fn captured_counts_validate_geometry_even_after_server_wire_history_eviction() -> Result<()> {
    let (hub, mut client) = fixture()?;
    let request = picked(&client);
    Arc::make_mut(&mut client.blobs).remove(&request.hit.as_ref().unwrap().blob_id);
    let accepted = client.selection(&hub, request.clone())?;
    assert_eq!(accepted["offer_id"], request.offer_id.unwrap());
    assert!(
        client
            .validated_selection_hit(request.request_id, request.offer_id.unwrap())
            .is_ok()
    );
    let mut wrong = request;
    wrong.hit.as_mut().unwrap().primitive_index = 1;
    assert!(client.selection(&hub, wrong).is_err());
    Ok(())
}

#[test]
fn sdk_skeleton_line_offer_selection_preview_and_source_rate() -> Result<()> {
    use re_sdk_types::{archetypes as a, encodings as e};
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("skeleton_picking_source").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "world",
        &a::AnnotationContext::new([e::ClassDescriptionMapElem {
            class_id: e::ClassId(7),
            class_description: e::ClassDescription {
                info: e::AnnotationInfo {
                    id: 7,
                    label: Some("body".into()),
                    color: Some(e::Rgba32(0xff0000ff)),
                },
                keypoint_annotations: vec![],
                keypoint_connections: vec![e::KeypointPair {
                    keypoint0: e::KeypointId(10),
                    keypoint1: e::KeypointId(11),
                }],
            },
        }]),
    )?;
    rec.log(
        "world/person",
        &a::Points3D::new([[-0.5, 0., 2.], [0.5, 0., 2.]])
            .with_class_ids([7])
            .with_keypoint_ids([10, 11]),
    )?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in storage.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|item| item.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession::default();
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 0;
    client.selection_enabled = true;
    client.scene(&mut hub)?;
    let part = client
        .scene_parts
        .values()
        .into_iter()
        .find(|part| part["kind"] == "skeleton")
        .context("SDK skeleton was not delivered")?;
    let id = part["blob_ids"][0].as_u64().unwrap();
    let entity = part["entity_idx"].as_u64().unwrap() as u32;
    let tile = rerun_xr_protocol::lines::LineTile::decode(&client.blobs[&id][24..])?;
    assert_eq!(tile.strips, [vec![[-0.5, 0., 2.], [0.5, 0., 2.]]]);
    assert_eq!(tile.colours, [[255, 0, 0, 255]]);
    assert!(tile.screen_space);
    assert_eq!(tile.radius, 1.5);
    let offer_id = client
        .selection_offers
        .latest_id()
        .context("Skeleton offer was omitted")?;
    let captured = client.selection_offers.get(offer_id)?;
    let captured = captured
        .parts
        .iter()
        .find(|part| part["kind"] == "skeleton")
        .context("Offered skeleton was omitted")?;
    assert_eq!(captured["pick_counts"][id.to_string()], 1);
    let selected = Select {
        request_id: 171,
        offer_id: Some(offer_id),
        view_id: 0,
        entity_idx: entity,
        entity_path: "/world/person".into(),
        space_origin: Some("/".into()),
        sample_time: 0,
        hit: Some(Hit {
            kind: "line".into(),
            primitive_index: 0,
            pose_index: 0,
            blob_id: id,
            pos: [0., 0., 2.],
        }),
        rate_class: Some("points".into()),
    };
    client.validate_selection_offer(&selected)?;
    let ack = client.selection(&hub, selected.clone())?;
    assert_eq!(
        ack["hit"]["index_semantics"],
        "delivered resource primitive; not an original source instance"
    );
    assert!(
        ack["components"]
            .as_array()
            .unwrap()
            .iter()
            .any(|value| value["component"].as_str().unwrap().contains("keypoint"))
    );
    assert_eq!(ack["rate_classes"], json!(["points"]));
    let accepted = client.validated_selection_hit(171, offer_id)?;
    assert_eq!(accepted.entity_path, "/world/person");
    assert_eq!(accepted.pos, [0., 0., 2.]);
    let rate = client.source_rate(Rate {
        request_id: 172,
        entity_idx: entity,
        rate_class: "points".into(),
        hz: Some(7),
    })?;
    assert_eq!(rate["hz"], 7);
    let mut wrong = selected.clone();
    wrong.hit.as_mut().unwrap().kind = "point".into();
    assert!(client.selection(&hub, wrong).is_err());
    let mut wrong = selected;
    wrong.hit.as_mut().unwrap().primitive_index = 10;
    assert!(client.selection(&hub, wrong).is_err());
    client.subscribed.clear();
    assert!(client.validated_selection_hit(171, offer_id).is_err());
    Ok(())
}
