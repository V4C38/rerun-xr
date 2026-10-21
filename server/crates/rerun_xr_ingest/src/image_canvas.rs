//! Pixel-space metadata for genuine raster providers, including native video.
//! This never fabricates an ImageTile or duplicates source pixels.
use crate::scheduled_forest::TransformForest;
use crate::{StoreHub, depth};
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
pub struct ImageCanvasContext {
    pub image_from_pixel: [f64; 6],
    pub camera_path: Option<String>,
    pub plane: Option<depth::ImagePlane>,
    pub reason: Option<String>,
}
impl StoreHub {
    pub fn image_canvas_context(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        path: &str,
        resolution: [usize; 2],
    ) -> Result<ImageCanvasContext> {
        ensure!(
            resolution.iter().all(|n| *n > 0 && *n <= 16384),
            "Invalid raster source dimensions"
        );
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown raster recording")?;
        let name = rec
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown raster timeline")?;
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let path = EntityPath::from(path);
        let query = LatestAtQuery::new(name, time);
        let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
        let frame = crate::robotics::source_frame(&rec.db, &query, &path);
        let camera_path =
            depth::typed_camera_path(rec, &query, &forest, frame).map(|p| p.to_string());
        let image_from_pixel = depth::image_affine(&forest, frame)?.map(f64::from);
        let (plane, reason) =
            match depth::image_plane_with_size(rec, name, &path, time, Some(resolution)) {
                Ok(plane) => (plane, None),
                Err(error) => (None, Some(format!("Raster frustum unavailable: {error}"))),
            };
        Ok(ImageCanvasContext {
            image_from_pixel,
            camera_path,
            plane,
            reason,
        })
    }
}

impl StoreHub {
    /// Pinned target-from-source transform for a recorded 2D view, validated as planar.
    /// Resolves named frames through the same TransformForest as spatial rendering.
    #[allow(clippy::too_many_arguments)]
    pub fn image_affine_to_origin(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        origin: &str,
        source: &str,
        target_frame: Option<&str>,
    ) -> Result<[f64; 6]> {
        use re_tf::TransformFrameIdHash;
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown image view recording")?;
        let name = rec
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown image view timeline")?;
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, time);
        let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
        let target = target_frame
            .map(TransformFrameIdHash::from_str)
            .unwrap_or_else(|| {
                crate::robotics::source_frame(&rec.db, &query, &EntityPath::from(origin))
            });
        let source = crate::robotics::source_frame(&rec.db, &query, &EntityPath::from(source));
        let cache = rec.transforms.transforms_for_timeline(name);
        let invalid = std::cell::Cell::new(false);
        let distance = |frame| {
            let Some(transforms) = cache.frame_transforms(frame) else {
                return 0.3;
            };
            let path = transforms.associated_entity_path(query.at());
            let component =
                re_sdk_types::archetypes::Pinhole::descriptor_image_plane_distance().component;
            let distance = rec
                .db
                .latest_at(&query, path, [component])
                .component_batch::<re_sdk_types::components::ImagePlaneDistance>(component)
                .and_then(|values| values.first().map(|v| f64::from(v.0.0)))
                .unwrap_or(0.3);
            if !distance.is_finite() || distance <= 0. {
                invalid.set(true);
                return 0.3;
            }
            distance
        };
        let matrix = forest
            .transform_from_to(target, std::iter::once(source), &distance)
            .next()
            .context("No recorded 2D source transform")?
            .1
            .context("Recorded 2D source is disconnected from its view origin")?
            .target_from_source
            .to_cols_array();
        ensure!(
            !invalid.get(),
            "Invalid pinhole image-plane distance in recorded view"
        );
        ensure!(
            matrix
                .iter()
                .all(|value| value.is_finite() && value.abs() <= f32::MAX as f64)
                && matrix[2].abs() < 1e-8
                && matrix[5].abs() < 1e-8
                && matrix[11].abs() < 1e-8,
            "Recorded 2D source transform is nonplanar or exceeds render precision"
        );
        Ok([
            matrix[0], matrix[1], matrix[3], matrix[4], matrix[9], matrix[10],
        ])
    }
}
