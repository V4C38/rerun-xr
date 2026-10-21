//! Recorded view source selection and current-cursor origin transforms.
use super::RecordedBlueprint;
use crate::StoreHub;
use crate::scheduled_forest::TransformForest;
use anyhow::{Context, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components};
use re_tf::TransformFrameIdHash;
use std::sync::Arc;
#[derive(Clone, Debug)]
pub struct Origin {
    pub view_from_root: [f64; 12],
    pub coordinates: String,
}
impl StoreHub {
    pub fn recorded_blueprint(&self, store: &str) -> Result<Option<Arc<RecordedBlueprint>>> {
        let id = self
            .recordings
            .keys()
            .find(|id| id.is_recording() && id.to_string() == store)
            .context("Unknown recording for blueprint selection")?;
        self.blueprints
            .borrow_mut()
            .read_for(id, self.recordings.iter().map(|(id, rec)| (id, &rec.db)))
    }
    pub fn blueprint_origin(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        origin: &EntityPath,
    ) -> Result<Origin> {
        self.blueprint_origin_with_frame(store, timeline, time, origin, None)
    }
    pub fn blueprint_origin_with_frame(
        &mut self,
        store: &str,
        timeline: &str,
        time: i64,
        origin: &EntityPath,
        target_frame: Option<&str>,
    ) -> Result<Origin> {
        let (_, rec) = self
            .recordings
            .iter_mut()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown recording for view origin")?;
        let name = rec
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown view timeline")?;
        rec.transforms
            .ensure_timeline_is_initialized(rec.db.storage_engine().store(), name);
        let query = LatestAtQuery::new(name, time);
        let view_from_root = if origin == &EntityPath::root() && target_frame.is_none() {
            crate::pose_options::IDENTITY
        } else {
            let forest = TransformForest::new(&rec.db, &rec.transforms, &query);
            let target = target_frame
                .map(TransformFrameIdHash::from_str)
                .unwrap_or_else(|| crate::robotics::source_frame(&rec.db, &query, origin));
            forest
                .transform_from_to(
                    target,
                    std::iter::once(TransformFrameIdHash::from_entity_path(&EntityPath::root())),
                    &|_| 1.,
                )
                .next()
                .context("Missing view origin transform")?
                .1
                .with_context(|| format!("Cannot express recording root in view origin {origin}"))?
                .target_from_source
                .to_cols_array()
        };
        ensure!(
            view_from_root
                .iter()
                .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
            "View origin transform exceeds render precision"
        );
        let component = archetypes::ViewCoordinates::descriptor_xyz().component;
        let mut at = Some(origin.clone());
        let mut coordinates = None;
        while let Some(path) = at {
            if let Some(values) = rec
                .db
                .latest_at(&query, &path, [component])
                .component_batch::<components::ViewCoordinates>(component)
                && let Some(value) = values.first()
            {
                coordinates = Some(value.describe_short());
                break;
            }
            at = path.parent();
        }
        Ok(Origin {
            view_from_root,
            coordinates: coordinates
                .unwrap_or_else(|| components::ViewCoordinates::default().describe_short()),
        })
    }
}
