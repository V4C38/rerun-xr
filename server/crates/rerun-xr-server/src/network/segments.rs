//! Independent16KiB WebSocket messages keep control processing available during
//! a large immutable transfer. Only negotiated peers receive NSEG.
use anyhow::{Result, ensure};
use rerun_xr_protocol::{HEADER_SIZE, Header, MAX_PAYLOAD};
pub const CHUNK_BYTES: usize = 16 * 1024 - HEADER_SIZE - 8;
pub fn encode(transfer: u64, text: bool, bytes: &[u8], offset: usize) -> Result<Vec<u8>> {
    ensure!(
        transfer > 0 && !bytes.is_empty() && offset < bytes.len(),
        "Invalid network segment identity/range"
    );
    ensure!(
        bytes.len()
            <= if text {
                4 * 1024 * 1024
            } else {
                MAX_PAYLOAD + HEADER_SIZE
            },
        "Network frame exceeds source limit"
    );
    let end = bytes.len().min(offset + CHUNK_BYTES);
    let mut payload = Vec::with_capacity(8 + end - offset);
    payload.extend((bytes.len() as u32).to_le_bytes());
    payload.extend((offset as u32).to_le_bytes());
    payload.extend(&bytes[offset..end]);
    Header {
        fourcc: *b"NSEG",
        minor: 1,
        flags: 0,
        blob_id: transfer,
        entity_idx: u32::from(text),
        payload_len: payload.len() as u32,
    }
    .encode(&payload)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independently_framed_and_exact() {
        let source = vec![71; CHUNK_BYTES + 3];
        let first = encode(9, false, &source, 0).unwrap();
        let last = encode(9, false, &source, CHUNK_BYTES).unwrap();
        assert_eq!(first.len(), 16384);
        assert_eq!(&first[..4], b"NSEG");
        assert_eq!(&first[8..16], &9u64.to_le_bytes());
        assert_eq!(&first[24..28], &(source.len() as u32).to_le_bytes());
        assert_eq!(&last[28..32], &(CHUNK_BYTES as u32).to_le_bytes());
        assert_eq!([&first[32..], &last[32..]].concat(), source);
        assert!(encode(0, false, &source, 0).is_err());
        assert!(encode(1, false, &source, source.len()).is_err());
    }
}
