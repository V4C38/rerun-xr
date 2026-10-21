//! Pure SDK-recorded2D layout regression: canonical overlays must survive until per-view projection.
use super::*;
use re_sdk::RecordingStreamBuilder;
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components as c, encodings as e,
};
fn uuid(n: u8) -> e::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    e::Uuid { bytes }
}
fn fixture() -> Result<(StoreHub, String)> {
    let application = "recorded-pure-2d-overlay-regression";
    let (rec, memory) = RecordingStreamBuilder::new(application).memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "/camera/image",
        &a::Image::from_rgb24(vec![80; 64 * 48 * 3], [64, 48]),
    )?;
    rec.log_static(
        "/camera/shift",
        &a::Transform3D::from_translation([8., 6., 0.]),
    )?;
    rec.log_static("/unrelated", &a::Points3D::new([[1., 2., 3.]]))?;
    for time in [0, 3] {
        rec.set_time_sequence("frame", time);
        rec.log(
            "/camera/shift/point",
            &a::Points2D::new([[3. + time as f32, 4.]])
                .with_colors([c::Color::from_rgb(0, 255, 0)])
                .with_radii([3.]),
        )?;
    }
    let (bp, blueprint) = RecordingStreamBuilder::new(application)
        .blueprint()
        .memory()?;
    let view = re_log_types::EntityPath::from(format!("/view/{}", uuid(1)));
    let container = re_log_types::EntityPath::from(format!("/container/{}", uuid(2)));
    bp.log_static(
        view.clone(),
        &b::ViewBlueprint::new("2D")
            .with_display_name("Only recorded pixels")
            .with_space_origin("/camera"),
    )?;
    bp.log_static(
        view.join(&"ViewContents".into()),
        &b::ViewContents::new(["+ /camera/**"]),
    )?;
    bp.log_static(
        container,
        &b::ContainerBlueprint::new(bc::ContainerKind::Horizontal).with_contents([&view]),
    )?;
    bp.log_static(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(2))
            .with_auto_layout(false),
    )?;
    bp.flush_blocking()?;
    let messages = blueprint.take();
    let id = messages[0].store_id().clone();
    rec.send_blueprint(
        messages,
        re_sdk::external::re_log_msg::BlueprintActivationCommand {
            blueprint_id: id,
            make_active: true,
            make_default: true,
        },
    );
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for message in memory.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .unwrap()
        .store_id;
    Ok((hub, store))
}
fn parts(frames: &[Value]) -> Vec<Value> {
    let mut result = Vec::new();
    for entity in frames.iter().find(|f| f["type"] == "scene").unwrap()["entities"]
        .as_array()
        .unwrap()
    {
        let mut primary = entity.clone();
        primary.as_object_mut().unwrap().remove("attachments");
        result.push(primary);
        for attachment in entity["attachments"].as_array().into_iter().flatten() {
            let mut part = entity.clone();
            part.as_object_mut().unwrap().remove("attachments");
            for (key, value) in attachment.as_object().unwrap() {
                part[key] = value.clone();
            }
            result.push(part);
        }
    }
    result
}
#[test]
fn pure_recorded_2d_keeps_canonical_overlays_without_extracting_spatial_geometry() -> Result<()> {
    let (mut hub, store) = fixture()?;
    let mut client = ClientSession {
        wire_minor: 1,
        entity_attachments: true,
        multi_view: true,
        recorded_blueprints: true,
        ..Default::default()
    };
    client.activate(&hub, store)?;
    client.timeline = "frame".into();
    let layout = client.layout.as_ref().unwrap();
    let model = layout.recorded.as_ref().unwrap();
    assert_eq!(model.views.len(), 1);
    let view = *model.views.keys().next().unwrap();
    assert_eq!(model.views[&view].wire_class, "Spatial2D");
    assert_eq!(client.subscribed, std::collections::HashSet::from([view]));
    let source = client.entities["/camera/shift/point"];
    for time in [0, 3, 0] {
        client.time = time;
        let values = parts(&client.scene(&mut hub)?);
        assert!(
            values
                .iter()
                .any(|e| e["view_id"] == view && e["kind"] == "image")
        );
        let overlays = values
            .iter()
            .filter(|e| e["kind"] == "image_overlay")
            .collect::<Vec<_>>();
        assert_eq!(
            overlays.len(),
            1,
            "Canonical2D source was dropped before projection: {values:?}"
        );
        let overlay = overlays[0];
        assert_eq!(overlay["view_id"], view);
        assert_eq!(overlay["entity_idx"], source);
        assert_eq!(overlay["params"]["entity_path"], "/camera/shift/point");
        let layer = &overlay["params"]["overlay_layers"][0];
        assert_eq!(layer["image_from_pixel"], json!([1., 0., 0., 1., 8., 6.]));
        assert_eq!(
            layer["primitives"][0]["positions"],
            json!([[3. + time as f32, 4.]])
        );
        assert!(!values.iter().any(|e| {
            ["points", "mesh", "lines", "instances"]
                .iter()
                .any(|kind| e["kind"] == *kind)
        }));
        assert!(
            !client
                .blobs
                .values()
                .any(|frame| frame.starts_with(b"PNTS"))
        );
    }
    client.subscribed.clear();
    assert!(parts(&client.scene(&mut hub)?).is_empty());
    Ok(())
}
