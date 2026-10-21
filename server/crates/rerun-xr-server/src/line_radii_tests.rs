use super::*;
use crate::selection_session::{Hit, Select};
#[test]
fn line_radii_arrow_scene_caps_and_captured_delivered_instance_selection() -> Result<()> {
    let mut hub = StoreHub::default();
    for msg in rerun_xr_ingest::line_radii::fixture()? {
        hub.ingest(&msg)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|v| v.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession::default();
    client.activate(&hub, store)?;
    client.wire_minor = 1;
    client.line_radii = true;
    client.arrow_radii = true;
    client.instance_picking = true;
    client.selection_enabled = true;
    client.entity_attachments = true;
    client.instance_poses = true;
    let line_id = client.entities["/world/lines/mixed"];
    let arrow_id = client.entities["/world/arrows/mixed"];
    let mut repeated = None;
    for t in [15, 0, 5, 10, 15, 5, 15] {
        client.time = t;
        client.scene(&mut hub)?;
        let parts = client.scene_parts.values();
        if t == 10 {
            assert!(
                !parts
                    .iter()
                    .any(|p| p["entity_idx"] == line_id || p["entity_idx"] == arrow_id)
            );
            continue;
        }
        let line = parts
            .iter()
            .find(|p| p["entity_idx"] == line_id && p["kind"] == "lines")
            .context("line scene")?;
        let blob = line["blob_ids"][0].as_u64().unwrap();
        let bytes = &client.blobs[&blob];
        assert_eq!(Header::decode(bytes)?.minor, 1);
        let tile = rerun_xr_protocol::lines::LineTile::decode_version(&bytes[24..], 1)?;
        let factor = if t == 0 {
            1.
        } else if t == 5 {
            2.
        } else {
            3.
        };
        assert_eq!(
            tile.radii,
            Some(rerun_xr_protocol::lines::LineRadii::Strips(vec![
                0.03 * factor,
                -6. * factor
            ]))
        );
        if t == 15 {
            if let Some(before) = repeated {
                assert_eq!(before, blob);
            }
            repeated = Some(blob);
        }
        let arrows = parts
            .iter()
            .find(|p| p["entity_idx"] == arrow_id && p["kind"] == "instances")
            .context("arrow scene")?;
        let mut counts = Vec::new();
        for id in arrows["blob_ids"].as_array().unwrap() {
            let frame = &client.blobs[&id.as_u64().unwrap()];
            let header = Header::decode(frame)?;
            let instance =
                rerun_xr_protocol::instances::Instances::decode_minor(&frame[24..], header.minor)?;
            counts.push((instance.screen_space, instance.instances.len()));
        }
        assert_eq!(counts, vec![(false, 1), (false, 1), (true, 2), (true, 2)]);
    }
    let parts = client.scene_parts.values();
    let arrows = parts
        .iter()
        .find(|p| p["entity_idx"] == arrow_id && p["kind"] == "instances")
        .unwrap();
    let blob = arrows["blob_ids"][2].as_u64().unwrap();
    let request = Select {
        request_id: 88,
        offer_id: client.selection_offers.latest_id(),
        view_id: 0,
        entity_idx: arrow_id,
        entity_path: "/world/arrows/mixed".into(),
        space_origin: Some("/".into()),
        sample_time: 15,
        hit: Some(Hit {
            kind: "instance".into(),
            primitive_index: 1,
            pose_index: 0,
            blob_id: blob,
            pos: [11., 20., 32.],
        }),
        rate_class: None,
    };
    let ack = client.selection(&hub, request.clone())?;
    assert_eq!(
        ack["hit"]["index_semantics"],
        "delivered resource primitive; not an original source instance"
    );
    let mut wrong = request.clone();
    wrong.hit.as_mut().unwrap().primitive_index = 2;
    assert!(client.selection(&hub, wrong).is_err());
    client.instance_picking = false;
    assert!(client.selection(&hub, request).is_err());
    client.instance_picking = true;
    let mut reduced = client.clone();
    reduced.instance_budget = 3;
    assert!(reduced.scene(&mut hub).is_err());
    assert_eq!(client.instance_budget, 32768);
    let mut legacy = client.clone();
    legacy.wire_minor = 0;
    legacy.line_radii = false;
    legacy.instance_picking = false;
    legacy.instance_poses = false;
    legacy.scene(&mut hub)?;
    let parts = legacy.scene_parts.values();
    assert!(parts.iter().any(|p| {
        p["entity_idx"] == line_id
            && p["kind"] == "unsupported"
            && p["params"]["reason"]
                .as_str()
                .unwrap_or("")
                .contains("line_radii")
    }));
    let arrows = parts
        .iter()
        .find(|p| p["entity_idx"] == arrow_id && p["kind"] == "instances")
        .unwrap();
    assert_eq!(arrows["blob_ids"].as_array().unwrap().len(), 2);
    assert!(
        arrows["params"]["reason"]
            .as_str()
            .unwrap()
            .contains("Screen-space")
    );
    let retained = client.scene_parts.values();
    let retained_blobs = client.blobs.clone();
    client.visible = false;
    let hidden = client.scene(&mut hub)?;
    assert!(hidden.iter().all(|message| message["type"] != "scene"));
    assert_eq!(client.scene_parts.values(), retained);
    assert_eq!(client.blobs, retained_blobs);
    Ok(())
}

#[test]
fn line_radii_retained_pose_rebuild_preserves_minor1_and_geometry_epoch() -> Result<()> {
    use re_sdk_types::{archetypes as a, components as c};
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("retained_line_arrow_radii").memory()?;
    for frame in [0, 5] {
        rec.set_time_sequence("frame", frame);
        let x = if frame == 0 { 1. } else { 100. };
        rec.log(
            "world/line",
            &a::LineStrips3D::new([
                vec![[x, 0., 2.], [x + 1., 0., 2.]],
                vec![[x, 1., 2.], [x + 1., 1., 2.]],
            ])
            .with_radii([
                c::Radius::new_scene_units(0.1),
                c::Radius::new_ui_points(4.),
            ]),
        )?;
        rec.log(
            "world/arrow",
            &a::Arrows3D::from_vectors([[1., 0., 0.], [0., 1., 0.]])
                .with_origins([[x, 0., 2.], [x, 1., 2.]])
                .with_radii([
                    c::Radius::new_scene_units(0.1),
                    c::Radius::new_ui_points(4.),
                ]),
        )?;
        for path in ["world/line", "world/arrow"] {
            rec.log(
                path,
                &a::InstancePoses3D::new().with_translations([[
                    if frame == 0 { 0. } else { 50. },
                    0.,
                    0.,
                ]]),
            )?;
        }
    }
    for frame in 0..30 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "world",
            &a::Transform3D::from_translation([frame as f32, 0., 0.]),
        )?;
    }
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|v| v.recording)
        .unwrap()
        .store_id;
    let mut client = ClientSession::default();
    client.activate(&hub, store.clone())?;
    client.timeline = "frame".into();
    client.wire_minor = 1;
    client.line_radii = true;
    client.arrow_radii = true;
    client.entity_attachments = true;
    client.instance_poses = true;
    client.placement_updates = true;
    client.cap = 1;
    client.scene(&mut hub)?;
    let original = client
        .scene_parts
        .values()
        .into_iter()
        .filter(|p| p["kind"] == "lines" || p["kind"] == "instances")
        .collect::<Vec<_>>();
    assert_eq!(original.len(), 2);
    let paths = client.entities.keys().cloned().collect::<Vec<_>>();
    let mut resources = client.blobs.as_ref().clone();
    client.time = 7;
    let refreshed = hub.with_transform_clock(&store, "frame", 7, 30, |hub| {
        let poses = pose_session::prepare(&client, hub, true, &paths, &mut resources)?;
        retained_placements::refresh(hub, &store, "frame", 7, &original, None, &poses, &resources)
    })?;
    assert!(refreshed.invalid.is_empty(), "{:?}", refreshed.invalid);
    assert_eq!(refreshed.parts.len(), 2);
    for part in &refreshed.parts {
        assert!(part["params"]["placement_blocked"].is_null(), "{part}");
        assert_eq!(part["params"]["root_from_geometry"][9], 7.);
        assert_eq!(part["params"]["sample_t"], 0);
        assert_eq!(part["params"]["pose_delivery"]["sample_time"], 7);
        for id in part["blob_ids"].as_array().unwrap() {
            let frame = &refreshed.blobs[&id.as_u64().unwrap()];
            assert_eq!(Header::decode(frame)?.minor, 1);
            if part["kind"] == "lines" {
                let line = rerun_xr_protocol::lines::LineTile::decode_version(&frame[24..], 1)?;
                assert_eq!(line.strips[0][0], [51., 0., 2.]);
                assert_eq!(
                    line.radii,
                    Some(rerun_xr_protocol::lines::LineRadii::Strips(vec![0.1, -4.]))
                );
            } else {
                let tile = rerun_xr_protocol::instances::Instances::decode_minor(&frame[24..], 1)?;
                assert!(tile.screen_space || tile.world_arrow);
                assert_eq!(tile.instances[0].pose.position[0], 51.);
                assert_eq!(tile.instances[0].pose.scale[2], 1.);
            }
        }
    }
    Ok(())
}
