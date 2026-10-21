//! Bounded CPU audio decoding and immutable, checksummed disk PCM/waveform files.
//! Decoding belongs in the separately heap-limited worker, never a socket task.
pub mod cache;
mod decode;
pub mod delivery;
mod spool;
pub mod worker;
use anyhow::{Result, ensure};
pub use decode::decode_file;
use serde::{Deserialize, Serialize};
pub use spool::{AudioManifest, AudioReader, FileDigest, WaveBucket};
pub const SAMPLE_RATE: u32 = 48_000;
pub const SDK_REV: &str = "da3164fcb09437b5b32375460a8626cd3f960ddd";
pub const MAX_ENCODED: u64 = 64 * 1024 * 1024;
pub const MAX_DISK: u64 = 256 * 1024 * 1024;
pub const MAX_CHANNELS: usize = 32;
pub const MAX_SOURCE_RATE: u32 = 384_000;
pub const MAX_PACKET_FRAMES: usize = 65_536;
pub const MAX_PACKET_BYTES: usize = 1024 * 1024;
pub const MAX_SECONDS: u64 = 3600;
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct DecodeRequest {
    pub encoded: std::path::PathBuf,
    pub output: std::path::PathBuf,
    pub media_type: Option<String>,
    pub source_hash: String,
    pub max_disk_bytes: u64,
}
impl DecodeRequest {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.source_hash.len() == 64 && self.source_hash.bytes().all(|c| c.is_ascii_hexdigit()),
            "Invalid source hash"
        );
        ensure!(
            (4096..=MAX_DISK).contains(&self.max_disk_bytes),
            "Invalid audio disk budget"
        );
        ensure!(
            self.media_type.as_ref().is_none_or(|v| v.len() <= 128),
            "Audio media type too long"
        );
        ensure!(
            self.encoded.is_absolute() && self.output.is_absolute(),
            "Audio worker paths must be absolute"
        );
        let meta = std::fs::symlink_metadata(&self.encoded)?;
        ensure!(
            meta.is_file() && meta.len() > 0 && meta.len() <= MAX_ENCODED,
            "Audio source exceeds encoded budget or is not a regular file"
        );
        ensure!(!self.output.exists(), "Audio output already exists");
        Ok(())
    }
}
