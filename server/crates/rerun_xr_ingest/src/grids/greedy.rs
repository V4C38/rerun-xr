use anyhow::{Result, ensure};
use rerun_xr_protocol::meshes::MeshTile;
use std::{collections::BTreeMap, sync::Arc};
pub type BrickCoord = [i32; 3];
pub type VoxelCells = BTreeMap<[i32; 3], [u8; 4]>;
const EDGE: i32 = 32;
type LocalCell = ([i8; 3], [u8; 4]);
#[derive(Clone, Debug)]
pub struct BrickDraw {
    pub coordinate: BrickCoord,
    pub mesh: Arc<MeshTile>,
}
#[derive(Clone, Debug)]
pub struct VoxelMeshes {
    pub draws: Vec<BrickDraw>,
    pub source_cells: usize,
    pub delivered_cells: usize,
    pub triangles: usize,
    pub reduction_shift: u32,
    pub cache_hits: usize,
}
#[derive(Clone, Debug, PartialEq, Eq, PartialOrd, Ord)]
struct GeometryKey {
    cells: Vec<LocalCell>,
    border: [u32; 192],
}
struct Cached {
    mesh: Arc<MeshTile>,
    used: u64,
    bytes: usize,
}
/// LRU residency includes keys and mesh storage. Returned snapshots own independent Arc leases.
pub struct GridCache {
    entries: BTreeMap<GeometryKey, Cached>,
    limit: usize,
    bytes: usize,
    clock: u64,
    pub(super) uniform: super::uniform::LatticeCache,
}
impl Default for GridCache {
    fn default() -> Self {
        Self::new(64 * 1024 * 1024)
    }
}
impl GridCache {
    pub fn new(limit: usize) -> Self {
        Self {
            entries: BTreeMap::new(),
            limit,
            bytes: 0,
            clock: 0,
            uniform: Default::default(),
        }
    }
    pub fn resident_bytes(&self) -> usize {
        self.bytes + self.uniform.bytes()
    }
    pub fn entry_count(&self) -> usize {
        self.entries.len()
    }
    pub fn clear(&mut self) {
        self.entries.clear();
        self.bytes = 0;
        self.uniform.clear();
    }
    pub(super) fn reserve_metadata(&mut self, bytes: usize) -> bool {
        if self.uniform.bytes() + bytes > self.limit.min(1024 * 1024) {
            return false;
        }
        self.evict_for(bytes);
        true
    }
    fn evict_for(&mut self, bytes: usize) {
        while self.bytes + self.uniform.bytes() + bytes > self.limit {
            let Some(old) = self
                .entries
                .iter()
                .min_by_key(|(_, entry)| entry.used)
                .map(|(key, _)| key.clone())
            else {
                break;
            };
            self.bytes -= self.entries.remove(&old).unwrap().bytes;
        }
    }
    fn get(&mut self, key: &GeometryKey) -> Option<Arc<MeshTile>> {
        self.clock = self.clock.wrapping_add(1);
        let entry = self.entries.get_mut(key)?;
        entry.used = self.clock;
        Some(entry.mesh.clone())
    }
    fn put(&mut self, key: GeometryKey, mesh: Arc<MeshTile>) {
        let bytes = key.cells.capacity() * std::mem::size_of::<([i8; 3], [u8; 4])>()
            + std::mem::size_of::<GeometryKey>()
            + std::mem::size_of::<Cached>()
            + 64
            + std::mem::size_of::<MeshTile>()
            + 16
            + mesh.positions.capacity() * 12
            + mesh.normals.capacity() * 12
            + mesh.colours.capacity() * 4
            + mesh.indices.capacity() * 4;
        if bytes + self.uniform.bytes() > self.limit {
            return;
        }
        self.evict_for(bytes);
        self.clock = self.clock.wrapping_add(1);
        self.bytes += bytes;
        self.entries.insert(
            key,
            Cached {
                mesh,
                used: self.clock,
                bytes,
            },
        );
    }
}
fn brick(index: [i32; 3]) -> BrickCoord {
    index.map(|value| value.div_euclid(EDGE))
}
fn local(index: [i32; 3]) -> [i8; 3] {
    index.map(|value| value.rem_euclid(EDGE) as i8)
}
fn occupied(cells: &VoxelCells, index: Option<[i32; 3]>) -> bool {
    index
        .and_then(|index| cells.get(&index))
        .is_some_and(|color| color[3] != 0)
}
fn geometry_key(cells: &VoxelCells, coord: BrickCoord, own: Vec<LocalCell>) -> GeometryKey {
    let mut border = [0u32; 192];
    for axis in 0..3 {
        let u = (axis + 1) % 3;
        let v = (axis + 2) % 3;
        for side in 0..2 {
            for row in 0..32 {
                for col in 0..32 {
                    let mut p = coord.map(|value| i64::from(value) * 32);
                    p[axis] += if side == 0 { -1 } else { 32 };
                    p[u] += col;
                    p[v] += row;
                    let index = p.map(i32::try_from);
                    if let [Ok(x), Ok(y), Ok(z)] = index
                        && occupied(cells, Some([x, y, z]))
                    {
                        border[(axis * 2 + side) * 32 + row as usize] |= 1u32 << col;
                    }
                }
            }
        }
    }
    GeometryKey { cells: own, border }
}
fn tile(key: &GeometryKey, max_triangles: usize) -> Option<MeshTile> {
    let own: BTreeMap<[i8; 3], [u8; 4]> = key.cells.iter().copied().collect();
    let mut mesh = MeshTile::default();
    for axis in 0..3 {
        let u = (axis + 1) % 3;
        let v = (axis + 2) % 3;
        for side in 0..2 {
            let sign = if side == 0 { -1 } else { 1 };
            for slice in 0..32i8 {
                let mut mask = [[None; 32]; 32];
                for row in 0..32i8 {
                    for col in 0..32i8 {
                        let mut p = [0i8; 3];
                        p[axis] = slice;
                        p[u] = col;
                        p[v] = row;
                        let Some(color) = own.get(&p).copied() else {
                            continue;
                        };
                        if color[3] == 0 {
                            continue;
                        }
                        let mut adjacent = p;
                        adjacent[axis] += sign;
                        let hidden = if adjacent[axis] < 0 || adjacent[axis] >= 32 {
                            key.border[(axis * 2 + side) * 32 + row as usize] & (1u32 << col) != 0
                        } else {
                            own.get(&adjacent).is_some_and(|color| color[3] != 0)
                        };
                        if !hidden {
                            mask[row as usize][col as usize] = Some(color);
                        }
                    }
                }
                for row in 0..32 {
                    let mut col = 0;
                    while col < 32 {
                        let Some(color) = mask[row][col] else {
                            col += 1;
                            continue;
                        };
                        let mut width = 1;
                        while col + width < 32 && mask[row][col + width] == Some(color) {
                            width += 1;
                        }
                        let mut height = 1;
                        'rows: while row + height < 32 {
                            if mask[row + height][col..col + width]
                                .iter()
                                .any(|cell| *cell != Some(color))
                            {
                                break 'rows;
                            }
                            height += 1;
                        }
                        for line in mask.iter_mut().skip(row).take(height) {
                            for cell in line.iter_mut().skip(col).take(width) {
                                *cell = None;
                            }
                        }
                        if mesh.indices.len() / 3 + 2 > max_triangles {
                            return None;
                        }
                        let mut origin = [0f32; 3];
                        origin[axis] = f32::from(slice) + if side == 0 { 0. } else { 1. };
                        origin[u] = col as f32;
                        origin[v] = row as f32;
                        let mut a = origin;
                        let mut b = origin;
                        let mut c = origin;
                        a[u] += width as f32;
                        b[u] += width as f32;
                        b[v] += height as f32;
                        c[v] += height as f32;
                        let points = if side == 0 {
                            [origin, c, b, a]
                        } else {
                            [origin, a, b, c]
                        };
                        let first = mesh.positions.len() as u32;
                        mesh.positions.extend(points);
                        mesh.colours.extend([color; 4]);
                        let mut normal = [0.; 3];
                        normal[axis] = f32::from(sign);
                        mesh.normals.extend([normal; 4]);
                        mesh.indices.extend([
                            first,
                            first + 1,
                            first + 2,
                            first,
                            first + 2,
                            first + 3,
                        ]);
                        col += width;
                    }
                }
            }
        }
    }
    mesh.face_mode = 2;
    Some(mesh)
}
fn build(
    cells: &VoxelCells,
    cache: &mut GridCache,
    max_triangles: usize,
) -> Option<(Vec<BrickDraw>, usize, usize)> {
    let mut grouped: BTreeMap<BrickCoord, Vec<LocalCell>> = BTreeMap::new();
    for (&index, &color) in cells {
        if color[3] != 0 {
            grouped
                .entry(brick(index))
                .or_default()
                .push((local(index), color));
        }
    }
    let mut draws = Vec::new();
    let mut triangles = 0;
    let mut hits = 0;
    for (coord, own) in grouped {
        let key = geometry_key(cells, coord, own);
        let mesh = if let Some(mesh) = cache.get(&key) {
            hits += 1;
            mesh
        } else {
            let mesh = Arc::new(tile(&key, max_triangles - triangles)?);
            cache.put(key, mesh.clone());
            mesh
        };
        if mesh.indices.len() / 3 > max_triangles - triangles {
            return None;
        }
        if !mesh.indices.is_empty() {
            triangles += mesh.indices.len() / 3;
            draws.push(BrickDraw {
                coordinate: coord,
                mesh,
            });
        }
    }
    Some((draws, triangles, hits))
}
/// Deterministic global power-of-two coarsening preserves complete cells rather than truncating triangles.
/// A coarse cell keeps its lexicographically first source cell's color, independent of insertion order.
pub fn mesh_voxels(
    source: &VoxelCells,
    max_triangles: usize,
    cache: &mut GridCache,
) -> Result<VoxelMeshes> {
    if !source.values().any(|color| color[3] != 0) {
        return Ok(VoxelMeshes {
            draws: Vec::new(),
            source_cells: source.len(),
            delivered_cells: source.len(),
            triangles: 0,
            reduction_shift: 0,
            cache_hits: 0,
        });
    }
    ensure!(
        max_triangles >= 12,
        "Voxel triangle budget must permit one complete box (12 triangles)"
    );
    let source_cells = source.len();
    let mut cells = source.clone();
    let mut shift = 0;
    loop {
        if let Some((draws, triangles, cache_hits)) = build(&cells, cache, max_triangles) {
            return Ok(VoxelMeshes {
                draws,
                source_cells,
                delivered_cells: cells.len(),
                triangles,
                reduction_shift: shift,
                cache_hits,
            });
        }
        ensure!(shift < 32, "Voxel grid cannot fit its triangle budget");
        shift += 1;
        let mut reduced = VoxelCells::new();
        for (&index, &color) in source {
            if color[3] == 0 {
                continue;
            }
            let index = index.map(|value| (i64::from(value)).div_euclid(1i64 << shift) as i32);
            reduced.entry(index).or_insert(color);
        }
        cells = reduced;
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn cells(points: impl IntoIterator<Item = [i32; 3]>) -> VoxelCells {
        points.into_iter().map(|p| (p, [20, 40, 60, 255])).collect()
    }
    #[test]
    fn empty_and_fully_transparent_frames_clear_with_zero_triangle_budget() {
        for source in [
            VoxelCells::new(),
            BTreeMap::from([([0, 0, 0], [255, 0, 0, 0])]),
        ] {
            let result = mesh_voxels(&source, 0, &mut GridCache::default()).unwrap();
            assert!(result.draws.is_empty());
            assert_eq!(result.triangles, 0);
            assert_eq!(result.reduction_shift, 0);
        }
    }
    #[test]
    fn transparent_cells_cannot_erase_visible_occupancy_during_coarsening() {
        let source = BTreeMap::from([
            ([0, 0, 0], [255, 0, 0, 0]),
            ([1, 0, 0], [255; 4]),
            ([0, 1, 0], [255; 4]),
            ([1, 1, 0], [255; 4]),
        ]);
        let result = mesh_voxels(&source, 12, &mut GridCache::default()).unwrap();
        assert!(!result.draws.is_empty());
        assert!(
            result
                .draws
                .iter()
                .flat_map(|draw| &draw.mesh.colours)
                .all(|color| color[3] == 255)
        );
    }
    #[test]
    fn full_brick_is_six_quads_and_outward_normals() {
        let source =
            cells((0..32).flat_map(|x| (0..32).flat_map(move |y| (0..32).map(move |z| [x, y, z]))));
        let result = mesh_voxels(&source, 12, &mut GridCache::default()).unwrap();
        assert_eq!(result.triangles, 12);
        assert_eq!(result.draws.len(), 1);
        let mesh = &result.draws[0].mesh;
        for triangle in mesh.indices.chunks_exact(3) {
            let a = mesh.positions[triangle[0] as usize];
            let b = mesh.positions[triangle[1] as usize];
            let c = mesh.positions[triangle[2] as usize];
            let u = std::array::from_fn::<_, 3, _>(|i| b[i] - a[i]);
            let v = std::array::from_fn::<_, 3, _>(|i| c[i] - a[i]);
            let cross = [
                u[1] * v[2] - u[2] * v[1],
                u[2] * v[0] - u[0] * v[2],
                u[0] * v[1] - u[1] * v[0],
            ];
            let normal = mesh.normals[triangle[0] as usize];
            assert!(
                cross
                    .into_iter()
                    .zip(normal)
                    .map(|(a, b)| a * b)
                    .sum::<f32>()
                    > 0.
            );
        }
    }
    #[test]
    fn adjacent_brick_faces_hidden_negative_indices_and_shared_geometry() {
        let source = cells([[-1, 0, 0], [0, 0, 0], [64, 0, 0], [128, 0, 0]]);
        let mut cache = GridCache::default();
        let result = mesh_voxels(&source, 100, &mut cache).unwrap();
        assert_eq!(result.triangles, 44);
        assert_eq!(result.draws[0].coordinate, [-1, 0, 0]);
        assert!(Arc::ptr_eq(&result.draws[2].mesh, &result.draws[3].mesh));
        let again = mesh_voxels(&source, 100, &mut cache).unwrap();
        assert_eq!(again.cache_hits, 4);
    }
    #[test]
    fn update_border_only_invalidates_affected_neighbors_and_reverse_reuses() {
        let mut cache = GridCache::default();
        let source = cells([[31, 0, 0], [32, 0, 0], [96, 0, 0]]);
        let before = mesh_voxels(&source, 100, &mut cache).unwrap();
        let mut changed = source.clone();
        changed.remove(&[32, 0, 0]);
        let after = mesh_voxels(&changed, 100, &mut cache).unwrap();
        assert_eq!(after.triangles, 24);
        assert!(!Arc::ptr_eq(&before.draws[0].mesh, &after.draws[0].mesh));
        assert!(Arc::ptr_eq(&before.draws[2].mesh, &after.draws[1].mesh));
        let reverse = mesh_voxels(&source, 100, &mut cache).unwrap();
        assert!(Arc::ptr_eq(&before.draws[0].mesh, &reverse.draws[0].mesh));
        assert_eq!(
            mesh_voxels(&VoxelCells::new(), 100, &mut cache)
                .unwrap()
                .draws
                .len(),
            0
        );
    }
    #[test]
    fn budgets_reduce_complete_cells_and_cache_residency_is_bounded() {
        let source = cells([[0, 0, 0], [3, 0, 0], [12, 0, 0], [31, 0, 0]]);
        let mut cache = GridCache::new(2048);
        let result = mesh_voxels(&source, 12, &mut cache).unwrap();
        assert!(result.reduction_shift > 0);
        assert!(result.triangles <= 12);
        assert!(cache.resident_bytes() <= 2048);
        assert!(mesh_voxels(&source, 11, &mut cache).is_err());
    }
    #[test]
    fn material_boundary_prevents_merging_and_zero_alpha_does_not_occlude() {
        let mut source = cells([[0, 0, 0], [1, 0, 0]]);
        let mut cache = GridCache::default();
        assert_eq!(mesh_voxels(&source, 100, &mut cache).unwrap().triangles, 12);
        source.insert([1, 0, 0], [200, 0, 0, 255]);
        assert_eq!(mesh_voxels(&source, 100, &mut cache).unwrap().triangles, 20);
        source.insert([1, 0, 0], [0; 4]);
        assert_eq!(mesh_voxels(&source, 100, &mut cache).unwrap().triangles, 12);
    }
}
