//! Derived PCM delivery demand, independent of the original AssetAudio row clock.
use anyhow::{Result, ensure};
use serde::Serialize;

#[derive(Clone, Debug, Serialize)]
pub struct PcmDeliveryStream {
    pub identity: String,
    pub frame_bytes: u64,
    pub frames_per_second: f64,
    pub blob_ids: Vec<u64>,
}
impl PcmDeliveryStream {
    pub fn new(
        source_identity: &str,
        source_start: i64,
        frames_per_second: f64,
        blob_ids: Vec<u64>,
    ) -> Result<Self> {
        ensure!(
            frames_per_second.is_finite() && (0.0..=8.0).contains(&frames_per_second),
            "Invalid PCM delivery cadence"
        );
        ensure!(
            !blob_ids.is_empty() && blob_ids.len() <= 64,
            "PCM delivery group exceeds bound"
        );
        let mut hash = blake3::Hasher::new();
        hash.update(b"rerun-xr-pcm-delivery/v1\0");
        hash.update(source_identity.as_bytes());
        hash.update(&source_start.to_le_bytes());
        Ok(Self {
            identity: format!("audio-pcm:{}", hash.finalize().to_hex()),
            frame_bytes: 24 + 16 + 48_000 * 2 * 2,
            frames_per_second,
            blob_ids,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn shared_source_and_origin_keep_delivery_identity_across_views_and_lookahead() -> Result<()> {
        let a = PcmDeliveryStream::new(
            "original source",
            1_700_000_000_000_000_001,
            1.0,
            vec![1, 2, 3],
        )?;
        let b = PcmDeliveryStream::new(
            "original source",
            1_700_000_000_000_000_001,
            2.0,
            vec![2, 3, 4],
        )?;
        assert_eq!(a.identity, b.identity);
        assert_eq!(a.frame_bytes, 192_040);
        assert_ne!(
            a.identity,
            PcmDeliveryStream::new("original source", 1_700_000_000_000_000_002, 1.0, vec![1])?
                .identity
        );
        assert_ne!(
            a.identity,
            PcmDeliveryStream::new("different source", 1_700_000_000_000_000_001, 1.0, vec![1])?
                .identity
        );
        assert!(
            PcmDeliveryStream::new(&"x".repeat(100_000), 1, 0.0, vec![1])?
                .identity
                .len()
                <= 512
        );
        Ok(())
    }
    #[test]
    fn malformed_cadence_and_unbounded_groups_are_rejected() {
        for rate in [f64::NAN, f64::INFINITY, -1.0, 9.0] {
            assert!(PcmDeliveryStream::new("source", 1, rate, vec![1]).is_err());
        }
        assert!(PcmDeliveryStream::new("source", 1, 1.0, vec![]).is_err());
        assert!(PcmDeliveryStream::new("source", 1, 1.0, vec![1; 65]).is_err());
    }
}
