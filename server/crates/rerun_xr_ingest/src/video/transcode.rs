//! One cancelable, bounded decode job. No StoreHub lock is held while the native
//! decoder runs. Native source clocks are carried by re_video frame callbacks.
use super::*;
use rerun_xr_protocol::images::{FORMAT_JPEG, ImageTile, MAX_IMAGE_PIXELS};
use std::{
    sync::atomic::{AtomicBool, Ordering},
    time::{Duration, Instant},
};

pub struct VideoDecodeJob {
    pub cache_key: String,
    pub sample_time: i64,
    pub image_pixels: usize,
    pub target_pts: i64,
    pub timescale: u64,
    pub width: u16,
    pub height: u16,
    pub source_identity: String,
    description: VideoDataDescription,
    chunks: Vec<re_video::Chunk>,
}
pub struct VideoJpeg {
    pub tile: ImageTile,
    pub pts: i64,
    pub timescale: u64,
    pub source_identity: String,
    pub sample_time: i64,
    pub cache_key: String,
}
fn sampled_index(
    recording: &mut Recording,
    name: TimelineName,
    temporal: bool,
    path: &EntityPath,
    cursor: i64,
    cap: u32,
) -> Result<(Index, i64)> {
    ensure!((1..=5).contains(&cap), "Transcoded video cap must be1..5Hz");
    let timestamp = a::VideoFrameReference::descriptor_timestamp().component;
    let sample = a::VideoStream::descriptor_sample().component;
    let q = recording
        .db
        .latest_at(&LatestAtQuery::new(name, cursor), path, [timestamp, sample]);
    let component = if q
        .component_batch_raw(timestamp)
        .is_some_and(|v| !v.is_empty())
    {
        timestamp
    } else {
        sample
    };
    let sampled = crate::sampling::sample(
        recording,
        &crate::sampling::SamplingQuery {
            rate_class: "video_transcoded",
            timeline: name,
            cursor,
            cap,
            temporal,
        },
        path,
        component,
    )?
    .context("Transcoded video is absent or cleared")?;
    let actual = recording
        .db
        .latest_at(&LatestAtQuery::new(name, sampled.time), path, [component])
        .get(component)
        .and_then(|c| c.index(Some(&name)))
        .map(|(t, _)| {
            if t == TimeInt::STATIC {
                sampled.time
            } else {
                t.as_i64()
            }
        })
        .unwrap_or(sampled.time);
    Ok((index(recording, name, temporal, path, actual)?, actual))
}
fn target_sample(index: &Index) -> Result<(usize, i64)> {
    if let Some(asset) = &index.asset {
        let (i, s) = asset
            .description
            .samples
            .iter_indexed()
            .filter_map(|(i, s)| s.sample().map(|s| (i, s)))
            .filter(|(_, s)| s.presentation_timestamp.0 <= index.target)
            .max_by_key(|(_, s)| s.presentation_timestamp)
            .context("Requested video PTS precedes first frame")?;
        Ok((i, s.presentation_timestamp.0))
    } else {
        let i = index.target_ordinal()?;
        Ok((i, index.row(i)?.pts))
    }
}
fn key(index: &Index, pts: i64, pixels: usize) -> String {
    format!("{}:{}:{}:{}", index.identity, index.timescale, pts, pixels)
}
impl StoreHub {
    /// Exact source row selected by the fallback sampling policy. Page/decode
    /// dependencies must use this clock rather than an independently floored cursor.
    pub fn video_frame_source_time(
        &mut self,
        store: &str,
        timeline_name: &str,
        path: &str,
        cursor: i64,
        cap_hz: u32,
    ) -> Result<i64> {
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(recording, timeline_name)?;
        Ok(sampled_index(recording, name, temporal, &path.into(), cursor, cap_hz)?.1)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn video_frame_key(
        &mut self,
        store: &str,
        timeline_name: &str,
        path: &str,
        cursor: i64,
        cap_hz: u32,
        max_pixels: usize,
    ) -> Result<String> {
        ensure!(
            (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
            "Invalid video transcode pixel budget"
        );
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(r, timeline_name)?;
        let (i, _) = sampled_index(r, name, temporal, &path.into(), cursor, cap_hz)?;
        let (_, pts) = target_sample(&i)?;
        Ok(key(&i, pts, max_pixels))
    }
    #[allow(clippy::too_many_arguments)]
    pub fn video_decode_job(
        &mut self,
        store: &str,
        timeline_name: &str,
        path: &str,
        cursor: i64,
        cap_hz: u32,
        max_pixels: usize,
        max_samples: usize,
        max_bytes: usize,
    ) -> Result<VideoDecodeJob> {
        ensure!(
            (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
            "Invalid video transcode pixel budget"
        );
        let (_, r) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let (name, temporal) = timeline(r, timeline_name)?;
        let (i, sample_time) = sampled_index(r, name, temporal, &path.into(), cursor, cap_hz)?;
        let (target_index, target_pts) = target_sample(&i)?;
        let start = i.seek_start()?;
        let batch = i.batch(
            r,
            name,
            start,
            max_samples.min(target_index - start + 65),
            max_bytes,
        )?;
        ensure!(
            batch.next_sample_index > target_index,
            "Video GOP exceeds bounded transcode sample/byte budget"
        );
        let source_codec = match i.codec {
            Codec::H264 => VideoCodec::H264,
            Codec::H265 => VideoCodec::H265,
            Codec::Av1 => VideoCodec::AV1,
            Codec::Vp8 => VideoCodec::VP8,
            Codec::Vp9 => VideoCodec::VP9,
        };
        let mut details = i.details.clone();
        details.stsd = None; // samples below are Annex-B, already converted by pinned demux.
        let samples = re_video::StableIndexDeque::new();
        let statistics = re_video::SamplesStatistics::new(&samples);
        let description = VideoDataDescription {
            codec: source_codec,
            encoding_details: Some(details),
            timescale: (i.timescale > 0).then(|| Timescale::new(i.timescale)),
            delivery_method: re_video::VideoDeliveryMethod::Static {
                duration: Time(i64::MAX),
            },
            keyframe_indices: Vec::new(),
            samples,
            samples_statistics: statistics,
            mp4_tracks: Default::default(),
        };
        let chunks = batch
            .samples
            .into_iter()
            .enumerate()
            .map(|(ordinal, s)| re_video::Chunk {
                is_sync: s.keyframe,
                data: s.data,
                sample_idx: start + ordinal,
                frame_nr: (start + ordinal) as u32,
                source: re_video::VideoSource::Span(re_video::Span::from_start_end(
                    (start + ordinal) as u64,
                    (start + ordinal + 1) as u64,
                )),
                decode_timestamp: Time(s.dts),
                presentation_timestamp: Time(s.pts),
                duration: None,
            })
            .collect();
        Ok(VideoDecodeJob {
            cache_key: key(&i, target_pts, max_pixels),
            sample_time,
            image_pixels: max_pixels,
            target_pts,
            timescale: i.timescale,
            width: i.details.coded_dimensions[0],
            height: i.details.coded_dimensions[1],
            source_identity: i.identity,
            description,
            chunks,
        })
    }
}
impl VideoDecodeJob {
    pub fn encoded_bytes(&self) -> usize {
        self.chunks.iter().map(|s| s.data.len()).sum()
    }
    pub fn jpeg(self, cancel: &AtomicBool, timeout: Duration) -> Result<VideoJpeg> {
        ensure!(!timeout.is_zero(), "Video decode timeout must be positive");
        ensure!(!cancel.load(Ordering::Acquire), "Video decode cancelled");
        let source_pixels = usize::from(self.width) * usize::from(self.height);
        ensure!(
            source_pixels > 0 && source_pixels * 4 <= 32 * 1024 * 1024,
            "Decoded source frame exceeds32MiB admission limit"
        );
        let (tx, rx) = re_quota_channel::channel("rerun-xr-jpeg-output", 32 * 1024 * 1024);
        let settings = re_video::DecodeSettings {
            hw_acceleration: re_video::DecodeHardwareAcceleration::PreferSoftware,
            allow_slow_av1_decoding: true,
            ffmpeg_path: std::env::var_os("RERUN_XR_FFMPEG").map(std::path::PathBuf::from),
        };
        let mut decoder = re_video::new_decoder(
            "rerun-xr-video-transcode",
            &self.description,
            &settings,
            tx,
        )
        .context(
            "Native video transcoding is unavailable (check FFmpeg installation/codec support)",
        )?;
        // Declared after decoder: receiver drops first on every early-return path,
        // unblocking bounded output before native worker/process shutdown joins.
        let frames = rx;
        decoder.reset(&self.description)?;
        let deadline = Instant::now() + timeout;
        let mut selected = None;
        for chunk in self.chunks {
            ensure!(!cancel.load(Ordering::Acquire), "Video decode cancelled");
            ensure!(Instant::now() < deadline, "Video decode timed out");
            decoder.submit_chunk(chunk)?;
            while let Ok(frame) = frames.try_recv() {
                let frame = frame?;
                if frame.info.presentation_timestamp.0 == self.target_pts {
                    selected = Some(frame);
                }
            }
            if selected.is_some() {
                break;
            }
        }
        // A finite seek job closes its bounded subsection too: delayed/B-frame output
        // must flush even when the requested frame is at the real source EOF.
        decoder.end_of_video()?;
        while selected.is_none() {
            ensure!(!cancel.load(Ordering::Acquire), "Video decode cancelled");
            let remaining = deadline.saturating_duration_since(Instant::now());
            ensure!(
                !remaining.is_zero(),
                "Video decoder did not return requested source PTS before timeout"
            );
            match frames.recv_timeout(remaining.min(Duration::from_millis(10))) {
                Ok(frame) => {
                    let frame = frame?;
                    if frame.info.presentation_timestamp.0 == self.target_pts {
                        selected = Some(frame);
                    }
                }
                Err(re_quota_channel::RecvTimeoutError::Timeout) => {}
                Err(error) => {
                    return Err(error).context("Video decoder ended without requested source PTS");
                }
            }
        }
        // Dropping the receiver unblocks decoder output before shutting its process down.
        drop(frames);
        drop(decoder);
        ensure!(!cancel.load(Ordering::Acquire), "Video decode cancelled");
        let frame = selected.unwrap();
        let rgb = rgb(&frame.content)?;
        let scale = (self.image_pixels as f64
            / (u64::from(rgb.width()) * u64::from(rgb.height())) as f64)
            .sqrt()
            .min(1.)
            .min(4096. / f64::from(rgb.width().max(rgb.height())));
        let mut width = (f64::from(rgb.width()) * scale).floor().max(1.) as u32;
        let mut height = (f64::from(rgb.height()) * scale).floor().max(1.) as u32;
        // Clamping a very thin dimension to one must not exceed the pixel budget.
        if u64::from(width) * u64::from(height) > self.image_pixels as u64 {
            if width >= height {
                width = (self.image_pixels as u32 / height).max(1);
            } else {
                height = (self.image_pixels as u32 / width).max(1);
            }
        }
        let resized = if [width, height] == [rgb.width(), rgb.height()] {
            rgb
        } else {
            image::imageops::resize(&rgb, width, height, image::imageops::FilterType::Triangle)
        };
        let mut bytes = Vec::new();
        image::codecs::jpeg::JpegEncoder::new_with_quality(&mut bytes, 85)
            .encode_image(&image::DynamicImage::ImageRgb8(resized))?;
        let tile = ImageTile {
            width: width as u16,
            height: height as u16,
            format: FORMAT_JPEG,
            body: bytes,
        };
        tile.encode()?;
        Ok(VideoJpeg {
            tile,
            pts: self.target_pts,
            timescale: self.timescale,
            source_identity: self.source_identity,
            sample_time: self.sample_time,
            cache_key: self.cache_key,
        })
    }
}
fn rgb(frame: &re_video::DecodedFrameContent) -> Result<image::RgbImage> {
    let (width, height) = (frame.width as usize, frame.height as usize);
    ensure!(
        width > 0 && height > 0 && width * height * 4 <= 32 * 1024 * 1024,
        "Decoded frame dimensions exceed admission budget"
    );
    let mut rgb = vec![0u8; width * height * 3];
    match frame.format {
        re_video::PixelFormat::Rgb8Unorm => {
            ensure!(
                frame.data.len() == rgb.len(),
                "Decoded RGB stride/size mismatch"
            );
            rgb.copy_from_slice(&frame.data);
        }
        re_video::PixelFormat::Rgba8Unorm => {
            ensure!(
                frame.data.len() == width * height * 4,
                "Decoded RGBA stride/size mismatch"
            );
            for (i, p) in frame.data.chunks_exact(4).enumerate() {
                rgb[i * 3..i * 3 + 3].copy_from_slice(&p[..3]);
            }
        }
        re_video::PixelFormat::Yuv {
            layout,
            range,
            coefficients,
        } => {
            use re_video::{YuvMatrixCoefficients as C, YuvPixelLayout as L, YuvRange as R};
            let (cw, ch) = match layout {
                L::Y_U_V444 => (width, height),
                L::Y_U_V422 => (width.div_ceil(2), height),
                L::Y_U_V420 => (width.div_ceil(2), height.div_ceil(2)),
                L::Y400 => (0, 0),
            };
            let ysize = width * height;
            ensure!(
                frame.data.len() == ysize + 2 * cw * ch,
                "Decoded YUV plane size mismatch"
            );
            for y in 0..height {
                for x in 0..width {
                    let l = f64::from(frame.data[y * width + x]);
                    let (u, v) = if cw == 0 {
                        (128., 128.)
                    } else {
                        let cy = if matches!(layout, L::Y_U_V420) {
                            y / 2
                        } else {
                            y
                        };
                        let cx = if matches!(layout, L::Y_U_V444) {
                            x
                        } else {
                            x / 2
                        };
                        let c = cy * cw + cx;
                        (
                            f64::from(frame.data[ysize + c]),
                            f64::from(frame.data[ysize + cw * ch + c]),
                        )
                    };
                    let channels = if matches!(coefficients, C::Identity) {
                        [v, l, u]
                    } else {
                        let (l, u, v) = match range {
                            R::Full => (l, u - 128., v - 128.),
                            R::Limited => (
                                (l - 16.) * 255. / 219.,
                                (u - 128.) * 255. / 224.,
                                (v - 128.) * 255. / 224.,
                            ),
                        };
                        let (kr, kb) = match coefficients {
                            C::Bt709 => (0.2126, 0.0722),
                            _ => (0.299, 0.114),
                        };
                        let red = l + 2. * (1. - kr) * v;
                        let blue = l + 2. * (1. - kb) * u;
                        let green = (l - kr * red - kb * blue) / (1. - kr - kb);
                        [red, green, blue]
                    };
                    for channel in 0..3 {
                        rgb[(y * width + x) * 3 + channel] =
                            channels[channel].round().clamp(0., 255.) as u8;
                    }
                }
            }
        }
        re_video::PixelFormat::L8 => {
            ensure!(
                frame.data.len() == width * height,
                "Decoded monochrome size mismatch"
            );
            for (i, &v) in frame.data.iter().enumerate() {
                rgb[i * 3..i * 3 + 3].fill(v);
            }
        }
        _ => bail!("Video JPEG fallback requires8bit RGB/RGBA/YUV frames"),
    }
    image::RgbImage::from_raw(frame.width, frame.height, rgb)
        .context("Decoded RGB dimensions mismatch")
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn color_range_and_matrix_conversion_are_explicit() -> Result<()> {
        for (range, black, white) in [
            (re_video::YuvRange::Limited, 16, 235),
            (re_video::YuvRange::Full, 0, 255),
        ] {
            let frame = re_video::DecodedFrameContent {
                width: 2,
                height: 1,
                data: vec![black, white, 128, 128, 128, 128],
                format: re_video::PixelFormat::Yuv {
                    layout: re_video::YuvPixelLayout::Y_U_V444,
                    range,
                    coefficients: re_video::YuvMatrixCoefficients::Bt709,
                },
            };
            let image = rgb(&frame)?;
            assert_eq!(image.get_pixel(0, 0).0, [0, 0, 0]);
            assert_eq!(image.get_pixel(1, 0).0, [255, 255, 255]);
        }
        let red = re_video::DecodedFrameContent {
            width: 1,
            height: 1,
            data: vec![81, 90, 240],
            format: re_video::PixelFormat::Yuv {
                layout: re_video::YuvPixelLayout::Y_U_V444,
                range: re_video::YuvRange::Limited,
                coefficients: re_video::YuvMatrixCoefficients::Bt601,
            },
        };
        let image = rgb(&red)?;
        let color = image.get_pixel(0, 0).0;
        assert!(color[0] > 250 && color[1] < 3 && color[2] < 3);
        Ok(())
    }
    #[test]
    fn jobs_quantize_source_clock_and_cancel_without_starting_decoder() -> Result<()> {
        let mut hub = StoreHub::default();
        for message in super::super::fixture()? {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id
            .clone();
        let base = 1_700_000_000_000_000_001;
        let key = hub.video_frame_key(&id, "recording", "/video", base + 50_000_000, 5, 4)?;
        let job = hub.video_decode_job(
            &id,
            "recording",
            "/video",
            base + 50_000_000,
            5,
            4,
            128,
            1024 * 1024,
        )?;
        assert_eq!(key, job.cache_key);
        assert_eq!(job.sample_time, base);
        assert_eq!(job.target_pts, base);
        assert!(job.encoded_bytes() <= 1024 * 1024);
        assert!(
            job.jpeg(&AtomicBool::new(true), Duration::from_secs(1))
                .err()
                .unwrap()
                .to_string()
                .contains("cancelled")
        );
        Ok(())
    }
    #[test]
    #[ignore = "requires installed FFmpeg, exercises native subprocess decoding"]
    fn native_mp4_last_bframe_flush_returns_exact_pts_and_bounded_jpeg() -> Result<()> {
        let bytes = include_bytes!("../../../../tests/fixtures/video/bframes-h264.mp4");
        let description =
            VideoDataDescription::load_from_bytes(bytes, "video/mp4", "B-frame reference")?;
        let timescale = timescale_units(description.timescale.unwrap())?;
        let last = description
            .samples
            .iter()
            .filter_map(|s| s.sample())
            .map(|s| s.presentation_timestamp.0)
            .max()
            .unwrap();
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("video-jpeg-flush").memory()?;
        rec.log_static("asset", &a::AssetVideo::new(bytes.to_vec()))?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "panel",
            &a::VideoFrameReference::new(c::VideoTimestamp::from(
                re_sdk_types::encodings::VideoTimestamp(ticks_to_nanos(last, timescale)?),
            ))
            .with_video_reference("asset"),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .iter()
            .find(|e| e.recording)
            .unwrap()
            .store_id
            .clone();
        let job = hub.video_decode_job(&id, "frame", "/panel", 0, 5, 192, 64, 1024 * 1024)?;
        assert_eq!(job.target_pts, last);
        let expected_key = job.cache_key.clone();
        let output = job.jpeg(&AtomicBool::new(false), Duration::from_secs(15))?;
        assert_eq!(output.pts, last);
        assert_eq!(output.cache_key, expected_key);
        assert!(usize::from(output.tile.width) * usize::from(output.tile.height) <= 192);
        assert_eq!(output.tile.format, FORMAT_JPEG);
        let image = image::load_from_memory(&output.tile.body)?.to_rgb8();
        assert!(image.pixels().any(|p| p.0[0] > 100));
        Ok(())
    }
    #[test]
    #[ignore = "requires authentic EgoViz corpus and independently FFmpeg-decoded RGB reference"]
    fn authentic_h264_jpeg_matches_independent_ffmpeg_rgb() -> Result<()> {
        let directory = std::path::PathBuf::from(std::env::var("RERUN_XR_VIDEO_CORPUS")?);
        let source = std::fs::read(directory.join("stream-0.h264"))?;
        let inventory: serde_json::Value =
            serde_json::from_slice(&std::fs::read(directory.join("inventory.json"))?)?;
        let first = &inventory["streams"][0]["frames"][0];
        let size = first["bytes"]
            .as_u64()
            .context("Missing original packet byte count")? as usize;
        let pts = first["pts"]
            .as_i64()
            .context("Missing original source PTS")?;
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("authentic-video-jpeg-proof").memory()?;
        rec.log_static("video", &a::VideoStream::new(c::VideoCodec::H264))?;
        rec.set_time(
            "timestamp",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(pts),
        );
        rec.log(
            "video",
            &a::VideoStream::update_fields()
                .with_sample(source[..size].to_vec())
                .with_is_keyframe(true),
        )?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .context("Missing source recording")?
            .store_id;
        let job = hub.video_decode_job(
            &id,
            "timestamp",
            "/video",
            pts,
            5,
            80_000,
            64,
            8 * 1024 * 1024,
        )?;
        let decoded = job.jpeg(&AtomicBool::new(false), Duration::from_secs(20))?;
        assert_eq!(decoded.pts, pts);
        let image = image::load_from_memory(&decoded.tile.body)?.to_rgb8();
        let reference = image::RgbImage::from_raw(
            1920,
            1200,
            std::fs::read(directory.join("color-ffmpeg-rgb.bin"))?,
        )
        .context("Reference dimensions mismatch")?;
        let reference = image::imageops::resize(
            &reference,
            image.width(),
            image.height(),
            image::imageops::FilterType::Triangle,
        );
        let mean_error = image
            .as_raw()
            .iter()
            .zip(reference.as_raw())
            .map(|(a, b)| (f64::from(*a) - f64::from(*b)).abs())
            .sum::<f64>()
            / image.as_raw().len() as f64;
        assert!(
            mean_error < 6.,
            "Authentic nativeJPEG vs independentRGB mean error {mean_error}"
        );
        std::fs::write(directory.join("color-source-job.jpg"), &decoded.tile.body)?;
        std::fs::write(
            directory.join("color-source-job-proof.json"),
            serde_json::to_vec_pretty(
                &serde_json::json!({"pts":pts,"timescale":decoded.timescale,"width":image.width(),"height":image.height(),"mean_rgb_absolute_error":mean_error,"reference":"Independent FFmpeg default rgb24 first IDR, triangle resized; JPEG85 tolerance6"}),
            )?,
        )?;
        Ok(())
    }
}
