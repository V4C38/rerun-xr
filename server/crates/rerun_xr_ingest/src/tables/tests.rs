use super::*;
use re_sdk_types::archetypes as a;
type Fixture = (crate::StoreHub, String, Vec<(u32, String)>);
fn fixture() -> Result<Fixture> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("table_source").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("metadata", &a::TextDocument::new("actual static source"))?;
    for i in 0..35 {
        rec.set_time_sequence("frame", i);
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                1_700_000_000_000_000_001 + i * 33_333_333,
            ),
        );
        rec.log("sensor/a", &a::Scalars::new([i as f64 + 0.25]))?;
        if i % 3 == 0 {
            rec.log("sensor/b", &a::Scalars::new([100. + i as f64]))?;
        }
        if i == 12 {
            rec.log("sensor", &a::Clear::recursive())?;
        }
    }
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    Ok((
        hub,
        store,
        vec![
            (7, "sensor/a".into()),
            (9, "sensor/b".into()),
            (12, "metadata".into()),
        ],
    ))
}
#[test]
fn sdk_dataframe_keyset_sparse_fill_exact_clock_and_reverse() -> Result<()> {
    let (hub, store, paths) = fixture()?;
    let query = Settings::default();
    let first = hub.table_page(
        &store,
        "frame",
        &paths,
        &query,
        &Request {
            rows: 5,
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(
        first
            .rows
            .iter()
            .map(|r| r.time.unwrap())
            .collect::<Vec<_>>(),
        vec![0, 1, 2, 3, 4]
    );
    assert!(!first.has_before);
    assert!(first.has_after);
    assert_eq!(first.next, Some(4));
    let second = hub.table_page(
        &store,
        "frame",
        &paths,
        &query,
        &Request {
            anchor: first.next,
            rows: 5,
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(second.rows[0].time, Some(5));
    let backwards = hub.table_page(
        &store,
        "frame",
        &paths,
        &query,
        &Request {
            anchor: Some(5),
            direction: Direction::Before,
            rows: 5,
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(
        serde_json::to_value(&first.rows)?,
        serde_json::to_value(backwards.rows)?
    );
    let b = first
        .columns
        .iter()
        .position(|c| c.entity_idx == Some(9))
        .unwrap();
    assert!(!first.rows[0].cells[b].null);
    assert!(first.rows[1].cells[b].null);
    let fill = hub.table_page(
        &store,
        "frame",
        &paths,
        &Settings {
            latest_at: true,
            ..query.clone()
        },
        &Request {
            rows: 5,
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(fill.rows[1].cells[b].source_time, Some(0));
    assert!(!fill.rows[1].cells[b].null);
    assert!(
        fill.rows[1].cells[b]
            .source_row_id
            .as_deref()
            .unwrap()
            .starts_with("row_")
    );
    let temporal = hub.table_page(
        &store,
        "recording",
        &paths,
        &query,
        &Request {
            rows: 2,
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(temporal.rows[0].time, Some(1_700_000_000_000_000_001));
    assert_eq!(temporal.rows[1].time, Some(1_700_000_000_033_333_334));
    Ok(())
}
#[test]
fn unknown_not_null_component_retains_schema_and_returns_empty_native_pages() -> Result<()> {
    let (hub, store, paths) = fixture()?;
    let window = Request {
        columns: 8,
        ..Default::default()
    };
    let baseline = hub.table_page(&store, "frame", &paths, &Settings::default(), &window)?;
    assert!(baseline.column_count > 0);
    for latest_at in [false, true] {
        let page = hub.table_page(
            &store,
            "frame",
            &paths,
            &Settings {
                not_null: Some(ComponentSelection {
                    entity_path: "sensor/b".into(),
                    component: "Scalars:missing".into(),
                }),
                latest_at,
                ..Default::default()
            },
            &window,
        )?;
        assert_eq!(page.column_count, baseline.column_count);
        assert_eq!(
            serde_json::to_value(&page.columns)?,
            serde_json::to_value(&baseline.columns)?
        );
        assert!(page.rows.is_empty());
        assert_eq!(page.scanned_candidates, 0);
        assert!(!page.has_before && !page.has_after);
    }
    Ok(())
}
#[test]
fn selection_range_not_null_order_and_invalid_requests() -> Result<()> {
    let (hub, store, paths) = fixture()?;
    let initial = hub.table_page(
        &store,
        "frame",
        &paths,
        &Settings::default(),
        &Request {
            columns: 8,
            ..Default::default()
        },
    )?;
    let component = initial
        .columns
        .iter()
        .find(|c| c.entity_idx == Some(9))
        .unwrap()
        .component
        .clone()
        .unwrap();
    let settings = Settings {
        range: Some([5, 14]),
        not_null: Some(ComponentSelection {
            entity_path: "sensor/b".into(),
            component: component.clone(),
        }),
        entity_order: vec!["sensor/b".into(), "sensor/a".into(), "sensor/b".into()],
        ..Default::default()
    };
    let page = hub.table_page(
        &store,
        "frame",
        &paths,
        &settings,
        &Request {
            columns: 8,
            ..Default::default()
        },
    )?;
    assert_eq!(
        page.rows
            .iter()
            .map(|r| r.time.unwrap())
            .collect::<Vec<_>>(),
        vec![6, 9, 12]
    );
    assert_eq!(
        page.columns
            .iter()
            .find(|c| c.entity_idx.is_some())
            .unwrap()
            .entity_idx,
        Some(9)
    );
    let selected = Settings {
        select: Some(Selection {
            time_columns: vec![],
            component_columns: vec![
                ComponentSelection {
                    entity_path: "sensor/b".into(),
                    component,
                },
                ComponentSelection {
                    entity_path: "missing".into(),
                    component: "fake".into(),
                },
            ],
        }),
        ..Default::default()
    };
    let page = hub.table_page(
        &store,
        "frame",
        &paths,
        &selected,
        &Request {
            columns: 8,
            rows: 5,
            ..Default::default()
        },
    )?;
    assert_eq!(page.column_count, 2);
    assert_eq!(page.rows.len(), 5);
    assert!(page.rows[1].cells[1].null);
    assert!(
        hub.table_page(
            &store,
            "frame",
            &paths,
            &Settings {
                range: Some([3, 2]),
                ..Default::default()
            },
            &Request::default()
        )
        .is_err()
    );
    assert!(
        hub.table_page(
            &store,
            "frame",
            &paths,
            &Settings::default(),
            &Request {
                rows: 129,
                ..Default::default()
            }
        )
        .is_err()
    );
    Ok(())
}
#[test]
fn actual_sdk_blueprint_settings_are_reflected_without_invented_fields() -> Result<()> {
    use re_sdk_types::blueprint::{archetypes as b, components as bc, encodings as be};
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("table_blueprint")
        .blueprint()
        .memory()?;
    let view = "/view/00000000-0000-0000-0000-000000000001";
    rec.log_static(
        view,
        &b::ViewBlueprint::new("Dataframe")
            .with_display_name("Recorded table")
            .with_space_origin("/sensor"),
    )?;
    rec.log_static(
        format!("{view}/ViewContents"),
        &b::ViewContents::new(["+ /sensor/**"]),
    )?;
    let selector = be::ComponentColumnSelector {
        entity_path: "/sensor/a".into(),
        component: "Scalars:scalars".into(),
    };
    rec.log_static(
        format!("{view}/DataframeQuery"),
        &b::DataframeQuery::new()
            .with_timeline("frame")
            .with_filter_by_range(be::FilterByRange {
                start: 5.into(),
                end: 14.into(),
            })
            .with_filter_is_not_null(be::FilterIsNotNull {
                active: true.into(),
                column: selector.clone(),
            })
            .with_apply_latest_at(true)
            .with_select(be::SelectedColumns {
                time_columns: vec!["frame".into()],
                component_columns: vec![selector],
            })
            .with_entity_order(bc::ColumnOrder(vec![
                "/sensor/a".into(),
                "/sensor/b".into(),
            ]))
            .with_auto_scroll(true),
    )?;
    rec.flush_blocking()?;
    let messages = memory.take();
    let mut db = re_entity_db::EntityDb::new(messages[0].store_id().clone());
    for message in messages {
        db.add_log_msg(&message)?;
    }
    let model = crate::blueprint::BlueprintReader::default().read(&db)?;
    let view = model
        .views
        .values()
        .find(|v| v.name == "Recorded table")
        .unwrap();
    let settings = Settings::recorded(&view.settings)?;
    assert_eq!(settings.timeline.as_deref(), Some("frame"));
    assert_eq!(settings.range, Some([5, 14]));
    assert!(settings.latest_at && settings.auto_scroll);
    assert_eq!(settings.entity_order, vec!["/sensor/a", "/sensor/b"]);
    assert_eq!(
        settings.not_null.as_ref().unwrap().component,
        "Scalars:scalars"
    );
    assert_eq!(settings.select.as_ref().unwrap().component_columns.len(), 1);
    Ok(())
}
#[test]
fn static_only_and_wide_native_text_keep_null_and_preview_semantics() -> Result<()> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("static_table").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "static",
        &a::TextDocument::new("<b>source markup</b> 🦾".repeat(10000)),
    )?;
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for msg in memory.take() {
        hub.ingest(&msg)?;
    }
    let store = hub.catalog()[0].store_id.clone();
    let page = hub.table_page(
        &store,
        "frame",
        &[(3, "static".into())],
        &Settings::default(),
        &Request::default(),
    )?;
    assert_eq!(page.rows.len(), 1);
    assert_eq!(page.rows[0].time, None);
    assert!(!page.has_after && !page.has_before);
    let cell = &page.rows[0].cells[0];
    assert!(!cell.null && cell.truncated && cell.text.len() <= 512);
    assert_eq!(cell.source_time, None);
    assert!(cell.source_row_id.is_some());
    assert!(serde_json::to_vec(&page)?.len() < 10000);
    Ok(())
}
#[test]
fn original_clear_rows_keep_exact_component_provenance() -> Result<()> {
    let (hub, store, paths) = fixture()?;
    for latest_at in [false, true] {
        let page = hub.table_page(
            &store,
            "frame",
            &paths,
            &Settings {
                range: Some([10, 15]),
                latest_at,
                ..Default::default()
            },
            &Request {
                columns: 8,
                ..Default::default()
            },
        )?;
        for row in &page.rows {
            for (column, cell) in page.columns.iter().zip(&row.cells) {
                if column.entity_idx.is_some() && !cell.null {
                    if cell.derived_clear {
                        assert_eq!(cell.instances, 0);
                        assert_eq!(cell.text, "[]");
                        assert!(cell.source_time.is_none() && cell.source_row_id.is_none());
                        continue;
                    }
                    assert!(
                        cell.source_row_id.is_some(),
                        "missing source row at {:?}/{:?}: {:?}",
                        row.time,
                        column,
                        cell
                    );
                }
            }
        }
    }
    Ok(())
}
