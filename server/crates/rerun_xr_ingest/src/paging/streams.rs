//! Discover independent RRD containers without scanning or allocating Arrow data.
//! Offsets in each footer are relative to its own original stream header.
use super::budget::PageTicket;
use anyhow::{Context, Result, ensure};
use re_log_encoding::rrd::{
    Decodable as _, MessageHeader, MessageKind, StreamFooter, StreamHeader,
};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom},
    path::Path,
};
#[derive(Clone, Copy)]
pub(crate) struct StreamSpan {
    pub start: u64,
    pub end_message: u64,
    pub payload_start: u64,
    pub payload_len: u64,
    pub end: u64,
}
pub(crate) fn scan(path: &Path, ticket: &PageTicket) -> Result<Option<Vec<StreamSpan>>> {
    let mut file = File::open(path)?;
    let length = file.metadata()?.len();
    let mut start = 0;
    let mut streams = Vec::new();
    ensure!(
        length >= StreamHeader::ENCODED_SIZE_BYTES as u64,
        "File is too small to be an RRD"
    );
    while start < length {
        ticket.check()?;
        ensure!(
            streams.len() < 128,
            "RRD concatenation exceeds 128 independent streams"
        );
        ensure!(
            length - start >= StreamHeader::ENCODED_SIZE_BYTES as u64,
            "Truncated concatenated RRD stream header"
        );
        file.seek(SeekFrom::Start(start))?;
        let mut bytes = [0; StreamHeader::ENCODED_SIZE_BYTES];
        file.read_exact(&mut bytes)?;
        StreamHeader::from_rrd_bytes(&bytes)?.to_version_and_options()?;
        let mut offset = start + StreamHeader::ENCODED_SIZE_BYTES as u64;
        loop {
            ticket.check()?;
            // A genuinely footerless legacy stream remains the eager decoder's responsibility.
            if offset == length {
                return Ok(None);
            }
            ensure!(
                length - offset >= MessageHeader::ENCODED_SIZE_BYTES as u64,
                "Truncated RRD frame header"
            );
            file.seek(SeekFrom::Start(offset))?;
            let mut bytes = [0; MessageHeader::ENCODED_SIZE_BYTES];
            file.read_exact(&mut bytes)?;
            let header = MessageHeader::from_rrd_bytes(&bytes)?;
            let payload = offset + MessageHeader::ENCODED_SIZE_BYTES as u64;
            let payload_end = payload
                .checked_add(header.len)
                .filter(|&end| end <= length)
                .context("RRD frame exceeds source file")?;
            if header.kind == MessageKind::End {
                if payload_end == length && header.len == 0 {
                    return Ok(None);
                }
                let end = payload_end
                    .checked_add(StreamFooter::ENCODED_SIZE_BYTES as u64)
                    .filter(|&end| end <= length)
                    .context("Truncated RRD stream footer")?;
                file.seek(SeekFrom::Start(payload_end))?;
                let mut tail = [0; StreamFooter::ENCODED_SIZE_BYTES];
                file.read_exact(&mut tail)?;
                let footer = StreamFooter::from_rrd_bytes(&tail)?;
                ensure!(
                    footer.entries.len() == 1,
                    "Unsupported RRD stream footer entry count"
                );
                let span = footer.entries[0].rrd_footer_byte_span_from_start_excluding_header;
                ensure!(
                    span.start.checked_add(start) == Some(payload) && span.len == header.len,
                    "RRD footer span does not match its End frame"
                );
                streams.push(StreamSpan {
                    start,
                    end_message: offset,
                    payload_start: payload,
                    payload_len: header.len,
                    end,
                });
                start = end;
                break;
            }
            offset = payload_end;
        }
    }
    Ok(Some(streams))
}
