//! Rerun's nearest-ancestor, latest-at annotation context (an empty context shadows).
use re_chunk_store::LatestAtQuery;
use re_entity_db::EntityDb;
use re_log_types::EntityPath;
use re_sdk_types::{archetypes, components, encodings};

pub(crate) fn inherited(
    db: &EntityDb,
    query: &LatestAtQuery,
    path: &EntityPath,
) -> Option<components::AnnotationContext> {
    let component = archetypes::AnnotationContext::descriptor_context().component;
    let mut ancestor = Some(path.clone());
    while let Some(path) = ancestor {
        if let Some(values) = db
            .latest_at(query, &path, [component])
            .component_batch::<components::AnnotationContext>(component)
            && let Some(context) = values.into_iter().next()
        {
            return Some(context);
        }
        ancestor = path.parent();
    }
    None
}

pub(crate) fn info(
    context: Option<&components::AnnotationContext>,
    class: u16,
    keypoint: Option<u16>,
) -> Option<&encodings::AnnotationInfo> {
    let description = &context?
        .0
        .iter()
        .find(|entry| entry.class_id.0 == class)?
        .class_description;
    keypoint
        .and_then(|keypoint| {
            description
                .keypoint_annotations
                .iter()
                .find(|v| v.id == keypoint)
        })
        .or(Some(&description.info))
}

/// Exact pinned-Rerun automatic color (golden-ratio hue, linear HSV conversion).
pub(crate) fn auto_color(value: u16) -> [u8; 4] {
    let h = value as f32 * ((5.0_f32.sqrt() - 1.) / 2.);
    ecolor::Color32::from(ecolor::Hsva::new(h, 0.85, 0.5, 1.)).to_array()
}
pub(crate) fn entity_color(path: &EntityPath) -> [u8; 4] {
    auto_color((path.hash64() % u16::MAX as u64) as u16)
}
