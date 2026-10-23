//! Transactional state reconstruction. Full entity replacement never retains absent parts.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd, Serialize, Deserialize)]
pub struct EntityKey {
    pub view_id: u32,
    pub entity_idx: u32,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Checkpoint {
    pub timeline_id: String,
    pub t: i64,
    pub next_ordinal: u64,
    pub scene: Value,
    pub blueprint: Value,
    pub provenance: Value,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Delta {
    pub timeline_id: String,
    pub t: i64,
    pub ordinal: u64,
    pub replace_entities: Vec<Value>,
    pub remove_keys: Vec<EntityKey>,
    #[serde(
        default,
        skip_serializing_if = "Option::is_none",
        deserialize_with = "crate::json::present_non_null"
    )]
    pub pinholes: Option<Vec<Value>>,
    #[serde(
        default,
        skip_serializing_if = "Option::is_none",
        deserialize_with = "crate::json::present_non_null"
    )]
    pub blueprint: Option<Value>,
    #[serde(
        default,
        skip_serializing_if = "Option::is_none",
        deserialize_with = "crate::json::present_non_null"
    )]
    pub decimated: Option<Vec<u32>>,
    pub provenance_updates: Value,
}

fn key(entity: &Value) -> Result<EntityKey> {
    Ok(EntityKey {
        view_id: entity["view_id"]
            .as_u64()
            .context("Missing view ID")?
            .try_into()?,
        entity_idx: entity["entity_idx"]
            .as_u64()
            .context("Missing entity ID")?
            .try_into()?,
    })
}
pub(crate) fn entity_map(scene: &Value) -> Result<BTreeMap<EntityKey, Value>> {
    let mut map = BTreeMap::new();
    for entity in scene["entities"]
        .as_array()
        .context("Missing scene entities")?
    {
        let id = key(entity)?;
        ensure!(
            map.insert(id, entity.clone()).is_none(),
            "Duplicate entity identity"
        );
        let mut kinds = BTreeSet::new();
        kinds.insert(entity["kind"].as_str().context("Missing entity kind")?);
        if let Some(parts) = entity.get("attachments") {
            for part in parts.as_array().context("Invalid attachments")? {
                ensure!(
                    kinds.insert(part["kind"].as_str().context("Missing attachment kind")?),
                    "Duplicate representation kind"
                );
            }
        }
    }
    Ok(map)
}
impl Checkpoint {
    pub fn validate(&self) -> Result<()> {
        ensure!(self.blueprint.is_object(), "Invalid checkpoint blueprint");
        ensure!(!self.timeline_id.is_empty(), "Empty timeline identity");
        ensure!(
            self.scene["timeline"].as_str() == Some(&self.timeline_id)
                && self.scene["t"].as_i64() == Some(self.t),
            "Checkpoint cursor mismatch"
        );
        entity_map(&self.scene)?;
        ensure!(
            serde_json::to_vec(&self.scene)?.len() <= super::MAX_METADATA,
            "Candidate metadata exceeds16MiB"
        );
        Ok(())
    }
    /// Work on a detached replacement. Any validation failure retains the previous state.
    pub fn apply(&mut self, delta: &Delta) -> Result<()> {
        ensure!(
            delta.timeline_id == self.timeline_id
                && delta.ordinal == self.next_ordinal
                && delta.t > self.t,
            "Delta source/time/ordinal mismatch"
        );
        let mut map = entity_map(&self.scene)?;
        let mut removed = BTreeSet::new();
        for key in &delta.remove_keys {
            ensure!(
                removed.insert(*key) && map.remove(key).is_some(),
                "Duplicate or missing removal"
            );
        }
        let mut replaced = BTreeSet::new();
        for entity in &delta.replace_entities {
            let id = key(entity)?;
            ensure!(
                !removed.contains(&id) && replaced.insert(id),
                "Contradictory/duplicate entity replacement"
            );
            map.insert(id, entity.clone());
        }
        let mut next = self.clone();
        next.t = delta.t;
        next.next_ordinal = delta
            .ordinal
            .checked_add(1)
            .context("Transition ordinal exhausted")?;
        next.scene["entities"] = serde_json::to_value(map.into_values().collect::<Vec<_>>())?;
        next.scene["t"] = Value::from(delta.t);
        if let Some(pinholes) = &delta.pinholes {
            next.scene["pinholes"] = serde_json::to_value(pinholes)?;
        }
        if let Some(decimated) = &delta.decimated {
            next.scene["decimated"] = serde_json::to_value(decimated)?;
        }
        if let Some(blueprint) = &delta.blueprint {
            next.blueprint = blueprint.clone();
        }
        // Provenance updates are complete replacements; empty objects clear prior metadata.
        next.provenance = delta.provenance_updates.clone();
        next.validate()?;
        *self = next;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn replacements_remove_attachments_and_failures_are_atomic() -> Result<()> {
        let mut state = Checkpoint {
            timeline_id: "log_time".into(),
            t: i64::MIN,
            next_ordinal: 0,
            scene: json!({"timeline":"log_time","t":i64::MIN,"entities":[{"view_id":1,"entity_idx":2,"kind":"points","attachments":[{"kind":"lines"}]}]}),
            blueprint: json!({}),
            provenance: json!({}),
        };
        state.validate()?;
        let delta = Delta {
            timeline_id: "log_time".into(),
            t: i64::MIN + 1,
            ordinal: 0,
            replace_entities: vec![json!({"view_id":1,"entity_idx":2,"kind":"points"})],
            remove_keys: vec![],
            pinholes: None,
            blueprint: None,
            decimated: None,
            provenance_updates: json!({}),
        };
        state.apply(&delta)?;
        assert!(state.scene["entities"][0].get("attachments").is_none());
        let before = serde_json::to_value(&state)?;
        let mut invalid = delta;
        invalid.t += 1;
        invalid.ordinal = 1;
        invalid.remove_keys.push(EntityKey {
            view_id: 1,
            entity_idx: 2,
        });
        assert!(state.apply(&invalid).is_err());
        assert_eq!(before, serde_json::to_value(&state)?);
        Ok(())
    }
}
