//! Pinned per-entity blueprint override semantics. EntityBehavior inherits down the
//! query tree; VisibleTimeRanges overrides only that entity and never its children.
use super::View;
use anyhow::{Result, ensure};
use re_log_types::EntityPath;
use serde_json::Value;
impl View {
    pub fn entity_settings(&self, path: &EntityPath) -> Option<&Value> {
        let relative = EntityPath::from("ViewContents/overrides")
            .join(path)
            .join(&EntityPath::from("visualizers"))
            .to_string();
        self.settings["$entities"].get(relative.trim_start_matches('/'))
    }
    pub fn entity_behavior(&self, path: &EntityPath) -> Result<(bool, bool)> {
        let mut lineage = Vec::new();
        let mut current = Some(path.clone());
        while let Some(path) = current {
            current = path.parent();
            lineage.push(path);
            ensure!(
                lineage.len() <= 4096,
                "Entity override ancestry exceeds bound"
            );
        }
        let mut visible = true;
        let mut interactive = true;
        fn boolean(value: Option<&Value>) -> Result<Option<bool>> {
            let Some(value) = value else {
                return Ok(None);
            };
            if value.is_null() || value.as_array().is_some_and(Vec::is_empty) {
                return Ok(None);
            }
            let value = value
                .as_array()
                .and_then(|array| array.first())
                .unwrap_or(value);
            ensure!(
                value.is_boolean(),
                "Malformed per-entity blueprint behavior"
            );
            Ok(value.as_bool())
        }
        for path in lineage.iter().rev() {
            if let Some(settings) = self.entity_settings(path) {
                if let Some(value) = boolean(settings["EntityBehavior"].get("visible"))? {
                    visible = value;
                }
                if let Some(value) = boolean(settings["EntityBehavior"].get("interactive"))? {
                    interactive = value;
                }
            }
        }
        Ok((visible, interactive))
    }
}
