use super::*;
use rerun_xr_protocol::splats::SplatTile;
fn hub(messages: Vec<re_log_msg::LogMsg>) -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for m in messages {
        hub.ingest(&m)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    Ok((hub, id))
}
#[test]
fn sdk_broadcast_all_poses_mixed_archetypes_and_affine_bounds() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("splats_allposes").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "splats",
        &a::Transform3D::from_translation_mat3x3(
            [10., 20., 30.],
            [[-1., 0., 0.], [0.25, 1., 0.], [0., 0., 2.]],
        ),
    )?;
    rec.log(
        "splats",
        &a::GaussianSplats3D::new([[1., 2., 3.], [2., 4., 5.]])
            .with_scales([[0.1, 0.2, 0.3]])
            .with_colors([[255, 32, 16, 128]])
            .with_quaternions([[0., 0., 0., 0.]]),
    )?;
    rec.log_static("splats", &a::Points3D::new([[0., 0., 0.]]))?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let mut options = GeometryOptions {
        canonical_meshes: true,
        mesh_paths: Some(BTreeSet::new()),
        primitive_paths: Some(BTreeSet::new()),
        ..Default::default()
    };
    let mut first = crate::pose_options::IDENTITY;
    first[9] = 2.;
    let mut second = first;
    second[9] = 12.;
    options.poses.insert("/splats".into(), vec![first, second]);
    let visible = BTreeSet::from(["/splats".into()]);
    let candidates = hub.splat_candidates_at(&id, "frame", 0, 5, 0, &visible, &options)?;
    assert_eq!(candidates.len(), 1);
    assert_eq!(candidates[0].source_count, 2);
    assert_eq!(candidates[0].copies, 2);
    assert!(!candidates[0].static_data);
    assert!(candidates[0].reason.is_none());
    let values = hub.splats_at(
        &id,
        "frame",
        0,
        5,
        0,
        &options,
        &BTreeMap::from([("/splats".into(), 2)]),
        None,
    )?;
    let e = &values[0];
    assert!(e.reason.is_none(), "{:?}", e.reason);
    assert_eq!(e.delivered_count, 2);
    assert_eq!(e.rendered_count, 4);
    assert_eq!(e.world_from_splats.len(), 2);
    let tile = SplatTile::decode(&e.tiles[0])?;
    assert_eq!(tile.splats[0].rgba, [255, 32, 16, 128]);
    assert!((tile.splats[0].scale[0] - 0.1).abs() < 1e-4);
    assert_eq!(tile.degree, 0);
    assert!((e.world_from_splats[0][12] - 8.).abs() < 1e-6);
    assert!((e.world_from_splats[1][12] + 2.).abs() < 1e-6);
    assert_eq!(e.bounds_min, [-3.5, 22., 36.]);
    assert_eq!(e.bounds_max, [8., 24., 40.]);
    Ok(())
}
#[test]
fn sdk_clear_reverse_hidden_queries_and_five_hz_grid() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("splat_lifetimes").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    for i in 0..=10 {
        rec.set_time(
            "capture",
            re_log_types::TimeCell::from_duration_nanos(i * 100_000_000),
        );
        rec.log("s", &a::GaussianSplats3D::new([[i as f32, 0., -2.]]))?;
    }
    rec.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(450_000_000),
    );
    rec.log("s", &a::Clear::flat())?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let options = GeometryOptions::default();
    let quotas = BTreeMap::from([("/s".into(), 1)]);
    let mut saved = None;
    for (time, expected) in [
        (300_000_000, Some(2.)),
        (470_000_000, None),
        (600_000_000, Some(6.)),
        (1_000_000_000, Some(10.)),
        (600_000_000, Some(6.)),
        (300_000_000, Some(2.)),
    ] {
        let entities = hub.splats_at(&id, "capture", time, 5, 0, &options, &quotas, None)?;
        if let Some(x) = expected {
            let e = &entities[0];
            assert!(e.reason.is_none(), "{:?}", e.reason);
            assert_eq!(SplatTile::decode(&e.tiles[0])?.splats[0].center[0], x);
            if time == 300_000_000 {
                if let Some(bytes) = &saved {
                    assert_eq!(&e.tiles, bytes);
                } else {
                    saved = Some(e.tiles.clone());
                }
            }
        } else {
            assert!(entities.is_empty());
        }
    }
    assert!(
        hub.splats_at(&id, "capture", 0, 5, 0, &options, &BTreeMap::new(), None)?
            .is_empty()
    );
    Ok(())
}
#[test]
#[ignore = "Requires original CC0 Steam Studio cactus-2m.ply and ordinary SDK cactus-2m.rrd"]
fn authentic_original_million_reduction_wire_samples_and_immutable_replay() -> Result<()> {
    use sha2::{Digest, Sha256};
    use std::io::{BufRead, Read, Seek, SeekFrom};
    let root = std::path::PathBuf::from(
        std::env::var_os("RERUN_XR_SPLAT_CORPUS")
            .context("Set external cactus corpus directory")?,
    );
    let provenance: serde_json::Value =
        serde_json::from_slice(&std::fs::read(root.join("cactus-2m.provenance.json"))?)?;
    assert_eq!(provenance["authentic"], true);
    assert_eq!(provenance["synthetic"], false);
    let mut file = std::fs::File::open(root.join("cactus-2m.rrd"))?;
    let mut hash = Sha256::new();
    let mut buffer = vec![0u8; 1024 * 1024];
    loop {
        let n = file.read(&mut buffer)?;
        if n == 0 {
            break;
        }
        hash.update(&buffer[..n]);
    }
    assert_eq!(format!("{:x}", hash.finalize()), provenance["rrd_sha256"]);
    let mut hub = crate::open_rrd(&root.join("cactus-2m.rrd"))?;
    let id = hub.catalog()[0].store_id.clone();
    let options = GeometryOptions::default();
    let visible = BTreeSet::from(["/cactus".into()]);
    let candidates = hub.splat_candidates_at(&id, "capture", 0, 5, 0, &visible, &options)?;
    assert_eq!(candidates.len(), 1);
    assert_eq!(candidates[0].source_count, 1_935_120);
    assert!(candidates[0].static_data);
    let quotas = BTreeMap::from([("/cactus".into(), 1_000_000)]);
    let first = hub
        .splats_at(&id, "capture", 0, 5, 0, &options, &quotas, None)?
        .remove(0);
    assert!(first.reason.is_none(), "{:?}", first.reason);
    assert_eq!(first.delivered_count, 1_000_000);
    assert_eq!(first.tiles.len(), 16);
    assert_eq!(
        first
            .source_indices
            .iter()
            .copied()
            .collect::<std::collections::HashSet<_>>()
            .len(),
        1_000_000
    );
    // Independently read original binary PLY fields at selected source indices.
    // Layout/property names are checked before interpreting the original bytes.
    let mut ply = std::io::BufReader::new(std::fs::File::open(root.join("cactus-2m.ply"))?);
    let mut properties = Vec::new();
    let mut header_bytes = 0u64;
    loop {
        let mut line = String::new();
        let n = ply.read_line(&mut line)?;
        ensure!(n > 0, "Truncated original PLY header");
        header_bytes += n as u64;
        if let Some(prop) = line.strip_prefix("property float ") {
            properties.push(prop.trim().to_string());
        }
        if line.trim() == "end_header" {
            break;
        }
    }
    assert_eq!(properties.len(), 59);
    assert_eq!(
        &properties[..6],
        ["x", "y", "z", "f_dc_0", "f_dc_1", "f_dc_2"]
    );
    let mut samples = Vec::new();
    let mut first_index = 0usize;
    for (tile_index, payload) in first.tiles.iter().enumerate() {
        let tile = SplatTile::decode(payload)?;
        for local in [0, tile.splats.len() / 2, tile.splats.len() - 1] {
            let source_index = first.source_indices[first_index + local];
            ply.seek(SeekFrom::Start(header_bytes + source_index as u64 * 59 * 4))?;
            let mut row = [0u8; 236];
            ply.read_exact(&mut row)?;
            let values: [f32; 59] = std::array::from_fn(|i| {
                f32::from_le_bytes(row[i * 4..i * 4 + 4].try_into().unwrap())
            });
            let splat = &tile.splats[local];
            for a in 0..3 {
                assert!((splat.center[a] - values[a]).abs() <= tile.quantization[a] * 0.501 + 1e-5);
                let scale = values[52 + a].exp();
                assert!((splat.scale[a] - scale).abs() <= scale.abs() * 0.001 + 1e-7);
            }
            let dc = 0.5 * (1. / std::f32::consts::PI).sqrt();
            for channel in 0..3 {
                let expected = ((0.5 + dc * values[3 + channel]).clamp(0., 1.) * 255. + 0.5) as u8;
                assert_eq!(splat.rgba[channel], expected);
            }
            let alpha = ((1. / (1. + (-values[51]).exp())).clamp(0., 1.) * 255. + 0.5) as u8;
            assert_eq!(splat.rgba[3], alpha);
            samples.push(serde_json::json!({"tile":tile_index,"local_index":local,"source_index":source_index,"original_position":&values[..3],"wire_position":splat.center,"wire_scale":splat.scale,"rgba":splat.rgba,"quantization":tile.quantization}));
        }
        first_index += tile.splats.len();
    }
    for t in [0, 1_000_000_000, 0] {
        let repeated = hub
            .splats_at(&id, "capture", t, 5, 0, &options, &quotas, None)?
            .remove(0);
        for (a, b) in first.tiles.iter().zip(&repeated.tiles) {
            assert!(std::sync::Arc::ptr_eq(a, b));
        }
    }
    if let Some(output) = std::env::var_os("RERUN_XR_SPLAT_PROOF") {
        std::fs::write(
            output,
            serde_json::to_vec_pretty(
                &serde_json::json!({"authentic":true,"synthetic":false,"source_count":1_935_120,"delivered_count":1_000_000,"tiles":16,"source_ply_sha256":provenance["source_ply_sha256"],"rrd_sha256":provenance["rrd_sha256"],"samples":samples,"reverse_repeated_queries":3}),
            )?,
        )?;
    }
    Ok(())
}
#[test]
fn sdk_singular_covariance_degree0_and_nonzero_sh_preserves_valid_pose_peers() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("splat_singular").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    let coefficients = c::SphericalHarmonics3Rgb(re_sdk_types::encodings::SphericalHarmonics3Rgb(
        [[half::f16::from_f32(0.1); 3]; 15],
    ));
    rec.log(
        "s",
        &a::GaussianSplats3D::new([[0., 0., 3.]])
            .with_scales([[-0.1, 0.2, 0.3]])
            .with_sh_coefficients([coefficients]),
    )?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let mut options = GeometryOptions {
        canonical_meshes: true,
        ..Default::default()
    };
    let mut flat = crate::pose_options::IDENTITY;
    flat[4] = 0.;
    options
        .poses
        .insert("/s".into(), vec![crate::pose_options::IDENTITY, flat]);
    let visible = BTreeSet::from(["/s".into()]);
    let quotas = BTreeMap::from([("/s".into(), 1)]);
    let candidates = hub.splat_candidates_at(&id, "frame", 0, 5, 0, &visible, &options)?;
    assert_eq!(candidates[0].copies, 2);
    let zero = hub
        .splats_at(&id, "frame", 0, 5, 0, &options, &quotas, None)?
        .remove(0);
    assert_eq!(zero.world_from_splats.len(), 2);
    assert!(zero.reason.is_none());
    assert!(SplatTile::decode(&zero.tiles[0])?.splats[0].scale[0] > 0.);
    let candidates = hub.splat_candidates_at(&id, "frame", 0, 5, 3, &visible, &options)?;
    assert_eq!(candidates[0].copies, 1);
    let sh = hub
        .splats_at(&id, "frame", 0, 5, 3, &options, &quotas, None)?
        .remove(0);
    assert_eq!(sh.world_from_splats.len(), 1);
    assert_eq!(sh.delivered_degree, 3);
    assert!(sh.reason.as_deref().is_some_and(|s| s.contains("Singular")));
    assert_eq!(sh.rendered_count, 1);
    Ok(())
}
