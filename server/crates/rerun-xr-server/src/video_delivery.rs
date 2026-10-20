//! Credit-based video transport. Pending packets and unacknowledged packets are
//! separately bounded; an acknowledgement means the decoder consumed input.
use anyhow::{Context, Result, ensure};
use rerun_xr_protocol::{
    Header,
    video::{VIDEO_WINDOW_BYTES, VIDEO_WINDOW_SAMPLES, VideoSample, VideoStreamControl},
};
use std::collections::{HashMap, VecDeque};

pub struct VideoPacket {
    pub frame: Vec<u8>,
}

pub struct VideoDelivery {
    pub config: VideoStreamControl,
    pending: VecDeque<VideoSample>,
    pending_bytes: usize,
    outstanding: HashMap<u64, usize>,
    outstanding_bytes: usize,
    ordinal: u32,
    eof: bool,
    end_sent: bool,
}
impl VideoDelivery {
    pub fn new(config: VideoStreamControl, samples: Vec<VideoSample>) -> Result<Self> {
        config.validate()?;
        ensure!(
            samples.first().is_some_and(|s| s.keyframe),
            "Video generation must begin at a keyframe"
        );
        let mut delivery = Self {
            config,
            pending: VecDeque::new(),
            pending_bytes: 0,
            outstanding: HashMap::new(),
            outstanding_bytes: 0,
            ordinal: 0,
            eof: false,
            end_sent: false,
        };
        delivery.append(samples)?;
        Ok(delivery)
    }
    /// Append contiguous decode-order source samples. Caller owns source ordinals
    /// and must never append a repeated or skipped dependent sample.
    pub fn append(&mut self, samples: Vec<VideoSample>) -> Result<()> {
        ensure!(!self.eof, "Cannot append after video EOF");
        let remaining = u32::try_from(self.pending.len().saturating_add(samples.len()))?;
        self.ordinal
            .checked_add(remaining)
            .context("Video sample ordinal exhausted")?;
        let mut bytes = self.pending_bytes;
        ensure!(
            self.pending.len().saturating_add(samples.len()) <= 4096,
            "Pending video sample limit"
        );
        for sample in &samples {
            ensure!(
                sample.stream_id == self.config.stream_id && sample.codec == self.config.codec,
                "Video generation mismatch"
            );
            let size = 24 + 16 + sample.data.len();
            ensure!(
                !sample.data.is_empty() && size <= VIDEO_WINDOW_BYTES,
                "Video sample exceeds credit window"
            );
            bytes = bytes
                .checked_add(size)
                .ok_or_else(|| anyhow::anyhow!("Video size overflow"))?;
        }
        ensure!(bytes <= 64 * 1024 * 1024, "Pending video byte limit");
        self.pending.extend(samples);
        self.pending_bytes = bytes;
        Ok(())
    }
    pub fn set_target(&mut self, target_pts: i64) {
        self.config.target_pts = target_pts;
    }
    pub fn mark_eof(&mut self) {
        self.eof = true;
    }
    pub fn pending_samples(&self) -> usize {
        self.pending.len()
    }
    pub fn outstanding_samples(&self) -> usize {
        self.outstanding.len()
    }
    pub fn outstanding_bytes(&self) -> usize {
        self.outstanding_bytes
    }
    pub fn take_ready(&mut self) -> Result<Vec<VideoPacket>> {
        let mut packets = Vec::new();
        while self.outstanding_samples() < VIDEO_WINDOW_SAMPLES {
            let Some(next) = self.pending.front() else {
                break;
            };
            let size = 40 + next.data.len();
            if self.outstanding_bytes() + size > VIDEO_WINDOW_BYTES {
                break;
            }
            let ordinal = self
                .ordinal
                .checked_add(1)
                .ok_or_else(|| anyhow::anyhow!("Video sample ordinal exhausted"))?;
            let sample_id = (u64::from(self.config.stream_id) << 32) | u64::from(ordinal);
            let payload = next.encode_minor(1)?;
            let frame = Header {
                fourcc: *b"VSMP",
                minor: 1,
                flags: 0,
                blob_id: sample_id,
                entity_idx: self.config.entity_idx,
                payload_len: payload.len() as u32,
            }
            .encode(&payload)?;
            self.pending.pop_front();
            self.pending_bytes -= size;
            self.ordinal = ordinal;
            self.outstanding.insert(sample_id, size);
            self.outstanding_bytes += size;
            packets.push(VideoPacket { frame });
        }
        Ok(packets)
    }
    /// Duplicate acknowledgements are idempotent. Unknown ids cannot grant credit.
    pub fn acknowledge(&mut self, sample_id: u64) -> Result<bool> {
        ensure!(
            sample_id >> 32 == u64::from(self.config.stream_id),
            "Acknowledgement belongs to another generation"
        );
        if let Some(bytes) = self.outstanding.remove(&sample_id) {
            self.outstanding_bytes -= bytes;
            Ok(true)
        } else {
            Ok(false)
        }
    }
    /// EOF is sent after all encoded packets, so the client can drain then flush.
    pub fn take_end(&mut self) -> bool {
        if self.eof && self.pending.is_empty() && !self.end_sent {
            self.end_sent = true;
            true
        } else {
            false
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_protocol::video::Codec;
    fn config() -> VideoStreamControl {
        VideoStreamControl {
            stream_id: 9,
            entity_idx: 7,
            view_id: 3,
            codec: Codec::H264,
            width: 1920,
            height: 1200,
            timescale: 1_000_000_000,
            pts_origin: 1_777_436_785_302_221_000,
            target_pts: 1_777_436_788_302_221_000,
            csd0: vec![],
            csd1: vec![],
            color_matrix: "unspecified".into(),
            full_range: None,
        }
    }
    fn samples(count: usize, size: usize) -> Vec<VideoSample> {
        (0..count)
            .map(|i| VideoSample {
                stream_id: 9,
                codec: Codec::H264,
                keyframe: i == 0,
                pts: config().pts_origin + i as i64 * 33_333_333,
                data: vec![1; size],
            })
            .collect()
    }
    #[test]
    fn credits_bound_gop_and_native_pts() -> Result<()> {
        let mut delivery = VideoDelivery::new(config(), samples(150, 1024))?;
        delivery.mark_eof();
        delivery.set_target(config().target_pts + 1);
        assert_eq!(delivery.config.target_pts, config().target_pts + 1);
        let first = delivery.take_ready()?;
        assert_eq!(delivery.outstanding_samples(), 32);
        assert_eq!(first.len(), 32);
        assert!(delivery.take_ready()?.is_empty());
        let header = Header::decode(&first[0].frame)?;
        let sample = VideoSample::decode_minor(&first[0].frame[24..], 1)?;
        assert_eq!(header.blob_id, (9u64 << 32) | 1);
        assert_eq!(sample.pts, config().pts_origin);
        assert!(!delivery.take_end());
        assert!(delivery.acknowledge(header.blob_id)?);
        assert!(!delivery.acknowledge(header.blob_id)?);
        assert_eq!(delivery.take_ready()?.len(), 1);
        assert!(delivery.acknowledge(1u64 << 32).is_err());
        while delivery.pending_samples() > 0 {
            let ids = delivery.outstanding.keys().copied().collect::<Vec<_>>();
            for id in ids {
                delivery.acknowledge(id)?;
            }
            delivery.take_ready()?;
        }
        assert!(delivery.take_end());
        assert!(!delivery.take_end());
        Ok(())
    }
    #[test]
    fn byte_credit_and_transactional_append() -> Result<()> {
        let mut delivery = VideoDelivery::new(config(), samples(10, 2 * 1024 * 1024))?;
        assert_eq!(delivery.take_ready()?.len(), 3);
        assert!(delivery.outstanding_bytes() <= VIDEO_WINDOW_BYTES);
        let before = delivery.pending_samples();
        let mut bad = samples(1, 1);
        bad[0].stream_id = 10;
        assert!(delivery.append(bad).is_err());
        assert_eq!(delivery.pending_samples(), before);
        delivery.mark_eof();
        assert!(delivery.append(samples(1, 1)).is_err());
        assert!(VideoDelivery::new(config(), samples(1, VIDEO_WINDOW_BYTES)).is_err());
        Ok(())
    }
}
