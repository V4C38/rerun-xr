use super::*;
use re_sdk_types::encodings::TensorData;
fn tensor(dimensions: [u64; 3], values: &[u16]) -> TensorData {
    TensorData::new(
        dimensions.into_iter().rev().collect::<Vec<_>>(),
        TensorBuffer::F16(
            values
                .iter()
                .map(|v| half::f16::from_bits(*v))
                .collect::<Vec<_>>()
                .into(),
        ),
    )
}
fn hub(messages: Vec<re_log_msg::LogMsg>) -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for message in messages {
        hub.ingest(&message)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    Ok((hub, id))
}
fn paths(names: &[&str]) -> BTreeSet<String> {
    names.iter().map(|s| s.to_string()).collect()
}
#[test]
fn sdk_first_pose_local_calibration_anisotropic_extent_cache_and_category_selection() -> Result<()>
{
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("volume_affine").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "good",
        &a::Transform3D::from_translation_mat3x3(
            [10., 20., 30.],
            [[-1., 0., 0.], [0.25, 1., 0.], [0., 0., 2.]],
        ),
    )?;
    rec.set_time_sequence("frame", 0);
    let q = std::f32::consts::FRAC_1_SQRT_2;
    rec.log(
        "good",
        &a::Volume3D::new(tensor([2, 3, 4], &[0x3800; 24]))
            .with_voxel_size([0.1, 0.2, 0.3])
            .with_translation([1., 2., 3.])
            .with_quaternion([0., 0., q, q]),
    )?;
    // Compatible archetypes on this source must never turn the volume into an unsupported card.
    rec.log_static("good", &a::Points3D::new([[0., 0., 0.]]))?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let mut options = crate::pose_options::GeometryOptions {
        canonical_meshes: true,
        mesh_paths: Some(BTreeSet::new()),
        primitive_paths: Some(BTreeSet::new()),
        ..Default::default()
    };
    let mut first = crate::pose_options::IDENTITY;
    first[9] = 2.;
    let mut second = first;
    second[9] = 100.;
    options.poses.insert("/good".into(), vec![first, second]);
    let candidates = hub.volume_candidates_at(&id, "frame", 0, 2, &paths(&["/good"]), &options)?;
    assert_eq!(candidates.len(), 1);
    assert!(
        candidates[0].candidate.is_some(),
        "{:?}",
        candidates[0].reason
    );
    assert!(
        !candidates[0].candidate.as_ref().unwrap().static_data,
        "single temporal row is not static data"
    );
    let quotas = BTreeMap::from([("/good".to_string(), [1, 2, 2])]);
    let entities = hub.volumes_at(
        &id, "frame", 0, 2, 16_777_216, 2048, FORMAT_F16, &options, &quotas,
    )?;
    let entity = &entities[0];
    let tile = entity
        .tile
        .as_ref()
        .unwrap_or_else(|| panic!("{:?}", entity.reason));
    assert_eq!(tile.dimensions, [1, 2, 2]);
    assert_eq!(tile.colormap, 5);
    assert_eq!(tile.gamma, 1.);
    assert_eq!(tile.optical_density, 1.);
    assert_eq!(tile.value_range, [0., 1.]);
    assert_eq!(tile.values, [0x3800; 4]);
    for (actual, expected) in tile.voxel_size.into_iter().zip([0.2, 0.3, 0.6]) {
        assert!((actual - expected).abs() < 1e-6);
    }
    let expected = [
        0.05, 0.2, 0., 0., 0.6, 0., 0., 0., 0., 0., 2.4, 0., 7.5, 22., 36., 1.,
    ];
    for (actual, expected) in entity.world_from_volume.into_iter().zip(expected) {
        assert!((actual - expected).abs() < 1e-5, "{actual} != {expected}");
    }
    assert!(entity.reason.as_ref().unwrap().contains("density reduced"));
    let repeated = hub.volumes_at(
        &id, "frame", 0, 2, 16_777_216, 2048, FORMAT_F16, &options, &quotas,
    )?;
    assert!(Arc::ptr_eq(tile, repeated[0].tile.as_ref().unwrap()));
    Ok(())
}
#[test]
fn sdk_temporal_two_hz_clears_reverse_and_repeated_queries() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("volume_clears").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    for frame in 0..=10 {
        rec.set_time(
            "capture",
            re_log_types::TimeCell::from_duration_nanos(frame * 100_000_000),
        );
        rec.log(
            "dynamic",
            &a::Volume3D::new(tensor(
                [1; 3],
                &[half::f16::from_f32(frame as f32).to_bits()],
            ))
            .with_value_range([0., 10.]),
        )?;
    }
    rec.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(450_000_000),
    );
    rec.log("dynamic", &a::Clear::flat())?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let options = crate::pose_options::GeometryOptions::default();
    let quotas = BTreeMap::from([("/dynamic".to_string(), [1; 3])]);
    let mut previous = None;
    for (time, expected) in [
        (300_000_000, Some(0.)),
        (470_000_000, None),
        (600_000_000, Some(5.)),
        (1_000_000_000, Some(10.)),
        (600_000_000, Some(5.)),
        (600_000_000, Some(5.)),
        (300_000_000, Some(0.)),
    ] {
        let entities = hub.volumes_at(
            &id, "capture", time, 2, 16_777_216, 2048, FORMAT_F16, &options, &quotas,
        )?;
        match expected {
            None => assert!(entities.is_empty(), "Clear lifetime leaked old volume"),
            Some(value) => {
                assert_eq!(entities.len(), 1);
                let entity = &entities[0];
                let tile = entity
                    .tile
                    .as_ref()
                    .unwrap_or_else(|| panic!("{:?}", entity.reason));
                assert_eq!(half::f16::from_bits(tile.values[0]).to_f32(), value);
                assert_eq!(entity.source_hz, 10.);
                assert_eq!(entity.delivered_hz, 2.);
                if time == 600_000_000 {
                    if let Some(previous) = &previous {
                        assert!(Arc::ptr_eq(previous, tile));
                    }
                    previous = Some(Arc::clone(tile));
                }
            }
        }
    }
    assert!(
        hub.volume_candidates_at(&id, "capture", 600_000_000, 2, &BTreeSet::new(), &options)?
            .is_empty(),
        "hidden source extraction ran"
    );
    Ok(())
}
#[test]
fn sdk_invalid_dtype_rank_style_and_singular_volume_are_diagnostics_before_budget() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("volume_invalid").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "float32",
        &a::Volume3D::new(TensorData::new(
            vec![1, 1, 1],
            TensorBuffer::F32(vec![0.5].into()),
        )),
    )?;
    rec.log(
        "rank4",
        &a::Volume3D::new(TensorData::new(
            vec![1, 1, 1, 1],
            TensorBuffer::F16(vec![half::f16::from_f32(0.5)].into()),
        )),
    )?;
    rec.log(
        "gamma",
        &a::Volume3D::new(tensor([1; 3], &[0x3800])).with_gamma(0.),
    )?;
    rec.log(
        "range",
        &a::Volume3D::new(tensor([1; 3], &[0x3800])).with_value_range([f64::MAX / 2., f64::MAX]),
    )?;
    rec.log_static("singular", &a::Transform3D::from_scale([0., 1., 1.]))?;
    rec.log("singular", &a::Volume3D::new(tensor([1; 3], &[0x3800])))?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let names = paths(&["/float32", "/rank4", "/gamma", "/range", "/singular"]);
    let candidates = hub.volume_candidates_at(&id, "frame", 0, 2, &names, &Default::default())?;
    assert_eq!(candidates.len(), 5);
    for c in candidates {
        assert!(
            c.candidate.is_none() && c.reason.is_some(),
            "{} malformed volume admitted",
            c.path
        );
    }
    Ok(())
}

#[test]
#[ignore = "Requires authentic CC0 OpenNeuro MRI corpus and ordinary SDK-exported volumes.rrd"]
fn authentic_mri_static_and_four_dimensional_original_samples_calibration_reverse_and_cache()
-> Result<()> {
    use sha2::{Digest, Sha256};
    let directory = std::path::PathBuf::from(
        std::env::var_os("RERUN_XR_VOLUME_CORPUS")
            .context("Set RERUN_XR_VOLUME_CORPUS to the external OpenNeuro corpus")?,
    );
    let source = directory.join("volumes.rrd");
    let provenance: serde_json::Value =
        serde_json::from_slice(&std::fs::read(source.with_extension("provenance.json"))?)?;
    ensure!(
        provenance["authentic"] == true && provenance["synthetic"] == false,
        "Authentic source provenance missing"
    );
    assert_eq!(
        format!("{:x}", Sha256::digest(std::fs::read(&source)?)),
        provenance["rrd_sha256"].as_str().unwrap()
    );
    let manifest = &provenance["original_manifest"];
    let entries = manifest["entries"]
        .as_array()
        .context("Missing original MRI manifest")?;
    let bold = entries
        .iter()
        .find(|e| e["path"] == "/mri/bold")
        .context("Missing authentic 4D recording")?;
    assert_eq!(bold["source_shape"][3], 184);
    assert_eq!(bold["frames"].as_array().unwrap().len(), 16);
    let (mut hub, id) = {
        let hub = crate::open_rrd(&source)?;
        let id = hub.catalog()[0].store_id.clone();
        (hub, id)
    };
    let options = crate::pose_options::GeometryOptions::default();
    let visible = paths(&["/mri/t1", "/mri/bold"]);
    let quotas = entries
        .iter()
        .map(|entry| {
            let d = entry["tensor_dimensions"].as_array().unwrap();
            (
                entry["path"].as_str().unwrap().to_owned(),
                [
                    d[2].as_u64().unwrap() as usize,
                    d[1].as_u64().unwrap() as usize,
                    d[0].as_u64().unwrap() as usize,
                ],
            )
        })
        .collect::<BTreeMap<_, _>>();
    let mut stable_static = None;
    let mut states = 0;
    for frame_index in (0..16).chain([0, 7, 15, 3, 3, 0]) {
        let t = bold["frames"][frame_index]["time_ns"].as_i64().unwrap();
        let candidates = hub.volume_candidates_at(&id, "capture", t, 2, &visible, &options)?;
        assert_eq!(candidates.len(), 2);
        assert!(
            candidates.iter().all(|c| c.candidate.is_some()),
            "{:?}",
            candidates.iter().map(|c| &c.reason).collect::<Vec<_>>()
        );
        let entities = hub.volumes_at(
            &id, "capture", t, 2, 16_777_216, 2048, FORMAT_F16, &options, &quotas,
        )?;
        assert_eq!(entities.len(), 2);
        for entity in entities {
            let entry = entries
                .iter()
                .find(|entry| entry["path"] == entity.path)
                .unwrap();
            let tile = entity
                .tile
                .as_ref()
                .unwrap_or_else(|| panic!("{:?}", entity.reason));
            let dynamic = entity.path == "/mri/bold";
            let expected_frame = &entry["frames"][if dynamic { frame_index } else { 0 }];
            if dynamic {
                assert!(!entity.static_data);
                assert!((entity.source_hz - 0.4).abs() < 1e-12);
                assert!((entity.delivered_hz - 0.4).abs() < 1e-12);
                assert_eq!(entity.source_sample_time, Some(t));
            } else {
                assert!(entity.static_data);
                assert_eq!(entity.source_sample_time, None);
                if let Some(previous) = &stable_static {
                    assert!(Arc::ptr_eq(previous, tile));
                }
                stable_static = Some(Arc::clone(tile));
            }
            assert_eq!(tile.dimensions, quotas[&entity.path].map(|v| v as u16));
            assert_eq!(tile.format, FORMAT_F16);
            assert_eq!(tile.gamma, 1.);
            assert_eq!(tile.optical_density, 8.);
            assert_eq!(tile.colormap, 1);
            let mut hash = Sha256::new();
            let mut bytes = [0u8; 8192];
            for chunk in tile.values.chunks(4096) {
                for (value, target) in chunk.iter().zip(bytes.chunks_exact_mut(2)) {
                    target.copy_from_slice(&value.to_le_bytes());
                }
                hash.update(&bytes[..chunk.len() * 2]);
            }
            assert_eq!(
                format!("{:x}", hash.finalize()),
                expected_frame["sha256"].as_str().unwrap(),
                "{} source frame{frame_index} changed original SDK f16 samples",
                entity.path
            );
            let root = entry["root_from_entity"].as_array().unwrap();
            let size = entry["voxel_size"].as_array().unwrap();
            let dims = quotas[&entity.path];
            let mut expected = [0f32; 16];
            expected[15] = 1.;
            for c in 0..3 {
                for r in 0..3 {
                    expected[c * 4 + r] = ((root[c * 3 + r].as_f64().unwrap() as f32 as f64)
                        * (size[c].as_f64().unwrap() as f32 as f64)
                        * dims[c] as f64) as f32;
                }
            }
            for r in 0..3 {
                expected[12 + r] = root[9 + r].as_f64().unwrap() as f32;
            }
            for (actual, wanted) in entity.world_from_volume.into_iter().zip(expected) {
                assert!(
                    (actual - wanted).abs() < 1e-6,
                    "{} affine/calibration mismatch {actual} vs{wanted}",
                    entity.path
                );
            }
        }
        states += 1;
    }
    for recording in hub.recordings.values() {
        assert!(recording.volume_cache.bytes() <= recording.volume_cache.maximum_bytes);
        assert!(recording.volume_cache.len() <= recording.volume_cache.maximum_entries);
    }
    println!(
        "AUTHENTIC_VOLUME_SOURCE_PASS states={states} original_4d_frames=16 primary_tr_seconds=2.5 f16_texels_exact=true anisotropic_calibration_reflection=true repeated_reverse=true"
    );
    Ok(())
}

#[test]
fn sdk_transform_only_refresh_reuses_frozen_epoch_without_resampling() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("volume_transform_only").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
    rec.log(
        "v",
        &a::Volume3D::new(tensor([1; 3], &[0x3800])).with_voxel_size([0.1, 0.2, 0.3]),
    )?;
    rec.log("v", &a::Transform3D::from_translation([0., 0., 0.]))?;
    rec.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(100_000_000),
    );
    rec.log("v", &a::Volume3D::new(tensor([1; 3], &[0x3c00])))?;
    rec.log("v", &a::Transform3D::from_translation([1., 2., 3.]))?;
    rec.flush_blocking()?;
    let (mut hub, id) = hub(storage.take())?;
    let options = crate::pose_options::GeometryOptions::default();
    let initial = hub.volumes_at(
        &id,
        "capture",
        0,
        2,
        1,
        32,
        FORMAT_F16,
        &options,
        &BTreeMap::from([("/v".into(), [1; 3])]),
    )?;
    let first = &initial[0];
    let tile = first.tile.as_ref().unwrap();
    assert_eq!(tile.values, [0x3800]);
    let count = hub
        .recordings
        .values()
        .map(|r| r.volume_cache.len())
        .sum::<usize>();
    let (matrix, lo, hi) = hub.volume_transform_at(
        &id,
        "capture",
        100_000_000,
        "v",
        &first.entity_from_volume,
        &options,
    )?;
    assert_eq!(&matrix[12..15], &[1., 2., 3.]);
    assert_eq!(lo, [1., 2., 3.]);
    assert!(hi[0] > 1.09 && hi[1] > 2.19 && hi[2] > 3.29);
    assert_eq!(tile.values, [0x3800]);
    assert_eq!(
        count,
        hub.recordings
            .values()
            .map(|r| r.volume_cache.len())
            .sum::<usize>()
    );
    Ok(())
}
