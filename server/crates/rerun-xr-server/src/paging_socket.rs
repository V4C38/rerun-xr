//! Ordinary finite-file WebSocket path; eager fixtures/live keep the existing path.
use crate::paging_session::{FileOwner, Worker};
use crate::*;
pub async fn session(mut socket: WebSocket, app: App, owner: Arc<FileOwner>) -> Result<()> {
    ensure!(
        app.live.is_none(),
        "Finite source route cannot own live ingress"
    );
    let first = tokio::select! {_ =rerun_xr_connectivity::session::cancelled()=>return Ok(()),result=tokio::time::timeout(rerun_xr_connectivity::session::hello_timeout(),socket.recv())=>result?.context("Closed before hello")??};
    if let Message::Text(text) = &first {
        ensure!(text.len() <= 8192, "Hello exceeds its8KiB admission");
    }
    let request = parse(first)?;
    let mut client = ClientSession {
        live_source: app.live.clone(),
        ..Default::default()
    };
    let Request::Hello {
        protocol,
        token,
        host_identity,
        client: client_info,
        ts_client,
        rates,
        budgets,
        min_rates,
        extensions,
        max_minor,
        decoders,
    } = request
    else {
        failure(
            &mut socket,
            "hello_required",
            "First command must be hello_request",
        )
        .await?;
        return Ok(());
    };
    let authorized =
        rerun_xr_connectivity::session::authorize(&token, host_identity.as_ref(), &app.token);
    if protocol != PROTOCOL || !authorized || !ts_client.is_finite() {
        failure(
            &mut socket,
            if protocol != PROTOCOL {
                "protocol_mismatch"
            } else if !authorized {
                "unauthorized"
            } else {
                "invalid_request"
            },
            "Protocol or session token is invalid",
        )
        .await?;
        socket.close().await?;
        return Ok(());
    }
    let _live_reservation = app
        .live
        .as_ref()
        .map(|source| source.reserve_application(128 * 1024 * 1024))
        .transpose()?;
    client.wire_minor = max_minor.unwrap_or(0).min(1);
    client.network.negotiated = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|items| items.iter().any(|v| v == "network_budget"));
    let zstd_negotiated = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|items| items.iter().any(|v| v == "zstd"));
    if client.network.negotiated || zstd_negotiated {
        let account = network::Account::new(&app)?;
        client.network.admission = Some(account.outbound());
        client.network.account = Some(account);
    }
    socket.configure_compression(zstd_negotiated, client.network.admission.clone());
    client.entity_attachments = extensions
        .as_ref()
        .is_some_and(|values| values.iter().any(|v| v == "entity_attachments"));
    client.multi_view = client.wire_minor >= 1
        && app.auto_layout
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "multi_view"));
    client.recorded_blueprints = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "recorded_blueprint"));
    client.replay_prefetch = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "replay_prefetch"));
    client.metadata_chunks = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "metadata_chunks"));
    client.typed_depth = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "typed_depth"));
    client.selection_enabled = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "selection"));
    client.categories.states_enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "state_timelines"));
    client.categories.bars_enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "bar_charts"));
    client.categories.mappings_enabled = client.wire_minor == 1
        && (client.categories.states_enabled || client.categories.bars_enabled)
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "component_mappings"));
    if client.categories.mappings_enabled {
        client.categories.working_arena = app
            .live
            .as_ref()
            .map(|source| source.application_arena())
            .transpose()?;
    }
    client.tables.enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "table_panels"));
    client.audio.enabled = client.wire_minor == 1
        && client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|e| e.iter().any(|v| v == "audio_pcm"));
    client.geo.background = geo_tiles::background(app.geo_tiles.as_deref());
    client.geo.enabled = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|s| s == "geo_maps"));
    client.graph.enabled = client.multi_view
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "graph_panels"));
    client.tensor_slices = client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "tensor_slices"));
    client.splat.enabled = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "splats"));
    client.volume.enabled = extensions
        .as_ref()
        .is_some_and(|v| v.iter().any(|v| v == "volumes"));
    client.volume.raw_f16 = client.volume.enabled
        && client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|v| v == "volume_f16"));
    client.timeline_density = extensions
        .as_ref()
        .is_some_and(|values| values.iter().any(|value| value == "timeline_density"));
    client.video_streams = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "video_streams"));
    client.instance_poses = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "instance_poses"));
    client.placement_updates = client.instance_poses
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "retained_placements"));
    client.rich_series = client.wire_minor >= 1
        && client.multi_view
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "rich_series"));
    client.arrow_radii = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|v| v.iter().any(|s| s == "arrow_radii"));
    client.instance_picking = client.wire_minor >= 1
        && client.selection_enabled
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "instance_picking"));
    client.transform_axes = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "transform_axes"));
    client.line_radii = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "line_radii"));
    client.capsule_dimensions = client.wire_minor >= 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|v| v == "capsule_dimensions"));
    client.live_negotiated = client.wire_minor >= 1
        && app.live.is_some()
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "live"));
    client.video_codecs = decoders.unwrap_or_default().into_iter().collect();
    client.min_rate = min_rates.unwrap_or(1.0);
    let negotiation = (|| -> Result<()> {
        ensure!(
            client.min_rate.is_finite() && (1.0..=2.0).contains(&client.min_rate),
            "min_rates must be 1..=2 Hz (the mesh class cap)"
        );
        ensure!(
            client.video_codecs.len() <= 5
                && client
                    .video_codecs
                    .iter()
                    .all(|codec| matches!(codec.as_str(), "h264" | "h265" | "av1" | "vp8" | "vp9")),
            "Invalid video decoder list"
        );
        client.budget(rates, budgets)
    })();
    if let Err(error) = negotiation {
        failure(&mut socket, "invalid_request", error).await?;
        socket.close().await?;
        return Ok(());
    }
    let paged_negotiated = client.wire_minor == 1
        && extensions
            .as_ref()
            .is_some_and(|values| values.iter().any(|value| value == "paged_replay"));
    let device = client_info
        .as_ref()
        .and_then(|info| info["device"].as_str())
        .unwrap_or("WebSocket client");
    ensure!(
        device.len() <= 64 && !device.chars().any(char::is_control),
        "Invalid client device name"
    );
    rerun_xr_connectivity::session::authenticated(device)?;
    let mut writeback = app.adapters.writeback()?;
    let mut writeback_status = writeback.as_ref().map(|a| a.status.clone());
    let mut link = adapters_session::Link::new(app.adapters.clone())?;
    let mut link_updates = link.controller.member.updates.clone();
    let mut desktop_status = app.adapters.desktop_status();
    let mut previous_link_capability = app.adapters.link_capability();
    let unavailable = |reason: &str| json!({"available":false,"reason":reason});
    send(&mut socket, json!({"type":"hello","host_identity":rerun_xr_connectivity::session::identity(),"client_id":format!("local-{}", now()),"time_sync":{"ts_client":ts_client,"ts_server":now()},"server":{"version":env!("CARGO_PKG_VERSION"),"rerun_version":"0.39.0"},
        "minor":client.wire_minor,"extensions":([if zstd_negotiated{Some("zstd")}else{None},if client.categories.mappings_enabled{Some("component_mappings")}else{None},if client.audio.enabled{Some("audio_pcm")}else{None},if client.network.negotiated{Some("network_budget")}else{None},if client.geo.enabled{Some("geo_maps")}else{None},if client.categories.states_enabled{Some("state_timelines")}else{None},if client.categories.bars_enabled{Some("bar_charts")}else{None},if client.placement_updates{Some("retained_placements")}else{None},if client.tables.enabled{Some("table_panels")}else{None},if client.selection_enabled{Some("selection")}else{None},if client.graph.enabled{Some("graph_panels")}else{None},if client.splat.enabled{Some("splats")}else{None},if client.replay_prefetch {Some("replay_prefetch")} else {None},if paged_negotiated {Some("paged_replay")} else {None},if client.tensor_slices{Some("tensor_slices")}else{None},if client.metadata_chunks{Some("metadata_chunks")}else{None},if client.recorded_blueprints{Some("recorded_blueprint")}else{None}, if client.volume.enabled {Some("volumes")} else {None}, if client.volume.raw_f16 {Some("volume_f16")} else {None}, if client.rich_series {Some("rich_series")} else {None}, if client.live_negotiated {Some("live")} else {None}, if client.instance_poses {Some("instance_poses")} else {None}, if client.instance_picking {Some("instance_picking")} else {None}, if client.arrow_radii {Some("arrow_radii")} else {None}, if client.transform_axes {Some("transform_axes")} else {None}, if client.line_radii {Some("line_radii")} else {None}, if client.capsule_dimensions {Some("capsule_dimensions")} else {None}, if client.entity_attachments {Some("entity_attachments")} else {None}, if client.multi_view {Some("multi_view")} else {None}, if client.timeline_density {Some("timeline_density")} else {None}, if client.typed_depth {Some("typed_depth")} else {None}, if client.video_streams {Some("video_streams")} else {None}].into_iter().flatten().collect::<Vec<_>>()),
        "capabilities":{"component_mappings":{"available":client.categories.mappings_enabled,"view_classes":["StateTimeline","BarChart"],"max_active_instructions":64,"selector_runtime":"pinned_arrow"},"selection":{"available":client.selection_enabled},"extensions":["zstd","component_mappings","audio_pcm","network_budget","geo_maps","state_timelines","bar_charts","retained_placements","table_panels","selection","graph_panels","splats","replay_prefetch","paged_replay","tensor_slices","metadata_chunks","recorded_blueprint","volumes","volume_f16","rich_series","entity_attachments","multi_view","timeline_density","typed_depth","video_streams","instance_poses","capsule_dimensions","transform_axes","line_radii","arrow_radii","instance_picking","live"],"live":if app.live.is_some() {json!({"available":true})} else {unavailable("opened source is a finite recording")},"video":{"available":true,"codecs":["h264","h265","av1","vp8","vp9"],"max_streams":client.video_limit},"lazy_loading":json!({"available":true,"state":"preparing","requires_rrd_footer":true}),
            "map_tiles":json!({"available":client.geo.enabled&&app.geo_tiles.is_some(),"geographic_features":client.geo.enabled,"max_views":8,"max_features":8192,"max_vertices":32768,"host_only":true,"current_viewport_only":true}),"writeback":writeback.as_ref().map(|a|a.capability()).unwrap_or_else(||unavailable("DimOS adapter not configured")),"viewer_sync":app.adapters.link_capability(),
            "archetypes":["Points3D","LineStrips3D","Boxes3D (source fill and wires)","Arrows3D","Mesh3D (UV/albedo/face modes)","Scalars (visible-window envelopes)",if client.typed_depth {"DepthImage (all numeric scalar types), EncodedDepthImage (PNG/TIFF/RVL), calibrated cloud and scalar panels"} else {"DepthImage (legacy U8/U16/F32), EncodedDepthImage (PNG/TIFF/RVL)"},"Pinhole","Image (raw U8 L/RGB/RGBA panels)"],"compression":if zstd_negotiated {vec!["zstd"]}else{vec![]},"time_modes":if client.live_negotiated {vec!["paused","playing","follow_live"]} else {vec!["paused","playing"]}}})).await?;
    network::configure(&socket, &client);
    let mut connection = Connection {
        metadata_gate: crate::playback::MetadataGate::default(),
        prefetched: None,
        video_pages: crate::paging_video::VideoPages::default(),
        client,
        worker: None,
        videos: video_session::VideoSessions::default(),
        transcodes: video_transcode::VideoTranscodes::default(),
        owner: owner.clone(),
    };
    let mut geo_jobs = geo_tiles::Jobs::new(app.geo_tiles.clone());
    let mut geo_cleanup = tokio::time::interval(Duration::from_millis(100));
    geo_cleanup.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut initialized = false;
    let mut previous_status = Value::Null;
    let mut audio_runtime = crate::audio_socket::Runtime::default();
    let mut audio_tick = tokio::time::interval(Duration::from_millis(33));
    audio_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut graph_tick = tokio::time::interval(Duration::from_millis(200));
    graph_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut progress = tokio::time::interval(Duration::from_millis(100));
    progress.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut playback = tokio::time::interval(Duration::from_nanos(1_000_000_000 / 30));
    playback.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut last_table_view = 0u32;
    let mut table_task = None::<crate::paging_tables::Job>;
    let mut pending_tables =
        std::collections::BTreeMap::<u32, crate::table_session::Request>::new();
    let mut log_task = None::<tokio::task::JoinHandle<Result<Value>>>;
    let mut pending_log = None::<panels_session::TextLogRequest>;
    loop {
        if link.committed(&connection.client)? {
            send(
                &mut socket,
                json!({"type":"link_revoked","reason":"Recording or timeline changed"}),
            )
            .await?;
        }
        if let Some(update) = link.take_committed_update() {
            send(
                &mut socket,
                json!({"type":"link_update","local_commit":true,"update":update}),
            )
            .await?;
        }
        let link_capability = app
            .adapters
            .capability_for(connection.client.store.as_deref());
        if link_capability != previous_link_capability {
            send(
                &mut socket,
                json!({"type":"capabilities","capabilities":{"viewer_sync":link_capability}}),
            )
            .await?;
            previous_link_capability = link_capability;
        }
        geo_jobs.sync(&connection.client.geo)?;
        let playing = connection
            .desired()
            .playback
            .as_ref()
            .is_some_and(|clock| clock.playing());
        let message = tokio::select! {
            completion=async{match writeback.as_mut(){Some(a)=>a.rx.recv().await,None=>std::future::pending().await}}=>{
                if let Some(c)=completion && let Some(a)=writeback.as_mut() && let Some(frame)=a.complete(c){send(&mut socket,frame).await?;}
                continue;
            },
            changed=async{match writeback_status.as_mut(){Some(s)=>s.changed().await,None=>std::future::pending().await}}=>{
                if changed.is_err(){writeback_status=None;}
                if let Some(a)=writeback.as_ref(){send(&mut socket,json!({"type":"capabilities","capabilities":{"writeback":a.capability()}})).await?;}
                continue;
            },

            changed=async{match desktop_status.as_mut(){Some(s)=>s.changed().await,None=>std::future::pending().await}}=>{if changed.is_err(){desktop_status=None;}continue;},
            changed=link_updates.changed(), if adapters_session::Link::can_import(connection.desired(),&connection.client)=>{
                if changed.is_err(){break;}
                let update=link_updates.borrow_and_update().clone();
                if let Some(update)=update && update.revision>link.revision{
                    link.revision=update.revision;
                    let mut candidate=connection.desired().clone();
                    crate::paging_session::inherit_delivery(&mut candidate,&connection.client);
                    let result=owner.with_metadata(|hub|adapters_session::import(&mut candidate,&update,hub));
                    match result{
                        Ok(frames)=>{link.imported(&candidate);if let Some(a)=writeback.as_mut(){a.reset_source()?;}
                            if let Some((candidate,frames))=connection.offer(candidate,frames,true,true)?{connection.publish(candidate,frames,true,&mut socket).await?;}send(&mut socket,json!({"type":"link_update","update":rerun_xr_adapters::link_control::encode(&update)})).await?;},
                        Err(error)=>{link.revoke();send(&mut socket,json!({"type":"link_revoked","reason":error.to_string()})).await?;},
                    }
                }
                continue;
            },
            _=geo_cleanup.tick(),if geo_jobs.pending_cleanup()=>{continue;},
            Some(completion)=geo_jobs.rx.recv()=>{let pending_limit=connection.desired().geo.pixel_limit;match geo_jobs.complete(&mut connection.client.geo,completion,pending_limit){Ok(true)=>{for frame in connection.client.geo.messages()?{send_negotiated(&mut socket,frame,connection.client.metadata_chunks).await?;}},Ok(false)=>{},Err(error)=>failure(&mut socket,"geo_tiles_failed",error).await?,}continue;},
            _ =rerun_xr_connectivity::session::cancelled()=>break,
            message=socket.recv()=>{let Some(message)=message else{break};message?},
            event=next_worker(&mut connection.worker)=>{
                match event.context("Finite source extraction worker stopped")? {
                    WorkerEvent::PrefetchCleared=>{connection.prefetched=None;},
                    WorkerEvent::Prefetch(batch)=>{if batch.matches(&connection.client)&&batch.matches(connection.desired()){send(&mut socket,batch.control()).await?;connection.prefetched=Some(batch);}},
                    WorkerEvent::Scene(mut completed)=>{
                        if completed.ticket.check().is_err(){connection.worker.as_ref().unwrap().discard(*completed);continue;}
                        // Tile completion can grow delivery while this source job runs.
                        // Validate the final borrowed epoch before committing its source pages.
                        if let Ok(prepared)=&mut completed.result
                            && let Err(error)=prepared.candidate.geo.inherit(&connection.client.geo) {
                            let rate_request=completed.rate_request;
                            let network_request=completed.network_request;
                            let worker=connection.worker.as_mut().unwrap();
                            worker.discard(*completed);
                            connection.source_failure(&mut socket,rate_request,network_request,error).await?;
                            continue;
                        }
                        match completed.result {
                            Ok(prepared)=>{let worker=connection.worker.as_mut().unwrap();let(candidate,frames)=worker.commit(prepared)?;let reset=worker.take_video_reset();connection.publish(candidate,frames,reset,&mut socket).await?;},
                            Err(error)=>{connection.source_failure(&mut socket,completed.rate_request,completed.network_request,error).await?;}
                        }
                    }
                }
                continue;
            },
            completed=crate::paging_tables::next(&mut table_task)=>{
                table_task=None;
                match completed {Ok(mut completed)=>{last_table_view=completed.request.view_id;if let Some(frame)=completed.publish(&mut connection.client){send(&mut socket,frame).await?;}},Err(error)if error.is_cancelled()=>{},Err(error)=>failure(&mut socket,"table_request_failed",error).await?}
                if let Some(id)=pending_tables.range((std::ops::Bound::Excluded(last_table_view),std::ops::Bound::Unbounded)).next().map(|(id,_)|*id).or_else(||pending_tables.keys().next().copied()){let request=pending_tables.remove(&id).unwrap();table_task=Some(crate::paging_tables::start(connection.owner.clone(),connection.client.clone(),request));}
                continue;
            },
            completed=next_log(&mut log_task)=>{
                log_task=None;
                match completed {Ok(Ok(frame))=>send(&mut socket,frame).await?,Ok(Err(error))=>failure(&mut socket,"textlog_request_failed",error).await?,Err(error)if error.is_cancelled()=>{},Err(error)=>failure(&mut socket,"textlog_request_failed",error).await?}
                if let Some(request)=pending_log.take(){log_task=Some(start_log(&connection,request)?);}
                continue;
            },
            _=progress.tick()=>{
                let state=owner.state();if state!=previous_status {if paged_negotiated{send(&mut socket,state.clone()).await?;}previous_status=state;}
                if owner.finished()&&!initialized {
                    if owner.state()["state"]=="failed" {
                        initialized=true;
                        let reason=owner.state()["progress"]["reason"].as_str().unwrap_or("Recording preparation failed").to_owned();
                        failure(&mut socket,"recording_failed",anyhow::anyhow!(reason)).await?;
                        continue;
                    }
                    initialized=true;
                    if owner.source().is_some(){connection.worker=Some(Worker::new(owner.clone())?);}
                    let catalog=owner.with_metadata(|hub|Ok(hub.catalog()))?;
                    send(&mut socket,json!({"type":"recordings","recordings":catalog.iter().filter(|entry|entry.recording).map(|entry|json!({"store_id":entry.store_id,"name":entry.store_id,"source":"snapshot","state":"ready","reason":null})).collect::<Vec<_>>()})).await?;
                    if catalog.iter().filter(|entry|entry.recording).count()==1 {
                        let store=catalog.iter().find(|entry|entry.recording).unwrap().store_id.clone();let mut candidate=connection.client.clone();
                        let mut frames=owner.with_metadata(|hub|candidate.activate(hub,store))?;
                        // A first source has no prior presentation to replace. Publish its
                        // metadata so an unsatisfiable default cap remains adjustable;
                        // private scene/page admission still precedes every scene commit.
                        if candidate.network.negotiated && connection.client.store.is_none() {
                            for frame in frames.drain(..){send_negotiated(&mut socket,frame,candidate.metadata_chunks).await?;}
                            connection.client=candidate.clone();
                        }
                        if let Some((candidate,frames))=connection.offer(candidate,frames,true,true)?{connection.publish(candidate,frames,true,&mut socket).await?;}
                    }
                }continue;
            },
            _=audio_tick.tick(),if initialized&&connection.client.audio.enabled=>{
                let guard=match crate::audio_socket::paged_guard(&audio_runtime,&connection.client,&connection.owner,connection.worker.as_ref()){Ok(guard)=>guard,Err(error)=>{audio_runtime.blocked(&mut connection.client,error.to_string());failure(&mut socket,"audio_memory_pending",error).await?;continue;}};
                if audio_runtime.synchronize(&mut connection.client,guard)? {
                    let mut candidate=connection.desired().clone();
                    if candidate.time==connection.client.time&&candidate.timeline==connection.client.timeline&&candidate.store==connection.client.store{candidate.extraction_scope=Some(crate::audio_session::scope(&candidate));}
                    if let Some((candidate,frames))=connection.offer(candidate,vec![],false,false)?{connection.publish(candidate,frames,false,&mut socket).await?;}
                }
                for target in crate::audio_session::targets(&mut connection.client)?{send_negotiated(&mut socket,target,connection.client.metadata_chunks).await?;}
                continue;
            },
            _=graph_tick.tick(),if connection.client.graph.enabled&&connection.worker.as_ref().is_none_or(Worker::presentation_current)&&crate::graph_session::pending(&connection.client)=>{
                if let Some(scope)=crate::graph_session::scope(&connection.client) {
                    let mut candidate=connection.desired().clone();candidate.extraction_scope=Some(scope);candidate.graph.advance_only=true;
                    if let Some((mut candidate,frames))=connection.offer(candidate,vec![],false,false)? {candidate.extraction_scope=None;candidate.graph.advance_only=false;connection.publish(candidate,frames,false,&mut socket).await?;}
                }continue;
            },
            _=playback.tick(),if playing=>{
                let mut candidate=connection.desired().clone();let time=candidate.playback.as_mut().unwrap().cursor(std::time::Instant::now());
                if time!=candidate.time {candidate.time=time;if let Some((candidate,frames))=connection.offer(candidate,vec![],false,false)?{connection.publish(candidate,frames,false,&mut socket).await?;}}
                continue;
            },
            completion=connection.transcodes.rx.recv()=>{
                if let Some(completion)=completion {connection.transcodes.complete(completion);let mut candidate=connection.desired().clone();candidate.video_frames=connection.transcodes.snapshot();
                    if let Some((candidate,frames))=connection.offer(candidate,vec![],false,false)?{connection.publish(candidate,frames,false,&mut socket).await?;}
                }continue;
            }
        };
        match message {
            Message::Close(_) => break,
            Message::Ping(bytes) => {
                socket.send(Message::Pong(bytes)).await?;
                continue;
            }
            Message::Pong(_) => continue,
            _ => {}
        }
        let request = match parse(message) {
            Ok(request) => request,
            Err(error) => {
                failure(&mut socket, "invalid_request", error).await?;
                continue;
            }
        };
        if let Request::ClientPose(pose) = request {
            if !connection.client.network.negotiated
                || pose
                    .views
                    .iter()
                    .any(|view| !connection.client.subscribed.contains(&view.view_id))
            {
                failure(
                    &mut socket,
                    "invalid_request",
                    "Network pose must reference subscribed views",
                )
                .await?;
                continue;
            }
            if let Err(error) = connection.client.network.poses.update(pose) {
                failure(&mut socket, "invalid_request", error).await?;
            }
            continue;
        }
        if let Request::Blob { blob_ids } = request {
            if blob_ids.len() > 256 {
                failure(
                    &mut socket,
                    "invalid_request",
                    "At most256 blobs per request",
                )
                .await?;
                continue;
            }
            let mut seen = HashSet::new();
            for id in blob_ids {
                if !seen.insert(id) {
                    continue;
                }
                if let Some(encoded) = connection.client.geo.encoded.get(&id) {
                    if socket.network_enabled() {
                        if !socket.try_blob(encoded.bytes.as_slice())? {
                            send(&mut socket,json!({"type":"blob_deferred","blob_id":id,"retry_after_ms":250,"reason":"Bounded network queue is busy"})).await?;
                        }
                    } else {
                        socket
                            .send(Message::Binary(encoded.bytes.as_ref().clone().into()))
                            .await?;
                    }
                } else if let Some(bytes) = connection.client.blobs.get(&id).or_else(|| {
                    connection
                        .prefetched
                        .as_ref()
                        .filter(|batch| batch.matches(&connection.client))
                        .and_then(|batch| batch.blobs.get(&id))
                }) {
                    if socket.network_enabled() {
                        if !socket.try_blob(bytes)? {
                            send(&mut socket,json!({"type":"blob_deferred","blob_id":id,"retry_after_ms":250,"reason":"Bounded network queue is busy"})).await?;
                        }
                    } else {
                        socket.send(Message::Binary(bytes.clone().into())).await?;
                    }
                } else {
                    send(&mut socket,json!({"type":"error","code":"blob_unavailable","blob_id":id,"message":"Blob is outside retained scene history"})).await?;
                }
            }
            continue;
        }
        if !initialized {
            failure(
                &mut socket,
                "request_failed",
                "Finite recording is still preparing its bounded source index",
            )
            .await?;
            continue;
        }
        if let Request::GoalPose { request_id } = request {
            let result = async {
                let (store, policy, frame) = writeback
                    .as_mut()
                    .context("DimOS adapter unavailable")?
                    .feedback_policy(&connection.client)?;
                let timeline = connection.client.timeline.clone();
                let cursor = connection.client.time;
                if owner.source().is_some() {
                    tokio::time::timeout(
                        std::time::Duration::from_millis(250),
                        crate::paging_inspection::navigation_pose(
                            &owner, &store, &timeline, cursor, &policy, &frame, request_id,
                        ),
                    )
                    .await
                    .context("Pose dependency admission timed out; arrival remains unverified")?
                } else {
                    owner.with_metadata(|hub| {
                        crate::goal_feedback_session::observe(
                            hub, &store, &timeline, cursor, &policy, &frame, request_id,
                        )
                    })
                }
            }
            .await;
            match result {Ok(frame)=>send(&mut socket,frame).await?,Err(error)=>send(&mut socket,json!({"type":"navigation_pose","request_id":request_id,"ok":false,"reason":error.to_string()})).await?,}
            continue;
        }
        if let Request::Writeback(request) = request {
            let id = request.id();
            let kind = request.kind();
            if let Err(error) = writeback
                .as_mut()
                .ok_or_else(|| anyhow::anyhow!("DimOS adapter not configured"))
                .and_then(|a| {
                    a.request(
                        connection.desired(),
                        request,
                        (now() * 1000.).max(0.) as u64,
                    )
                })
            {
                send(&mut socket,json!({"type":"writeback","request_id":id,"kind":kind,"ok":false,"reason":error.to_string()})).await?;
            }
            continue;
        }
        if let Request::Link {
            request_id,
            action,
            group,
            authority,
            desktop,
        } = request
        {
            let result = link.request(
                &connection.client,
                request_id,
                action,
                group,
                authority,
                desktop,
            );
            send(&mut socket,result.unwrap_or_else(|e|json!({"type":"link_result","request_id":request_id,"ok":false,"reason":e.to_string()}))).await?;
            continue;
        }
        if matches!(
            &request,
            Request::Recording { .. }
                | Request::Subscribe { .. }
                | Request::Time { .. }
                | Request::Step { .. }
        ) && let Some(a) = writeback.as_mut()
        {
            a.reset_source()?;
        }
        if let Err(error) = link.permits_local(&request) {
            failure(&mut socket, "request_failed", error).await?;
            continue;
        }
        if let Request::GeoView(request) = request {
            let mut candidate = connection.client.clone();
            match candidate.geo.request(&request, &candidate.subscribed) {
                Ok(frames) => {
                    geo_jobs.retry(request.view_id);
                    connection.client = candidate;
                    for frame in frames {
                        send_negotiated(&mut socket, frame, connection.client.metadata_chunks)
                            .await?;
                    }
                }
                Err(error) => failure(&mut socket, "geo_view_failed", error).await?,
            }
            continue;
        }
        if let Request::Table(request) = request {
            if let Err(error) = crate::table_session::query(&connection.client, &request) {
                send(&mut socket,json!({"type":"table_error","view_id":request.view_id,"request_id":request.request_id,"epoch":request.epoch,"message":error.to_string().chars().take(1024).collect::<String>()})).await?;
                continue;
            }
            if table_task.is_some() {
                if pending_tables.len() >= 8 && !pending_tables.contains_key(&request.view_id) {
                    send(&mut socket,json!({"type":"table_error","view_id":request.view_id,"request_id":request.request_id,"epoch":request.epoch,"message":"Table waiting-view admission is8"})).await?;
                } else {
                    pending_tables.insert(request.view_id, request);
                }
            } else {
                table_task = Some(crate::paging_tables::start(
                    connection.owner.clone(),
                    connection.client.clone(),
                    request,
                ));
            }
            continue;
        }
        if let Request::TextLog(request) = request {
            // Latest waiting request replaces only that pending request. Never
            // abort an admitted native decode future: its allocation lease must
            // remain alive until the provider and blocking parser have joined.
            if log_task.is_some() {
                pending_log = Some(request);
            } else {
                log_task = Some(start_log(&connection, request)?);
            }
            continue;
        }
        if let Request::Select(request) = request {
            let request_id = request.request_id;
            let result = async {
                connection.client.validate_selection_offer(&request)?;
                let store = connection
                    .client
                    .store
                    .clone()
                    .context("No selected recording")?;
                let timeline = connection.client.timeline.clone();
                let sample_time = connection.client.selection_query_time(&request)?;
                let path = request.entity_path.clone();
                if owner.source().is_some() {
                    crate::paging_inspection::query(
                        &owner,
                        &store,
                        &timeline,
                        sample_time,
                        &path,
                        |hub| connection.client.selection(hub, request),
                    )
                    .await
                } else {
                    owner.with_metadata(|hub| connection.client.selection(hub, request))
                }
            }
            .await;
            match result {
                Ok(frame)=>{if let Some(worker)=connection.worker.as_mut(){worker.synchronize_selection(&connection.client)?;}send(&mut socket,frame).await?;},
                Err(error)=>send(&mut socket,json!({"type":"error","code":"selection_request_failed","request_id":request_id,"message":format!("{error:#}")})).await?,
            }
            continue;
        }
        if let Request::VideoAck {
            stream_id,
            sample_id,
        } = request
        {
            let result = connection.acknowledge_video(stream_id, sample_id).await;
            match result {
                Ok(frames) => video_session::send_frames(&mut socket, frames).await?,
                Err(error) => failure(&mut socket, "invalid_video_ack", error).await?,
            }
            continue;
        }
        let reset = matches!(
            &request,
            Request::Recording { .. }
                | Request::Step { .. }
                | Request::Time { t: Some(_), .. }
                | Request::Time {
                    timeline: Some(_),
                    ..
                }
        );
        let rate_request = if let Request::Rate(request) = &request {
            Some(request.request_id)
        } else {
            None
        };
        let network_request = if let Request::NetworkBudget(request) = &request {
            Some(request.request_id)
        } else {
            None
        };
        if crate::control_request::mode_only_pause(&request)
            && connection
                .worker
                .as_ref()
                .is_some_and(Worker::has_active_front)
        {
            if let Err(error) = connection.pause_front(&request, &mut socket).await {
                request_failure(&mut socket, None, None, error).await?;
            }
            continue;
        }
        let mut candidate = connection.desired().clone();
        crate::paging_session::inherit_delivery(&mut candidate, &connection.client);
        let result = if matches!(&request, Request::TensorSlice(_)) {
            // Dimensions belong to the currently presented original tensor row.
            // Metadata-only manifests cannot validate a slice; queued playing
            // targets may also be ahead of the committed dependency snapshot.
            let desired_time = candidate.time;
            candidate.time = connection.client.time;
            let result = source_query(&owner, &mut connection.worker, |hub| {
                crate::control_request::apply(&mut candidate, request, hub, &connection.videos)
            });
            candidate.time = desired_time;
            result
        } else {
            owner.with_metadata(|hub| {
                crate::control_request::apply(&mut candidate, request, hub, &connection.videos)
            })
        };
        match result {
            Ok(frames) => match connection.offer(candidate, frames, true, reset) {
                Ok(Some((candidate, frames))) => {
                    connection
                        .publish(candidate, frames, reset, &mut socket)
                        .await?
                }
                Ok(None) => {}
                Err(error) => {
                    request_failure(&mut socket, rate_request, network_request, error).await?
                }
            },
            Err(error) => {
                request_failure(&mut socket, rate_request, network_request, error).await?
            }
        }
    }
    if let Some(worker) = &connection.worker {
        worker.cancel();
    }
    if let Some(job) = table_task {
        job.task.abort();
        drop(job);
    }
    if let Some(task) = log_task {
        task.abort();
        let _ = tokio::time::timeout(Duration::from_millis(250), task).await;
    }
    if rerun_xr_connectivity::session::is_shutting_down() {
        let _ = tokio::time::timeout(
            Duration::from_millis(250),
            socket.send(Message::Close(None)),
        )
        .await;
    }
    Ok(())
}
struct Connection {
    client: ClientSession,
    worker: Option<Worker>,
    videos: video_session::VideoSessions,
    transcodes: video_transcode::VideoTranscodes,
    owner: Arc<FileOwner>,
    metadata_gate: crate::playback::MetadataGate,
    prefetched: Option<Arc<crate::paging_prefetch::Prefetched>>,
    video_pages: crate::paging_video::VideoPages,
}
impl Connection {
    async fn source_failure(
        &mut self,
        socket: &mut WebSocket,
        rate: Option<u64>,
        network: Option<u64>,
        error: anyhow::Error,
    ) -> Result<()> {
        let playing = self
            .desired()
            .playback
            .as_ref()
            .is_some_and(|clock| clock.playing())
            || self
                .client
                .playback
                .as_ref()
                .is_some_and(|clock| clock.playing());
        let message = format!("{error:#}");
        if std::env::var_os("RERUN_XR_REPLAY_TRACE").is_some() {
            eprintln!("ReplayStage failure playing={playing} message={message}");
        }
        self.worker
            .as_mut()
            .context("Paged worker is missing")?
            .reject();
        if playing && self.worker.as_ref().is_some_and(Worker::has_active_front) {
            let mut front = self.client.clone();
            crate::control_request::freeze_at_front(&mut front)?;
            let audio = crate::audio_session::targets(&mut front)?;
            self.worker.as_mut().unwrap().pause_front(&front)?;
            self.client = front;
            self.prefetched = None;
            // Keep correlated/floor error semantics, then publish the same explicit
            // paused-clock diagnostic and authoritative time as the eager path.
            request_failure(socket, rate, network, error).await?;
            failure(socket, "playback_paused", anyhow::anyhow!(message)).await?;
            send_negotiated(
                socket,
                crate::control_request::paused_time(&self.client),
                self.client.metadata_chunks,
            )
            .await?;
            for target in audio {
                send_negotiated(socket, target, self.client.metadata_chunks).await?;
            }
            Ok(())
        } else {
            request_failure(socket, rate, network, error).await
        }
    }
    async fn pause_front(&mut self, request: &Request, socket: &mut WebSocket) -> Result<()> {
        self.owner
            .with_metadata(|hub| crate::navigation_session::validate(hub, &self.client, request))?;
        let mut front = self.client.clone();
        if let Some(desired) = self.worker.as_ref().and_then(Worker::desired) {
            front.link_intent = front.link_intent.max(desired.link_intent);
        }
        crate::adapters_session::local_intent(&mut front, request)?;
        crate::control_request::freeze_at_front(&mut front)?;
        let audio = crate::audio_session::targets(&mut front)?;
        self.worker
            .as_mut()
            .context("Paged worker is missing")?
            .pause_front(&front)?;
        self.prefetched = None;
        self.client = front;
        // Clock facts are truthful for the retained scene. No future cursor,
        // source pages, decoder setup or replacement GPU resources are promised.
        send_negotiated(
            socket,
            crate::control_request::paused_time(&self.client),
            self.client.metadata_chunks,
        )
        .await?;
        for target in audio {
            send_negotiated(socket, target, self.client.metadata_chunks).await?;
        }
        Ok(())
    }
    async fn acknowledge_video(
        &mut self,
        stream_id: u32,
        sample_id: u64,
    ) -> Result<Vec<video_session::VideoFrame>> {
        if let Some((path, from)) = self.videos.continuation(stream_id, sample_id)?
            && let Some(worker) = &self.worker
        {
            let active = worker.active_page_loan(&[&path])?;
            if let Some(mut read) = self
                .video_pages
                .prepare(
                    &self.owner,
                    &self.client,
                    &path,
                    Some(from),
                    false,
                    self.client.time,
                    active,
                )
                .await?
                && let Some(snapshot) = &mut read.snapshot
            {
                return snapshot.run(|hub| {
                    self.videos
                        .acknowledge(hub, &self.client, stream_id, sample_id)
                });
            }
        }
        source_query(&self.owner, &mut self.worker, |hub| {
            self.videos
                .acknowledge(hub, &self.client, stream_id, sample_id)
        })
    }
    async fn synchronize_transcodes(&mut self, reset: bool) -> Result<()> {
        let path = self.transcodes.next_source_path(&self.client);
        if let Some(path) = path
            && self.worker.is_some()
        {
            let sampled = source_query(&self.owner, &mut self.worker, |hub| {
                rerun_xr_ingest::with_entity_rate_overrides(self.client.entity_rates.all(), || {
                    hub.video_frame_source_time(
                        self.client
                            .store
                            .as_deref()
                            .context("No transcode source")?,
                        &self.client.timeline,
                        &path,
                        self.client.time,
                        self.client.video_transcoded_cap,
                    )
                })
            })?;
            let source_path = self
                .client
                .fallback_videos
                .iter()
                .find(|video| video.source.path == path)
                .map(|video| video.source.source_path.as_str())
                .unwrap_or(&path);
            let active = self
                .worker
                .as_ref()
                .expect("paged")
                .active_page_loan(&[&path, source_path])?;
            if let Some(mut read) = self
                .video_pages
                .prepare(
                    &self.owner,
                    &self.client,
                    &path,
                    None,
                    true,
                    sampled,
                    active,
                )
                .await?
            {
                self.transcodes.set_source_loan(Some(read.loan.clone()));
                let result = if let Some(snapshot) = &mut read.snapshot {
                    snapshot.run(|hub| {
                        rerun_xr_ingest::with_entity_rate_overrides(
                            self.client.entity_rates.all(),
                            || self.transcodes.synchronize(hub, &self.client, reset),
                        )
                    })
                } else {
                    source_query(&self.owner, &mut self.worker, |hub| {
                        rerun_xr_ingest::with_entity_rate_overrides(
                            self.client.entity_rates.all(),
                            || self.transcodes.synchronize(hub, &self.client, reset),
                        )
                    })
                };
                self.transcodes.set_source_loan(None);
                return result;
            }
        }
        source_query(&self.owner, &mut self.worker, |hub| {
            rerun_xr_ingest::with_entity_rate_overrides(self.client.entity_rates.all(), || {
                self.transcodes.synchronize(hub, &self.client, reset)
            })
        })
    }
    fn desired(&self) -> &ClientSession {
        self.worker
            .as_ref()
            .and_then(Worker::desired)
            .unwrap_or(&self.client)
    }
    fn offer(
        &mut self,
        mut candidate: ClientSession,
        mut leading: Vec<Value>,
        explicit: bool,
        reset: bool,
    ) -> Result<Option<(ClientSession, Vec<Value>)>> {
        if let Some(worker) = &mut self.worker {
            self.prefetched = None;
            let admission = if explicit {
                worker.submit_controls(candidate, leading, reset)
            } else {
                worker.advance(candidate, leading)
            };
            if let Err(error) = admission {
                if let Some(admission) =
                    error.downcast_ref::<rerun_xr_ingest::paging::budget::PageAdmissionError>()
                {
                    rerun_xr_connectivity::session::admission_failure(
                        admission.limit,
                        admission.resident,
                        admission.requested,
                    )?;
                }
                // Automatic ticks retry the latest cursor after the active
                // conversion releases its arena. Preserve the current scene.
                if !explicit && error.is::<rerun_xr_ingest::paging::budget::PageAdmissionError>() {
                    return Ok(None);
                }
                return Err(error);
            }
            if reset {
                worker.request_video_reset();
            }
            Ok(None)
        } else {
            leading.extend(self.owner.with_metadata(|hub| candidate.scene(hub))?);
            Ok(Some((candidate, leading)))
        }
    }
    async fn publish(
        &mut self,
        mut candidate: ClientSession,
        mut frames: Vec<Value>,
        reset: bool,
        socket: &mut WebSocket,
    ) -> Result<()> {
        let delivery_started = std::time::Instant::now();
        // Admission must finish before publishing the scene that promises these
        // decoder queues. A rejected growth keeps the previous scene intact.
        if candidate.store == self.client.store && candidate.timeline == self.client.timeline {
            candidate.geo.inherit(&self.client.geo)?;
        } else {
            candidate.geo.reset_outbound();
        }
        frames.retain(|f| f["type"] != "geo");
        frames.extend(candidate.geo.messages()?);
        self.video_pages.configure(&self.owner, &candidate)?;
        if candidate.subscribed != self.client.subscribed
            || candidate.network.limit != self.client.network.limit
        {
            socket.cancel_blobs();
        }
        network::configure(socket, &candidate);
        if reset {
            socket.advance_epoch();
        }
        self.client = candidate;
        if let Some(worker) = &self.worker {
            worker.publication_ready();
        }
        if self
            .prefetched
            .as_ref()
            .is_some_and(|batch| !batch.matches(&self.client))
        {
            self.prefetched = None;
        }
        for frame in frames {
            if self.metadata_gate.include(&frame)?
                || reset
                || !self
                    .client
                    .playback
                    .as_ref()
                    .is_some_and(|clock| clock.playing())
            {
                send_negotiated(socket, frame, self.client.metadata_chunks).await?;
            }
        }
        let frames = source_query(&self.owner, &mut self.worker, |hub| {
            self.videos.synchronize(hub, &self.client, reset)
        })?;
        video_session::send_frames(socket, frames).await?;
        self.synchronize_transcodes(reset).await?;
        if std::env::var_os("RERUN_XR_REPLAY_TRACE").is_some() {
            eprintln!(
                "ReplayStage delivery cursor={} elapsed_us={}",
                self.client.time,
                delivery_started.elapsed().as_micros()
            );
        }
        Ok(())
    }
}
fn source_query<T>(
    owner: &FileOwner,
    worker: &mut Option<Worker>,
    operation: impl FnOnce(&mut StoreHub) -> Result<T>,
) -> Result<T> {
    if let Some(worker) = worker {
        worker.with_active(operation)
    } else {
        owner.with_metadata(operation)
    }
}
async fn request_failure(
    socket: &mut WebSocket,
    rate_request: Option<u64>,
    network_request: Option<u64>,
    error: anyhow::Error,
) -> Result<()> {
    send(
        socket,
        request_failure_frame(rate_request, network_request, error),
    )
    .await
}
fn request_failure_frame(
    rate_request: Option<u64>,
    network_request: Option<u64>,
    error: anyhow::Error,
) -> Value {
    if let Some(request_id) = network_request {
        json!({"type":"error","code":"network_budget_failed","request_id":request_id,"message":format!("{error:#}")})
    } else if let Some(request_id) = rate_request {
        json!({"type":"error","code":"rate_request_failed","request_id":request_id,"message":format!("{error:#}")})
    } else if error.is::<network::state::AdmissionError>() {
        // Initial paged scenes have no correlated request yet. Keep the typed floor
        // failure so the existing pre-scene client recovery UI can become visible.
        json!({"type":"error","code":"network_budget_unsatisfiable","message":format!("{error:#}")})
    } else {
        json!({"type":"error","code":"request_failed","message":format!("{error:#}")})
    }
}

enum WorkerEvent {
    Scene(Box<crate::paging_session::Completed>),
    Prefetch(Arc<crate::paging_prefetch::Prefetched>),
    PrefetchCleared,
}
async fn next_worker(worker: &mut Option<Worker>) -> Option<WorkerEvent> {
    if let Some(worker) = worker {
        tokio::select! {
            scene=worker.results.recv()=>scene.map(|completed|WorkerEvent::Scene(Box::new(completed))),
            changed=worker.prefetch.changed()=>{if changed.is_ok(){Some(worker.prefetch.borrow_and_update().clone().map_or(WorkerEvent::PrefetchCleared,WorkerEvent::Prefetch))}else{None}},
        }
    } else {
        std::future::pending().await
    }
}
async fn next_log(
    task: &mut Option<tokio::task::JoinHandle<Result<Value>>>,
) -> std::result::Result<Result<Value>, tokio::task::JoinError> {
    if let Some(task) = task {
        task.await
    } else {
        std::future::pending().await
    }
}

fn start_log(
    connection: &Connection,
    request: panels_session::TextLogRequest,
) -> Result<tokio::task::JoinHandle<Result<Value>>> {
    let client = connection.client.clone();
    if let Some(source) = connection.owner.source() {
        let ticket = connection
            .worker
            .as_ref()
            .context("Source not ready")?
            .ticket();
        Ok(tokio::spawn(crate::paging_requests::textlog(
            source, client, request, ticket,
        )))
    } else {
        let owner = connection.owner.clone();
        Ok(tokio::task::spawn_blocking(move || {
            owner.with_metadata(|hub| client.textlog(hub, &request))
        }))
    }
}

#[cfg(test)]
mod initial_network_error_tests {
    use super::*;
    fn floor() -> anyhow::Error {
        anyhow::Error::new(network::state::AdmissionError(
            "Minimum source rates exceed bitrate",
        ))
        .context("Preparing initial paged scene")
    }
    #[test]
    fn initial_paged_network_floor_keeps_type_and_context() {
        let frame = request_failure_frame(None, None, floor());
        assert_eq!(frame["code"], "network_budget_unsatisfiable");
        assert!(frame["request_id"].is_null());
        assert!(
            frame["message"]
                .as_str()
                .unwrap()
                .contains("Minimum source rates")
        );
        assert!(
            frame["message"]
                .as_str()
                .unwrap()
                .contains("Preparing initial")
        );
    }
    #[test]
    fn correlated_failures_keep_network_then_rate_priority() {
        let network = request_failure_frame(Some(7), Some(9), floor());
        assert_eq!(network["code"], "network_budget_failed");
        assert_eq!(network["request_id"], 9);
        let rate = request_failure_frame(Some(7), None, floor());
        assert_eq!(rate["code"], "rate_request_failed");
        assert_eq!(rate["request_id"], 7);
        let ordinary = request_failure_frame(None, None, anyhow::anyhow!("Malformed source"));
        assert_eq!(ordinary["code"], "request_failed");
    }
}
