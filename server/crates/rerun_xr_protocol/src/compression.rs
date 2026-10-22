//! Negotiated zstd transport envelope. Typed resources and content identities stay canonical.
use crate::{HEADER_SIZE, Header, MAX_PAYLOAD};
use anyhow::{Context as _, Result, ensure};
use std::borrow::Cow;
pub const FLAG_ZSTD: u16 = 1;
// Original zstd1.5.7 estimateCCtxSize_usingCParams(level1, windowLog20)
// is at most582680bytes for0..64MiB input. Reserve2MiB before construction.
pub const CONTEXT_BOUND: usize = 2 * 1024 * 1024;
pub const MAX_WINDOW: u64 = MAX_PAYLOAD as u64;
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct FrameInfo {
    pub decoded_bytes: usize,
    pub window_bytes: u64,
}
/// Inspect the entire standard frame before reserving output. We require one
/// content-sized, checksummed, dictionary-free frame; never skippable/concatenated data.
pub fn inspect(input: &[u8]) -> Result<FrameInfo> {
    ensure!(
        input.len() >= 6 && input[..4] == [0x28, 0xb5, 0x2f, 0xfd],
        "Expected one standard zstd frame"
    );
    let descriptor = input[4];
    let single = descriptor & 0x20 != 0;
    let size_flag = descriptor >> 6;
    ensure!(
        descriptor & 0x1b == 0 && descriptor & 4 != 0,
        "Zstd requires checksum and no dictionary/reserved fields"
    );
    let mut at = 5;
    let mut window = 0;
    if !single {
        let value = *input.get(at).context("Truncated zstd window")?;
        at += 1;
        let base = 1u64 << ((value >> 3) as u32 + 10);
        window = base + (base >> 3) * u64::from(value & 7);
        ensure!(window <= MAX_WINDOW, "Zstd window exceeds limit");
    }
    let count = match size_flag {
        0 => {
            ensure!(single, "Zstd content size is required");
            1
        }
        1 => 2,
        2 => 4,
        _ => 8,
    };
    ensure!(input.len() >= at + count, "Truncated zstd content size");
    let mut decoded = 0u64;
    for (i, value) in input[at..at + count].iter().enumerate() {
        decoded |= u64::from(*value) << (i * 8);
    }
    at += count;
    if size_flag == 1 {
        decoded += 256;
    }
    ensure!(
        decoded <= MAX_PAYLOAD as u64,
        "Zstd decoded payload exceeds limit"
    );
    if single {
        window = decoded;
    }
    let mut blocks = 0;
    loop {
        blocks += 1;
        ensure!(blocks <= 65536, "Zstd block count exceeds limit");
        ensure!(input.len() >= at + 3, "Truncated zstd block header");
        let block = u32::from(input[at])
            | (u32::from(input[at + 1]) << 8)
            | (u32::from(input[at + 2]) << 16);
        at += 3;
        let kind = (block >> 1) & 3;
        let size = (block >> 3) as usize;
        ensure!(kind != 3 && size <= 128 * 1024, "Invalid zstd block");
        let stored = if kind == 1 { 1 } else { size };
        at = at.checked_add(stored).context("Zstd block overflow")?;
        ensure!(at <= input.len(), "Truncated zstd block");
        if block & 1 != 0 {
            break;
        }
    }
    ensure!(
        at.checked_add(4) == Some(input.len()),
        "Zstd checksum/trailing frame mismatch"
    );
    Ok(FrameInfo {
        decoded_bytes: decoded as usize,
        window_bytes: window,
    })
}
/// Canonical resources remain byte-identical. Incompressible/small/legacy frames stay raw.
/// Caller must reserve canonical input plus one output buffer before invoking this.
pub fn encode(frame: &[u8]) -> Result<Option<Vec<u8>>> {
    let header = Header::decode(frame)?;
    if header.payload_len < 256 || header.fourcc == *b"NSEG" {
        return Ok(None);
    }
    let source = &frame[HEADER_SIZE..];
    let mut output = vec![0; frame.len() - 16];
    let mut compressor = zstd::bulk::Compressor::new(1)?;
    compressor.set_parameter(zstd::zstd_safe::CParameter::ChecksumFlag(true))?;
    compressor.set_parameter(zstd::zstd_safe::CParameter::WindowLog(20))?;
    let size = match compressor.compress_to_buffer(source, &mut output[HEADER_SIZE..]) {
        Ok(size) => size,
        Err(error)
            if error
                .to_string()
                .contains("Destination buffer is too small") =>
        {
            return Ok(None);
        }
        Err(error) => return Err(error.into()),
    };
    ensure!(
        compressor.context_mut().sizeof() <= CONTEXT_BOUND,
        "Compression context exceeds admitted limit"
    );
    output[..HEADER_SIZE].copy_from_slice(&frame[..HEADER_SIZE]);
    output[6..8].copy_from_slice(&FLAG_ZSTD.to_le_bytes());
    output[20..24].copy_from_slice(&(size as u32).to_le_bytes());
    output.truncate(HEADER_SIZE + size);
    ensure!(
        inspect(&output[HEADER_SIZE..])?.decoded_bytes == source.len(),
        "Encoder omitted source content size"
    );
    Ok(Some(output))
}
pub fn decode(frame: &[u8], negotiated: bool) -> Result<Cow<'_, [u8]>> {
    let header = Header::decode_wire(frame)?;
    if header.flags == 0 {
        return Ok(Cow::Borrowed(frame));
    }
    ensure!(negotiated, "Zstd was not negotiated");
    ensure!(
        header.fourcc != *b"NSEG",
        "Transport segments cannot themselves be compressed"
    );
    let source = &frame[HEADER_SIZE..];
    let info = inspect(source)?;
    let mut output = vec![0; HEADER_SIZE + info.decoded_bytes];
    output[..HEADER_SIZE].copy_from_slice(&frame[..HEADER_SIZE]);
    output[6..8].copy_from_slice(&0u16.to_le_bytes());
    output[20..24].copy_from_slice(&(info.decoded_bytes as u32).to_le_bytes());
    let mut decoder = zstd::bulk::Decompressor::new()?;
    decoder.set_parameter(zstd::zstd_safe::DParameter::WindowLogMax(26))?;
    let actual = decoder.decompress_to_buffer(source, &mut output[HEADER_SIZE..])?;
    ensure!(actual == info.decoded_bytes, "Zstd decoded length mismatch");
    Header::decode(&output)?;
    Ok(Cow::Owned(output))
}
#[cfg(test)]
mod tests {
    use super::*;
    fn canonical(payload: &[u8]) -> Vec<u8> {
        Header {
            fourcc: *b"TEST",
            minor: 1,
            flags: 0,
            blob_id: crate::blob_id(*b"TEST", payload),
            entity_idx: 37,
            payload_len: payload.len() as u32,
        }
        .encode(payload)
        .unwrap()
    }
    #[test]
    fn canonical_identity_and_legacy_bytes_survive_transport() {
        let source = canonical(&vec![42; 32768]);
        let encoded = encode(&source).unwrap().unwrap();
        assert!(encoded.len() < source.len() / 10);
        assert_eq!(&encoded[8..20], &source[8..20]);
        assert_eq!(decode(&encoded, true).unwrap().as_ref(), source);
        assert!(decode(&encoded, false).is_err());
        assert!(Header::decode(&encoded).is_err());
        let mut legacy = source.clone();
        legacy[4] = 0;
        let compressed_legacy = encode(&legacy).unwrap().unwrap();
        assert_eq!(decode(&compressed_legacy, true).unwrap().as_ref(), legacy);
        assert!(decode(&compressed_legacy, false).is_err());
        assert_eq!(decode(&legacy, false).unwrap().as_ref(), legacy);
    }
    #[test]
    fn corrupt_truncated_concatenated_and_bombs_fail_before_publication() {
        let source = canonical(&vec![0; 65536]);
        let encoded = encode(&source).unwrap().unwrap();
        let mut corrupt = encoded.clone();
        *corrupt.last_mut().unwrap() ^= 1;
        assert!(decode(&corrupt, true).is_err());
        for n in 0..encoded.len() {
            assert!(decode(&encoded[..n], true).is_err());
        }
        let body = &encoded[HEADER_SIZE..];
        let mut concat = body.to_vec();
        concat.extend(body);
        assert!(inspect(&concat).is_err());
        let mut bomb = vec![0x28, 0xb5, 0x2f, 0xfd, 0xe4];
        bomb.extend(u64::MAX.to_le_bytes());
        assert!(inspect(&bomb).is_err());
        let mut no_size = body.to_vec();
        no_size[4] &= 0x1f;
        assert!(inspect(&no_size).is_err());
        let mut dictionary = body.to_vec();
        dictionary[4] |= 1;
        assert!(inspect(&dictionary).is_err());
    }
    #[test]
    fn no_undocumented_header_flags() {
        let mut source = canonical(&vec![1; 256]);
        source[6] = 2;
        assert!(Header::decode_wire(&source).is_err());
        assert!(decode(&source, true).is_err());
    }
    #[test]
    fn independent_original_c_abi_goldens() {
        let data: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/zstd/transport.json"
        ))
        .unwrap();
        fn bytes(text: &str) -> Vec<u8> {
            text.as_bytes()
                .chunks_exact(2)
                .map(|h| u8::from_str_radix(std::str::from_utf8(h).unwrap(), 16).unwrap())
                .collect()
        }
        for value in data["valid"].as_array().unwrap() {
            let raw = bytes(value["canonical_hex"].as_str().unwrap());
            let encoded = bytes(value["wire_hex"].as_str().unwrap());
            assert_eq!(decode(&encoded, true).unwrap().as_ref(), raw);
            crate::PointTile::decode(&raw[HEADER_SIZE..]).unwrap();
        }
        for value in data["invalid"].as_array().unwrap() {
            let encoded = bytes(value["wire_hex"].as_str().unwrap());
            assert!(decode(&encoded, true).is_err(), "{}", value["name"]);
        }
    }

    #[test]
    fn maximum_payload_is_bounded_and_incompressible_input_stays_raw() {
        let source = canonical(&vec![0; MAX_PAYLOAD]);
        let encoded = encode(&source).unwrap().unwrap();
        assert_eq!(decode(&encoded, true).unwrap().as_ref(), source);
        let mut state = 0x12345678u32;
        let random = (0..65536)
            .map(|_| {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                state as u8
            })
            .collect::<Vec<_>>();
        assert!(encode(&canonical(&random)).unwrap().is_none());
    }
}
