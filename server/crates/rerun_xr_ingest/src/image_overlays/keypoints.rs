use crate::Recording;
use re_chunk_store::LatestAtQuery;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes as a, components as c};
use std::collections::BTreeMap;
#[derive(Clone, Debug)]
pub(super) struct Connection {
    pub positions: Vec<[f32; 2]>,
    pub rgba: [u8; 4],
    pub source_instance: u32,
}
/// Pinned class/time grouping: absent class means zero; repeated keypoint IDs
/// replace earlier positions. Missing endpoints never fabricate connections.
pub(super) fn connections(
    recording: &Recording,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Vec<Connection> {
    let points = a::Points2D::descriptor_positions().component;
    let classes = a::Points2D::descriptor_class_ids().component;
    let keys = a::Points2D::descriptor_keypoint_ids().component;
    let latest = recording.db.latest_at(query, path, [points, classes, keys]);
    let positions = latest
        .component_batch::<c::Position2D>(points)
        .unwrap_or_default();
    let class_ids = latest
        .component_batch::<c::ClassId>(classes)
        .unwrap_or_default();
    let keypoints = latest
        .component_batch::<c::KeypointId>(keys)
        .unwrap_or_default();
    if keypoints.is_empty() {
        return Vec::new();
    }
    let Some(context) = crate::annotations::inherited(&recording.db, query, path) else {
        return Vec::new();
    };
    let mut groups: BTreeMap<u16, BTreeMap<u16, (usize, [f32; 2])>> = BTreeMap::new();
    for (i, position) in positions.iter().enumerate() {
        let class = super::pick(&class_ids, i).map_or(0, |v| v.0.0);
        let key = super::pick(&keypoints, i).unwrap().0.0;
        groups
            .entry(class)
            .or_default()
            .insert(key, (i, position.0.0));
    }
    let mut out = Vec::new();
    for (class, points) in groups {
        let Some(description) = context
            .0
            .iter()
            .find(|entry| entry.class_id.0 == class)
            .map(|entry| &entry.class_description)
        else {
            continue;
        };
        let rgba = description
            .info
            .color
            .map(|v| v.to_array())
            .unwrap_or_else(|| crate::annotations::auto_color(class));
        for pair in &description.keypoint_connections {
            if let (Some((i, a)), Some((_, b))) =
                (points.get(&pair.keypoint0.0), points.get(&pair.keypoint1.0))
            {
                out.push(Connection {
                    positions: vec![*a, *b],
                    rgba,
                    source_instance: *i as u32,
                });
            }
        }
    }
    out
}
