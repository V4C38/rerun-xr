use crate::{
    AudioManifest, DecodeRequest, MAX_CHANNELS, MAX_PACKET_BYTES, MAX_PACKET_FRAMES,
    MAX_SOURCE_RATE, spool::Spool,
};
use anyhow::{Context as _, Result, bail, ensure};
use std::{fs::File, io::Read as _};
use symphonia::core::{
    audio::{Channels, Position},
    codecs::audio::{AudioDecoder, AudioDecoderOptions},
    common::Limit,
    errors::Error as SymphoniaError,
    formats::{FormatOptions, FormatReader, TrackType, probe::Hint},
    io::{MediaSourceStream, MediaSourceStreamOptions},
    meta::MetadataOptions,
};
/// Execute only inside the heap-limited sibling worker. On failure, removes only this job's new output.
pub fn decode_file(request: &DecodeRequest) -> Result<AudioManifest> {
    request.validate()?;
    let result = decode(request);
    if result.is_err() {
        let _ = std::fs::remove_dir_all(&request.output);
    }
    result
}
fn decode(request: &DecodeRequest) -> Result<AudioManifest> {
    let mut file = File::open(&request.encoded)?;
    let mut hash = blake3::Hasher::new();
    let mut block = [0; 64 * 1024];
    loop {
        let n = file.read(&mut block)?;
        if n == 0 {
            break;
        }
        hash.update(&block[..n]);
    }
    ensure!(
        hash.finalize().to_hex().as_str() == request.source_hash,
        "Audio source checksum mismatch"
    );
    let mut hint = Hint::new();
    if let Some(mime) = &request.media_type {
        hint.mime_type(mime);
        if let Some(ext) = extension(mime) {
            hint.with_extension(ext);
        }
    }
    let stream = MediaSourceStream::new(
        Box::new(File::open(&request.encoded)?),
        MediaSourceStreamOptions {
            buffer_len: 64 * 1024,
        },
    );
    let metadata = MetadataOptions::default()
        .limit_tag_bytes(Limit::Maximum(64 * 1024))
        .limit_visual_bytes(Limit::Maximum(0));
    let options = FormatOptions::default()
        .prebuild_seek_index(false)
        .seek_index_fill_period_ms(u16::MAX);
    let mut format = symphonia::default::get_probe()
        .probe(&hint, stream, options, metadata)
        .context("Unsupported audio container")?;
    let (mut track, mut decoder, mut codec) = make_decoder(format.as_ref())?;
    let mut spool = None;
    let mut source_spec = None;
    let mut buffer = Vec::new();
    let mut nonfinite = 0;
    let mut skipped = 0_u64;
    loop {
        let packet = match format.next_packet() {
            Ok(Some(p)) => p,
            Ok(None) => break,
            Err(SymphoniaError::ResetRequired) => {
                let next = make_decoder(format.as_ref())?;
                track = next.0;
                decoder = next.1;
                codec = next.2;
                continue;
            }
            Err(e) => return Err(e.into()),
        };
        if packet.track_id != track {
            continue;
        }
        ensure!(
            packet.data.len() <= MAX_PACKET_BYTES,
            "Audio packet exceeds byte budget"
        );
        let decoded = match decoder.decode(&packet) {
            Ok(b) => b,
            Err(SymphoniaError::DecodeError(_)) => {
                skipped += 1;
                ensure!(skipped <= 4096, "Too many damaged audio packets");
                continue;
            }
            Err(e) => return Err(e.into()),
        };
        let spec = decoded.spec();
        let channels = spec.channels();
        let count = channels.count();
        let rate = spec.rate();
        ensure!(
            count > 0 && count <= MAX_CHANNELS && rate > 0 && rate <= MAX_SOURCE_RATE,
            "Unsupported decoded audio format"
        );
        let samples = decoded.samples_interleaved();
        ensure!(
            samples.is_multiple_of(count) && samples / count <= MAX_PACKET_FRAMES,
            "Decoded audio packet exceeds frame budget"
        );
        if let Some((old_rate, old_channels)) = &source_spec {
            ensure!(
                *old_rate == rate && old_channels == channels,
                "Sample rate or channel layout changed midstream"
            );
        } else {
            source_spec = Some((rate, channels.clone()));
            spool = Some(Spool::new(
                &request.output,
                request.max_disk_bytes,
                rate,
                count as u32,
            )?);
        }
        buffer.resize(samples, 0.);
        decoded.copy_to_slice_interleaved(&mut buffer);
        let weights = weights(channels);
        for input in buffer.chunks_exact(count) {
            let mut frame = [0.; 2];
            if count == 1 {
                let v = finite(input[0], &mut nonfinite);
                frame = [v; 2];
            } else if count == 2 {
                frame = [
                    finite(input[0], &mut nonfinite),
                    finite(input[1], &mut nonfinite),
                ];
            } else {
                for (&v, w) in input.iter().zip(&weights) {
                    let v = finite(v, &mut nonfinite);
                    frame[0] += v * w.0;
                    frame[1] += v * w.1;
                }
            }
            frame[0] = finite(frame[0], &mut nonfinite);
            frame[1] = finite(frame[1], &mut nonfinite);
            spool.as_mut().unwrap().push(frame)?;
        }
    }
    let Some(spool) = spool else {
        bail!("Audio contains no decodable frames");
    };
    spool.finish(request.source_hash.clone(), codec, nonfinite, skipped)
}
fn finite(value: f32, count: &mut u64) -> f32 {
    if value.is_finite() {
        value
    } else {
        *count += 1;
        0.
    }
}
fn make_decoder(format: &dyn FormatReader) -> Result<(u32, Box<dyn AudioDecoder>, String)> {
    let track = format
        .default_track(TrackType::Audio)
        .context("No audio track")?;
    let params = track
        .codec_params
        .as_ref()
        .and_then(|v| v.audio())
        .context("No audio parameters")?;
    ensure!(
        params
            .sample_rate
            .is_none_or(|v| v > 0 && v <= MAX_SOURCE_RATE),
        "Audio declared rate exceeds budget"
    );
    ensure!(
        params
            .channels
            .as_ref()
            .is_none_or(|v| v.count() > 0 && v.count() <= MAX_CHANNELS),
        "Audio declared channels exceed budget"
    );
    ensure!(
        params
            .max_frames_per_packet
            .is_none_or(|v| v <= MAX_PACKET_FRAMES as u64),
        "Audio declared packet frames exceed budget"
    );
    ensure!(
        params
            .extra_data
            .as_ref()
            .is_none_or(|v| v.len() <= 64 * 1024),
        "Audio codec configuration exceeds budget"
    );
    let decoder = symphonia::default::get_codecs()
        .make_audio_decoder(params, &AudioDecoderOptions::default())
        .context("Unsupported audio codec")?;
    Ok((track.id, decoder, params.codec.to_string()))
}
fn extension(mime: &str) -> Option<&'static str> {
    match mime {
        "audio/wav" | "audio/x-wav" | "audio/wave" | "audio/vnd.wave" => Some("wav"),
        "audio/aac" | "audio/aacp" => Some("aac"),
        "audio/mpeg" | "audio/mp3" => Some("mp3"),
        "audio/flac" | "audio/x-flac" => Some("flac"),
        "audio/ogg" => Some("ogg"),
        "audio/mp4" | "audio/m4a" | "audio/x-m4a" => Some("m4a"),
        _ => None,
    }
}
// Same normalized BS.775 mapping as pinned re_audio/downmix.rs. Mono/stereo bypass weights.
fn weights(channels: &Channels) -> Vec<(f32, f32)> {
    use std::f32::consts::FRAC_1_SQRT_2 as H;
    let mut w = if let Channels::Positioned(positions) = channels {
        let front_l = Position::FRONT_LEFT.union(Position::FRONT_LEFT_WIDE);
        let front_r = Position::FRONT_RIGHT.union(Position::FRONT_RIGHT_WIDE);
        let left = Position::REAR_LEFT
            .union(Position::SIDE_LEFT)
            .union(Position::FRONT_LEFT_CENTER)
            .union(Position::TOP_FRONT_LEFT)
            .union(Position::TOP_REAR_LEFT)
            .union(Position::TOP_SIDE_LEFT)
            .union(Position::BOTTOM_FRONT_LEFT);
        let right = Position::REAR_RIGHT
            .union(Position::SIDE_RIGHT)
            .union(Position::FRONT_RIGHT_CENTER)
            .union(Position::TOP_FRONT_RIGHT)
            .union(Position::TOP_REAR_RIGHT)
            .union(Position::TOP_SIDE_RIGHT)
            .union(Position::BOTTOM_FRONT_RIGHT);
        let lfe = Position::LFE1.union(Position::LFE2);
        positions
            .iter()
            .map(|p| {
                if front_l.contains(p) {
                    (1., 0.)
                } else if front_r.contains(p) {
                    (0., 1.)
                } else if left.contains(p) {
                    (H, 0.)
                } else if right.contains(p) {
                    (0., H)
                } else if lfe.contains(p) {
                    (0., 0.)
                } else {
                    (H, H)
                }
            })
            .collect()
    } else {
        vec![(1. / channels.count() as f32, 1. / channels.count() as f32); channels.count()]
    };
    let (l, r) = w
        .iter()
        .fold((0_f32, 0_f32), |(l, r), (a, b)| (l + a.abs(), r + b.abs()));
    for (a, b) in &mut w {
        *a *= 1. / l.max(1.);
        *b *= 1. / r.max(1.);
    }
    w
}
#[cfg(test)]
mod tests {
    use super::*;
    fn wav(rate: u32, channels: u16, samples: &[i16]) -> Vec<u8> {
        let mut b = Vec::new();
        let len = samples.len() as u32 * 2;
        b.extend(b"RIFF");
        b.extend((36 + len).to_le_bytes());
        b.extend(b"WAVEfmt ");
        b.extend(16_u32.to_le_bytes());
        b.extend(1_u16.to_le_bytes());
        b.extend(channels.to_le_bytes());
        b.extend(rate.to_le_bytes());
        b.extend((rate * u32::from(channels) * 2).to_le_bytes());
        b.extend((channels * 2).to_le_bytes());
        b.extend(16_u16.to_le_bytes());
        b.extend(b"data");
        b.extend(len.to_le_bytes());
        for s in samples {
            b.extend(s.to_le_bytes());
        }
        b
    }
    #[test]
    fn ordinary_wav_exact_mono_final_short_chunk_and_corrupt_cache() -> Result<()> {
        let d = tempfile::tempdir()?;
        let bytes = wav(
            16_000,
            1,
            &(0..32_003)
                .map(|i| (i % 251) as i16 * 64 - 8000)
                .collect::<Vec<_>>(),
        );
        let path = d.path().join("source.wav");
        std::fs::write(&path, &bytes)?;
        let req = DecodeRequest {
            encoded: path,
            output: d.path().join("ready"),
            media_type: Some("audio/wav".into()),
            source_hash: blake3::hash(&bytes).to_hex().to_string(),
            max_disk_bytes: crate::MAX_DISK,
        };
        let m = decode_file(&req)?;
        assert_eq!(
            (
                m.source_frames,
                m.source_rate,
                m.source_channels,
                m.output_frames
            ),
            (32_003, 16_000, 1, 96_009)
        );
        let r = crate::AudioReader::open(&req.output)?;
        assert_eq!(r.pcm_chunk(2)?.len(), 18);
        assert!(r.pcm_chunk(3).is_err());
        assert_eq!(r.pcm_chunk(0)?[..2], [-8000, -8000]);
        assert_eq!(r.waveform(0, 32_003, 37)?.len(), 37);
        Ok(())
    }
    #[test]
    fn downmix_and_malformed_source_are_bounded() -> Result<()> {
        let c = Channels::Positioned(
            Position::FRONT_LEFT
                | Position::FRONT_RIGHT
                | Position::FRONT_CENTER
                | Position::LFE1
                | Position::REAR_LEFT
                | Position::REAR_RIGHT,
        );
        let w = weights(&c);
        let scale = 1. / (1. + 2. * std::f32::consts::FRAC_1_SQRT_2);
        assert_eq!(w[0], (scale, 0.));
        assert_eq!(w[3], (0., 0.));
        let d = tempfile::tempdir()?;
        let path = d.path().join("bad.wav");
        let mut bytes = wav(48_000, 32, &[0; 32]);
        bytes[24..28].copy_from_slice(&u32::MAX.to_le_bytes());
        std::fs::write(&path, &bytes)?;
        let req = DecodeRequest {
            encoded: path,
            output: d.path().join("bad-output"),
            media_type: None,
            source_hash: blake3::hash(&bytes).to_hex().to_string(),
            max_disk_bytes: crate::MAX_DISK,
        };
        assert!(decode_file(&req).is_err());
        assert!(!req.output.exists());
        Ok(())
    }
    #[test]
    fn float_pcm_preserves_waveform_extrema_and_reports_nonfinite_silence() -> Result<()> {
        let d = tempfile::tempdir()?;
        let values = [2.0_f32, -3.0, f32::NAN, f32::INFINITY, 0.5];
        let mut bytes = wav(48000, 1, &[0; 10]);
        bytes[20..22].copy_from_slice(&3_u16.to_le_bytes());
        bytes[28..32].copy_from_slice(&(48000_u32 * 4).to_le_bytes());
        bytes[32..34].copy_from_slice(&4_u16.to_le_bytes());
        bytes[34..36].copy_from_slice(&32_u16.to_le_bytes());
        for (i, v) in values.iter().enumerate() {
            bytes[44 + i * 4..48 + i * 4].copy_from_slice(&v.to_le_bytes());
        }
        let input = d.path().join("float.wav");
        std::fs::write(&input, &bytes)?;
        let req = DecodeRequest {
            encoded: input,
            output: d.path().join("output"),
            source_hash: blake3::hash(&bytes).to_hex().to_string(),
            media_type: Some("audio/wav".into()),
            max_disk_bytes: crate::MAX_DISK,
        };
        let m = decode_file(&req)?;
        assert_eq!(m.source_frames, 5);
        assert_eq!(m.nonfinite_samples, 2);
        let r = crate::AudioReader::open(&req.output)?;
        let wave = r.waveform(0, 5, 1)?;
        assert_eq!((wave[0].min, wave[0].max), (-3., 2.));
        assert_eq!(
            r.pcm_chunk(0)?,
            vec![32767, 32767, -32768, -32768, 0, 0, 0, 0, 16384, 16384]
        );
        Ok(())
    }
}
