use super::*;
use anyhow::Result;
use re_entity_db::EntityDb;
use re_log_msg::LogMsg;
use re_log_types::{EntityPath, StoreId};
use re_sdk::{RecordingStreamBuilder, blueprint::*};
use re_sdk_types::{
    archetypes as a,
    blueprint::{archetypes as b, components as bc},
    components::Color,
};
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};

fn fixture() -> Result<Vec<LogMsg>> {
    let (rec, mem) = RecordingStreamBuilder::new("blueprint_fixture").memory()?;
    rec.set_time_sequence("frame", 0);
    for path in [
        "/world/a",
        "/world/debug/no",
        "/world/debug/keep",
        "/other/a",
    ] {
        rec.log(path, &a::Points3D::new([[1., 2., 3.]]))?;
    }
    rec.log(
        "/camera/rgb",
        &a::Image::from_rgb24(vec![10u8, 20, 30], [1, 1]),
    )?;
    rec.log("/world/joints/velocity", &a::Scalars::new([1.5]))?;
    rec.log("/logs", &a::TextLog::new("real SDK metadata fixture"))?;
    let scene = Spatial3DView::new("Scene")
        .with_origin("/world")
        .with_contents(["+ $origin/**", "- $origin/debug/**", "+ $origin/debug/keep"]);
    let image = Spatial2DView::new("Camera").with_origin("/camera");
    let plot = TimeSeriesView::new("Velocity").with_origin("/world/joints");
    let logs = TextLogView::new("Logs").with_origin("/logs");
    let map = MapView::new("Future map").with_origin("/world");
    let tabs = Tabs::new([logs.into(), map.into()]).with_name("Tabs");
    let grid = Grid::new([image.into(), plot.into()])
        .with_column_shares([1., 2.])
        .with_row_shares([1.])
        .with_grid_columns(2);
    let vertical = Vertical::new([grid.into(), tabs.into()]).with_row_shares(vec![3., 1.]);
    Blueprint::new(
        Horizontal::new([scene.into(), vertical.into()]).with_column_shares(vec![2., 1.]),
    )
    .with_auto_layout(false)
    .with_auto_views(false)
    .send(&rec, BlueprintActivation::default())?;
    rec.flush_blocking()?;
    Ok(mem.take())
}
fn ingest(
    messages: &[LogMsg],
) -> Result<(BlueprintRegistry, BTreeMap<StoreId, EntityDb>, StoreId)> {
    let mut registry = BlueprintRegistry::default();
    let mut stores = BTreeMap::new();
    let mut recording = None;
    for message in messages {
        registry.observe(message)?;
        if let LogMsg::SetStoreInfo(info) = message {
            let id = info.info.store_id.clone();
            if id.is_recording() {
                recording = Some(id.clone());
            }
            stores
                .entry(id.clone())
                .or_insert_with(|| EntityDb::new(id));
        }
        if !matches!(message, LogMsg::BlueprintActivationCommand(_)) {
            stores
                .get_mut(message.store_id())
                .unwrap()
                .add_log_msg(message)?;
        }
    }
    Ok((registry, stores, recording.unwrap()))
}
fn read(
    reg: &mut BlueprintRegistry,
    stores: &BTreeMap<StoreId, EntityDb>,
    id: &StoreId,
) -> Result<Arc<RecordedBlueprint>> {
    Ok(reg.read_for(id, stores)?.unwrap())
}
fn named<'a>(m: &'a RecordedBlueprint, name: &str) -> &'a super::View {
    m.views.values().find(|v| v.name == name).unwrap()
}
#[test]
fn sdk_blueprint_rrd_roundtrip_layout_and_memberships() -> Result<()> {
    let messages = fixture()?;
    let encoded = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    let decoded =
        re_log_encoding::rrd::Decoder::<LogMsg>::decode_eager(std::io::Cursor::new(&encoded))?
            .collect::<std::result::Result<Vec<_>, _>>()?;
    let (mut reg, stores, recording) = ingest(&decoded)?;
    let m = read(&mut reg, &stores, &recording)?;
    assert_eq!(m.views.len(), 5);
    assert_eq!(m.containers.len(), 4);
    assert_eq!(m.containers[&m.root].kind, ContainerKind::Horizontal);
    assert_eq!(m.containers[&m.root].col_shares, [2., 1.]);
    let grid = m
        .containers
        .values()
        .find(|c| c.kind == ContainerKind::Grid)
        .unwrap();
    assert_eq!(grid.grid_columns, Some(2));
    assert_eq!(grid.col_shares, [1., 2.]);
    assert_eq!(m.active_views()?.len(), 4);
    assert!(named(&m, "Future map").reason.is_some());
    assert_eq!(named(&m, "Scene").origin, EntityPath::from("/world"));
    let members = m.memberships(&stores[&recording], false)?;
    assert_eq!(
        members[&named(&m, "Scene").id],
        BTreeSet::from([
            EntityPath::from("/world/a"),
            EntityPath::from("/world/debug/keep")
        ])
    );
    assert_eq!(
        members[&named(&m, "Camera").id],
        BTreeSet::from([EntityPath::from("/camera/rgb")])
    );
    assert_eq!(
        members[&named(&m, "Velocity").id],
        BTreeSet::from([EntityPath::from("/world/joints/velocity")])
    );
    assert_eq!(
        members[&named(&m, "Logs").id],
        BTreeSet::from([EntityPath::from("/logs")])
    );
    assert!(Arc::ptr_eq(&m, &read(&mut reg, &stores, &recording)?));
    if let Ok(path) = std::env::var("BLUEPRINT_FIXTURE_RRD") {
        std::fs::write(path, encoded)?;
    }
    Ok(())
}

fn uuid(n: u8) -> re_sdk_types::encodings::Uuid {
    let mut bytes = [0; 16];
    bytes[6] = 0x40;
    bytes[8] = 0x80;
    bytes[15] = n;
    re_sdk_types::encodings::Uuid { bytes }
}
fn settings_fixture() -> Result<Vec<LogMsg>> {
    let (rec, mem) = RecordingStreamBuilder::new("settings_fixture")
        .blueprint()
        .memory()?;
    rec.set_time_sequence("blueprint", 1);
    let view = EntityPath::from(format!("/view/{}", uuid(2)));
    let root = EntityPath::from(format!("/container/{}", uuid(3)));
    rec.log(
        view.clone(),
        &b::ViewBlueprint::new("3D")
            .with_display_name("Settings")
            .with_space_origin("/world"),
    )?;
    rec.log(
        view.join(&EntityPath::from("ViewContents")),
        &b::ViewContents::new(["+ $origin/**"]),
    )?;
    rec.log(
        view.join(&EntityPath::from("Background")),
        &b::Background::new(bc::BackgroundKind::SolidColor).with_color(Color::from_rgb(10, 20, 30)),
    )?;
    rec.log(
        view.join(&EntityPath::from("LineGrid3D")),
        &b::LineGrid3D::new()
            .with_visible(false)
            .with_color(Color::from_rgb(80, 90, 100)),
    )?;
    let range = re_sdk_types::encodings::TimeRange {
        start: re_sdk_types::encodings::TimeRangeBoundary::CursorRelative((-100).into()),
        end: re_sdk_types::encodings::TimeRangeBoundary::Infinite,
    };
    rec.log(
        view.join(&EntityPath::from("TimeAxis")),
        &b::TimeAxis::new().with_view_range(range),
    )?;
    rec.log(
        view.join(&EntityPath::from("VisibleTimeRanges")),
        &b::VisibleTimeRanges::new([re_sdk_types::encodings::VisibleTimeRange {
            timeline: "frame".into(),
            range,
        }]),
    )?;
    rec.log(
        view.join(&EntityPath::from("MapZoom")),
        &b::MapZoom::new(14.),
    )?;
    rec.log(
        root.clone(),
        &b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
            .with_contents([&view])
            .with_active_tab(&view),
    )?;
    rec.log(
        "/viewport",
        &b::ViewportBlueprint::new()
            .with_root_container(uuid(3))
            .with_auto_layout(false),
    )?;
    rec.flush_blocking()?;
    Ok(mem.take())
}
#[test]
fn sdk_view_settings_preserve_typed_reflection() -> Result<()> {
    let messages = settings_fixture()?;
    let id = messages[0].store_id().clone();
    let mut db = EntityDb::new(id);
    for message in &messages {
        db.add_log_msg(message)?;
    }
    let m = BlueprintReader::default().read(&db)?;
    let v = named(&m, "Settings");
    assert_eq!(v.settings["Background"]["kind"], "SolidColor");
    assert_eq!(v.settings["LineGrid3D"]["visible"], false);
    assert!(v.settings["TimeAxis"]["view_range"].is_object());
    assert!(
        v.settings["VisibleTimeRanges"]["ranges"].is_object()
            || v.settings["VisibleTimeRanges"]["ranges"].is_array()
    );
    assert_eq!(v.settings["MapZoom"]["zoom"], 14.);
    assert!(m.diagnostics.is_empty(), "{:?}", m.diagnostics);
    Ok(())
}
#[test]
fn source_extraction_budget_rejects_before_json() -> Result<()> {
    let messages = settings_fixture()?;
    let mut db = EntityDb::new(messages[0].store_id().clone());
    for message in &messages {
        db.add_log_msg(message)?;
    }
    let mut reader = BlueprintReader::new(BlueprintLimits {
        input_bytes: 1,
        ..Default::default()
    })?;
    assert!(
        reader
            .read(&db)
            .unwrap_err()
            .to_string()
            .contains("before JSON")
    );
    Ok(())
}

fn db_from(messages: &[LogMsg]) -> Result<EntityDb> {
    let mut db = EntityDb::new(messages[0].store_id().clone());
    for m in messages {
        db.add_log_msg(m)?;
    }
    Ok(db)
}
fn update(
    db: &mut EntityDb,
    time: i64,
    log: impl FnOnce(&re_sdk::RecordingStream) -> Result<()>,
) -> Result<()> {
    let id = db.store_id();
    let (rec, mem) = RecordingStreamBuilder::new(id.application_id().clone())
        .recording_id(id.recording_id().clone())
        .blueprint()
        .memory()?;
    rec.set_time_sequence("blueprint", time);
    log(&rec)?;
    rec.flush_blocking()?;
    for m in mem.take() {
        db.add_log_msg(&m)?;
    }
    Ok(())
}
#[test]
fn sdk_updates_are_transactional_and_ids_never_renumber() -> Result<()> {
    let mut db = db_from(&settings_fixture()?)?;
    let mut reader = BlueprintReader::default();
    let old = reader.read(&db)?;
    let old_id = named(&old, "Settings").id;
    let root = EntityPath::from(format!("/container/{}", uuid(3)));
    let bad = EntityPath::from(format!("/view/{}", uuid(1)));
    let good = EntityPath::from(format!("/view/{}", uuid(0)));
    let original = EntityPath::from(format!("/view/{}", uuid(2)));
    update(&mut db, 2, |rec| {
        rec.log(
            bad.clone(),
            &b::ViewBlueprint::new("3D").with_display_name("Bad candidate"),
        )?;
        rec.log(
            root.clone(),
            &b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
                .with_contents([&root])
                .with_active_tab(&root),
        )?;
        Ok(())
    })?;
    assert!(reader.read(&db).unwrap_err().to_string().contains("cycle"));
    update(&mut db, 3, |rec| {
        rec.log(bad.clone(), &b::ViewBlueprint::clear_fields())?;
        rec.log(
            good.clone(),
            &b::ViewBlueprint::new("3D").with_display_name("Earlier UUID"),
        )?;
        rec.log(
            root.clone(),
            &b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
                .with_contents([&original, &good])
                .with_active_tab(&good),
        )?;
        Ok(())
    })?;
    let next = reader.read(&db)?;
    assert_eq!(named(&next, "Settings").id, old_id);
    assert_eq!(
        named(&next, "Earlier UUID").id,
        old_id + 1,
        "failed candidate consumed a stable identity"
    );
    assert_eq!(
        next.active_views()?,
        BTreeSet::from([named(&next, "Earlier UUID").id])
    );
    Ok(())
}
#[test]
fn layout_honors_shares_tabs_visibility_and_maximization() -> Result<()> {
    let (mut reg, stores, id) = ingest(&fixture()?)?;
    let m = read(&mut reg, &stores, &id)?;
    let rects = m.layout()?;
    assert_eq!(
        rects.keys().copied().collect::<BTreeSet<_>>(),
        m.active_views()?
    );
    let scene = &rects[&named(&m, "Scene").id];
    assert!((scene.width - 2. / 3.).abs() < 1e-12);
    assert_eq!(scene.height, 1.);
    let camera = &rects[&named(&m, "Camera").id];
    assert!((camera.x - 2. / 3.).abs() < 1e-12);
    assert!((camera.width - 1. / 9.).abs() < 1e-12);
    assert!((camera.height - 0.75).abs() < 1e-12);
    let mut modified = (*m).clone();
    let future = named(&m, "Future map").id;
    modified.maximized = Some(future);
    assert_eq!(
        modified.layout()?,
        BTreeMap::from([(
            future,
            LayoutRect {
                x: 0.,
                y: 0.,
                width: 1.,
                height: 1.
            }
        )])
    );
    modified.views.get_mut(&future).unwrap().visible = false;
    assert!(modified.active_views()?.is_empty());
    assert!(modified.layout()?.is_empty());
    Ok(())
}
#[test]
fn zero_share_grid_cells_suppress_extraction() -> Result<()> {
    let (mut reg, stores, id) = ingest(&fixture()?)?;
    let mut m = (*read(&mut reg, &stores, &id)?).clone();
    m.containers
        .values_mut()
        .find(|c| c.kind == ContainerKind::Grid)
        .unwrap()
        .col_shares = vec![0., 1.];
    let camera = named(&m, "Camera").id;
    assert!(!m.active_views()?.contains(&camera));
    assert!(!m.layout()?.contains_key(&camera));
    assert!(!m.memberships(&stores[&id], true)?.contains_key(&camera));
    Ok(())
}
#[test]
fn memberships_share_source_identity_and_empty_filters_match_nothing() -> Result<()> {
    let (mut reg, stores, id) = ingest(&fixture()?)?;
    let mut m = (*read(&mut reg, &stores, &id)?).clone();
    let mut duplicate = named(&m, "Scene").clone();
    duplicate.id = 999;
    duplicate.name = "Another scene".into();
    m.views.insert(999, duplicate);
    let members = m.memberships(&stores[&id], false)?;
    assert_eq!(members[&999], members[&named(&m, "Scene").id]);
    let ids: BTreeMap<_, _> = stores[&id]
        .sorted_entity_paths()
        .enumerate()
        .map(|(i, p)| (p.clone(), i as u32))
        .collect();
    let wire = m.wire(&members, &ids)?;
    let a = wire["views"].as_array().unwrap();
    assert_eq!(
        a.iter().find(|v| v["view_id"] == 999).unwrap()["entity_idx"],
        a.iter()
            .find(|v| v["view_id"] == named(&m, "Scene").id)
            .unwrap()["entity_idx"]
    );
    m.views.get_mut(&999).unwrap().filter = re_log_types::EntityPathFilter::default()
        .resolve_forgiving(&re_log_types::EntityPathSubs::new_with_origin(
            &EntityPath::root(),
        ));
    assert!(m.memberships(&stores[&id], false)?[&999].is_empty());
    Ok(())
}
#[test]
fn registry_rejects_ambiguous_unactivated_and_cross_application_blueprints() -> Result<()> {
    let messages = fixture()?;
    let (_, mut stores, id) = ingest(&messages)?;
    let (mut other, otherstores, otherid) = ingest(&fixture()?)?;
    stores.extend(otherstores.into_iter().filter(|(id, _)| !id.is_recording()));
    let mut reg = BlueprintRegistry::default();
    assert!(
        reg.read_for(&id, &stores)
            .unwrap_err()
            .to_string()
            .contains("Multiple")
    );
    for message in &messages {
        reg.observe(message)?;
    }
    let selected = read(&mut reg, &stores, &id)?;
    assert_ne!(
        selected.store_id,
        *stores
            .keys()
            .find(|id| !id.is_recording() && **id != selected.store_id)
            .unwrap()
    );
    assert!(
        other.read_for(&otherid, &stores).is_err(),
        "missing recording must not select another app implicitly"
    );
    let (another, mem) = RecordingStreamBuilder::new("different_application").memory()?;
    another.log("/point", &a::Points3D::new([[0., 0., 0.]]))?;
    another.flush_blocking()?;
    let (_, different, newid) = ingest(&mem.take())?;
    stores.extend(different);
    assert!(reg.read_for(&newid, &stores)?.is_none());
    Ok(())
}
#[test]
fn sdk_automatic_blueprint_is_explicit_and_not_rejected() -> Result<()> {
    let (rec, mem) = RecordingStreamBuilder::new("automatic_app").memory()?;
    rec.log("/point", &a::Points3D::new([[0., 0., 0.]]))?;
    Blueprint::auto().send(&rec, BlueprintActivation::default())?;
    rec.flush_blocking()?;
    let (mut reg, stores, id) = ingest(&mem.take())?;
    let m = read(&mut reg, &stores, &id)?;
    assert!(m.auto_layout && m.auto_views);
    assert!(m.views.is_empty());
    assert!(m.layout()?.is_empty());
    Ok(())
}

#[test]
fn sdk_malformed_container_updates_are_rejected() -> Result<()> {
    let view = EntityPath::from(format!("/view/{}", uuid(2)));
    let root = EntityPath::from(format!("/container/{}", uuid(3)));
    let absent = EntityPath::from(format!("/view/{}", uuid(4)));
    let cases = [
        b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents([&view])
            .with_col_shares([-1.]),
        b::ContainerBlueprint::new(bc::ContainerKind::Horizontal)
            .with_contents([&view])
            .with_col_shares([0.]),
        b::ContainerBlueprint::new(bc::ContainerKind::Tabs)
            .with_contents([&absent])
            .with_active_tab(&absent),
        b::ContainerBlueprint::new(bc::ContainerKind::Tabs).with_contents([&view, &view]),
        b::ContainerBlueprint::new(bc::ContainerKind::Grid)
            .with_contents([&view])
            .with_grid_columns(0),
    ];
    for case in cases {
        let mut db = db_from(&settings_fixture()?)?;
        update(&mut db, 2, |rec| {
            rec.log(root.clone(), &case)?;
            Ok(())
        })?;
        assert!(BlueprintReader::default().read(&db).is_err());
    }
    Ok(())
}
#[test]
fn resource_limits_bound_views_depth_and_control_frame() -> Result<()> {
    let (_, stores, _) = ingest(&fixture()?)?;
    let blueprint = stores
        .values()
        .find(|db| !db.store_id().is_recording())
        .unwrap();
    assert!(
        BlueprintReader::new(BlueprintLimits {
            views: 1,
            ..Default::default()
        })?
        .read(blueprint)
        .is_err()
    );
    assert!(
        BlueprintReader::new(BlueprintLimits {
            max_depth: 1,
            ..Default::default()
        })?
        .read(blueprint)
        .is_err()
    );
    let mut m = (*BlueprintReader::default().read(blueprint)?).clone();
    m.views.values_mut().next().unwrap().settings =
        serde_json::json!({"large":"x".repeat(4*1024*1024)}).into();
    assert!(m.wire(&BTreeMap::new(), &BTreeMap::new()).is_err());
    Ok(())
}
#[test]
fn explicit_default_is_selected_without_active_command() -> Result<()> {
    let messages = fixture()?;
    let (_, mut stores, id) = ingest(&messages)?;
    let wanted = messages
        .iter()
        .find_map(|m| {
            if let LogMsg::BlueprintActivationCommand(c) = m {
                Some(c.blueprint_id.clone())
            } else {
                None
            }
        })
        .unwrap();
    let (_, otherstores, _) = ingest(&fixture()?)?;
    stores.extend(otherstores.into_iter().filter(|(id, _)| !id.is_recording()));
    let mut reg = BlueprintRegistry::default();
    reg.observe(&LogMsg::BlueprintActivationCommand(
        re_log_msg::BlueprintActivationCommand {
            blueprint_id: wanted.clone(),
            make_active: false,
            make_default: true,
        },
    ))?;
    assert_eq!(read(&mut reg, &stores, &id)?.store_id, wanted);
    Ok(())
}

#[test]
fn immutable_view_data_is_shared_and_blueprint_cache_is_accounted() -> Result<()> {
    let mut hub = crate::StoreHub::default();
    for message in super::fixture::messages()? {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let original = hub.recorded_blueprint(&store)?.unwrap();
    assert!(original.estimated_heap_bytes > 0);
    assert!(hub.live_cache_bytes() >= original.estimated_heap_bytes);
    let modified = super::ViewState::default().apply(&original)?;
    assert!(std::sync::Arc::ptr_eq(&original.raw, &modified.raw));
    for (id, view) in &original.views {
        assert!(std::sync::Arc::ptr_eq(
            &view.settings,
            &modified.views[id].settings
        ));
    }
    hub.blueprints.get_mut().clear_caches();
    let rebuilt = hub.recorded_blueprint(&store)?.unwrap();
    assert_eq!(
        original.views.keys().collect::<Vec<_>>(),
        rebuilt.views.keys().collect::<Vec<_>>()
    );
    Ok(())
}
