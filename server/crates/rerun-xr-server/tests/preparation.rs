use anyhow::{Context, Result};
use rerun_xr_replay::preparation::ReplayProfile;
use rerun_xr_server::preparation::{PreparationOptions, PreparationSource};
use serde_json::json;

fn profile() -> ReplayProfile {
    ReplayProfile {
        schema: 1,
        name: "reference-test".into(),
        rates: json!({}),
        min_rates: 1.,
        budgets: json!({"max_points":1000}),
        max_minor: 1,
        extensions: [
            "entity_attachments",
            "multi_view",
            "recorded_blueprint",
            "retained_placements",
            "instance_poses",
            "typed_depth",
            "rich_series",
        ]
        .into_iter()
        .map(str::to_owned)
        .collect(),
        selected_views: None,
        resource_limits: json!({}),
    }
}

#[tokio::test]
async fn indexed_preparation_uses_original_rows_and_shared_extraction_without_a_socket()
-> Result<()> {
    let root =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("Explicit external test root")?;
    std::fs::create_dir_all(&root)?;
    let temporary = tempfile::tempdir_in(root)?;
    let source = temporary.path().join("source.rrd");
    {
        let recording =
            re_sdk::RecordingStreamBuilder::new("prepared-reference-test").save(&source)?;
        recording.set_time_sequence("frame", 0);
        recording.log(
            "/points",
            &re_sdk_types::archetypes::Points3D::new([[0., 0., 0.], [1., 2., 3.]]),
        )?;
        recording.set_time_sequence("frame", 10);
        recording.log(
            "/points",
            &re_sdk_types::archetypes::Points3D::new([[10., 0., 0.], [11., 2., 3.]]),
        )?;
        recording.flush_blocking()?;
    }
    let mut offline_profile = profile();
    offline_profile.rates["depth"] = json!(10);
    offline_profile.budgets["max_depth_px"] = json!(230_400);
    let mut prepared = PreparationSource::open(
        &source,
        None,
        offline_profile,
        PreparationOptions {
            cache: temporary.path().join("index"),
            memory_bytes: 512 * 1024 * 1024,
            chunk_bytes: 16 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    assert_eq!(prepared.resolved_profile().budgets["max_depth_px"], 230_400);
    let mut times = vec![];
    prepared.visit_source_times("frame", |time| {
        times.push(time);
        Ok(())
    })?;
    assert_eq!(times, [0, 10]);
    let initial = prepared.frame("frame", 0).await?;
    assert_eq!(initial.scene["class_rates"]["depth"], 10);
    let initial_scene = initial.scene.clone();
    let (canonical, anchors) = rerun_xr_replay::provenance::normalize_scene(&initial.scene, false)?;
    assert_eq!(
        rerun_xr_replay::provenance::materialize_scene(&canonical, &anchors, 0)?,
        initial.scene
    );
    let initial_blobs = initial
        .blobs()
        .map(|(id, bytes)| (id, bytes.to_vec()))
        .collect::<Vec<_>>();
    assert!(initial.blobs().any(|(_, bytes)| bytes.starts_with(b"PNTS")));
    drop(initial);
    let interior = prepared.frame("frame", 4).await?;
    assert_eq!(
        rerun_xr_replay::provenance::materialize_scene(&canonical, &anchors, 4)?,
        interior.scene
    );
    drop(interior);
    let later = prepared.frame("frame", 10).await?;
    assert_ne!(
        initial_blobs
            .iter()
            .map(|(id, bytes)| (*id, bytes.as_slice()))
            .collect::<Vec<_>>(),
        later.blobs().collect::<Vec<_>>()
    );
    drop(later);
    let repeated = prepared.frame("frame", 0).await?;
    assert_eq!(
        initial_blobs
            .iter()
            .map(|(id, bytes)| (*id, bytes.as_slice()))
            .collect::<Vec<_>>(),
        repeated.blobs().collect::<Vec<_>>()
    );
    assert_eq!(initial_scene, repeated.scene);
    assert!(prepared.frame("frame", 11).await.is_err());
    assert!(prepared.source_sha256().is_some());
    assert!(
        prepared
            .peak_source_bytes()
            .is_some_and(|bytes| bytes <= 512 * 1024 * 1024)
    );
    Ok(())
}

#[tokio::test]
#[ignore = "Authentic private Go2 source: set RERUN_XR_PREPARATION_SOURCE and explicit external test root"]
async fn authentic_go2_reference_frames_preserve_images_costmap_plots_and_reverse_identity()
-> Result<()> {
    let path = std::path::PathBuf::from(
        std::env::var_os("RERUN_XR_PREPARATION_SOURCE").context("Original Go2 recording")?,
    );
    let root =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("Explicit external test root")?;
    std::fs::create_dir_all(&root)?;
    let temporary = tempfile::tempdir_in(root)?;
    let mut quality = profile();
    quality.name = "original-go2-reference".into();
    quality.budgets = json!({"max_points":1000000});
    let mut source = PreparationSource::open(
        &path,
        None,
        quality,
        PreparationOptions {
            cache: temporary.path().join("index"),
            memory_bytes: 2 * 1024 * 1024 * 1024,
            chunk_bytes: 256 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    assert_eq!(
        source.source_sha256().as_deref(),
        Some("af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864")
    );
    let t = 1_792_351_400_732_557_000_i64;
    let first = source.frame("log_time", t).await?;
    let (canonical, anchors) = rerun_xr_replay::provenance::normalize_scene(&first.scene, true)?;
    assert_eq!(
        rerun_xr_replay::provenance::materialize_scene(&canonical, &anchors, t)?,
        first.scene
    );
    let entities = first.scene["entities"]
        .as_array()
        .context("Missing Go2 entities")?;
    assert!(
        entities
            .iter()
            .any(|e| e["kind"] == "image" && e["params"]["entity_path"] == "/world/color_image")
    );
    assert!(
        entities
            .iter()
            .any(|e| e["kind"] == "mesh" && e["params"]["entity_path"] == "/world/global_costmap")
    );
    assert_eq!(entities.iter().filter(|e| e["kind"] == "series").count(), 2);
    let mut scalar_channels = 0;
    for (_, bytes) in first
        .blobs()
        .filter(|(_, bytes)| bytes.starts_with(b"SERS"))
    {
        scalar_channels += rerun_xr_protocol::series::SeriesTile::decode(&bytes[24..])?
            .series
            .len();
    }
    assert_eq!(scalar_channels, 4);
    let framed_bytes = first.framed_bytes();
    let expected = first
        .blobs()
        .map(|(id, bytes)| (id, bytes.to_vec()))
        .collect::<Vec<_>>();
    let first_scene = first.scene.clone();
    drop(first);
    let next = source.frame("log_time", t + 1_000_000_000).await?;
    assert!(next.framed_bytes() > 0);
    drop(next);
    let reverse = source.frame("log_time", t).await?;
    assert_eq!(
        expected
            .iter()
            .map(|(id, bytes)| (*id, bytes.as_slice()))
            .collect::<Vec<_>>(),
        reverse.blobs().collect::<Vec<_>>()
    );
    assert_eq!(first_scene, reverse.scene);
    assert!(
        source
            .peak_source_bytes()
            .is_some_and(|bytes| bytes <= 2 * 1024 * 1024 * 1024)
    );
    eprintln!(
        "RERUN_XR_PREPARATION_GO2_PASS scalar_channels={scalar_channels} framed_bytes={framed_bytes} peak_source_bytes={}",
        source.peak_source_bytes().unwrap()
    );
    Ok(())
}

#[tokio::test]
async fn indexed_normalized_plots_match_original_source_rows_without_scene_extraction() -> Result<()>
{
    use std::collections::BTreeMap;
    type Streams = BTreeMap<(u32, String, String), BTreeMap<(i64, u128), Vec<u8>>>;
    let parent =
        std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("Explicit external test root")?;
    std::fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let messages = rerun_xr_ingest::rich_panels_fixture::fixture()?;
    let file = temporary.path().join("rich.rrd");
    std::fs::write(
        &file,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let eager = rerun_xr_ingest::open_rrd(&file)?;
    let store = eager
        .catalog()
        .into_iter()
        .find(|recording| recording.recording)
        .unwrap()
        .store_id;
    let mut prepared = PreparationSource::open(
        &file,
        Some(&store),
        profile(),
        PreparationOptions {
            cache: temporary.path().join("cache"),
            memory_bytes: 512 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let sources = prepared.plot_sources()?;
    assert!(sources.len() >= 3);
    let base = rerun_xr_ingest::rich_panels_fixture::BASE;
    let step = 10_000_003;
    let mut expected = Streams::new();
    eager.visit_normalized_plot_components(
        &store,
        "recording",
        &sources,
        [base, base + 159 * step],
        |descriptor, rows| {
            let stream = expected
                .entry((
                    descriptor.entity_idx,
                    descriptor.component,
                    descriptor.encoding,
                ))
                .or_default();
            for row in rows {
                let row = row?;
                stream.insert((row.time, row.row_id), row.values);
            }
            Ok(())
        },
    )?;
    let mut actual = Streams::new();
    for first in [0, 40, 80, 120] {
        prepared
            .visit_plot_components(
                "recording",
                [base + first * step, base + (first + 39) * step],
                &sources,
                |descriptor, rows| {
                    let stream = actual
                        .entry((
                            descriptor.entity_idx,
                            descriptor.component,
                            descriptor.encoding,
                        ))
                        .or_default();
                    for row in rows {
                        let row = row?;
                        if let Some(previous) =
                            stream.insert((row.time, row.row_id), row.values.clone())
                        {
                            assert_eq!(previous, row.values);
                        }
                    }
                    Ok(())
                },
            )
            .await?;
    }
    assert_eq!(
        actual, expected,
        "Indexed source normalization changed original row data/styles/clears"
    );
    assert!(
        prepared.frame("recording", base).await.is_err(),
        "Query-only source silently changed back to scene extraction"
    );
    assert!(prepared.peak_source_bytes().unwrap() <= 512 * 1024 * 1024);
    Ok(())
}

#[tokio::test]
async fn normalized_indexed_query_retains_ancestor_recursive_clear_rows() -> Result<()> {
    use re_sdk_types::archetypes as a;
    use rerun_xr_ingest::{normalized_plots::ComponentRow, rich_series::PlotSource};
    let parent = std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").context("External test root")?;
    std::fs::create_dir_all(&parent)?;
    let temporary = tempfile::tempdir_in(parent)?;
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("normalized-recursive-clear").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "signals/value",
        &a::SeriesLines::new().with_names(["before clear"]),
    )?;
    rec.log("signals/value", &a::Scalars::new([1.]))?;
    rec.set_time_sequence("frame", 5);
    rec.log("signals", &a::Clear::recursive())?;
    rec.set_time_sequence("frame", 10);
    rec.log("signals/value", &a::Scalars::new([2.]))?;
    rec.flush_blocking()?;
    let messages = memory.take();
    let path = temporary.path().join("source.rrd");
    std::fs::write(
        &path,
        re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
    )?;
    let mut source = PreparationSource::open(
        &path,
        None,
        profile(),
        PreparationOptions {
            cache: temporary.path().join("cache"),
            memory_bytes: 512 * 1024 * 1024,
            chunk_bytes: 64 * 1024 * 1024,
            allow_eager: false,
        },
    )
    .await?;
    let selected = source.plot_sources()?;
    assert_eq!(selected.len(), 1);
    let invalid = PlotSource {
        entity_idx: u32::MAX,
        path: "/other".into(),
        kind: selected[0].kind,
    };
    assert!(
        source
            .visit_plot_components("frame", [0, 10], &[invalid], |_, _| Ok(()))
            .await
            .is_err()
    );
    let mut clears = Vec::<ComponentRow>::new();
    source
        .visit_plot_components("frame", [0, 10], &selected, |descriptor, rows| {
            if descriptor.component == "RerunXR:effective_clear" {
                for row in rows {
                    clears.push(row?);
                }
            }
            Ok(())
        })
        .await?;
    assert_eq!(clears.len(), 1);
    assert_eq!(clears[0].time, 5);
    assert_eq!(clears[0].values, vec![1, 0, 0, 0, 1]);
    assert_ne!(clears[0].row_id, 0);
    Ok(())
}
