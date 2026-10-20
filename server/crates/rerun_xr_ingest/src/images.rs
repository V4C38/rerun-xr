//! First image-panel slice: raw U8 luminance/RGB/RGBA, bounded box reduction.
use crate::{
    Recording, StoreHub,
    sampling::{Sample, SamplingQuery, sample},
};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::{EntityPath, TimelineName};
use re_sdk_types::{
    archetypes as a, components as c,
    encodings::{ChannelDatatype, ColorModel},
};
use rerun_xr_protocol::images::{ImageTile, MAX_IMAGE_PIXELS};
use std::collections::BTreeSet;

pub struct ImageEntity {
    pub path: String,
    pub tile: Option<ImageTile>,
    pub source_resolution: [usize; 2],
    pub sample_time: i64,
    pub source_hz: f64,
    pub delivered_hz: f64,
    pub opacity: f32,
    pub filter: u8,
    pub reason: Option<String>,
}
fn extract(
    recording: &Recording,
    name: TimelineName,
    path: &EntityPath,
    sampled: Sample,
    max_pixels: usize,
    entity: &mut ImageEntity,
) -> Result<()> {
    let buffer = a::Image::descriptor_buffer().component;
    let format = a::Image::descriptor_format().component;
    let opacity = a::Image::descriptor_opacity().component;
    let filter = a::Image::descriptor_magnification_filter().component;
    let query = LatestAtQuery::new(name, sampled.time);
    let latest = recording
        .db
        .latest_at(&query, path, [buffer, format, opacity, filter]);
    let formats = latest
        .component_batch::<c::ImageFormat>(format)
        .context("Missing image format")?;
    ensure!(formats.len() == 1, "Image format must be singular");
    let format = &formats[0];
    ensure!(
        format.0.pixel_format.is_none() && format.datatype() == ChannelDatatype::U8,
        "Only raw U8 L/RGB/RGBA images are implemented; encoded, YUV/Bayer and other numeric images are pending"
    );
    let channels = match format.color_model() {
        ColorModel::L => 1,
        ColorModel::RGB => 3,
        ColorModel::RGBA => 4,
        _ => anyhow::bail!("Only L/RGB/RGBA image color models are implemented"),
    };
    let (w, h) = (format.0.width as usize, format.0.height as usize);
    ensure!(
        w > 0
            && h > 0
            && w <= 16384
            && h <= 16384
            && w * h * channels <= rerun_xr_protocol::MAX_PAYLOAD,
        "Source image exceeds dimension or 64 MiB limit"
    );
    let buffers = latest
        .component_batch::<c::ImageBuffer>(buffer)
        .context("Missing image buffer")?;
    ensure!(
        buffers.len() == 1 && buffers[0].0.len() == w * h * channels,
        "Image buffer length mismatch"
    );
    let source: &[u8] = &buffers[0].0;
    let ratio = (max_pixels as f64 / (w * h) as f64)
        .sqrt()
        .min(1.)
        .min(4096. / w.max(h) as f64);
    let (mut dw, mut dh) = (
        ((w as f64 * ratio).floor() as usize).max(1),
        ((h as f64 * ratio).floor() as usize).max(1),
    );
    while dw * dh > max_pixels {
        if dw >= dh {
            dw -= 1;
        } else {
            dh -= 1;
        }
    }
    let mut rgba = Vec::with_capacity(dw * dh * 4);
    // Each source pixel contributes to one integer box; no edge pixels are dropped.
    // Average premultiplied sRGB channels so transparent colors cannot bleed into opaque ones.
    if dw == w && dh == h && channels == 4 {
        rgba.extend_from_slice(source);
    } else {
        for y in 0..dh {
            for x in 0..dw {
                let mut sums = [0_u64; 4];
                let mut count = 0_u64;
                for sy in y * h / dh..(y + 1) * h / dh {
                    for sx in x * w / dw..(x + 1) * w / dw {
                        let at = (sy * w + sx) * channels;
                        let a = if channels == 4 {
                            source[at + 3] as u64
                        } else {
                            255
                        };
                        for c in 0..3 {
                            sums[c] += source[at + if channels == 1 { 0 } else { c }] as u64 * a;
                        }
                        sums[3] += a;
                        count += 1;
                    }
                }
                for sum in &sums[..3] {
                    rgba.push((sum + sums[3] / 2).checked_div(sums[3]).unwrap_or(0) as u8);
                }
                rgba.push(((sums[3] + count / 2) / count) as u8);
            }
        }
    }
    let opacities = latest
        .component_batch::<c::Opacity>(opacity)
        .unwrap_or_default();
    ensure!(opacities.len() <= 1, "Image opacity must be singular");
    entity.opacity = opacities.first().map(|v| v.0.0).unwrap_or(1.);
    ensure!(
        entity.opacity.is_finite() && (0.0..=1.0).contains(&entity.opacity),
        "Invalid image opacity"
    );
    let filters = latest
        .component_batch::<c::MagnificationFilter>(filter)
        .unwrap_or_default();
    ensure!(
        filters.len() <= 1
            && filters
                .first()
                .is_none_or(|v| matches!(v, c::MagnificationFilter::Nearest)),
        "Only nearest image filtering is implemented"
    );
    entity.filter = filters.first().copied().unwrap_or_default() as u8;
    entity.source_resolution = [w, h];
    entity.sample_time = sampled.time;
    entity.source_hz = sampled.source_hz;
    entity.delivered_hz = sampled.delivered_hz;
    let tile = ImageTile {
        width: dw as u16,
        height: dh as u16,
        rgba,
    };
    tile.encode()?;
    entity.tile = Some(tile);
    Ok(())
}
impl StoreHub {
    pub fn images_at(
        &self,
        store: &str,
        timeline: &str,
        time: i64,
        cap: u32,
        max_pixels: usize,
        excluded: &BTreeSet<String>,
    ) -> Result<Vec<ImageEntity>> {
        ensure!(
            (1..=10).contains(&cap) && (1..=MAX_IMAGE_PIXELS).contains(&max_pixels),
            "Invalid image cap or pixel budget"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store && id.is_recording())
            .context("Unknown recording")?;
        let timelines = recording.db.timelines();
        let (&name, definition) = timelines
            .iter()
            .find(|(n, _)| n.as_str() == timeline)
            .context("Unknown timeline")?;
        let request = SamplingQuery {
            timeline: name,
            cursor: time,
            cap,
            temporal: definition.typ().is_temporal(),
        };
        let buffer = a::Image::descriptor_buffer().component;
        let query = LatestAtQuery::new(name, time);
        let mut entities = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if excluded.contains(&path.to_string()) {
                continue;
            }
            let Some(sampled) = sample(recording, &request, path, buffer)? else {
                continue;
            };
            let mut entity = ImageEntity {
                path: path.to_string(),
                tile: None,
                source_resolution: [0, 0],
                sample_time: sampled.time,
                source_hz: 0.,
                delivered_hz: 0.,
                opacity: 1.,
                filter: 1,
                reason: None,
            };
            let result = (|| -> Result<()> {
                let extra: BTreeSet<_> = recording
                    .db
                    .storage_engine()
                    .store()
                    .physical_chunks()
                    .filter(|chunk| chunk.entity_path() == path)
                    .flat_map(|chunk| chunk.component_descriptors())
                    .filter(|d| {
                        recording
                            .db
                            .latest_at(&query, path, [d.component])
                            .component_batch_raw(d.component)
                            .is_some_and(|v| !v.is_empty())
                    })
                    .filter_map(|d| d.archetype.as_ref())
                    .map(ToString::to_string)
                    .filter(|s| {
                        !matches!(
                            s.as_str(),
                            "rerun.archetypes.Image"
                                | "rerun.archetypes.Transform3D"
                                | "rerun.archetypes.ViewCoordinates"
                                | "rerun.archetypes.Clear"
                        )
                    })
                    .collect();
                ensure!(
                    extra.is_empty(),
                    "Additional archetypes on an image entity are not implemented: {extra:?}"
                );
                extract(recording, name, path, sampled, max_pixels, &mut entity)
            })();
            if let Err(error) = result {
                entity.reason = Some(error.to_string());
            }
            entities.push(entity);
        }
        Ok(entities)
    }
}
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    let (recording, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_images_fixture").memory()?;
    recording.log_static("/", &a::ViewCoordinates::RDF())?;
    recording.log_static(
        "images/gray",
        &a::Image::from_l8(vec![32, 64, 128, 255], [2, 2]),
    )?;
    for frame in 0..=20_i64 {
        recording.set_time_sequence("frame", frame);
        if frame % 10 == 0 {
            for (i, name) in ["a", "b", "c"].iter().enumerate() {
                recording.log(
                    format!("world/{name}"),
                    &a::Points3D::new(
                        (0..(i + 1) * (frame as usize / 10 + 1)).map(|p| [p as f32, i as f32, 0.]),
                    ),
                )?;
            }
        }
        let pixels = (0..64 * 48)
            .flat_map(|i| {
                if i < 64 * 24 {
                    if i % 64 < 32 {
                        [255, frame as u8, 0, 255]
                    } else {
                        [0, 255, frame as u8, 255]
                    }
                } else if i % 64 < 32 {
                    [frame as u8, 0, 255, 255]
                } else {
                    [255, 255, 255, 128]
                }
            })
            .collect::<Vec<_>>();
        recording.log("images/color", &a::Image::from_rgba32(pixels, [64, 48]))?;
    }
    recording.set_time_sequence("frame", 4);
    recording.log("images/color", &a::Clear::flat())?;
    recording.flush_blocking()?;
    Ok(storage.take())
}
#[cfg(test)]
mod tests {
    use super::*;
    fn hub() -> Result<(StoreHub, String)> {
        let mut h = StoreHub::default();
        for msg in fixture()? {
            h.ingest(&msg)?;
        }
        let id = h.catalog()[0].store_id.clone();
        Ok((h, id))
    }
    #[test]
    fn sampling_clear_reverse_static_and_budgets() -> Result<()> {
        let (h, id) = hub()?;
        for time in [20, 0, 4, 5, 20, 4, 5] {
            let images = h.images_at(&id, "frame", time, 10, 768, &BTreeSet::new())?;
            assert_eq!(images.len(), if time == 4 { 1 } else { 2 });
            let gray = images.iter().find(|e| e.path == "/images/gray").unwrap();
            assert_eq!(gray.source_hz, 0.);
            assert_eq!(gray.tile.as_ref().unwrap().rgba[0..4], [32, 32, 32, 255]);
            if time != 4 {
                let color = images.iter().find(|e| e.path == "/images/color").unwrap();
                assert_eq!(color.sample_time, if time == 20 { 18 } else { time });
                assert_eq!((color.source_hz, color.delivered_hz), (30., 10.));
                let tile = color.tile.as_ref().unwrap();
                assert_eq!((tile.width, tile.height), (32, 24));
                assert_eq!(&tile.rgba[..4], &[255, color.sample_time as u8, 0, 255]);
            }
        }
        let images = h.images_at(&id, "frame", 20, 2, 1, &BTreeSet::new())?;
        assert!(
            images
                .iter()
                .all(|e| e.tile.as_ref().unwrap().rgba.len() == 4)
        );
        assert_eq!(images[0].sample_time, 15);
        Ok(())
    }
    #[test]
    fn diagnostics_and_alpha_reduction() -> Result<()> {
        let (rec, storage) = re_sdk::RecordingStreamBuilder::new("images_diagnostics").memory()?;
        rec.set_time_sequence("frame", 0);
        rec.log(
            "alpha",
            &a::Image::from_rgba32(vec![255, 0, 0, 255, 0, 0, 255, 0], [2, 1]),
        )?;
        rec.log("bad", &a::Image::from_rgb24(vec![1, 2], [2, 1]))?;
        rec.log(
            "rgb",
            &a::Image::from_rgb24(vec![255, 0, 0, 0, 255, 0], [2, 1]),
        )?;
        rec.log("mixed", &a::Image::from_l8(vec![1], [1, 1]))?;
        rec.log("mixed", &a::TextDocument::new("unsupported extra"))?;
        rec.flush_blocking()?;
        let mut h = StoreHub::default();
        for msg in storage.take() {
            h.ingest(&msg)?;
        }
        let images = h.images_at(
            &h.catalog()[0].store_id,
            "frame",
            0,
            10,
            1,
            &BTreeSet::new(),
        )?;
        assert_eq!(images[0].tile.as_ref().unwrap().rgba, [255, 0, 0, 128]);
        assert!(
            images[1]
                .reason
                .as_ref()
                .unwrap()
                .contains("length mismatch")
        );
        assert!(images[2].reason.as_ref().unwrap().contains("TextDocument"));
        assert_eq!(images[3].tile.as_ref().unwrap().rgba, [128, 128, 0, 255]);
        Ok(())
    }
}
