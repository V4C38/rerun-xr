//! Independent table leases, one admitted conversion and latest waiting request per view.
use crate::{
    ClientSession,
    paging_session::FileOwner,
    table_session::{self, Request},
};
use anyhow::{Context, Result};
use rerun_xr_ingest::{
    paging::{
        budget::{PageCharge, PageGeneration},
        snapshot::PageCache,
    },
    tables::Settings,
};
use serde_json::Value;
use std::sync::Arc;
type Prepared = Result<(
    Value,
    Settings,
    Option<Arc<PageCharge>>,
    Option<Arc<PageCharge>>,
)>;
pub struct Completion {
    pub request: Request,
    result: Option<Prepared>,
    transfer: Option<Arc<PageCharge>>,
}
impl Completion {
    /// Keep `self` alive through socket delivery so the serialized frame remains charged.
    pub fn publish(&mut self, client: &mut ClientSession) -> Option<Value> {
        if table_session::current_epoch(client, self.request.view_id)
            .ok()
            .as_deref()
            != Some(self.request.epoch.as_str())
        {
            return None;
        }
        Some(match self.result.take()? {
            Ok((frame, controls, charge, control_lease)) => {
                self.transfer = charge;
                if let Some(lease) = control_lease {
                    client.tables.guards.insert(self.request.view_id, lease);
                }
                client
                    .tables
                    .controls
                    .insert(self.request.view_id, (self.request.epoch.clone(), controls));
                frame
            }
            Err(error) => {
                serde_json::json!({"type":"table_error","view_id":self.request.view_id,"request_id":self.request.request_id,"epoch":self.request.epoch,"message":error.to_string().chars().take(1024).collect::<String>()})
            }
        })
    }
}
pub struct Job {
    pub task: tokio::task::JoinHandle<Completion>,
    generation: PageGeneration,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.generation.cancel();
    }
}
pub fn start(owner: Arc<FileOwner>, mut client: ClientSession, request: Request) -> Job {
    let generation = PageGeneration::default();
    let ticket = generation.next();
    let task = tokio::spawn(async move {
        let result = async {
            if let Some(source) = owner.source() {
                // The request has its own cancellation ticket, independent of playback and peer requests.
                // FileOwner remains retained and its source lifetime is checked without advancing it.
                owner.source_ticket().check()?;
                ticket.check()?;
                let query = table_session::query(&client, &request)?;
                let store = client.store.as_deref().context("No table recording")?;
                let mut metadata = source.metadata()?;
                let compiled = source.with_metadata(&mut metadata, &ticket, |hub| {
                    source.table_page_plan(
                        hub,
                        store,
                        &client.timeline,
                        &query.paths,
                        &query.controls,
                        &request.window,
                        &ticket,
                    )
                })?;
                let mut cache = PageCache::new(source.clone(), 128 * 1024 * 1024)?;
                let mut snapshot = cache.prepare(&compiled, &ticket).await?;
                let conversion = cache.reserve_working(8 * 1024 * 1024, &ticket)?;
                let control_lease = cache.reserve_working(2 * 1024 * 1024, &ticket)?;
                let request_copy = request.clone();
                tokio::task::spawn_blocking(move || {
                    let _source_lease = compiled;
                    ticket.check()?;
                    let frame = snapshot.run(|hub| client.table_request(hub, &request_copy))?;
                    ticket.check()?;
                    let controls = client
                        .tables
                        .controls
                        .get(&request_copy.view_id)
                        .context("Missing committed table controls")?
                        .1
                        .clone();
                    Ok((frame, controls, Some(conversion), Some(control_lease)))
                })
                .await?
            } else {
                let request_copy = request.clone();
                tokio::task::spawn_blocking(move || {
                    owner.with_metadata(|hub| {
                        ticket.check()?;
                        let frame = client.table_request(hub, &request_copy)?;
                        ticket.check()?;
                        let controls = client
                            .tables
                            .controls
                            .get(&request_copy.view_id)
                            .context("Missing committed table controls")?
                            .1
                            .clone();
                        Ok((frame, controls, None, None))
                    })
                })
                .await?
            }
        }
        .await;
        Completion {
            request,
            result: Some(result),
            transfer: None,
        }
    });
    Job { task, generation }
}
pub async fn next(job: &mut Option<Job>) -> Result<Completion, tokio::task::JoinError> {
    if let Some(job) = job {
        (&mut job.task).await
    } else {
        std::future::pending().await
    }
}
