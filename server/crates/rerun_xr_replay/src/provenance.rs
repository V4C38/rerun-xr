//! Query anchors are clock functions, not new source samples. Store their sampling policy so
//! arbitrary local cursors retain exact inspection/image timing without dense metadata ticks.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "mode", rename_all = "snake_case", deny_unknown_fields)]
pub enum AnchorClock {
    Cursor,
    Temporal { hz: u32 },
    Sequence { stride: u32 },
}
impl AnchorClock {
    pub fn sample(&self, cursor: i64) -> Result<i64> {
        let t = i128::from(cursor);
        let sample = match *self {
            Self::Cursor => t,
            Self::Temporal { hz } => {
                ensure!((1..=30).contains(&hz), "Invalid anchor sampling rate");
                (t * i128::from(hz))
                    .div_euclid(1_000_000_000)
                    .checked_mul(1_000_000_000)
                    .unwrap()
                    .div_euclid(i128::from(hz))
            }
            Self::Sequence { stride } => {
                ensure!((1..=30).contains(&stride), "Invalid anchor sequence stride");
                t.div_euclid(i128::from(stride)) * i128::from(stride)
            }
        };
        Ok(i64::try_from(sample)?)
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct QueryAnchor {
    pub clock: AnchorClock,
    pub floor: Option<i64>,
}
impl QueryAnchor {
    pub fn capture(clock: AnchorClock, cursor: i64, observed: i64) -> Result<Self> {
        let grid = clock.sample(cursor)?;
        ensure!(
            observed >= grid && observed <= cursor,
            "Unclassified source timestamp cannot be encoded as a query anchor"
        );
        Ok(Self {
            clock,
            floor: (observed > grid).then_some(observed),
        })
    }
    pub fn resolve(&self, cursor: i64) -> Result<i64> {
        ensure!(
            self.floor.is_none_or(|floor| floor <= cursor),
            "Query anchor precedes its lifetime"
        );
        Ok(self
            .clock
            .sample(cursor)?
            .max(self.floor.unwrap_or(i64::MIN)))
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SceneAnchor {
    pub view_id: u32,
    pub entity_idx: u32,
    pub kind: String,
    /// JSON pointer inside one representation; never a path into recording-wide entity order.
    pub pointer: String,
    pub anchor: QueryAnchor,
}

struct AnchorContext<'a> {
    rates: &'a Value,
    temporal: bool,
    cursor: i64,
    view_id: u32,
    entity_idx: u32,
}
impl AnchorContext<'_> {
    fn encode_field(
        &self,
        part: &mut Value,
        pointer: String,
        class: &str,
        source_hz: f64,
        anchors: &mut Vec<SceneAnchor>,
    ) -> Result<()> {
        let Some(value) = part.pointer(&pointer) else {
            return Ok(());
        };
        if value.is_null() {
            return Ok(());
        }
        let observed = value.as_i64().context("Invalid exact query anchor")?;
        let cap: u32 = self.rates[class]
            .as_u64()
            .context("Missing frozen sampling cap")?
            .try_into()?;
        ensure!(
            (1..=30).contains(&cap) && source_hz.is_finite() && source_hz >= 0.,
            "Invalid anchor sampling policy"
        );
        let clock = if source_hz <= f64::from(cap) {
            AnchorClock::Cursor
        } else if self.temporal {
            AnchorClock::Temporal { hz: cap }
        } else {
            AnchorClock::Sequence {
                stride: 30_u32.div_ceil(cap).max(1),
            }
        };
        let anchor = QueryAnchor::capture(clock, self.cursor, observed)?;
        anchors.push(SceneAnchor {
            view_id: self.view_id,
            entity_idx: self.entity_idx,
            kind: part["kind"]
                .as_str()
                .context("Missing representation kind")?
                .into(),
            pointer: pointer.clone(),
            anchor,
        });
        *part
            .pointer_mut(&pointer)
            .context("Missing anchor destination")? = json!(0);
        Ok(())
    }
}

/// Explicit fields assigned from ingest::sampling::Sample.time. Actual RGB-D association fields
/// (color_sample_time/color_depth_sample_time), video PTS and source row provenance stay literal.
pub fn normalize_scene(scene: &Value, temporal: bool) -> Result<(Value, Vec<SceneAnchor>)> {
    let mut scene = scene.clone();
    let cursor = scene["t"].as_i64().context("Missing scene cursor")?;
    let rates = scene["class_rates"].clone();
    let mut anchors = Vec::new();
    for entity in scene["entities"]
        .as_array_mut()
        .context("Missing scene entities")?
    {
        let view_id = entity["view_id"]
            .as_u64()
            .context("Missing view")?
            .try_into()?;
        let entity_idx = entity["entity_idx"]
            .as_u64()
            .context("Missing entity")?
            .try_into()?;
        let context = AnchorContext {
            rates: &rates,
            temporal,
            cursor,
            view_id,
            entity_idx,
        };
        let mut parts = vec![entity.clone()];
        let attachments = entity["attachments"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        parts.extend(attachments);
        for part in &mut parts {
            let kind = part["kind"].as_str().context("Missing kind")?.to_owned();
            if kind == "table" {
                ensure!(
                    part.pointer("/params/table/cursor").and_then(Value::as_i64) == Some(cursor),
                    "Table descriptor cursor is not viewer query context"
                );
                anchors.push(SceneAnchor {
                    view_id,
                    entity_idx,
                    kind: kind.clone(),
                    pointer: "/params/table/cursor".into(),
                    anchor: QueryAnchor {
                        clock: AnchorClock::Cursor,
                        floor: None,
                    },
                });
                *part
                    .pointer_mut("/params/table/cursor")
                    .context("Missing table query cursor")? = json!(0);
            }
            let source_hz = part["rate"]["source_hz"].as_f64().unwrap_or(0.);
            let class = match kind.as_str() {
                "points" | "labels" => Some("points"),
                "image" => Some("images"),
                "mesh" | "unsupported"
                    if part["params"]["archetypes"]
                        .as_array()
                        .is_some_and(|types| {
                            types
                                .iter()
                                .any(|value| value == "rerun.archetypes.Asset3D")
                        }) =>
                {
                    Some("meshes")
                }
                "skeleton" => Some("points"),
                // Typed depth exposes the actual selected row, used for RGB registration.
                // It must remain literal; legacy depth requires its own classification.
                "depth" | "depth_panel" => None,
                _ => None,
            };
            if let Some(class) = class {
                context.encode_field(
                    part,
                    "/params/sample_time".into(),
                    class,
                    source_hz,
                    &mut anchors,
                )?;
            }
            if kind == "labels" {
                // Annotation content and placement can be sampled from different components.
                // Each query anchor therefore retains its own source rate policy.
                let content_source_hz = part["params"]["content_source_hz"]
                    .as_f64()
                    .context("Missing label content source rate")?;
                context.encode_field(
                    part,
                    "/params/content_sample_time".into(),
                    "points",
                    content_source_hz,
                    &mut anchors,
                )?;
            }
            if part["params"].get("sample_t").is_some() {
                let class = part["params"]["rate_class"]
                    .as_str()
                    .context("Unclassified geometry anchor")?
                    .to_owned();
                context.encode_field(
                    part,
                    "/params/sample_t".into(),
                    &class,
                    source_hz,
                    &mut anchors,
                )?;
            }
            if kind == "image" {
                let layers = part["params"]["image_layers"]
                    .as_array()
                    .cloned()
                    .unwrap_or_default();
                for (index, layer) in layers.iter().enumerate() {
                    context.encode_field(
                        part,
                        format!("/params/image_layers/{index}/sample_time"),
                        "images",
                        layer["source_hz"]
                            .as_f64()
                            .context("Missing image layer source rate")?,
                        &mut anchors,
                    )?;
                }
            }
            let transforms = part["params"]["transform_sources"]
                .as_array()
                .cloned()
                .unwrap_or_default();
            for (index, source) in transforms.iter().enumerate() {
                ensure!(
                    source["cap_hz"] == rates["transforms"],
                    "Transform override is not part of a frozen package profile"
                );
                context.encode_field(
                    part,
                    format!("/params/transform_sources/{index}/sample_time"),
                    "transforms",
                    source["source_hz"]
                        .as_f64()
                        .context("Missing transform source rate")?,
                    &mut anchors,
                )?;
            }
            // Asset3D attaches independent pose delivery to each mesh draw.
            // The pose sampler uses the transform cap, independently of asset geometry.
            let draws = part["params"]["mesh_draws"]
                .as_array()
                .cloned()
                .unwrap_or_default();
            for (index, draw) in draws.iter().enumerate() {
                if let Some(poses) = draw.get("pose_delivery").filter(|value| value.is_object()) {
                    context.encode_field(
                        part,
                        format!("/params/mesh_draws/{index}/pose_delivery/sample_time"),
                        "transforms",
                        poses["source_hz"]
                            .as_f64()
                            .context("Missing mesh draw pose source rate")?,
                        &mut anchors,
                    )?;
                }
            }
            if let Some(poses) = part["params"]
                .get("pose_delivery")
                .filter(|p| p.is_object())
                .cloned()
            {
                context.encode_field(
                    part,
                    "/params/pose_delivery/sample_time".into(),
                    "transforms",
                    poses["source_hz"]
                        .as_f64()
                        .context("Missing pose source rate")?,
                    &mut anchors,
                )?;
            }
        }
        let attachments = parts.drain(1..).collect::<Vec<_>>();
        *entity = parts.remove(0);
        if !attachments.is_empty() {
            entity["attachments"] = json!(attachments);
        }
    }
    Ok((scene, anchors))
}

/// Work on a detached candidate. Invalid pointers/policies never modify the caller's scene.
pub fn materialize_scene(scene: &Value, anchors: &[SceneAnchor], cursor: i64) -> Result<Value> {
    ensure!(
        anchors.len() <= 65536,
        "Query anchor count exceeds admission"
    );
    let mut scene = scene.clone();
    scene["t"] = json!(cursor);
    let mut destinations = std::collections::BTreeSet::new();
    for policy in anchors {
        if policy.pointer == "/params/table/cursor" {
            ensure!(
                policy.kind == "table"
                    && matches!(policy.anchor.clock, AnchorClock::Cursor)
                    && policy.anchor.floor.is_none(),
                "Invalid table cursor anchor policy"
            );
        }
        ensure!(
            destinations.insert((
                policy.view_id,
                policy.entity_idx,
                &policy.kind,
                &policy.pointer
            )),
            "Duplicate query anchor destination"
        );
        let entity = scene["entities"]
            .as_array_mut()
            .context("Missing entities")?
            .iter_mut()
            .find(|entity| {
                entity["view_id"].as_u64() == Some(u64::from(policy.view_id))
                    && entity["entity_idx"].as_u64() == Some(u64::from(policy.entity_idx))
            })
            .context("Missing anchor entity")?;
        let part = if entity["kind"].as_str() == Some(&policy.kind) {
            entity
        } else {
            entity["attachments"]
                .as_array_mut()
                .context("Missing anchor attachments")?
                .iter_mut()
                .find(|part| part["kind"].as_str() == Some(&policy.kind))
                .context("Missing anchor kind")?
        };
        ensure!(
            valid_pointer(&policy.pointer)
                && part
                    .pointer(&policy.pointer)
                    .is_some_and(|v| v.as_i64() == Some(0)),
            "Invalid query anchor placeholder"
        );
        *part.pointer_mut(&policy.pointer).unwrap() = json!(policy.anchor.resolve(cursor)?);
    }
    Ok(scene)
}

fn valid_pointer(pointer: &str) -> bool {
    if pointer == "/params/table/cursor" {
        return true;
    }
    let tokens: Vec<_> = pointer.split('/').collect();
    match tokens.as_slice() {
        [
            "",
            "params",
            "sample_t" | "sample_time" | "content_sample_time",
        ]
        | ["", "params", "pose_delivery", "sample_time"] => true,
        [
            "",
            "params",
            "mesh_draws",
            index,
            "pose_delivery",
            "sample_time",
        ] => index
            .parse::<usize>()
            .is_ok_and(|i| i.to_string() == *index),
        [
            "",
            "params",
            "image_layers" | "transform_sources",
            index,
            "sample_time",
        ] => index
            .parse::<usize>()
            .is_ok_and(|i| i.to_string() == *index),
        _ => false,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn table_cursor_tracks_exact_viewer_time_without_changing_source_rows() -> Result<()> {
        let scene = json!({"t":1800000000000000001_i64,"class_rates":{},"entities":[{"view_id":9,"entity_idx":3,"kind":"table","params":{"table":{"cursor":1800000000000000001_i64,"timeline":"frame","epoch":"table_original"}}}]});
        let (normalized, anchors) = normalize_scene(&scene, true)?;
        assert_eq!(anchors.len(), 1);
        let restored = materialize_scene(&normalized, &anchors, 1800000000000000002)?;
        assert_eq!(
            restored["entities"][0]["params"]["table"]["cursor"],
            1800000000000000002_i64
        );
        assert_eq!(
            restored["entities"][0]["params"]["table"]["timeline"],
            "frame"
        );
        assert_eq!(
            materialize_scene(&normalized, &anchors, 1800000000000000001)?,
            scene
        );
        let mut invalid = anchors.clone();
        invalid[0].anchor.clock = AnchorClock::Temporal { hz: 10 };
        assert!(materialize_scene(&normalized, &invalid, 1800000000000000001).is_err());
        invalid[0].anchor.clock = AnchorClock::Cursor;
        invalid[0].anchor.floor = Some(0);
        assert!(materialize_scene(&normalized, &invalid, 1800000000000000001).is_err());
        Ok(())
    }
    #[test]
    fn arbitrary_cursors_restore_anchors_and_preserve_rgbd_association() -> Result<()> {
        let scene = json!({"t":333333333,"class_rates":{"points":3,"images":10,"depth":5},"entities":[
            {"view_id":1,"entity_idx":2,"kind":"points","rate":{"source_hz":30},"params":{"sample_time":333333333},"attachments":[
                {"kind":"depth","rate":{"source_hz":1},"params":{"sample_time":122,"color_sample_time":123,"color_depth_sample_time":122}}
            ]}
        ]});
        let (normalized, anchors) = normalize_scene(&scene, true)?;
        assert_eq!(materialize_scene(&normalized, &anchors, 333333333)?, scene);
        let later = materialize_scene(&normalized, &anchors, 500000000)?;
        assert_eq!(later["entities"][0]["params"]["sample_time"], 333333333);
        assert_eq!(
            later["entities"][0]["attachments"][0]["params"]["sample_time"],
            122
        );
        assert_eq!(
            later["entities"][0]["attachments"][0]["params"]["color_sample_time"],
            123
        );
        assert!(materialize_scene(&normalized, &anchors, 0).is_err());
        assert_eq!(normalized["entities"][0]["params"]["sample_time"], 0);
        Ok(())
    }
    #[test]
    fn nested_labels_reconstruct_independent_content_and_placement_clocks() -> Result<()> {
        let cursor = 8_312_877_000_000_i64;
        let scene = json!({"t":cursor,"class_rates":{"points":10},"entities":[
            {"view_id":1,"entity_idx":2,"kind":"mesh","params":{},"attachments":[
                {"kind":"labels","rate":{"source_hz":30},"params":{
                    "sample_time":8_312_800_000_000_i64,
                    "content_sample_time":cursor,"content_source_hz":0,
                    "source_row_time":17}}
            ]}
        ]});
        let (normalized, anchors) = normalize_scene(&scene, true)?;
        assert_eq!(materialize_scene(&normalized, &anchors, cursor)?, scene);
        let later = materialize_scene(&normalized, &anchors, cursor + 1)?;
        let params = &later["entities"][0]["attachments"][0]["params"];
        assert_eq!(params["content_sample_time"], cursor + 1);
        assert_eq!(params["sample_time"], 8_312_800_000_000_i64);
        assert_eq!(params["source_row_time"], 17);
        Ok(())
    }
    #[test]
    fn asset_geometry_and_nested_draw_poses_keep_independent_query_clocks() -> Result<()> {
        let scene = json!({"t":0,"class_rates":{"meshes":2,"transforms":30},"entities":[
            {"view_id":0,"entity_idx":6,"kind":"mesh","rate":{"source_hz":0},"params":{
                "archetypes":["rerun.archetypes.Asset3D"],"sample_time":0,
                "mesh_draws":[
                    {"pose_delivery":{"sample_time":0,"source_hz":0},"source_row_time":17},
                    {"pose_delivery":{"sample_time":0,"source_hz":60}}]}}
        ]});
        let (normalized, anchors) = normalize_scene(&scene, true)?;
        assert_eq!(anchors.len(), 3);
        assert_eq!(materialize_scene(&normalized, &anchors, 0)?, scene);
        let one = materialize_scene(&normalized, &anchors, 1)?;
        let params = &one["entities"][0]["params"];
        assert_eq!(params["sample_time"], 1);
        assert_eq!(params["mesh_draws"][0]["pose_delivery"]["sample_time"], 1);
        assert_eq!(params["mesh_draws"][1]["pose_delivery"]["sample_time"], 0);
        assert_eq!(params["mesh_draws"][0]["source_row_time"], 17);
        let later = materialize_scene(&normalized, &anchors, 50_000_000)?;
        assert_eq!(
            later["entities"][0]["params"]["mesh_draws"][1]["pose_delivery"]["sample_time"],
            33_333_333
        );
        Ok(())
    }
    #[test]
    fn negative_sequence_and_invalid_observations() -> Result<()> {
        let clock = AnchorClock::Sequence { stride: 3 };
        assert_eq!(clock.sample(-1)?, -3);
        assert_eq!(QueryAnchor::capture(clock.clone(), -1, -2)?.resolve(0)?, 0);
        assert!(QueryAnchor::capture(clock, -1, -4).is_err());
        assert!(AnchorClock::Temporal { hz: 0 }.sample(0).is_err());
        assert!(AnchorClock::Temporal { hz: 3 }.sample(i64::MIN).is_err());
        Ok(())
    }
}
