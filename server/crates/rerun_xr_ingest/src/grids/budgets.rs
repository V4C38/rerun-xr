//! Cheap raster inventory and transactional aggregate resident-pixel allocation.
use super::GridRequest;
use anyhow::{Context as _, Result, ensure};
use re_chunk_store::LatestAtQuery;
use re_sdk_types::{
    archetypes::GridMap as G,
    components as c,
    encodings::{ChannelDatatype, ColorModel},
};
use std::collections::BTreeMap;

#[derive(Clone, Debug)]
pub struct GridRasterCandidate {
    pub path: String,
    pub source_resolution: [u32; 2],
    pub source_pixels: usize,
    /// Static primary data keeps full density before temporal rasters. Pose-only
    /// changes do not create another immutable texture and need no overlap lease.
    pub static_data: bool,
    /// Desired complete texture pixels, including tile halos, bounded to the
    /// shared cache's maximum. Dynamic allocation charges this twice.
    pub requested_pixels: usize,
}
impl GridRasterCandidate {
    pub fn overlap(&self) -> usize {
        if self.static_data { 1 } else { 2 }
    }
}
/// Deterministic max-min sharing within each precedence group. Every visible
/// map keeps presence; static rasters consume available full density first.
/// The return values are actual allocated pixels per epoch, not source pixels.
pub fn allocate_raster_budget(
    candidates: &[GridRasterCandidate],
    available: usize,
) -> Result<BTreeMap<String, usize>> {
    let minimum = candidates.iter().try_fold(0usize, |sum, c| {
        sum.checked_add(c.overlap())
            .context("Raster presence accounting overflow")
    })?;
    ensure!(
        available >= minimum,
        "Grid texture budget cannot preserve visible-map presence and temporal overlap ({minimum} pixels required)"
    );
    let mut quotas: BTreeMap<_, _> = candidates
        .iter()
        .map(|c| (c.path.clone(), 1usize))
        .collect();
    ensure!(
        quotas.len() == candidates.len(),
        "Duplicate raster candidate path"
    );
    let mut remaining = available - minimum;
    for is_static in [true, false] {
        let weight = if is_static { 1 } else { 2 };
        let mut active: Vec<_> = candidates
            .iter()
            .filter(|c| c.static_data == is_static && c.requested_pixels > 1)
            .collect();
        active.sort_by(|a, b| {
            a.requested_pixels
                .cmp(&b.requested_pixels)
                .then_with(|| a.path.cmp(&b.path))
        });
        while !active.is_empty() {
            let share = remaining / weight / active.len();
            if share == 0 {
                break;
            }
            if active[0].requested_pixels - 1 <= share {
                let c = active.remove(0);
                let extra = c.requested_pixels - 1;
                quotas.insert(c.path.clone(), c.requested_pixels);
                remaining -= extra * weight;
            } else {
                for c in active {
                    quotas.insert(c.path.clone(), 1 + share);
                    remaining -= share * weight;
                }
                break;
            }
        }
    }
    Ok(quotas)
}
pub(crate) fn validate_quotas(
    candidates: &[GridRasterCandidate],
    quotas: &BTreeMap<String, usize>,
    available: usize,
) -> Result<()> {
    ensure!(
        quotas.len() == candidates.len(),
        "Raster quotas must match visible candidates"
    );
    let mut cost = 0usize;
    for c in candidates {
        let quota = *quotas
            .get(&c.path)
            .context("Missing visible GridMap raster quota")?;
        ensure!(
            quota > 0 && quota <= rerun_xr_protocol::images::MAX_TEXTURE_PIXELS,
            "Invalid GridMap raster quota"
        );
        cost = cost
            .checked_add(
                quota
                    .checked_mul(c.overlap())
                    .context("Raster quota overflow")?,
            )
            .context("Aggregate raster quota overflow")?;
    }
    ensure!(
        cost <= available,
        "GridMap quotas exceed aggregate texture residency including temporal overlap"
    );
    Ok(())
}
impl crate::StoreHub {
    /// Query only descriptors, dimensions, presence and sampling metadata; no
    /// source pixel conversion, texture allocation, meshing or transform work.
    pub fn grid_raster_candidates_at(
        &self,
        request: &GridRequest<'_>,
    ) -> Result<Vec<GridRasterCandidate>> {
        ensure!(
            (1..=2).contains(&request.mesh_hz),
            "Grid class rate must be 1..=2Hz"
        );
        let temporal = self
            .timeline_info(request.store)?
            .into_iter()
            .find(|t| t.name == request.timeline)
            .context("Unknown grid timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.is_recording() && id.to_string() == request.store)
            .context("Unknown grid recording")?;
        let timeline = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == request.timeline)
            .context("Unknown grid timeline")?;
        let format = G::descriptor_format().component;
        let colormap = G::descriptor_colormap().component;
        let mut candidates = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if request
                .visible_paths
                .is_some_and(|visible| !visible.contains(&path.to_string()))
            {
                continue;
            }
            let Some(sample) = super::sampling::sample(
                recording,
                &crate::sampling::SamplingQuery {
                    rate_class: "meshes",
                    timeline,
                    cursor: request.time,
                    cap: request.mesh_hz,
                    temporal,
                },
                path,
                "GridMap",
            )?
            else {
                continue;
            };
            let result = recording.db.latest_at(
                &LatestAtQuery::new(timeline, sample.time),
                path,
                [format, colormap],
            );
            let static_data = sample.static_data;
            let formats = result
                .component_batch::<c::ImageFormat>(format)
                .unwrap_or_default();
            let maps = result
                .component_batch::<c::Colormap>(colormap)
                .unwrap_or_default();
            let resolution = formats
                .first()
                .map(|f| [f.0.width, f.0.height])
                .unwrap_or([0, 0]);
            let semantic = formats.first().is_some_and(|f| {
                f.0.pixel_format.is_none()
                    && f.color_model() == ColorModel::L
                    && f.datatype() == ChannelDatatype::U8
            }) && maps.first().is_some_and(|map| (*map as u8) >= 10);
            let source_pixels = (resolution[0] as usize).saturating_mul(resolution[1] as usize);
            let requested_pixels = super::raster::allocated_pixels_bounded(
                resolution[0] as usize,
                resolution[1] as usize,
                !semantic,
            );
            candidates.push(GridRasterCandidate {
                path: path.to_string(),
                source_resolution: resolution,
                source_pixels,
                static_data,
                requested_pixels,
            });
        }
        Ok(candidates)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn c(path: &str, pixels: usize, static_data: bool) -> GridRasterCandidate {
        GridRasterCandidate {
            path: path.into(),
            source_resolution: [pixels as u32, 1],
            source_pixels: pixels,
            static_data,
            requested_pixels: pixels,
        }
    }
    #[test]
    fn static_priority_dynamic_overlap_and_presence_are_transactional() -> Result<()> {
        let candidates = [
            c("/static", 100, true),
            c("/dynamic-a", 100, false),
            c("/dynamic-b", 100, false),
        ];
        let q = allocate_raster_budget(&candidates, 120)?;
        assert_eq!(
            (q["/static"], q["/dynamic-a"], q["/dynamic-b"]),
            (100, 5, 5)
        );
        validate_quotas(&candidates, &q, 120)?;
        assert!(allocate_raster_budget(&candidates, 4).is_err());
        assert!(validate_quotas(&candidates, &q, 119).is_err());
        Ok(())
    }
    #[test]
    fn max_min_sharing_redistributes_small_maps_and_is_order_independent() -> Result<()> {
        let mut candidates = vec![
            c("/a", 5, true),
            c("/b", 100, true),
            c("/c", 100, true),
            c("/d", 100, false),
        ];
        let q = allocate_raster_budget(&candidates, 57)?;
        assert_eq!((q["/a"], q["/b"], q["/c"], q["/d"]), (5, 25, 25, 1));
        candidates.reverse();
        assert_eq!(allocate_raster_budget(&candidates, 57)?, q);
        Ok(())
    }
}

pub type GridGeometryKey = (String, &'static str);
#[derive(Clone, Debug)]
pub struct GridVoxelCandidate {
    pub path: String,
    pub source_kind: &'static str,
    pub source_cells: usize,
    pub static_data: bool,
    pub minimum_triangles: usize,
    pub requested_triangles: usize,
    pub reason: Option<String>,
}
impl GridVoxelCandidate {
    pub fn key(&self) -> GridGeometryKey {
        (self.path.clone(), self.source_kind)
    }
}
/// At the coarsest permitted power-of-two grid, every i32 coordinate maps to
/// one of eight signed octants. Each octant occupies its own 32³ brick: count
/// its exposed faces directly, without constructing any large mesh buffers.
fn voxel_presence(cells: &super::VoxelCells) -> usize {
    let occupied: std::collections::BTreeSet<_> = cells
        .iter()
        .filter(|(_, color)| color[3] != 0)
        .map(|(p, _)| p.map(|v| if v < 0 { -1 } else { 0 }))
        .collect();
    occupied
        .iter()
        .map(|p| {
            (0..3)
                .map(|axis| {
                    [-1, 1]
                        .into_iter()
                        .filter(|delta| {
                            let mut neighbor = *p;
                            neighbor[axis] += delta;
                            !occupied.contains(&neighbor)
                        })
                        .count()
                        * 2
                })
                .sum::<usize>()
        })
        .sum()
}
pub fn allocate_voxel_triangle_budget(
    candidates: &[GridVoxelCandidate],
    available: usize,
) -> Result<BTreeMap<GridGeometryKey, usize>> {
    let minimum = candidates.iter().try_fold(0usize, |sum, c| {
        sum.checked_add(c.minimum_triangles)
            .context("Voxel presence accounting overflow")
    })?;
    ensure!(
        available >= minimum,
        "Triangle budget cannot preserve complete visible voxel cells ({minimum} triangles required)"
    );
    let mut quotas: BTreeMap<_, _> = candidates
        .iter()
        .map(|c| (c.key(), c.minimum_triangles))
        .collect();
    ensure!(
        quotas.len() == candidates.len(),
        "Duplicate voxel candidate identity"
    );
    let mut remaining = available - minimum;
    for is_static in [true, false] {
        let mut active: Vec<_> = candidates
            .iter()
            .filter(|c| c.static_data == is_static && c.requested_triangles > c.minimum_triangles)
            .collect();
        active.sort_by(|a, b| {
            (a.requested_triangles - a.minimum_triangles)
                .cmp(&(b.requested_triangles - b.minimum_triangles))
                .then_with(|| a.key().cmp(&b.key()))
        });
        while !active.is_empty() {
            let share = remaining / active.len();
            if share == 0 {
                break;
            }
            let c = active[0];
            let extra = c.requested_triangles - c.minimum_triangles;
            if extra <= share {
                let c = active.remove(0);
                quotas.insert(c.key(), c.requested_triangles);
                remaining -= extra;
            } else {
                for c in active {
                    quotas.insert(c.key(), c.minimum_triangles + share);
                    remaining -= share;
                }
                break;
            }
        }
    }
    Ok(quotas)
}
pub(crate) fn validate_triangle_quotas(
    candidates: &[GridVoxelCandidate],
    quotas: &BTreeMap<GridGeometryKey, usize>,
    available: usize,
) -> Result<()> {
    ensure!(
        quotas.len() == candidates.len(),
        "Voxel quotas must match visible candidate identities"
    );
    let mut cost = 0usize;
    for c in candidates {
        let quota = *quotas
            .get(&c.key())
            .context("Missing visible voxel triangle quota")?;
        ensure!(
            quota >= c.minimum_triangles,
            "Voxel quota cannot preserve complete-cell presence"
        );
        cost = cost
            .checked_add(quota)
            .context("Voxel aggregate triangle quota overflow")?;
    }
    ensure!(
        cost <= available,
        "Voxel quotas exceed aggregate triangle budget"
    );
    Ok(())
}
impl crate::StoreHub {
    /// Prepare occupancy/style metadata and strict uniform-box classification,
    /// without generating greedy mesh vertices or allocating texture data.
    pub fn grid_voxel_candidates_at(
        &self,
        request: &GridRequest<'_>,
        cache: &mut super::GridCache,
    ) -> Result<Vec<GridVoxelCandidate>> {
        self.grid_voxel_candidates_at_with_options(
            request,
            cache,
            &crate::pose_options::GeometryOptions::default(),
        )
    }
    pub fn grid_voxel_candidates_at_with_options(
        &self,
        request: &GridRequest<'_>,
        cache: &mut super::GridCache,
        options: &crate::pose_options::GeometryOptions,
    ) -> Result<Vec<GridVoxelCandidate>> {
        options.validate()?;
        ensure!(
            (1..=2).contains(&request.mesh_hz),
            "Grid class rate must be 1..=2Hz"
        );
        let temporal = self
            .timeline_info(request.store)?
            .into_iter()
            .find(|t| t.name == request.timeline)
            .context("Unknown grid timeline")?
            .time_type
            != "sequence";
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.is_recording() && id.to_string() == request.store)
            .context("Unknown grid recording")?;
        let timeline = recording
            .db
            .timelines()
            .into_keys()
            .find(|n| n.as_str() == request.timeline)
            .context("Unknown grid timeline")?;
        let mut candidates = Vec::new();
        for path in recording.db.sorted_entity_paths() {
            if request
                .visible_paths
                .is_some_and(|visible| !visible.contains(&path.to_string()))
            {
                continue;
            }
            for kind in ["VoxelGridMap", "Boxes3D"] {
                // Posed Boxes obey zip/clamp solid semantics, never occupancy merging.
                if kind == "Boxes3D"
                    && options
                        .poses
                        .get(&path.to_string())
                        .is_some_and(|poses| !poses.is_empty())
                {
                    continue;
                }
                let Some(sample) = super::sampling::sample(
                    recording,
                    &crate::sampling::SamplingQuery {
                        rate_class: "meshes",
                        timeline,
                        cursor: request.time,
                        cap: request.mesh_hz,
                        temporal,
                    },
                    path,
                    kind,
                )?
                else {
                    continue;
                };
                let query = LatestAtQuery::new(timeline, sample.time);
                let static_data = sample.static_data;
                let prepared = if kind == "VoxelGridMap" {
                    super::extract::read_cells(&recording.db, &query, path)
                        .map(|v| v.map(|(cells, _, count)| (cells, count)))
                } else {
                    super::uniform::read_cells(recording, &query, path, request.store, cache)
                        .map(|v| v.map(|(cells, _, count)| (cells, count)))
                };
                let (count, minimum, requested, reason) = match prepared {
                    Ok(Some((cells, count))) => {
                        let minimum = voxel_presence(&cells);
                        let requested = cells
                            .values()
                            .filter(|color| color[3] != 0)
                            .count()
                            .saturating_mul(12);
                        (count, minimum, requested, None)
                    }
                    Ok(None) => continue,
                    Err(error) => (0, 0, 0, Some(error.to_string())),
                };
                candidates.push(GridVoxelCandidate {
                    path: path.to_string(),
                    source_kind: kind,
                    source_cells: count,
                    static_data,
                    minimum_triangles: minimum,
                    requested_triangles: requested,
                    reason,
                });
            }
        }
        Ok(candidates)
    }
}

#[cfg(test)]
mod voxel_tests {
    use super::*;
    #[test]
    fn signed_octant_presence_matches_real_brick_seams_without_building_meshes() -> Result<()> {
        let cells: super::super::VoxelCells = (-1..=0)
            .flat_map(|x| (-1..=0).flat_map(move |y| (-1..=0).map(move |z| ([x, y, z], [255; 4]))))
            .collect();
        assert_eq!(voxel_presence(&cells), 48);
        let mesh = super::super::mesh_voxels(&cells, 48, &mut super::super::GridCache::default())?;
        assert_eq!(mesh.triangles, 48);
        assert!(
            super::super::mesh_voxels(&cells, 47, &mut super::super::GridCache::default()).is_err()
        );
        Ok(())
    }
    #[test]
    fn triangle_allocation_preserves_mixed_kinds_static_precedence_and_rejects_presence_loss()
    -> Result<()> {
        let c = |kind, static_data, minimum, requested| GridVoxelCandidate {
            path: "/same".into(),
            source_kind: kind,
            source_cells: 10,
            static_data,
            minimum_triangles: minimum,
            requested_triangles: requested,
            reason: None,
        };
        let candidates = [
            c("VoxelGridMap", true, 24, 96),
            c("Boxes3D", false, 12, 100),
        ];
        let quotas = allocate_voxel_triangle_budget(&candidates, 120)?;
        assert_eq!(quotas[&("/same".into(), "VoxelGridMap")], 96);
        assert_eq!(quotas[&("/same".into(), "Boxes3D")], 24);
        validate_triangle_quotas(&candidates, &quotas, 120)?;
        assert!(allocate_voxel_triangle_budget(&candidates, 35).is_err());
        assert!(validate_triangle_quotas(&candidates, &quotas, 119).is_err());
        Ok(())
    }
}
