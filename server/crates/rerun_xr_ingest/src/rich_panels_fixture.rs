//! Synthetic SDK-authored complete rich panel regression recording.
//! Never substitute for the authentic Go2 plot demonstration.
use anyhow::Result;
use re_log_msg::LogMsg;
use re_sdk_types::{archetypes as a, components as c};
pub const BASE: i64 = 1_800_000_000_000_000_001;
pub fn fixture() -> Result<Vec<LogMsg>> {
    fixture_with_options(false)
}
/// Extended local-query corpus: complete text must be searched before UTF8 display truncation.
pub fn fixture_with_long_logs() -> Result<Vec<LogMsg>> {
    fixture_with_options(true)
}
fn fixture_with_options(long_logs: bool) -> Result<Vec<LogMsg>> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("rich_panels_regression").memory()?;
    rec.set_timestamp_nanos_since_epoch("recording", BASE);
    rec.log(
        "signals/lines",
        &a::SeriesLines::new()
            .with_names(["voltage", "current"])
            .with_colors([0xff3030ff_u32, 0x30ff30ff])
            .with_widths([2., 4.])
            .with_interpolation_mode(c::InterpolationMode::StepAfter)
            .with_aggregation_policy(c::AggregationPolicy::MinMaxAverage),
    )?;
    rec.log_static(
        "signals/points",
        &a::SeriesPoints::new()
            .with_names(["sample marker"])
            .with_colors([0x3090ffff_u32])
            .with_markers([c::MarkerShape::Diamond])
            .with_marker_sizes([8.]),
    )?;
    rec.log_static("documents/static",&a::TextDocument::new("# Readme\nRecorded **Markdown** with *emphasis*, `code`, and <b>literal source tags</b>.\n- first item\n- second item\nUnicode: 中文 日本語 한글 😀 🚀").with_media_type("text/markdown"))?;
    for i in 0..160_i64 {
        rec.set_timestamp_nanos_since_epoch("recording", BASE + i * 10_000_003);
        let first = if i == 32 {
            f64::NAN
        } else {
            (i as f64 * 0.17).sin() * 5.
        };
        rec.log("signals/lines", &a::Scalars::new([first, i as f64 * 0.1]))?;
        rec.log("signals/points", &a::Scalars::new([i as f64 * 0.02]))?;
        rec.log(
            "signals/pressure",
            &a::Measurements::new([100. + i as f64, 200. - i as f64 * 0.25])
                .with_variances([4. + i as f64 * 0.1, 16.])
                .with_names(["pressure A", "pressure B"])
                .with_units(["Pa"])
                .with_colors([0x9060ffff_u32, 0xffa030ff])
                .with_aggregation_policy(c::AggregationPolicy::Average),
        )?;
        if i == 60 {
            rec.log(
                "signals/lines",
                &a::SeriesLines::new()
                    .with_colors([0xffff30ff_u32, 0xff30ffff])
                    .with_interpolation_mode(c::InterpolationMode::StepMid),
            )?;
        }
        if i == 80 {
            rec.log("signals/lines", &a::Clear::flat())?;
        }
        let severity = if i % 11 == 0 {
            "ERROR"
        } else if i % 5 == 0 {
            "WARN"
        } else {
            "INFO"
        };
        let mut text = format!("Controller source event {i}: calibrated sensor update");
        let severity = if long_logs && i == 42 {
            text.push_str(&"A".repeat(16_383 - text.len()));
            text.push_str("中文 😀 İΣ SOURCE_AFTER_TRUNCATION");
            "ßerror"
        } else {
            severity
        };
        rec.log(
            "logs/controller",
            &a::TextLog::new(text).with_level(severity),
        )?;
        if i % 20 == 0 {
            rec.log(
                "logs/controller",
                &a::TextLog::new(format!("Second real row at identical timestamp {i}"))
                    .with_level("DEBUG"),
            )?;
        }
        if i == 10 {
            rec.log("documents/status",&a::TextDocument::new("Running\nMeasured uncertainty is standard deviation from variance.\nSource tags: <color=red>must remain literal</color>"))?;
        }
        if i == 90 {
            rec.log("documents/status", &a::Clear::flat())?;
        }
        if i == 120 {
            rec.log(
                "documents/status",
                &a::TextDocument::new("# Recovered\n- **ready**\n- `clock = source` ")
                    .with_media_type("text/markdown"),
            )?;
        }
    }
    rec.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        StoreHub,
        rich_series::{PlotKind, PlotSource, SeriesRegistry},
        text_panels::LogFilter,
    };
    fn hub() -> Result<(StoreHub, String)> {
        let mut hub = StoreHub::default();
        for message in fixture()? {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id;
        Ok((hub, store))
    }
    #[test]
    fn actual_sdk_multicolumn_measurement_variance_styles_and_reverse_window() -> Result<()> {
        let (hub, store) = hub()?;
        let t = BASE + 10 * 10_000_003;
        let mut registry = SeriesRegistry::default();
        let sources = [PlotSource {
            entity_idx: 7,
            path: "/signals/pressure".into(),
            kind: PlotKind::Measurements,
        }];
        let at =
            hub.rich_series_window(&store, "recording", &sources, [t, t], 16, 9, &mut registry)?;
        assert_eq!(at.channels.len(), 2);
        assert_eq!(at.channels[0].style.unit, "Pa");
        let first = &at.tile.series[0];
        let band = first.band.as_ref().unwrap();
        assert_eq!(first.values, Some(vec![110.]));
        assert!((band.0[0] - (110. - 5_f32.sqrt())).abs() < 1e-5);
        let all = hub.rich_series_window(
            &store,
            "recording",
            &sources,
            [BASE, BASE + 159 * 10_000_003],
            16,
            9,
            &mut registry,
        )?;
        assert!(all.tile.series[0].times.len() <= 18);
        assert_eq!(all.channels[0].source_count, 160);
        let reverse =
            hub.rich_series_window(&store, "recording", &sources, [t, t], 16, 9, &mut registry)?;
        assert_eq!(at.tile, reverse.tile);
        let lines = [PlotSource {
            entity_idx: 8,
            path: "/signals/lines".into(),
            kind: PlotKind::Scalars,
        }];
        let clear = hub.rich_series_window(
            &store,
            "recording",
            &lines,
            [BASE, BASE + 159 * 10_000_003],
            32,
            10,
            &mut registry,
        )?;
        assert!(clear.channels.len() >= 4);
        assert!(
            clear
                .channels
                .iter()
                .any(|s| s.style.rgba == [255, 255, 48, 255])
        );
        assert!(
            clear
                .tile
                .series
                .iter()
                .all(|s| s.times.windows(2).all(|t| t[0] <= t[1]))
        );
        assert!(
            clear
                .tile
                .series
                .iter()
                .flat_map(|s| s.values.iter().flatten())
                .all(|v| v.is_finite())
        );
        Ok(())
    }
    #[test]
    fn keyset_logs_keep_distinct_same_timestamp_rows_severity_filters_and_document_clears()
    -> Result<()> {
        let (hub, store) = hub()?;
        let window = [BASE, BASE + 159 * 10_000_003];
        let paths = [(21, "/logs/controller".into())];
        let page = hub.text_log_page(
            &store,
            "recording",
            &paths,
            window,
            BASE,
            None,
            None,
            &LogFilter::default(),
            14,
        )?;
        assert_eq!(page.source_count, 168);
        assert_eq!(page.rows[0].cursor.time, page.rows[1].cursor.time);
        assert_ne!(page.rows[0].cursor.row_id, page.rows[1].cursor.row_id);
        let next = hub.text_log_page(
            &store,
            "recording",
            &paths,
            window,
            BASE,
            None,
            Some(&page.rows.last().unwrap().cursor),
            &LogFilter::default(),
            14,
        )?;
        assert!(next.rows[0].cursor > page.rows.last().unwrap().cursor);
        let previous = hub.text_log_page(
            &store,
            "recording",
            &paths,
            window,
            BASE,
            Some(&next.rows[0].cursor),
            None,
            &LogFilter::default(),
            14,
        )?;
        assert_eq!(
            previous.rows.iter().map(|r| &r.cursor).collect::<Vec<_>>(),
            page.rows.iter().map(|r| &r.cursor).collect::<Vec<_>>()
        );
        let mut filter = LogFilter::default();
        filter.levels.insert("ERROR".into());
        let error = hub.text_log_page(
            &store,
            "recording",
            &paths,
            window,
            BASE,
            None,
            None,
            &filter,
            256,
        )?;
        assert_eq!(error.rows.len(), 15);
        assert!(error.rows.iter().all(|r| r.level == "ERROR"));
        let docs = [
            (31, "/documents/static".into()),
            (32, "/documents/status".into()),
        ];
        assert_eq!(
            hub.text_documents_at(&store, "recording", BASE + 50 * 10_000_003, &docs)?
                .len(),
            2
        );
        let cleared = hub.text_documents_at(&store, "recording", BASE + 100 * 10_000_003, &docs)?;
        assert_eq!(cleared.len(), 1);
        assert_eq!(cleared[0].media_type, "text/markdown");
        assert_eq!(
            hub.text_documents_at(&store, "recording", BASE + 130 * 10_000_003, &docs)?
                .len(),
            2
        );
        Ok(())
    }
    #[test]
    #[cfg(feature = "ros")]
    fn negotiated_panel_parts_do_not_make_false_cards_and_legacy_keeps_evidence() -> Result<()> {
        let (mut hub, store) = hub()?;
        let time = BASE + 10 * 10_000_003;
        let legacy = hub.auxiliary_at(&store, "recording", time, &Default::default())?;
        assert!(
            legacy
                .iter()
                .any(|e| e.path == "/signals/pressure" && e.reason.is_some())
        );
        let panels = [
            "/signals/pressure".to_owned(),
            "/logs/controller".to_owned(),
            "/documents/static".to_owned(),
            "/documents/status".to_owned(),
        ]
        .into_iter()
        .collect();
        let converted = hub.auxiliary_at_with_panel_paths(
            &store,
            "recording",
            time,
            &Default::default(),
            10,
            2,
            None,
            &panels,
        )?;
        assert!(
            !converted
                .iter()
                .any(|e| panels.contains(&e.path) && e.reason.is_some())
        );
        Ok(())
    }
}
