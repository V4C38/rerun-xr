//! Pinned DataframeQuery defaults and recorded settings. No invented query modes.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ComponentSelection {
    pub entity_path: String,
    pub component: String,
}
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Selection {
    pub time_columns: Vec<String>,
    pub component_columns: Vec<ComponentSelection>,
}
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Settings {
    pub timeline: Option<String>,
    pub range: Option<[i64; 2]>,
    pub not_null: Option<ComponentSelection>,
    pub latest_at: bool,
    pub select: Option<Selection>,
    pub entity_order: Vec<String>,
    pub auto_scroll: bool,
}
fn mono(value: &Value) -> Result<&Value> {
    if let Some(a) = value.as_array() {
        ensure!(
            a.len() == 1,
            "DataframeQuery mono-component must contain one value"
        );
        Ok(&a[0])
    } else {
        Ok(value)
    }
}
impl Settings {
    pub fn recorded(value: &Value) -> Result<Self> {
        let Some(query) = value.get("DataframeQuery") else {
            return Ok(Self::default());
        };
        let mut out = Self::default();
        if let Some(value) = query.get("timeline") {
            out.timeline = Some(
                mono(value)?
                    .as_str()
                    .context("Invalid DataframeQuery timeline")?
                    .into(),
            );
        }
        if let Some(value) = query.get("filter_by_range") {
            let v = mono(value)?;
            out.range = Some([
                v["start"].as_i64().context("Invalid table range start")?,
                v["end"].as_i64().context("Invalid table range end")?,
            ]);
        }
        if let Some(value) = query.get("filter_is_not_null") {
            let v = mono(value)?;
            if v["active"]
                .as_bool()
                .context("Invalid table not-null active")?
            {
                out.not_null = Some(serde_json::from_value(v["column"].clone())?);
            }
        }
        for (key, target) in [
            ("apply_latest_at", &mut out.latest_at),
            ("auto_scroll", &mut out.auto_scroll),
        ] {
            if let Some(value) = query.get(key) {
                *target = mono(value)?
                    .as_bool()
                    .context("Invalid table query boolean")?;
            }
        }
        if let Some(value) = query.get("select") {
            out.select = Some(serde_json::from_value(mono(value)?.clone())?);
        }
        if let Some(value) = query.get("entity_order") {
            let values = if value
                .as_array()
                .is_some_and(|a| a.len() == 1 && a[0].is_array())
            {
                &value[0]
            } else {
                value
            };
            out.entity_order = serde_json::from_value(values.clone())?;
        }
        out.validate()?;
        Ok(out)
    }
    pub fn validate(&self) -> Result<()> {
        let valid = |s: &str| !s.is_empty() && s.len() <= 4096;
        ensure!(
            self.timeline
                .as_ref()
                .is_none_or(|s| !s.is_empty() && s.len() <= 256),
            "Invalid table timeline"
        );
        ensure!(
            self.range.is_none_or(|r| r[0] <= r[1]),
            "Table range start exceeds end"
        );
        ensure!(
            self.entity_order.len() <= 2048 && self.entity_order.iter().all(|s| valid(s)),
            "Table entity-order allowance exceeded"
        );
        for selection in self
            .not_null
            .iter()
            .chain(self.select.iter().flat_map(|s| s.component_columns.iter()))
        {
            ensure!(
                valid(&selection.entity_path) && valid(&selection.component),
                "Invalid table component selector"
            );
        }
        if let Some(selection) = &self.select {
            ensure!(
                selection.time_columns.len() <= 128
                    && selection.component_columns.len() <= 8192
                    && selection
                        .time_columns
                        .iter()
                        .all(|s| !s.is_empty() && s.len() <= 256),
                "Table selection allowance exceeded"
            );
        }
        let text_bytes = self.entity_order.iter().map(String::len).sum::<usize>()
            + self
                .not_null
                .iter()
                .chain(self.select.iter().flat_map(|s| s.component_columns.iter()))
                .map(|s| s.entity_path.len() + s.component.len())
                .sum::<usize>()
            + self
                .select
                .iter()
                .flat_map(|s| &s.time_columns)
                .map(String::len)
                .sum::<usize>();
        ensure!(
            text_bytes <= 256 * 1024,
            "Table settings text allowance exceeded256KiB"
        );
        Ok(())
    }
}
