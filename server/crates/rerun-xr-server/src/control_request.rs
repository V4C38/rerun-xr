//! Shared control validation for eager and deferred paged extraction.
use crate::{ClientSession, Request, playback, video_session};
use anyhow::{Context, Result, bail, ensure};
use rerun_xr_ingest::StoreHub;
use serde_json::{Value, json};
use std::collections::HashSet;
/// A pure Pause is a control on the already committed visible epoch. It must
/// not require another geometry arena merely to stop its authoritative clock.
pub(crate) fn mode_only_pause(request: &Request) -> bool {
    matches!(request,Request::Time{timeline:None,t:None,mode:Some(mode),speed:None} if mode=="paused")
}
pub(crate) fn freeze_at_front(client: &mut ClientSession) -> Result<()> {
    let now = std::time::Instant::now();
    let clock = client.playback.as_mut().context("Playback is inactive")?;
    clock.seek(client.time, now);
    clock.set_playing(false, now);
    client.follow_live = false;
    Ok(())
}
pub(crate) fn paused_time(client: &ClientSession) -> Value {
    json!({"type":"time","timeline":client.timeline,"t":client.time,"mode":"paused","speed":client.playback.as_ref().map_or(1.,|clock|clock.speed()),"ts_server":crate::now()})
}

pub(crate) fn apply(
    candidate: &mut ClientSession,
    request: Request,
    hub: &StoreHub,
    videos: &video_session::VideoSessions,
) -> Result<Vec<Value>> {
    crate::navigation_session::validate(hub, candidate, &request)?;
    crate::adapters_session::local_intent(candidate, &request)?;
    let mut frames = Vec::new();
    match request {
        Request::Recording { store_id } => {
            candidate.selection_offers.clear();
            frames.extend(candidate.activate(hub, store_id)?)
        }
        Request::Time {
            timeline,
            t,
            mode,
            speed,
        } => {
            ensure!(
                mode.as_deref().is_none_or(|mode| mode == "paused"
                    || mode == "playing"
                    || mode == "follow_live"),
                "Unknown playback mode"
            );
            if t.is_some() || timeline.is_some() {
                candidate.audio.invalidate();
                candidate.selection_offers.clear();
            }
            let follow = mode.as_deref() == Some("follow_live");
            ensure!(
                !follow || (candidate.live_negotiated && t.is_none() && timeline.is_none()),
                "Follow-live requires negotiated live input and cannot include a manual seek"
            );
            let was_following = candidate.follow_live;
            candidate.follow_live = follow;
            let timelines =
                hub.timeline_info(candidate.store.as_ref().context("No active recording")?)?;
            let selected = timeline.unwrap_or_else(|| candidate.timeline.clone());
            let info = timelines
                .iter()
                .find(|i| i.name == selected)
                .context("Unknown timeline")?;
            let playback_bounds = crate::audio_session::bounds(candidate, &selected, info.range);
            let current = if was_following {
                candidate.time
            } else {
                candidate
                    .playback
                    .as_mut()
                    .map(|clock| clock.cursor(std::time::Instant::now()))
                    .unwrap_or(candidate.time)
            };
            let time = if follow {
                info.range[1]
            } else {
                t.unwrap_or(current)
            };
            ensure!(
                (playback_bounds[0]..=playback_bounds[1]).contains(&time),
                "Cursor is outside recording range"
            );
            let now = std::time::Instant::now();
            if selected != candidate.timeline {
                candidate.plot_windows.clear();
                candidate.categories.clear_controls();
                candidate.audio.reset();
                candidate.playback = Some(playback::PlaybackClock::new(
                    info.range,
                    time,
                    info.time_type == "temporal",
                    now,
                )?);
            }
            let clock = candidate
                .playback
                .as_mut()
                .context("Playback is inactive")?;
            clock.update_bounds(playback_bounds, now)?;
            clock.seek(time, now);
            if let Some(speed) = speed {
                clock.set_speed(speed, now)?;
            }
            if let Some(mode) = mode {
                clock.set_playing(mode == "playing", now);
            }
            candidate.timeline = selected;
            candidate.time = time;
        }
        Request::Step { direction } => {
            candidate.selection_offers.clear();
            candidate.follow_live = false;
            let store = candidate.store.as_ref().context("No recording")?;
            if let Some(time) =
                hub.step_recorded(store, &candidate.timeline, candidate.time, direction)?
            {
                candidate.time = time;
                if let Some(clock) = &mut candidate.playback {
                    clock.seek(time, std::time::Instant::now());
                    clock.set_playing(false, std::time::Instant::now());
                }
            }
        }
        Request::PlotWindow {
            view_id,
            start,
            end,
            pixels,
        } => {
            ensure!(
                candidate.layout.as_ref().is_some_and(|layout| layout
                    .plot_views
                    .iter()
                    .any(|view| view.view_id == view_id)),
                "Unknown plot view"
            );
            ensure!(
                start < end && (1..=4096).contains(&pixels),
                "Invalid plot window"
            );
            candidate
                .plot_windows
                .insert(view_id, ([start, end], pixels));
        }
        Request::SplatView {
            view_from_root,
            focal,
            tan_half_fov,
        } => {
            ensure!(candidate.splat.enabled, "Splat views were not negotiated");
            ensure!(
                view_from_root.iter().all(|v| v.is_finite())
                    && [3, 7, 11].into_iter().all(|i| view_from_root[i] == 0.)
                    && view_from_root[15] == 1.
                    && focal
                        .iter()
                        .chain(tan_half_fov.iter())
                        .all(|v| v.is_finite() && *v > 0.),
                "Invalid splat view calibration"
            );
            candidate.splat.view = Some(rerun_xr_ingest::splats::data::ImportanceView {
                view_from_object: view_from_root,
                focal,
                tan_half_fov,
            });
        }
        Request::TextLog(_)
        | Request::Table(_)
        | Request::GeoView(_)
        | Request::GoalPose { .. }
        | Request::Writeback(_)
        | Request::Go2(_)
        | Request::Link { .. } => {
            unreachable!()
        }
        Request::VideoFailed {
            stream_id,
            entity_idx,
            reason,
        } => {
            ensure!(
                candidate.video_streams && videos.owns(stream_id, entity_idx),
                "Unknown failed video decoder"
            );
            ensure!(
                !reason.is_empty() && reason.len() <= 2048,
                "Invalid decoder failure reason"
            );
            candidate.failed_video_entities.insert(entity_idx, reason);
        }
        Request::AudioWindow(request) => crate::audio_session::window(candidate, request)?,
        Request::TensorSlice(request) => candidate.tensor_request(hub, request)?,
        Request::CategoricalView(request) => frames.extend(candidate.categorical_request(request)?),
        Request::Select(request) => frames.push(candidate.selection(hub, request)?),
        Request::Rate(request) => frames.push(candidate.source_rate(request)?),
        Request::Budget { rates, budgets } => candidate.budget(rates, budgets)?,
        Request::NetworkBudget(request) => frames.push(crate::network::budget(candidate, request)?),
        Request::Subscribe {
            views,
            active_tabs,
            visibility,
        } => {
            let membership = views.iter().copied().collect::<HashSet<_>>();
            let visible = !views.is_empty();
            let changed = candidate.visible != visible
                || candidate.subscribed != membership
                || candidate.layout.as_ref().is_some_and(|layout| {
                    layout.recorded.is_some()
                        && (layout.view_state.active_tabs != active_tabs
                            || layout.view_state.visibility != visibility)
                });
            if changed {
                candidate.selection_offers.clear();
            }
            ensure!(
                views.iter().collect::<HashSet<_>>().len() == views.len()
                    && views.iter().all(|view| candidate
                        .layout
                        .as_ref()
                        .map(|layout| layout.known_views().contains(view))
                        .unwrap_or(*view == 0)),
                "Unknown or duplicate view subscription"
            );
            if let Some(layout) = candidate.layout.as_mut() {
                if let Some(recorded) = &layout.recorded {
                    let state = rerun_xr_ingest::blueprint::ViewState {
                        active_tabs,
                        visibility,
                    };
                    state.apply(recorded)?;
                    layout.view_state = state;
                } else {
                    ensure!(
                        active_tabs.is_empty(),
                        "Automatic layout has no recorded tabs"
                    );
                }
            }
            candidate.visible = !views.is_empty();
            candidate.subscribed = views.iter().copied().collect();
            candidate.geo.retain_views(&candidate.subscribed, changed);
            frames.push(json!({"type":"subscription","views":views}));
        }
        Request::Hello { .. } => bail!("Session is already authenticated"),
        Request::Blob { .. } | Request::VideoAck { .. } | Request::ClientPose(_) => unreachable!(),
    }
    Ok(frames)
}
