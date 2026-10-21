use super::*;
#[test]
fn bounded_selection_returns_original_typed_instance_and_clear() {
    let (rec, sink) = re_sdk::RecordingStreamBuilder::new("selection-inspection")
        .memory()
        .unwrap();
    rec.set_time_sequence("frame", 0);
    rec.log(
        "/points",
        &re_sdk_types::archetypes::Points3D::new([[1., 2., 3.], [4., 5., 6.]])
            .with_colors([0xff0000ff, 0x00ff00ff]),
    )
    .unwrap();
    rec.set_time_sequence("frame", 10);
    rec.log("/points", &re_sdk_types::archetypes::Clear::recursive())
        .unwrap();
    rec.flush_blocking().unwrap();
    let mut hub = StoreHub::default();
    for message in sink.take() {
        hub.ingest(&message).unwrap();
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|s| s.recording)
        .unwrap()
        .store_id;
    let selected = hub
        .selection_at(&store, "frame", 0, "/points", Some(1))
        .unwrap();
    let components = selected["components"].as_array().unwrap();
    let position = components
        .iter()
        .find(|c| c["component"].as_str().unwrap().ends_with(":positions"))
        .unwrap();
    assert_eq!(position["value"], json!([4., 5., 6.]));
    let cleared = hub
        .selection_at(&store, "frame", 10, "/points", Some(1))
        .unwrap();
    assert!(
        !cleared["components"]
            .as_array()
            .unwrap()
            .iter()
            .any(|c| c["component"].as_str().unwrap().ends_with(":positions"))
    );
    assert!(
        hub.selection_at(&store, "frame", 0, "/absent", None)
            .is_err()
    );
}

#[test]
fn oversized_arrow_values_become_bounded_reason_cards() -> Result<()> {
    let (rec, sink) = re_sdk::RecordingStreamBuilder::new("bounded-selection").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "/document",
        &re_sdk_types::archetypes::TextDocument::new("𐐷".repeat(20000)),
    )?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in sink.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let selection = hub.selection_at(&store, "frame", 0, "/document", None)?;
    let rows = selection["components"].as_array().unwrap();
    assert!(rows.iter().any(|row| {
        row["reason"]
            .as_str()
            .is_some_and(|reason| reason.contains("bounded JSON"))
    }));
    for row in rows {
        assert!(serde_json::to_vec(row)?.len() <= 8192);
    }
    assert!(serde_json::to_vec(rows)?.len() <= 65536);
    Ok(())
}
