use super::*;
use re_sdk_types::{
    archetypes as a, components as c,
    encodings::{ChannelDatatype, ColorModel},
};
fn hub() -> Result<crate::StoreHub> {
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("grid_feature_regressions").memory()?;
    rec.set_time_sequence("frame", 0);
    rec.log("world", &a::Transform3D::from_translation([10., 20., 30.]))?;
    rec.log(
        "world/voxels",
        &a::VoxelGridMap::new([[-1, 0, 0], [0, 0, 0], [32, 0, 0]], [0.5, 1., 2.])
            .with_colors([0xff0000ffu32, 0x00ff00ff, 0x0000ffff])
            .with_translation([1., 2., 3.])
            .with_quaternion(re_sdk_types::encodings::Quaternion::from_xyzw([
                0.,
                0.,
                std::f32::consts::FRAC_1_SQRT_2,
                std::f32::consts::FRAC_1_SQRT_2,
            ])),
    )?;
    rec.log(
        "world/grid",
        &a::GridMap::new(
            vec![0u8, 100, 255, 101],
            c::ImageFormat::from_color_model([2, 2], ColorModel::L, ChannelDatatype::U8),
            0.5,
        )
        .with_translation([1., 2., 0.])
        .with_colormap(c::Colormap::RvizMap)
        .with_opacity(0.4)
        .with_draw_order(7.),
    )?;
    rec.log(
        "world/boxes",
        &a::Boxes3D::from_half_sizes([[0.5, 0.5, 0.5]])
            .with_fill_mode(c::FillMode::Solid)
            .with_centers([[10.5, 0.5, 0.5], [11.5, 0.5, 0.5]])
            .with_colors([0xff8800ffu32]),
    )?;
    rec.log(
        "world/ordinary",
        &a::Boxes3D::from_half_sizes([[0.5, 0.5, 0.5]])
            .with_fill_mode(c::FillMode::Solid)
            .with_centers([[0.5, 0.5, 0.5], [1.133, 0.5, 0.5]]),
    )?;
    rec.set_time_sequence("frame", 5);
    rec.log("world/voxels", &a::Clear::flat())?;
    rec.set_time_sequence("frame", 10);
    rec.log(
        "world/voxels",
        &a::VoxelGridMap::new([[0, 0, 0]], [0.5, 1., 2.])
            .with_colors([0xffff00ffu32])
            .with_translation([1., 2., 3.]),
    )?;
    rec.log(
        "world/boxes",
        &a::Boxes3D::from_half_sizes([[0.5, 0.5, 0.5]])
            .with_fill_mode(c::FillMode::Solid)
            .with_centers([[11.5, 0.5, 0.5]])
            .with_colors([0xff8800ffu32]),
    )?;
    rec.set_time_sequence("frame", 11);
    rec.log("world", &a::Transform3D::from_translation([20., 20., 30.]))?;
    rec.set_time_sequence("frame", 20);
    rec.log(
        "world/boxes",
        &a::Boxes3D::from_half_sizes([[1., 1., 1.]])
            .with_fill_mode(c::FillMode::Solid)
            .with_centers([[1., 1., 1.], [3., 1., 1.]]),
    )?;
    rec.set_time_sequence("frame", 25);
    rec.log("world/boxes", &a::Clear::flat())?;
    rec.set_time_sequence("frame", 30);
    rec.log(
        "world/boxes",
        &a::Boxes3D::from_half_sizes([[1., 1., 1.]])
            .with_fill_mode(c::FillMode::Solid)
            .with_centers([[3., 1., 1.]]),
    )?;
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for message in storage.take() {
        hub.ingest(&message)?;
    }
    Ok(hub)
}
fn at(hub: &mut crate::StoreHub, time: i64, cache: &mut GridCache) -> Result<Vec<GridEntity>> {
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    hub.grids_at(
        &GridRequest {
            store: &store,
            timeline: "frame",
            time,
            mesh_hz: 2,
            max_triangles: 1000,
            voxel_triangle_quotas: None,
            max_texture_pixels: 1024,
            raster_quotas: None,
            visible_paths: None,
        },
        cache,
    )
}
fn voxel(entities: &[GridEntity], path: &str) -> Voxels {
    match entities
        .iter()
        .find(|entity| entity.path == path)
        .unwrap()
        .payload
        .as_ref()
        .unwrap()
    {
        GridPayload::Voxels(value) => value.clone(),
        _ => panic!("not voxel"),
    }
}
#[test]
fn pinned_voxel_pose_colors_and_bounds() -> Result<()> {
    let mut hub = hub()?;
    let rows = at(&mut hub, 0, &mut GridCache::default())?;
    let v = voxel(&rows, "/world/voxels");
    assert_eq!(v.meshes.source_cells, 3);
    assert_eq!(v.voxel_size, [0.5, 1., 2.]);
    for (actual, expected) in v.bounds_min.into_iter().zip([10., 21.5, 33.]) {
        assert!((actual - expected).abs() < 1e-5);
    }
    for (actual, expected) in v.bounds_max.into_iter().zip([11., 38.5, 35.]) {
        assert!((actual - expected).abs() < 1e-5);
    }
    assert_eq!(v.meshes.draws.len(), 3);
    assert!(
        v.meshes
            .draws
            .iter()
            .flat_map(|draw| &draw.mesh.colours)
            .all(|color| [[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255]].contains(color))
    );
    Ok(())
}
#[test]
fn clear_restart_reverse_and_current_cursor_transform() -> Result<()> {
    let mut hub = hub()?;
    let mut cache = GridCache::default();
    let initial = voxel(&at(&mut hub, 0, &mut cache)?, "/world/voxels");
    assert!(
        at(&mut hub, 6, &mut cache)?
            .iter()
            .all(|entity| entity.path != "/world/voxels")
    );
    let restarted = voxel(&at(&mut hub, 12, &mut cache)?, "/world/voxels");
    assert_eq!(restarted.meshes.source_cells, 1);
    assert_eq!(restarted.root_from_grid[9..12], [21., 22., 33.]);
    let reverse = voxel(&at(&mut hub, 0, &mut cache)?, "/world/voxels");
    assert!(std::sync::Arc::ptr_eq(
        &initial.meshes.draws[0].mesh,
        &reverse.meshes.draws[0].mesh
    ));
    Ok(())
}
#[test]
fn grid_raster_semantic_rgba_pose_and_full_extent() -> Result<()> {
    let mut hub = hub()?;
    let rows = at(&mut hub, 0, &mut GridCache::default())?;
    let grid = match rows
        .iter()
        .find(|entity| entity.path == "/world/grid")
        .unwrap()
        .payload
        .as_ref()
        .unwrap()
    {
        GridPayload::Raster(value) => value,
        _ => panic!("not raster"),
    };
    assert_eq!(
        grid.tiles[0].texture.body,
        vec![
            255, 255, 255, 255, 0, 0, 0, 255, 112, 137, 134, 255, 0, 255, 0, 255
        ]
    );
    assert_eq!(
        grid.quad,
        [
            [11., 23., 30.],
            [12., 23., 30.],
            [12., 22., 30.],
            [11., 22., 30.]
        ]
    );
    assert_eq!(grid.opacity, 0.4);
    assert_eq!(grid.draw_order, 7.);
    assert_eq!((grid.filter_min, grid.filter_mag), (1, 1));
    Ok(())
}
#[test]
fn uniform_boxes_anchor_is_recorded_and_survives_size_generation_clear_and_reverse() -> Result<()> {
    let mut hub = hub()?;
    let mut cache = GridCache::default();
    let first = voxel(&at(&mut hub, 0, &mut cache)?, "/world/boxes");
    let later = voxel(&at(&mut hub, 16, &mut cache)?, "/world/boxes");
    assert_eq!(later.root_from_grid[9] - first.root_from_grid[9], 10.);
    assert_eq!(&first.root_from_grid[10..12], &later.root_from_grid[10..12]);
    assert_eq!(
        later.meshes.draws[0]
            .mesh
            .positions
            .iter()
            .map(|point| point[0])
            .fold(f32::INFINITY, f32::min),
        1.
    );
    assert!(
        at(&mut hub, 26, &mut cache)?
            .iter()
            .all(|entity| entity.path != "/world/boxes")
    );
    let generation = voxel(&at(&mut hub, 30, &mut cache)?, "/world/boxes");
    assert_eq!(generation.voxel_size, [2.; 3]);
    assert_eq!(&generation.root_from_grid[9..12], &[20., 20., 30.]);
    assert_eq!(
        generation.meshes.draws[0]
            .mesh
            .positions
            .iter()
            .map(|point| point[0])
            .fold(f32::INFINITY, f32::min),
        1.
    );
    let reverse = voxel(&at(&mut hub, 0, &mut cache)?, "/world/boxes");
    assert_eq!(first.root_from_grid, reverse.root_from_grid);
    assert!(
        at(&mut hub, 0, &mut cache)?
            .iter()
            .all(|entity| entity.path != "/world/ordinary")
    );
    Ok(())
}
#[test]
fn hidden_paths_do_not_extract_or_populate_resources() -> Result<()> {
    let mut hub = hub()?;
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut cache = GridCache::default();
    let visible = BTreeSet::new();
    let result = hub.grids_at(
        &GridRequest {
            store: &store,
            timeline: "frame",
            time: 0,
            mesh_hz: 2,
            max_triangles: 100,
            voxel_triangle_quotas: None,
            max_texture_pixels: 100,
            raster_quotas: None,
            visible_paths: Some(&visible),
        },
        &mut cache,
    )?;
    assert!(result.is_empty());
    assert_eq!(cache.resident_bytes(), 0);
    Ok(())
}
#[test]
fn all_numeric_datatypes_and_bgr_raster_channels() -> Result<()> {
    let cases: Vec<(ChannelDatatype, Vec<u8>)> = vec![
        (ChannelDatatype::U8, vec![0, 255]),
        (ChannelDatatype::I8, vec![0, 127]),
        (
            ChannelDatatype::U16,
            [0u16, 255].into_iter().flat_map(u16::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::I16,
            [0i16, 255].into_iter().flat_map(i16::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::U32,
            [0u32, 255].into_iter().flat_map(u32::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::I32,
            [0i32, 255].into_iter().flat_map(i32::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::U64,
            [0u64, 255].into_iter().flat_map(u64::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::I64,
            [0i64, 255].into_iter().flat_map(i64::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::F16,
            [0u16, 0x3c00]
                .into_iter()
                .flat_map(u16::to_le_bytes)
                .collect(),
        ),
        (
            ChannelDatatype::F32,
            [0f32, 1.].into_iter().flat_map(f32::to_le_bytes).collect(),
        ),
        (
            ChannelDatatype::F64,
            [0f64, 1.].into_iter().flat_map(f64::to_le_bytes).collect(),
        ),
    ];
    for (kind, bytes) in cases {
        let format = c::ImageFormat::from_color_model([2, 1], ColorModel::L, kind);
        let (image, _, _, _, _) = rgba_raster(&format, &bytes, Some(c::Colormap::Grayscale), 100)?;
        assert_eq!(&image.body[..4], &[0, 0, 0, 255], "{kind:?}");
        assert_eq!(image.body.len(), 8);
        assert!(image.body[4] > 0, "{kind:?}");
    }
    let format = c::ImageFormat::from_color_model([1, 1], ColorModel::BGRA, ChannelDatatype::U8);
    let (image, _, _, _, _) = rgba_raster(&format, &[10, 20, 30, 128], None, 100)?;
    assert_eq!(image.body, [30, 20, 10, 128]);
    Ok(())
}
#[test]
fn semantic_reduction_preserves_categories_and_continuous_reduction_preserves_alpha() -> Result<()>
{
    let f = c::ImageFormat::from_color_model([2, 2], ColorModel::L, ChannelDatatype::U8);
    let (image, _, stride, semantic, _) =
        rgba_raster(&f, &[0, 100, 255, 101], Some(c::Colormap::RvizMap), 1)?;
    assert_eq!(image.body, [0, 255, 0, 255]);
    assert_eq!(stride, 2);
    assert!(semantic);
    let f = c::ImageFormat::from_color_model([2, 1], ColorModel::RGBA, ChannelDatatype::U8);
    let (image, _, _, _, _) = rgba_raster(&f, &[255, 0, 0, 255, 0, 0, 255, 0], None, 1)?;
    assert_eq!(image.body, [255, 0, 0, 128]);
    Ok(())
}

#[test]
fn uniform_anchor_is_correct_with_zero_cache_and_reverse_first_seek() -> Result<()> {
    let mut hub = hub()?;
    let mut cache = GridCache::new(0);
    let after_clear = voxel(&at(&mut hub, 30, &mut cache)?, "/world/boxes");
    assert_eq!(&after_clear.root_from_grid[9..12], &[20., 20., 30.]);
    assert_eq!(
        after_clear.meshes.draws[0]
            .mesh
            .positions
            .iter()
            .map(|p| p[0])
            .fold(f32::INFINITY, f32::min),
        1.
    );
    let reversed = voxel(&at(&mut hub, 16, &mut cache)?, "/world/boxes");
    assert_eq!(&reversed.root_from_grid[9..12], &[30., 20., 30.]);
    assert_eq!(cache.resident_bytes(), 0);
    Ok(())
}

#[test]
fn coarsening_bounds_cover_delivered_whole_cells_not_original_points() -> Result<()> {
    let cells: VoxelCells = [[0, 0, 0], [1, 0, 0], [0, 1, 0]]
        .into_iter()
        .map(|p| (p, [255; 4]))
        .collect();
    let meshes = mesh_voxels(&cells, 12, &mut GridCache::default())?;
    assert_eq!(meshes.reduction_shift, 1);
    let bounds =
        super::extract::rendered_bounds(&meshes, &glam::DAffine3::IDENTITY, [2.; 3])?.unwrap();
    assert_eq!(bounds, ([0.; 3], [2.; 3]));
    assert_eq!(meshes.triangles, 12);
    Ok(())
}

#[test]
#[ignore = "Requires authentic DimOS ReplayStream derived corpus on external SSD"]
fn authentic_dimos_derived_voxels_and_grid_replay() -> Result<()> {
    let directory = std::env::var("RERUN_XR_GRID_CORPUS")
        .map(std::path::PathBuf::from)
        .unwrap_or_else(|_| "/Volumes/M2_EXT_1/Development/Datasets/m2/go2-derived-grids".into());
    let manifest: serde_json::Value =
        serde_json::from_slice(&std::fs::read(directory.join("manifest.json"))?)?;
    let snapshots = manifest["snapshots"].as_array().unwrap();
    let mut hub = crate::open_rrd(&directory.join("derived.rrd"))?;
    let store = hub
        .catalog()
        .into_iter()
        .find(|store| store.recording)
        .unwrap()
        .store_id;
    let mut cache = GridCache::default();
    for index in [0, snapshots.len() - 1, 3, 0] {
        let snapshot = &snapshots[index];
        let rows = hub.grids_at(
            &GridRequest {
                store: &store,
                timeline: "recording",
                time: snapshot["time_ns"].as_i64().unwrap(),
                mesh_hz: 2,
                max_triangles: 1_000_000,
                voxel_triangle_quotas: None,
                max_texture_pixels: 16_777_216,
                raster_quotas: None,
                visible_paths: None,
            },
            &mut cache,
        )?;
        assert!(rows.iter().all(|row| row.reason.is_none()), "{rows:?}");
        let voxels = voxel(&rows, "/derived/voxel_grid");
        let boxes = voxel(&rows, "/derived/uniform_boxes");
        // Rate sampling can select a preceding source snapshot; validate against its
        // independently preserved intermediate rather than assuming cursor identity.
        let time = rows
            .iter()
            .find(|row| row.path == "/derived/voxel_grid")
            .unwrap()
            .sample_time;
        let original = snapshots
            .iter()
            .find(|row| row["time_ns"].as_i64() == Some(time))
            .unwrap();
        assert_eq!(
            voxels.meshes.source_cells,
            original["voxel_count"].as_u64().unwrap() as usize
        );
        assert_eq!(voxels.meshes.reduction_shift, 0);
        assert_eq!(boxes.meshes.source_cells, voxels.meshes.source_cells);
        assert!(cache.resident_bytes() <= 64 * 1024 * 1024);
        let raster = rows
            .iter()
            .find_map(|row| {
                if row.path == "/derived/occupancy_grid" {
                    if let Some(GridPayload::Raster(grid)) = &row.payload {
                        Some(grid)
                    } else {
                        None
                    }
                } else {
                    None
                }
            })
            .unwrap();
        let grid_time = rows
            .iter()
            .find(|row| row.path == "/derived/occupancy_grid")
            .unwrap()
            .sample_time;
        let original = snapshots
            .iter()
            .find(|row| row["time_ns"].as_i64() == Some(grid_time))
            .unwrap();
        let grid = std::fs::read(directory.join(original["grid"].as_str().unwrap()))?;
        let expected: Vec<u8> = grid
            .into_iter()
            .flat_map(|value| {
                crate::palettes::colormap_srgba(
                    crate::palettes::Colormap::RvizMap,
                    f32::from(value) / 255.,
                )
            })
            .collect();
        assert_eq!(raster.tiles.len(), 1);
        assert_eq!(raster.tiles[0].texture.body, expected);
    }
    assert!(
        manifest["snapshots"]
            .as_array()
            .unwrap()
            .iter()
            .any(|row| row["removed_cells"].as_u64().unwrap() > 0)
    );
    Ok(())
}

#[test]
fn aggregate_raster_budget_uses_real_static_precedence_and_temporal_residency() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("raster-aggregate-budget").memory()?;
    let format = c::ImageFormat::from_color_model([20, 20], ColorModel::L, ChannelDatatype::U8);
    rec.log_static("static", &a::GridMap::new(vec![1u8; 400], format, 0.1))?;
    rec.set_time_sequence("frame", 0);
    rec.log("dynamic", &a::GridMap::new(vec![2u8; 400], format, 0.1))?;
    rec.set_time_sequence("frame", 1);
    rec.log("dynamic", &a::GridMap::new(vec![3u8; 400], format, 0.1))?;
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for message in storage.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let mut request = GridRequest {
        store: &store,
        timeline: "frame",
        time: 30,
        mesh_hz: 2,
        max_triangles: 100,
        voxel_triangle_quotas: None,
        max_texture_pixels: 500,
        raster_quotas: None,
        visible_paths: None,
    };
    let candidates = hub.grid_raster_candidates_at(&request)?;
    assert_eq!(candidates.len(), 2);
    assert!(
        candidates
            .iter()
            .find(|c| c.path == "/static")
            .unwrap()
            .static_data
    );
    assert!(
        !candidates
            .iter()
            .find(|c| c.path == "/dynamic")
            .unwrap()
            .static_data
    );
    let rows = hub.grids_at(&request, &mut GridCache::default())?;
    let rasters: Vec<_> = rows
        .iter()
        .map(|row| match row.payload.as_ref().unwrap() {
            GridPayload::Raster(raster) => raster,
            _ => panic!(),
        })
        .collect();
    assert_eq!(
        rasters
            .iter()
            .find(|raster| !raster.temporal_overlap)
            .unwrap()
            .delivered_pixels,
        400
    );
    assert!(
        rasters
            .iter()
            .find(|raster| raster.temporal_overlap)
            .unwrap()
            .delivered_pixels
            < 400
    );
    assert!(
        rasters
            .iter()
            .map(|raster| raster.reserved_pixels)
            .sum::<usize>()
            <= 500
    );
    let quotas =
        std::collections::BTreeMap::from([("/static".into(), 400), ("/dynamic".into(), 100)]);
    request.raster_quotas = Some(&quotas);
    assert!(hub.grids_at(&request, &mut GridCache::default()).is_err());
    Ok(())
}

#[test]
fn static_data_with_dynamic_colors_and_colormaps_obeys_one_mesh_rate_grid() -> Result<()> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("grid-style-rate-grid").memory()?;
    rec.log_static("voxels", &a::VoxelGridMap::new([[0, 0, 0]], [1.; 3]))?;
    rec.log_static(
        "grid",
        &a::GridMap::new(
            vec![127u8],
            c::ImageFormat::from_color_model([1, 1], ColorModel::L, ChannelDatatype::U8),
            1.,
        ),
    )?;
    for frame in 0..30 {
        rec.set_time_sequence("frame", frame);
        rec.log(
            "voxels",
            &a::VoxelGridMap::update_fields().with_colors([(frame as u32) << 24 | 0xff]),
        )?;
        rec.log(
            "grid",
            &a::GridMap::update_fields().with_colormap(if frame % 2 == 0 {
                c::Colormap::Grayscale
            } else {
                c::Colormap::Turbo
            }),
        )?;
    }
    rec.flush_blocking()?;
    let mut hub = crate::StoreHub::default();
    for message in storage.take() {
        hub.ingest(&message)?;
    }
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let request = GridRequest {
        store: &store,
        timeline: "frame",
        time: 16,
        mesh_hz: 2,
        max_triangles: 100,
        voxel_triangle_quotas: None,
        max_texture_pixels: 100,
        raster_quotas: None,
        visible_paths: None,
    };
    let mut cache = GridCache::default();
    assert!(!hub.grid_raster_candidates_at(&request)?[0].static_data);
    assert!(!hub.grid_voxel_candidates_at(&request, &mut cache)?[0].static_data);
    let rows = hub.grids_at(&request, &mut cache)?;
    assert!(
        rows.iter()
            .all(|row| row.sample_time == 15 && row.source_hz > 29. && row.delivered_hz == 2.)
    );
    assert!(
        voxel(&rows, "/voxels").meshes.draws[0]
            .mesh
            .colours
            .iter()
            .all(|color| *color == [15, 0, 0, 255])
    );
    let raster = rows
        .iter()
        .find_map(|row| match &row.payload {
            Some(GridPayload::Raster(raster)) => Some(raster),
            _ => None,
        })
        .unwrap();
    assert_eq!(raster.colormap, c::Colormap::Turbo as u8);
    assert!(raster.temporal_overlap);
    Ok(())
}

#[test]
fn all_fourteen_pinned_yuv_and_bayer_formats_decode_the_entire_image() -> Result<()> {
    use re_sdk_types::encodings::PixelFormat as P;
    for pixel in [
        P::Y_U_V12_LimitedRange,
        P::NV12,
        P::YUY2,
        P::Y8_FullRange,
        P::Y_U_V24_LimitedRange,
        P::Y_U_V24_FullRange,
        P::Y8_LimitedRange,
        P::Y_U_V12_FullRange,
        P::Y_U_V16_LimitedRange,
        P::Y_U_V16_FullRange,
        P::BayerRGGB8,
        P::BayerBGGR8,
        P::BayerGBRG8,
        P::BayerGRBG8,
    ] {
        let format = c::ImageFormat::from_pixel_format([4, 4], pixel);
        let source = vec![128; crate::image_pixels::image_byte_length(&format)?];
        let (image, _, _, _, _) = rgba_raster(&format, &source, None, 16)?;
        let gray = if pixel.bayer_pattern().is_some() {
            188
        } else if pixel.is_limited_yuv_range() {
            130
        } else {
            128
        };
        assert_eq!((image.width, image.height), (4, 4));
        assert!(
            image
                .body
                .chunks_exact(4)
                .all(|pixel| pixel == [gray, gray, gray, 255]),
            "{pixel:?}: {:?}",
            image.body
        );
    }
    Ok(())
}

#[test]
fn all_fourteen_formats_match_independent_original_gpu_non_neutral_edge_pixels() -> Result<()> {
    use re_sdk_types::encodings::PixelFormat as P;
    let oracle: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../../tests/fixtures/image-formats/pinned-pixel-formats.json"
    ))?;
    for case in oracle["cases"].as_array().unwrap() {
        let name = case["format"].as_str().unwrap();
        let pixel = [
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
        .find(|pixel| format!("{pixel:?}") == name)
        .unwrap();
        let source: Vec<u8> = case["raw_bytes"]
            .as_array()
            .unwrap()
            .iter()
            .map(|value| value.as_u64().unwrap() as u8)
            .collect();
        let format = c::ImageFormat::from_pixel_format([4, 4], pixel);
        let (image, _, _, _, _) = rgba_raster(&format, &source, None, 16)?;
        assert_eq!(
            source.len(),
            crate::image_pixels::image_byte_length(&format)?
        );
        for (i, value) in case["rgba"].as_array().unwrap().iter().enumerate() {
            let mut expected = value.as_f64().unwrap();
            if case["value_space"] == "linear" && i % 4 != 3 {
                expected = if expected <= 0.0031308 {
                    expected * 12.92
                } else {
                    1.055 * expected.powf(1. / 2.4) - 0.055
                };
            }
            let expected = (expected.clamp(0., 1.) * 255.).round() as i32;
            assert!(
                (i32::from(image.body[i]) - expected).abs() <= 1,
                "{name} component{i}: {} != {expected}",
                image.body[i]
            );
        }
    }
    Ok(())
}
#[test]
fn planar444_uses_renderer_three_planes_not_sdk_four_plane_estimate() -> Result<()> {
    use re_sdk_types::encodings::PixelFormat as P;
    for pixel in [P::Y_U_V24_FullRange, P::Y_U_V24_LimitedRange] {
        let format = c::ImageFormat::from_pixel_format([4, 4], pixel);
        assert_eq!(format.num_bytes(), 64); // Pinned SDK bug is independent from renderer contract.
        assert_eq!(crate::image_pixels::image_byte_length(&format)?, 48);
        assert!(rgba_raster(&format, &[128; 48], None, 16).is_ok());
        assert!(rgba_raster(&format, &[128; 64], None, 16).is_err());
        assert!(rgba_raster(&format, &[128; 47], None, 16).is_err());
    }
    Ok(())
}

#[test]
fn grid_first_pose_precedes_local_grid_pose_and_boxes_remain_zip_clamp() -> Result<()> {
    let mut hub = hub()?;
    let store = hub
        .catalog()
        .into_iter()
        .find(|r| r.recording)
        .unwrap()
        .store_id;
    let request = GridRequest {
        store: &store,
        timeline: "frame",
        time: 0,
        mesh_hz: 2,
        max_triangles: 1000,
        voxel_triangle_quotas: None,
        max_texture_pixels: 1024,
        raster_quotas: None,
        visible_paths: None,
    };
    let first = [0., 1., 0., -1., 0., 0., 0., 0., 1., 7., 0., 0.];
    let mut ignored = first;
    ignored[9] = 999.;
    let mut options = crate::pose_options::GeometryOptions {
        canonical_meshes: true,
        ..Default::default()
    };
    for path in ["/world/voxels", "/world/grid", "/world/boxes"] {
        options.poses.insert(path.into(), vec![first, ignored]);
    }
    let mut cache = GridCache::new(2 * 1024 * 1024);
    let candidates = hub.grid_voxel_candidates_at_with_options(&request, &mut cache, &options)?;
    assert!(candidates.iter().all(|v| v.path != "/world/boxes"));
    let entities = hub.grids_at_with_options(&request, &mut cache, &options)?;
    assert!(entities.iter().all(|v| v.path != "/world/boxes"));
    let value = voxel(&entities, "/world/voxels");
    assert_eq!(&value.root_from_grid[9..], &[15., 21., 33.]);
    // Grid-local 90 degree rotation follows the first instance's rotation.
    assert!((value.root_from_grid[0] + 1.).abs() < 1e-6);
    let legacy = hub.grids_at(&request, &mut cache)?;
    assert!(legacy.iter().any(|v| v.path == "/world/boxes"));
    options.poses.insert("/world/boxes".into(), vec![]);
    assert!(
        hub.grid_voxel_candidates_at_with_options(&request, &mut cache, &options)?
            .iter()
            .any(|v| v.path == "/world/boxes")
    );
    Ok(())
}
