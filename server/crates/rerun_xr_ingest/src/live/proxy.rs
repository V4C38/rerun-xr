//! Bounded public generated gRPC reader. Reject declared Arrow inflation BEFORE upstream decoding.
use anyhow::{Context, Result, ensure};
use re_log_channel::{DataSourceMessage, LogReceiver, LogSender, LogSource};
use re_log_encoding::ToApplication;
use re_protos::{
    log_msg::v1alpha1::{LogMsg as ProtoLogMsg, log_msg::Msg},
    sdk_comms::v1alpha1::{
        ReadMessagesRequest, message_proxy_service_client::MessageProxyServiceClient,
    },
};
use std::time::Duration;

#[derive(Debug)]
pub struct FatalProxyError(pub String);
impl std::fmt::Display for FatalProxyError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        self.0.fmt(f)
    }
}
impl std::error::Error for FatalProxyError {}
fn fatal(error: impl std::fmt::Display) -> anyhow::Error {
    FatalProxyError(error.to_string()).into()
}
fn terminal_error(error: anyhow::Error) -> Box<dyn std::error::Error + Send + Sync> {
    if error.is::<FatalProxyError>() {
        Box::new(FatalProxyError(error.to_string()))
    } else {
        error.into()
    }
}
pub fn decode_checked(
    message: &ProtoLogMsg,
    injector: &mut re_log_encoding::CachingApplicationIdInjector,
    max_bytes: u64,
) -> Result<re_log_msg::LogMsg> {
    if let Some(Msg::ArrowMsg(arrow)) = &message.msg {
        ensure!(
            arrow.uncompressed_size <= max_bytes,
            "Declared Arrow expansion {} exceeds live limit {} before decode",
            arrow.uncompressed_size,
            max_bytes
        );
        ensure!(
            arrow.payload.len() as u64 <= max_bytes,
            "Arrow encoded payload exceeds live limit"
        );
    }
    let message = message.to_application((injector, None))?;
    use re_sdk::SizeBytes;
    ensure!(
        message.total_size_bytes() <= max_bytes,
        "Decoded message exceeds live limit"
    );
    Ok(message)
}
async fn send_bounded(tx: &LogSender, mut message: DataSourceMessage) -> Result<bool> {
    loop {
        match tx.try_send(message) {
            Ok(()) => return Ok(true),
            Err(re_log_channel::TrySendError::Full(unsent)) => {
                message = *unsent;
                tokio::time::sleep(Duration::from_millis(1)).await;
            }
            Err(re_log_channel::TrySendError::Disconnected(_)) => return Ok(false),
        }
    }
}
pub fn stream(
    runtime: &tokio::runtime::Runtime,
    uri: re_uri::ProxyUri,
    max_bytes: u64,
    ready: std::sync::Arc<dyn Fn() + Send + Sync>,
) -> Result<LogReceiver> {
    ensure!(
        (1024..=128 * 1024 * 1024).contains(&max_bytes),
        "Invalid bounded gRPC message limit"
    );
    let (tx, rx) = re_log_channel::log_channel(LogSource::MessageProxy(uri.clone()));
    runtime.spawn(async move {
        let result = async {
            let endpoint = tonic::transport::Endpoint::new(uri.origin.as_url())?
                .connect_timeout(Duration::from_secs(3))
                .http2_adaptive_window(true);
            let channel = endpoint.connect().await?;
            let mut client = MessageProxyServiceClient::new(channel)
                .max_decoding_message_size(usize::try_from(max_bytes)?)
                .max_encoding_message_size(1024 * 1024);
            let mut stream = tokio::time::timeout(
                Duration::from_secs(5),
                client.read_messages(ReadMessagesRequest {}),
            )
            .await??
            .into_inner();
            ready();
            let mut injector = re_log_encoding::CachingApplicationIdInjector::default();
            while let Some(response) = stream.message().await.map_err(|error| {
                if matches!(
                    error.code(),
                    tonic::Code::ResourceExhausted | tonic::Code::OutOfRange
                ) {
                    fatal(error)
                } else {
                    error.into()
                }
            })? {
                let wire = response.log_msg.context("Proxy response omitted log_msg")?;
                let message = decode_checked(&wire, &mut injector, max_bytes).map_err(fatal)?;
                if !send_bounded(&tx, DataSourceMessage::LogMsg(message)).await? {
                    return Ok::<_, anyhow::Error>(());
                }
            }
            Ok(())
        }
        .await;
        // On cancellation receiver destruction unblocks a pending terminal marker; the owned runtime
        // is then shut down. No task retains this sender after source close.
        if let Err(error) = result {
            let _ = tx.quit(Some(terminal_error(error)));
        }
    });
    Ok(rx)
}
/// Public upstream MessageProxy implementation with bounded generated service/decoder settings.
/// This is the spawn_with_recv equivalent because pinned spawn_with_recv hard-codes u32::MAX.
pub fn serve(
    runtime: &tokio::runtime::Runtime,
    listener: re_grpc_server::ServerListener,
    max_bytes: u64,
    shutdown: re_grpc_server::shutdown::Shutdown,
) -> Result<LogReceiver> {
    use futures::StreamExt;
    use re_protos::sdk_comms::v1alpha1::message_proxy_service_server::{
        MessageProxyService, MessageProxyServiceServer,
    };
    let _entered = runtime.enter();
    let address = listener.local_addr();
    let proxy = re_grpc_server::MessageProxy::new(re_grpc_server::ServerOptions {
        memory_limit: re_grpc_server::MemoryLimit::ZERO,
        ..Default::default()
    });
    let mut responses = runtime
        .block_on(proxy.read_messages(tonic::Request::new(ReadMessagesRequest {})))?
        .into_inner();
    let source = LogSource::MessageProxy(re_uri::ProxyUri::new(
        re_uri::Origin::from_scheme_and_socket_addr(re_uri::Scheme::RerunHttp, address),
    ));
    let (tx, rx) = re_log_channel::log_channel(source);
    runtime.spawn(async move {
        let result = async {
            let mut injector = re_log_encoding::CachingApplicationIdInjector::default();
            while let Some(response) = responses.next().await {
                let wire = response?
                    .log_msg
                    .context("Serve response omitted log_msg")?;
                let message = decode_checked(&wire, &mut injector, max_bytes).map_err(fatal)?;
                if !send_bounded(&tx, DataSourceMessage::LogMsg(message)).await? {
                    return Ok::<_, anyhow::Error>(());
                }
            }
            Ok(())
        }
        .await;
        if let Err(error) = result {
            let _ = tx.quit(Some(terminal_error(error)));
        }
    });
    let service = MessageProxyServiceServer::new(proxy)
        .max_decoding_message_size(usize::try_from(max_bytes)?)
        .max_encoding_message_size(usize::try_from(max_bytes)?);
    let incoming = listener.into_incoming()?;
    runtime.spawn(async move {
        let _ = tonic::transport::Server::builder()
            .concurrency_limit_per_connection(8)
            .add_service(service)
            .serve_with_incoming_shutdown(incoming, shutdown.wait())
            .await;
    });
    Ok(rx)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn compressed_expansion_limit_is_checked_before_arrow_decoder_or_allocation() {
        let wire = ProtoLogMsg {
            msg: Some(Msg::ArrowMsg(re_protos::log_msg::v1alpha1::ArrowMsg {
                uncompressed_size: 1024 * 1024 * 1024,
                payload: vec![1, 2, 3].into(),
                ..Default::default()
            })),
        };
        let error = decode_checked(
            &wire,
            &mut re_log_encoding::CachingApplicationIdInjector::default(),
            32 * 1024 * 1024,
        )
        .unwrap_err()
        .to_string();
        assert!(error.contains("before decode"), "{error}");
    }
}
