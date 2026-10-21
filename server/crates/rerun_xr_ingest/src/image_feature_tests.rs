use super::*;
use crate::{
    StoreHub,
    image_overlays::{ImageOverlayCandidate, ImageOverlayRequest, allocate_overlay_budget},
};
use std::collections::BTreeSet;
fn hub() -> Result<(StoreHub, String)> {
    let mut hub = StoreHub::default();
    for msg in fixture()? {
        hub.ingest(&msg)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    Ok((hub, id))
}
#[test]
fn all_numeric_color_models_and_packed_formats_match_independent_gpu_oracle() -> Result<()> {
    use re_sdk_types::encodings::{ColorModel as C, PixelFormat as P};
    let (mut hub, id) = hub()?;
    let mut index = 0;
    for _kind in [
        D::U8,
        D::I8,
        D::U16,
        D::I16,
        D::U32,
        D::I32,
        D::U64,
        D::I64,
        D::F16,
        D::F32,
        D::F64,
    ] {
        for model in [C::L, C::RGB, C::RGBA, C::BGR, C::BGRA] {
            let values = hub.images_at(&id, "frame", 90 + index * 3, 10, 4096, &BTreeSet::new())?;
            let entity = values
                .iter()
                .find(|v| v.path == "/formats/numeric")
                .unwrap();
            let tile = entity
                .tile
                .as_ref()
                .unwrap_or_else(|| panic!("{:?}", entity.reason));
            let expected = match model {
                C::L => [64, 64, 64, 255],
                C::RGB => [16, 32, 64, 255],
                C::RGBA => [16, 32, 64, 64],
                C::BGR => [64, 32, 16, 255],
                C::BGRA => [64, 32, 16, 64],
            };
            assert!(
                tile.body
                    .iter()
                    .zip(expected)
                    .all(|(a, b)| (*a as i16 - b as i16).abs() <= 1),
                "numeric/model{index} {:?} != {expected:?}",
                tile.body
            );
            index += 1;
        }
    }
    let oracle: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../tests/fixtures/image-formats/pinned-pixel-formats.json"
    ))?;
    for (i, pixel) in [
        P::Y_U_V24_FullRange,
        P::Y_U_V24_LimitedRange,
        P::Y_U_V16_FullRange,
        P::Y_U_V16_LimitedRange,
        P::Y_U_V12_FullRange,
        P::Y_U_V12_LimitedRange,
        P::NV12,
        P::YUY2,
        P::Y8_FullRange,
        P::Y8_LimitedRange,
        P::BayerRGGB8,
        P::BayerBGGR8,
        P::BayerGBRG8,
        P::BayerGRBG8,
    ]
    .into_iter()
    .enumerate()
    {
        let values = hub.images_at(&id, "frame", 300 + i as i64 * 3, 10, 4096, &BTreeSet::new())?;
        let tile = values
            .iter()
            .find(|v| v.path == "/packed/sample")
            .unwrap()
            .tile
            .as_ref()
            .unwrap();
        let expected = oracle["cases"]
            .as_array()
            .unwrap()
            .iter()
            .find(|v| v["format"] == format!("{pixel:?}"))
            .unwrap()["rgba"]
            .as_array()
            .unwrap();
        assert_eq!(tile.body.len(), expected.len());
        for (n, (actual, expected)) in tile.body.iter().zip(expected).enumerate() {
            let value = expected.as_f64().unwrap().clamp(0., 1.);
            let value = if pixel.bayer_pattern().is_some() && n % 4 != 3 {
                if value <= 0.0031308 {
                    value * 12.92
                } else {
                    1.055 * value.powf(1. / 2.4) - 0.055
                }
            } else {
                value
            };
            let expected = (value * 255.).round() as i16;
            assert!(
                (*actual as i16 - expected).abs() <= 1,
                "{pixel:?} channel{n}={actual}, WGSL{expected}"
            );
        }
    }
    Ok(())
}
#[test]
fn cohosted_three_layers_annotations_flat_clear_reverse_and_hidden_overlays() -> Result<()> {
    let (mut hub, id) = hub()?;
    for time in [0, 10, 15, 18, 30, 15, 0, 18] {
        let entities = hub.images_at(&id, "frame", time, 10, 4096, &BTreeSet::new())?;
        let image = entities.iter().find(|v| v.path == "/camera/layers");
        if time == 15 {
            assert!(image.is_none(), "flat cleared raster survived");
        } else {
            let image = image.unwrap();
            assert!(image.tile.is_some(), "{:?}", image.reason);
            assert_eq!(image.layers.len(), 2);
            assert_eq!(image.layers[0].source_kind, "EncodedImage");
            let seg = &image.layers[1];
            assert_eq!(seg.source_kind, "SegmentationImage");
            assert_eq!(seg.filter, 1);
            assert_eq!(seg.opacity, 0.5);
            if time < 12 {
                assert_eq!(&seg.tile.body[0..4], &[0, 0, 0, 0]);
                assert_eq!(
                    &seg.tile.body[24 * 64 * 4..24 * 64 * 4 + 4],
                    &[255, 0, 0, 128]
                );
            }
        }
        let request = ImageOverlayRequest {
            store: &id,
            timeline: "frame",
            time,
            image_hz: 10,
            max_primitives: 20000,
            max_vertices: 60000,
            max_labels: 200,
            quotas: None,
            visible_paths: None,
        };
        let overlays = hub.image_overlays_at(request)?;
        assert_eq!(overlays.len(), if time == 15 { 4 } else { 5 });
        assert!(overlays.iter().all(|v| v.reason.is_none()), "{overlays:?}");
        assert!(overlays.iter().any(|v| v.source_kind == "Ellipses2D"));
    }
    let hidden = BTreeSet::new();
    let overlays = hub.image_overlays_at(ImageOverlayRequest {
        store: &id,
        timeline: "frame",
        time: 0,
        image_hz: 10,
        max_primitives: 20000,
        max_vertices: 60000,
        max_labels: 200,
        quotas: None,
        visible_paths: Some(&hidden),
    })?;
    assert!(overlays.is_empty());
    Ok(())
}
#[test]
fn overlay_budget_preserves_presence_and_does_not_reserve_labels_for_unlabelled_sources()
-> Result<()> {
    let candidate = |path: &str, static_data, labels| ImageOverlayCandidate {
        path: path.into(),
        source_kind: "Points2D",
        camera_path: None,
        source_primitives: 100,
        requested_vertices: 4800,
        minimum_vertices: 48,
        requested_labels: labels,
        static_data,
    };
    let candidates = vec![
        candidate("/unlabelled", true, 0),
        candidate("/labels", false, 100),
    ];
    let quotas = allocate_overlay_budget(&candidates, 20, 960, 10)?;
    assert_eq!(quotas.values().map(|v| v.max_primitives).sum::<usize>(), 20);
    assert_eq!(quotas.values().map(|v| v.max_vertices).sum::<usize>(), 960);
    assert_eq!(quotas[&candidates[0].key()].max_labels, 0);
    assert!(quotas[&candidates[1].key()].max_labels > 0);
    assert!(allocate_overlay_budget(&candidates, 1, 960, 10).is_err());
    assert!(allocate_overlay_budget(&candidates, 20, 95, 10).is_err());
    Ok(())
}
#[test]
fn malformed_lengths_and_planar444_logical_size_are_checked() -> Result<()> {
    use re_sdk_types::encodings::{ColorModel, PixelFormat};
    for kind in [
        D::U8,
        D::I8,
        D::U16,
        D::I16,
        D::U32,
        D::I32,
        D::U64,
        D::I64,
        D::F16,
        D::F32,
        D::F64,
    ] {
        let format = c::ImageFormat::from_color_model([2, 2], ColorModel::RGBA, kind);
        let bytes = vec![0; crate::image_pixels::image_byte_length(&format)?];
        assert!(color(&format, &bytes[..bytes.len() - 1], 4).is_err());
    }
    let format = c::ImageFormat::from_pixel_format([4, 4], PixelFormat::Y_U_V24_FullRange);
    assert!(color(&format, &[128; 48], 16).is_ok());
    assert!(color(&format, &[128; 64], 16).is_err());
    Ok(())
}
#[test]
fn image_first_pose_uses_original_world_affine_without_modifying_2d_panel() -> Result<()> {
    let (mut hub, id) = hub()?;
    let excluded = BTreeSet::new();
    let base = hub.images_at(&id, "frame", 0, 10, 4096, &excluded)?;
    let original = base.iter().find(|e| e.path == "/camera/layers").unwrap();
    let corners = original.image_plane.unwrap();
    let mut options = crate::pose_options::GeometryOptions {
        canonical_meshes: true,
        ..Default::default()
    };
    options.poses.insert(
        original.path.clone(),
        vec![[0., 1., 0., -1., 0., 0., 0., 0., 1., 4., 2., 0.]],
    );
    let posed = hub.images_at_with_options(&id, "frame", 0, 10, 4096, &excluded, &options)?;
    let image = posed.iter().find(|e| e.path == original.path).unwrap();
    let actual = image.image_plane.unwrap();
    assert_eq!(original.image_from_pixel, image.image_from_pixel);
    assert_eq!(
        original.tile.as_ref().unwrap().body,
        image.tile.as_ref().unwrap().body
    );
    for (index, [x, y]) in [[0., 0.], [64., 0.], [64., 48.], [0., 48.]]
        .into_iter()
        .enumerate()
    {
        for axis in 0..3 {
            let expected = corners[0][axis]
                + (corners[1][axis] - corners[0][axis]) * (4. - y) / 64.
                + (corners[3][axis] - corners[0][axis]) * (2. + x) / 48.;
            assert!(
                (actual[index][axis] - expected).abs() < 1e-5,
                "pose corner{index} axis{axis}: {} != {expected}",
                actual[index][axis]
            );
        }
    }
    options.visible_paths = Some(BTreeSet::new());
    let suppressed = hub.images_at_with_options(&id, "frame", 0, 10, 4096, &excluded, &options)?;
    let image = suppressed.iter().find(|e| e.path == original.path).unwrap();
    assert!(image.tile.is_some() && image.image_plane.is_none() && image.reason.is_some());
    Ok(())
}
#[test]
fn cheap_candidates_and_per_layer_quotas_bound_all_cohosted_conversion_transactionally()
-> Result<()> {
    let (mut hub, id) = hub()?;
    let excluded = BTreeSet::new();
    let candidates = hub.image_candidates_at(&id, "frame", 0, 10, &excluded)?;
    assert_eq!(candidates.len(), 3);
    assert!(candidates.iter().all(|c| c.path == "/camera/layers"
        && c.source_resolution == [64, 48]
        && !c.static_data
        && c.reason.is_none()));
    let quotas = candidates
        .iter()
        .map(|candidate| (candidate.key(), 4))
        .collect();
    let entities = hub.images_at_with_quotas(
        &id,
        "frame",
        0,
        10,
        4096,
        &excluded,
        &Default::default(),
        &quotas,
    )?;
    let image = &entities[0];
    assert_eq!(image.layers.len(), 2);
    assert!(
        image
            .tile
            .iter()
            .chain(image.layers.iter().map(|layer| &layer.tile))
            .all(|tile| tile.width as usize * tile.height as usize <= 4)
    );
    assert!(image.image_plane.is_some());
    let mut invalid = quotas.clone();
    invalid.remove(&candidates[0].key());
    assert!(
        hub.images_at_with_quotas(
            &id,
            "frame",
            0,
            10,
            4096,
            &excluded,
            &Default::default(),
            &invalid
        )
        .is_err()
    );
    invalid.insert(candidates[0].key(), 0);
    assert!(
        hub.images_at_with_quotas(
            &id,
            "frame",
            0,
            10,
            4096,
            &excluded,
            &Default::default(),
            &invalid
        )
        .is_err()
    );
    Ok(())
}
#[test]
fn invalid_primary_preserves_diagnostic_and_valid_encoded_plane_and_static_input_sharing()
-> Result<()> {
    use image::ImageEncoder as _;
    use re_sdk_types::{
        archetypes as a,
        encodings::{ChannelDatatype, ColorModel},
    };
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("image-candidate-static").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static(
        "camera",
        &a::Pinhole::from_focal_length_and_resolution([4., 4.], [2., 2.])
            .with_image_plane_distance(1.),
    )?;
    let mut png = Vec::new();
    image::codecs::png::PngEncoder::new(&mut png).write_image(
        &[255, 0, 0, 255].repeat(4),
        2,
        2,
        image::ExtendedColorType::Rgba8,
    )?;
    rec.log_static(
        "camera/image",
        &a::Image::new(
            vec![0],
            c::ImageFormat::from_color_model([2, 2], ColorModel::RGBA, ChannelDatatype::U8),
        ),
    )?;
    rec.log_static(
        "camera/image",
        &a::EncodedImage::new(png).with_media_type(c::MediaType::png()),
    )?;
    rec.log_static(
        "copy_a",
        &a::Image::new(
            vec![64; 4],
            c::ImageFormat::from_color_model([2, 2], ColorModel::L, ChannelDatatype::U8),
        ),
    )?;
    rec.log_static(
        "copy_b",
        &a::Image::new(
            vec![64; 4],
            c::ImageFormat::from_color_model([2, 2], ColorModel::L, ChannelDatatype::U8),
        ),
    )?;
    rec.set_time_sequence("frame", 0);
    rec.log("clock", &a::Points2D::new([[0., 0.]]))?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in storage.take() {
        hub.ingest(&msg)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    let candidates = hub.image_candidates_at(&id, "frame", 0, 10, &BTreeSet::new())?;
    assert!(candidates.iter().all(|c| c.static_data));
    assert_eq!(
        candidates
            .iter()
            .find(|c| c.path == "/copy_a")
            .unwrap()
            .source_identity,
        candidates
            .iter()
            .find(|c| c.path == "/copy_b")
            .unwrap()
            .source_identity
    );
    let images = hub.images_at(&id, "frame", 0, 10, 4096, &BTreeSet::new())?;
    let image = images.iter().find(|v| v.path == "/camera/image").unwrap();
    assert_eq!(image.source_kind, "EncodedImage");
    assert!(image.tile.is_some() && image.image_plane.is_some() && image.reason.is_some());
    Ok(())
}
#[test]
fn scalar_nonfinite_pixels_follow_original_decode_error_then_off_grayscale_stage() -> Result<()> {
    use re_sdk_types::encodings::ColorModel;
    // Original rectangle_fs.wgsl: decode_srgb=true rejects NaN/-Inf RGB,
    // ERROR_RGBA=(1,0,1,1), then OffGrayscale repeats .r -> white.
    let format = c::ImageFormat::from_color_model([4, 1], ColorModel::L, D::F32);
    let raw = [0f32, 1., f32::NAN, f32::NEG_INFINITY]
        .into_iter()
        .flat_map(f32::to_le_bytes)
        .collect::<Vec<_>>();
    let image = color(&format, &raw, 4)?;
    assert_eq!(
        image.tile.body,
        vec![
            0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255
        ]
    );
    Ok(())
}
#[test]
fn planar420_non_four_multiple_heights_match_original_gpu_packed_row_offsets() -> Result<()> {
    use re_sdk_types::encodings::PixelFormat;
    let oracle: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../tests/fixtures/image-formats/pinned-pixel-edges.json"
    ))?;
    for case in oracle["cases"].as_array().unwrap() {
        let pixel = if case["format"] == "Y_U_V12_FullRange" {
            PixelFormat::Y_U_V12_FullRange
        } else {
            PixelFormat::Y_U_V12_LimitedRange
        };
        let format = c::ImageFormat::from_pixel_format(
            [
                case["width"].as_u64().unwrap() as u32,
                case["height"].as_u64().unwrap() as u32,
            ],
            pixel,
        );
        let raw = case["raw_bytes"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_u64().unwrap() as u8)
            .collect::<Vec<_>>();
        let converted = color(&format, &raw, 64)?;
        for (i, (actual, expected)) in converted
            .tile
            .body
            .iter()
            .zip(case["rgba"].as_array().unwrap())
            .enumerate()
        {
            let expected = (expected.as_f64().unwrap().clamp(0., 1.) * 255.).round() as i16;
            assert!(
                (*actual as i16 - expected).abs() <= 1,
                "{}x{} {pixel:?} channel{i} got{actual} expectedWGSL{expected}",
                case["width"],
                case["height"]
            );
        }
    }
    Ok(())
}
#[test]
fn inherited_2d_keypoints_share_class_zero_colors_labels_and_last_instance_connections()
-> Result<()> {
    use re_sdk_types::{archetypes as a, encodings as e};
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("image-overlay-keypoints").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    let context = c::AnnotationContext(vec![e::ClassDescriptionMapElem {
        class_id: e::ClassId(0),
        class_description: e::ClassDescription {
            info: e::AnnotationInfo {
                id: 0,
                label: Some("body".into()),
                color: Some(e::Rgba32(0x00ff0080)),
            },
            keypoint_annotations: vec![
                e::AnnotationInfo {
                    id: 10,
                    label: Some("left".into()),
                    color: Some(e::Rgba32(0xff0000ff)),
                },
                e::AnnotationInfo {
                    id: 11,
                    label: Some("right".into()),
                    color: Some(e::Rgba32(0x0000ffff)),
                },
            ],
            keypoint_connections: vec![
                e::KeypointPair {
                    keypoint0: e::KeypointId(10),
                    keypoint1: e::KeypointId(11),
                },
                e::KeypointPair {
                    keypoint0: e::KeypointId(11),
                    keypoint1: e::KeypointId(99),
                },
            ],
        },
    }]);
    rec.log_static("/", &a::AnnotationContext::new(context.0))?;
    rec.set_time_sequence("frame", 0);
    rec.log(
        "keypoints",
        &a::Points2D::new([[1., 1.], [9., 1.], [3., 3.]]).with_keypoint_ids([10, 11, 10]),
    )?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in storage.take() {
        hub.ingest(&msg)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    let request = ImageOverlayRequest {
        store: &id,
        timeline: "frame",
        time: 0,
        image_hz: 10,
        max_primitives: 20000,
        max_vertices: 60000,
        max_labels: 200,
        quotas: None,
        visible_paths: None,
    };
    let candidates = hub.image_overlay_candidates_at(&request)?;
    assert_eq!(candidates[0].requested_vertices, 148);
    assert_eq!(candidates[0].source_primitives, 4);
    let overlays = hub.image_overlays_at(request)?;
    let layer = &overlays[0];
    assert!(layer.reason.is_none(), "{:?}", layer.reason);
    assert_eq!(layer.primitives.len(), 4);
    let points: Vec<_> = layer
        .primitives
        .iter()
        .filter(|p| p.kind == "point")
        .collect();
    assert_eq!(points[0].rgba, [255, 0, 0, 255]);
    assert_eq!(points[1].rgba, [0, 0, 255, 255]);
    assert_eq!(points[0].label.as_deref(), Some("left"));
    let edge = &layer.primitives[0];
    assert_eq!(edge.kind, "path");
    assert_eq!(edge.positions, vec![[3., 3.], [9., 1.]]);
    assert_eq!(edge.rgba, [0, 255, 0, 128]);
    assert_eq!(edge.source_instance, 2);
    assert!(edge.label.is_none());
    Ok(())
}
#[test]
fn oversized_unicode_labels_reduce_text_without_dropping_image_geometry() -> Result<()> {
    use re_sdk_types::archetypes as a;
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("bounded-overlay-labels").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.set_time_sequence("frame", 0);
    rec.log(
        "points",
        &a::Points2D::new((0..50).map(|i| [i as f32, 0.]))
            .with_labels((0..50).map(|_| "🤖".repeat(1200)))
            .with_show_labels(true),
    )?;
    rec.flush_blocking()?;
    let mut hub = StoreHub::default();
    for msg in storage.take() {
        hub.ingest(&msg)?;
    }
    let id = hub.catalog()[0].store_id.clone();
    let overlays = hub.image_overlays_at(ImageOverlayRequest {
        store: &id,
        timeline: "frame",
        time: 0,
        image_hz: 10,
        max_primitives: 20000,
        max_vertices: 60000,
        max_labels: 200,
        quotas: None,
        visible_paths: None,
    })?;
    assert_eq!(overlays[0].primitives.len(), 50);
    assert!(
        overlays[0]
            .reason
            .as_ref()
            .unwrap()
            .contains("geometry preserved")
    );
    let text: Vec<_> = overlays[0]
        .primitives
        .iter()
        .filter_map(|p| p.label.as_ref())
        .collect();
    assert_eq!(text.len(), 16);
    assert_eq!(text.iter().map(|s| s.len()).sum::<usize>(), 65536);
    assert!(
        text.iter()
            .all(|s| s.len() == 4096 && s.chars().all(|c| c == '🤖'))
    );
    Ok(())
}
#[test]
fn overlay_global_caps_charge_every_visible_canvas_copy_with_static_precedence() -> Result<()> {
    use crate::image_overlays::allocate_overlay_budget_for_presentations;
    let candidates = vec![
        ImageOverlayCandidate {
            path: "/points".into(),
            source_kind: "Points2D",
            camera_path: Some("/camera".into()),
            source_primitives: 100,
            requested_vertices: 4800,
            minimum_vertices: 48,
            requested_labels: 100,
            static_data: false,
        },
        ImageOverlayCandidate {
            path: "/boxes".into(),
            source_kind: "Boxes2D",
            camera_path: Some("/camera".into()),
            source_primitives: 5,
            requested_vertices: 80,
            minimum_vertices: 16,
            requested_labels: 5,
            static_data: true,
        },
    ];
    let copies = [(candidates[0].key(), 3), (candidates[1].key(), 2)]
        .into_iter()
        .collect();
    let plan = allocate_overlay_budget_for_presentations(&candidates, 25, 1000, 20, &copies)?;
    assert!(
        plan.iter()
            .map(|(key, q)| q.max_primitives * copies[key])
            .sum::<usize>()
            <= 25
    );
    assert!(
        plan.iter()
            .map(|(key, q)| q.max_vertices * copies[key])
            .sum::<usize>()
            <= 1000
    );
    assert!(
        plan.iter()
            .map(|(key, q)| q.max_labels * copies[key])
            .sum::<usize>()
            <= 20
    );
    assert_eq!(plan[&candidates[1].key()].max_primitives, 5);
    assert_eq!(plan[&candidates[1].key()].max_vertices, 80);
    assert!(allocate_overlay_budget_for_presentations(&candidates, 4, 1000, 20, &copies).is_err());
    assert!(allocate_overlay_budget_for_presentations(&candidates, 25, 175, 20, &copies).is_err());
    let mut invalid = copies.clone();
    invalid.insert(candidates[0].key(), 0);
    assert!(
        allocate_overlay_budget_for_presentations(&candidates, 25, 1000, 20, &invalid).is_err()
    );
    Ok(())
}
