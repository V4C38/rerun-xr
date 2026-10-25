//! Per-connection decoder generations. Encoded queues are independent of scene
//! transactions, so a new cursor cannot clone a GOP or grant transport credit.
use super::*;
use crate::video_delivery::{VideoDelivery, VideoPacket};
use rerun_xr_ingest::video::{VideoBatch, VideoEntity};
use rerun_xr_protocol::video::{VideoSample, VideoStreamControl};
use std::collections::BTreeMap;

#[derive(Clone)]
pub struct NativeVideo {
    pub entity_idx: u32,
    pub view_id: u32,
    pub source: VideoEntity,
}
pub enum VideoFrame {
    Control(Value),
    Sample(Vec<u8>),
}
struct Active {
    delivery: VideoDelivery,
    path: String,
    identity: String,
    next: usize,
    eof: bool,
}
#[derive(Default)]
pub struct VideoSessions {
    streams: BTreeMap<u32, Active>,
    generation: u32,
    source: Option<(String, String)>,
}
fn packets(packets: Vec<VideoPacket>, output: &mut Vec<VideoFrame>) {
    output.extend(
        packets
            .into_iter()
            .map(|packet| VideoFrame::Sample(packet.frame)),
    );
}
fn encoded(batch: VideoBatch, stream_id: u32) -> Vec<VideoSample> {
    batch
        .samples
        .into_iter()
        .map(|sample| VideoSample {
            stream_id,
            codec: batch.codec,
            keyframe: sample.keyframe,
            pts: sample.pts,
            data: sample.data,
        })
        .collect()
}
impl VideoSessions {
    /// Read-only planning before an ACK can request another bounded packet page.
    pub fn continuation(&self, stream_id: u32, sample_id: u64) -> Result<Option<(String, usize)>> {
        let Some(active) = self
            .streams
            .values()
            .find(|active| active.delivery.config.stream_id == stream_id)
        else {
            return Ok(None);
        };
        ensure!(
            sample_id >> 32 == u64::from(stream_id),
            "Acknowledgement belongs to another generation"
        );
        Ok((!active.eof && active.delivery.pending_samples() < 16)
            .then(|| (active.path.clone(), active.next)))
    }
    pub fn owns(&self, stream_id: u32, entity_idx: u32) -> bool {
        self.streams
            .get(&entity_idx)
            .is_some_and(|active| active.delivery.config.stream_id == stream_id)
    }
    pub fn synchronize(
        &mut self,
        hub: &mut StoreHub,
        client: &ClientSession,
        reset: bool,
    ) -> Result<Vec<VideoFrame>> {
        let source = client
            .store
            .as_ref()
            .map(|store| (store.clone(), client.timeline.clone()));
        let reset = reset || source != self.source;
        let keep: HashSet<_> = client
            .native_videos
            .iter()
            .map(|video| video.entity_idx)
            .collect();
        let remove: HashSet<_> = self
            .streams
            .iter()
            .filter(|(entity, active)| {
                reset
                    || !keep.contains(entity)
                    || client.native_videos.iter().any(|video| {
                        video.entity_idx == **entity
                            && video.source.source_identity != active.identity
                    })
            })
            .map(|(entity, _)| *entity)
            .collect();
        // Prepare every fallible source/configuration before replacing a live
        // generation. In particular a malformed keyframe cannot silently consume
        // the old decoder's identity or its outstanding credits.
        let mut staged = BTreeMap::new();
        let mut controls = Vec::new();
        let mut generation = self.generation;
        if let Some(store) = &client.store {
            for video in &client.native_videos {
                if self.streams.contains_key(&video.entity_idx)
                    && !remove.contains(&video.entity_idx)
                {
                    continue;
                }
                let batch = hub.video_seek(
                    store,
                    &client.timeline,
                    &video.source.path,
                    client.time,
                    32,
                    8 * 1024 * 1024 - 4096,
                )?;
                generation = generation
                    .checked_add(1)
                    .context("Video generation exhausted")?;
                let config = VideoStreamControl {
                    stream_id: generation,
                    entity_idx: video.entity_idx,
                    view_id: video.view_id,
                    codec: batch.codec,
                    width: u32::from(batch.width),
                    height: u32::from(batch.height),
                    timescale: batch.timescale,
                    pts_origin: batch.samples.first().context("Empty video seek")?.pts,
                    target_pts: batch.target_pts,
                    csd0: batch.csd0.clone(),
                    csd1: batch.csd1.clone(),
                    color_matrix: "unspecified".into(),
                    full_range: None,
                };
                let mut control = serde_json::to_value(&config)?;
                control["type"] = json!("video_stream");
                controls.push(VideoFrame::Control(control));
                let next = batch.next_sample_index;
                let eof = batch.eof;
                let mut delivery = VideoDelivery::new(config, encoded(batch, generation))?;
                if eof {
                    delivery.mark_eof();
                }
                packets(delivery.take_ready()?, &mut controls);
                if delivery.take_end() {
                    controls.push(VideoFrame::Control(
                        json!({"type":"video_end","stream_id":generation}),
                    ));
                }
                staged.insert(
                    video.entity_idx,
                    Active {
                        delivery,
                        path: video.source.path.clone(),
                        identity: video.source.source_identity.clone(),
                        next,
                        eof,
                    },
                );
            }
        }
        let mut output = Vec::new();
        for entity in remove {
            let active = self.streams.remove(&entity).unwrap();
            output.push(VideoFrame::Control(
                json!({"type":"video_stop","stream_id":active.delivery.config.stream_id}),
            ));
        }
        self.source = source;
        self.generation = generation;
        self.streams.extend(staged);
        output.extend(controls);
        for video in &client.native_videos {
            if let Some(active) = self.streams.get_mut(&video.entity_idx)
                && active.delivery.config.target_pts != video.source.target_pts
            {
                active.delivery.set_target(video.source.target_pts);
                output.push(VideoFrame::Control(json!({"type":"video_target","stream_id":active.delivery.config.stream_id,"target_pts":video.source.target_pts})));
            }
        }
        Ok(output)
    }
    pub fn acknowledge(
        &mut self,
        hub: &mut StoreHub,
        client: &ClientSession,
        stream_id: u32,
        sample_id: u64,
    ) -> Result<Vec<VideoFrame>> {
        // A late acknowledgement after a seek cannot replenish the new generation.
        let Some(active) = self
            .streams
            .values_mut()
            .find(|active| active.delivery.config.stream_id == stream_id)
        else {
            return Ok(Vec::new());
        };
        active.delivery.acknowledge(sample_id)?;
        if !active.eof && active.delivery.pending_samples() < 16 {
            let batch = hub.video_continue(
                client.store.as_deref().context("No video source")?,
                &client.timeline,
                &active.path,
                client.time,
                active.next,
                32,
                8 * 1024 * 1024 - 4096,
            )?;
            ensure!(
                batch.source_identity == active.identity,
                "Video source changed during delivery"
            );
            active.next = batch.next_sample_index;
            active.eof = batch.eof;
            active.delivery.append(encoded(batch, stream_id))?;
            if active.eof {
                active.delivery.mark_eof();
            }
        }
        let mut output = Vec::new();
        packets(active.delivery.take_ready()?, &mut output);
        if active.delivery.take_end() {
            output.push(VideoFrame::Control(
                json!({"type":"video_end","stream_id":stream_id}),
            ));
        }
        Ok(output)
    }
}
pub async fn send_frames(socket: &mut WebSocket, frames: Vec<VideoFrame>) -> Result<()> {
    for frame in frames {
        match frame {
            VideoFrame::Control(value) => {
                if value["type"] == "video_end" {
                    let id = value["stream_id"]
                        .as_u64()
                        .context("Missing video EOF stream")?;
                    socket
                        .video_end(
                            id.try_into()?,
                            Message::Text((serde_json::to_string(&value)? + "\n").into()),
                        )
                        .await?;
                } else {
                    if value["type"] == "video_stop"
                        && let Some(id) = value["stream_id"].as_u64()
                    {
                        socket.stop_stream(id as u32);
                    }
                    send(socket, value).await?;
                }
            }
            VideoFrame::Sample(bytes) => socket.send(Message::Binary(bytes.into())).await?,
        }
    }
    Ok(())
}

/// Metadata extraction honors panel subscriptions before indexing any compressed
/// stream. One source decoder is shared by every visible presentation instance.
pub fn scene_videos(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    blobs: &mut crate::shared_blob::BlobMap,
) -> Result<Vec<Value>> {
    let source_store = client.store.clone().context("No active recording")?;
    let store = source_store.as_str();
    let mut excluded = std::collections::BTreeSet::new();
    if let Some(layout) = &client.layout {
        for (_, path) in &layout.video_views {
            if !layout
                .video_views
                .iter()
                .any(|(view, other)| other == path && client.subscribed.contains(view))
            {
                excluded.insert(path.clone());
            }
        }
        if layout
            .video_views
            .iter()
            .all(|(view, _)| !client.subscribed.contains(view))
        {
            return Ok(Vec::new());
        }
    }
    if let Some(scope) = &client.extraction_scope {
        excluded.extend(
            hub.catalog()
                .into_iter()
                .filter(|r| Some(r.store_id.as_str()) == client.store.as_deref())
                .flat_map(|r| r.entities)
                .filter(|path| !scope.allows(scene_parts::Class::Video, path)),
        );
    }
    let sources = hub.videos_at(store, &client.timeline, client.time, &excluded)?;
    let mut entities = Vec::new();
    // Reserve encoded current/pending snapshots for every visible source. A
    // conservative four bytes per pixel plus JPEG container overhead keeps the
    // completed cache bounded even for adversarial high-entropy frames.
    let video_image_pixels = client
        .image_pixels
        .min((8 * 1024 * 1024 / sources.len().max(1)).saturating_sub(65536) / 4)
        .max(1);
    for source in sources {
        let entity_idx = *client
            .entities
            .get(&source.path)
            .context("Unknown video entity identity")?;
        let views: Vec<_> = client
            .layout
            .as_ref()
            .map(|layout| {
                layout
                    .video_views
                    .iter()
                    .filter(|(view, path)| path == &source.path && client.subscribed.contains(view))
                    .map(|(view, _)| *view)
                    .collect()
            })
            .unwrap_or_else(|| vec![0]);
        if views.is_empty() {
            continue;
        }
        let canvas = hub.image_canvas_context(
            store,
            &client.timeline,
            client.time,
            &source.path,
            [usize::from(source.width), usize::from(source.height)],
        );
        let codec = source.codec.map(|codec| {
            serde_json::to_value(codec)
                .unwrap()
                .as_str()
                .unwrap()
                .to_owned()
        });
        let native = !client.failed_video_entities.contains_key(&entity_idx)
            && source.reason.is_none()
            && client.video_streams
            && codec
                .as_ref()
                .is_some_and(|codec| client.video_codecs.contains(codec))
            && client.native_videos.len() < client.video_limit
            && usize::from(source.width) * usize::from(source.height) <= client.video_pixels;
        let network_native = if native {
            network::allow_native(client, hub, &source, entity_idx)?
        } else {
            false
        };
        let network_fallback = native && !network_native;
        let native = native && network_native;
        let mut reason = source.reason.clone();
        let mut frame = None;
        if native {
            let width = usize::from(source.width);
            let height = usize::from(source.height);
            client.video_texture_reservation +=
                width * height + width.div_ceil(2) * height.div_ceil(2);
            client.native_videos.push(NativeVideo {
                entity_idx,
                view_id: views[0],
                source: source.clone(),
            });
        } else if reason.is_none() {
            let key = hub.video_frame_key(
                store,
                &client.timeline,
                &source.path,
                client.time,
                client.video_transcoded_cap,
                video_image_pixels,
            )?;
            frame = client.video_frames.frames.get(&key).cloned().or_else(|| {
                if client
                    .playback
                    .as_ref()
                    .is_some_and(|clock| clock.playing())
                    || client.follow_live
                {
                    client
                        .video_frames
                        .last
                        .get(&entity_idx)
                        .filter(|frame| {
                            frame.source_identity == source.source_identity
                                && usize::from(frame.tile.width) * usize::from(frame.tile.height)
                                    <= video_image_pixels
                        })
                        .cloned()
                } else {
                    None
                }
            });
            reason = client.video_frames.errors.get(&key).cloned();
            client
                .fallback_videos
                .push(crate::video_transcode::FallbackVideo {
                    entity_idx,
                    source: source.clone(),
                    cache_key: key,
                    image_pixels: video_image_pixels,
                });
            if frame.is_none() && reason.is_none() {
                reason = Some("Preparing server-transcoded video frame".into());
            }
        }
        if !native && source.reason.is_none() {
            let maximum =
                video_image_pixels.min(usize::from(source.width) * usize::from(source.height));
            let resident = frame
                .as_ref()
                .map(|frame| usize::from(frame.tile.width) * usize::from(frame.tile.height))
                .unwrap_or(0);
            client.video_texture_reservation += maximum.saturating_sub(resident);
        }
        let mut ids = Vec::new();
        if let Some(frame) = &frame {
            let payload = frame.tile.encode()?;
            let id = blob_id(*b"IMG ", &payload);
            blobs.insert(
                id,
                Header {
                    fourcc: *b"IMG ",
                    minor: 0,
                    flags: 0,
                    blob_id: id,
                    entity_idx,
                    payload_len: payload.len() as u32,
                }
                .encode(&payload)?,
            );
            ids.push(id);
        }
        for view in views {
            let mut params = json!({"entity_path":source.path,"source_path":source.source_path,"video":true,"transcoded":!native,"decoder_failure":client.failed_video_entities.get(&entity_idx),"codec":codec,"source_identity":source.source_identity,"width":source.width,"height":source.height,"timescale":source.timescale,"target_pts":source.target_pts,"reason":reason,"panel_visible":true,"source_resolution":[source.width,source.height],"opacity":1,"filter":1});
            params["network_transcoded"] = json!(network_fallback);
            params["network_reason"] = json!(if network_fallback {
                Some("Native packet window exceeds network bitrate allowance")
            } else {
                None
            });
            params["preparing"] =
                json!(reason.as_deref() == Some("Preparing server-transcoded video frame"));
            params["rate_class"] = json!(if native { "video" } else { "video_transcoded" });
            params["panel_visible"] = json!(!client.spatial_video_views.contains(&view));
            match &canvas {
                Ok(canvas) => {
                    params["image_from_pixel"] = json!(canvas.image_from_pixel);
                    params["camera_path"] = json!(canvas.camera_path);
                    params["image_plane"] = json!(canvas.plane.as_ref().map(|plane| plane.corners));
                    params["canvas_reason"] = json!(canvas.reason);
                }
                Err(error) => {
                    params["canvas_invalid"] = json!(true);
                    params["canvas_reason"] = json!(error.to_string());
                }
            }
            let delivered = if let Some(frame) = &frame {
                params["resolution"] = json!([frame.tile.width, frame.tile.height]);
                params["sample_time"] = json!(frame.sample_time);
                params["source_pts"] = json!(frame.pts);
                u32::from(frame.tile.width) * u32::from(frame.tile.height)
            } else {
                u32::from(source.width) * u32::from(source.height)
            };
            entities.push(json!({"entity_idx":entity_idx,"view_id":view,"kind":if native{"video"}else if frame.is_some(){"image"}else{"unsupported"},"blob_ids":ids,"params":params,"rate":{"source_hz":source.source_hz,"delivered_hz":if native{source.source_hz}else{source.source_hz.min(f64::from(client.video_transcoded_cap))}},"density":{"source":u32::from(source.width)*u32::from(source.height),"delivered":delivered,"unit":"pixels"}}));
        }
    }
    Ok(entities)
}
