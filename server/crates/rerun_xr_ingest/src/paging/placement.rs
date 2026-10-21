//! Exact placement-owner grids and retained original shape rows. Dependency
//! pages never acquire visible membership or change a child geometry's clock.
use super::{budget::PageTicket, plan::CompiledPage, source::PagedSource};
use crate::{StoreHub, transform_clock::TransformClockPlan};
use anyhow::{Context, Result, ensure};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery};
use re_log_types::EntityPath;
use re_sdk_types::archetypes as a;
use std::collections::{BTreeMap, BTreeSet};

impl PagedSource {
    pub fn placement_page_dependencies(
        &self,
        metadata: &StoreHub,
        plan: &mut CompiledPage,
        clocks: &TransformClockPlan,
        retained_rows: &BTreeMap<String, BTreeSet<i64>>,
        ticket: &PageTicket,
    ) -> Result<()> {
        ticket.check()?;
        self.validate_source()?;
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == plan.store)
            .map(|(_, r)| r)
            .context("Unknown placement recording")?;
        let timeline = recording
            .db
            .timelines()
            .into_keys()
            .find(|name| name.as_str() == plan.timeline)
            .context("Unknown placement timeline")?;
        let engine = recording.db.storage_engine();
        let store = engine.store();
        let schema = store.schema();
        let chunks = plan.chunks.entry(plan.store.clone()).or_default();
        let clear = a::Clear::descriptor_is_recursive().component;
        let mut work = 0usize;
        let mut append = |query: re_chunk_store::QueryResults| -> Result<()> {
            work += 1;
            ensure!(
                work <= 65536,
                "Placement dependencies exceed bounded query allowance"
            );
            chunks.extend(query.missing_virtual);
            chunks.extend(query.chunks.into_iter().map(|chunk| chunk.id()));
            ensure!(
                chunks.len() <= 65536,
                "Placement dependencies exceed bounded chunk allowance"
            );
            Ok(())
        };
        for owner in clocks.sources() {
            ticket.check()?;
            let path = EntityPath::parse_forgiving(&owner.path);
            let components = schema
                .all_components_for_entity(&path)
                .into_iter()
                .flatten()
                .copied()
                .filter(|&component| {
                    schema
                        .entity_component_descriptor(&path, component)
                        .and_then(|d| d.archetype)
                        .is_some_and(|a| {
                            matches!(
                                a.as_str(),
                                "rerun.archetypes.Transform3D"
                                    | "rerun.archetypes.Pinhole"
                                    | "rerun.archetypes.CoordinateFrame"
                            )
                        })
                })
                .collect::<Vec<_>>();
            append(store.latest_at_relevant_chunks_for_components(
                ChunkTrackingMode::Report,
                &LatestAtQuery::new(timeline, owner.sample_time),
                &path,
                &components,
            ))?;
            plan.dependency_paths.insert(path.to_string());
            let mut ancestor = Some(path);
            while let Some(path) = ancestor {
                append(store.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(timeline, plan.cursor),
                    &path,
                    &[clear],
                ))?;
                plan.dependency_paths.insert(path.to_string());
                ancestor = path.parent();
            }
        }
        ensure!(
            retained_rows.len() <= 65536,
            "Retained shape source count exceeds bound"
        );
        for (path, times) in retained_rows {
            ticket.check()?;
            ensure!(
                times.len() <= 4096,
                "Retained original shape row count exceeds bound"
            );
            let path = EntityPath::parse_forgiving(path);
            ensure!(
                recording.db.is_known_entity(&path),
                "Unknown retained shape source"
            );
            for &time in times {
                append(store.latest_at_relevant_chunks_for_all_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(timeline, time),
                    &path,
                    true,
                ))?;
                // Original styles/annotations remain attached to that source row.
                // Current clears below remain authoritative over its lifetime.
                let mut ancestor = path.parent();
                while let Some(parent) = ancestor {
                    let components = schema
                        .all_components_for_entity(&parent)
                        .into_iter()
                        .flatten()
                        .copied()
                        .filter(|&component| {
                            schema
                                .entity_component_descriptor(&parent, component)
                                .and_then(|d| d.archetype)
                                .is_some_and(|a| a.as_str() == "rerun.archetypes.AnnotationContext")
                        })
                        .collect::<Vec<_>>();
                    if !components.is_empty() {
                        append(store.latest_at_relevant_chunks_for_components(
                            ChunkTrackingMode::Report,
                            &LatestAtQuery::new(timeline, time),
                            &parent,
                            &components,
                        ))?;
                    }
                    plan.dependency_paths.insert(parent.to_string());
                    ancestor = parent.parent();
                }
            }
            let mut ancestor = Some(path);
            while let Some(path) = ancestor {
                append(store.latest_at_relevant_chunks_for_components(
                    ChunkTrackingMode::Report,
                    &LatestAtQuery::new(timeline, plan.cursor),
                    &path,
                    &[clear],
                ))?;
                plan.dependency_paths.insert(path.to_string());
                ancestor = path.parent();
            }
        }
        ticket.check()?;
        Ok(())
    }
}
