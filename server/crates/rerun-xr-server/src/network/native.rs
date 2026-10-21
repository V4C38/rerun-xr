//! Bounded observed native packet cost, explicitly separate from physical network
//! measurements. Source PTS/timescale remain original integers, never UI wallclock.
use super::*;
use rerun_xr_ingest::video::VideoEntity;
pub fn allow(
    client: &mut ClientSession,
    hub: &mut StoreHub,
    source: &VideoEntity,
    entity: u32,
) -> Result<bool> {
    let Some(limit) = client.network.limit else {
        return Ok(true);
    };
    let cached = client
        .network
        .native_windows
        .get(&source.source_identity)
        .filter(|entry| {
            source.target_pts >= entry.from_pts && source.target_pts <= entry.until_pts
                || source.target_pts >= entry.requested_pts
                    && entry.observed_at.elapsed() < std::time::Duration::from_secs(1)
        })
        .cloned();
    let window = if let Some(window) = cached {
        window
    } else {
        let _scratch = reserve_scratch(client, hub, 8 * 1024 * 1024 + 65536)?;
        let batch = hub.video_seek(
            client.store.as_deref().context("No video source")?,
            &client.timeline,
            &source.path,
            client.time,
            32,
            8 * 1024 * 1024 - 4096,
        )?;
        ensure!(
            batch.source_identity == source.source_identity,
            "Network packet probe changed source identity"
        );
        let from = batch
            .samples
            .iter()
            .map(|s| s.pts)
            .min()
            .context("Empty native packet probe")?;
        let until = batch.samples.iter().map(|s| s.pts).max().unwrap();
        let mut bytes = 0u64;
        let mut largest = 0u64;
        for sample in &batch.samples {
            let n = (40 + sample.data.len()) as u64;
            let wire = n + (n.div_ceil(segments::CHUNK_BYTES as u64)) * 36;
            bytes = bytes
                .checked_add(wire)
                .context("Native packet cost overflow")?;
            largest = largest.max(wire);
        }
        let cost = if source.source_sample_count <= 1 {
            0
        } else {
            let span = i128::from(until) - i128::from(from);
            let observed = if span > 0 && batch.timescale > 0 {
                u64::try_from((i128::from(bytes) * i128::from(batch.timescale) + span - 1) / span)?
            } else {
                (largest as f64 * source.source_hz.max(client.min_rate)).ceil() as u64
            };
            observed
                .max((largest as f64 * source.source_hz.min(client.min_rate).max(0.)).ceil() as u64)
        };
        let window = state::NativeWindow {
            requested_pts: source.target_pts,
            from_pts: from,
            until_pts: until,
            bytes_per_second: cost,
            observed_at: std::time::Instant::now(),
            sample_count: batch.samples.len(),
        };
        if client.network.native_windows.len() >= 128 {
            let key = client
                .network
                .native_windows
                .keys()
                .next()
                .cloned()
                .unwrap();
            client.network.native_windows.remove(&key);
        }
        client
            .network
            .native_windows
            .insert(source.source_identity.clone(), window.clone());
        window
    };
    let others = client
        .network
        .native_costs
        .iter()
        .filter(|(id, _)| **id != entity)
        .try_fold(0u64, |n, (_, cost)| {
            n.checked_add(*cost)
                .context("Native stream aggregate overflow")
        })?;
    let control_reserve = u64::from(client.transform_cap) * 4096;
    let allowed = window
        .bytes_per_second
        .checked_add(others)
        .and_then(|n| n.checked_add(control_reserve))
        .is_some_and(|n| n < limit.0);
    if allowed {
        client
            .network
            .native_costs
            .insert(entity, window.bytes_per_second);
    } else {
        client.network.native_costs.remove(&entity);
    }
    Ok(allowed)
}
