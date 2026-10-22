#[path = "source_diagnostics.rs"]
mod diagnostics;
#[path = "source_input.rs"]
mod input;
use crate::StoreHub;
use anyhow::{Context, Result, bail, ensure};
pub use input::Limits as SourceLimits;
use re_log_channel::{DataSourceMessage, RecvTimeoutError, SmartMessagePayload};
use serde::Serialize;
use std::{
    sync::Arc,
    time::{Duration, Instant},
};

#[derive(Debug, Serialize)]
pub struct LoadReport {
    pub source: String,
    pub log_messages: usize,
    pub manifest_messages: usize,
    pub termination: String,
    /// Raw-file importers can announce their exact StoreId after their first chunk.
    pub provisional_store_contexts: usize,
    pub derived_diagnostic_records: usize,
    #[cfg(feature = "ros")]
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ros: Option<crate::ros::import::ImportReport>,
}

/// Only local recording containers use the direct/paged RRD readers. URLs and
/// directories must pass through the upstream source/importer dispatcher.
pub fn is_local_recording(path: &std::path::Path) -> bool {
    let text = path.to_string_lossy();
    !text.contains("://")
        && path.extension().is_some_and(|extension| {
            extension.eq_ignore_ascii_case("rrd") || extension.eq_ignore_ascii_case("rbl")
        })
}

/// Stable source identity without persisting remote URL credentials or query tokens.
/// Preserve the accepted local recording identity for saved workspaces/reconnect.
pub fn input_origin(path: &std::path::Path) -> Result<String> {
    let source = path.to_str().context("Source path or URL must be UTF-8")?;
    if source.contains("://") {
        Ok(format!(
            "url:{:016x}",
            rerun_xr_protocol::blob_id(*b"URL ", source.as_bytes())
        ))
    } else {
        Ok(format!(
            "{}:{}",
            // Existing MCAP hosts also used this opaque origin prefix; keep saved identities.
            if is_local_recording(path)
                || path
                    .extension()
                    .is_some_and(|ext| ext.eq_ignore_ascii_case("mcap"))
            {
                "rrd"
            } else {
                "file"
            },
            std::fs::canonicalize(path)?.to_string_lossy()
        ))
    }
}

/// Human label never includes URL credentials, query tokens or fragments.
pub fn input_label(path: &std::path::Path) -> String {
    let source = path.to_string_lossy();
    if let Some((_, rest)) = source.split_once("://") {
        let clean = rest.split(['?', '#']).next().unwrap_or(rest);
        clean
            .split_once('/')
            .and_then(|(_, path)| path.rsplit('/').next())
            .filter(|name| !name.is_empty())
            .unwrap_or("Remote source")
            .into()
    } else {
        path.file_name()
            .map(|name| name.to_string_lossy().into_owned())
            .unwrap_or_else(|| "Source".into())
    }
}

/// Consume upstream's file/HTTP/importer/proxy path with a bounded wait.
pub fn load(
    source: &str,
    timeout: Duration,
    live_snapshot: bool,
) -> Result<(StoreHub, LoadReport)> {
    load_with_resources(source, timeout, live_snapshot, None)
}

/// Optional local resource root for ROS marker meshes and textures.
pub fn load_with_resources(
    source: &str,
    timeout: Duration,
    live_snapshot: bool,
    resource_root: Option<std::path::PathBuf>,
) -> Result<(StoreHub, LoadReport)> {
    load_with_limits(
        source,
        timeout,
        live_snapshot,
        resource_root,
        SourceLimits::default(),
    )
}

/// Explicit limits bound finite-file/dataset admission, HTTP staging and retained source chunks.
pub fn load_with_limits(
    source: &str,
    timeout: Duration,
    live_snapshot: bool,
    resource_root: Option<std::path::PathBuf>,
    limits: SourceLimits,
) -> Result<(StoreHub, LoadReport)> {
    #[cfg(not(feature = "ros"))]
    let _ = resource_root;
    ensure!(!timeout.is_zero(), "Source timeout must be positive");
    let started = Instant::now();
    let prepared = input::prepare(source, timeout, limits)?;
    let original_source = source;
    let source = prepared.source.as_str();
    let input = re_data_source::LogDataSource::from_uri(
        re_log_msg::FileSource::Cli,
        source,
        &re_data_source::FromUriOptions {
            accept_extensionless_http: true,
        },
    )
    .context("Source is not a supported Rerun file/HTTP/proxy URI")?;
    let runtime = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .enable_all()
        .build()?;
    let async_handle = re_async::AsyncRuntimeHandle::new_native(runtime.handle().clone());
    let credentials = re_redap_client::ConnectionRegistry::new_without_stored_credentials();
    let receiver = input.stream(
        &async_handle,
        Arc::new(|_, error| eprintln!("Source authentication failed: {error}")),
        &credentials,
    )?;
    let deadline = started + timeout;
    let mut report = LoadReport {
        source: if original_source.contains("://") {
            input_origin(std::path::Path::new(original_source))?
        } else {
            original_source.to_owned()
        },
        log_messages: 0,
        manifest_messages: 0,
        termination: String::new(),
        provisional_store_contexts: 0,
        derived_diagnostic_records: 0,
        #[cfg(feature = "ros")]
        ros: None,
    };
    let mut hub = StoreHub::default();
    loop {
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            ensure!(
                live_snapshot,
                "Timed out before the source finished loading"
            );
            report.termination = "live_snapshot_deadline".to_owned();
            break;
        }
        match receiver.recv_timeout(remaining) {
            Ok(message) => match message.payload {
                SmartMessagePayload::Msg(DataSourceMessage::LogMsg(message)) => {
                    if !is_local_recording(std::path::Path::new(source))
                        && matches!(message, re_log_msg::LogMsg::ArrowMsg(..))
                        && !hub.recordings().any(|(id, _)| id == message.store_id())
                    {
                        // Upstream's raw-file importer emits its real StoreInfo at completion.
                        // Establish only the missing context, keeping the exact incoming identity.
                        hub.ingest(&re_importer::prepare_store_info(
                            message.store_id(),
                            re_log_msg::FileSource::Cli,
                        ))?;
                        report.provisional_store_contexts += 1;
                    }
                    hub.ingest(&message)?;
                    let retained = hub.recordings().try_fold(0u64, |sum, (_, recording)| {
                        sum.checked_add(
                            recording
                                .db
                                .storage_engine()
                                .store()
                                .stats()
                                .total()
                                .total_size_bytes,
                        )
                        .context("Imported source chunk byte count overflow")
                    })?;
                    ensure!(
                        retained <= limits.retained_chunk_bytes,
                        "Imported source chunks exceed configured retained byte limit"
                    );
                    report.log_messages += 1;
                }
                SmartMessagePayload::Msg(
                    DataSourceMessage::RrdManifest(..) | DataSourceMessage::RrdManifestComplete(..),
                ) => report.manifest_messages += 1,
                SmartMessagePayload::Msg(DataSourceMessage::TableMsg(_)) => bail!(
                    "Source emitted a table; this EntityDb spike cannot ingest table messages"
                ),
                SmartMessagePayload::Msg(
                    DataSourceMessage::ViewerControl(_)
                    | DataSourceMessage::DefaultBlueprintRegistration(_),
                ) => {}
                SmartMessagePayload::Flush { on_flush_done } => on_flush_done(),
                SmartMessagePayload::Quit(Some(error)) => bail!("Source failed: {error}"),
                SmartMessagePayload::Quit(None) => {
                    report.termination = "end_of_stream".to_owned();
                    break;
                }
            },
            Err(RecvTimeoutError::Timeout) => {
                ensure!(
                    live_snapshot,
                    "Timed out before the source finished loading"
                );
                report.termination = "live_snapshot_deadline".to_owned();
                break;
            }
            Err(RecvTimeoutError::Disconnected) => {
                report.termination = "channel_disconnected".to_owned();
                break;
            }
        }
    }
    ensure!(
        report.log_messages > 0,
        "Source produced no Rerun messages ({}).",
        report.termination
    );
    if std::path::Path::new(source).is_dir() {
        report.derived_diagnostic_records =
            diagnostics::missing_dataset_video(&mut hub, std::path::Path::new(source))?;
        let retained = hub.recordings().try_fold(0u64, |sum, (_, recording)| {
            sum.checked_add(
                recording
                    .db
                    .storage_engine()
                    .store()
                    .stats()
                    .total()
                    .total_size_bytes,
            )
            .context("Imported source chunk byte count overflow")
        })?;
        ensure!(
            retained <= limits.retained_chunk_bytes,
            "Imported diagnostics exceed configured retained byte limit"
        );
    }
    #[cfg(feature = "ros")]
    {
        let local = std::path::Path::new(source);
        let http = original_source
            .split_once("://")
            .is_some_and(|(scheme, _)| {
                scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https")
            });
        let base = resource_root
            .clone()
            .or_else(|| {
                if http {
                    None
                } else if local.is_dir() {
                    Some(local.to_path_buf())
                } else if local.is_file() {
                    local.parent().map(std::path::Path::to_path_buf)
                } else {
                    None
                }
            })
            .map(std::fs::canonicalize)
            .transpose()?;
        for recording in hub.recordings.values_mut() {
            recording.import_resource_root = base.clone();
        }
    }
    runtime.shutdown_timeout(Duration::from_secs(1));
    #[cfg(feature = "ros")]
    if !live_snapshot {
        let local = source
            .strip_prefix("file://localhost")
            .or_else(|| source.strip_prefix("file://"))
            .unwrap_or(source);
        let path = std::path::Path::new(local);
        if path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("mcap"))
            && path.is_file()
        {
            let resources =
                resource_root.or_else(|| path.parent().map(std::path::Path::to_path_buf));
            report.ros = Some(
                crate::ros::import::supplement(&mut hub, path, resources)
                    .context("ROS supplemental MCAP conversion")?,
            );
        }
    }
    Ok((hub, report))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::{Read, Write};
    use std::net::TcpListener;

    #[test]
    fn upstream_file_and_http_load_identical_points() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("source.rrd");
        crate::write_fixture(&path)?;
        let bytes = std::fs::read(&path)?;
        let listener = TcpListener::bind("127.0.0.1:0")?;
        let address = listener.local_addr()?;
        let server = std::thread::spawn(move || -> std::io::Result<()> {
            let (mut stream, _) = listener.accept()?;
            stream.set_read_timeout(Some(Duration::from_secs(5)))?;
            let mut request = [0; 4096];
            let mut received = Vec::new();
            while !received.windows(4).any(|window| window == b"\r\n\r\n") {
                let count = stream.read(&mut request)?;
                if count == 0 || received.len() + count > 16_384 {
                    return Err(std::io::Error::other("Incomplete HTTP request"));
                }
                received.extend_from_slice(&request[..count]);
            }
            write!(
                stream,
                "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                bytes.len()
            )?;
            stream.write_all(&bytes)
        });
        let url = format!("http://{address}/source.rrd");
        for source in [path.to_str().unwrap(), url.as_str()] {
            let (mut hub, report) = load(source, Duration::from_secs(15), false)?;
            assert!(report.log_messages > 0);
            let samples = hub.sample(
                "frame",
                &[0, 10, 20],
                &["world/c".into()],
                &re_log_types::EntityPath::root(),
            )?;
            assert_eq!(
                samples.iter().map(|s| s.point_count).collect::<Vec<_>>(),
                vec![Some(3), Some(6), Some(9)]
            );
        }
        server.join().unwrap()?;
        Ok(())
    }

    #[test]
    fn zero_deadline_is_rejected() {
        assert!(load("missing.rrd", Duration::ZERO, false).is_err());
    }
}

#[cfg(all(test, feature = "ros"))]
mod ros_acceptance {
    use super::*;
    #[test]
    #[ignore = "Requires authentic ROS scan corpus and independent source oracle on SSD"]
    fn authentic_registered_scan_replay_matches_original_rays() -> Result<()> {
        let corpus = std::env::var("RERUN_XR_ROS_MCAP")?;
        let oracle = std::path::PathBuf::from(std::env::var("RERUN_XR_ROS_ORACLE")?);
        let reference: serde_json::Value =
            serde_json::from_slice(&std::fs::read(oracle.join("registered-reference.json"))?)?;
        let (mut hub, report) = load(&corpus, Duration::from_secs(120), false)?;
        let ros = report.ros.context("No ROS supplemental import report")?;
        assert!(ros.supplemental_calibration.is_some());
        assert!(
            ros.channels
                .iter()
                .any(|c| c.schema.ends_with("LaserScan") && c.converted == 662)
        );
        let store = hub
            .recordings()
            .find(|(id, _)| id.is_recording())
            .context("Missing recording")?
            .0
            .to_string();
        assert_eq!(
            hub.recordings().filter(|(id, _)| id.is_recording()).count(),
            1
        );
        let samples = reference["samples"].as_array().unwrap();
        for ordinal in [0usize, 2, 3, 1, 0] {
            let sample = &samples[ordinal];
            let (_, entities) = hub.points_at(
                &store,
                "message_log_time",
                sample["log_time"].as_i64().unwrap(),
                30,
            )?;
            let scan = entities
                .iter()
                .find(|e| e.path.starts_with("/ros_scans/"))
                .context("Scan geometry missing")?;
            ensure!(scan.reason.is_none(), "Scan diagnostic: {:?}", scan.reason);
            assert_eq!(
                scan.points.len(),
                sample["valid_points"].as_u64().unwrap() as usize
            );
            for ray in sample["registered_rays_at_cursor"].as_array().unwrap() {
                let expected = ray["point"].as_array().unwrap();
                ensure!(
                    scan.points
                        .iter()
                        .any(|p| p
                            .position
                            .iter()
                            .zip(expected)
                            .all(
                                |(got, want)| (f64::from(*got) - want.as_f64().unwrap()).abs()
                                    < 3e-4
                            )),
                    "Source ray missing from transformed scan: {ray}"
                );
            }
        }
        Ok(())
    }
}

#[cfg(test)]
#[path = "source_import_tests.rs"]
mod import_tests;
