//! Preserve application/store provenance and exact active/default blueprint
//! commands without decoding recording Arrow payloads. Uses pinned frame and
//! LogMsg migration code, including the application-id injector.
use super::budget::{PageBudget, PageCharge, PageTicket};
use anyhow::{Context, Result, ensure};
use re_byte_size::SizeBytes as _;
use re_log_encoding::{
    CachingApplicationIdInjector,
    rrd::{
        Decodable as _, DecoderEntrypoint as _, MessageHeader, MessageKind, StreamFooter,
        StreamHeader,
    },
};
use re_log_msg::LogMsg;
use std::{
    collections::BTreeMap,
    fs::File,
    io::{Read, Seek, SeekFrom},
    path::Path,
    sync::Arc,
};
pub struct SourceMetadata {
    pub messages: Vec<LogMsg>,
    _charges: Vec<Arc<PageCharge>>,
}
pub fn read(path: &Path, budget: &Arc<PageBudget>, ticket: &PageTicket) -> Result<SourceMetadata> {
    let mut file = File::open(path)?;
    let streams = super::streams::scan(path, ticket)?
        .context("Indexed metadata requires complete RRD stream footers")?;
    let mut injector = CachingApplicationIdInjector::default();
    let mut rows = BTreeMap::<String, (LogMsg, Arc<PageCharge>)>::new();
    for stream in streams {
        let length = stream.end;
        file.seek(SeekFrom::Start(stream.start))?;
        let mut bytes = vec![0; StreamHeader::ENCODED_SIZE_BYTES];
        file.read_exact(&mut bytes)?;
        let (version, _) = StreamHeader::from_rrd_bytes(&bytes)?.to_version_and_options()?;
        let mut offset = stream.start + StreamHeader::ENCODED_SIZE_BYTES as u64;
        loop {
            ticket.check()?;
            if offset == length {
                break;
            }
            ensure!(
                offset
                    .checked_add(MessageHeader::ENCODED_SIZE_BYTES as u64)
                    .is_some_and(|end| end <= length),
                "Truncated source metadata frame"
            );
            file.seek(SeekFrom::Start(offset))?;
            let mut header_bytes = [0u8; MessageHeader::ENCODED_SIZE_BYTES];
            file.read_exact(&mut header_bytes)?;
            let header = MessageHeader::from_rrd_bytes(&header_bytes)?;
            offset += MessageHeader::ENCODED_SIZE_BYTES as u64;
            ensure!(
                offset
                    .checked_add(header.len)
                    .is_some_and(|end| end <= length),
                "Source metadata span exceeds RRD file"
            );
            match header.kind {
                MessageKind::End => {
                    ensure!(
                        offset.checked_add(header.len).and_then(
                            |end| end.checked_add(StreamFooter::ENCODED_SIZE_BYTES as u64)
                        ) == Some(length),
                        "RRD metadata End frame does not match its original stream"
                    );
                    break;
                }
                MessageKind::ArrowMsg => {}
                kind @ (MessageKind::SetStoreInfo | MessageKind::BlueprintActivationCommand) => {
                    ensure!(
                        header.len <= 1024 * 1024,
                        "Source metadata control exceeds1MiB"
                    );
                    let mut charge = budget.reserve(
                        header
                            .len
                            .checked_mul(32)
                            .and_then(|bytes| bytes.checked_add(8192))
                            .context("Source metadata admission overflow")?,
                    )?;
                    let mut bytes = vec![0; usize::try_from(header.len)?];
                    file.read_exact(&mut bytes)?;
                    if let Some(message) = LogMsg::decode(
                        bytes.into(),
                        re_chunk::Span::from_start_len(0, header.len),
                        kind,
                        &mut injector,
                        Some(version),
                    )? {
                        let size = message
                            .total_size_bytes()
                            .checked_mul(2)
                            .and_then(|bytes| bytes.checked_add(8192))
                            .context("Source metadata size overflow")?;
                        ensure!(
                            size <= charge.bytes(),
                            "Decoded metadata exceeds admitted allocation"
                        );
                        Arc::get_mut(&mut charge)
                            .context("Unpublished metadata lease is shared")?
                            .shrink_to(size)?;
                        let keys = match &message {
                            LogMsg::SetStoreInfo(info) => {
                                vec![format!("store/{}", info.info.store_id)]
                            }
                            LogMsg::BlueprintActivationCommand(command) => {
                                let app = command.blueprint_id.application_id();
                                let mut keys = Vec::new();
                                if command.make_active {
                                    keys.push(format!("active/{app}"));
                                }
                                if command.make_default {
                                    keys.push(format!("default/{app}"));
                                }
                                keys
                            }
                            _ => Vec::new(),
                        };
                        for key in keys {
                            ensure!(
                                rows.contains_key(&key) || rows.len() < 256,
                                "Source metadata store/application inventory exceeds bound"
                            );
                            let mut state = message.clone();
                            if let LogMsg::BlueprintActivationCommand(command) = &mut state {
                                command.make_active = key.starts_with("active/");
                                command.make_default = key.starts_with("default/");
                            }
                            rows.insert(key, (state, charge.clone()));
                        }
                    }
                }
            }
            offset += header.len;
        }
    }
    let (messages, charges) = rows.into_values().unzip();
    Ok(SourceMetadata {
        messages,
        _charges: charges,
    })
}
