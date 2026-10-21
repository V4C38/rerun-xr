//! Whole source activation boundaries, distinct from ordinary cursor delivery updates.
use super::*;
use crate::selection_session::{Hit, Select};
fn fixture() -> Result<(StoreHub, ClientSession)> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::deterministic_fixture()? {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession {
        multi_view: true,
        selection_enabled: true,
        ..Default::default()
    };
    client.activate(&hub, store)?;
    Ok((hub, client))
}
#[test]
fn same_store_reopen_fences_delivery_but_preserves_credential_serials() -> Result<()> {
    let (mut hub, desired) = fixture()?;
    let mut published = desired.clone();
    published.scene(&mut hub)?;
    published.scene(&mut hub)?;
    let old_offer = published
        .selection_offers
        .latest_id()
        .context("Missing old source offer")?;
    assert!(published.subscription_announced);
    assert!(!published.blobs.is_empty());
    assert!(!published.scene_parts.values().is_empty());
    let part = published
        .scene_parts
        .values()
        .into_iter()
        .find(|part| part["kind"] == "points")
        .unwrap();
    let mut candidate = desired;
    candidate.activate(&hub, published.store.clone().unwrap())?;
    assert_ne!(
        candidate.activation_generation,
        published.activation_generation
    );
    paging_session::inherit_delivery(&mut candidate, &published);
    assert!(!candidate.subscription_announced);
    assert!(candidate.scene_parts.values().is_empty());
    assert!(candidate.blobs.is_empty());
    assert!(candidate.selection_offers.latest_id().is_none());
    let frames = candidate.scene(&mut hub)?;
    assert!(frames.iter().any(|frame| frame["type"] == "subscription"));
    let current_offer = candidate
        .selection_offers
        .latest_id()
        .context("Missing reopened offer")?;
    assert!(
        current_offer > old_offer,
        "Activation must never recycle a captured credential ID"
    );
    let mut request = Select {
        request_id: 17,
        offer_id: Some(old_offer),
        view_id: part["view_id"].as_u64().unwrap() as u32,
        entity_idx: part["entity_idx"].as_u64().unwrap() as u32,
        entity_path: part["params"]["entity_path"].as_str().unwrap().into(),
        space_origin: Some("/".into()),
        sample_time: candidate.time,
        rate_class: None,
        hit: Some(Hit {
            kind: "point".into(),
            primitive_index: 0,
            pose_index: 0,
            blob_id: part["blob_ids"][0].as_u64().unwrap(),
            pos: [10., 20., 31.],
        }),
    };
    assert!(
        candidate.selection(&hub, request.clone()).is_err(),
        "Old offer crossed explicit reopen"
    );
    request.offer_id = Some(current_offer);
    assert!(
        candidate.selection(&hub, request).is_ok(),
        "Equivalent new source hit must remain valid"
    );
    Ok(())
}
#[test]
fn ordinary_cursor_inheritance_keeps_committed_resources_and_offers() -> Result<()> {
    let (mut hub, desired) = fixture()?;
    let mut published = desired.clone();
    published.scene(&mut hub)?;
    let mut candidate = desired;
    assert_eq!(
        candidate.activation_generation,
        published.activation_generation
    );
    paging_session::inherit_delivery(&mut candidate, &published);
    assert!(candidate.subscription_announced);
    assert!(Arc::ptr_eq(&candidate.blobs, &published.blobs));
    assert!(Arc::ptr_eq(&candidate.scene_parts, &published.scene_parts));
    assert_eq!(
        candidate.selection_offers.latest_id(),
        published.selection_offers.latest_id()
    );
    let frames = candidate.scene(&mut hub)?;
    assert!(!frames.iter().any(|frame| frame["type"] == "subscription"));
    Ok(())
}
#[test]
fn invalid_source_does_not_advance_activation_generation() -> Result<()> {
    let (hub, mut client) = fixture()?;
    let generation = client.activation_generation;
    assert!(
        client
            .activate(&hub, "Recording:not-present".into())
            .is_err()
    );
    assert_eq!(client.activation_generation, generation);
    Ok(())
}
#[test]
fn different_store_activation_seeds_serial_without_old_source_history() -> Result<()> {
    let (mut hub, desired) = fixture()?;
    let mut published = desired.clone();
    published.scene(&mut hub)?;
    published.scene(&mut hub)?;
    let old_offer = published
        .selection_offers
        .latest_id()
        .context("Missing old source offer")?;
    let (recording, memory) =
        re_sdk::RecordingStreamBuilder::new("second-source-activation-regression").memory()?;
    recording.set_log_time_enabled(false);
    recording.set_log_tick_enabled(false);
    recording.log_static(
        "/second/source",
        &re_sdk_types::archetypes::Points3D::new([[0., 0., 1.]]),
    )?;
    recording.flush_blocking()?;
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording && Some(&entry.store_id) != published.store.as_ref())
        .unwrap()
        .store_id;
    let mut candidate = desired;
    candidate.activate(&hub, store)?;
    assert_ne!(candidate.store, published.store);
    paging_session::inherit_delivery(&mut candidate, &published);
    assert!(candidate.selection_offers.latest_id().is_none());
    assert!(!candidate.subscription_announced);
    assert!(candidate.blobs.is_empty());
    assert!(candidate.scene_parts.values().is_empty());
    candidate.scene(&mut hub)?;
    assert!(candidate.selection_offers.latest_id().unwrap() > old_offer);
    Ok(())
}
