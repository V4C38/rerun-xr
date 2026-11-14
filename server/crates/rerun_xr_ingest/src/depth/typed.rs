//! Calibrated cloud and scalar panel extraction share one sampled, lossless source tile.
use super::*;
use crate::depth_decode::ScalarDecoded;
use rerun_xr_protocol::depth::ScalarDepthTile;

pub struct DepthPanel {
    pub tile: ScalarDepthTile,
    pub projection: Option<Projection>,
    pub cloud_reason: Option<String>,
    pub presentation_reason: Option<String>,
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub source_pixels: usize,
    pub source_format: String,
    pub source_meter: f64,
    pub invalid_samples: usize,
    pub source_resolution: [u32; 2],
    pub sample_origin: [u32; 2],
    pub sample_stride: u32,
    pub filter: u8,
    pub opacity: f32,
    pub draw_order: f32,
    /// Raw source scalar units, before conversion to metres.
    pub source_range: [f64; 2],
    pub finite_range: [f64; 2],
    pub colormap: u8,
    /// Column-major affine from original image pixels to image-space presentation pixels.
    pub image_from_pixel: [f32; 6],
    pub camera_path: Option<String>,
    /// Calibration association at the original depth row, independent of cursor TF.
    pub registration_camera_path: Option<String>,
    pub registration_image_from_pixel: [f32; 6],
}
pub struct TypedCameraEntity {
    pub path: String,
    pub archetypes: Vec<String>,
    pub panel: Option<DepthPanel>,
    pub frustum: Option<LineTile>,
    pub pinhole: Option<Projection>,
    pub reason: Option<String>,
}
pub(super) fn pinhole_frame(
    recording: &Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> TransformFrameIdHash {
    let query = crate::transform_clock::query_for(query, path);
    let component = a::Pinhole::descriptor_child_frame().component;
    recording
        .db
        .latest_at(&query, path, [component])
        .component_batch::<c::TransformFrameId>(component)
        .and_then(|v| v.first().map(TransformFrameIdHash::new))
        .unwrap_or_else(|| TransformFrameIdHash::from_entity_path(path))
}
pub(crate) fn camera_path(
    recording: &Recording,
    query: &LatestAtQuery,
    forest: &TransformForest,
    frame: TransformFrameIdHash,
) -> Option<EntityPath> {
    let root = forest.root_from_frame(frame)?.root;
    let intrinsics = a::Pinhole::descriptor_image_from_camera().component;
    recording
        .db
        .sorted_entity_paths()
        .find(|path| {
            pinhole_frame(recording, query, path) == root
                && recording
                    .db
                    .latest_at(
                        &crate::transform_clock::query_for(query, path),
                        path,
                        [intrinsics],
                    )
                    .component_batch_raw(intrinsics)
                    .is_some_and(|v| !v.is_empty())
        })
        .cloned()
}
/// Only image-space affine transforms belong in the scalar panel. The cloud deliberately
/// uses the pinhole root instead. Reject nonplanar transforms instead of silently flattening.
pub(crate) fn image_affine(
    forest: &TransformForest,
    frame: TransformFrameIdHash,
) -> Result<[f32; 6]> {
    let Some(transform) = forest.root_from_frame(frame) else {
        return Ok([1., 0., 0., 1., 0., 0.]);
    };
    let m = transform.target_from_source.to_cols_array();
    ensure!(
        m.iter().all(|v| v.is_finite())
            && m[2].abs() < 1e-9
            && m[5].abs() < 1e-9
            && m[11].abs() < 1e-9,
        "Image-space transform is nonplanar or nonfinite"
    );
    let affine = [
        m[0] as f32,
        m[1] as f32,
        m[3] as f32,
        m[4] as f32,
        m[9] as f32,
        m[10] as f32,
    ];
    ensure!(
        affine.iter().all(|v| v.is_finite()),
        "Image-space affine overflows F32"
    );
    Ok(affine)
}
fn scalar_source(
    recording: &Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
    encoded: bool,
) -> Result<(ScalarDecoded, [f64; 2], u8, f32)> {
    let (buffer, format, media, meter, range, colormap, fill) = if encoded {
        (
            a::EncodedDepthImage::descriptor_blob().component,
            a::DepthImage::descriptor_format().component,
            a::EncodedDepthImage::descriptor_media_type().component,
            a::EncodedDepthImage::descriptor_meter().component,
            a::EncodedDepthImage::descriptor_depth_range().component,
            a::EncodedDepthImage::descriptor_colormap().component,
            a::EncodedDepthImage::descriptor_point_fill_ratio().component,
        )
    } else {
        (
            a::DepthImage::descriptor_buffer().component,
            a::DepthImage::descriptor_format().component,
            a::EncodedDepthImage::descriptor_media_type().component,
            a::DepthImage::descriptor_meter().component,
            a::DepthImage::descriptor_depth_range().component,
            a::DepthImage::descriptor_colormap().component,
            a::DepthImage::descriptor_point_fill_ratio().component,
        )
    };
    let latest = recording.db.latest_at(
        query,
        path,
        [buffer, format, media, meter, range, colormap, fill],
    );
    let meters = latest
        .component_batch::<c::DepthMeter>(meter)
        .unwrap_or_default();
    ensure!(meters.len() <= 1, "Depth meter must be singular");
    let meter = meters.first().map(|v| f64::from(v.0.0)).unwrap_or(1000.);
    let mut decoded = if encoded {
        let blobs = latest
            .component_batch::<c::Blob>(buffer)
            .context("Missing encoded depth buffer")?;
        ensure!(blobs.len() == 1, "Encoded depth buffer must be singular");
        let media = latest
            .component_batch::<c::MediaType>(media)
            .unwrap_or_default();
        ensure!(media.len() <= 1, "Depth media type must be singular");
        crate::depth_decode::encoded_scalar(
            &blobs[0].0,
            media.first().map(|v| v.0.as_str()),
            meter,
        )?
    } else {
        let formats = latest
            .component_batch::<c::ImageFormat>(format)
            .context("Missing depth image format")?;
        ensure!(formats.len() == 1, "Depth image format must be singular");
        let buffers = latest
            .component_batch::<c::ImageBuffer>(buffer)
            .context("Missing depth buffer")?;
        ensure!(buffers.len() == 1, "Depth buffer must be singular");
        crate::depth_decode::raw_scalar(&buffers[0].0, &formats[0], meter)?
    };
    if meters.is_empty()
        && ((!encoded
            && matches!(
                decoded.datatype,
                rerun_xr_protocol::depth::ScalarDatatype::F16
                    | rerun_xr_protocol::depth::ScalarDatatype::F32
                    | rerun_xr_protocol::depth::ScalarDatatype::F64
            ))
            || decoded.format == "rvl-inverse-f32")
    {
        // re_component_fallbacks uses metres for floating images and millimetres
        // for integer images when no DepthMeter is logged.
        decoded.meter = 1.;
        decoded.invalid = (0..decoded.width * decoded.height)
            .filter(|&i| {
                let z = decoded.value(i);
                !(z > 0. && z < f64::from(f32::MAX))
            })
            .count();
    }
    let colors = latest
        .component_batch::<c::Colormap>(colormap)
        .unwrap_or_default();
    ensure!(colors.len() <= 1, "Depth colormap must be singular");
    let color = colors.first().copied().unwrap_or_default() as u8;
    ensure!((1..=12).contains(&color), "Unknown depth colormap");
    let ranges = latest
        .component_batch::<c::ValueRange>(range)
        .unwrap_or_default();
    ensure!(ranges.len() <= 1, "Depth range must be singular");
    let range = ranges
        .first()
        .map(|v| v.0.0)
        .unwrap_or([0., decoded.finite_range[1]]);
    ensure!(
        range.iter().all(|v| v.is_finite()),
        "Nonfinite depth color range"
    );
    // Equal and descending finite ranges are meaningful upstream; the shader owns
    // normalization/clamping (including the constant-image case).
    let fills = latest
        .component_batch::<c::FillRatio>(fill)
        .unwrap_or_default();
    ensure!(fills.len() <= 1, "Depth fill ratio must be singular");
    let fill = fills.first().map(|v| v.0.0).unwrap_or(1.);
    ensure!(
        fill.is_finite() && fill >= 0.,
        "Depth fill ratio must be finite and nonnegative"
    );
    Ok((decoded, range, color, fill))
}
fn panel(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: Sample,
    max_pixels: usize,
    encoded: bool,
    presentation: (i64, bool),
) -> Result<DepthPanel> {
    // Query time returned by sampling is a grid cursor; resolve the actual source row
    // before querying its calibration and pairing RGB.
    let component = if encoded {
        a::EncodedDepthImage::descriptor_blob().component
    } else {
        a::DepthImage::descriptor_buffer().component
    };
    let at = recording
        .db
        .latest_at(&LatestAtQuery::new(name, sampled.time), path, [component]);
    let actual_time = at
        .get(component)
        .and_then(|chunk| chunk.index(Some(&name)))
        .map(|(t, _)| {
            if t == re_log_types::TimeInt::STATIC {
                sampled.time
            } else {
                t.as_i64()
            }
        })
        .unwrap_or(sampled.time);
    let query = LatestAtQuery::new(name, actual_time);
    let source_forest = TransformForest::new(&recording.db, &recording.transforms, &query);
    let source_frame = crate::robotics::source_frame(&recording.db, &query, path);
    let registration_camera_path =
        camera_path(recording, &query, &source_forest, source_frame).map(|p| p.to_string());
    let registration_image_from_pixel =
        image_affine(&source_forest, source_frame).unwrap_or([f32::NAN; 6]);
    let cursor_query = LatestAtQuery::new(name, presentation.0);
    let forest = TransformForest::new(&recording.db, &recording.transforms, &cursor_query);
    let (source, source_range, colormap, fill) = scalar_source(recording, &query, path, encoded)?;
    let (filter_component, order_component) = if encoded {
        (
            a::EncodedDepthImage::descriptor_magnification_filter().component,
            a::EncodedDepthImage::descriptor_draw_order().component,
        )
    } else {
        (
            a::DepthImage::descriptor_magnification_filter().component,
            a::DepthImage::descriptor_draw_order().component,
        )
    };
    let style = recording
        .db
        .latest_at(&query, path, [filter_component, order_component]);
    let filters = style
        .component_batch::<c::MagnificationFilter>(filter_component)
        .unwrap_or_default();
    ensure!(filters.len() <= 1, "Depth filter must be singular");
    let filter = filters.first().copied().unwrap_or_default() as u8;
    let orders = style
        .component_batch::<c::DrawOrder>(order_component)
        .unwrap_or_default();
    ensure!(orders.len() <= 1, "Depth draw order must be singular");
    let draw_order = orders.first().map(|v| v.0.0).unwrap_or(-20.);
    ensure!(draw_order.is_finite(), "Depth draw order must be finite");
    let frame = crate::robotics::source_frame(&recording.db, &cursor_query, path);
    let camera_path = camera_path(recording, &cursor_query, &forest, frame);
    let (image_from_pixel, presentation_reason) = match image_affine(&forest, frame) {
        Ok(a) => (a, None),
        Err(e) => ([1., 0., 0., 1., 0., 0.], Some(e.to_string())),
    };
    let mut stride = ((source.width * source.height) as f64 / max_pixels as f64)
        .sqrt()
        .ceil()
        .max(1.) as usize;
    while source.width.div_ceil(stride) * source.height.div_ceil(stride) > max_pixels
        || source.width.div_ceil(stride) > 4096
        || source.height.div_ceil(stride) > 4096
    {
        stride += 1;
    }
    let tile = source.reduce(stride)?;
    tile.encode()?;
    let projection = (|| -> Result<Option<Projection>> {
        if !presentation.1 {
            return Ok(None);
        }
        let mut p = camera(&forest, frame)?;
        p.camera_path = camera_path
            .as_ref()
            .context("Pinhole source entity is unresolved")?
            .to_string();
        p.point_radius_scale = if p.resolution[1] > 0. {
            p.resolution[1] / source.height as f32
        } else {
            1. / source.height as f32
        };
        p.intrinsics = p.intrinsics.map(|v| v / stride as f32);
        p.depth_range = source_range.map(|v| (v / source.meter) as f32);
        p.colormap = colormap;
        p.point_fill_ratio = fill;
        p.source_resolution = [source.width as u32, source.height as u32];
        p.sample_origin = [0, 0];
        p.sample_stride = stride as u32;
        p.resolution = [f32::from(tile.width), f32::from(tile.height)];
        let copy = p.clone();
        let mut positions = Vec::new();
        for i in 0..usize::from(tile.width) * usize::from(tile.height) {
            let source_index = tile
                .source_indices
                .as_ref()
                .map(|v| v[i] as usize)
                .unwrap_or(i);
            let z = source.value(source_index) / source.meter;
            if z > 0. && z < f64::from(f32::MAX) {
                positions.push(world(
                    &copy,
                    (source_index % source.width) as f32 / stride as f32,
                    (source_index / source.width) as f32 / stride as f32,
                    z as f32,
                ));
            }
        }
        ensure!(
            !positions.is_empty(),
            "Depth image has no cloud-valid samples"
        );
        ensure!(
            p.depth_range.iter().all(|v| v.is_finite()),
            "Depth color range overflows cloud F32 representation"
        );
        bounds(&mut p, positions.into_iter())?;
        Ok(Some(p))
    })();
    let (projection, cloud_reason) = if presentation.1 {
        match projection {
            Ok(p) => (p, None),
            Err(e) => (None, Some(e.to_string())),
        }
    } else {
        (None, None)
    };
    Ok(DepthPanel {
        tile,
        projection,
        cloud_reason,
        sample_time: actual_time,
        source_hz: sampled.source_hz,
        delivered_hz: sampled.delivered_hz,
        source_pixels: source.width * source.height,
        source_format: source.format,
        source_meter: source.meter,
        invalid_samples: source.invalid,
        source_resolution: [source.width as u32, source.height as u32],
        sample_origin: [0, 0],
        sample_stride: stride as u32,
        filter,
        opacity: 1.,
        draw_order,
        source_range,
        finite_range: source.finite_range,
        colormap,
        image_from_pixel,
        presentation_reason,
        camera_path: camera_path.map(|p| p.to_string()),
        registration_camera_path,
        registration_image_from_pixel,
    })
}
pub struct DepthHistory {
    pub panels: Vec<DepthPanel>,
    pub reasons: Vec<String>,
}
impl StoreHub {
    /// Original selected scalar rows with sample-time calibration and current-cursor camera TF.
    #[allow(clippy::too_many_arguments)]
    pub fn depth_history(
        &mut self,
        store: &str,
        timeline: &str,
        cursor: i64,
        path: &str,
        window: [i64; 2],
        cap: u32,
        max_pixels: usize,
        maximum: usize,
    ) -> Result<DepthHistory> {
        ensure!(
            (1..=10).contains(&cap)
                && (1..=rerun_xr_protocol::depth::MAX_SCALAR_DEPTH_PIXELS).contains(&max_pixels),
            "Invalid depth history admission"
        );
        let mut samples = Vec::new();
        for (encoded, component) in [
            (false, a::DepthImage::descriptor_buffer().component),
            (true, a::EncodedDepthImage::descriptor_blob().component),
        ] {
            let plan = self.history_plan(
                store, timeline, cursor, path, component, window, cap, maximum,
            )?;
            for sample in plan.samples {
                samples.push((
                    sample.time,
                    sample.row_id,
                    encoded,
                    plan.source_hz,
                    plan.delivered_hz,
                ));
            }
        }
        samples.sort_by_key(|sample| (sample.0, sample.1));
        ensure!(
            samples.len() <= maximum,
            "Depth history exceeds selected row admission"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown depth history recording")?;
        let timelines = recording.query_timelines();
        let name = *timelines
            .keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown depth history timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let path = EntityPath::from(path);
        let mut panels = Vec::new();
        let mut reasons = Vec::new();
        let mut bytes = 0usize;
        for (time, _, encoded, source_hz, delivered_hz) in samples {
            match panel(
                recording,
                name,
                &path,
                Sample {
                    time,
                    source_hz,
                    delivered_hz,
                },
                max_pixels,
                encoded,
                (cursor, true),
            ) {
                Ok(sample) => {
                    if sample.projection.is_none()
                        && reasons.len() < 16
                        && let Some(reason) = &sample.cloud_reason
                    {
                        reasons.push(reason.clone());
                    }
                    bytes = bytes
                        .checked_add(
                            sample.tile.values.len()
                                + sample
                                    .tile
                                    .source_indices
                                    .as_ref()
                                    .map_or(0, |indices| indices.len() * 4),
                        )
                        .context("Depth history residency overflow")?;
                    ensure!(
                        bytes <= 64 * 1024 * 1024,
                        "Depth history exceeds64MiBCPU admission; narrow visible range"
                    );
                    panels.push(sample);
                }
                Err(error) => {
                    if reasons.len() < 16 {
                        reasons.push(error.to_string());
                    }
                }
            }
        }
        Ok(DepthHistory { panels, reasons })
    }
}
impl StoreHub {
    pub fn cameras_at_typed(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_pixels: usize,
        excluded: &BTreeSet<String>,
    ) -> Result<Vec<TypedCameraEntity>> {
        self.cameras_at_typed_for_views(store, timeline, time, cap, max_pixels, excluded, true)
    }
    #[allow(clippy::too_many_arguments)] // View admission is independent of source sampling.
    pub fn cameras_at_typed_for_views(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_pixels: usize,
        excluded: &BTreeSet<String>,
        include_spatial: bool,
    ) -> Result<Vec<TypedCameraEntity>> {
        ensure!(
            (1..=10).contains(&cap)
                && (1..=rerun_xr_protocol::depth::MAX_SCALAR_DEPTH_PIXELS).contains(&max_pixels),
            "Invalid depth cap or pixel budget"
        );
        let (_, recording) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.query_timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        recording
            .transforms
            .ensure_timeline_is_initialized(recording.db.storage_engine().store(), name);
        let request = SamplingQuery {
            rate_class: "depth",
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        let query = LatestAtQuery::new(name, time);
        let raw = a::DepthImage::descriptor_buffer().component;
        let encoded = a::EncodedDepthImage::descriptor_blob().component;
        let k = a::Pinhole::descriptor_image_from_camera().component;
        let mut result = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if excluded.contains(&path.to_string()) {
                continue;
            }
            let latest = recording.db.latest_at(&query, path, [raw, encoded, k]);
            let raw_present = latest
                .component_batch_raw(raw)
                .is_some_and(|v| !v.is_empty());
            let encoded_present = latest
                .component_batch_raw(encoded)
                .is_some_and(|v| !v.is_empty());
            let pinhole = latest.component_batch_raw(k).is_some_and(|v| !v.is_empty());
            if !(raw_present || encoded_present || pinhole) {
                continue;
            }
            let mut entity = TypedCameraEntity {
                path: path.to_string(),
                archetypes: Vec::new(),
                panel: None,
                frustum: None,
                pinhole: None,
                reason: None,
            };
            if raw_present || encoded_present {
                let decoded = (|| -> Result<DepthPanel> {
                    ensure!(
                        !(raw_present && encoded_present),
                        "Conflicting raw and encoded depth on the same entity"
                    );
                    let sampled = sample(
                        recording,
                        &request,
                        path,
                        if encoded_present { encoded } else { raw },
                    )?
                    .context("Depth unavailable at sampled cursor")?;
                    panel(
                        recording,
                        name,
                        path,
                        sampled,
                        max_pixels,
                        encoded_present,
                        (time, include_spatial),
                    )
                })();
                match decoded {
                    Ok(p) => entity.panel = Some(p),
                    Err(e) => entity.reason = Some(e.to_string()),
                }
                entity.archetypes.push(
                    if encoded_present {
                        "rerun.archetypes.EncodedDepthImage"
                    } else {
                        "rerun.archetypes.DepthImage"
                    }
                    .into(),
                );
            }
            if pinhole {
                entity.archetypes.push("rerun.archetypes.Pinhole".into());
                if include_spatial {
                    let forest = TransformForest::new(&recording.db, &recording.transforms, &query);
                    let extracted = (|| -> Result<(Projection, LineTile)> {
                        let mut p = camera(&forest, pinhole_frame(recording, &query, path))?;
                        p.camera_path = path.to_string();
                        let (w, h, d) = plane_size(recording, &query, path)?;
                        p.resolution = [w, h];
                        p.image_plane_distance = d;
                        let origin = p.root_from_rdf[9..].try_into()?;
                        let corners = rectangle(&p, w, h, d);
                        let strips = (0..4)
                            .flat_map(|i| {
                                [
                                    vec![origin, corners[i]],
                                    vec![corners[i], corners[(i + 1) % 4]],
                                ]
                            })
                            .collect::<Vec<_>>();
                        bounds(&mut p, strips.iter().flatten().copied())?;
                        let color_component = a::Pinhole::descriptor_color().component;
                        let radius_component = a::Pinhole::descriptor_line_width().component;
                        let settings = recording.db.latest_at(
                            &query,
                            path,
                            [color_component, radius_component],
                        );
                        let colors = settings
                            .component_batch::<c::Color>(color_component)
                            .unwrap_or_default();
                        ensure!(colors.len() <= 1, "Pinhole color must be singular");
                        let color = colors
                            .first()
                            .map(|v| v.0.0.to_be_bytes())
                            .unwrap_or([100, 170, 255, 255]);
                        let (radius, screen_space) = crate::robotics::uniform_radius(
                            &settings
                                .component_batch::<c::Radius>(radius_component)
                                .unwrap_or_default(),
                        )?;
                        let colours = vec![color; strips.len()];
                        let tile = LineTile {
                            radii: None,
                            strips,
                            colours,
                            radius,
                            screen_space,
                        };
                        Ok((p, tile))
                    })();
                    match extracted {
                        Ok((p, t)) => {
                            entity.pinhole = Some(p);
                            entity.frustum = Some(t);
                        }
                        Err(e) => {
                            if entity.reason.is_none() {
                                entity.reason = Some(e.to_string());
                            }
                        }
                    }
                }
            }
            result.push(entity);
        }
        Ok(result)
    }
}

/// Synthetic temporal RGB-D fixture for independent protocol/rate regressions.
/// This is never authentic-recording demo evidence.
pub fn typed_rate_fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (rec, storage) = re_sdk::RecordingStreamBuilder::new("typed_rgbd_rate_fixture").memory()?;
    rec.log_static(
        "camera",
        &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
    )?;
    for frame in 0..=60u16 {
        rec.set_time(
            "recording",
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(
                1_700_000_000_000_000_001 + i64::from(frame) * 33_333_333,
            ),
        );
        let depth = [1000 + frame, 2000 + frame, 3000 + frame, 4000 + frame]
            .into_iter()
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        rec.log(
            "camera/depth",
            &a::DepthImage::from_gray16(depth, [2, 2]).with_meter(1000.),
        )?;
        rec.log(
            "camera/rgb",
            &a::Image::from_rgb24([frame as u8, 255 - frame as u8, 40].repeat(4), [2, 2]),
        )?;
    }
    rec.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk::RecordingStreamBuilder;
    fn ingest(messages: Vec<re_log_msg::LogMsg>) -> Result<(StoreHub, String)> {
        let mut h = StoreHub::default();
        for m in messages {
            h.ingest(&m)?;
        }
        let id = h
            .recordings
            .keys()
            .find(|id| id.is_recording())
            .unwrap()
            .to_string();
        Ok((h, id))
    }
    #[test]
    fn offline_ten_hertz_depth_is_supported_by_scalar_cloud_and_history_readers() -> Result<()> {
        let (mut hub, id) = ingest(crate::depth::fixture()?)?;
        let excluded = BTreeSet::new();
        let typed = hub.cameras_at_typed(&id, "frame", 20, 10, 76800, &excluded)?;
        assert!(typed.iter().any(|camera| camera.panel.is_some()));
        let legacy = hub.cameras_at(&id, "frame", 20, 10, 76800, &excluded)?;
        assert!(legacy.iter().any(|camera| camera.depth.is_some()));
        let history = hub.depth_history(
            &id, "frame", 20, "/world/camera/depth", [10, 20], 10, 76800, 64,
        )?;
        assert!(!history.panels.is_empty());
        assert!(
            hub.cameras_at_typed(&id, "frame", 20, 11, 76800, &excluded)
                .is_err()
        );
        assert!(
            hub.cameras_at(&id, "frame", 20, 11, 76800, &excluded)
                .is_err()
        );
        assert!(
            hub.depth_history(
                &id, "frame", 20, "/world/camera/depth", [10, 20], 11, 76800, 64,
            )
            .is_err()
        );
        Ok(())
    }
    #[test]
    fn offline_full_scalar_grid_preserves_source_pixels_without_reducing_legacy_limits() -> Result<()> {
        let (recording, storage) = RecordingStreamBuilder::new("full-offline-depth-grid").memory()?;
        recording.set_time_sequence("frame", 0);
        recording.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([400., 400.], [640., 360.]),
        )?;
        let original = (0..230_400).flat_map(|_| 1000_u16.to_le_bytes()).collect::<Vec<_>>();
        recording.log(
            "camera/depth",
            &a::DepthImage::from_gray16(original.clone(), [640, 360]).with_meter(1000.),
        )?;
        recording.flush_blocking()?;
        let (mut hub, id) = ingest(storage.take())?;
        let excluded = BTreeSet::new();
        let scene = hub.cameras_at_typed(&id, "frame", 0, 10, 230_400, &excluded)?;
        let panel = scene.iter().find_map(|camera| camera.panel.as_ref()).unwrap();
        assert_eq!((panel.tile.width, panel.tile.height), (640, 360));
        assert_eq!(panel.sample_stride, 1);
        assert!(panel.tile.source_indices.is_none());
        assert_eq!(panel.tile.values, original);
        assert!(hub.cameras_at_typed(&id, "frame", 0, 10, 230_401, &excluded).is_err());
        assert!(hub.cameras_at(&id, "frame", 0, 5, 230_400, &excluded).is_err());
        Ok(())
    }
    #[test]
    fn same_entity_depth_and_pinhole_and_orphan_panels_are_independent() -> Result<()> {
        let (rec, storage) = RecordingStreamBuilder::new("same-and-orphan-depth").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([3., 4.], [8., 6.]),
        )?;
        rec.log(
            "camera",
            &a::DepthImage::from_gray16(
                [1000u16, 2000, 3000, 4000]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect::<Vec<_>>(),
                [2, 2],
            )
            .with_meter(1000.),
        )?;
        rec.log(
            "orphan",
            &a::DepthImage::from_gray16(
                [0u16, 1000, 2000, 3000]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect::<Vec<_>>(),
                [2, 2],
            )
            .with_meter(1000.),
        )?;
        rec.flush_blocking()?;
        let (mut h, id) = ingest(storage.take())?;
        let entities = h.cameras_at_typed(&id, "frame", 0, 5, 76800, &BTreeSet::new())?;
        let camera = entities.iter().find(|e| e.path == "/camera").unwrap();
        assert!(camera.reason.is_none());
        assert!(camera.frustum.is_some());
        let p = camera.panel.as_ref().unwrap();
        assert!(p.projection.is_some());
        assert_eq!(p.source_resolution, [2, 2]);
        assert_eq!(p.projection.as_ref().unwrap().intrinsics, [3., 4., 4., 3.]);
        let orphan = entities
            .iter()
            .find(|e| e.path == "/orphan")
            .unwrap()
            .panel
            .as_ref()
            .unwrap();
        assert!(orphan.projection.is_none());
        assert!(orphan.cloud_reason.as_ref().unwrap().contains("Pinhole"));
        assert_eq!(
            orphan.tile.values,
            [0u16, 1000, 2000, 3000]
                .into_iter()
                .flat_map(u16::to_le_bytes)
                .collect::<Vec<_>>()
        );
        Ok(())
    }
    #[test]
    fn descendant_affine_moves_panel_but_never_cloud_rays() -> Result<()> {
        let (rec, storage) = RecordingStreamBuilder::new("image-affine-depth").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
        )?;
        rec.log_static(
            "camera/depth",
            &a::Transform3D::from_translation([11., 7., 0.]),
        )?;
        rec.log(
            "camera/depth",
            &a::DepthImage::from_gray16(
                [1000u16; 4]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect::<Vec<_>>(),
                [2, 2],
            )
            .with_meter(1000.),
        )?;
        rec.flush_blocking()?;
        let (mut h, id) = ingest(storage.take())?;
        let entities = h.cameras_at_typed(&id, "frame", 0, 5, 76800, &BTreeSet::new())?;
        let p = entities
            .iter()
            .find(|e| e.path == "/camera/depth")
            .unwrap()
            .panel
            .as_ref()
            .unwrap();
        assert_eq!(p.image_from_pixel, [1., 0., 0., 1., 11., 7.]);
        let projection = p.projection.as_ref().unwrap();
        assert_eq!(world(projection, 1., 1., 1.), [0., 0., 1.]);
        Ok(())
    }
    #[test]
    #[ignore = "requires authentic TUM recording on external SSD"]
    fn authentic_tum_registration_matches_original_png_oracle() -> Result<()> {
        let (mut hub, _) = crate::source::load(
            "/Volumes/M2_EXT_1/Development/Datasets/m2/tum-fr3-sitting-xyz.rrd",
            std::time::Duration::from_secs(120),
            false,
        )?;
        let id = hub
            .catalog()
            .iter()
            .find(|s| s.recording)
            .unwrap()
            .store_id
            .clone();
        let first = 1341845820751874000i64;
        let last = 1341845863316245000i64;
        let mut seen = std::collections::BTreeMap::new();
        for cursor in [
            first,
            first + 7_000_000_000,
            last,
            first + 20_000_000_000,
            first,
            last,
            first + 7_000_000_000,
        ] {
            let entities =
                hub.cameras_at_typed(&id, "recording", cursor, 5, 76800, &BTreeSet::new())?;
            let panel = entities
                .iter()
                .find(|e| e.path == "/camera/depth")
                .unwrap()
                .panel
                .as_ref()
                .unwrap();
            assert!(panel.cloud_reason.is_none(), "{:?}", panel.cloud_reason);
            assert_eq!(panel.source_resolution, [640, 480]);
            assert_eq!(panel.sample_stride, 2);
            assert_eq!(panel.source_meter, 5000.);
            let bytes = panel.tile.encode()?;
            if let Some(old) = seen.insert(panel.sample_time, bytes.clone()) {
                assert_eq!(old, bytes);
            }
            let color = hub
                .registered_color_at(
                    &id,
                    "recording",
                    panel.sample_time,
                    "/camera",
                    panel.source_resolution,
                    panel.registration_image_from_pixel,
                    307200,
                    34_000_000,
                )?
                .context("Authentic RGB pairing missing")?;
            assert!(
                (i128::from(color.sample_time) - i128::from(panel.sample_time)).abs() <= 34_000_000
            );
            if cursor == first {
                assert_eq!(panel.sample_time, first);
                let at = 120 * 320 + 160;
                assert_eq!(
                    u16::from_le_bytes(panel.tile.values[at * 2..at * 2 + 2].try_into()?),
                    14790
                );
                assert_eq!(panel.tile.source_indices.as_ref().unwrap()[at], 153921);
                let image = image::load_from_memory(&color.tile.unwrap().body)?.to_rgb8();
                assert_eq!(image.get_pixel(321, 240).0, [160, 131, 117]);
            }
        }
        Ok(())
    }

    #[test]
    fn named_camera_frame_and_clear_seek_preserve_panel_lifetimes() -> Result<()> {
        let (rec, storage) = RecordingStreamBuilder::new("named-depth").memory()?;
        rec.log_static(
            "camera_model",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.])
                .with_parent_frame("tf#/")
                .with_child_frame("camera_pixels"),
        )?;
        rec.log_static(
            "independent_depth",
            &a::CoordinateFrame::new("camera_pixels"),
        )?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "independent_depth",
            &a::DepthImage::from_gray16(
                [1000u16; 4]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect::<Vec<_>>(),
                [2, 2],
            ),
        )?;
        rec.set_time_sequence("frame", 1);
        rec.log("independent_depth", &a::Clear::flat())?;
        rec.set_time_sequence("frame", 2);
        rec.log(
            "independent_depth",
            &a::DepthImage::from_gray16(
                [2000u16; 4]
                    .into_iter()
                    .flat_map(u16::to_le_bytes)
                    .collect::<Vec<_>>(),
                [2, 2],
            ),
        )?;
        rec.flush_blocking()?;
        let (mut hub, id) = ingest(storage.take())?;
        for cursor in [0, 1, 2, 0, 2, 1] {
            let entities =
                hub.cameras_at_typed(&id, "frame", cursor, 5, 76800, &BTreeSet::new())?;
            let depth = entities.iter().find(|e| e.path == "/independent_depth");
            if cursor == 1 {
                assert!(depth.is_none());
                continue;
            }
            let p = depth.unwrap().panel.as_ref().unwrap();
            assert_eq!(p.camera_path.as_deref(), Some("/camera_model"));
            assert!(p.projection.is_some(), "{:?}", p.cloud_reason);
            assert_eq!(
                p.tile.values[0..2],
                if cursor == 0 { 1000u16 } else { 2000u16 }.to_le_bytes()
            );
        }
        Ok(())
    }
    #[test]
    fn typed_defaults_match_raw_and_encoded_component_fallbacks() -> Result<()> {
        let (rec, storage) = RecordingStreamBuilder::new("depth-defaults").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "float",
            &a::DepthImage::from_data_type_and_bytes(
                0.0001f32.to_le_bytes().to_vec(),
                [1, 1],
                re_sdk_types::encodings::ChannelDatatype::F32,
            )
            .with_point_fill_ratio(0.),
        )?;
        rec.log(
            "integer",
            &a::DepthImage::from_gray16(1000u16.to_le_bytes().to_vec(), [1, 1]),
        )?;
        rec.log(
            "encoded_float",
            &a::EncodedDepthImage::new(
                include_bytes!("../../../../../tests/fixtures/depth-formats/f32.tiff").to_vec(),
            ),
        )?;
        rec.log(
            "inverse",
            &a::EncodedDepthImage::new(
                include_bytes!("../../../../../tests/fixtures/depth-formats/inverse.rvl").to_vec(),
            )
            .with_media_type(c::MediaType::from("application/rvl")),
        )?;
        rec.flush_blocking()?;
        let (mut hub, id) = ingest(storage.take())?;
        let entities = hub.cameras_at_typed(&id, "frame", 0, 5, 76800, &BTreeSet::new())?;
        for (path, meter) in [
            ("/float", 1.),
            ("/integer", 1000.),
            ("/encoded_float", 1000.),
            ("/inverse", 1.),
        ] {
            let p = entities
                .iter()
                .find(|e| e.path == path)
                .unwrap()
                .panel
                .as_ref()
                .unwrap();
            assert_eq!(p.source_meter, meter);
            assert_eq!(p.draw_order, -20.);
            assert_eq!(p.filter, 1);
        }
        Ok(())
    }
    #[test]
    fn cursor_transforms_update_inside_one_depth_grid_and_hidden_spatial_skips_geometry()
    -> Result<()> {
        let (rec, storage) = RecordingStreamBuilder::new("depth-cursor-transform").memory()?;
        rec.log_static(
            "camera",
            &a::Pinhole::from_focal_length_and_resolution([2., 2.], [2., 2.]),
        )?;
        for millis in [0, 33, 66] {
            rec.set_time("sensor", std::time::Duration::from_millis(millis));
            rec.log(
                "camera/depth",
                &a::DepthImage::from_gray16(
                    [1000u16; 4]
                        .into_iter()
                        .flat_map(u16::to_le_bytes)
                        .collect::<Vec<_>>(),
                    [2, 2],
                ),
            )?;
        }
        for (millis, x) in [(0, 0.), (20, 1.), (40, 2.)] {
            rec.set_time("sensor", std::time::Duration::from_millis(millis));
            rec.log("camera", &a::Transform3D::from_translation([x, 0., 0.]))?;
        }
        rec.flush_blocking()?;
        let (mut hub, id) = ingest(storage.take())?;
        let mut wire = None;
        for (cursor, x) in [(25_000_000, 1.), (45_000_000, 2.), (25_000_000, 1.)] {
            let entities =
                hub.cameras_at_typed(&id, "sensor", cursor, 5, 76800, &BTreeSet::new())?;
            let p = entities
                .iter()
                .find(|e| e.path == "/camera/depth")
                .unwrap()
                .panel
                .as_ref()
                .unwrap();
            assert_eq!(p.sample_time, 0);
            assert_eq!(p.projection.as_ref().unwrap().root_from_rdf[9], x);
            let encoded = p.tile.encode()?;
            if let Some(old) = &wire {
                assert_eq!(old, &encoded);
            } else {
                wire = Some(encoded);
            }
            assert_eq!(p.registration_camera_path.as_deref(), Some("/camera"));
        }
        let entities = hub.cameras_at_typed_for_views(
            &id,
            "sensor",
            45_000_000,
            5,
            76800,
            &BTreeSet::new(),
            false,
        )?;
        assert!(
            entities
                .iter()
                .all(|e| e.frustum.is_none() && e.pinhole.is_none())
        );
        let p = entities
            .iter()
            .find(|e| e.path == "/camera/depth")
            .unwrap()
            .panel
            .as_ref()
            .unwrap();
        assert!(p.projection.is_none() && p.cloud_reason.is_none());
        assert_eq!(p.tile.encode()?, wire.unwrap());
        Ok(())
    }
}
