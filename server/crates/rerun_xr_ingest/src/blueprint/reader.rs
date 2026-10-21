use super::model::*;
use anyhow::{Context, Result, bail, ensure};
use re_chunk_store::{ChunkStoreGeneration, LatestAtQuery};
use re_entity_db::EntityDb;
use re_log_types::{EntityPath, EntityPathFilter, EntityPathSubs, StoreId, TimelineName};
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};
#[derive(Clone, Debug)]
pub struct BlueprintLimits {
    pub input_bytes: u64,
    pub json_bytes: usize,
    pub views: usize,
    pub containers: usize,
    pub identities: usize,
    pub max_depth: usize,
    pub rules: usize,
    pub text_bytes: usize,
}
impl Default for BlueprintLimits {
    fn default() -> Self {
        Self {
            input_bytes: 8 * 1024 * 1024,
            json_bytes: 16 * 1024 * 1024,
            views: 256,
            containers: 256,
            identities: 4096,
            max_depth: 64,
            rules: 256,
            text_bytes: 4096,
        }
    }
}
#[derive(Clone, Default)]
pub struct BlueprintReader {
    pub limits: BlueprintLimits,
    view_ids: BTreeMap<String, u32>,
    container_ids: BTreeMap<String, u32>,
    cached: Option<(StoreId, ChunkStoreGeneration, Arc<RecordedBlueprint>)>,
    cached_heap_bytes: u64,
}
impl BlueprintReader {
    pub fn new(limits: BlueprintLimits) -> Result<Self> {
        ensure!(
            limits.input_bytes > 0
                && limits.json_bytes > 0
                && (1..=4096).contains(&limits.views)
                && (1..=4096).contains(&limits.containers)
                && (1..=65536).contains(&limits.identities)
                && (1..=128).contains(&limits.max_depth)
                && limits.rules > 0
                && limits.rules <= 4096
                && limits.text_bytes > 0,
            "Invalid blueprint resource bounds"
        );
        Ok(Self {
            limits,
            ..Default::default()
        })
    }
    pub fn cached_heap_bytes(&self) -> u64 {
        self.cached_heap_bytes.saturating_add(
            self.view_ids
                .keys()
                .chain(self.container_ids.keys())
                .fold(0u64, |sum, key| {
                    sum.saturating_add(key.capacity() as u64 + 128)
                }),
        )
    }
    pub fn clear_cache(&mut self) {
        self.cached = None;
        self.cached_heap_bytes = 0;
    }
    pub fn read(&mut self, db: &EntityDb) -> Result<Arc<RecordedBlueprint>> {
        ensure!(
            !db.store_id().is_recording(),
            "BlueprintReader requires a blueprint store"
        );
        let generation = db.generation();
        if let Some((id, old, value)) = &self.cached
            && id == db.store_id()
            && *old == generation
        {
            return Ok(value.clone());
        }
        let engine = db.storage_engine();
        let store = engine.store();
        ensure!(
            store.stats().total().total_size_bytes <= self.limits.input_bytes,
            "Blueprint store exceeds input budget before JSON extraction"
        );
        let mut columns = 0;
        let mut schema_text = 0usize;
        for (path, meta) in store.schema().all_column_metadata() {
            columns += 1;
            schema_text = schema_text
                .checked_add(path.to_string().len() + meta.descriptor.component.as_str().len())
                .context("Blueprint schema budget overflow")?;
            ensure!(
                columns <= 16384 && schema_text <= self.limits.json_bytes,
                "Blueprint schema exceeds extraction budget"
            );
        }
        let raw = re_arrow_json::json_from_store(
            store,
            &LatestAtQuery::latest(TimelineName::from_static_str("blueprint")),
            re_sdk_types::reflection::reflection(),
        );
        ensure!(
            serde_json::to_vec(&raw)?.len() <= self.limits.json_bytes,
            "Blueprint JSON exceeds budget"
        );
        let mut candidate = self.clone();
        let mut model = candidate.parse(db.store_id().clone(), raw)?;
        model.estimated_heap_bytes = estimated_model_bytes(&model);
        let result = Arc::new(model);
        candidate.cached_heap_bytes = result.estimated_heap_bytes;
        candidate.cached = Some((db.store_id().clone(), generation, result.clone()));
        *self = candidate;
        Ok(result)
    }
    fn parse(&mut self, store_id: StoreId, raw: Value) -> Result<RecordedBlueprint> {
        let entities = raw
            .as_object()
            .context("Blueprint JSON must be entity map")?;
        let mut views = BTreeMap::new();
        let mut containers = BTreeMap::new();
        let mut diagnostics = Vec::new();
        for (path, entity) in entities {
            if let Some(uuid) = tile_uuid(path, "view")?
                && let Some(def) = entity.get("ViewBlueprint")
            {
                ensure!(
                    views.len() < self.limits.views,
                    "Blueprint view count exceeds bound"
                );
                let id = assign(&mut self.view_ids, uuid, self.limits.identities)?;
                let class = text(def.get("class_identifier"), self.limits.text_bytes)?
                    .context("View class missing")?;
                let name = text(def.get("display_name"), self.limits.text_bytes)?
                    .unwrap_or_else(|| class.clone());
                let origin = text(def.get("space_origin"), self.limits.text_bytes)?
                    .unwrap_or_else(|| "/".into());
                let origin = EntityPath::parse_strict(&origin)?;
                let contents = entities
                    .get(&format!("{path}/ViewContents"))
                    .and_then(|e| e.get("ViewContents"))
                    .and_then(|e| e.get("query"));
                let queries = texts(contents, self.limits.rules, self.limits.text_bytes)?;
                let filter =
                    EntityPathFilter::from_query_expressions(queries.iter().map(String::as_str))
                        .resolve_forgiving(&EntityPathSubs::new_with_origin(&origin));
                let mut settings = serde_json::Map::new();
                let mut setting_entities = serde_json::Map::new();
                for (child, value) in entities {
                    if child
                        .strip_prefix(path)
                        .is_some_and(|tail| tail.starts_with('/'))
                    {
                        let relative = &child[path.len() + 1..];
                        setting_entities.insert(relative.to_owned(), value.clone());
                        if !relative.contains('/')
                            && let Some(object) = value.as_object()
                        {
                            for (archetype, fields) in object {
                                settings
                                    .entry(archetype.clone())
                                    .or_insert_with(|| fields.clone());
                            }
                        }
                    }
                }
                settings.insert("$entities".into(), Value::Object(setting_entities));
                let (wire_class, reason) = class_name(&class);
                let wire_class = wire_class.to_owned();
                if has_error(entity) || settings.values().any(has_error) {
                    diagnostics.push(format!("View {uuid} has a component unavailable to pinned JSON reflection; raw error preserved"));
                }
                views.insert(
                    id,
                    View {
                        id,
                        source_uuid: uuid.into(),
                        class_identifier: class,
                        wire_class,
                        name,
                        origin,
                        queries,
                        filter,
                        visible: boolean(def.get("visible"), true)?,
                        titlebar: boolean(def.get("titlebar"), true)?,
                        settings: Arc::new(Value::Object(settings)),
                        reason,
                    },
                );
            }
        }

        for (path, entity) in entities {
            if let Some(uuid) = tile_uuid(path, "container")?
                && let Some(def) = entity.get("ContainerBlueprint")
            {
                ensure!(
                    containers.len() < self.limits.containers,
                    "Blueprint container count exceeds bound"
                );
                let id = assign(&mut self.container_ids, uuid, self.limits.identities)?;
                let kind = match text(def.get("container_kind"), self.limits.text_bytes)?.as_deref()
                {
                    Some("Horizontal") => ContainerKind::Horizontal,
                    Some("Vertical") => ContainerKind::Vertical,
                    Some("Grid") => ContainerKind::Grid,
                    Some("Tabs") => ContainerKind::Tabs,
                    _ => bail!("Unsupported/missing recorded container kind"),
                };
                let paths = texts(
                    def.get("contents"),
                    self.limits.views + self.limits.containers,
                    self.limits.text_bytes,
                )?;
                let children = paths
                    .iter()
                    .map(|p| self.content(p))
                    .collect::<Result<Vec<_>>>()?;
                let active = text(def.get("active_tab"), self.limits.text_bytes)?;
                let active_tab = if let Some(active) = active {
                    paths
                        .iter()
                        .position(|p| *p == active)
                        .context("Recorded active tab is not a child")?
                } else {
                    0
                };
                let grid_columns = number(def.get("grid_columns"))?
                    .map(|v| {
                        ensure!(
                            (1. ..=4096.).contains(&v) && v.fract() == 0.,
                            "Invalid blueprint grid column count"
                        );
                        Ok(v as usize)
                    })
                    .transpose()?;
                let cols = if kind == ContainerKind::Horizontal {
                    children.len()
                } else if kind == ContainerKind::Grid {
                    grid_columns
                        .unwrap_or_else(|| (children.len() as f64).sqrt().ceil().max(1.) as usize)
                } else {
                    0
                };
                let rows = if kind == ContainerKind::Vertical {
                    children.len()
                } else if kind == ContainerKind::Grid {
                    children.len().div_ceil(cols.max(1))
                } else {
                    0
                };
                let col_shares = shares(def.get("col_shares"), cols, &mut diagnostics, uuid)?;
                let row_shares = shares(def.get("row_shares"), rows, &mut diagnostics, uuid)?;
                containers.insert(
                    id,
                    Container {
                        id,
                        source_uuid: uuid.into(),
                        name: text(def.get("display_name"), self.limits.text_bytes)?
                            .unwrap_or_default(),
                        kind,
                        children,
                        col_shares,
                        row_shares,
                        grid_columns,
                        active_tab,
                        visible: boolean(def.get("visible"), true)?,
                    },
                );
            }
        }
        let viewport = entities
            .get("/viewport")
            .and_then(|v| v.get("ViewportBlueprint"));
        let auto_layout = boolean(viewport.and_then(|v| v.get("auto_layout")), false)?;
        let auto_views = boolean(viewport.and_then(|v| v.get("auto_views")), false)?;
        ensure!(
            !views.is_empty() || auto_layout || auto_views,
            "Recorded blueprint contains no views or automatic view discovery request"
        );
        let root = if let Some(uuid) = text(
            viewport.and_then(|v| v.get("root_container")),
            self.limits.text_bytes,
        )? {
            *self
                .container_ids
                .get(&uuid)
                .context("Blueprint root container missing")?
        } else {
            let id = assign(
                &mut self.container_ids,
                "__delegated_auto_layout__",
                self.limits.identities,
            )?;
            diagnostics.push("Recorded blueprint delegates container placement; generated a grid for its recorded views".into());
            containers.insert(
                id,
                Container {
                    id,
                    source_uuid: String::new(),
                    name: String::new(),
                    kind: ContainerKind::Grid,
                    children: views.keys().copied().map(Content::View).collect(),
                    col_shares: vec![],
                    row_shares: vec![],
                    grid_columns: None,
                    active_tab: 0,
                    visible: true,
                },
            );
            id
        };
        let maximized = text(
            viewport.and_then(|v| v.get("maximized")),
            self.limits.text_bytes,
        )?
        .map(|uuid| {
            self.view_ids
                .get(&uuid)
                .copied()
                .context("Blueprint maximized view missing")
        })
        .transpose()?;
        let model = RecordedBlueprint {
            application_id: store_id.application_id().to_string(),
            store_id,
            root,
            containers,
            views,
            maximized,
            raw: Arc::new(raw),
            estimated_heap_bytes: 0,
            diagnostics,
            auto_layout,
            auto_views,
        };
        self.validate(&model)?;
        Ok(model)
    }
    fn content(&mut self, path: &str) -> Result<Content> {
        if let Some(uuid) = tile_uuid(path, "view")? {
            return Ok(Content::View(assign(
                &mut self.view_ids,
                uuid,
                self.limits.identities,
            )?));
        }
        if let Some(uuid) = tile_uuid(path, "container")? {
            return Ok(Content::Container(assign(
                &mut self.container_ids,
                uuid,
                self.limits.identities,
            )?));
        }
        bail!("Blueprint content reference is not a view/container")
    }
    fn validate(&self, model: &RecordedBlueprint) -> Result<()> {
        ensure!(
            model.containers.contains_key(&model.root),
            "Blueprint root container absent"
        );
        ensure!(
            model
                .maximized
                .is_none_or(|id| model.views.contains_key(&id)),
            "Blueprint maximized view absent"
        );
        let mut owners = BTreeMap::new();
        for container in model.containers.values() {
            for child in &container.children {
                ensure!(
                    owners.insert(*child, container.id).is_none(),
                    "Blueprint tile has multiple parents"
                );
                match child {
                    Content::View(id) => ensure!(
                        model.views.contains_key(id),
                        "Blueprint references missing view"
                    ),
                    Content::Container(id) => ensure!(
                        model.containers.contains_key(id),
                        "Blueprint references missing container"
                    ),
                }
            }
        }
        fn height(
            id: u32,
            model: &RecordedBlueprint,
            active: &mut BTreeSet<u32>,
            known: &mut BTreeMap<u32, usize>,
            limit: usize,
        ) -> Result<usize> {
            if let Some(depth) = known.get(&id) {
                return Ok(*depth);
            }
            ensure!(active.insert(id), "Blueprint container cycle");
            ensure!(active.len() <= limit + 1, "Blueprint nesting exceeds bound");
            let mut depth = 0;
            for child in &model.containers[&id].children {
                if let Content::Container(child) = child {
                    depth = depth.max(1 + height(*child, model, active, known, limit)?);
                }
            }
            active.remove(&id);
            ensure!(depth <= limit, "Blueprint nesting exceeds bound");
            known.insert(id, depth);
            Ok(depth)
        }
        let mut known = BTreeMap::new();
        for id in model.containers.keys() {
            height(
                *id,
                model,
                &mut BTreeSet::new(),
                &mut known,
                self.limits.max_depth,
            )?;
        }
        Ok(())
    }
}
fn assign(ids: &mut BTreeMap<String, u32>, uuid: &str, limit: usize) -> Result<u32> {
    if let Some(id) = ids.get(uuid) {
        return Ok(*id);
    }
    ensure!(
        ids.len() < limit,
        "Blueprint stable identity bound exceeded"
    );
    let id = ids.len().try_into()?;
    ids.insert(uuid.into(), id);
    Ok(id)
}
fn tile_uuid<'a>(path: &'a str, kind: &str) -> Result<Option<&'a str>> {
    // SDK blueprint content references are entity paths and may omit their
    // leading slash (the native Python producer does). Normalize only that
    // optional separator; keep strict UUID and single-tile-path validation.
    let prefix = format!("{kind}/");
    let path = path.strip_prefix('/').unwrap_or(path);
    let Some(uuid) = path.strip_prefix(&prefix) else {
        return Ok(None);
    };
    if uuid.contains('/') {
        return Ok(None);
    }
    let valid = uuid.len() == 36
        && uuid.bytes().enumerate().all(|(i, b)| {
            if [8, 13, 18, 23].contains(&i) {
                b == b'-'
            } else {
                b.is_ascii_hexdigit()
            }
        });
    ensure!(valid, "Malformed blueprint tile UUID");
    Ok(Some(uuid))
}
fn scalar(value: &Value) -> &Value {
    match value {
        Value::Array(values) if values.len() == 1 => &values[0],
        _ => value,
    }
}
fn text(value: Option<&Value>, limit: usize) -> Result<Option<String>> {
    let Some(value) = value else {
        return Ok(None);
    };
    let text = scalar(value)
        .as_str()
        .context("Expected blueprint string")?;
    ensure!(text.len() <= limit, "Blueprint string exceeds bound");
    Ok(Some(text.into()))
}
fn texts(value: Option<&Value>, max: usize, limit: usize) -> Result<Vec<String>> {
    let Some(value) = value else {
        return Ok(vec![]);
    };
    let values = if let Some(a) = value.as_array() {
        a.iter().collect::<Vec<_>>()
    } else {
        vec![value]
    };
    ensure!(values.len() <= max, "Blueprint list exceeds bound");
    values
        .into_iter()
        .map(|v| text(Some(v), limit)?.context("Missing blueprint string"))
        .collect()
}
fn boolean(value: Option<&Value>, fallback: bool) -> Result<bool> {
    value.map_or(Ok(fallback), |v| {
        scalar(v).as_bool().context("Expected blueprint boolean")
    })
}
fn number(value: Option<&Value>) -> Result<Option<f64>> {
    value
        .map(|v| scalar(v).as_f64().context("Expected blueprint number"))
        .transpose()
}
fn shares(
    value: Option<&Value>,
    count: usize,
    diagnostics: &mut Vec<String>,
    uuid: &str,
) -> Result<Vec<f64>> {
    if count == 0 {
        return Ok(vec![]);
    }
    let mut result = if let Some(value) = value {
        let values = if let Some(a) = value.as_array() {
            a.clone()
        } else {
            vec![value.clone()]
        };
        ensure!(values.len() <= 4096, "Blueprint share array exceeds bound");
        values
            .iter()
            .map(|v| number(Some(v))?.context("Missing blueprint share"))
            .collect::<Result<Vec<_>>>()?
    } else {
        vec![1.; count]
    };
    ensure!(
        result.iter().all(|v| v.is_finite() && *v >= 0.),
        "Blueprint shares must be finite and nonnegative"
    );
    if result.len() != count {
        diagnostics.push(format!("Container {uuid} shares length does not match slots; missing shares use1, extras ignored"));
        result.resize(count, 1.);
        result.truncate(count);
    }
    let total = result.iter().sum::<f64>();
    ensure!(
        total.is_finite() && total > 0.,
        "Blueprint shares have no finite positive area"
    );
    Ok(result)
}
fn has_error(value: &Value) -> bool {
    match value {
        Value::Object(o) => o.contains_key("$error") || o.values().any(has_error),
        Value::Array(a) => a.iter().any(has_error),
        _ => false,
    }
}
fn class_name(class: &str) -> (&str, Option<String>) {
    match class {
        "3D" | "Spatial3D" => ("Spatial3D", None),
        "2D" | "Spatial2D" => ("Spatial2D", None),
        "TimeSeries" => ("TimeSeries", None),
        "TextLog" => ("TextLog", None),
        "TextDocument" => ("TextDocument", None),
        _ => (
            class,
            Some(format!(
                "Recorded view class {class} is not implemented; its settings and membership are retained"
            )),
        ),
    }
}

fn estimated_model_bytes(model: &RecordedBlueprint) -> u64 {
    fn json(value: &Value, depth: usize) -> u64 {
        if depth > 128 {
            return u64::MAX;
        }
        let base = std::mem::size_of::<Value>() as u64;
        match value {
            Value::String(value) => base.saturating_add(value.capacity() as u64),
            Value::Array(values) => values.iter().fold(
                base.saturating_add((values.capacity() * std::mem::size_of::<Value>()) as u64),
                |sum, value| sum.saturating_add(json(value, depth + 1)),
            ),
            Value::Object(values) => values.iter().fold(base, |sum, (key, value)| {
                sum.saturating_add(96)
                    .saturating_add(key.capacity() as u64)
                    .saturating_add(json(value, depth + 1))
            }),
            _ => base,
        }
    }
    model.views.values().fold(
        json(&model.raw, 0).saturating_add((model.containers.len() * 512) as u64),
        |sum, view| {
            sum.saturating_add(json(&view.settings, 0)).saturating_add(
                (view.name.capacity()
                    + view.source_uuid.capacity()
                    + view.class_identifier.capacity()
                    + view.wire_class.capacity()
                    + view.queries.iter().map(String::capacity).sum::<usize>()
                    + 4096) as u64,
            )
        },
    )
}

#[cfg(test)]
mod sdk_content_reference_tests {
    use super::*;
    #[test]
    fn sdk_relative_and_absolute_content_references_preserve_one_identity() -> Result<()> {
        let uuid = "12345678-1234-4123-8123-123456789abc";
        for kind in ["view", "container"] {
            assert_eq!(tile_uuid(&format!("/{kind}/{uuid}"), kind)?, Some(uuid));
            assert_eq!(tile_uuid(&format!("{kind}/{uuid}"), kind)?, Some(uuid));
            assert_eq!(tile_uuid(&format!("//{kind}/{uuid}"), kind)?, None);
            assert_eq!(tile_uuid(&format!("{kind}/{uuid}/child"), kind)?, None);
            assert!(tile_uuid(&format!("{kind}/not-a-uuid"), kind).is_err());
        }
        assert_eq!(tile_uuid(&format!("container/{uuid}"), "view")?, None);
        Ok(())
    }
}
