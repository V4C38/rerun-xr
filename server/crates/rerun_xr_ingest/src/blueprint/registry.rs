//! Application-scoped selection. Owning StoreHub continues to hold all EntityDb data.
use super::{BlueprintLimits, BlueprintReader, RecordedBlueprint};
use anyhow::{Context, Result, ensure};
use re_entity_db::EntityDb;
use re_log_msg::LogMsg;
use re_log_types::StoreId;
use std::{
    collections::{BTreeMap, BTreeSet},
    sync::Arc,
};
#[derive(Clone, Default)]
pub struct BlueprintRegistry {
    active: BTreeMap<String, StoreId>,
    defaults: BTreeMap<String, StoreId>,
    readers: BTreeMap<String, BlueprintReader>,
}
impl BlueprintRegistry {
    pub fn cached_heap_bytes(&self) -> u64 {
        self.readers
            .values()
            .fold(0u64, |sum, reader| {
                sum.saturating_add(reader.cached_heap_bytes())
            })
            .saturating_add((self.active.len() + self.defaults.len()) as u64 * 512)
    }
    pub fn clear_caches(&mut self) {
        for reader in self.readers.values_mut() {
            reader.clear_cache();
        }
    }
    pub fn observe(&mut self, message: &LogMsg) -> Result<()> {
        if let LogMsg::BlueprintActivationCommand(command) = message {
            ensure!(
                !command.blueprint_id.is_recording(),
                "Blueprint activation targeted a recording store"
            );
            let app = command.blueprint_id.application_id().to_string();
            ensure!(
                self.active.contains_key(&app)
                    || self.defaults.contains_key(&app)
                    || self
                        .active
                        .keys()
                        .chain(self.defaults.keys())
                        .collect::<BTreeSet<_>>()
                        .len()
                        < 64,
                "Blueprint application activation count exceeds bound"
            );
            if command.make_active {
                self.active
                    .insert(app.clone(), command.blueprint_id.clone());
            }
            if command.make_default {
                self.defaults.insert(app, command.blueprint_id.clone());
            }
        }
        Ok(())
    }
    pub fn read_for<'a>(
        &mut self,
        recording: &StoreId,
        stores: impl IntoIterator<Item = (&'a StoreId, &'a EntityDb)>,
    ) -> Result<Option<Arc<RecordedBlueprint>>> {
        ensure!(
            recording.is_recording(),
            "Blueprint selection needs a recording store"
        );
        let stores: Vec<_> = stores.into_iter().collect();
        ensure!(
            stores.len() <= 128,
            "Blueprint source store inventory exceeds bound"
        );
        ensure!(
            stores.iter().any(|(id, _)| *id == recording),
            "Unknown recording for blueprint selection"
        );
        let app = recording.application_id().to_string();
        let candidates: Vec<_> = stores
            .iter()
            .filter(|(id, _)| {
                !id.is_recording() && id.application_id() == recording.application_id()
            })
            .collect();
        if candidates.is_empty() {
            return Ok(None);
        }
        let wanted = self.active.get(&app).or_else(|| self.defaults.get(&app));
        let (_, db) = if let Some(wanted) = wanted {
            candidates
                .iter()
                .find(|(id, _)| *id == wanted)
                .copied()
                .context("Activated blueprint store is unavailable for this application")?
        } else {
            ensure!(
                candidates.len() == 1,
                "Multiple recorded blueprints for this application have no activation/default; explicit selection required"
            );
            candidates[0]
        };
        ensure!(
            self.readers.contains_key(&app) || self.readers.len() < 8,
            "Blueprint application reader count exceeds bound"
        );
        self.readers
            .entry(app)
            .or_insert(BlueprintReader::new(BlueprintLimits::default())?)
            .read(db)
            .map(Some)
    }
}
