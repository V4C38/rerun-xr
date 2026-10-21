//! Admit footer/protobuf/Arrow metadata before allocating it. The conversion and
//! CRC/version semantics remain the pinned SDK's; no private reimplementation of
//! the manifest format is used.
use super::budget::{PageBudget, PageCharge, PageTicket};
use anyhow::{Context, Result, ensure};
use re_log_encoding::{
    ToApplication as _,
    rrd::{Decodable as _, StreamFooter, StreamHeader},
};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom},
    path::Path,
    sync::Arc,
};
pub struct AdmittedFooter {
    pub footer: re_log_encoding::RrdFooter,
    pub charges: Vec<Arc<PageCharge>>,
}
pub fn read(
    path: &Path,
    budget: &Arc<PageBudget>,
    ticket: &PageTicket,
    max_decoded_bytes: u64,
) -> Result<Option<AdmittedFooter>> {
    ticket.check()?;
    let mut file = File::open(path)?;
    let length = file.metadata()?.len();
    ensure!(
        length >= StreamHeader::ENCODED_SIZE_BYTES as u64,
        "File is too small to be an RRD"
    );
    let mut header = vec![0; StreamHeader::ENCODED_SIZE_BYTES];
    file.read_exact(&mut header)?;
    StreamHeader::from_rrd_bytes(&header)?;
    if length < StreamFooter::ENCODED_SIZE_BYTES as u64 {
        return Ok(None);
    }
    file.seek(SeekFrom::End(-(StreamFooter::ENCODED_SIZE_BYTES as i64)))?;
    let mut tail = vec![0; StreamFooter::ENCODED_SIZE_BYTES];
    file.read_exact(&mut tail)?;
    let Ok(footer) = StreamFooter::from_rrd_bytes(&tail) else {
        return Ok(None);
    };
    let Some(entry) = footer.entries.first() else {
        return Ok(None);
    };
    let span = entry.rrd_footer_byte_span_from_start_excluding_header;
    ensure!(
        span.start
            .checked_add(span.len)
            .is_some_and(|end| end <= length),
        "RRD footer points outside its source file"
    );
    // Repeated empty protobuf messages can amplify metadata. A conservative
    // admission protects even malformed input before invoking the pinned decoder.
    let transport_bytes = span
        .len
        .checked_mul(256)
        .and_then(|n| n.checked_add(1024 * 1024))
        .context("Footer metadata reservation overflow")?;
    let transport_charge = budget.reserve(transport_bytes)?;
    let count = usize::try_from(span.len)?;
    let mut payload = vec![0; count];
    file.seek(SeekFrom::Start(span.start))?;
    file.read_exact(&mut payload)?;
    ensure!(
        StreamFooter::compute_crc(&payload) == entry.crc_excluding_header,
        "RRD footer CRC mismatch"
    );
    let transport = re_protos::log_msg::v1alpha1::RrdFooter::from_rrd_bytes(&payload)?;
    ensure!(
        !transport.manifests.is_empty() && transport.manifests.len() <= 128,
        "RRD footer has no stores or exceeds bounded store count"
    );
    let mut decoded = 0u64;
    for manifest in &transport.manifests {
        ticket.check()?;
        let data = manifest
            .data
            .as_ref()
            .context("RRD manifest has no dataframe")?;
        let size = match re_protos::common::v1alpha1::Compression::try_from(data.compression)? {
            re_protos::common::v1alpha1::Compression::Lz4 => data.uncompressed_size,
            _ => data.payload.as_ref().map_or(0, |bytes| bytes.len() as u64),
        };
        decoded = decoded
            .checked_add(size)
            .filter(|&bytes| bytes <= max_decoded_bytes)
            .context("RRD footer exceeds decoded manifest allowance")?;
    }
    // Arrow materialization plus both virtual-index maps and descriptor trees.
    let decoded_charge = budget.reserve(
        decoded
            .checked_mul(32)
            .context("Decoded manifest reservation overflow")?,
    )?;
    ticket.check()?;
    let footer = transport.to_application(())?;
    ticket.check()?;
    Ok(Some(AdmittedFooter {
        footer,
        charges: vec![transport_charge, decoded_charge],
    }))
}
