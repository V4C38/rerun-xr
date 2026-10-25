//! Complete presentation parts before attachment coalescing. Partial updates replace only their
//! explicitly prepared (view, source, rate-class) groups, including empty groups for clears.
use anyhow::{Context, Result, ensure};
use rerun_xr_ingest::live::caps::DeliveryKey;
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet, HashMap},
    sync::Arc,
};

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
#[repr(u16)]
pub enum Class {
    Points = 1,
    Meshes = 2,
    Images = 3,
    Depth = 4,
    Video = 5,
    Series = 6,
    Logs = 7,
    Volumes = 8,
    Transforms = 9,
    Splats = 10,
    Graphs = 11,
    Tables = 12,
    Geo = 16,
    States = 14,
    Bars = 15,
    Audio = 13,
}
impl Class {
    pub fn of(part: &Value) -> Self {
        match part["params"]["rate_class"]
            .as_str()
            .or_else(|| part["kind"].as_str())
            .unwrap_or("")
        {
            "meshes" | "mesh" | "voxel_grid" | "grid_map" => Self::Meshes,
            "images" | "image" | "image_overlay" | "image_overlay_panel" => Self::Images,
            "depth" | "depth_panel" => Self::Depth,
            "video" | "video_transcoded" => Self::Video,
            "series" => Self::Series,
            "text_log" | "text_document" => Self::Logs,
            "splats" => Self::Splats,
            "volume" | "volumes" => Self::Volumes,
            "transforms" => Self::Transforms,
            "graph" | "graphs" => Self::Graphs,
            "table" | "tables" => Self::Tables,
            "geo" => Self::Geo,
            "states" => Self::States,
            "bars" => Self::Bars,
            "audio" => Self::Audio,
            _ => Self::Points,
        }
    }
}
/// Source extraction is the union of due presentations; projection still checks every view key.
#[derive(Clone, Default)]
pub struct ExtractionScope {
    pub due: BTreeSet<DeliveryKey>,
    pub paths_by_class: BTreeMap<Class, BTreeSet<String>>,
}
impl ExtractionScope {
    pub fn allows(&self, class: Class, path: &str) -> bool {
        self.paths_by_class
            .get(&class)
            .is_some_and(|paths| paths.contains(path))
    }
    pub fn geometry_options(
        &self,
        original: &rerun_xr_ingest::pose_options::GeometryOptions,
        classes: &[Class],
    ) -> rerun_xr_ingest::pose_options::GeometryOptions {
        let mut next = original.clone();
        let paths = classes
            .iter()
            .flat_map(|class| self.paths_by_class.get(class).into_iter().flatten())
            .filter(|path| {
                original
                    .visible_paths
                    .as_ref()
                    .is_none_or(|allowed| allowed.contains(*path))
            })
            .cloned()
            .collect();
        next.visible_paths = Some(paths);
        next
    }
}

#[derive(Clone, Default)]
pub struct SceneParts {
    groups: BTreeMap<DeliveryKey, Arc<Vec<Value>>>,
}
impl SceneParts {
    pub fn key(part: &Value) -> Result<DeliveryKey> {
        Ok(DeliveryKey {
            view_id: part["view_id"]
                .as_u64()
                .context("Missing part view identity")?
                .try_into()?,
            entity_idx: part["entity_idx"]
                .as_u64()
                .context("Missing part source identity")?
                .try_into()?,
            class: Class::of(part) as u16,
        })
    }
    /// Returns a candidate only. The caller publishes it after all resource/budget/socket checks.
    pub fn prepare(
        &self,
        incoming: Vec<Value>,
        due: Option<&BTreeSet<DeliveryKey>>,
    ) -> Result<Self> {
        let mut next = if let Some(due) = due {
            Self {
                groups: self
                    .groups
                    .iter()
                    .filter(|(key, _)| !due.contains(key))
                    .map(|(key, parts)| (*key, parts.clone()))
                    .collect(),
            }
        } else {
            Self::default()
        };
        let mut replacements: BTreeMap<DeliveryKey, Vec<Value>> = BTreeMap::new();
        for part in incoming {
            let key = Self::key(&part)?;
            ensure!(
                due.is_none_or(|due| due.contains(&key)),
                "Extractor returned a presentation outside its prepared scope"
            );
            replacements.entry(key).or_default().push(part);
        }
        for (key, parts) in replacements {
            let shared = self.groups.get(&key).filter(|old| old.as_ref() == &parts);
            next.groups
                .insert(key, shared.cloned().unwrap_or_else(|| Arc::new(parts)));
        }
        ensure!(
            next.groups.len() <= 65536,
            "Scene presentation membership exceeds bound"
        );
        Ok(next)
    }
    pub fn retained_footprint<B: AsRef<[u8]>>(
        &self,
        due: &BTreeSet<DeliveryKey>,
        blobs: &HashMap<u64, B>,
    ) -> Result<Footprint> {
        let mut result = Footprint::default();
        let mut ids = BTreeSet::new();
        let mut primitive_owners = BTreeMap::new();
        let mut volume_storage = BTreeMap::new();
        for (key, parts) in self.groups.iter().filter(|(key, _)| !due.contains(key)) {
            for part in parts.iter() {
                resource_ids(part, &mut ids)?;
                if part["params"]["retained_kind"]
                    .as_str()
                    .or_else(|| part["kind"].as_str())
                    == Some("volume")
                {
                    let cost = part["params"]["storage_bytes_per_voxel"]
                        .as_u64()
                        .unwrap_or(4) as usize;
                    ensure!(cost == 2 || cost == 4, "Invalid volume storage cost");
                    for id in part["blob_ids"]
                        .as_array()
                        .context("Invalid volume resources")?
                    {
                        volume_storage
                            .insert(id.as_u64().context("Invalid volume identity")?, cost);
                    }
                }
                if part["params"]["retained_kind"]
                    .as_str()
                    .or_else(|| part["kind"].as_str())
                    == Some("points")
                {
                    result.points = result
                        .points
                        .checked_add(
                            part["density"]["delivered"]
                                .as_u64()
                                .unwrap_or(0)
                                .try_into()?,
                        )
                        .context("Point count overflow")?;
                }
                if part["params"]["retained_kind"]
                    .as_str()
                    .or_else(|| part["kind"].as_str())
                    == Some("splats")
                {
                    let n = part["params"]["rendered_splats"]
                        .as_u64()
                        .context("Missing rendered splat count")?
                        as usize;
                    let copies = part["params"]["world_from_splats"]
                        .as_array()
                        .context("Missing splat copies")?
                        .len();
                    result.splats = result
                        .splats
                        .checked_add(n)
                        .context("Aggregate splat count overflow")?;
                    result.splat_bytes = result
                        .splat_bytes
                        .checked_add(
                            n.checked_mul(16)
                                .and_then(|v| v.checked_add(n.div_ceil(256) * 8 + 4 + copies * 256))
                                .context("Splat sort bytes overflow")?,
                        )
                        .context("Aggregate splat residency overflow")?;
                }
                if part["density"]["unit"] == "triangles" {
                    result.triangles = result
                        .triangles
                        .checked_add(
                            part["density"]["delivered"]
                                .as_u64()
                                .unwrap_or(0)
                                .try_into()?,
                        )
                        .context("Triangle count overflow")?;
                } else if part["params"]["retained_kind"]
                    .as_str()
                    .or_else(|| part["kind"].as_str())
                    == Some("voxel_grid")
                {
                    result.triangles = result
                        .triangles
                        .checked_add(
                            part["params"]["triangles"]
                                .as_u64()
                                .unwrap_or(0)
                                .try_into()?,
                        )
                        .context("Triangle count overflow")?;
                } else if part["params"]["retained_kind"]
                    .as_str()
                    .or_else(|| part["kind"].as_str())
                    == Some("grid_map")
                {
                    result.triangles = result
                        .triangles
                        .checked_add(
                            part["params"]["tiles"]
                                .as_array()
                                .map_or(0, |tiles| tiles.len() * 2),
                        )
                        .context("Triangle count overflow")?;
                }
                if let Some(count) = part["params"]["primitive_counts"][1].as_u64() {
                    let owner = part["params"]["archetypes"].to_string();
                    let value = primitive_owners
                        .entry((key.view_id, key.entity_idx, owner))
                        .or_insert(0usize);
                    *value = (*value).max(count.try_into()?);
                }
            }
        }
        result.instances = primitive_owners
            .values()
            .try_fold(0usize, |n, count| n.checked_add(*count))
            .context("Primitive count overflow")?;
        for id in ids {
            let bytes = blobs
                .get(&id)
                .context("Retained scene resource unavailable")?
                .as_ref();
            if bytes.starts_with(b"SPLT") {
                result.splat_bytes = result
                    .splat_bytes
                    .checked_add(bytes.len().checked_sub(24).context("Truncated SPLT")? + 64)
                    .context("Aggregate splat geometry overflow")?;
            }
            if bytes.starts_with(b"VOLM") {
                ensure!(bytes.len() >= 60, "Truncated retained volume");
                let count = (0..3)
                    .map(|a| {
                        usize::from(u16::from_le_bytes([bytes[24 + a * 2], bytes[25 + a * 2]]))
                    })
                    .product::<usize>();
                result.volume_bytes = result
                    .volume_bytes
                    .checked_add(
                        count
                            .checked_mul(*volume_storage.get(&id).unwrap_or(&4))
                            .context("Volume GPU bytes overflow")?,
                    )
                    .context("Aggregate volume GPU bytes overflow")?;
            }
            if bytes.starts_with(b"IMG ") && bytes.get(28) != Some(&5) {
                ensure!(bytes.len() >= 28, "Truncated retained image");
                let pixels = usize::from(u16::from_le_bytes([bytes[24], bytes[25]]))
                    * usize::from(u16::from_le_bytes([bytes[26], bytes[27]]));
                result.texture_pixels = result
                    .texture_pixels
                    .checked_add(pixels)
                    .context("Texture count overflow")?;
            }
        }
        Ok(result)
    }
    pub fn iter_values(&self) -> impl Iterator<Item = &Value> {
        self.groups.values().flat_map(|parts| parts.iter())
    }
    pub fn values(&self) -> Vec<Value> {
        self.groups
            .values()
            .flat_map(|parts| parts.iter())
            .cloned()
            .collect()
    }
    /// Preserve immutable resources referenced by the retained, slower presentations. Incoming
    /// resources with the same content ID must have identical bytes; collisions are fatal.
    pub fn retain_resources<B: AsRef<[u8]> + Clone>(
        &self,
        blobs: &mut HashMap<u64, B>,
        previous: &HashMap<u64, B>,
    ) -> Result<()> {
        let mut ids = BTreeSet::new();
        for part in self.groups.values().flat_map(|parts| parts.iter()) {
            resource_ids(part, &mut ids)?;
        }
        for id in ids {
            match (blobs.get(&id), previous.get(&id)) {
                (Some(a), Some(b)) => {
                    ensure!(
                        a.as_ref() == b.as_ref()
                            || (a.as_ref().len() >= 24
                                && b.as_ref().len() >= 24
                                && a.as_ref()[..16] == b.as_ref()[..16]
                                && a.as_ref()[20..] == b.as_ref()[20..]),
                        "Immutable resource changed bytes for the same blob ID"
                    );
                    blobs.insert(id, b.clone());
                }
                (None, Some(bytes)) => {
                    blobs.insert(id, bytes.clone());
                }
                (Some(_), None) => {}
                (None, None) => {
                    anyhow::bail!("Prepared scene references unavailable resource {id}")
                }
            }
        }
        Ok(())
    }
    pub fn required_resources(&self) -> Result<BTreeSet<u64>> {
        let mut ids = BTreeSet::new();
        for part in self.groups.values().flat_map(|parts| parts.iter()) {
            resource_ids(part, &mut ids)?;
        }
        Ok(ids)
    }
}
#[derive(Default)]
pub struct Footprint {
    pub points: usize,
    pub triangles: usize,
    pub texture_pixels: usize,
    pub volume_bytes: usize,
    pub splats: usize,
    pub splat_bytes: usize,
    pub instances: usize,
}
fn resource_ids(value: &Value, result: &mut BTreeSet<u64>) -> Result<()> {
    match value {
        Value::Object(fields) => {
            for (key, value) in fields {
                if key.ends_with("blob_ids") {
                    for id in value.as_array().context("Invalid resource list")? {
                        result.insert(id.as_u64().context("Invalid resource identity")?);
                    }
                } else if key.ends_with("blob_id") && !value.is_null() {
                    result.insert(value.as_u64().context("Invalid resource identity")?);
                } else {
                    resource_ids(value, result)?;
                }
            }
        }
        Value::Array(values) => {
            for value in values {
                resource_ids(value, result)?;
            }
        }
        _ => {}
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    fn part(view: u32, class: &str, id: u64) -> Value {
        json!({"view_id":view,"entity_idx":7,"kind":class,"blob_ids":[id],"params":{}})
    }
    #[test]
    fn slow_view_and_mixed_archetype_references_survive_other_delivery_and_clear() -> Result<()> {
        let original = SceneParts::default().prepare(
            vec![
                part(1, "points", 10),
                part(2, "points", 10),
                part(1, "mesh", 20),
            ],
            None,
        )?;
        let key = SceneParts::key(&part(1, "points", 10))?;
        let due = BTreeSet::from([key]);
        let candidate = original.prepare(vec![part(1, "points", 11)], Some(&due))?;
        let mut blobs = HashMap::from([(11, vec![11])]);
        candidate.retain_resources(&mut blobs, &HashMap::from([(10, vec![10]), (20, vec![20])]))?;
        assert_eq!(blobs.len(), 3);
        assert_eq!(
            candidate
                .values()
                .iter()
                .find(|p| p["view_id"] == 2)
                .unwrap()["blob_ids"],
            json!([10])
        );
        let cleared = candidate.prepare(vec![], Some(&due))?;
        assert_eq!(cleared.values().len(), 2);
        assert_eq!(original.values().len(), 3);
        assert!(
            original
                .prepare(vec![part(3, "points", 30)], Some(&due))
                .is_err()
        );
        Ok(())
    }
    #[test]
    fn unchanged_groups_share_metadata_but_dependencies_and_source_rows_replace_it() -> Result<()> {
        let source = part(1, "mesh", 20);
        let original = SceneParts::default().prepare(vec![source.clone()], None)?;
        let key = SceneParts::key(&source)?;
        let same = original.prepare(vec![source.clone()], None)?;
        assert!(Arc::ptr_eq(&original.groups[&key], &same.groups[&key]));
        let mut changed = source;
        changed["resource_blob_ids"] = serde_json::json!([21]);
        changed["params"]["row_id"] = serde_json::json!(u64::MAX);
        let replacement = same.prepare(vec![changed.clone()], None)?;
        assert!(!Arc::ptr_eq(&same.groups[&key], &replacement.groups[&key]));
        assert_eq!(replacement.values(), vec![changed]);
        let clear = replacement.prepare(vec![], Some(&BTreeSet::from([key])))?;
        assert!(clear.values().is_empty());
        assert_eq!(original.values().len(), 1);
        Ok(())
    }
    #[test]
    fn missing_and_conflicting_resources_reject_without_publishing() -> Result<()> {
        let original = SceneParts::default().prepare(vec![part(1, "mesh", 20)], None)?;
        assert!(
            original
                .retain_resources(&mut HashMap::<u64, Vec<u8>>::new(), &HashMap::new())
                .is_err()
        );
        assert!(
            original
                .retain_resources(
                    &mut HashMap::from([(20, vec![1])]),
                    &HashMap::from([(20, vec![2])])
                )
                .is_err()
        );
        assert_eq!(original.values(), vec![part(1, "mesh", 20)]);
        Ok(())
    }
}
