//! Candidate-only transformation. Original source rows and original frame bytes
//! are borrowed; results publish only after the ordinary scene transaction passes.
use super::{
    jpeg, point_bytes,
    policy::{self, Cloud, Limit, Resource},
    pose::Poses,
};
use anyhow::{Context, Result, ensure};
use rerun_xr_protocol::Header;
use serde_json::{Value, json};
use std::collections::BTreeMap;
#[derive(Clone, Debug)]
pub struct Report {
    pub forecast_bps: u64,
    pub protocol_bps: u64,
    pub native_bps: u64,
    pub cold_bytes: u64,
    pub jpeg_quality: Option<u8>,
    pub reduced_clouds: usize,
}
pub struct Adapted {
    pub parts: Vec<Value>,
    pub replacements: Vec<(u64, Vec<u8>)>,
    pub report: Report,
}
#[derive(Clone, Default)]
struct Demand {
    hz: f64,
    importance: f64,
    static_priority: bool,
    retained_jpeg: bool,
}
fn ids(part: &Value) -> impl Iterator<Item = u64> + '_ {
    part["blob_ids"]
        .as_array()
        .into_iter()
        .flatten()
        .chain(part["resource_blob_ids"].as_array().into_iter().flatten())
        .filter_map(Value::as_u64)
}
fn affine(value: &Value) -> Option<[f64; 12]> {
    let values = value.as_array()?;
    if values.len() != 12 {
        return None;
    }
    let mut out = [0.; 12];
    for (n, v) in out.iter_mut().zip(values) {
        *n = v.as_f64()?;
        if !n.is_finite() {
            return None;
        }
    }
    Some(out)
}
fn importance(part: &Value, frame: &[u8], poses: &Poses) -> f64 {
    if frame.len() < 72 || !frame.starts_with(b"PNTS") || !part["params"]["pose_blob_id"].is_null()
    {
        return 1.;
    }
    let vector = |at: usize| {
        std::array::from_fn(|i| {
            f32::from_le_bytes(frame[at + i * 4..at + i * 4 + 4].try_into().unwrap()) as f64
        })
    };
    if u32::from_le_bytes(frame[64..68].try_into().unwrap()) != 1 {
        return 1.;
    }
    let radius = f32::from_le_bytes(frame[68..72].try_into().unwrap()) as f64;
    let min = vector(24).map(|v| v - radius);
    let max = vector(36).map(|v| v + radius);
    poses.importance(
        part["view_id"].as_u64().unwrap_or(0) as u32,
        min,
        max,
        affine(&part["params"]["root_from_geometry"]),
    )
}
fn wire_bytes(bytes: usize) -> usize {
    bytes + bytes.div_ceil(super::segments::CHUNK_BYTES) * 36
}
// Source-native static rows can drive continuous decoded delivery (e.g. PCM).
// Deduplicate the logical stream across views/lookahead while retaining every
// current resource's cold-transfer cost. This is never a controllable rate cap.
fn delivery_streams(
    parts: &[Value],
    blobs: &crate::shared_blob::BlobMap,
) -> Result<(u64, std::collections::BTreeSet<u64>)> {
    let mut streams = BTreeMap::<String, u64>::new();
    let mut grouped = std::collections::BTreeSet::new();
    let mut count = 0usize;
    for part in parts {
        let value = &part["params"]["delivery_streams"];
        if value.is_null() {
            continue;
        }
        for stream in value
            .as_array()
            .context("Invalid source delivery streams")?
        {
            count += 1;
            ensure!(count <= 128, "Source delivery stream count exceeds bound");
            let identity = stream["identity"]
                .as_str()
                .context("Delivery stream identity missing")?;
            ensure!(
                !identity.is_empty() && identity.len() <= 512,
                "Delivery stream identity exceeds bound"
            );
            let frame_bytes = stream["frame_bytes"]
                .as_u64()
                .context("Invalid delivery stream frame size")?;
            ensure!(
                (40..=4 * 1024 * 1024).contains(&frame_bytes),
                "Delivery stream frame size exceeds bound"
            );
            let hz = stream["frames_per_second"]
                .as_f64()
                .context("Delivery stream cadence missing")?;
            ensure!(
                hz.is_finite() && (0.0..=1000.0).contains(&hz),
                "Invalid source delivery cadence"
            );
            let ids = stream["blob_ids"]
                .as_array()
                .context("Delivery stream resources missing")?;
            ensure!(
                !ids.is_empty() && ids.len() <= 64,
                "Delivery stream resource count exceeds bound"
            );
            for value in ids {
                let id = value
                    .as_u64()
                    .context("Invalid delivery stream resource ID")?;
                ensure!(
                    self::ids(part).any(|declared| declared == id),
                    "Undeclared delivery stream resource"
                );
                let frame = blobs.get(&id).context("Missing delivery stream resource")?;
                let h = Header::decode(frame)?;
                ensure!(
                    h.fourcc == *b"PCM "
                        && h.minor == 1
                        && h.flags == 0
                        && frame.len() as u64 <= frame_bytes
                        && frame.len() == 24 + h.payload_len as usize,
                    "Invalid PCM delivery stream frame"
                );
                grouped.insert(id);
            }
            let cost = (wire_bytes(frame_bytes as usize) as f64 * hz).ceil();
            ensure!(
                cost.is_finite() && cost <= u64::MAX as f64,
                "Source delivery cost overflow"
            );
            let previous = streams.entry(identity.to_owned()).or_default();
            *previous = (*previous).max(cost as u64);
        }
    }
    let fixed = streams
        .values()
        .try_fold(0u64, |sum, cost| sum.checked_add(*cost))
        .context("Source delivery cost overflow")?;
    Ok((fixed, grouped))
}
/// Borrow source bytes throughout planning. No partial mutation survives rejection.
/// Caller reserves >=16MiB codec scratch plus the sum of eligible replacement
/// bytes from its shared source arena before calling, and holds it through apply.
pub fn plan(
    parts: &[Value],
    blobs: &crate::shared_blob::BlobMap,
    limit: Limit,
    poses: &Poses,
    metadata_hz: u32,
    native_bps: u64,
    extra_metadata_bytes: usize,
) -> Result<Adapted> {
    ensure!(
        parts.len() <= 65536 && blobs.len() <= 65536 && metadata_hz <= 30,
        "Network scene inventory exceeds bound"
    );
    let (stream_bps, grouped) = delivery_streams(parts, blobs)?;
    let mut demand = BTreeMap::<u64, Demand>::new();
    for part in parts {
        let source = part["rate"]["source_hz"].as_f64().unwrap_or(0.);
        let delivered = part["rate"]["delivered_hz"].as_f64().unwrap_or(0.);
        ensure!(
            source.is_finite()
                && delivered.is_finite()
                && source >= 0.
                && (0. ..=1000.).contains(&delivered),
            "Invalid source delivery rate"
        );
        for id in ids(part) {
            let frame = blobs
                .get(&id)
                .context("Missing visible resource during bitrate admission")?;
            let h = Header::decode(frame)?;
            let hz = if h.fourcc == *b"POSE" {
                part["params"]["pose_delivery"]["delivered_hz"]
                    .as_f64()
                    .unwrap_or(delivered)
            } else {
                delivered
            };
            ensure!(
                hz.is_finite() && (0. ..=1000.).contains(&hz),
                "Invalid resource update rate"
            );
            let weight = importance(part, frame, poses);
            let d = demand.entry(id).or_default();
            d.hz = if grouped.contains(&id) {
                0.0
            } else {
                d.hz.max(hz)
            };
            d.importance = d.importance.max(weight);
            d.static_priority |= source == 0.;
            d.retained_jpeg |= part["params"]["network_delivery"].is_object();
        }
    }
    let meta_bytes = serde_json::to_vec(parts)?
        .len()
        .checked_add(extra_metadata_bytes)
        .and_then(|n| n.checked_add(4096))
        .and_then(|n| n.checked_add(parts.len().checked_mul(192)?))
        .context("Metadata network overflow")?;
    let protocol_bps = (wire_bytes(meta_bytes) as u64)
        .checked_mul(u64::from(metadata_hz))
        .context("Metadata rate overflow")?;
    let fixed = native_bps
        .checked_add(protocol_bps)
        .and_then(|n| n.checked_add(stream_bps))
        .context("Network fixed cost overflow")?;
    super::state::sufficient(
        fixed <= limit.0,
        "Bitrate cannot retain fixed PCM/native streams and scene/control metadata at current rates",
    )?;
    let mut replacements = BTreeMap::<u64, Vec<u8>>::new();
    let forecast = |changes: &BTreeMap<u64, Vec<u8>>| -> Result<policy::Forecast> {
        let resources = demand
            .iter()
            .map(|(id, d)| {
                let bytes = changes.get(id).unwrap_or(&blobs[id]);
                Resource {
                    id: *id,
                    bytes: wire_bytes(bytes.len()),
                    hz: d.hz,
                }
            })
            .collect::<Vec<_>>();
        policy::forecast(&resources).map_err(anyhow::Error::msg)
    };
    let mut value = forecast(&replacements)?;
    let mut quality = None;
    if value.bytes_per_second.saturating_add(fixed) > limit.0 {
        for tier in [85, 65, 45, 30] {
            let mut changed = false;
            for (id, d) in &demand {
                if d.hz == 0. || d.static_priority || d.retained_jpeg {
                    continue;
                }
                let original = &blobs[id];
                if let Some(candidate) = jpeg::recompress(original, tier)?
                    && replacements
                        .get(id)
                        .is_none_or(|old| candidate.len() < old.len())
                {
                    replacements.insert(*id, candidate);
                    changed = true;
                }
            }
            if changed {
                quality = Some(tier);
            }
            value = forecast(&replacements)?;
            if value.bytes_per_second.saturating_add(fixed) <= limit.0 {
                break;
            }
        }
    }
    let mut reduced = 0;
    if value.bytes_per_second.saturating_add(fixed) > limit.0 {
        let mut clouds = Vec::new();
        let mut immutable = 0u64;
        for (id, d) in &demand {
            let bytes = replacements.get(id).unwrap_or(&blobs[id]);
            if bytes.starts_with(b"PNTS") && !d.static_priority {
                let n = point_bytes::count(bytes)?;
                let per = if u32::from_le_bytes(bytes[64..68].try_into()?) & 4 != 0 {
                    16
                } else {
                    12
                };
                // Exact original position/color/radius stride. Fragment overhead is reserved
                // separately before filling, including all retained tile boundaries.
                clouds.push(Cloud {
                    key: *id,
                    count: n,
                    fixed_bytes: 72,
                    bytes_per_point: per,
                    hz: d.hz,
                    importance: d.importance.max(0.01),
                });
            } else {
                immutable = immutable
                    .checked_add((wire_bytes(bytes.len()) as f64 * d.hz).ceil() as u64)
                    .context("Network immutable cost overflow")?;
            }
        }
        let available = limit
            .0
            .checked_sub(fixed)
            .and_then(|n| n.checked_sub(immutable))
            .ok_or(super::state::AdmissionError(
                "Bitrate cannot retain immutable source resources",
            ))?;
        let quotas = policy::point_quotas(&clouds, available).map_err(|error| {
            if error.starts_with("Bitrate") {
                anyhow::Error::new(super::state::AdmissionError(
                    "Bitrate cannot retain every point source at the current source grid",
                ))
            } else {
                anyhow::Error::msg(error)
            }
        })?;
        for (cloud, quota) in clouds.iter().zip(quotas) {
            if quota < cloud.count {
                replacements.insert(cloud.key, point_bytes::subset(&blobs[&cloud.key], quota)?);
                reduced += 1;
            }
        }
        value = forecast(&replacements)?;
    }
    super::state::sufficient(
        value
            .bytes_per_second
            .checked_add(fixed)
            .is_some_and(|n| n <= limit.0),
        "Bitrate cannot preserve every source at its minimum representation; cap rejected transactionally",
    )?;
    let mapping = replacements
        .iter()
        .map(|(old, frame)| Ok((*old, Header::decode(frame)?.blob_id)))
        .collect::<Result<BTreeMap<_, _>>>()?;
    let mut output = parts.to_vec();
    for part in &mut output {
        let old_points = ids(part)
            .filter_map(|id| blobs.get(&id))
            .filter(|b| b.starts_with(b"PNTS"))
            .map(|b| point_bytes::count(b))
            .collect::<Result<Vec<_>>>()?
            .iter()
            .sum::<usize>();
        let new_points = ids(part)
            .filter_map(|id| {
                replacements
                    .get(&id)
                    .or_else(|| blobs.get(&id).map(|v| &**v))
            })
            .filter(|b| b.starts_with(b"PNTS"))
            .map(|b| point_bytes::count(b))
            .collect::<Result<Vec<_>>>()?
            .iter()
            .sum::<usize>();
        let changed = ids(part).any(|id| mapping.contains_key(&id));
        remap(part, &mapping, 0)?;
        if changed {
            part["params"]["network_delivery"] = json!({"reason":"Network bitrate cap","jpeg_quality":quality,"original_encoded_points":old_points,"delivered_encoded_points":new_points});
            if old_points > 0
                && let Some(count) = part["density"]["delivered"].as_u64()
            {
                part["density"]["delivered"] =
                    json!(count as u128 * new_points as u128 / old_points as u128);
            }
        }
    }
    Ok(Adapted {
        parts: output,
        replacements: replacements.into_iter().collect(),
        report: Report {
            forecast_bps: value.bytes_per_second + fixed,
            protocol_bps,
            native_bps,
            cold_bytes: value.cold_bytes,
            jpeg_quality: quality,
            reduced_clouds: reduced,
        },
    })
}
fn remap(value: &mut Value, mapping: &BTreeMap<u64, u64>, depth: usize) -> Result<()> {
    ensure!(depth <= 64, "Network presentation nesting exceeds bound");
    match value {
        Value::Object(object) => {
            for (key, value) in object {
                if ["document", "provenance", "source", "entity_settings"].contains(&key.as_str()) {
                    continue;
                }
                if key == "blob_id" || key.ends_with("_blob_id") {
                    if let Some(new) = value.as_u64().and_then(|id| mapping.get(&id)) {
                        *value = json!(*new);
                    }
                } else if key == "blob_ids" || key.ends_with("_blob_ids") {
                    if let Some(ids) = value.as_array_mut() {
                        for id in ids {
                            if let Some(new) = id.as_u64().and_then(|id| mapping.get(&id)) {
                                *id = json!(*new);
                            }
                        }
                    }
                } else {
                    remap(value, mapping, depth + 1)?;
                }
            }
        }
        Value::Array(array) => {
            for item in array {
                remap(item, mapping, depth + 1)?;
            }
        }
        _ => {}
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_protocol::{Point, PointTile, blob_id};
    fn points(n: usize, source: f64, entity: u32, offset: f32) -> (Value, (u64, Vec<u8>)) {
        let values = (0..n)
            .map(|i| Point {
                position: [offset + i as f32 / 5., 1., 2.],
                rgba: [1, 2, 3, 255],
            })
            .collect::<Vec<_>>();
        let p = PointTile::encode(&values, 0.01).unwrap();
        let id = blob_id(*b"PNTS", &p);
        let f = Header {
            fourcc: *b"PNTS",
            minor: 0,
            flags: 0,
            blob_id: id,
            entity_idx: entity,
            payload_len: p.len() as u32,
        }
        .encode(&p)
        .unwrap();
        (
            json!({"view_id":0,"entity_idx":entity,"kind":"points","blob_ids":[id],"resource_blob_ids":[],"params":{"entity_path":format!("/source/{entity}"),"source_row_id":"original-row","provenance":{"blob_id":id}},"rate":{"source_hz":source,"delivered_hz":if source==0.{0.}else{10.}},"density":{"delivered":n,"source":n}}),
            (id, f),
        )
    }
    fn image() -> (Value, (u64, Vec<u8>)) {
        use image::ImageEncoder;
        let pixels = (0..128 * 128 * 3)
            .map(|i| ((i * 37 + i / 7) % 256) as u8)
            .collect::<Vec<_>>();
        let mut jpeg = Vec::new();
        image::codecs::jpeg::JpegEncoder::new_with_quality(&mut jpeg, 95)
            .write_image(&pixels, 128, 128, image::ExtendedColorType::Rgb8)
            .unwrap();
        let p = rerun_xr_protocol::images::ImageTile {
            width: 128,
            height: 128,
            format: 1,
            body: jpeg,
        }
        .encode()
        .unwrap();
        let id = blob_id(*b"IMG ", &p);
        let f = Header {
            fourcc: *b"IMG ",
            minor: 0,
            flags: 0,
            blob_id: id,
            entity_idx: 3,
            payload_len: p.len() as u32,
        }
        .encode(&p)
        .unwrap();
        (
            json!({"view_id":1,"entity_idx":3,"kind":"image","blob_ids":[id],"resource_blob_ids":[],"params":{"entity_path":"/camera"},"rate":{"source_hz":30.,"delivered_hz":10.}}),
            (id, f),
        )
    }
    fn pcm_parts() -> (Vec<Value>, crate::shared_blob::BlobMap) {
        let mut blobs = crate::shared_blob::BlobMap::new();
        let mut ids = Vec::new();
        for t in [
            1_700_000_000_000_000_001,
            1_700_000_001_000_000_001,
            1_700_000_002_000_000_001,
        ] {
            let payload = rerun_xr_protocol::audio::PcmTile {
                channels: 2,
                t_start: t,
                samples: vec![0; 96_000],
            }
            .encode()
            .unwrap();
            let id = blob_id(*b"PCM ", &payload);
            let frame = Header {
                fourcc: *b"PCM ",
                minor: 1,
                flags: 0,
                blob_id: id,
                entity_idx: 1,
                payload_len: payload.len() as u32,
            }
            .encode(&payload)
            .unwrap();
            assert_eq!(frame.len(), 192_040);
            blobs.insert(id, frame);
            ids.push(id);
        }
        let parts = [1,2].into_iter().map(|view|json!({"view_id":view,"entity_idx":1,"kind":"audio","blob_ids":ids,"params":{"delivery_streams":[{"identity":"same-original-source-and-start","frame_bytes":192040,"frames_per_second":1.0,"blob_ids":ids}]},"rate":{"source_hz":0.0,"delivered_hz":0.0}})).collect();
        (parts, blobs)
    }
    #[test]
    fn pcm_static_source_continuous_delivery_is_one_fixed_stream_with_shared_lookahead() {
        let (parts, blobs) = pcm_parts();
        let out = plan(
            &parts,
            &blobs,
            Limit::mbps(2.0).unwrap(),
            &Poses::default(),
            0,
            0,
            0,
        )
        .unwrap();
        assert_eq!(out.report.forecast_bps, 192_472);
        assert_eq!(out.report.cold_bytes, 3 * 192_472);
        assert_eq!(out.parts, parts);
        assert!(out.replacements.is_empty());
        let original = blobs.clone();
        assert!(
            plan(
                &parts,
                &blobs,
                Limit::mbps(1.0).unwrap(),
                &Poses::default(),
                0,
                0,
                0
            )
            .is_err()
        );
        assert_eq!(blobs, original);
        let mut paused = parts.clone();
        for part in &mut paused {
            part["params"]["delivery_streams"][0]["frames_per_second"] = json!(0.0);
        }
        let idle = plan(
            &paused,
            &blobs,
            Limit::mbps(1.0).unwrap(),
            &Poses::default(),
            0,
            0,
            0,
        )
        .unwrap();
        assert_eq!(idle.report.forecast_bps, 0);
        assert_eq!(idle.report.cold_bytes, out.report.cold_bytes);
    }
    #[test]
    fn malformed_source_delivery_metadata_never_weakens_pcm_admission() {
        let (parts, blobs) = pcm_parts();
        for (field, value) in [
            ("frame_bytes", json!(192039)),
            ("frames_per_second", json!(-1.0)),
            ("frames_per_second", json!(null)),
            ("identity", json!("x".repeat(513))),
            ("blob_ids", json!([123])),
        ] {
            let mut invalid = parts.clone();
            invalid[0]["params"]["delivery_streams"][0][field] = value;
            assert!(
                plan(
                    &invalid,
                    &blobs,
                    Limit::mbps(2.0).unwrap(),
                    &Poses::default(),
                    0,
                    0,
                    0
                )
                .is_err()
            );
        }
    }
    #[test]
    fn jpeg_first_and_no_input_mutation() {
        let (p, points) = points(100, 30., 1, 0.);
        let (i, image) = image();
        let parts = vec![p, i];
        let blobs = crate::shared_blob::BlobMap::from([points, image]);
        let before = serde_json::to_vec(&parts).unwrap();
        let original = blobs.clone();
        let out = plan(
            &parts,
            &blobs,
            Limit::mbps(1.).unwrap(),
            &Poses::default(),
            0,
            0,
            0,
        )
        .unwrap();
        assert!(out.report.jpeg_quality.is_some());
        assert_eq!(out.report.reduced_clouds, 0);
        assert_eq!(out.parts[0]["blob_ids"], parts[0]["blob_ids"]);
        assert!(out.report.forecast_bps <= 125_000);
        assert_eq!(serde_json::to_vec(&parts).unwrap(), before);
        assert_eq!(blobs, original);
        assert_ne!(out.parts[1]["blob_ids"], parts[1]["blob_ids"]);
    }
    #[test]
    fn dynamic_density_static_priority_and_transactional_failure() {
        let (a, static_frame) = points(10000, 0., 1, 1000.);
        let (b, dynamic) = points(10000, 30., 2, 0.);
        let parts = vec![a, b];
        let blobs = crate::shared_blob::BlobMap::from([static_frame, dynamic]);
        let out = plan(
            &parts,
            &blobs,
            Limit::mbps(1.).unwrap(),
            &Poses::default(),
            0,
            0,
            0,
        )
        .unwrap();
        assert_eq!(out.report.reduced_clouds, 1);
        assert_eq!(out.parts[0], parts[0]);
        assert!(
            out.parts[1]["density"]["delivered"].as_u64().unwrap() > 0
                && out.parts[1]["density"]["delivered"].as_u64().unwrap() < 10000
        );
        assert_eq!(
            out.parts[1]["params"]["provenance"],
            parts[1]["params"]["provenance"]
        );
        assert_eq!(out.parts[1]["params"]["source_row_id"], "original-row");
        let before = serde_json::to_vec(&parts).unwrap();
        assert!(
            plan(
                &parts,
                &blobs,
                Limit::mbps(1.).unwrap(),
                &Poses::default(),
                30,
                125_000,
                0,
            )
            .is_err()
        );
        assert_eq!(serde_json::to_vec(&parts).unwrap(), before);
    }
}
