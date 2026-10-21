use crate::source_times::SourceTimes;
use std::{collections::BTreeSet, sync::Arc};
impl crate::Recording {
    pub(crate) fn component_extent(
        &self,
        timeline: re_log_types::TimelineName,
        path: &re_log_types::EntityPath,
        component: re_types_core::ComponentIdentifier,
    ) -> anyhow::Result<Option<[i64; 2]>> {
        let engine = self.db.storage_engine();
        if engine.store().entity_has_static_component(path, component) {
            return Ok(None);
        }
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(&self.db.store_id().to_string()) {
            return Ok(scope
                .index
                .entry(&crate::paging::index::TimeKey {
                    store: self.db.store_id().to_string(),
                    entity: path.to_string(),
                    timeline: timeline.to_string(),
                    component: component.to_string(),
                })
                .map(|entry| [entry.first, entry.last]));
        }
        let times = self.component_times(timeline, path, component)?;
        Ok(times.first().zip(times.last()).map(|(&lo, &hi)| [lo, hi]))
    }
    pub(crate) fn source_descriptors(
        &self,
        path: &re_log_types::EntityPath,
    ) -> Vec<re_types_core::ComponentDescriptor> {
        let engine = self.db.storage_engine();
        let schema = engine.store().schema();
        schema
            .all_components_for_entity(path)
            .into_iter()
            .flatten()
            .filter_map(|&component| schema.entity_component_descriptor(path, component))
            .collect()
    }

    pub(crate) fn component_times(
        &self,
        timeline: re_log_types::TimelineName,
        path: &re_log_types::EntityPath,
        component: re_types_core::ComponentIdentifier,
    ) -> anyhow::Result<Arc<SourceTimes>> {
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(&self.db.store_id().to_string()) {
            let key = crate::paging::index::TimeKey {
                store: self.db.store_id().to_string(),
                entity: path.to_string(),
                timeline: timeline.to_string(),
                component: component.to_string(),
            };
            return Ok(scope
                .index
                .times(&key, &scope.ticket)?
                .unwrap_or_else(|| Arc::new(SourceTimes::physical(BTreeSet::new()))));
        }
        let values = self
            .db
            .storage_engine()
            .store()
            .physical_chunks()
            .filter(|chunk| chunk.entity_path() == path)
            .flat_map(|chunk| chunk.iter_component_indices(timeline, component))
            .filter(|(time, _)| !time.is_static())
            .map(|(time, _)| time.as_i64())
            .collect();
        Ok(Arc::new(SourceTimes::physical(values)))
    }
    pub(crate) fn component_times_union(
        &self,
        timeline: re_log_types::TimelineName,
        drivers: &[(re_log_types::EntityPath, re_types_core::ComponentIdentifier)],
    ) -> anyhow::Result<Arc<SourceTimes>> {
        #[cfg(feature = "paging")]
        if let Some(scope) = crate::paging::context::current(&self.db.store_id().to_string()) {
            let keys = drivers
                .iter()
                .map(|(path, component)| crate::paging::index::TimeKey {
                    store: self.db.store_id().to_string(),
                    entity: path.to_string(),
                    timeline: timeline.to_string(),
                    component: component.to_string(),
                })
                .collect::<Vec<_>>();
            return Ok(scope
                .index
                .union(&keys, &scope.ticket)?
                .unwrap_or_else(|| Arc::new(SourceTimes::physical(BTreeSet::new()))));
        }
        let mut values = BTreeSet::new();
        for (path, component) in drivers {
            values.extend(
                self.component_times(timeline, path, *component)?
                    .iter()
                    .copied(),
            );
        }
        Ok(Arc::new(SourceTimes::physical(values)))
    }
}
