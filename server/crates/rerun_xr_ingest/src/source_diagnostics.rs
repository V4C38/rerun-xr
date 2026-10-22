//! Declared dataset media is not silently considered complete when the importer skips it.
use crate::StoreHub;
use anyhow::{Result, ensure};
use re_sdk_types::{archetypes as a, components as c};
use std::{io::Read, path::Path};
pub fn missing_dataset_video(hub: &mut StoreHub, dataset: &Path) -> Result<usize> {
    let metadata = dataset.join("meta/info.json");
    if !metadata.is_file() {
        return Ok(0);
    }
    let mut bytes = Vec::new();
    std::fs::File::open(metadata)?
        .take(4 * 1024 * 1024 + 1)
        .read_to_end(&mut bytes)?;
    ensure!(
        bytes.len() <= 4 * 1024 * 1024,
        "Dataset media declaration exceeds4MiB"
    );
    let value: serde_json::Value = serde_json::from_slice(&bytes)?;
    let Some(features) = value["features"].as_object() else {
        return Ok(0);
    };
    let declared = features
        .iter()
        .filter(|(_, v)| v["dtype"].as_str() == Some("video"))
        .map(|(name, _)| name.clone())
        .collect::<Vec<_>>();
    ensure!(
        declared.len() <= 256 && declared.iter().all(|s| s.len() <= 4096),
        "Declared dataset video feature allowance exceeded"
    );
    if declared.is_empty() {
        return Ok(0);
    }
    let mut plans = Vec::new();
    for (store, recording) in hub.recordings().filter(|(store, _)| store.is_recording()) {
        let engine = recording.db.storage_engine();
        let source = engine.store();
        let declared_paths = declared
            .iter()
            .map(|name| re_log_types::EntityPath::from(name.as_str()))
            .collect::<std::collections::BTreeSet<_>>();
        let sample = a::VideoStream::descriptor_sample().component;
        let timestamp = a::VideoFrameReference::descriptor_timestamp().component;
        // v2 emits AssetVideo/FrameReference; v3 emits actual VideoStream samples.
        // A static codec declaration or a component Clear is not imported media.
        let present = source
            .iter_physical_chunks()
            .filter(|chunk| declared_paths.contains(chunk.entity_path()))
            .filter(|chunk| {
                chunk
                    .iter_component::<c::VideoSample>(sample)
                    .any(|samples| samples.iter().any(|sample| !sample.0.is_empty()))
                    || chunk
                        .iter_component_offsets(timestamp)
                        .any(|span| span.len > 0)
            })
            .map(|chunk| chunk.entity_path().clone())
            .collect::<std::collections::BTreeSet<_>>();
        let missing = declared
            .iter()
            .filter(|name| !present.contains(&re_log_types::EntityPath::from(name.as_str())))
            .cloned()
            .collect::<Vec<_>>();
        if !missing.is_empty() {
            plans.push((store.clone(), missing));
            ensure!(
                plans.len() <= 4096,
                "Dataset import diagnostic recording allowance exceeded"
            );
        }
    }
    let count = plans.len();
    for (store, missing) in plans {
        let text=serde_json::json!({"kind":"source_import_diagnostic","derived":true,"original_store_id":store.to_string(),"declared_missing_video_features":missing,"reason":"Declared video has no imported VideoStream samples or VideoFrameReference rows in this episode. The pinned importer can require optional FFmpeg for some video conversions; unavailable source media can also cause this. See original host importer diagnostics. No camera frames have been generated."}).to_string();
        ensure!(
            text.len() <= 64 * 1024,
            "Dataset import diagnostic text exceeds64KiB"
        );
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("derived-source-import-diagnostics").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        let doc = a::TextDocument::new(text.clone());
        let provenance = re_sdk_types::AnyValues::default()
            .with_component::<c::Text>("rerunxr.source_import_diagnostic", [text]);
        rec.log_static(
            "/__source_import_diagnostics",
            &[
                &doc as &dyn re_types_core::AsComponents,
                &provenance as &dyn re_types_core::AsComponents,
            ],
        )?;
        rec.flush_blocking()?;
        for message in memory.take() {
            if let re_log_msg::LogMsg::ArrowMsg(_, data) = message {
                hub.ingest(&re_log_msg::LogMsg::ArrowMsg(store.clone(), data))?;
            }
        }
    }
    Ok(count)
}
#[cfg(test)]
mod tests {
    use super::*;
    use anyhow::Context as _;
    #[test]
    fn actual_streams_and_references_are_present_but_codec_only_or_empty_samples_are_missing()
    -> Result<()> {
        let dir = tempfile::tempdir()?;
        std::fs::create_dir(dir.path().join("meta"))?;
        std::fs::write(
            dir.path().join("meta/info.json"),
            r#"{"features":{"stream":{"dtype":"video"},"reference":{"dtype":"video"},"codec_only":{"dtype":"video"},"empty":{"dtype":"video"}}}"#,
        )?;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("synthetic-source-media-presence").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        for path in ["stream", "codec_only", "empty"] {
            rec.log_static(path, &a::VideoStream::new(c::VideoCodec::AV1))?;
        }
        rec.set_time_sequence("frame_index", 0);
        rec.log(
            "stream",
            &a::VideoStream::update_fields()
                .with_sample(re_video::AV1_TEST_KEYFRAME.to_vec())
                .with_is_keyframe(true),
        )?;
        rec.log(
            "empty",
            &a::VideoStream::update_fields().with_sample(Vec::<u8>::new()),
        )?;
        rec.log(
            "reference",
            &a::VideoFrameReference::new(c::VideoTimestamp::from(
                re_sdk_types::encodings::VideoTimestamp(0),
            )),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        assert_eq!(missing_dataset_video(&mut hub, dir.path())?, 1);
        let recording = hub.recordings().next().context("Missing original store")?.1;
        let text = a::TextDocument::descriptor_text().component;
        let latest = recording.db.latest_at(
            &re_chunk_store::LatestAtQuery::new("frame_index".into(), 0),
            &re_log_types::EntityPath::from("/__source_import_diagnostics"),
            [text],
        );
        let rows = latest
            .component_batch::<c::Text>(text)
            .context("Missing diagnostic")?;
        let diagnostic: serde_json::Value = serde_json::from_str(rows[0].0.as_str())?;
        assert_eq!(
            diagnostic["declared_missing_video_features"],
            serde_json::json!(["codec_only", "empty"])
        );
        // The real-source v3 fixture consists solely of streams; it must not get
        // a missing-media card just because there is no FrameReference archetype.
        std::fs::write(
            dir.path().join("meta/info.json"),
            r#"{"features":{"stream":{"dtype":"video"},"reference":{"dtype":"video"}}}"#,
        )?;
        assert_eq!(missing_dataset_video(&mut hub, dir.path())?, 0);
        Ok(())
    }
    #[test]
    fn missing_declared_media_is_static_derived_metadata_in_original_store() -> Result<()> {
        let dir = tempfile::tempdir()?;
        std::fs::create_dir(dir.path().join("meta"))?;
        std::fs::write(
            dir.path().join("meta/info.json"),
            r#"{"codebase_version":"v3.0","features":{"camera":{"dtype":"video"}}}"#,
        )?;
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("synthetic-missing-source-media").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static("/value", &a::Scalars::new([42.]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let original = hub
            .catalog()
            .into_iter()
            .find(|e| e.recording)
            .context("Missing recording")?
            .store_id;
        assert_eq!(missing_dataset_video(&mut hub, dir.path())?, 1);
        assert_eq!(hub.recordings().count(), 1);
        let recording = hub
            .recordings()
            .find(|(id, _)| id.to_string() == original)
            .unwrap()
            .1;
        let component = a::TextDocument::descriptor_text().component;
        let latest = recording.db.latest_at(
            &re_chunk_store::LatestAtQuery::new("irrelevant".into(), 0),
            &re_log_types::EntityPath::from("/__source_import_diagnostics"),
            [component],
        );
        let rows = latest
            .component_batch::<c::Text>(component)
            .context("Missing visible diagnostic")?;
        let value: serde_json::Value = serde_json::from_str(rows[0].0.as_str())?;
        assert_eq!(value["derived"], true);
        assert_eq!(value["original_store_id"], original);
        assert_eq!(
            value["declared_missing_video_features"],
            serde_json::json!(["camera"])
        );
        assert!(recording.db.timelines().is_empty());
        Ok(())
    }
}
