//! Placement dependencies use their own source clocks, including transform-only
//! owners and retained geometry no longer present at the active cursor.
use crate::ClientSession;
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::{
    StoreHub,
    paging::{budget::PageTicket, plan::CompiledPage, source::PagedSource},
};
use std::collections::{BTreeMap, BTreeSet};

pub(crate) fn augment(
    client: &ClientSession,
    hub: &StoreHub,
    source: &PagedSource,
    plan: &mut CompiledPage,
    ticket: &PageTicket,
) -> Result<()> {
    if !client.placement_updates || !client.visible || plan.visible_paths.is_empty() {
        return Ok(());
    }
    let store = client.store.as_deref().context("No placement recording")?;
    rerun_xr_ingest::with_entity_rate_overrides(client.entity_rates.all(), || {
        let clocks =
            hub.transform_clock_plan(store, &client.timeline, client.time, client.transform_cap)?;
        let mut retained = BTreeMap::<String, BTreeSet<i64>>::new();
        for part in client.scene_parts.values() {
            let params = &part["params"];
            let Some(path) = params["entity_path"].as_str() else {
                continue;
            };
            if !plan.visible_paths.contains(path) {
                continue;
            }
            let kind = params["retained_kind"]
                .as_str()
                .or_else(|| part["kind"].as_str())
                .unwrap_or("");
            if !matches!(kind, "points" | "lines" | "skeleton" | "instances" | "mesh") {
                continue;
            }
            let times = retained.entry(path.into()).or_default();
            if let Some(time) = params["sample_t"]
                .as_i64()
                .or_else(|| params["sample_time"].as_i64())
            {
                times.insert(time);
            }
            for row in params["history_samples"].as_array().into_iter().flatten() {
                times.insert(
                    row["sample_time"]
                        .as_i64()
                        .context("Invalid retained original sample")?,
                );
            }
            ensure!(
                times.len() <= 4096,
                "Retained original samples exceed bound"
            );
        }
        source.placement_page_dependencies(hub, plan, &clocks, &retained, ticket)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::paging_session::{FileOwner, Worker};
    use re_sdk_types::archetypes as a;
    use rerun_xr_ingest::paging::budget::PageBudget;
    use std::{sync::Arc, time::Duration};

    async fn source() -> Result<(tempfile::TempDir, Arc<FileOwner>, ClientSession)> {
        let temp = tempfile::tempdir()?;
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("paged-placement-owner-clocks").memory()?;
        rec.disable_timeline("log_time");
        rec.disable_timeline("log_tick");
        for time in [0, 15] {
            rec.set_time_sequence("frame", time);
            rec.log("world/points", &a::Points3D::new([[time as f32, 0., 2.]]))?;
            rec.flush_blocking()?;
        }
        for time in 0..30 {
            rec.set_time_sequence("frame", time);
            if time == 26 {
                rec.log("world", &a::Clear::flat())?;
            } else {
                rec.log(
                    "world",
                    &a::Transform3D::from_translation([time as f32, 0., 0.]),
                )?;
            }
            rec.flush_blocking()?;
        }
        rec.flush_blocking()?;
        let path = temp.path().join("owner.rrd");
        std::fs::write(
            &path,
            re_log_encoding::rrd::Encoder::encode(storage.take().iter().map(Ok))?,
        )?;
        let owner = FileOwner::start(
            path,
            temp.path().join("cache"),
            PageBudget::new(1024 * 1024 * 1024)?,
        );
        tokio::time::timeout(Duration::from_secs(30), async {
            while !owner.finished() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await?;
        let client = owner.with_metadata(|hub| {
            let store = hub
                .catalog()
                .into_iter()
                .find(|s| s.recording)
                .context("No source")?
                .store_id;
            let mut client = ClientSession::default();
            client.activate(hub, store)?;
            client.timeline = "frame".into();
            client.time = 19;
            client.cap = 1;
            client.transform_cap = 3;
            client.wire_minor = 1;
            client.instance_poses = true;
            client.placement_updates = true;
            client.selection_enabled = true;
            Ok(client)
        })?;
        Ok((temp, owner, client))
    }
    #[tokio::test]
    async fn exact_owner_grids_clear_restart_repeat_and_independent_inspection() -> Result<()> {
        use crate::selection_session::Select;
        let (_temp, owner, mut client) = source().await?;
        let mut worker = Worker::new(owner.clone())?;
        // Sequence caps use ceil(30/hz) frame strides: owner7 selects
        // frame20 at cursor24, outside the class30/10/5 query grids.
        for (cursor, cap, owner_cap, expected) in [
            (19, 3, None, 10),
            (24, 30, Some(7), 20),
            (29, 30, Some(7), 27),
            (19, 3, None, 10),
        ] {
            client.time = cursor;
            client.transform_cap = cap;
            if !client.scene_parts.values().is_empty() {
                client.source_rate(crate::selection_session::Rate {
                    request_id: 122,
                    entity_idx: client.entities["/world"],
                    rate_class: "transforms".into(),
                    hz: owner_cap,
                })?;
            }
            worker.submit(client.clone(), vec![])?;
            let completed = tokio::time::timeout(Duration::from_secs(30), worker.results.recv())
                .await?
                .context("Worker ended")?;
            let prepared = completed.result?;
            let (presented, _) = worker.commit(prepared)?;
            worker.publication_ready();
            let point = presented
                .scene_parts
                .values()
                .into_iter()
                .find(|p| p["kind"] == "points")
                .context("No delivered points")?;
            assert_eq!(
                point["params"]["root_from_geometry"][9],
                expected as f64,
                "wrong owner grid at {cursor}: {} rates={:?}",
                point["params"]["transform_sources"],
                presented.entity_rates.all()
            );
            assert_eq!(
                point["params"]["sample_time"], 0,
                "W clock resampled child source"
            );
            let request = Select {
                request_id: 123,
                offer_id: None,
                view_id: 0,
                entity_idx: presented.entities["/world"],
                entity_path: "/world".into(),
                space_origin: Some("/".into()),
                sample_time: cursor,
                hit: None,
                rate_class: Some("transforms".into()),
            };
            let query = presented.selection_query_time(&request)?;
            assert_eq!(query, expected);
            client = presented;
            let store = client.store.clone().unwrap();
            let inspected =
                crate::paging_inspection::query(&owner, &store, "frame", query, "/world", |hub| {
                    client.selection(hub, request)
                })
                .await?;
            assert_eq!(inspected["component_query_time"], expected);
            let values = inspected["components"].as_array().unwrap();
            let translation = values
                .iter()
                .find(|c| {
                    c["component"]
                        .as_str()
                        .is_some_and(|s| s.contains("translation"))
                })
                .context("Missing owner translation")?;
            assert_eq!(
                translation["value"],
                serde_json::json!([expected as f64, 0., 0.]),
                "inspection showed newer current-cursor row"
            );
        }
        Ok(())
    }
    #[tokio::test]
    async fn retained_original_shape_rows_are_dependencies_without_visible_membership_expansion()
    -> Result<()> {
        use rerun_xr_ingest::paging::{budget::PageGeneration, snapshot::PageCache};
        let (_temp, owner, mut client) = source().await?;
        let mut worker = Worker::new(owner.clone())?;
        worker.submit(client.clone(), vec![])?;
        let prepared = tokio::time::timeout(Duration::from_secs(30), worker.results.recv())
            .await?
            .context("Worker ended")?
            .result?;
        (client, _) = worker.commit(prepared)?;
        worker.publication_ready();
        client.time = 29;
        client.cap = 30;
        client.transform_cap = 30;
        let source = owner.source().context("No paged source")?;
        let mut plan =
            owner.with_metadata(|hub| crate::paging_session::plan(&client, hub, &source))?;
        let original_membership = plan.visible_paths.clone();
        let ticket = PageGeneration::default().next();
        let mut cache = PageCache::new(source.clone(), 256 * 1024 * 1024)?;
        let mut before = cache.prepare(&plan, &ticket).await?;
        let store = client.store.clone().unwrap();
        let absent =
            before.run(|hub| hub.selection_at(&store, "frame", 0, "/world/points", None))?;
        assert!(
            absent["components"]
                .as_array()
                .unwrap()
                .iter()
                .all(|c| !c["component"].as_str().unwrap().contains("positions")),
            "fixture accidentally retained the old shape chunk"
        );
        drop(before);
        owner.with_metadata(|hub| augment(&client, hub, &source, &mut plan, &ticket))?;
        assert_eq!(
            plan.visible_paths, original_membership,
            "dependency pages expanded view membership"
        );
        let mut after = cache.prepare(&plan, &ticket).await?;
        let original =
            after.run(|hub| hub.selection_at(&store, "frame", 0, "/world/points", None))?;
        let positions = original["components"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["component"].as_str().unwrap().contains("positions"))
            .context("Original retained shape chunk was not loaded")?;
        assert_eq!(positions["value"], serde_json::json!([0., 0., 2.]));
        Ok(())
    }
}
