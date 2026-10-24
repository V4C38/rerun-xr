//! Authoritative recorded Dataframe membership; bounded pages are separate atomic transactions.
use super::*;
use rerun_xr_ingest::tables::{self, Settings};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
pub const MAX_VIEWS: usize = 8;
#[derive(Clone, Default)]
pub struct State {
    pub enabled: bool,
    pub controls: BTreeMap<u32, (String, Settings)>,
    pub guards: BTreeMap<u32, Arc<dyn Send + Sync>>,
}
impl State {
    pub fn estimated_bytes(&self) -> u64 {
        self.controls.len() as u64 * 1024 * 1024
    }
}
#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub view_id: u32,
    pub request_id: u64,
    pub epoch: String,
    pub window: tables::Request,
    pub controls: Option<Settings>,
}
fn membership(client: &ClientSession, id: u32) -> Result<(Vec<(u32, String)>, Value)> {
    let layout = client.layout.as_ref().context("No table layout")?;
    let members = layout
        .data_views
        .iter()
        .filter(|v| v.view_id == id && v.class == "Dataframe")
        .collect::<Vec<_>>();
    ensure!(!members.is_empty(), "Unknown Dataframe view");
    let settings = members[0].settings.clone();
    let paths = members
        .iter()
        .filter_map(|v| {
            client
                .entities
                .get(&v.path)
                .map(|idx| (*idx, v.path.clone()))
        })
        .collect::<Vec<_>>();
    ensure!(
        paths.len() <= tables::MAX_VIEW_PATHS,
        "Table source membership allowance exceeded"
    );
    Ok((paths, settings))
}
pub(crate) fn epoch(
    client: &ClientSession,
    id: u32,
    paths: &[(u32, String)],
    settings: &Value,
) -> Result<String> {
    // Canonical membership and authored settings produce an opaque stale-response guard.
    let bytes = serde_json::to_vec(&(client.store.as_deref(), id, paths, settings))?;
    use std::hash::{Hash, Hasher};
    // The epoch is an opaque stale-response guard, not an asset identity or security signature.
    let mut h = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut h);
    Ok(format!("table_{:016x}", h.finish()))
}
pub fn extract(client: &mut ClientSession, hub: &StoreHub, parts: &mut Vec<Value>) -> Result<()> {
    if !client.tables.enabled {
        return Ok(());
    }
    let views = client
        .layout
        .as_ref()
        .into_iter()
        .flat_map(|l| l.data_views.iter())
        .filter(|v| v.class == "Dataframe" && client.subscribed.contains(&v.view_id))
        .map(|v| v.view_id)
        .collect::<BTreeSet<_>>();
    ensure!(
        views.len() <= MAX_VIEWS,
        "Active Dataframe panel budget is8"
    );
    let mut keep = BTreeSet::new();
    for view in views {
        let delivery = recorded_views::delivery_view(view);
        keep.insert(delivery);
        let (paths, raw) = membership(client, view)?;
        let Some((owner, path)) = paths.first() else {
            continue;
        };
        if client.extraction_scope.as_ref().is_some_and(|s| {
            !paths.iter().any(|(id, _)| {
                s.due.contains(&rerun_xr_ingest::live::caps::DeliveryKey {
                    view_id: delivery,
                    entity_idx: *id,
                    class: scene_parts::Class::Tables as u16,
                })
            })
        }) {
            continue;
        }
        let value = (|| -> Result<Value> {
            let settings = Settings::recorded(&raw)?;
            let epoch = epoch(client, delivery, &paths, &raw)?;
            let timeline = settings.timeline.as_deref().unwrap_or(&client.timeline);
            let navigation_only = hub
                .timeline_info(client.store.as_deref().context("No recording")?)?
                .iter()
                .any(|t| t.name == timeline && t.navigation.is_some());
            Ok(
                json!({"version":1,"epoch":epoch,"timeline":timeline,"query":tables::QuerySummary::from(&settings),"navigation_only":navigation_only,"source_ids":paths.iter().map(|(id,_)|*id).collect::<Vec<_>>(),"cursor":client.time}),
            )
        })();
        match value {Ok(value)=>parts.push(json!({"view_id":view,"entity_idx":owner,"kind":"table","blob_ids":[],"params":{"entity_path":path,"rate_class":"tables","table":value}})),Err(error)=>parts.push(json!({"view_id":view,"entity_idx":owner,"kind":"panel_diagnostic","blob_ids":[],"params":{"entity_path":path,"rate_class":"tables","reason":error.to_string()}}))}
    }
    client.tables.controls.retain(|id, _| keep.contains(id));
    client.tables.guards.retain(|id, _| keep.contains(id));
    Ok(())
}
pub struct Query {
    pub paths: Vec<(u32, String)>,
    pub controls: Settings,
    pub epoch: String,
}
pub fn current_epoch(client: &ClientSession, view: u32) -> Result<String> {
    ensure!(
        client.tables.enabled && client.visible && client.subscribed.contains(&view),
        "Table view is hidden or unnegotiated"
    );
    let (paths, raw) = membership(client, view)?;
    epoch(client, view, &paths, &raw)
}
pub fn query(client: &ClientSession, request: &Request) -> Result<Query> {
    ensure!(client.tables.enabled, "Table panels were not negotiated");
    ensure!(
        request.request_id > 0 && request.epoch.len() <= 64,
        "Invalid table request identity"
    );
    ensure!(
        client.subscribed.contains(&request.view_id),
        "Dataframe view is hidden"
    );
    let (paths, raw) = membership(client, request.view_id)?;
    let current = current_epoch(client, request.view_id)?;
    ensure!(current == request.epoch, "Stale table view epoch");
    let authored = Settings::recorded(&raw)?;
    let mut controls = request
        .controls
        .clone()
        .or_else(|| {
            client
                .tables
                .controls
                .get(&request.view_id)
                .filter(|(epoch, _)| epoch == &current)
                .map(|(_, s)| s.clone())
        })
        .unwrap_or(authored);
    // Local controls cannot erase authored selection/entity order.
    controls.select = Settings::recorded(&raw)?.select;
    controls.entity_order = Settings::recorded(&raw)?.entity_order;
    controls.validate()?;
    if let Some(column) = &controls.not_null {
        ensure!(
            paths.iter().any(|(_, p)| p == &column.entity_path),
            "Table filter source is outside recorded membership"
        );
    }
    Ok(Query {
        paths,
        controls,
        epoch: current,
    })
}
impl ClientSession {
    pub fn table_request(&mut self, hub: &StoreHub, request: &Request) -> Result<Value> {
        let Query {
            paths,
            controls,
            epoch: current,
        } = query(self, request)?;
        let page = hub.table_page(
            self.store.as_deref().context("No recording")?,
            &self.timeline,
            &paths,
            &controls,
            &request.window,
        )?;
        // Commit controls only after source query, preview formatting and transfer admission succeed.
        self.tables
            .controls
            .insert(request.view_id, (current.clone(), controls));
        Ok(
            json!({"type":"table_page","view_id":request.view_id,"request_id":request.request_id,"epoch":current,"page":page}),
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pages_are_view_owned_bounded_and_controls_commit_only_after_success() -> Result<()> {
        use re_sdk_types::archetypes as a;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("table_transactions").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        for t in 0..8 {
            rec.set_time_sequence("frame", t);
            rec.log("a", &a::Scalars::new([t as f64 + 0.25]))?;
            if t % 2 == 0 {
                rec.log("b", &a::Scalars::new([100. + t as f64]))?;
            }
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        let mut client = ClientSession {
            multi_view: true,
            tables: State {
                enabled: true,
                ..Default::default()
            },
            ..Default::default()
        };
        client.activate(&hub, store)?;
        client.timeline = "frame".into();
        let mut layout = views::Layout::default();
        layout.data_views = vec![
            views::DataView {
                view_id: 20,
                class: "Dataframe".into(),
                path: "/a".into(),
                settings: json!({}),
            },
            views::DataView {
                view_id: 20,
                class: "Dataframe".into(),
                path: "/b".into(),
                settings: json!({}),
            },
            views::DataView {
                view_id: 21,
                class: "Dataframe".into(),
                path: "/b".into(),
                settings: json!({}),
            },
        ];
        client.layout = Some(layout);
        client.subscribed = [20, 21].into_iter().collect();
        let mut parts = Vec::new();
        extract(&mut client, &hub, &mut parts)?;
        assert_eq!(parts.len(), 2);
        let descriptor = &parts[0]["params"]["table"];
        let mut request = Request {
            view_id: 20,
            request_id: 1,
            epoch: descriptor["epoch"].as_str().unwrap().into(),
            window: tables::Request {
                rows: 3,
                columns: 5,
                ..Default::default()
            },
            controls: None,
        };
        let page = client.table_request(&hub, &request)?;
        assert_eq!(page["page"]["rows"].as_array().unwrap().len(), 3);
        assert_eq!(page["page"]["rows"][0]["time"], 0);
        let original = client.tables.controls.clone();
        request.controls = Some(Settings {
            range: Some([8, 2]),
            ..Default::default()
        });
        assert!(client.table_request(&hub, &request).is_err());
        assert_eq!(client.tables.controls, original);
        request.controls = Some(Settings {
            not_null: Some(tables::ComponentSelection {
                entity_path: "outside".into(),
                component: "fake".into(),
            }),
            ..Default::default()
        });
        assert!(client.table_request(&hub, &request).is_err());
        request.controls = None;
        request.epoch.push('x');
        assert!(client.table_request(&hub, &request).is_err());
        request.epoch.pop();
        client.subscribed.remove(&20);
        assert!(client.table_request(&hub, &request).is_err());
        let mut hidden = Vec::new();
        client.subscribed.clear();
        extract(&mut client, &hub, &mut hidden)?;
        assert!(hidden.is_empty());
        client.subscribed = [20].into_iter().collect();
        client.tables.enabled = false;
        assert!(client.table_request(&hub, &request).is_err());
        Ok(())
    }
}
#[cfg(test)]
mod navigation_tests {
    use super::*;
    #[test]
    fn static_table_navigation_activates_without_source_clock_or_row_fabrication() -> Result<()> {
        use re_sdk_types::archetypes as a;
        let (rec, memory) = re_sdk::RecordingStreamBuilder::new("timeless_table").memory()?;
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        rec.log_static("source", &a::Scalars::new([0.25, 7.5]))?;
        rec.log_static("geometry", &a::Points3D::new([[1., 2., 3.]]))?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in memory.take() {
            hub.ingest(&message)?;
        }
        let store = hub.catalog()[0].store_id.clone();
        assert!(hub.recordings().next().unwrap().1.db.timelines().is_empty());
        let clocks = hub.timeline_info(&store)?;
        assert_eq!(clocks.len(), 1);
        assert_eq!(clocks[0].range, [0, 0]);
        assert_eq!(clocks[0].playback_rate, 0);
        let navigation = clocks[0].navigation.as_ref().unwrap();
        assert_eq!(navigation.source, "derived_ui");
        assert!(!navigation.playback && !navigation.stepping);
        let mut client = ClientSession {
            multi_view: true,
            wire_minor: 1,
            tables: State {
                enabled: true,
                ..Default::default()
            },
            ..Default::default()
        };
        let metadata = client.activate(&hub, store.clone())?;
        assert!(metadata.iter().any(|v| v["type"] == "recording"));
        let mut layout = client.layout.take().unwrap();
        layout.data_views.push(views::DataView {
            view_id: 20,
            class: "Dataframe".into(),
            path: "/source".into(),
            settings: json!({}),
        });
        client.layout = Some(layout);
        client.subscribed.insert(20);
        let frames = client.scene(&mut hub)?;
        let scene = frames.iter().find(|v| v["type"] == "scene").unwrap();
        let table = scene["entities"]
            .as_array()
            .unwrap()
            .iter()
            .find(|v| v["kind"] == "table")
            .context("Static table descriptor missing")?;
        assert_eq!(table["params"]["table"]["navigation_only"], true);
        let request = Request {
            view_id: 20,
            request_id: 1,
            epoch: table["params"]["table"]["epoch"].as_str().unwrap().into(),
            window: tables::Request::default(),
            controls: None,
        };
        let page = client.table_request(&hub, &request)?;
        assert_eq!(page["page"]["rows"].as_array().unwrap().len(), 1);
        assert!(page["page"]["rows"][0]["time"].is_null());
        let cell = &page["page"]["rows"][0]["cells"][0];
        assert!(cell["source_time"].is_null());
        assert!(cell["source_row_id"].as_str().unwrap().starts_with("row_"));
        assert_eq!(cell["text"], "[0.25, 7.5]");
        assert!(
            crate::navigation_session::validate(
                &hub,
                &client,
                &crate::Request::Step { direction: 1 }
            )
            .is_err()
        );
        assert!(
            crate::navigation_session::validate(
                &hub,
                &client,
                &crate::Request::Time {
                    timeline: None,
                    t: None,
                    mode: Some("playing".into()),
                    speed: None
                }
            )
            .is_err()
        );
        assert!(
            crate::navigation_session::validate(
                &hub,
                &client,
                &crate::Request::Time {
                    timeline: None,
                    t: Some(1),
                    mode: None,
                    speed: None
                }
            )
            .is_err()
        );
        assert!(
            crate::navigation_session::validate(
                &hub,
                &client,
                &crate::Request::Time {
                    timeline: None,
                    t: Some(0),
                    mode: Some("paused".into()),
                    speed: None
                }
            )
            .is_ok()
        );
        assert!(
            hub.recordings().next().unwrap().1.db.timelines().is_empty(),
            "UI navigation inserted a false recorded source clock"
        );
        Ok(())
    }
}
