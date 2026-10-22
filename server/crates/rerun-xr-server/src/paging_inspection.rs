//! Independent offered-epoch source reads; no playback seek or worker cancellation.
use crate::paging_session::FileOwner;
use anyhow::{Context, Result};
use rerun_xr_ingest::{StoreHub, paging::snapshot::PageCache};
use std::sync::Arc;
/// Membership/offer expiry must be validated by the selection owner first.
/// The caller's offered sample time, not current cursor, selects original rows.
#[allow(clippy::too_many_arguments)]
pub(crate) async fn query<T>(
    owner: &Arc<FileOwner>,
    store: &str,
    timeline: &str,
    sample_time: i64,
    path: &str,
    operation: impl FnOnce(&StoreHub) -> Result<T>,
) -> Result<T> {
    let source = owner.source().context("Inspection source is not paged")?;
    let ticket = owner.source_ticket();
    let plan = owner.with_metadata(|metadata| {
        source.inspection_page_plan(metadata, store, timeline, sample_time, path, &ticket)
    })?;
    let mut cache = PageCache::new(source.clone(), source.budget.limit().min(256 * 1024 * 1024))?;
    let mut snapshot = cache.prepare(&plan, &ticket).await?;
    // Source pages are independently charged by PageCache. The bounded preview
    // DTO/formatting allowance stays admitted through the source call.
    let _preview = source.budget.reserve(2 * 1024 * 1024)?;
    snapshot.run(|hub| operation(hub))
}

/// Same charged snapshot pipeline as source inspection, but only exact current transform dependencies.
pub(crate) async fn navigation_pose(
    owner: &Arc<FileOwner>,
    store: &str,
    timeline: &str,
    cursor: i64,
    policy: &rerun_xr_adapters::navigation::NavigationFeedback,
    frame: &str,
    request_id: u64,
) -> Result<serde_json::Value> {
    let source = owner
        .source()
        .context("Navigation feedback source is not paged")?;
    let ticket = owner.source_ticket();
    let plan = owner.with_metadata(|metadata| {
        rerun_xr_ingest::paging::plan::PagePlan {
            store: store.into(),
            timeline: timeline.into(),
            cursor,
            entities: Vec::new(),
            origins: std::collections::BTreeSet::from([policy.pose_path.clone()]),
            class_caps: vec![30],
        }
        .compile(&source, metadata, &ticket)
    })?;
    let mut cache = PageCache::new(source.clone(), source.budget.limit().min(16 * 1024 * 1024))?;
    let mut snapshot = cache.prepare(&plan, &ticket).await?;
    let _response = source.budget.reserve(65536)?;
    snapshot.run(|hub| {
        crate::goal_feedback_session::observe(
            hub, store, timeline, cursor, policy, frame, request_id,
        )
    })
}

#[cfg(test)]
mod navigation_tests {
    use super::*;
    use rerun_xr_ingest::paging::budget::PageBudget;
    #[tokio::test]
    async fn transform_only_navigation_pages_exact_original_rows_and_reverse_queries() -> Result<()>
    {
        let directory = tempfile::tempdir()?;
        let file = directory.path().join("navigation.rrd");
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("navigation-paging-regression").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "/robot",
            &re_sdk_types::archetypes::Points3D::new([[999., 999., 999.]]),
        )?;
        rec.flush_blocking()?;
        for time in [0, 19, 180, 250, 300] {
            rec.set_time_sequence("frame", time);
            rec.log(
                "/robot",
                &re_sdk_types::archetypes::Transform3D::from_translation([time as f32, 0., 0.]),
            )?;
            rec.flush_blocking()?;
        }
        let messages = memory.take();
        let store = messages.first().unwrap().store_id().to_string();
        std::fs::write(
            &file,
            re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?,
        )?;
        let owner = FileOwner::start(
            file,
            directory.path().join("cache"),
            PageBudget::new(512 * 1024 * 1024)?,
        );
        tokio::time::timeout(std::time::Duration::from_secs(30), async {
            while !owner.finished() {
                tokio::time::sleep(std::time::Duration::from_millis(5)).await;
            }
        })
        .await?;
        let policy = rerun_xr_adapters::navigation::NavigationFeedback {
            timeline: "frame".into(),
            pose_path: "/robot".into(),
            planner_from_root: [
                1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
            ],
            distance_metres: 0.15,
            hold_seconds: 0.5,
            max_pose_age_seconds: 1.,
            seconds_per_tick: 1. / 30.,
        };
        let source = owner.source().context("Source unavailable")?;
        let ticket = owner.source_ticket();
        let plan = owner.with_metadata(|metadata| {
            rerun_xr_ingest::paging::plan::PagePlan {
                store: store.clone(),
                timeline: "frame".into(),
                cursor: 19,
                entities: Vec::new(),
                origins: std::collections::BTreeSet::from(["/robot".into()]),
                class_caps: vec![30],
            }
            .compile(&source, metadata, &ticket)
        })?;
        assert!(plan.visible_paths.is_empty());
        let mut cache = PageCache::new(source.clone(), 16 * 1024 * 1024)?;
        let mut snapshot = cache.prepare(&plan, &ticket).await?;
        snapshot.run(|hub| {
            let pose = hub.navigation_pose_at(&store, "frame", 19, "/robot")?;
            assert_eq!(pose.root_position, [19., 0., 0.]);
            let (_, recording) = hub
                .recordings()
                .find(|(id, _)| id.to_string() == store)
                .unwrap();
            let engine = recording.db.storage_engine();
            let point_chunks = engine.store().latest_at_relevant_chunks_for_components(
                re_chunk_store::ChunkTrackingMode::Report,
                &re_chunk_store::LatestAtQuery::new("frame".into(), 19),
                &re_log_types::EntityPath::from("/robot"),
                &[re_sdk_types::archetypes::Points3D::descriptor_positions().component],
            );
            assert!(
                point_chunks.chunks.is_empty(),
                "Co-hosted geometry must not enter feedback snapshot"
            );
            Ok(())
        })?;
        for (request, cursor) in [19, 250, 19, 300, 179, 180].into_iter().enumerate() {
            let result = navigation_pose(
                &owner,
                &store,
                "frame",
                cursor,
                &policy,
                "world",
                request as u64,
            )
            .await?;
            let original = [0, 19, 180, 250, 300]
                .into_iter()
                .filter(|t| *t <= cursor)
                .max()
                .unwrap();
            assert_eq!(result["source_time"], original);
            assert_eq!(result["cursor"], cursor);
            assert_eq!(
                result["planner_position"],
                serde_json::json!([original as f64, 0., 0.])
            );
        }
        owner.cancel();
        Ok(())
    }
}
