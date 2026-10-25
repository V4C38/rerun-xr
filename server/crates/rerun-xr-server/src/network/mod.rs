//! Negotiated network budgets. All source extraction still uses the ordinary
//! deterministic caps and candidate scene transaction.
use super::*;
use std::collections::BTreeMap;
pub mod adaptation;
mod arena;
mod compression;
pub mod jpeg;
mod native;
pub mod point_bytes;
pub mod policy;
pub mod pose;
pub mod segments;
pub mod state;
pub mod transport;
pub use arena::{Account, WorkingArena};
pub type State = state::State<Account>;
fn rates(client: &ClientSession) -> BTreeMap<String, u32> {
    BTreeMap::from([
        ("points".into(), client.cap),
        ("images".into(), client.image_cap),
        ("depth".into(), client.depth_cap),
        ("meshes".into(), client.mesh_cap),
        ("splats".into(), client.splat.cap),
        ("volumes".into(), client.volume.cap),
        ("graphs".into(), client.graph.cap),
        ("geo".into(), client.geo.cap),
        ("transforms".into(), client.transform_cap),
        ("video_transcoded".into(), client.video_transcoded_cap),
    ])
}
fn apply_rates(client: &mut ClientSession, values: &BTreeMap<String, u32>) {
    for (name, value) in values {
        match name.as_str() {
            "points" => client.cap = *value,
            "images" => client.image_cap = *value,
            "depth" => client.depth_cap = *value,
            "meshes" => client.mesh_cap = *value,
            "splats" => client.splat.cap = *value,
            "volumes" => client.volume.cap = *value,
            "graphs" => client.graph.cap = *value,
            "geo" => client.geo.cap = *value,
            "transforms" => client.transform_cap = *value,
            "video_transcoded" => client.video_transcoded_cap = *value,
            _ => {}
        }
    }
}
pub fn updated_budget(
    client: &ClientSession,
    rates_value: Option<&Value>,
    budgets: Option<&Value>,
) -> Result<State> {
    let mut next = client.network.clone();
    next.budget(budgets, rates_value, &rates(client))?;
    Ok(next)
}
/// Called instead of the ordinary scene entry. Failed attempts stay private;
/// retry source errors only if they are explicitly typed network admission errors.
pub fn scene(client: &mut ClientSession, hub: &mut StoreHub) -> Result<Vec<Value>> {
    if client.network.limit.is_none() {
        if !client.network.paged_sampling && !client.network.desired_rates.is_empty() {
            let desired = client.network.desired_rates.clone();
            apply_rates(client, &desired);
        }
        client.network.report = None;
        return client.scene_unmetered(hub);
    }
    let full = client.extraction_scope.is_none() && !client.network.paged_sampling;
    let mut caps = if full && !client.network.desired_rates.is_empty() {
        client.network.desired_rates.clone()
    } else {
        rates(client)
    };
    for step in 0..7 {
        let mut candidate = client.clone();
        apply_rates(&mut candidate, &caps);
        if !candidate.network.paged_sampling {
            candidate.network.reductions = step;
        }
        match candidate.scene_unmetered(hub) {
            Ok(frames) => {
                *client = candidate;
                return Ok(frames);
            }
            Err(error) => {
                if !full
                    || error.downcast_ref::<state::AdmissionError>().is_none()
                    || !State::reduce(&mut caps, client.min_rate)
                {
                    return Err(error);
                }
            }
        }
    }
    bail!(state::AdmissionError(
        "Bitrate cannot preserve source presence and minimum rates"
    ))
}
fn metadata_charge(value: &Value, depth: usize) -> Result<usize> {
    ensure!(depth <= 64, "Network metadata nesting limit");
    let mut bytes = 64usize;
    match value {
        Value::String(s) => {
            bytes = bytes
                .checked_add(s.len())
                .context("Network metadata overflow")?
        }
        Value::Array(a) => {
            bytes = bytes
                .checked_add(
                    a.len()
                        .checked_mul(32)
                        .context("Network metadata overflow")?,
                )
                .context("Network metadata overflow")?;
            for v in a {
                bytes = bytes
                    .checked_add(metadata_charge(v, depth + 1)?)
                    .context("Network metadata overflow")?;
                ensure!(bytes <= 32 * 1024 * 1024, "Network metadata working limit");
            }
        }
        Value::Object(m) => {
            for (k, v) in m {
                let child = metadata_charge(v, depth + 1)?;
                bytes = bytes
                    .checked_add(256 + k.len())
                    .and_then(|n| n.checked_add(child))
                    .context("Network metadata working limit")?;
                ensure!(bytes <= 32 * 1024 * 1024, "Network metadata working limit");
            }
        }
        _ => {}
    }
    Ok(bytes)
}
/// A paged retry must compile a fresh exact source plan. Never resample inside
/// an already admitted snapshot: its lower-rate predecessor may be absent.
pub fn paged_retry_allowed(client: &ClientSession, error: &anyhow::Error) -> bool {
    client.network.negotiated
        && client.network.limit.is_some()
        && client.network.reductions < 6
        && client.extraction_scope.is_none()
        && error.downcast_ref::<state::AdmissionError>().is_some()
}
pub fn reduce_paged(client: &mut ClientSession) -> bool {
    let mut caps = rates(client);
    if !State::reduce(&mut caps, client.min_rate) {
        return false;
    }
    apply_rates(client, &caps);
    client.network.reductions += 1;
    true
}
pub fn prepare(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    parts: &mut scene_parts::SceneParts,
    blobs: &mut crate::shared_blob::BlobMap,
    decimated: &mut Vec<u32>,
    extra_metadata_bytes: usize,
) -> Result<()> {
    let Some(limit) = client.network.limit else {
        return Ok(());
    };
    // Bound metadata before either owned clone in the adaptation transaction.
    // The fixed reservation includes two 32MiB metadata copies plus codec,
    // demand-map and annotation overhead. Immutable source bytes stay borrowed.
    let mut metadata_heap = 0usize;
    for value in parts.iter_values() {
        metadata_heap = metadata_heap
            .checked_add(metadata_charge(value, 0)?)
            .context("Network metadata size overflow")?;
        ensure!(
            metadata_heap <= 32 * 1024 * 1024,
            "Network metadata working limit; current presentation retained"
        );
    }
    let eligible = blobs
        .values()
        .filter(|b| b.starts_with(b"PNTS") || b.starts_with(b"IMG ") && b.get(28) == Some(&1))
        .try_fold(96usize * 1024 * 1024, |n, b| {
            n.checked_add(b.len())
                .context("Network conversion reservation overflow")
        })?;
    let _scratch = if let Some(arena) = &client.network.working {
        let retained =
            crate::paging_session::retained_application_bytes_with_blobs(client, hub, blobs)?;
        client
            .network
            .account
            .as_ref()
            .context("Network account not initialized")?
            .reserve_conversion(arena, eligible, retained)?
    } else {
        reserve_scratch(client, hub, eligible)?
    };
    let raw = parts.values();
    let metadata_hz = if client.follow_live
        || client
            .playback
            .as_ref()
            .is_some_and(|clock| clock.playing())
    {
        30
    } else {
        raw.iter()
            .filter_map(|part| part["rate"]["delivered_hz"].as_f64())
            .filter(|hz| hz.is_finite() && *hz >= 0.)
            .fold(0f64, f64::max)
            .ceil()
            .min(30.) as u32
    };
    let native_bps = client
        .network
        .native_costs
        .values()
        .try_fold(0u64, |n, v| {
            n.checked_add(*v).context("Native forecast overflow")
        })?;
    let result = adaptation::plan(
        &raw,
        blobs,
        limit,
        &client.network.poses,
        metadata_hz,
        native_bps,
        extra_metadata_bytes,
    )?;
    for (_, frame) in result.replacements {
        let h = Header::decode(&frame)?;
        blobs.insert(h.blob_id, frame);
    }
    for part in &result.parts {
        if part["params"].get("network_delivery").is_some()
            && let Some(id) = part["entity_idx"].as_u64()
        {
            decimated.push(id as u32);
        }
    }
    *parts = scene_parts::SceneParts::default().prepare(result.parts, None)?;
    parts.retain_resources(blobs, &client.blobs)?;
    client.network.report = Some(result.report);
    Ok(())
}
pub fn allow_native(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    source: &rerun_xr_ingest::video::VideoEntity,
    entity: u32,
) -> Result<bool> {
    native::allow(client, hub, source, entity)
}

pub fn configure(socket: &transport::WebSocket, client: &ClientSession) {
    if client.network.negotiated && (client.network.limit.is_some() || socket.network_enabled()) {
        socket.configure(
            client.network.limit.unwrap_or(policy::Limit(0)),
            client.network.admission.clone(),
        );
    }
}
pub fn summary(client: &ClientSession) -> Value {
    let report = client.network.report.as_ref();
    json!({"request_id":client.network.request_id,"enabled":client.network.limit.is_some(),"max_bitrate_mbps":client.network.limit.map(|limit|limit.0 as f64*8./1_000_000.),"forecast_bps":report.map(|r|r.forecast_bps*8),"protocol_bps":report.map(|r|r.protocol_bps*8),"native_bps":report.map(|r|r.native_bps*8),"cold_bytes":report.map(|r|r.cold_bytes),"jpeg_quality":report.and_then(|r|r.jpeg_quality),"reduced_clouds":report.map_or(0,|r|r.reduced_clouds),"rate_reduction_steps":client.network.reductions,"desired_rates":client.network.desired_rates,"effective_rates":rates(client),"native_probe_samples":client.network.native_windows.values().map(|w|w.sample_count).sum::<usize>(),"model":"conservative encoded unique-resource forecast; original source rate grids","reason":if client.network.reductions>0||report.is_some_and(|r|r.jpeg_quality.is_some()||r.reduced_clouds>0){Some("Network cap reduced delivery; source recording unchanged")}else{None}})
}

pub fn reserve_scratch(
    client: &ClientSession,
    hub: &mut StoreHub,
    bytes: usize,
) -> Result<transport::Lease> {
    if let Some(arena) = &client.network.working {
        let retained = crate::paging_session::retained_application_bytes(client, hub)?;
        return client
            .network
            .account
            .as_ref()
            .context("Network account not initialized")?
            .reserve_conversion(arena, bytes, retained);
    }
    client
        .network
        .account
        .as_ref()
        .context("Network account not initialized")?
        .reserve_with_hub(hub, bytes)
}

#[derive(serde::Deserialize)]
#[serde(deny_unknown_fields)]
pub struct BudgetRequest {
    pub request_id: u64,
    pub max_bitrate_mbps: Value,
}
pub fn budget(client: &mut ClientSession, request: BudgetRequest) -> Result<Value> {
    ensure!(
        client.network.negotiated,
        "Network budgets were not negotiated"
    );
    ensure!(
        request.request_id > client.network.request_id.unwrap_or(0),
        "Network request IDs must increase"
    );
    client.budget(
        None,
        Some(json!({"max_bitrate_mbps":request.max_bitrate_mbps})),
    )?;
    let desired = client.network.desired_rates.clone();
    apply_rates(client, &desired);
    client.network.request_id = Some(request.request_id);
    Ok(json!({"type":"network_budget_ack","request_id":request.request_id}))
}

/// Before publication, evict only unloaned historical pages until at least one
/// complete current wire resource can enter its bounded network queue. This
/// prevents a paused source with a full local cache from deferring forever.
pub fn delivery_headroom(client: &ClientSession) -> Result<u64> {
    if !client.network.negotiated {
        return Ok(0);
    }
    let largest = client
        .scene_parts
        .required_resources()?
        .iter()
        .filter_map(|id| client.blobs.get(id))
        .map(|bytes| bytes.len())
        .max()
        .unwrap_or(0);
    Ok(u64::try_from(largest)?
        .checked_mul(2)
        .and_then(|n| {
            n.checked_add(rerun_xr_protocol::compression::CONTEXT_BOUND as u64 + 65536 + 256)
        })
        .context("Network delivery headroom overflow")?
        .max(16 * 1024 * 1024))
}

#[cfg(test)]
mod product_tests;

#[cfg(test)]
mod compression_tests;
