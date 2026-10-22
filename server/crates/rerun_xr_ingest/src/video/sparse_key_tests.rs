//! Synthetic SDK regression for the sparse marker layout emitted by pinned MP4/LeRobot.
use super::*;

pub(crate) fn fixture_with_first_key(first_key: bool) -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, memory) = re_sdk::RecordingStreamBuilder::new("sparse-video-keys").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("video", &a::VideoStream::new(c::VideoCodec::AV1))?;
    for frame in 0..90 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "video",
            &a::VideoStream::update_fields().with_sample(
                if frame == 0 || frame == 60 {
                    re_video::AV1_TEST_KEYFRAME
                } else {
                    re_video::AV1_TEST_INTER_FRAME
                }
                .to_vec(),
            ),
        )?;
        rec.flush_blocking()?;
    }
    // These deliberately have different/later RowIds than the same-time packets.
    for frame in [0, 60] {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "video",
            &a::VideoStream::update_fields().with_is_keyframe(frame != 0 || first_key),
        )?;
        rec.flush_blocking()?;
    }
    Ok(memory.take())
}
fn sparse_hub() -> Result<(StoreHub, String)> {
    sparse_hub_with_first_key(true)
}
fn sparse_hub_with_first_key(first_key: bool) -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for message in fixture_with_first_key(first_key)? {
        if matches!(message, re_log_msg::LogMsg::SetStoreInfo(_)) {
            let id = message.store_id().clone();
            let mut config = re_chunk_store::ChunkStoreConfig::from_env().unwrap_or_default();
            config.chunk_max_rows = 0;
            hub.recordings.entry(id.clone()).or_insert_with(|| {
                crate::Recording::from_db(re_entity_db::EntityDb::with_store_config(
                    id, true, config,
                ))
            });
        }
        hub.ingest(&message)?;
    }
    let id = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    Ok((hub, id))
}
#[test]
fn sparse_flags_seek_real_preceding_gop_and_continue_original_packets() -> Result<()> {
    let (mut hub, id) = sparse_hub()?;
    for target in [30, 59, 10, 85, 30, 60] {
        let batch = hub.video_seek(&id, "frame", "/video", target, 32, 1024 * 1024)?;
        let first = if target >= 60 { 60 } else { 0 };
        assert_eq!(batch.start_sample_index, first);
        assert_eq!(batch.target_pts, target);
        assert_eq!(batch.source_sample_count, 90);
        assert!(batch.samples.first().unwrap().keyframe);
        let mut samples = batch.samples;
        if batch.next_sample_index < 90 {
            samples.extend(
                hub.video_continue(
                    &id,
                    "frame",
                    "/video",
                    target,
                    batch.next_sample_index,
                    32,
                    1024 * 1024,
                )?
                .samples,
            );
        }
        for sample in samples {
            let keyframe = sample.pts == 0 || sample.pts == 60;
            assert_eq!(sample.keyframe, keyframe);
            assert_eq!(
                sample.data.as_slice(),
                if keyframe {
                    re_video::AV1_TEST_KEYFRAME
                } else {
                    re_video::AV1_TEST_INTER_FRAME
                }
            );
        }
    }
    Ok(())
}
#[test]
fn sparse_same_time_later_row_false_flag_overrides_detected_keyframe() -> Result<()> {
    let (mut hub, id) = sparse_hub_with_first_key(false)?;
    let first = hub.video_continue(&id, "frame", "/video", 85, 0, 1, 1024 * 1024)?;
    assert!(!first.samples[0].keyframe);
    assert_eq!(first.samples[0].data, re_video::AV1_TEST_KEYFRAME);
    assert!(
        hub.video_seek(&id, "frame", "/video", 30, 32, 1024 * 1024)
            .is_err()
    );
    let valid = hub.video_seek(&id, "frame", "/video", 85, 32, 1024 * 1024)?;
    assert_eq!(valid.start_sample_index, 60);
    assert!(valid.samples[0].keyframe);
    Ok(())
}
#[test]
fn sparse_flags_protect_whole_real_gop_from_history_gc() -> Result<()> {
    let (mut hub, id) = sparse_hub()?;
    let recording = hub.recordings.values_mut().next().unwrap();
    let protected = latest_gop_chunks(&recording.db)?;
    let sample = a::VideoStream::descriptor_sample().component;
    let name = TimelineName::from_static_str("frame");
    for chunk in recording.db.storage_engine().store().physical_chunks() {
        for (time, _) in chunk.iter_component_indices(name, sample) {
            assert_eq!(protected.contains(&chunk.id()), time.as_i64() >= 60);
        }
    }
    let events = recording
        .db
        .gc_with_options(&re_chunk_store::GarbageCollectionOptions {
            target: re_chunk_store::GarbageCollectionTarget::DropAtLeastBytes(u64::MAX),
            protect_latest: 1,
            protected_chunks: protected.into_iter().collect(),
            ..re_chunk_store::GarbageCollectionOptions::gc_everything()
        });
    recording.transforms.process_store_events(events.iter());
    drop(events);
    recording.video_cache = VideoCache::default();
    let after = hub.video_seek(&id, "frame", "/video", 89, 32, 1024 * 1024)?;
    assert_eq!(after.source_sample_count, 30);
    assert_eq!(
        after
            .samples
            .iter()
            .map(|sample| sample.pts)
            .collect::<Vec<_>>(),
        (60..90).collect::<Vec<_>>()
    );
    assert!(after.samples[0].keyframe);
    assert!(after.samples[1..].iter().all(|sample| !sample.keyframe));
    Ok(())
}
