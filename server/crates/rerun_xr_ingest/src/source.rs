use crate::StoreHub;
use anyhow::{Context, Result, bail, ensure};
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
}

/// Consume upstream's file/HTTP/importer/proxy path with a bounded wait.
pub fn load(
    source: &str,
    timeout: Duration,
    live_snapshot: bool,
) -> Result<(StoreHub, LoadReport)> {
    ensure!(!timeout.is_zero(), "Source timeout must be positive");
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
    let deadline = Instant::now() + timeout;
    let mut report = LoadReport {
        source: source.to_owned(),
        log_messages: 0,
        manifest_messages: 0,
        termination: String::new(),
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
                    hub.ingest(&message)?;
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
    runtime.shutdown_timeout(Duration::from_secs(1));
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
