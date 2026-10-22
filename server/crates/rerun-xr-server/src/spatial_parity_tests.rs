use super::*;
fn source() -> Result<(StoreHub, ClientSession)> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::axes::fixture()? {
        hub.ingest(&message)?;
    }
    let id = hub
        .catalog()
        .into_iter()
        .find(|v| v.recording)
        .context("recording")?
        .store_id;
    let mut client = ClientSession {
        wire_minor: 1,
        transform_axes: true,
        line_radii: true,
        entity_attachments: true,
        instance_poses: true,
        placement_updates: true,
        ..Default::default()
    };
    client.activate(&hub, id)?;
    client.timeline = "frame".into();
    Ok((hub, client))
}
fn axis_part(client: &ClientSession) -> Result<Value> {
    client
        .scene_parts
        .values()
        .into_iter()
        .find(|p| p["params"]["axes_draws"].is_array())
        .context("axes part")
}
#[test]
fn immutable_axes_mixed_lines_clear_reverse_and_legacy_card() -> Result<()> {
    let (mut hub, mut client) = source()?;
    let axis_id = client.entities["/axes"];
    let mut original = None;
    for t in [0, 6, 12, 24, 6, 0] {
        client.time = t;
        let messages = client.scene(&mut hub)?;
        if t == 12 {
            assert!(
                !client
                    .scene_parts
                    .values()
                    .iter()
                    .any(|p| p["entity_idx"] == axis_id && p["kind"] == "lines")
            );
            continue;
        }
        let parts = client.scene_parts.values();
        let axes = axis_part(&client)?;
        let draws = axes["params"]["axes_draws"].as_array().context("draws")?;
        assert_eq!(draws.len(), 1);
        let blob = draws[0]["blob_id"].as_u64().context("axis blob")?;
        let frame = &client.blobs[&blob];
        assert_eq!(
            Header::decode(frame)?.minor,
            0,
            "axes preserve legacy LINE bytes"
        );
        let tile = rerun_xr_protocol::lines::LineTile::decode_version(&frame[24..], 0)?;
        assert_eq!(tile.strips.len(), 3);
        assert_eq!(tile.strips[0][1][0], if t == 24 { -2. } else { 1. });
        assert_eq!(
            draws[0]["presentation"]["axis_frames"][0]["root_from_axes"][9],
            if t == 6 { 4. } else { 1. }
        );
        assert_eq!(
            draws[0]["presentation"]["axis_frames"][0]["frame"],
            "tf#/axes"
        );
        if t != 24 {
            if let Some(before) = original {
                assert_eq!(blob, before);
            } else {
                original = Some(blob);
            }
        }
        let ordinary = parts
            .iter()
            .filter(|p| {
                p["entity_idx"] == axis_id
                    && p["kind"] == "lines"
                    && p["params"]["axes_draws"].is_null()
            })
            .count();
        assert_eq!(ordinary, usize::from(t != 24));
        assert!(messages.iter().any(|m| m["type"] == "scene"));
    }
    let current = client.scene_parts.values();
    let resources = client.blobs.clone();
    let mut hidden = client.clone();
    hidden.visible = false;
    assert!(hidden.scene(&mut hub)?.iter().all(|v| v["type"] != "scene"));
    assert_eq!(hidden.scene_parts.values(), current);
    assert_eq!(hidden.blobs, resources);
    let mut legacy = client.clone();
    legacy.transform_axes = false;
    legacy.scene(&mut hub)?;
    assert!(legacy.scene_parts.values().iter().any(|p| {
        p["entity_idx"] == axis_id
            && p["kind"] == "unsupported"
            && p["params"]["reason"]
                .as_str()
                .unwrap_or("")
                .contains("transform_axes")
    }));
    assert!(
        legacy
            .scene_parts
            .values()
            .iter()
            .any(|p| p["entity_idx"] == axis_id && p["kind"] == "lines")
    );
    Ok(())
}
#[test]
fn coalesced_line_metadata_binds_only_axis_blob() -> Result<()> {
    let (mut hub, mut client) = source()?;
    client.time = 0;
    let scene = client
        .scene(&mut hub)?
        .into_iter()
        .find(|p| p["type"] == "scene")
        .context("scene")?;
    let row = scene["entities"]
        .as_array()
        .context("entities")?
        .iter()
        .find(|p| p["entity_idx"] == client.entities["/axes"])
        .context("axis entity")?;
    let lines = if row["kind"] == "lines" {
        row
    } else {
        row["attachments"]
            .as_array()
            .context("attachments")?
            .iter()
            .find(|p| p["kind"] == "lines")
            .context("line attachment")?
    };
    let blobs = lines["blob_ids"].as_array().context("blobs")?;
    assert_eq!(blobs.len(), 2);
    assert_eq!(
        lines["params"]["axes_draws"]
            .as_array()
            .context("draws")?
            .len(),
        1
    );
    let axis = lines["params"]["axes_draws"][0]["blob_id"]
        .as_u64()
        .unwrap();
    let plain = blobs
        .iter()
        .find(|id| id.as_u64() != Some(axis))
        .unwrap()
        .as_u64()
        .unwrap();
    let frame = &client.blobs[&plain];
    let header = Header::decode(frame)?;
    let tile = rerun_xr_protocol::lines::LineTile::decode_version(&frame[24..], header.minor)?;
    assert_eq!(tile.strips, vec![vec![[-1., 0., 0.], [0., -1., 0.]]]);
    assert_eq!(tile.colours, vec![[100, 200, 50, 255]]);
    assert_eq!(tile.radius, 0.05);
    Ok(())
}
#[test]
fn retained_axes_follow_current_transform_without_geometry_reencoding() -> Result<()> {
    let (mut hub, mut client) = source()?;
    client.time = 0;
    client.cap = 1;
    client.scene(&mut hub)?;
    let old = axis_part(&client)?;
    let old_blob = old["params"]["axes_draws"][0]["blob_id"].as_u64().unwrap();
    let store = client.store.as_ref().context("active store")?.clone();
    let paths = client.entities.keys().cloned().collect::<Vec<_>>();
    let mut resources = client.blobs.as_ref().clone();
    let refresh = hub.with_transform_clock(&store, "frame", 6, 30, |hub| {
        let poses = pose_session::prepare(&client, hub, true, &paths, &mut resources)?;
        retained_placements::refresh(
            hub,
            &store,
            "frame",
            6,
            std::slice::from_ref(&old),
            None,
            &poses,
            &resources,
        )
    })?;
    assert!(refresh.invalid.is_empty(), "{:?}", refresh.invalid);
    assert_eq!(refresh.parts.len(), 1);
    let current = &refresh.parts[0];
    assert_eq!(current["params"]["sample_t"], 0);
    assert_eq!(current["params"]["transform_time"], 6);
    assert_eq!(current["params"]["axes_draws"][0]["blob_id"], old_blob);
    assert_eq!(
        current["params"]["axes_draws"][0]["presentation"]["axis_frames"][0]["root_from_axes"][9],
        4.
    );
    assert_eq!(
        refresh
            .blobs
            .get(&old_blob)
            .unwrap_or(&client.blobs[&old_blob]),
        &client.blobs[&old_blob]
    );
    Ok(())
}
#[test]
fn axis_instance_admission_failure_retains_valid_candidate() -> Result<()> {
    let (mut hub, mut client) = source()?;
    client.time = 0;
    client.scene(&mut hub)?;
    let before = client.scene_parts.values();
    let resources = client.blobs.clone();
    let mut rejected = client.clone();
    rejected.instance_budget = 1;
    assert!(
        rejected.scene(&mut hub).is_err(),
        "axes and solid sources cannot both meet a one-instance budget"
    );
    assert_eq!(client.scene_parts.values(), before);
    assert_eq!(client.blobs, resources);
    Ok(())
}
#[test]
fn retained_legacy_axis_diagnostic_does_not_gain_undelivered_frames() -> Result<()> {
    let (mut hub, mut client) = source()?;
    client.transform_axes = false;
    client.time = 0;
    client.scene(&mut hub)?;
    let source = client
        .scene_parts
        .values()
        .into_iter()
        .filter(|part| part["entity_idx"] == client.entities["/axes"])
        .collect::<Vec<_>>();
    assert!(source.iter().any(|part| part["kind"] == "unsupported"));
    let store = client.store.as_ref().unwrap().clone();
    let paths = client.entities.keys().cloned().collect::<Vec<_>>();
    let mut blobs = client.blobs.as_ref().clone();
    let refreshed = hub.with_transform_clock(&store, "frame", 6, 30, |hub| {
        let poses = pose_session::prepare(&client, hub, true, &paths, &mut blobs)?;
        retained_placements::refresh(hub, &store, "frame", 6, &source, None, &poses, &blobs)
    })?;
    assert!(refreshed.invalid.is_empty(), "{:?}", refreshed.invalid);
    let diagnostic = refreshed
        .parts
        .iter()
        .find(|part| part["kind"] == "unsupported")
        .context("retained diagnostic")?;
    assert!(diagnostic["params"].get("axes_draws").is_none());
    assert!(diagnostic["params"]["primitive_counts"].is_null());
    assert!(
        diagnostic["params"]["reason"]
            .as_str()
            .unwrap()
            .contains("transform_axes")
    );
    Ok(())
}
