use super::*;
use crate::selection_session::{Rate, Select};
#[test]
fn transform_only_ancestor_inspection_and_rate_ack_keep_original_source_membership() -> Result<()> {
    use re_sdk_types::archetypes as a;
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("transform_only_selection_owner").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "world/line_without_poses",
        &a::LineStrips3D::new([vec![[0., 0., 2.], [1., 0., 2.]]]),
    )?;
    rec.set_time_sequence("frame", 0);
    rec.log("world/points", &a::Points3D::new([[1., 0., 2.]]))?;
    rec.set_time_sequence("frame", 15);
    rec.log("world/points", &a::Points3D::new([[1000., 0., 2.]]))?;
    for frame in 0..30 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "world",
            &a::Transform3D::from_translation([frame as f32, 0., 0.]),
        )?;
    }
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in storage.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession::default();
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    client.time = 19;
    client.cap = 1;
    client.transform_cap = 3;
    client.wire_minor = 1;
    client.instance_poses = true;
    client.placement_updates = true;
    client.selection_enabled = true;
    client.scene(&mut hub)?;
    let owner = client.entities["/world"];
    let parts = client.scene_parts.values();
    assert!(
        !parts.iter().any(|part| part["entity_idx"] == owner),
        "Fixture must have a genuinely nonrenderable ancestor"
    );
    let leaf = parts.iter().find(|part| part["kind"] == "points").unwrap();
    assert_eq!(leaf["params"]["root_from_geometry"][9], 10.);
    let request = Select {
        request_id: 700,
        offer_id: None,
        view_id: 0,
        entity_idx: owner,
        entity_path: "/world".into(),
        space_origin: Some("/".into()),
        sample_time: 19,
        hit: None,
        rate_class: Some("transforms".into()),
    };
    assert_eq!(client.selection_query_time(&request)?, 10);
    let selected = client.selection(&hub, request.clone())?;
    assert_eq!(selected["component_query_time"], 10);
    assert_eq!(selected["t"], 19);
    let translation = selected["components"]
        .as_array()
        .unwrap()
        .iter()
        .find(|row| row["component"].as_str().unwrap().contains("translation"))
        .unwrap();
    assert_eq!(translation["value"], json!([10., 0., 0.]));
    assert_eq!(selected["entity_idx"], owner);
    assert_eq!(selected["entity_path"], "/world");
    assert_eq!(selected["rate_classes"], json!(["transforms"]));
    assert!(
        selected["components"]
            .as_array()
            .unwrap()
            .iter()
            .any(|row| row["component"].as_str().unwrap().contains("translation"))
    );
    let ack = client.source_rate(Rate {
        request_id: 701,
        entity_idx: owner,
        rate_class: "transforms".into(),
        hz: Some(1),
    })?;
    assert_eq!(ack["entity_idx"], owner);
    assert_eq!(ack["effective_hz"], 1);
    client.scene(&mut hub)?;
    let after = client.scene_parts.values();
    let leaf = after.iter().find(|part| part["kind"] == "points").unwrap();
    assert_eq!(leaf["params"]["root_from_geometry"][9], 0.);
    assert_eq!(leaf["params"]["sample_time"], 0);
    assert_eq!(client.selection_query_time(&request)?, 0);
    let selected = client.selection(&hub, request.clone())?;
    assert_eq!(selected["component_query_time"], 0);
    assert_eq!(selected["entity_idx"], owner);
    assert_eq!(selected["rate"]["hz"], 1);
    assert!(
        client
            .source_rate(Rate {
                request_id: 702,
                entity_idx: owner,
                rate_class: "points".into(),
                hz: Some(1)
            })
            .is_err()
    );
    client.subscribed.clear();
    assert!(client.selection(&hub, request).is_err());
    assert!(
        client
            .source_rate(Rate {
                request_id: 703,
                entity_idx: owner,
                rate_class: "transforms".into(),
                hz: Some(1)
            })
            .is_err()
    );
    Ok(())
}
