//! Pinned upstream ViewerControl API. No desktop connection is created implicitly.
use anyhow::{Context, Result, ensure};
use re_protos::{
    common::v1alpha1::{Timeline, TimelineTime},
    viewer_control::v1alpha1::{
        self as api, viewer_control_request::Kind as Request,
        viewer_control_response::Kind as Response,
        viewer_control_service_client::ViewerControlServiceClient,
    },
};
use std::{
    net::IpAddr,
    time::{Duration, Instant},
};
use tonic::transport::{Channel, Endpoint};
const LIMIT: usize = 4 * 1024 * 1024;
const TIMEOUT: Duration = Duration::from_secs(2);
pub struct ViewerClient {
    client: ViewerControlServiceClient<Channel>,
    last_poll: Option<Instant>,
}
impl ViewerClient {
    pub async fn connect(endpoint: String) -> Result<Self> {
        ensure!(endpoint.len() <= 4096, "Viewer endpoint too long");
        let endpoint = Endpoint::from_shared(endpoint).context("Invalid viewer endpoint")?;
        let host = endpoint
            .uri()
            .host()
            .context("Viewer endpoint has no host")?
            .trim_matches(['[', ']']);
        let address: IpAddr = host
            .parse()
            .context("Viewer endpoint must name a literal loopback address")?;
        ensure!(
            address.is_loopback() && endpoint.uri().scheme_str() == Some("http"),
            "Viewer control requires same-host loopback HTTP"
        );
        let channel = endpoint
            .connect_timeout(TIMEOUT)
            .timeout(TIMEOUT)
            .concurrency_limit(1)
            .connect()
            .await
            .context("Viewer unavailable")?;
        Ok(Self {
            client: ViewerControlServiceClient::new(channel)
                .max_decoding_message_size(LIMIT)
                .max_encoding_message_size(65536),
            last_poll: None,
        })
    }
    async fn call(&mut self, kind: Request) -> Result<Response> {
        let response = tokio::time::timeout(
            TIMEOUT,
            self.client
                .viewer_control(api::ViewerControlRequest { kind: Some(kind) }),
        )
        .await
        .context("Viewer request timed out")??;
        response
            .into_inner()
            .kind
            .context("Viewer returned no response kind")
    }
    /// A caller may not turn repeated UI updates into an unbounded viewer polling stream.
    pub async fn state(&mut self) -> Result<api::GetViewerStateResponse> {
        let now = Instant::now();
        ensure!(
            self.last_poll
                .is_none_or(|at| now.duration_since(at) >= Duration::from_millis(100)),
            "Viewer polling exceeds10Hz"
        );
        self.last_poll = Some(now);
        match self
            .call(Request::GetViewerState(api::GetViewerStateRequest {}))
            .await?
        {
            Response::GetViewerState(state) => Ok(state),
            _ => anyhow::bail!("Viewer response kind mismatch"),
        }
    }
    pub async fn set_cursor(
        &mut self,
        store_id: String,
        timeline: String,
        time: i64,
        play: bool,
    ) -> Result<api::SetTimeCursorResponse> {
        validate_store(&store_id)?;
        ensure!(
            !timeline.is_empty() && timeline.len() <= 1024 && !timeline.contains('\0'),
            "Invalid viewer timeline"
        );
        ensure!(time != i64::MIN, "Static time is not a viewer cursor");
        let request = api::SetTimeCursorRequest {
            store_id: Some(store_id.clone()),
            timeline: Some(Timeline {
                name: timeline.clone(),
            }),
            time: Some(TimelineTime { time }),
            play: Some(play),
        };
        match self.call(Request::SetTimeCursor(request)).await? {
            Response::SetTimeCursor(response) => {
                ensure!(
                    response.store_id == store_id
                        && response
                            .timeline
                            .as_ref()
                            .is_some_and(|value| value.name == timeline),
                    "Viewer resolved a different recording/timeline"
                );
                ensure!(
                    response.time.is_some(),
                    "Viewer did not resolve requested time"
                );
                Ok(response)
            }
            _ => anyhow::bail!("Viewer response kind mismatch"),
        }
    }
    pub async fn blueprint(&mut self, store_id: String) -> Result<api::GetBlueprintResponse> {
        validate_store(&store_id)?;
        match self
            .call(Request::GetBlueprint(api::GetBlueprintRequest {
                store_id: Some(store_id),
            }))
            .await?
        {
            Response::GetBlueprint(response) => {
                ensure!(response.json.len() <= LIMIT, "Viewer blueprint too large");
                ensure!(
                    serde_json::from_str::<serde_json::Value>(&response.json)?.is_object(),
                    "Viewer blueprint is not an object"
                );
                Ok(response)
            }
            _ => anyhow::bail!("Viewer response kind mismatch"),
        }
    }
}
fn validate_store(store_id: &str) -> Result<()> {
    ensure!(
        !store_id.is_empty() && store_id.len() <= 4096 && !store_id.contains('\0'),
        "Invalid viewer recording identity"
    );
    Ok(())
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use api::viewer_control_service_server::{ViewerControlService, ViewerControlServiceServer};
    use std::sync::{Arc, Mutex};
    use tokio::net::TcpListener;
    use tokio_stream::wrappers::TcpListenerStream;
    #[derive(Clone, Default)]
    pub(crate) struct Mock {
        pub(crate) cursors: Arc<Mutex<Vec<api::SetTimeCursorRequest>>>,
    }
    #[tonic::async_trait]
    impl ViewerControlService for Mock {
        async fn viewer_control(
            &self,
            request: tonic::Request<api::ViewerControlRequest>,
        ) -> std::result::Result<tonic::Response<api::ViewerControlResponse>, tonic::Status>
        {
            let kind = match request.into_inner().kind {
                Some(Request::GetViewerState(_)) => {
                    Response::GetViewerState(api::GetViewerStateResponse {
                        active_store_id: Some("Recording:source:exact-id".into()),
                        recordings: vec![api::ViewerRecording {
                            store_id: "Recording:source:exact-id".into(),
                            current_time: Some(api::TimeCursor {
                                timeline: Some(Timeline {
                                    name: "timestamp".into(),
                                }),
                                time: Some(TimelineTime {
                                    time: 9_007_199_254_740_993,
                                }),
                                time_type: None,
                            }),
                            timelines: vec![],
                        }],
                        ..Default::default()
                    })
                }
                Some(Request::SetTimeCursor(value)) => {
                    self.cursors.lock().unwrap().push(value.clone());
                    Response::SetTimeCursor(api::SetTimeCursorResponse {
                        store_id: value.store_id.unwrap(),
                        timeline: value.timeline,
                        time: value.time,
                        time_type: 1,
                    })
                }
                Some(Request::GetBlueprint(_)) => {
                    Response::GetBlueprint(api::GetBlueprintResponse {
                        blueprint_id: "Blueprint:source:layout".into(),
                        json: "{\"/viewport\":{}}".into(),
                    })
                }
                _ => {
                    return Err(tonic::Status::unimplemented(
                        "Test only implements requested viewer operations",
                    ));
                }
            };
            Ok(tonic::Response::new(api::ViewerControlResponse {
                kind: Some(kind),
            }))
        }
        async fn egui_inspect(
            &self,
            _: tonic::Request<api::EguiInspectRequest>,
        ) -> std::result::Result<tonic::Response<api::EguiInspectResponse>, tonic::Status> {
            Err(tonic::Status::unimplemented(
                "No GUI action in transport test",
            ))
        }
    }
    #[tokio::test]
    async fn actual_grpc_exact_time_explicit_store_poll_limits_and_blueprint() -> Result<()> {
        let listener = TcpListener::bind("127.0.0.1:0").await?;
        let address = listener.local_addr()?;
        let mock = Mock::default();
        let received = mock.cursors.clone();
        let task = tokio::spawn(
            tonic::transport::Server::builder()
                .add_service(ViewerControlServiceServer::new(mock))
                .serve_with_incoming(TcpListenerStream::new(listener)),
        );
        let result: Result<()> = async {
            let mut client = ViewerClient::connect(format!("http://{address}")).await?;
            let state = client.state().await?;
            assert_eq!(
                state.recordings[0]
                    .current_time
                    .as_ref()
                    .unwrap()
                    .time
                    .unwrap()
                    .time,
                9_007_199_254_740_993
            );
            client.last_poll = Some(Instant::now());
            assert!(client.state().await.is_err());
            for time in [9_007_199_254_740_993, i64::MAX, i64::MIN + 1] {
                let response = client
                    .set_cursor(
                        "Recording:source:exact-id".into(),
                        "timestamp".into(),
                        time,
                        true,
                    )
                    .await?;
                assert_eq!(response.time.unwrap().time, time);
            }
            assert_eq!(received.lock().unwrap().len(), 3);
            assert!(
                received
                    .lock()
                    .unwrap()
                    .iter()
                    .all(|request| request.play == Some(true)
                        && request.store_id.as_deref() == Some("Recording:source:exact-id"))
            );
            assert!(
                client
                    .blueprint("Recording:source:exact-id".into())
                    .await?
                    .json
                    .contains("/viewport")
            );
            assert!(
                client
                    .set_cursor("".into(), "timestamp".into(), 0, false)
                    .await
                    .is_err()
            );
            assert!(
                client
                    .set_cursor(
                        "Recording:source:exact-id".into(),
                        "timestamp".into(),
                        i64::MIN,
                        false
                    )
                    .await
                    .is_err()
            );
            Ok(())
        }
        .await;
        task.abort();
        result
    }
    #[tokio::test]
    async fn rejects_non_loopback_or_implicit_host_before_network() -> Result<()> {
        for endpoint in [
            "http://192.0.2.1:9876",
            "http://localhost:9876",
            "http://example.com:9876",
            "https://127.0.0.1:9876",
        ] {
            assert!(ViewerClient::connect(endpoint.into()).await.is_err());
        }
        Ok(())
    }
}
