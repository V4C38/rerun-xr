//! AssetAudio uses the genuine latest blob row as temporal origin, never the cursor/grid.
use crate::StoreHub;
use anyhow::{Context as _, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt};
use re_sdk_types::{archetypes as a, components as c};
#[derive(Clone, Debug)]
pub struct AudioAsset {
    pub entity_idx: u32,
    pub path: String,
    pub sample_time: Option<i64>,
    pub source_row_id: String,
    pub identity: String,
    pub media_type: Option<String>,
    pub blob: Option<c::Blob>,
    pub reason: Option<String>,
}
impl StoreHub {
    /// At most eight currently visible source assets. Calling with no members performs no queries.
    /// Source Blob clones share Arrow storage and the caller retains its paging loan while staging.
    pub fn audio_assets_at(
        &self,
        store: &str,
        timeline: &str,
        cursor: i64,
        paths: &[(u32, String)],
    ) -> Result<Vec<AudioAsset>> {
        ensure!(paths.len() <= 8, "Audio voice budget exceeded (8)");
        if paths.is_empty() {
            return Ok(vec![]);
        }
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown audio recording")?;
        let native = recording.query_timelines();
        let (name, temporal) = native
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .map(|(n, k)| (*n, k.typ().is_temporal()))
            .or_else(|| {
                (native.is_empty() && timeline == crate::navigation::STATIC_TIMELINE).then(|| {
                    (
                        re_log_types::TimelineName::from_static_str(
                            crate::navigation::STATIC_TIMELINE,
                        ),
                        false,
                    )
                })
            })
            .context("Unknown audio timeline")?;
        let blob_component = a::AssetAudio::descriptor_blob().component;
        let media_component = a::AssetAudio::descriptor_media_type().component;
        let mut result = Vec::new();
        let mut seen = std::collections::BTreeSet::new();
        for (id, path) in paths {
            ensure!(
                path.len() <= 4096 && seen.insert(*id),
                "Invalid/duplicate audio source"
            );
            let ep = EntityPath::from(path.as_str());
            let latest = recording.db.latest_at(
                &LatestAtQuery::new(name, cursor),
                &ep,
                [blob_component, media_component],
            );
            let Some(unit) = latest.get(blob_component) else {
                continue;
            };
            let Some(raw) = latest.component_batch_raw(blob_component) else {
                continue;
            };
            if raw.is_empty() {
                continue;
            }
            let Some((time, row)) = unit.index(Some(&name)) else {
                continue;
            };
            let blobs = if raw.len() == 1 {
                latest.component_batch::<c::Blob>(blob_component)
            } else {
                None
            };
            let blob = blobs.as_ref().and_then(|v| v.first());
            let mut reason = if time == TimeInt::STATIC {
                Some("Static AssetAudio has no temporal playback origin".to_owned())
            } else if !temporal {
                Some("AssetAudio cannot play on a sequence timeline; select its recorded temporal clock".to_owned())
            } else {
                None
            };
            if raw.len() != 1 {
                reason = Some("AssetAudio blob must be singular".into());
            } else if blob.is_none() {
                reason = Some("Invalid AssetAudio blob component".into());
            } else if blob
                .is_some_and(|b| b.0.is_empty() || b.0.len() > rerun_xr_audio::MAX_ENCODED as usize)
            {
                reason = Some("AssetAudio must contain 1..64 MiB encoded bytes".into());
            }
            let raw_media = latest.component_batch_raw(media_component);
            if raw_media.as_ref().is_some_and(|v| v.len() > 1) {
                reason = Some("Audio media type must be singular".into());
            }
            let media = if raw_media.as_ref().is_none_or(|v| v.len() <= 1) {
                latest
                    .component_batch::<c::MediaType>(media_component)
                    .and_then(|v| v.first().cloned())
            } else {
                None
            };
            if media.as_ref().is_some_and(|v| v.0.len() > 128) {
                reason = Some("Audio media type exceeds bound".into());
            }
            if raw_media.as_ref().is_some_and(|v| v.len() == 1) && media.is_none() {
                reason = Some("Invalid Audio media type component".into());
            }
            let media = media.filter(|v| v.0.len() <= 128);
            result.push(AudioAsset {
                entity_idx: *id,
                path: path.clone(),
                sample_time: (time != TimeInt::STATIC).then_some(time.as_i64()),
                source_row_id: row.to_string(),
                identity: format!(
                    "audio:{store}:{path}:{row}:mime={:?}",
                    media.as_ref().map(|v| v.0.as_str())
                ),
                media_type: media.map(|v| v.0.as_str().to_owned()),
                blob: if reason.is_none() {
                    blob.cloned()
                } else {
                    None
                },
                reason,
            });
        }
        Ok(result)
    }
}
/// Synthetic exact-rate PCM WAV recording used by wire/client cancellation regressions.
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("synthetic-audio-regression").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    let wav = |sign: i16| {
        let frames = 120_003_u32;
        let len = frames * 4;
        let mut bytes = Vec::new();
        bytes.extend(b"RIFF");
        bytes.extend((36 + len).to_le_bytes());
        bytes.extend(b"WAVEfmt ");
        bytes.extend(16_u32.to_le_bytes());
        bytes.extend(1_u16.to_le_bytes());
        bytes.extend(2_u16.to_le_bytes());
        bytes.extend(48_000_u32.to_le_bytes());
        bytes.extend(192_000_u32.to_le_bytes());
        bytes.extend(4_u16.to_le_bytes());
        bytes.extend(16_u16.to_le_bytes());
        bytes.extend(b"data");
        bytes.extend(len.to_le_bytes());
        for i in 0..frames {
            let v = ((i % 251) as i16 - 125) * 100 * sign;
            bytes.extend(v.to_le_bytes());
            bytes.extend((-v).to_le_bytes());
        }
        bytes
    };
    let base = 1_700_000_000_000_000_001;
    for (offset, sign) in [(0, 1), (5_000_000_000, -1)] {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + offset),
        );
        rec.log(
            "audio/source",
            &a::AssetAudio::new(wav(sign)).with_media_type("audio/wav"),
        )?;
    }
    rec.set_time(
        "recording",
        re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + 3_000_000_000),
    );
    rec.log("audio", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    Ok(memory.take())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn static_only_navigation_keeps_original_untimed_asset_diagnostic() -> Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("synthetic-static-audio").memory()?;
        rec.log_static(
            "audio",
            &a::AssetAudio::new(vec![1, 2]).with_media_type("audio/wav"),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for row in memory.take() {
            hub.ingest(&row)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let clock = hub.timeline_info(&store)?.remove(0);
        assert!(clock.navigation.is_some());
        let source = hub
            .audio_assets_at(&store, &clock.name, 0, &[(1, "audio".into())])?
            .remove(0);
        assert!(
            source.sample_time.is_none()
                && source.blob.is_none()
                && source
                    .reason
                    .as_deref()
                    .is_some_and(|v| v.contains("Static"))
        );
        assert!(
            hub.audio_assets_at("not-a-store", "not-a-clock", 0, &[])?
                .is_empty()
        );
        Ok(())
    }
    #[test]
    fn media_hint_change_rebinds_decode_identity_without_inventing_blob_row() -> Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("synthetic-media-only-change").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(10),
        );
        rec.log(
            "audio",
            &a::AssetAudio::new(vec![1, 2]).with_media_type("audio/wav"),
        )?;
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(20),
        );
        rec.log(
            "audio",
            &a::AssetAudio::update_fields().with_media_type("audio/aac"),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for row in memory.take() {
            hub.ingest(&row)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let paths = [(3, "audio".into())];
        let a = hub
            .audio_assets_at(&store, "recording", 10, &paths)?
            .remove(0);
        let b = hub
            .audio_assets_at(&store, "recording", 20, &paths)?
            .remove(0);
        assert_ne!(a.identity, b.identity);
        assert_eq!(
            (&a.source_row_id, a.sample_time),
            (&b.source_row_id, b.sample_time)
        );
        assert_eq!(a.sample_time, Some(10));
        assert_eq!(b.media_type.as_deref(), Some("audio/aac"));
        Ok(())
    }
    #[test]
    fn malformed_asset_shapes_do_not_poison_valid_siblings() -> Result<()> {
        let (rec, memory) =
            re_sdk::RecordingStreamBuilder::new("synthetic-invalid-audio-shapes").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(10),
        );
        let mut malformed = a::AssetAudio::new(vec![1, 2]).with_media_type("audio/wav");
        let batch = malformed.blob.as_mut().unwrap();
        batch.array = re_chunk::external::arrow::compute::concat(&[
            batch.array.as_ref(),
            batch.array.as_ref(),
        ])?;
        rec.log("bad_blob", &malformed)?;
        let mut malformed = a::AssetAudio::new(vec![1, 2]).with_media_type("audio/wav");
        let batch = malformed.media_type.as_mut().unwrap();
        batch.array = re_chunk::external::arrow::compute::concat(&[
            batch.array.as_ref(),
            batch.array.as_ref(),
        ])?;
        rec.log("bad_media", &malformed)?;
        rec.log(
            "good",
            &a::AssetAudio::new(vec![1, 2]).with_media_type("audio/wav"),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for row in memory.take() {
            hub.ingest(&row)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|v| v.recording)
            .unwrap()
            .store_id;
        let sources = hub.audio_assets_at(
            &store,
            "recording",
            10,
            &[
                (1, "bad_blob".into()),
                (2, "bad_media".into()),
                (3, "good".into()),
            ],
        )?;
        assert_eq!(sources.len(), 3);
        assert!(sources[..2].iter().all(|v| {
            v.reason.as_deref().is_some_and(|r| r.contains("singular"))
                && v.blob.is_none()
                && v.sample_time == Some(10)
                && v.source_row_id.starts_with("row_")
        }));
        assert!(sources[2].reason.is_none() && sources[2].blob.is_some());
        Ok(())
    }
    #[test]
    fn original_blob_row_clear_reverse_and_no_static_or_sequence_audio() -> Result<()> {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("audio_source").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static(
            "static",
            &a::AssetAudio::new(vec![1, 2, 3]).with_media_type("audio/wav"),
        )?;
        let base = 1_700_000_000_000_000_001;
        for (offset, tick) in [(0, 0), (2_000_000_000, 1), (3_000_000_000, 2)] {
            rec.set_time(
                "recording",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + offset),
            );
            rec.set_time_sequence("frame", tick);
            if tick == 1 {
                rec.log("sound", &a::Clear::recursive())?;
            } else {
                rec.log(
                    "sound/music",
                    &a::AssetAudio::new(vec![tick as u8, 2, 3]).with_media_type("audio/aac"),
                )?;
            }
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for m in memory.take() {
            hub.ingest(&m)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let paths = vec![(1, "sound/music".to_owned())];
        let original = hub
            .audio_assets_at(&store, "recording", base + 1, &paths)?
            .remove(0);
        assert_eq!(original.sample_time, Some(base));
        assert_eq!(original.blob.unwrap().0.as_ref(), [0, 2, 3]);
        assert!(original.reason.is_none());
        assert!(
            hub.audio_assets_at(&store, "recording", base + 2_100_000_000, &paths)?
                .is_empty()
        );
        let replacement = hub
            .audio_assets_at(&store, "recording", base + 3_500_000_000, &paths)?
            .remove(0);
        assert_ne!(replacement.identity, original.identity);
        assert_eq!(replacement.sample_time, Some(base + 3_000_000_000));
        let repeated = hub
            .audio_assets_at(&store, "recording", base + 1, &paths)?
            .remove(0);
        assert_eq!(repeated.identity, original.identity);
        let sequence = hub.audio_assets_at(&store, "frame", 0, &paths)?.remove(0);
        assert!(sequence.blob.is_none() && sequence.reason.unwrap().contains("sequence"));
        let static_asset = hub
            .audio_assets_at(&store, "recording", base, &[(2, "static".into())])?
            .remove(0);
        assert!(
            static_asset.sample_time.is_none()
                && static_asset.blob.is_none()
                && static_asset.reason.unwrap().contains("Static")
        );
        assert!(
            hub.audio_assets_at(&store, "recording", base, &[])?
                .is_empty()
        );
        Ok(())
    }
}

#[cfg(all(test, feature = "ros"))]
mod authentic {
    use super::*;
    #[test]
    #[ignore = "requires the checksummed real CC0 Musopen performance exported on the external SSD"]
    fn ordinary_real_performance_bytes_original_row_and_authored_blueprint() -> Result<()> {
        use sha2::{Digest as _, Sha256};
        let path = std::env::var_os("RERUN_XR_AUDIO_CORPUS")
            .context("Set RERUN_XR_AUDIO_CORPUS to authentic SDK RRD")?;
        let hub = crate::open_rrd(std::path::Path::new(&path))?;
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .context("No recording")?
            .store_id;
        let clocks = hub.timeline_info(&store)?;
        let clock = clocks
            .iter()
            .find(|c| c.name == "recording")
            .context("Missing original source clock")?;
        assert_eq!(clock.range, [1_700_000_000_000_000_001; 2]);
        let asset = hub
            .audio_assets_at(
                &store,
                "recording",
                clock.range[0] + 1_000_000_000,
                &[(7, "music/toreador".into())],
            )?
            .remove(0);
        assert_eq!(asset.sample_time, Some(clock.range[0]));
        assert!(asset.source_row_id.starts_with("row_"));
        let blob = asset.blob.context("Missing original audio")?;
        assert_eq!(blob.0.len(), 4_417_384);
        assert_eq!(
            format!("{:x}", Sha256::digest(&blob.0[..])),
            "ed371d45933c5aaf95e705fb95ce37410727b96b2b3aaf6ad3cdb9f2bae54d43"
        );
        let blueprint = hub
            .recorded_blueprint(&store)?
            .context("Missing authored blueprint")?;
        assert_eq!(blueprint.views.len(), 1);
        let view = blueprint.views.values().next().unwrap();
        assert_eq!(view.wire_class, "Audio");
        let value = &view.settings["AudioPlayback"]["volume"];
        let volume = value
            .as_array()
            .and_then(|v| v.first())
            .unwrap_or(value)
            .as_f64()
            .context("Missing AudioPlayback.volume")?;
        assert!((volume - 0.7).abs() < 1e-6);
        // Reading derived playback metadata does not mutate native source timestamps/rows.
        assert_eq!(
            hub.timeline_info(&store)?
                .iter()
                .find(|c| c.name == "recording")
                .unwrap()
                .range,
            clock.range
        );
        Ok(())
    }
}

#[cfg(all(test, feature = "paging"))]
mod paging_tests;
