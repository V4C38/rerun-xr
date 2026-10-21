use super::*;
use re_sdk_types::{archetypes as a, components as c};
fn hub(messages: Vec<re_log_msg::LogMsg>) -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for msg in messages {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    Ok((hub, store))
}
#[test]
fn sdk_exact_f64_mixed_archetypes_style_clamp_poles_clear_reverse_and_hidden() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("geo_exact").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "/",
        &a::AnnotationContext::new([(
            7,
            "reported",
            re_sdk_types::encodings::Rgba32::from_rgb(11, 22, 33),
        )]),
    )?;
    rec.set_time_sequence("frame", 0);
    let exact = 12.345678901234567;
    rec.log("/geo", &a::Points3D::new([[1., 2., 3.]]))?;
    rec.log(
        "/geo",
        &a::GeoPoints::from_lat_lon([[exact, 179.9], [90., -180.], [-90., 540.]])
            .with_class_ids([7])
            .with_radii([
                c::Radius::new_ui_points(4.),
                c::Radius::new_scene_units(1000.),
            ]),
    )?;
    rec.log(
        "/geo",
        &a::GeoLineStrings::from_lat_lon([c::GeoLineString::from_iter([
            [10., 179.9],
            [10., -179.9],
        ])])
        .with_colors([[30, 40, 50, 60]])
        .with_radii([c::Radius::new_ui_points(2.)]),
    )?;
    rec.set_time_sequence("frame", 2);
    rec.log("/", &a::Clear::recursive())?;
    rec.set_time_sequence("frame", 3);
    rec.log("/geo", &a::GeoPoints::from_lat_lon([[23., 45.]]))?;
    rec.flush_blocking()?;
    let (hub, store) = hub(memory.take())?;
    let paths = vec![(123, "/geo".into())];
    let first = hub.geo_at(&store, "frame", 0, 5, &paths)?;
    assert_eq!(first.features.len(), 4);
    assert!(
        first
            .features
            .iter()
            .all(|f| f.source_row_id.len() == 36 && f.source_row_id.starts_with("row_"))
    );
    assert_eq!(first.features[0].latlon[0][0].to_bits(), exact.to_bits());
    assert_ne!(exact, (exact as f32) as f64);
    assert_eq!(first.features[0].rgba, [11, 22, 33, 255]);
    assert_eq!(first.features[0].radius, -4.);
    assert_eq!(first.features[2].radius, 1000.);
    assert_eq!(first.features[3].rgba, [30, 40, 50, 60]);
    assert_eq!(first.features[3].latlon, vec![[10., 179.9], [10., -179.9]]);
    assert_eq!((first.mercator_clamped, first.longitude_wrapped), (2, 1));
    assert!(
        hub.geo_at(&store, "frame", 2, 5, &paths)?
            .features
            .is_empty()
    );
    assert_eq!(hub.geo_at(&store, "frame", 3, 5, &paths)?.features.len(), 1);
    assert_eq!(
        serde_json::to_value(&first)?,
        serde_json::to_value(hub.geo_at(&store, "frame", 0, 5, &paths)?)?
    );
    assert!(hub.geo_at(&store, "frame", 0, 5, &[])?.features.is_empty());
    Ok(())
}
#[test]
fn sdk_window_samples_native_i64_and_retains_only_current_clear_lifetime() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("geo_window").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    let base = 1_792_330_155_551_222_001i64;
    for frame in 0..=4 {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + frame * 1_000_000_000),
        );
        if frame == 2 {
            rec.log("/gps", &a::Clear::recursive())?;
        } else {
            rec.log(
                "/gps",
                &a::GeoPoints::from_lat_lon([[frame as f64, frame as f64 + 30.]]),
            )?;
        }
    }
    rec.flush_blocking()?;
    let (hub, store) = hub(memory.take())?;
    let member = Member {
        entity_idx: 1,
        path: "/gps".into(),
        window: Some([base, base + 4_000_000_000]),
    };
    let result = hub.geo_window_at(&store, "recording", base + 4_000_000_000, 5, &[member])?;
    assert_eq!(
        result
            .features
            .iter()
            .map(|f| f.sample_time)
            .collect::<Vec<_>>(),
        vec![Some(base + 3_000_000_000), Some(base + 4_000_000_000)]
    );
    assert_eq!(result.features[0].latlon, vec![[3., 33.]]);
    Ok(())
}
#[test]
fn sdk_invalid_coordinates_and_oversized_sets_fail_before_owned_publication() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("geo_invalid").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log("bad", &a::GeoPoints::from_lat_lon([[91., 0.]]))?;
    rec.log(
        "many",
        &a::GeoPoints::from_lat_lon(std::iter::repeat_n([1., 2.], MAX_FEATURES + 1)),
    )?;
    rec.flush_blocking()?;
    let (hub, store) = hub(memory.take())?;
    assert!(
        hub.geo_at(&store, "frame", 0, 5, &[(1, "bad".into())])
            .is_err()
    );
    assert!(
        hub.geo_at(&store, "frame", 0, 5, &[(1, "many".into())])
            .is_err()
    );
    assert!(hub.geo_at(&store, "frame", 0, 6, &[]).is_err());
    Ok(())
}
