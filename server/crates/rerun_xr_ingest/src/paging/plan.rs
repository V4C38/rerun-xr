//! Compile source/view requirements against the complete virtual manifest.
//! Extraction paths remain authoritative; dependency pages do not gain view membership.
use super::{budget::PageTicket, index::TimeKey, source::PagedSource};
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_chunk::{ChunkId, ComponentIdentifier};
use re_chunk_store::{ChunkTrackingMode, LatestAtQuery, RangeQuery};
use re_log_types::{AbsoluteTimeRange, EntityPath};
use re_sdk_types::archetypes;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Debug, Clone)]
pub struct PageEntity {
    pub path: String,
    pub spatial: bool,
    pub range: Option<[i64; 2]>,
    pub sample_times: Vec<i64>,
}
#[derive(Debug, Clone)]
pub struct PagePlan {
    pub store: String,
    pub timeline: String,
    pub cursor: i64,
    pub entities: Vec<PageEntity>,
    pub origins: BTreeSet<String>,
    pub class_caps: Vec<u32>,
}
#[derive(Debug, Clone)]
pub struct CompiledPage {
    pub store: String,
    pub timeline: String,
    pub cursor: i64,
    pub chunks: BTreeMap<String, BTreeSet<ChunkId>>,
    pub visible_paths: BTreeSet<String>,
    pub dependency_paths: BTreeSet<String>,
}
fn append(
    target: &mut BTreeSet<ChunkId>,
    result: re_chunk_store::QueryResults,
    queries: &mut usize,
) -> Result<()> {
    *queries += 1;
    ensure!(
        *queries <= 65536,
        "Visible page dependency expansion exceeds query-work allowance"
    );
    target.extend(result.missing_virtual);
    target.extend(result.chunks.into_iter().map(|chunk| chunk.id()));
    ensure!(
        target.len() <= 65536,
        "Visible page set exceeds bounded chunk candidates"
    );
    Ok(())
}
fn inherited(archetype: Option<&str>) -> bool {
    matches!(
        archetype,
        Some(
            "rerun.archetypes.Clear"
                | "rerun.archetypes.AnnotationContext"
                | "rerun.archetypes.Transform3D"
                | "rerun.archetypes.CoordinateFrame"
                | "rerun.archetypes.Pinhole"
                | "rerun.archetypes.ViewCoordinates"
        )
    )
}
impl PagePlan {
    pub fn compile(
        &self,
        source: &PagedSource,
        metadata: &StoreHub,
        ticket: &PageTicket,
    ) -> Result<CompiledPage> {
        ticket.check()?;
        ensure!(
            self.entities.len() <= 65536
                && self.origins.len() <= 65536
                && !self.class_caps.is_empty()
                && self.class_caps.len() <= 32
                && self.class_caps.iter().all(|cap| (1..=30).contains(cap)),
            "Invalid or unbounded page plan"
        );
        let recording = metadata
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == self.store)
            .map(|(_, recording)| recording)
            .context("Unknown page-plan recording")?;
        let paged = source
            .stores
            .get(&self.store)
            .context("Source does not contain paged recording")?;
        let timelines = recording.query_timelines();
        let (name, timeline) = timelines
            .iter()
            .find(|(name, _)| name.as_str() == self.timeline)
            .context("Unknown page-plan timeline")?;
        let name = *name;
        let temporal = timeline.typ().is_temporal();
        let engine = recording.db.storage_engine();
        let store = engine.store();
        let schema = store.schema();
        let mut primary = BTreeSet::new();
        let mut dependencies = BTreeSet::new();
        let mut visible = BTreeSet::new();
        let mut inherited_paths = BTreeSet::new();
        let mut queries = 0usize;
        let mut query_times = BTreeSet::from([self.cursor]);
        // Include each class's absolute grid, not a cursor-relative interpolation.
        for &cap in &self.class_caps {
            let time = if temporal {
                rerun_xr_scene::temporal_sample(self.cursor, cap, f64::MAX)
            } else {
                rerun_xr_scene::sequence_sample(self.cursor, cap, 30)
            };
            if let Ok(time) = time {
                query_times.insert(time);
            }
        }
        let primary_times = query_times.clone();
        let clear = archetypes::Clear::descriptor_is_recursive().component;
        for entity in &self.entities {
            ticket.check()?;
            ensure!(
                entity.sample_times.len() <= 1024
                    && entity.range.is_none_or(|range| range[0] <= range[1]),
                "Invalid entity paging range/sample count"
            );
            let path = EntityPath::parse_forgiving(&entity.path);
            ensure!(
                recording.db.is_known_entity(&path),
                "Page plan references unknown source entity"
            );
            visible.insert(path.to_string());
            let mut times = primary_times.clone();
            times.extend(entity.sample_times.iter().copied());
            let earliest = *times.first().expect("cursor exists");
            for entry in source
                .index
                .entries_for(&self.store, &entity.path, &self.timeline)
            {
                if entry.first > earliest && entry.first <= self.cursor {
                    times.insert(entry.first);
                }
            }
            let mut ancestor = Some(path.clone());
            let mut latest_clear = None;
            while let Some(current) = ancestor {
                inherited_paths.insert(current.clone());
                let key = TimeKey {
                    store: self.store.clone(),
                    entity: current.to_string(),
                    timeline: self.timeline.clone(),
                    component: clear.to_string(),
                };
                if let Some(values) = source.index.times(&key, ticket)?
                    && let Some(&time) = values.range(..=self.cursor).next_back()
                {
                    latest_clear = Some(latest_clear.map_or(time, |old: i64| old.max(time)));
                }
                ancestor = current.parent();
            }
            // Presence immediately after a clear can precede the next full grid
            // cell. Source indices select that actual recorded update, never a
            // timestamp inferred from currently resident chunks.
            if let Some(cleared) = latest_clear
                && let Some(components) = schema.all_components_for_entity(&path)
            {
                for &component in components {
                    let key = TimeKey {
                        store: self.store.clone(),
                        entity: path.to_string(),
                        timeline: self.timeline.clone(),
                        component: component.to_string(),
                    };
                    if let Some(values) = source.index.times(&key, ticket)?
                        && let Some(&first) = values.range(cleared..=self.cursor).next()
                    {
                        times.insert(first);
                    }
                }
            }
            for &time in &times {
                append(
                    &mut primary,
                    paged.lazy.latest_at_relevant_chunks_for_all_components(
                        ChunkTrackingMode::Report,
                        &LatestAtQuery::new(name, time),
                        &path,
                        true,
                    ),
                    &mut queries,
                )?;
            }
            if let Some(range) = entity.range {
                times.insert(range[0]);
                times.insert(range[1]);
                append(
                    &mut primary,
                    paged.lazy.latest_at_relevant_chunks_for_all_components(
                        ChunkTrackingMode::Report,
                        &LatestAtQuery::new(name, range[0]),
                        &path,
                        true,
                    ),
                    &mut queries,
                )?;
                append(
                    &mut primary,
                    paged.lazy.range_relevant_chunks_for_all_components(
                        ChunkTrackingMode::Report,
                        &RangeQuery::new(name, AbsoluteTimeRange::new(range[0], range[1])),
                        &path,
                        true,
                    ),
                    &mut queries,
                )?;
            }
            query_times.extend(times);
            ensure!(
                query_times.len() <= 4096,
                "Visible page dependencies exceed distinct sampled-time allowance"
            );
            // Only source-indexed packet/configuration pages are dependencies.
            // Original global ordinals and lifetime identity do not depend on
            // which bounded GOP slice currently resides in this snapshot.
            if let Some(selection) = source.videos.select(
                &self.store,
                &self.timeline,
                &entity.path,
                self.cursor,
                None,
                ticket,
            )? {
                primary.extend(selection.dependencies(None, 32, 8 * 1024 * 1024 - 4096, ticket)?);
            }
            if let Some((asset, reference)) = source.videos.reference_dependency(
                &self.store,
                &self.timeline,
                &entity.path,
                self.cursor,
                ticket,
            )? {
                primary.insert(reference);
                let asset_path = EntityPath::parse_forgiving(&asset);
                append(
                    &mut primary,
                    paged.lazy.latest_at_relevant_chunks_for_all_components(
                        ChunkTrackingMode::Report,
                        &LatestAtQuery::new(name, self.cursor),
                        &asset_path,
                        true,
                    ),
                    &mut queries,
                )?;
                inherited_paths.insert(asset_path);
            }
        }

        // Calibrated RGB pairing is a dependency, not a visible image-view
        // subscription. Include the actual predecessor/successor source frames
        // around each sampled depth time, including a future nearest frame.
        let needs_rgb = self.entities.iter().any(|entity| {
            let path = EntityPath::parse_forgiving(&entity.path);
            schema
                .all_components_for_entity(&path)
                .is_some_and(|components| {
                    components.iter().any(|&component| {
                        schema
                            .entity_component_descriptor(&path, component)
                            .and_then(|d| d.archetype)
                            .is_some_and(|a| {
                                matches!(
                                    a.as_str(),
                                    "rerun.archetypes.DepthImage"
                                        | "rerun.archetypes.EncodedDepthImage"
                                )
                            })
                    })
                })
        });
        if needs_rgb {
            for path in recording.db.sorted_entity_paths() {
                let mut image_times = BTreeSet::new();
                if schema
                    .all_components_for_entity(path)
                    .is_some_and(|components| {
                        components.contains(&archetypes::Image::descriptor_buffer().component)
                            || components
                                .contains(&archetypes::EncodedImage::descriptor_blob().component)
                    })
                {
                    image_times.insert(self.cursor);
                }
                for component in [
                    archetypes::Image::descriptor_buffer().component,
                    archetypes::EncodedImage::descriptor_blob().component,
                ] {
                    let key = TimeKey {
                        store: self.store.clone(),
                        entity: path.to_string(),
                        timeline: self.timeline.clone(),
                        component: component.to_string(),
                    };
                    if let Some(times) = source.index.times(&key, ticket)? {
                        for &time in &query_times {
                            if let Some(&t) = times.range(..=time).next_back() {
                                image_times.insert(t);
                            }
                            if let Some(&t) = times.range(time..).next() {
                                image_times.insert(t);
                            }
                        }
                    }
                }
                if !image_times.is_empty() {
                    let mut current = Some(path.clone());
                    while let Some(path) = current {
                        inherited_paths.insert(path.clone());
                        current = path.parent();
                    }
                    for time in image_times {
                        append(
                            &mut primary,
                            paged.lazy.latest_at_relevant_chunks_for_all_components(
                                ChunkTrackingMode::Report,
                                &LatestAtQuery::new(name, time),
                                path,
                                true,
                            ),
                            &mut queries,
                        )?;
                    }
                }
            }
        }
        for origin in &self.origins {
            let mut path = Some(EntityPath::parse_forgiving(origin));
            while let Some(current) = path {
                inherited_paths.insert(current.clone());
                path = current.parent();
            }
        }
        // Named TF edges can live outside the visible entity hierarchy. Their
        // names are source values, so resolve the bounded recorded TF graph;
        // never assume an implicit parent or invent calibration.
        if self.entities.iter().any(|entity| {
            entity.spatial || {
                let path = EntityPath::parse_forgiving(&entity.path);
                schema
                    .all_components_for_entity(&path)
                    .is_some_and(|components| {
                        components.iter().any(|&component| {
                            schema
                                .entity_component_descriptor(&path, component)
                                .and_then(|descriptor| descriptor.archetype)
                                .is_some_and(|archetype| {
                                    matches!(
                                        archetype.as_str(),
                                        "rerun.archetypes.CoordinateFrame"
                                            | "rerun.archetypes.Pinhole"
                                            | "rerun.archetypes.DepthImage"
                                            | "rerun.archetypes.EncodedDepthImage"
                                            | "rerun.archetypes.Image"
                                            | "rerun.archetypes.EncodedImage"
                                            | "rerun.archetypes.SegmentationImage"
                                    )
                                })
                        })
                    })
            }
        }) || !self.origins.is_empty()
        {
            for path in recording.db.sorted_entity_paths() {
                if schema
                    .all_components_for_entity(path)
                    .is_some_and(|components| {
                        components.iter().any(|&component| {
                            schema
                                .entity_component_descriptor(path, component)
                                .and_then(|d| d.archetype)
                                .is_some_and(|a| a.as_str() == "rerun.archetypes.Transform3D")
                        })
                    })
                {
                    let mut current = Some(path.clone());
                    while let Some(path) = current {
                        inherited_paths.insert(path.clone());
                        current = path.parent();
                    }
                }
            }
        }
        let mut dependency_paths = BTreeSet::new();
        for path in inherited_paths {
            let Some(components) = schema.all_components_for_entity(&path) else {
                continue;
            };
            let components: Vec<ComponentIdentifier> = components
                .iter()
                .copied()
                .filter(|&component| {
                    schema
                        .entity_component_descriptor(&path, component)
                        .is_some_and(|d| inherited(d.archetype.as_ref().map(|a| a.as_str())))
                })
                .collect();
            if components.is_empty() {
                continue;
            }
            dependency_paths.insert(path.to_string());
            for &time in &query_times {
                append(
                    &mut dependencies,
                    store.latest_at_relevant_chunks_for_components(
                        ChunkTrackingMode::Report,
                        &LatestAtQuery::new(name, time),
                        &path,
                        &components,
                    ),
                    &mut queries,
                )?;
            }
            for entity in &self.entities {
                if let Some(range) = entity.range {
                    for &component in &components {
                        append(
                            &mut dependencies,
                            store.range_relevant_chunks(
                                ChunkTrackingMode::Report,
                                &RangeQuery::new(name, AbsoluteTimeRange::new(range[0], range[1])),
                                &path,
                                component,
                            ),
                            &mut queries,
                        )?;
                    }
                }
            }
        }
        primary.extend(dependencies);
        let chunks = BTreeMap::from([(self.store.clone(), primary)]);
        // Selected recorded blueprint rows already belong to charged source
        // metadata. They are shared by every snapshot, never decoded twice.
        Ok(CompiledPage {
            store: self.store.clone(),
            timeline: self.timeline.clone(),
            cursor: self.cursor,
            chunks,
            visible_paths: visible,
            dependency_paths,
        })
    }
}
