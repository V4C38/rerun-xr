//! Bounded post-import ROS lenses; the original upstream MCAP import remains authoritative.
use super::{
    RawRosMessage,
    markers::MarkerDecoder,
    tf::{TfBuffer, rigid},
};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, BTreeSet},
    io::Read,
    path::{Path, PathBuf},
};
#[derive(Clone, Debug, Serialize)]
pub struct ChannelReport {
    pub topic: String,
    pub schema: String,
    pub encoding: String,
    pub messages: usize,
    pub converted: usize,
    pub log_time_range: [i64; 2],
    pub message_rate_hz: f64,
    pub upstream_archetypes: Vec<String>,
    pub reason: Option<String>,
}
#[derive(Debug, Serialize)]
pub struct ImportReport {
    pub source: String,
    pub recording_id: String,
    pub channels: Vec<ChannelReport>,
    pub supplemental_calibration: Option<serde_json::Value>,
    pub scan_points: usize,
}
#[derive(Deserialize)]
struct Calibration {
    recording_sha256: String,
    transforms: Vec<StaticCalibration>,
}
#[derive(Deserialize)]
struct StaticCalibration {
    parent: String,
    child: String,
    translation_m: [f64; 3],
    rpy_rad: [f64; 3],
}
fn borrowed<'a>(message: &'a mcap::Message<'_>) -> Result<RawRosMessage<'a>> {
    let schema = message.channel.schema.as_deref();
    Ok(RawRosMessage {
        topic: &message.channel.topic,
        schema: schema.map(|s| s.name.as_str()).unwrap_or(""),
        schema_definition: schema
            .and_then(|s| std::str::from_utf8(&s.data).ok())
            .unwrap_or(""),
        log_time: message
            .log_time
            .try_into()
            .context("ROS log_time exceeds signed nanosecond clock")?,
        publish_time: message
            .publish_time
            .try_into()
            .context("ROS publish_time exceeds signed nanosecond clock")?,
        data: &message.data,
    })
}
fn bounded_read(path: &Path, max: usize) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    std::fs::File::open(path)?
        .take(max as u64 + 1)
        .read_to_end(&mut bytes)?;
    ensure!(
        bytes.len() <= max,
        "Source exceeds bounded custom ROS pass size"
    );
    Ok(bytes)
}
fn rotation_rpy([roll, pitch, yaw]: [f64; 3]) -> [f64; 4] {
    let (sr, cr) = (roll * 0.5).sin_cos();
    let (sp, cp) = (pitch * 0.5).sin_cos();
    let (sy, cy) = (yaw * 0.5).sin_cos();
    [
        sr * cp * cy - cr * sp * sy,
        cr * sp * cy + sr * cp * sy,
        cr * cp * sy - sr * sp * cy,
        cr * cp * cy + sr * sp * sy,
    ]
}
/// Supplements ROS channels in the existing imported StoreId, without changing original data.
pub fn supplement(
    hub: &mut StoreHub,
    source: &Path,
    resource_root: Option<PathBuf>,
) -> Result<ImportReport> {
    let bytes = bounded_read(source, 512 * 1024 * 1024)?;
    let store_id = hub
        .recordings()
        .find(|(id, _)| id.is_recording())
        .map(|(id, _)| id.clone())
        .context("MCAP importer created no recording")?;
    let mut upstream = BTreeMap::<String, BTreeSet<String>>::new();
    let mut explicit_axes = false;
    let (_, recording) = hub.recordings().find(|(id, _)| **id == store_id).unwrap();
    for chunk in recording.db.storage_engine().store().physical_chunks() {
        for descriptor in chunk.component_descriptors() {
            if let Some(archetype) = &descriptor.archetype {
                let archetype = archetype.to_string();
                if archetype == "rerun.archetypes.ViewCoordinates"
                    && chunk.entity_path() == &re_log_types::EntityPath::root()
                {
                    explicit_axes = true;
                }
                if archetype.starts_with("rerun.archetypes.")
                    && !matches!(
                        archetype.as_str(),
                        "rerun.archetypes.McapChannel" | "rerun.archetypes.McapSchema"
                    )
                {
                    upstream
                        .entry(chunk.entity_path().to_string())
                        .or_default()
                        .insert(archetype);
                }
            }
        }
    }
    let mut channels = BTreeMap::<(String, String, String), ChannelReport>::new();
    let mut transforms = TfBuffer::default();
    let mut markers = MarkerDecoder::new(resource_root);
    let mut count = 0usize;
    for message in mcap::MessageStream::new(&bytes)? {
        let message = message?;
        count += 1;
        ensure!(
            count <= 2_000_000,
            "Custom ROS pass exceeds two million messages"
        );
        let raw = borrowed(&message)?;
        let key = (
            raw.topic.to_owned(),
            raw.schema.to_owned(),
            message.channel.message_encoding.clone(),
        );
        ensure!(
            channels.contains_key(&key) || channels.len() < 1024,
            "Custom ROS channel inventory exceeds1024channels"
        );
        let channel = channels.entry(key).or_insert_with(|| ChannelReport {
            topic: raw.topic.to_owned(),
            schema: raw.schema.to_owned(),
            encoding: message.channel.message_encoding.clone(),
            messages: 0,
            converted: 0,
            log_time_range: [raw.log_time; 2],
            message_rate_hz: 0.0,
            upstream_archetypes: upstream
                .get(raw.topic)
                .map(|v| v.iter().cloned().collect())
                .unwrap_or_default(),
            reason: None,
        });
        channel.messages += 1;
        channel.log_time_range[0] = channel.log_time_range[0].min(raw.log_time);
        channel.log_time_range[1] = channel.log_time_range[1].max(raw.log_time);
        let duration =
            i128::from(channel.log_time_range[1]) - i128::from(channel.log_time_range[0]);
        channel.message_rate_hz = if duration > 0 {
            (channel.messages - 1) as f64 * 1e9 / duration as f64
        } else {
            0.0
        };
        if message.channel.message_encoding != "cdr" {
            continue;
        }
        let invalid_tf_before = transforms.invalid_edges();
        let invalid_marker_before = markers.invalid_events();
        let conversion = if matches!(raw.schema, "tf2_msgs/msg/TFMessage" | "tf2_msgs/TFMessage") {
            transforms.consume(&raw).map(|_| true)
        } else if matches!(
            raw.schema,
            "visualization_msgs/msg/Marker"
                | "visualization_msgs/Marker"
                | "visualization_msgs/msg/MarkerArray"
                | "visualization_msgs/MarkerArray"
        ) {
            markers.consume(&raw).map(|_| true)
        } else {
            Ok(false)
        };
        if transforms.invalid_edges() > invalid_tf_before {
            channel.reason = Some(format!(
                "{} invalid TF source pose(s) retained as unavailable tracking samples; valid sibling transforms preserved",
                transforms.invalid_edges()
            ));
        }
        if markers.invalid_events() > invalid_marker_before {
            channel.reason = Some(format!(
                "{} invalid Marker ADD event(s) retained as source diagnostics; valid siblings and DELETE/DELETEALL preserved",
                markers.invalid_events()
            ));
        }
        match conversion {
            Ok(true) => channel.converted += 1,
            Ok(false) => {}
            Err(error) => channel.reason = Some(format!("Custom ROS conversion failed: {error}")),
        }
    }
    let calibration_path = source.with_extension("author-calibration.json");
    let supplemental_calibration = if calibration_path.is_file() {
        let content = bounded_read(&calibration_path, 64 * 1024)?;
        let manifest: Calibration = serde_json::from_slice(&content)?;
        use sha2::{Digest, Sha256};
        let hash = format!("{:x}", Sha256::digest(&bytes));
        ensure!(
            hash == manifest.recording_sha256,
            "Supplemental calibration does not match original MCAP checksum"
        );
        ensure!(
            manifest.transforms.len() <= 64,
            "Supplemental calibration exceeds64edges"
        );
        for edge in manifest.transforms {
            transforms.supplement_static(
                &edge.parent,
                &edge.child,
                rigid(edge.translation_m, rotation_rpy(edge.rpy_rad))?,
            )?;
        }
        Some(serde_json::from_slice(&content)?)
    } else {
        None
    };
    let (rec, storage) = re_sdk::RecordingStreamBuilder::from_store_id(&store_id)
        .send_properties(false)
        .memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    let has_ros_geometry = channels.values().any(|channel| {
        channel.encoding == "cdr"
            && (channel.schema.contains("LaserScan")
                || channel.schema.starts_with("visualization_msgs/")
                || channel.schema.contains("TFMessage"))
    });
    if !explicit_axes && has_ros_geometry {
        rec.log_static("/", &re_sdk_types::archetypes::ViewCoordinates::FLU())?;
    }
    transforms.record(&rec)?;
    let mut scan_points = 0;
    for message in mcap::MessageStream::new(&bytes)? {
        let message = message?;
        let raw = borrowed(&message)?;
        if message.channel.message_encoding == "cdr"
            && matches!(
                raw.schema,
                "sensor_msgs/msg/LaserScan" | "sensor_msgs/LaserScan"
            )
        {
            let channel = channels
                .get_mut(&(
                    raw.topic.to_owned(),
                    raw.schema.to_owned(),
                    message.channel.message_encoding.clone(),
                ))
                .unwrap();
            match super::scan::record(&raw, &rec, &transforms) {
                Ok(points) => {
                    channel.converted += 1;
                    scan_points += points;
                }
                Err(error) => {
                    channel.reason = Some(format!("LaserScan conversion failed: {error}"))
                }
            }
        }
    }
    markers.finish(&rec, &transforms)?;
    for channel in channels.values_mut() {
        if channel.converted == 0
            && channel.upstream_archetypes.is_empty()
            && channel.reason.is_none()
        {
            channel.reason = Some(
                "No semantic lens for this source channel; original channel remains available"
                    .into(),
            );
        }
        if channel.reason.is_some() {
            let path = format!("ros_channels/{}", super::path_segment(&channel.topic));
            let text=serde_json::json!({"kind":"ros_channel_card","source":source.to_string_lossy(),"topic":channel.topic,"schema":channel.schema,"encoding":channel.encoding,"messages":channel.messages,"converted":channel.converted,"message_rate_hz":channel.message_rate_hz,"log_time_range":channel.log_time_range,"reason":channel.reason}).to_string();
            source_tag(
                &rec,
                &path,
                serde_json::json!({"source":"rerun-xr-lens","kind":"ros_channel_card","topic":channel.topic,"schema":channel.schema,"recording_source":source.to_string_lossy(),"message_rate_hz":channel.message_rate_hz}),
            )?;
            rec.log_static(
                path.as_str(),
                &re_sdk_types::archetypes::TextDocument::new(text)
                    .with_media_type("application/json"),
            )?;
        }
    }
    if let Some(provenance) = &supplemental_calibration {
        source_tag(
            &rec,
            "ros_channels/author_calibration",
            serde_json::json!({"source":"rerun-xr-lens","kind":"ros_author_calibration","recording_source":source.to_string_lossy(),"provenance":provenance}),
        )?;
        rec.log_static("ros_channels/author_calibration",&re_sdk_types::archetypes::TextDocument::new(serde_json::json!({"kind":"ros_author_calibration","reason":"Supplemental original author static calibration; not recorded TF","provenance":provenance}).to_string()).with_media_type("application/json"))?;
    }
    rec.flush_blocking()?;
    for message in storage.take() {
        if !matches!(message, re_log_msg::LogMsg::SetStoreInfo(..)) {
            hub.ingest(&message)?;
        }
    }
    Ok(ImportReport {
        source: source.to_string_lossy().into_owned(),
        recording_id: store_id.to_string(),
        channels: channels.into_values().collect(),
        supplemental_calibration,
        scan_points,
    })
}

fn source_tag(rec: &re_sdk::RecordingStream, path: &str, value: serde_json::Value) -> Result<()> {
    rec.log_static(
        path,
        &re_sdk_types::AnyValues::default().with_component::<re_sdk_types::components::Text>(
            super::SOURCE_COMPONENT,
            [value.to_string()],
        ),
    )?;
    Ok(())
}
