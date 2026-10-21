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
    let scan_charge = budget.reserve(64 * 1024)?;
    let Some(streams) = super::streams::scan(path, ticket)? else {
        return Ok(None);
    };
    let mut file = File::open(path)?;
    let mut combined = re_log_encoding::RrdFooter::default();
    let mut charges = vec![scan_charge];
    let mut total_decoded = 0u64;
    let mut merge_charges = std::collections::HashMap::new();
    for stream in streams {
        file.seek(SeekFrom::Start(
            stream.end - StreamFooter::ENCODED_SIZE_BYTES as u64,
        ))?;
        let mut tail = vec![0; StreamFooter::ENCODED_SIZE_BYTES];
        file.read_exact(&mut tail)?;
        let footer = StreamFooter::from_rrd_bytes(&tail)?;
        let entry = &footer.entries[0];
        let span = re_chunk::Span::from_start_len(stream.payload_start, stream.payload_len);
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
            transport.manifests.len() <= 128,
            "RRD footer exceeds bounded store count"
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
                .filter(|&bytes| {
                    bytes
                        .checked_add(total_decoded)
                        .is_some_and(|n| n <= max_decoded_bytes)
                })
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
        total_decoded += decoded;
        charges.extend([transport_charge, decoded_charge]);
        for (id, mut raw) in footer.manifests {
            // Only the physical address column changes. All source identities and clocks remain original.
            use re_chunk::external::arrow::{
                array::{Array as _, UInt64Array},
                record_batch::RecordBatch,
            };
            let column = raw
                .data
                .schema()
                .index_of(re_chunk_index::RawRrdManifest::COLUMN_CHUNK_BYTE_OFFSET.name)?;
            let offsets = raw
                .data
                .column(column)
                .as_any()
                .downcast_ref::<UInt64Array>()
                .context("RRD manifest offsets are not u64")?;
            ensure!(
                offsets.null_count() == 0,
                "RRD manifest has null chunk offsets"
            );
            let sizes = raw.col_chunk_byte_size()?;
            let relocated = offsets
                .values()
                .iter()
                .zip(sizes.iter())
                .map(|(&offset, size)| {
                    let absolute = offset
                        .checked_add(stream.start)
                        .context("RRD chunk offset overflow")?;
                    ensure!(
                        size > 0
                            && absolute >= stream.start + StreamHeader::ENCODED_SIZE_BYTES as u64
                            && absolute
                                .checked_add(size)
                                .is_some_and(|end| end <= stream.end_message),
                        "RRD chunk span escapes its original stream"
                    );
                    ensure!(
                        absolute
                            >= stream.start
                                + (StreamHeader::ENCODED_SIZE_BYTES
                                    + re_log_encoding::rrd::MessageHeader::ENCODED_SIZE_BYTES)
                                    as u64,
                        "RRD chunk header escapes its original stream"
                    );
                    file.seek(SeekFrom::Start(
                        absolute - re_log_encoding::rrd::MessageHeader::ENCODED_SIZE_BYTES as u64,
                    ))?;
                    let mut header = [0; re_log_encoding::rrd::MessageHeader::ENCODED_SIZE_BYTES];
                    file.read_exact(&mut header)?;
                    let header = re_log_encoding::rrd::MessageHeader::from_rrd_bytes(&header)?;
                    ensure!(
                        header.kind == re_log_encoding::rrd::MessageKind::ArrowMsg
                            && header.len == size,
                        "RRD manifest chunk span is not an Arrow frame"
                    );
                    Ok(absolute)
                })
                .collect::<Result<Vec<u64>>>()?;
            let mut columns = raw.data.columns().to_vec();
            columns[column] = Arc::new(UInt64Array::from(relocated));
            raw.data = RecordBatch::try_new(raw.data.schema(), columns)?;
            ensure!(
                combined.manifests.contains_key(&id) || combined.manifests.len() < 128,
                "RRD concatenation exceeds bounded store count"
            );
            if let Some(previous) = combined.manifests.remove(&id) {
                let merge_charge = budget.reserve(
                    total_decoded
                        .checked_mul(32)
                        .context("Manifest merge admission overflow")?,
                )?;
                raw = re_chunk_index::RawRrdManifest::merge(id.clone(), vec![previous, raw])?;
                merge_charges.insert(id.clone(), merge_charge);
            }
            combined.manifests.insert(id, raw);
        }
        ticket.check()?;
    }
    if combined.manifests.is_empty() {
        return Ok(None);
    }
    charges.extend(merge_charges.into_values());
    Ok(Some(AdmittedFooter {
        footer: combined,
        charges,
    }))
}
