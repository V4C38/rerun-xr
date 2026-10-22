//! Encoded replay indexing. Original source PTS and DTS stay integer/native-clock values.
//! VideoStream has PTS=DTS by pinned SDK contract; MP4 retains its distinct decode order.
mod transcode;
use crate::{Recording, StoreHub};
use anyhow::{Context, Result, bail, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimeInt, TimelineName};
use re_sdk_types::{archetypes as a, components as c};
use re_video::{GopStartDetection, Time, Timescale, VideoCodec, VideoDataDescription};
use rerun_xr_protocol::video::Codec;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};
pub use transcode::{VideoDecodeJob, VideoJpeg};
const MAX_ASSET_BYTES: usize = 256 * 1024 * 1024;
const MAX_INDEX_SAMPLES: usize = 1_000_000;
const MAX_BATCH_BYTES: usize = 64 * 1024 * 1024;
const MAX_BATCH_SAMPLES: usize = 4096;
#[derive(Clone, Debug)]
pub struct EncodedVideoSample {
    pub pts: i64,
    pub dts: i64,
    pub keyframe: bool,
    pub data: Vec<u8>,
}
#[derive(Clone, Debug)]
pub struct VideoBatch {
    pub path: String,
    pub source_path: String,
    pub kind: String,
    pub source_identity: String,
    pub codec: Codec,
    pub codec_string: String,
    pub config: Vec<u8>,
    pub csd0: Vec<u8>,
    pub csd1: Vec<u8>,
    pub width: u16,
    pub height: u16,
    pub timescale: u64,
    pub target_pts: i64,
    pub max_reorder_frames: u32,
    pub start_sample_index: usize,
    pub next_sample_index: usize,
    pub source_sample_count: usize,
    pub eof: bool,
    pub samples: Vec<EncodedVideoSample>,
}
#[derive(Clone, Debug)]
pub struct VideoEntity {
    pub path: String,
    pub source_path: String,
    pub kind: String,
    pub codec: Option<Codec>,
    pub width: u16,
    pub height: u16,
    pub timescale: u64,
    pub target_pts: i64,
    pub source_identity: String,
    pub source_sample_count: usize,
    pub source_hz: f64,
    pub sample_time: i64,
    pub reason: Option<String>,
}
#[derive(Default)]
pub(crate) struct VideoCache {
    assets: BTreeMap<String, Arc<Asset>>,
    bytes: usize,
    generation: Option<re_chunk_store::ChunkStoreGeneration>,
    streams: BTreeMap<String, Arc<StreamIndex>>,
    stream_bytes: usize,
}
impl VideoCache {
    pub(crate) fn resident_bytes(&self) -> usize {
        self.bytes.saturating_add(self.stream_bytes)
    }
}

struct StreamIndex {
    rows: Arc<Vec<StreamRow>>,
    details: re_video::VideoEncodingDetails,
    first_id: String,
    clock: TimelineName,
    temporal: bool,
}
struct Asset {
    description: VideoDataDescription,
    blob: c::Blob,
    bytes: usize,
}
#[derive(Clone, Copy)]
struct StreamRow {
    time: i64,
    pts: i64,
    keyframe: bool,
}
struct Index {
    path: String,
    source_path: String,
    kind: String,
    identity: String,
    codec: Codec,
    details: re_video::VideoEncodingDetails,
    timescale: u64,
    target: i64,
    asset: Option<Arc<Asset>>,
    #[cfg(feature = "paging")]
    paged: Option<Arc<crate::paging::video_index::VideoSelection>>,
    rows: Arc<Vec<StreamRow>>,
}
/// Decoder-ready Annex-B parameter sets, not AVCC/HVCC container records.
pub fn codec_configuration(codec: Codec, data: &[u8]) -> (Vec<u8>, Vec<u8>) {
    if !matches!(codec, Codec::H264 | Codec::H265) {
        return (Vec::new(), Vec::new());
    }
    let mut csd0 = Vec::new();
    let mut csd1 = Vec::new();
    let mut append = |nal: &[u8]| {
        if nal.is_empty() {
            return;
        }
        let kind = if codec == Codec::H265 {
            (nal[0] >> 1) & 63
        } else {
            nal[0] & 31
        };
        let output = match (codec, kind) {
            (Codec::H264, 7) => Some(&mut csd0),
            (Codec::H264, 8) => Some(&mut csd1),
            (Codec::H265, 32..=34) => Some(&mut csd0),
            _ => None,
        };
        if let Some(output) = output {
            output.extend([0, 0, 0, 1]);
            output.extend(nal);
        }
    };
    let mut previous = None;
    let mut i = 0;
    while i + 3 <= data.len() {
        let length = if data[i..].starts_with(&[0, 0, 0, 1]) {
            4
        } else if data[i..].starts_with(&[0, 0, 1]) {
            3
        } else {
            0
        };
        if length > 0 {
            if let Some(start) = previous {
                append(&data[start..i]);
            }
            previous = Some(i + length);
            i += length;
        } else {
            i += 1;
        }
    }
    if let Some(start) = previous {
        append(&data[start..]);
    }
    (csd0, csd1)
}
fn preflight_mp4(bytes: &[u8]) -> Result<()> {
    fn boxes(bytes: &[u8], depth: usize, visited: &mut usize) -> Result<()> {
        ensure!(depth <= 16, "MP4 box nesting exceeds bounded parser depth");
        let mut offset = 0;
        while offset < bytes.len() {
            *visited += 1;
            ensure!(*visited <= 100_000, "MP4 box count exceeds source budget");
            ensure!(bytes.len() - offset >= 8, "Truncated MP4 box header");
            let small = u32::from_be_bytes(bytes[offset..offset + 4].try_into()?) as usize;
            let (kind, header) = (
                &bytes[offset + 4..offset + 8],
                if small == 1 { 16 } else { 8 },
            );
            let size = if small == 0 {
                bytes.len() - offset
            } else if small == 1 {
                ensure!(bytes.len() - offset >= 16, "Truncated extended MP4 box");
                usize::try_from(u64::from_be_bytes(
                    bytes[offset + 8..offset + 16].try_into()?,
                ))?
            } else {
                small
            };
            ensure!(
                size >= header && size <= bytes.len() - offset,
                "MP4 box size exceeds source"
            );
            let payload = &bytes[offset + header..offset + size];
            if matches!(
                kind,
                b"moov" | b"trak" | b"mdia" | b"minf" | b"stbl" | b"edts" | b"dinf" | b"mvex"
            ) {
                boxes(payload, depth + 1, visited)?;
            }
            if matches!(kind, b"stsz" | b"stz2") {
                ensure!(payload.len() >= 12, "Truncated MP4 sample size table");
                ensure!(
                    u32::from_be_bytes(payload[8..12].try_into()?) as usize <= MAX_INDEX_SAMPLES,
                    "MP4 source exceeds one million samples before allocation"
                );
            }
            if matches!(
                kind,
                b"stts" | b"ctts" | b"stss" | b"stsc" | b"stco" | b"co64"
            ) {
                ensure!(payload.len() >= 8, "Truncated MP4 index table");
                let count = u32::from_be_bytes(payload[4..8].try_into()?) as usize;
                ensure!(
                    count <= MAX_INDEX_SAMPLES,
                    "MP4 index table exceeds allocation budget"
                );
                if matches!(kind, b"stts" | b"ctts") {
                    ensure!(
                        count <= payload[8..].len() / 8,
                        "MP4 timing index length mismatch"
                    );
                    let total: usize = payload[8..]
                        .chunks_exact(8)
                        .take(count)
                        .map(|entry| u32::from_be_bytes(entry[..4].try_into().unwrap()) as usize)
                        .sum();
                    ensure!(
                        total <= MAX_INDEX_SAMPLES,
                        "MP4 timing index exceeds sample allocation budget"
                    );
                }
            }
            offset += size;
        }
        Ok(())
    }
    boxes(bytes, 0, &mut 0)
}
fn wire_codec(codec: &VideoCodec) -> Result<Codec> {
    Ok(match codec {
        VideoCodec::H264 => Codec::H264,
        VideoCodec::H265 => Codec::H265,
        VideoCodec::AV1 => Codec::Av1,
        VideoCodec::VP8 => Codec::Vp8,
        VideoCodec::VP9 => Codec::Vp9,
        _ => bail!("Image sequences are not encoded video streams"),
    })
}
fn source_codec(codec: c::VideoCodec) -> VideoCodec {
    match codec {
        c::VideoCodec::H264 => VideoCodec::H264,
        c::VideoCodec::H265 => VideoCodec::H265,
        c::VideoCodec::AV1 => VideoCodec::AV1,
        c::VideoCodec::VP8 => VideoCodec::VP8,
        c::VideoCodec::VP9 => VideoCodec::VP9,
    }
}
fn timescale_units(timescale: Timescale) -> Result<u64> {
    let value = (1e9 / Time(1_000_000_000).into_secs(timescale)).round();
    ensure!(
        value.is_finite() && value > 0. && value <= u64::MAX as f64,
        "Invalid video timescale"
    );
    Ok(value as u64)
}
/// Integer rational conversion; source clocks never pass through epoch-sized floats.
fn rounded_ratio(numerator: i128, denominator: i128) -> i128 {
    let quotient = numerator / denominator;
    let remainder = numerator % denominator;
    if remainder.abs() * 2 >= denominator {
        quotient + numerator.signum()
    } else {
        quotient
    }
}
pub fn nanos_to_ticks(ns: i64, timescale: u64) -> Result<i64> {
    ensure!(
        timescale > 0,
        "Sequence video has no nanosecond clock conversion"
    );
    let n = i128::from(ns)
        .checked_mul(i128::from(timescale))
        .context("Video timestamp overflow")?;
    i64::try_from(rounded_ratio(n, 1_000_000_000)).context("Video timestamp exceeds i64")
}
pub fn ticks_to_nanos(ticks: i64, timescale: u64) -> Result<i64> {
    ensure!(
        timescale > 0,
        "Sequence video has no nanosecond clock conversion"
    );
    i64::try_from(rounded_ratio(
        i128::from(ticks) * 1_000_000_000,
        i128::from(timescale),
    ))
    .context("Video timestamp exceeds i64 nanoseconds")
}
fn timeline(recording: &Recording, name: &str) -> Result<(TimelineName, bool)> {
    let all = recording.query_timelines();
    all.iter()
        .find(|(n, _)| n.as_str() == name)
        .map(|(n, t)| (*n, t.typ().is_temporal()))
        .context("Unknown timeline")
}
fn component_times(
    recording: &Recording,
    timeline: TimelineName,
    path: &EntityPath,
    component: re_types_core::ComponentIdentifier,
) -> Result<BTreeSet<i64>> {
    let mut times = BTreeSet::new();
    for chunk in recording
        .db
        .storage_engine()
        .store()
        .physical_chunks()
        .filter(|c| c.entity_path() == path)
    {
        for (t, _) in chunk.iter_component_indices(timeline, component) {
            if t != TimeInt::STATIC {
                times.insert(t.as_i64());
                ensure!(
                    times.len() <= MAX_INDEX_SAMPLES,
                    "Video index exceeds one million samples"
                );
            }
        }
    }
    Ok(times)
}
fn clear_bounds(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    cursor: i64,
) -> Result<(i64, i64)> {
    let clear = a::Clear::descriptor_is_recursive().component;
    let mut low = i64::MIN;
    let mut high = i64::MAX;
    let mut ancestor = Some(path.clone());
    while let Some(current) = ancestor {
        for t in component_times(recording, name, &current, clear)? {
            let q = recording
                .db
                .latest_at(&LatestAtQuery::new(name, t), &current, [clear]);
            let recursive = q
                .component_batch::<re_types_core::components::ClearIsRecursive>(clear)
                .is_some_and(|v| {
                    v.first().is_some_and(|v| {
                        *v == re_types_core::components::ClearIsRecursive(true.into())
                    })
                });
            if current == *path || recursive {
                if t <= cursor {
                    low = low.max(t);
                } else {
                    high = high.min(t);
                }
            }
        }
        ancestor = current.parent();
    }
    Ok((low, high))
}
/// GC must retain the most recent complete interframe dependency chain, not only the newest sample.
/// All clocks are considered; physical chunks are retained once even when samples carry multiple.
pub(crate) fn latest_gop_chunks(
    db: &re_entity_db::EntityDb,
) -> Result<std::collections::HashSet<re_chunk::ChunkId>> {
    let sample = a::VideoStream::descriptor_sample().component;
    let codec_component = a::VideoStream::descriptor_codec().component;
    let key = a::VideoStream::descriptor_is_keyframe().component;
    let mut paths = std::collections::BTreeSet::new();
    for chunk in db.storage_engine().store().physical_chunks() {
        if chunk
            .component_descriptors()
            .any(|descriptor| descriptor.component == sample)
        {
            paths.insert(chunk.entity_path().clone());
        }
    }
    ensure!(
        paths.len() <= 256,
        "Live video protection exceeds256source paths"
    );
    let mut protected = std::collections::HashSet::new();
    for path in paths {
        for name in db.timelines().into_keys() {
            let mut indices = std::collections::BTreeMap::<i64, Vec<re_chunk::ChunkId>>::new();
            for chunk in db
                .storage_engine()
                .store()
                .physical_chunks()
                .filter(|chunk| chunk.entity_path() == &path)
            {
                for (time, _) in chunk
                    .iter_component_indices(name, sample)
                    .filter(|(time, _)| !time.is_static())
                {
                    indices.entry(time.as_i64()).or_default().push(chunk.id());
                    ensure!(
                        indices.len() <= MAX_INDEX_SAMPLES,
                        "Live video protection index exceeds source limit"
                    );
                }
            }
            let Some((&newest, _)) = indices.last_key_value() else {
                continue;
            };
            let current_time = db
                .time_range_for(&name)
                .map_or(newest, |range| range.max().as_i64());
            let current_query = LatestAtQuery::new(name, current_time);
            if db
                .latest_at(&current_query, &path, [sample])
                .component_batch_raw(sample)
                .is_none_or(|samples| samples.is_empty())
            {
                continue;
            }
            let clear = a::Clear::descriptor_is_recursive().component;
            let mut ancestor = Some(path.clone());
            let mut lifetime_start = i64::MIN;
            while let Some(parent) = ancestor {
                let value = db.latest_at(&current_query, &parent, [clear]);
                let recursive = value
                    .component_batch::<re_types_core::components::ClearIsRecursive>(clear)
                    .is_some_and(|values| values.first().is_some_and(|value| bool::from(value.0)));
                if (parent == path || recursive)
                    && let Some((time, _)) =
                        value.get(clear).and_then(|chunk| chunk.index(Some(&name)))
                    && !time.is_static()
                {
                    lifetime_start = lifetime_start.max(time.as_i64());
                }
                ancestor = parent.parent();
            }
            let present = db.latest_at(
                &LatestAtQuery::new(name, newest),
                &path,
                [sample, codec_component],
            );
            let Some(codec) = present
                .component_batch::<c::VideoCodec>(codec_component)
                .and_then(|codes| codes.first().copied())
                .map(source_codec)
            else {
                continue;
            };
            let mut bytes = 0usize;
            let mut pending = std::collections::HashSet::new();
            for (&time, chunks) in indices.iter().rev() {
                if time < lifetime_start {
                    break;
                }
                let value = db.latest_at(&LatestAtQuery::new(name, time), &path, [sample, key]);
                let Some(samples) = value
                    .component_batch::<c::VideoSample>(sample)
                    .filter(|v| !v.is_empty())
                else {
                    break;
                };
                let data = &samples[0].0;
                bytes = bytes.saturating_add(data.len());
                // A GOP beyond the negotiated VSMP window cannot be delivered as a seek anyway.
                // Keep the newest sample protected normally, and wait for a new usable keyframe.
                if bytes > MAX_BATCH_BYTES {
                    break;
                }
                pending.extend(chunks.iter().copied());
                let detected = re_video::detect_gop_start(data, codec.clone())
                    .is_ok_and(|gop| gop.is_start_of_gop());
                let declared_here = value
                    .get(key)
                    .and_then(|chunk| chunk.index(Some(&name)))
                    .is_some_and(|(source_time, _)| {
                        source_time.is_static() || source_time.as_i64() == time
                    });
                let declared = declared_here
                    && value
                        .component_batch::<c::IsKeyframe>(key)
                        .is_some_and(|keys| keys.first().is_some_and(|key| key.0.0));
                if declared || detected {
                    protected.extend(pending);
                    break;
                }
            }
        }
    }
    Ok(protected)
}

fn index(
    recording: &mut Recording,
    name: TimelineName,
    temporal: bool,
    path: &EntityPath,
    cursor: i64,
) -> Result<Index> {
    let query = LatestAtQuery::new(name, cursor);
    let timestamp = a::VideoFrameReference::descriptor_timestamp().component;
    let reference = a::VideoFrameReference::descriptor_video_reference().component;
    let source = recording.db.latest_at(&query, path, [timestamp, reference]);
    let reference_time = source
        .component_batch::<c::VideoTimestamp>(timestamp)
        .and_then(|v| v.first().map(|v| v.0.0));
    let source_path = source
        .component_batch::<c::EntityPath>(reference)
        .and_then(|v| v.first().map(|v| EntityPath::from(v.0.as_str())))
        .unwrap_or_else(|| path.clone());
    let blob_component = a::AssetVideo::descriptor_blob().component;
    let media_component = a::AssetVideo::descriptor_media_type().component;
    let asset_query =
        recording
            .db
            .latest_at(&query, &source_path, [blob_component, media_component]);
    if let Some(blobs) = asset_query
        .component_batch::<c::Blob>(blob_component)
        .filter(|v| !v.is_empty())
    {
        ensure!(blobs.len() == 1, "AssetVideo blob must be singular");
        let blob = blobs[0].clone();
        ensure!(
            !blob.0.is_empty() && blob.0.len() <= MAX_ASSET_BYTES,
            "AssetVideo exceeds bounded 256MiB source limit"
        );
        let row = asset_query
            .get(blob_component)
            .and_then(|c| c.index(Some(&name)))
            .context("Missing AssetVideo row identity")?
            .1;
        let identity = format!("asset:{source_path}:{row}");
        let asset = if let Some(found) = recording.video_cache.assets.get(&identity) {
            found.clone()
        } else {
            let media = asset_query
                .component_batch::<c::MediaType>(media_component)
                .unwrap_or_default();
            ensure!(media.len() <= 1, "Video media type must be singular");
            let media = media.first().map(|m| m.0.as_str()).unwrap_or("video/mp4");
            preflight_mp4(&blob.0)?;
            let description =
                VideoDataDescription::load_from_bytes(&blob.0, media, &source_path.to_string())?;
            ensure!(
                description.samples.iter().count() <= MAX_INDEX_SAMPLES,
                "MP4 sample index exceeds one million rows"
            );
            description.sanity_check().map_err(anyhow::Error::msg)?;
            let bytes = blob.0.len() + description.samples.iter().count() * 160;
            ensure!(
                bytes <= MAX_ASSET_BYTES,
                "MP4 source and index exceed 256MiB cache limit"
            );
            while recording.video_cache.assets.len() >= 4
                || recording.video_cache.bytes + bytes > MAX_ASSET_BYTES
            {
                let key = recording
                    .video_cache
                    .assets
                    .keys()
                    .next()
                    .cloned()
                    .context("Video cache admission failed")?;
                let removed = recording.video_cache.assets.remove(&key).unwrap();
                recording.video_cache.bytes -= removed.bytes;
            }
            let asset = Arc::new(Asset {
                description,
                blob,
                bytes,
            });
            recording.video_cache.bytes += bytes;
            recording
                .video_cache
                .assets
                .insert(identity.clone(), asset.clone());
            asset
        };
        let details = asset
            .description
            .encoding_details
            .clone()
            .context("MP4 has no codec configuration")?;
        let timescale = timescale_units(
            asset
                .description
                .timescale
                .context("MP4 has no timescale")?,
        )?;
        let target = nanos_to_ticks(
            reference_time.context("AssetVideo needs a VideoFrameReference timestamp")?,
            timescale,
        )?;
        let target = asset
            .description
            .samples
            .iter()
            .filter_map(|s| s.sample())
            .map(|s| s.presentation_timestamp.0)
            .filter(|&pts| pts <= target)
            .max()
            .context("Video reference precedes first presentation sample")?;
        return Ok(Index {
            path: path.to_string(),
            source_path: source_path.to_string(),
            kind: "asset".into(),
            identity,
            codec: wire_codec(&asset.description.codec)?,
            details,
            timescale,
            target,
            asset: Some(asset),
            #[cfg(feature = "paging")]
            paged: None,
            rows: Arc::new(Vec::new()),
        });
    }
    let sample_component = a::VideoStream::descriptor_sample().component;
    let codec_component = a::VideoStream::descriptor_codec().component;
    let key_component = a::VideoStream::descriptor_is_keyframe().component;
    let present = recording
        .db
        .latest_at(&query, &source_path, [sample_component, codec_component]);
    ensure!(
        present
            .component_batch_raw(sample_component)
            .is_some_and(|v| !v.is_empty()),
        "Video stream unavailable at cursor (not present or cleared)"
    );
    let codes = present
        .component_batch::<c::VideoCodec>(codec_component)
        .context("VideoStream needs codec")?;
    ensure!(codes.len() == 1, "Video codec must be singular");
    let codec = source_codec(codes[0]);
    #[cfg(feature = "paging")]
    if let Some(scope) = crate::paging::context::current(&recording.db.store_id().to_string()) {
        let selected = scope
            .video
            .select(
                &recording.db.store_id().to_string(),
                name.as_str(),
                &source_path.to_string(),
                cursor,
                reference_time,
                &scope.ticket,
            )?
            .context("Video stream unavailable at cursor (not present or cleared)")?;
        let selected = Arc::new(selected);
        ensure!(
            wire_codec(&codec)? as u8 == selected.codec,
            "Indexed codec differs from source component"
        );
        return Ok(Index {
            path: path.to_string(),
            source_path: source_path.to_string(),
            kind: "stream".into(),
            identity: format!(
                "stream:{source_path}:{}:{}:{codec:?}",
                selected.first_row, selected.clock
            ),
            codec: wire_codec(&codec)?,
            details: selected.details.clone(),
            timescale: if selected.temporal { 1_000_000_000 } else { 0 },
            target: selected.target_pts,
            asset: None,
            rows: Arc::new(Vec::new()),
            paged: Some(selected),
        });
    }
    let (low, high) = clear_bounds(recording, name, &source_path, cursor)?;
    let target = reference_time.unwrap_or(cursor);
    let generation = recording.db.generation();
    if recording.video_cache.generation != Some(generation) {
        recording.video_cache.streams.clear();
        recording.video_cache.stream_bytes = 0;
        recording.video_cache.generation = Some(generation);
    }
    let cache_key = format!("{name}:{source_path}:{low}:{high}:{codec:?}");
    let stream = if let Some(stream) = recording.video_cache.streams.get(&cache_key) {
        stream.clone()
    } else {
        let times = component_times(recording, name, &source_path, sample_component)?;
        let mut details = None;
        let mut rows = Vec::new();
        let mut first_id = String::new();
        let mut source_clock = None;
        let available = recording.db.timelines();
        for t in times.range(low..high).copied() {
            let q = recording.db.latest_at(
                &LatestAtQuery::new(name, t),
                &source_path,
                [sample_component, codec_component, key_component],
            );
            let Some(samples) = q
                .component_batch::<c::VideoSample>(sample_component)
                .filter(|v| !v.is_empty())
            else {
                continue;
            };
            ensure!(
                samples.len() == 1,
                "Video samples must be singular per source timestamp"
            );
            let data = &samples[0].0;
            ensure!(
                !data.is_empty() && data.len() <= MAX_BATCH_BYTES - 16,
                "Video sample exceeds VSMP source limit"
            );
            let current_codec = q
                .component_batch::<c::VideoCodec>(codec_component)
                .and_then(|v| v.first().copied())
                .context("Missing video codec at sample")?;
            ensure!(
                source_codec(current_codec) == codec,
                "Codec changes within a VideoStream lifetime require a Clear boundary"
            );
            let detected = re_video::detect_gop_start(data, codec.clone())?;
            let detected_key = detected.is_start_of_gop();
            if let GopStartDetection::StartOfGop(d) = detected {
                if let Some(previous) = &details {
                    ensure!(
                        previous == &d,
                        "Video configuration changes within one lifetime require a Clear boundary"
                    );
                } else {
                    details = Some(d);
                }
            }
            let keys = q
                .component_batch::<c::IsKeyframe>(key_component)
                .unwrap_or_default();
            ensure!(keys.len() <= 1, "Video keyframe flag must be singular");
            // Upstream MP4/LeRobot emits sparse keyframe marker rows separately.
            // A temporal marker describes that sample time, not every later packet.
            let declared_here = q
                .get(key_component)
                .and_then(|chunk| chunk.index(Some(&name)))
                .is_some_and(|(time, _)| time.is_static() || time.as_i64() == t);
            let keyframe = keys
                .first()
                .filter(|_| declared_here)
                .map_or(detected_key, |key| key.0.0);
            if rows.is_empty() {
                first_id = q
                    .get(sample_component)
                    .and_then(|c| c.index(Some(&name)))
                    .map(|(_, r)| r.to_string())
                    .unwrap_or_default();
            }
            let unit = q
                .get(sample_component)
                .context("Missing video source row")?;
            let canonical = ["timestamp", "header_stamp"]
                .into_iter()
                .find_map(|candidate| {
                    let clock = TimelineName::from_static_str(candidate);
                    available
                        .get(&clock)
                        .filter(|ty| ty.typ() != re_log_types::TimeType::Sequence)?;
                    unit.index(Some(&clock))
                        .filter(|(time, _)| *time != TimeInt::STATIC)
                        .map(|(time, _)| (clock, time.as_i64(), true))
                })
                .unwrap_or((name, t, temporal));
            ensure!(
                source_clock.is_none_or(|clock| clock == (canonical.0, canonical.2)),
                "Video source clock changes within stream lifetime"
            );
            source_clock = Some((canonical.0, canonical.2));
            ensure!(
                rows.last()
                    .is_none_or(|previous: &StreamRow| previous.pts < canonical.1),
                "Video source PTS must increase in decode order"
            );
            rows.push(StreamRow {
                time: t,
                pts: canonical.1,
                keyframe,
            });
        }
        ensure!(
            !rows.is_empty(),
            "Video stream has no temporal samples (static interframes cannot be decoded)"
        );
        let details =
            details.context("No video keyframe supplies codec dimensions/configuration")?;
        let (clock, source_temporal) = source_clock.context("Video has no source clock")?;
        let stream = Arc::new(StreamIndex {
            rows: Arc::new(rows),
            details,
            first_id,
            clock,
            temporal: source_temporal,
        });
        let bytes = stream.rows.len() * std::mem::size_of::<StreamRow>() + 4096;
        while recording.video_cache.streams.len() >= 32
            || recording.video_cache.stream_bytes + bytes > 32 * 1024 * 1024
        {
            let key = recording
                .video_cache
                .streams
                .keys()
                .next()
                .cloned()
                .context("Stream index exceeds bounded32MiBcache")?;
            let previous = recording.video_cache.streams.remove(&key).unwrap();
            recording.video_cache.stream_bytes -=
                previous.rows.len() * std::mem::size_of::<StreamRow>() + 4096;
        }
        recording.video_cache.stream_bytes += bytes;
        recording
            .video_cache
            .streams
            .insert(cache_key, stream.clone());
        stream
    };
    ensure!(
        reference_time.is_none() || stream.temporal,
        "VideoFrameReference cannot map nanoseconds to a sequence stream"
    );
    let selected = if reference_time.is_some() {
        stream.rows.partition_point(|row| row.pts <= target)
    } else {
        stream.rows.partition_point(|row| row.time <= cursor)
    };
    ensure!(selected > 0, "Video cursor precedes first sample");
    let target = stream.rows[selected - 1].pts;
    Ok(Index {
        path: path.to_string(),
        source_path: source_path.to_string(),
        kind: "stream".into(),
        identity: format!(
            "stream:{source_path}:{}:{}:{codec:?}",
            stream.first_id, stream.clock
        ),
        codec: wire_codec(&codec)?,
        details: stream.details.clone(),
        timescale: if stream.temporal { 1_000_000_000 } else { 0 },
        target,
        asset: None,
        #[cfg(feature = "paging")]
        paged: None,
        rows: stream.rows.clone(),
    })
}
impl Index {
    fn row(&self, ordinal: usize) -> Result<StreamRow> {
        #[cfg(feature = "paging")]
        if let Some(index) = &self.paged {
            let row = index.row(ordinal)?;
            return Ok(StreamRow {
                time: row.time,
                pts: row.pts,
                keyframe: row.keyframe,
            });
        }
        self.rows
            .get(ordinal)
            .copied()
            .context("Video ordinal outside source")
    }
    fn target_ordinal(&self) -> Result<usize> {
        #[cfg(feature = "paging")]
        if let Some(index) = &self.paged {
            return Ok(index.target_index);
        }
        let i = self.rows.partition_point(|s| s.pts <= self.target);
        ensure!(i > 0, "Video target precedes source");
        Ok(i - 1)
    }
    fn count(&self) -> usize {
        #[cfg(feature = "paging")]
        if let Some(index) = &self.paged {
            return index.len();
        }

        self.asset
            .as_ref()
            .map(|a| a.description.samples.iter().count())
            .unwrap_or(self.rows.len())
    }
    fn seek_start(&self) -> Result<usize> {
        #[cfg(feature = "paging")]
        if let Some(index) = &self.paged {
            return index.seek_start();
        }

        if let Some(a) = &self.asset {
            let key = a
                .description
                .presentation_time_keyframe_index(Time(self.target))
                .context("No preceding keyframe for requested video PTS")?;
            Ok(a.description.keyframe_indices[key])
        } else {
            let i = self.rows.partition_point(|s| s.pts <= self.target);
            ensure!(i > 0, "Video cursor precedes first sample");
            (0..i)
                .rev()
                .find(|&i| self.rows[i].keyframe)
                .context("No preceding keyframe in current video lifetime")
        }
    }
    fn batch(
        &self,
        recording: &Recording,
        name: TimelineName,
        start: usize,
        max_samples: usize,
        max_bytes: usize,
    ) -> Result<VideoBatch> {
        ensure!(
            (1..=MAX_BATCH_SAMPLES).contains(&max_samples)
                && (1..=MAX_BATCH_BYTES).contains(&max_bytes),
            "Invalid bounded video delivery budget"
        );
        ensure!(
            start <= self.count(),
            "Video continuation index is outside source"
        );
        let mut samples = Vec::new();
        let mut bytes = 0;
        for i in start..self.count().min(start.saturating_add(max_samples)) {
            #[cfg(feature = "paging")]
            if let Some(index) = &self.paged {
                let needed = usize::try_from(index.row(i)?.bytes)?
                    .checked_add(16)
                    .context("Video packet size overflow")?;
                if needed > max_bytes.saturating_sub(bytes) {
                    ensure!(
                        !samples.is_empty(),
                        "Single encoded sample exceeds video delivery byte budget"
                    );
                    break;
                }
            }
            let sample = if let Some(asset) = &self.asset {
                let metadata = asset.description.samples[i]
                    .sample()
                    .context("MP4 sample is unavailable")?;
                if let re_video::VideoSource::Span(span) = metadata.source {
                    ensure!(
                        span.len <= (MAX_BATCH_BYTES - 16) as u64,
                        "MP4 packet exceeds bounded extraction limit before allocation"
                    );
                }
                let chunk = metadata
                    .get(&re_video::player::VideoSliceSource(&asset.blob.0), i)
                    .context("MP4 sample points outside source")?;
                EncodedVideoSample {
                    pts: metadata.presentation_timestamp.0,
                    dts: metadata.decode_timestamp.0,
                    keyframe: metadata.is_sync,
                    data: asset.description.sample_data_in_stream_format(&chunk)?,
                }
            } else {
                let row = self.row(i)?;
                let component = a::VideoStream::descriptor_sample().component;
                let q = recording.db.latest_at(
                    &LatestAtQuery::new(name, row.time),
                    &EntityPath::from(self.source_path.as_str()),
                    [component],
                );
                #[cfg(feature = "paging")]
                if let Some(index) = &self.paged {
                    let expected = index.row(i)?;
                    let actual = q
                        .get(component)
                        .and_then(|c| c.index(Some(&name)))
                        .map(|(_, id)| id);
                    ensure!(
                        actual == Some(expected.row_id),
                        "Paged video dependency is missing the exact indexed source packet: path={} timeline={} cursor={} ordinal={} packet_time={} expected={} actual={actual:?}",
                        self.source_path,
                        name,
                        self.target,
                        i,
                        row.time,
                        expected.row_id
                    );
                }
                let values = q
                    .component_batch::<c::VideoSample>(component)
                    .context("Video sample was evicted during delivery")?;
                EncodedVideoSample {
                    pts: row.pts,
                    dts: row.pts,
                    keyframe: row.keyframe,
                    data: values[0].0.to_vec(),
                }
            };
            if sample.data.len() + 16 > max_bytes.saturating_sub(bytes) {
                ensure!(
                    !samples.is_empty(),
                    "Single encoded sample exceeds video delivery byte budget"
                );
                break;
            }
            bytes += sample.data.len() + 16;
            samples.push(sample);
        }
        let next = start + samples.len();
        let (csd0, csd1) = samples
            .first()
            .filter(|s| s.keyframe)
            .map(|s| codec_configuration(self.codec, &s.data))
            .unwrap_or_default();
        Ok(VideoBatch {
            path: self.path.clone(),
            source_path: self.source_path.clone(),
            kind: self.kind.clone(),
            source_identity: self.identity.clone(),
            codec: self.codec,
            codec_string: self.details.codec_string.clone(),
            config: csd0.clone(),
            csd0,
            csd1,
            width: self.details.coded_dimensions[0],
            height: self.details.coded_dimensions[1],
            timescale: self.timescale,
            target_pts: self.target,
            max_reorder_frames: self.details.max_num_reorder_frames.unwrap_or(16).min(64),
            start_sample_index: start,
            next_sample_index: next,
            source_sample_count: self.count(),
            eof: next == self.count(),
            samples,
        })
    }
}
impl StoreHub {
    pub fn videos_at(
        &mut self,
        store: &str,
        timeline_name: &str,
        cursor: i64,
        excluded: &BTreeSet<String>,
    ) -> Result<Vec<VideoEntity>> {
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(r, timeline_name)?;
        let query = LatestAtQuery::new(name, cursor);
        let sample = a::VideoStream::descriptor_sample().component;
        let timestamp = a::VideoFrameReference::descriptor_timestamp().component;
        let asset = a::AssetVideo::descriptor_blob().component;
        let reference = a::VideoFrameReference::descriptor_video_reference().component;
        let referenced_assets: BTreeSet<EntityPath> =
            r.db.sorted_entity_paths()
                .filter_map(|path| {
                    let q = r.db.latest_at(&query, path, [timestamp, reference]);
                    q.component_batch::<c::VideoTimestamp>(timestamp)
                        .filter(|v| !v.is_empty())?;
                    q.component_batch::<c::EntityPath>(reference)
                        .and_then(|v| v.first().map(|v| EntityPath::from(v.0.as_str())))
                })
                .collect();
        let paths =
            r.db.sorted_entity_paths()
                .filter(|p| !excluded.contains(&p.to_string()))
                .filter(|p| {
                    let q = r.db.latest_at(&query, p, [sample, timestamp, asset]);
                    if referenced_assets.contains(*p)
                        && ![sample, timestamp]
                            .iter()
                            .any(|&c| q.component_batch_raw(c).is_some_and(|v| !v.is_empty()))
                    {
                        return false;
                    }
                    [sample, timestamp, asset]
                        .iter()
                        .any(|&c| q.component_batch_raw(c).is_some_and(|v| !v.is_empty()))
                })
                .cloned()
                .collect::<Vec<_>>();
        let mut entities = Vec::new();
        for path in paths {
            let mut e = VideoEntity {
                path: path.to_string(),
                source_path: path.to_string(),
                kind: "video".into(),
                codec: None,
                width: 0,
                height: 0,
                timescale: 0,
                target_pts: 0,
                source_identity: String::new(),
                source_sample_count: 0,
                source_hz: 0.,
                sample_time: cursor,
                reason: None,
            };
            match index(r, name, temporal, &path, cursor) {
                Ok(i) => {
                    e.source_path = i.source_path.clone();
                    e.kind = i.kind.clone();
                    e.codec = Some(i.codec);
                    e.width = i.details.coded_dimensions[0];
                    e.height = i.details.coded_dimensions[1];
                    e.timescale = i.timescale;
                    e.target_pts = i.target;
                    e.source_identity = i.identity.clone();
                    e.source_sample_count = i.count();
                    e.source_hz = if let Some(asset) = &i.asset {
                        asset.description.average_fps().map(f64::from).unwrap_or(0.)
                    } else if i.timescale > 0 && i.count() > 1 {
                        let duration =
                            i128::from(i.row(i.count() - 1)?.pts) - i128::from(i.row(0)?.pts);
                        if duration > 0 {
                            (i.count() - 1) as f64 * i.timescale as f64 / duration as f64
                        } else {
                            0.
                        }
                    } else {
                        0.
                    };
                    let target_component = if i.kind == "asset" { timestamp } else { sample };
                    e.sample_time =
                        r.db.latest_at(&query, &path, [target_component])
                            .get(target_component)
                            .and_then(|c| c.index(Some(&name)))
                            .map(|(t, _)| {
                                if t == TimeInt::STATIC {
                                    cursor
                                } else {
                                    t.as_i64()
                                }
                            })
                            .unwrap_or(cursor);
                }
                Err(error) => e.reason = Some(error.to_string()),
            }
            entities.push(e);
        }
        Ok(entities)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn video_seek(
        &mut self,
        store: &str,
        timeline_name: &str,
        path: &str,
        cursor: i64,
        max_samples: usize,
        max_bytes: usize,
    ) -> Result<VideoBatch> {
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(r, timeline_name)?;
        let i = index(r, name, temporal, &EntityPath::from(path), cursor)?;
        let start = i.seek_start()?;
        i.batch(r, name, start, max_samples, max_bytes)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn video_continue(
        &mut self,
        store: &str,
        timeline_name: &str,
        path: &str,
        cursor: i64,
        from_index: usize,
        max_samples: usize,
        max_bytes: usize,
    ) -> Result<VideoBatch> {
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(r, timeline_name)?;
        let i = index(r, name, temporal, &EntityPath::from(path), cursor)?;
        i.batch(r, name, from_index, max_samples, max_bytes)
    }
}

/// Synthetic wire/seek/credit regression fixture, never recording demo evidence.
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("encoded-video-fixture").memory()?;
    rec.log_static("video", &a::VideoStream::new(c::VideoCodec::AV1))?;
    for frame in 0..90i64 {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                1_700_000_000_000_000_001 + frame * 33_333_333,
            ),
        );
        rec.log(
            "video",
            &a::VideoStream::update_fields()
                .with_sample(if frame % 30 == 0 {
                    re_video::AV1_TEST_KEYFRAME.to_vec()
                } else {
                    re_video::AV1_TEST_INTER_FRAME.to_vec()
                })
                .with_is_keyframe(frame % 30 == 0),
        )?;
    }
    rec.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    const MP4: &[u8] = include_bytes!("../../../tests/fixtures/video/bframes-h264.mp4");
    fn hub(messages: Vec<re_log_msg::LogMsg>) -> Result<(StoreHub, String)> {
        let mut hub = StoreHub::default();
        for message in messages {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id
            .clone();
        Ok((hub, id))
    }
    #[test]
    fn live_gc_retains_latest_complete_video_gop_and_explicit_stream_epoch() -> Result<()> {
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("live_gc_video_gop").memory()?;
        rec.log_static("video", &a::VideoStream::new(c::VideoCodec::AV1))?;
        let mut h = StoreHub::default();
        for frame in 0..12 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "video",
                &a::VideoStream::update_fields()
                    .with_sample(if frame % 4 == 0 {
                        re_video::AV1_TEST_KEYFRAME.to_vec()
                    } else {
                        re_video::AV1_TEST_INTER_FRAME.to_vec()
                    })
                    .with_is_keyframe(frame % 4 == 0),
            )?;
            rec.flush_blocking()?;
            for message in memory.take() {
                if matches!(message, re_log_msg::LogMsg::SetStoreInfo(_)) {
                    let id = message.store_id().clone();
                    let mut config =
                        re_chunk_store::ChunkStoreConfig::from_env().unwrap_or_default();
                    config.chunk_max_rows = 0;
                    h.recordings.entry(id.clone()).or_insert_with(|| {
                        crate::Recording::from_db(re_entity_db::EntityDb::with_store_config(
                            id, true, config,
                        ))
                    });
                }
                h.ingest(&message)?;
            }
        }
        let id = h
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let before = h.video_seek(&id, "frame", "/video", 11, 32, 1024 * 1024)?;
        let recording = h.recordings.values_mut().next().unwrap();
        let protected = latest_gop_chunks(&recording.db)?;
        assert!(!protected.is_empty());
        let events = recording
            .db
            .gc_with_options(&re_chunk_store::GarbageCollectionOptions {
                target: re_chunk_store::GarbageCollectionTarget::DropAtLeastBytes(u64::MAX),
                protect_latest: 1,
                protected_chunks: protected.into_iter().collect(),
                ..re_chunk_store::GarbageCollectionOptions::gc_everything()
            });
        recording.transforms.process_store_events(events.iter());
        assert!(!events.is_empty());
        drop(events);
        let physical_rows: u64 = recording
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.timelines().contains_key(&"frame".into()))
            .map(|chunk| chunk.num_rows() as u64)
            .sum();
        assert_eq!(
            recording.db.num_temporal_rows_on_timeline(&"frame".into()),
            physical_rows
        );
        assert!(
            physical_rows < 12,
            "Old GOPs must be collectible while the latest GOP remains intact"
        );
        recording.video_cache = VideoCache::default();
        let after = h.video_seek(&id, "frame", "/video", 11, 32, 1024 * 1024)?;
        assert_eq!(before.source_sample_count, 12);
        assert_eq!(after.source_sample_count, 4);
        assert_ne!(after.source_identity, before.source_identity);
        assert_eq!(after.target_pts, before.target_pts);
        assert!(after.samples[0].keyframe);
        assert_eq!(
            after.samples.iter().map(|s| s.pts).collect::<Vec<_>>(),
            before.samples.iter().map(|s| s.pts).collect::<Vec<_>>()
        );
        Ok(())
    }
    #[test]
    fn stream_source_pts_keyframes_clear_reverse_and_bounded_continuations() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("video-stream-test").memory()?;
        rec.log_static("video", &a::VideoStream::new(c::VideoCodec::AV1))?;
        let base = 1_700_000_000_000_000_001i64;
        for frame in 0..12i64 {
            rec.set_time(
                "recording",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + frame * 33_333_333),
            );
            rec.log(
                "video",
                &a::VideoStream::update_fields()
                    .with_sample(if frame % 4 == 0 {
                        re_video::AV1_TEST_KEYFRAME.to_vec()
                    } else {
                        re_video::AV1_TEST_INTER_FRAME.to_vec()
                    })
                    .with_is_keyframe(frame % 4 == 0),
            )?;
        }
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + 12 * 33_333_333),
        );
        rec.log("video", &a::Clear::flat())?;
        rec.flush_blocking()?;
        let (mut h, id) = hub(storage.take())?;
        for frame in [7, 2, 10, 7] {
            let cursor = base + frame * 33_333_333;
            let batch = h.video_seek(&id, "recording", "/video", cursor, 2, 1024 * 1024)?;
            assert_eq!(batch.timescale, 1_000_000_000);
            assert_eq!(batch.target_pts, cursor);
            assert_eq!(batch.samples[0].pts, base + (frame / 4 * 4) * 33_333_333);
            assert!(batch.samples[0].keyframe);
            assert_eq!(batch.samples.len(), 2);
            let next = h.video_continue(
                &id,
                "recording",
                "/video",
                cursor,
                batch.next_sample_index,
                2,
                1024 * 1024,
            )?;
            assert_eq!(next.source_identity, batch.source_identity);
            assert_eq!(next.start_sample_index, batch.next_sample_index);
            assert!(next.samples[0].dts > batch.samples.last().unwrap().dts);
        }
        let between = h.video_seek(
            &id,
            "recording",
            "/video",
            base + 7 * 33_333_333 + 123,
            64,
            1024 * 1024,
        )?;
        assert_eq!(between.target_pts, base + 7 * 33_333_333);
        let cached = h
            .recordings
            .values()
            .next()
            .unwrap()
            .video_cache
            .streams
            .values()
            .next()
            .unwrap()
            .clone();
        h.video_seek(
            &id,
            "recording",
            "/video",
            base + 3 * 33_333_333,
            64,
            1024 * 1024,
        )?;
        assert!(Arc::ptr_eq(
            &cached,
            h.recordings
                .values()
                .next()
                .unwrap()
                .video_cache
                .streams
                .values()
                .next()
                .unwrap()
        ));
        assert!(
            h.video_seek(
                &id,
                "recording",
                "/video",
                base + 12 * 33_333_333,
                64,
                1024 * 1024
            )
            .is_err()
        );
        assert!(
            h.video_seek(&id, "recording", "/video", base, 64, 1)
                .is_err()
        );
        assert!(
            h.videos_at(&id, "recording", base, &BTreeSet::from(["/video".into()]))?
                .is_empty()
        );
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + 13 * 33_333_333),
        );
        rec.log(
            "video",
            &a::VideoStream::update_fields()
                .with_sample(re_video::AV1_TEST_KEYFRAME.to_vec())
                .with_is_keyframe(true),
        )?;
        rec.flush_blocking()?;
        for message in storage.take() {
            h.ingest(&message)?;
        }
        let restarted = h.video_seek(
            &id,
            "recording",
            "/video",
            base + 13 * 33_333_333,
            64,
            1024 * 1024,
        )?;
        assert_eq!(restarted.source_sample_count, 1);
        assert_eq!(restarted.samples[0].pts, base + 13 * 33_333_333);
        assert!(!Arc::ptr_eq(
            &cached,
            h.recordings
                .values()
                .next()
                .unwrap()
                .video_cache
                .streams
                .values()
                .next()
                .unwrap()
        ));
        Ok(())
    }
    #[test]
    fn mp4_preserves_native_reordered_pts_and_prepends_codec_parameters() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("video-asset-test").memory()?;
        rec.log_static(
            "asset",
            &a::AssetVideo::new(MP4.to_vec()).with_media_type(c::MediaType::from("video/mp4")),
        )?;
        for (t, ns) in [(0, 0), (1, 500_000_000), (2, 900_000_000)] {
            rec.set_time_sequence("frame", t);
            rec.log(
                "panel",
                &a::VideoFrameReference::new(c::VideoTimestamp::from(
                    re_sdk_types::encodings::VideoTimestamp(ns),
                ))
                .with_video_reference("asset"),
            )?;
        }
        rec.flush_blocking()?;
        let (mut h, id) = hub(storage.take())?;
        let descriptors = h.videos_at(&id, "frame", 1, &BTreeSet::new())?;
        assert_eq!(descriptors.len(), 1);
        assert_eq!(descriptors[0].path, "/panel");
        let batch = h.video_seek(&id, "frame", "/panel", 1, 64, 1024 * 1024)?;
        assert_eq!(batch.codec, Codec::H264);
        assert_eq!(batch.timescale, 90000);
        assert_eq!(batch.target_pts, 45000);
        assert_eq!([batch.width, batch.height], [32, 24]);
        assert_eq!(batch.samples.len(), 12);
        assert!(batch.eof);
        assert!(batch.samples.windows(2).all(|w| w[0].dts < w[1].dts));
        assert!(batch.samples.windows(2).any(|w| w[0].pts > w[1].pts));
        let oracle: serde_json::Value = serde_json::from_str(include_str!(
            "../../../tests/fixtures/video/bframes-h264.ffprobe.json"
        ))?;
        let packets = oracle["packets"].as_array().unwrap();
        assert_eq!(packets.len(), batch.samples.len());
        for (sample, packet) in batch.samples.iter().zip(packets) {
            assert_eq!(sample.pts, packet["pts"].as_i64().unwrap());
            assert_eq!(sample.dts, packet["dts"].as_i64().unwrap());
            assert_eq!(
                sample.keyframe,
                packet["flags"].as_str().unwrap().contains('K')
            );
        }
        let key = &batch.samples[0].data;
        assert!(
            key.windows(5)
                .any(|s| s[..4] == [0, 0, 0, 1] && s[4] & 31 == 7)
        );
        assert!(
            key.windows(5)
                .any(|s| s[..4] == [0, 0, 0, 1] && s[4] & 31 == 8)
        );
        let repeat = h.video_seek(&id, "frame", "/panel", 0, 64, 1024 * 1024)?;
        assert_eq!(repeat.source_identity, batch.source_identity);
        assert_eq!(
            repeat.samples.iter().map(|s| s.pts).collect::<Vec<_>>(),
            batch.samples.iter().map(|s| s.pts).collect::<Vec<_>>()
        );
        assert_eq!(
            h.recordings
                .values()
                .next()
                .unwrap()
                .video_cache
                .assets
                .len(),
            1
        );
        Ok(())
    }
    #[test]
    fn source_pts_uses_embedded_clock_while_cursor_maps_container_time() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("video-native-clock-test").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static("video", &a::VideoStream::new(c::VideoCodec::AV1))?;
        let base = 1_700_000_000_000_000_001i64;
        for frame in 0..3i64 {
            rec.set_time(
                "timestamp",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(base + frame * 33_333_333),
            );
            rec.set_time(
                "log_time",
                re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                    base + frame * 33_333_333 + 2_345_678,
                ),
            );
            rec.log(
                "video",
                &a::VideoStream::update_fields()
                    .with_sample(if frame == 0 {
                        re_video::AV1_TEST_KEYFRAME.to_vec()
                    } else {
                        re_video::AV1_TEST_INTER_FRAME.to_vec()
                    })
                    .with_is_keyframe(frame == 0),
            )?;
        }
        rec.flush_blocking()?;
        let (mut hub, id) = hub(storage.take())?;
        let sample = hub.video_seek(
            &id,
            "log_time",
            "/video",
            base + 33_333_333 + 2_345_678 + 5,
            64,
            1024 * 1024,
        )?;
        assert_eq!(sample.target_pts, base + 33_333_333);
        assert_eq!(
            sample.samples.iter().map(|s| s.pts).collect::<Vec<_>>(),
            vec![base, base + 33_333_333, base + 66_666_666]
        );
        let native = hub.video_seek(
            &id,
            "timestamp",
            "/video",
            base + 33_333_333,
            64,
            1024 * 1024,
        )?;
        assert_eq!(native.source_identity, sample.source_identity);
        assert_eq!(native.target_pts, sample.target_pts);
        Ok(())
    }
    #[test]
    fn mp4_preflight_rejects_hostile_counts_before_demux_allocations() {
        let mut stsz = vec![0; 20];
        stsz[..4].copy_from_slice(&20u32.to_be_bytes());
        stsz[4..8].copy_from_slice(b"stsz");
        stsz[16..20].copy_from_slice(&1_000_001u32.to_be_bytes());
        assert!(preflight_mp4(&stsz).is_err());
        stsz[16..20].copy_from_slice(&1u32.to_be_bytes());
        assert!(preflight_mp4(&stsz).is_ok());
        let mut stts = vec![0; 24];
        stts[..4].copy_from_slice(&24u32.to_be_bytes());
        stts[4..8].copy_from_slice(b"stts");
        stts[12..16].copy_from_slice(&1u32.to_be_bytes());
        stts[16..20].copy_from_slice(&1_000_001u32.to_be_bytes());
        assert!(preflight_mp4(&stts).is_err());
        assert!(preflight_mp4(&[0, 0, 0, 8, b'm']).is_err());
    }
    #[test]
    fn integer_clock_conversion_handles_large_and_negative_source_times() -> Result<()> {
        assert_eq!(
            nanos_to_ticks(1_700_000_000_000_000_001, 1_000_000_000)?,
            1_700_000_000_000_000_001
        );
        assert_eq!(nanos_to_ticks(-1, 90000)?, 0);
        assert_eq!(ticks_to_nanos(45000, 90000)?, 500_000_000);
        assert!(nanos_to_ticks(i64::MAX, u64::MAX).is_err());
        assert!(nanos_to_ticks(1, 0).is_err());
        Ok(())
    }
}

#[cfg(test)]
pub(crate) mod sparse_key_tests;
