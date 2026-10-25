//! Aggregate density admission after independent transform/POSE updates. Only
//! over-budget geometry is reduced; source row times and placement metadata stay fixed.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Copy)]
struct Demand {
    requested: usize,
    minimum: usize,
    copies: usize,
    static_data: bool,
}
fn allocate(values: &[Demand], budget: usize) -> Result<Vec<usize>> {
    ensure!(
        values.len() <= 65536,
        "Retained density group bound exceeded"
    );
    let mut quota = values.iter().map(|value| value.minimum).collect::<Vec<_>>();
    let minimum = values
        .iter()
        .try_fold(0usize, |sum, value| {
            sum.checked_add(value.minimum.checked_mul(value.copies)?)
        })
        .context("Retained presence overflow")?;
    ensure!(
        minimum <= budget,
        "Transform/pose presence cannot fit the negotiated geometry budget"
    );
    let mut remaining = budget - minimum;
    for static_data in [true, false] {
        let ids = values
            .iter()
            .enumerate()
            .filter(|(_, value)| value.static_data == static_data)
            .map(|(i, _)| i)
            .collect::<Vec<_>>();
        let requested = ids
            .iter()
            .try_fold(0usize, |sum, &i| {
                sum.checked_add((values[i].requested - quota[i]).checked_mul(values[i].copies)?)
            })
            .context("Retained density overflow")?;
        if requested <= remaining {
            for &i in &ids {
                quota[i] = values[i].requested;
            }
            remaining -= requested;
            continue;
        }
        let stage = remaining;
        for &i in &ids {
            let extra = ((stage as u128 * (values[i].requested - quota[i]) as u128)
                / requested as u128) as usize;
            quota[i] += extra;
            remaining -= extra * values[i].copies;
        }
        // Weighted indivisibility can leave less than one additional copy. Stable
        // source ordering resolves the bounded rounding remainder without overspend.
        for &i in &ids {
            if quota[i] < values[i].requested && values[i].copies <= remaining {
                quota[i] += 1;
                remaining -= values[i].copies;
            }
        }
    }
    Ok(quota)
}
fn copies(part: &Value) -> usize {
    part["params"]["pose_count"].as_u64().unwrap_or(1).max(1) as usize
}
fn static_data(part: &Value) -> bool {
    part["rate"]["source_hz"].as_f64() == Some(0.)
}
fn insert(
    blobs: &mut crate::shared_blob::BlobMap,
    kind: [u8; 4],
    minor: u16,
    entity: u32,
    payload: Vec<u8>,
) -> Result<u64> {
    let id = blob_id(kind, &payload);
    blobs.insert(
        id,
        Header {
            fourcc: kind,
            minor,
            flags: 0,
            blob_id: id,
            entity_idx: entity,
            payload_len: payload.len().try_into()?,
        }
        .encode(&payload)?,
    );
    Ok(id)
}
pub fn reduce(
    client: &ClientSession,
    hub: &mut StoreHub,
    parts: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    poses: &pose_session::Plan,
) -> Result<()> {
    reduce_instances(client, hub, parts, blobs, poses)?;
    let indices = parts
        .iter()
        .enumerate()
        .filter(|(_, part)| part["kind"] == "points")
        .map(|(i, _)| i)
        .collect::<Vec<_>>();
    let demands = indices
        .iter()
        .map(|&i| -> Result<Demand> {
            let n = copies(&parts[i]);
            let total = parts[i]["density"]["delivered"].as_u64().unwrap_or(0) as usize;
            ensure!(
                total.is_multiple_of(n),
                "Retained point density must match pose cardinality"
            );
            let requested = total / n;
            Ok(Demand {
                requested,
                minimum: parts[i]["params"]["history_samples"].as_array().map_or(
                    usize::from(requested > 0),
                    |rows| {
                        rows.iter()
                            .filter(|row| row["points"].as_u64().unwrap_or(0) > 0)
                            .count()
                    },
                ),
                copies: n,
                static_data: static_data(&parts[i]),
            })
        })
        .collect::<Result<Vec<_>>>()?;
    let total = demands
        .iter()
        .try_fold(0usize, |sum, value| {
            sum.checked_add(value.requested.checked_mul(value.copies)?)
        })
        .context("Retained points overflow")?;
    let fixed = parts
        .iter()
        .filter(|part| part["kind"] != "points" && part["params"]["retained_kind"] == "points")
        .try_fold(0usize, |sum, part| {
            sum.checked_add(part["density"]["delivered"].as_u64().unwrap_or(0) as usize)
        })
        .context("Invalid retained point reservation overflow")?;
    let available = client
        .budget
        .checked_sub(fixed)
        .context("Invalid retained point reservations exceed budget")?;
    if total > available {
        let quotas = allocate(&demands, available)?;
        let store = client
            .store
            .as_deref()
            .context("Missing retained point store")?;
        for ((&i, demand), keep) in indices.iter().zip(&demands).zip(quotas) {
            if keep == demand.requested {
                continue;
            }
            let path = parts[i]["params"]["entity_path"]
                .as_str()
                .context("Missing retained point path")?
                .to_owned();
            let historical = parts[i]["params"]["history_samples"].is_array();
            let mut samples = if let Some(rows) = parts[i]["params"]["history_samples"].as_array() {
                ensure!(rows.len() <= 4096, "Retained history row bound exceeded");
                rows.clone()
            } else {
                vec![
                    json!({"sample_time":parts[i]["params"]["sample_time"],"points":demand.requested}),
                ]
            };
            let row_counts = samples
                .iter()
                .map(|row| {
                    row["points"]
                        .as_u64()
                        .and_then(|n| usize::try_from(n).ok())
                        .context("Invalid retained history point count")
                })
                .collect::<Result<Vec<_>>>()?;
            ensure!(
                row_counts.iter().sum::<usize>() == demand.requested,
                "Retained history count differs from delivered density"
            );
            let row_quotas = recorded_history::quotas(
                &row_counts,
                &row_counts
                    .iter()
                    .map(|&n| usize::from(n > 0))
                    .collect::<Vec<_>>(),
                keep,
            )?;
            let options = rerun_xr_ingest::pose_options::GeometryOptions {
                canonical_meshes: true,
                visible_paths: Some(BTreeSet::from([path.clone()])),
                ..Default::default()
            };
            let entity = parts[i]["entity_idx"]
                .as_u64()
                .context("Missing retained point identity")?
                .try_into()?;
            let mut ids = Vec::new();
            let mut count = 0usize;
            for (row, keep) in samples.iter_mut().zip(row_quotas) {
                if keep == 0 {
                    row["blob_ids"] = json!([]);
                    row["points"] = json!(0);
                    continue;
                }
                let sample = row["sample_time"]
                    .as_i64()
                    .context("Missing retained point source row")?;
                let rows = BTreeMap::from([((path.clone(), "points".into()), sample)]);
                let (_, source) = hub.with_retained_source_rows(&rows, |hub| {
                    hub.points_at_with_options(store, &client.timeline, client.time, 1, &options)
                })?;
                let source = source
                    .into_iter()
                    .find(|source| source.path == path && !source.points.is_empty())
                    .context("Retained point lifetime ended during pose admission")?;
                let mut row_ids = Vec::new();
                let mut row_count = 0;
                for (minor, payload) in source.encoded_tiles(keep)? {
                    let (tile, _) = rerun_xr_protocol::point_style::decode(&payload, minor)?;
                    row_count += tile.points.len();
                    row_ids.push(insert(blobs, *b"PNTS", u16::from(minor), entity, payload)?);
                }
                count += row_count;
                ids.extend(row_ids.iter().copied());
                row["blob_ids"] = json!(row_ids);
                row["points"] = json!(row_count);
            }
            if historical {
                parts[i]["params"]["history_samples"] = json!(samples);
            }
            parts[i]["blob_ids"] = json!(ids);
            parts[i]["density"]["delivered"] = json!(count * demand.copies);
            parts[i]["params"]["retained_lod_reason"] = json!(
                "point budget reapplied to the same source row after pose cardinality changed"
            );
        }
    }
    reduce_meshes(client, parts, blobs)
}
struct MeshGroup {
    tile: rerun_xr_protocol::meshes::MeshTile,
    texture: u64,
    minor: u16,
    entity: u32,
    copies: usize,
    static_data: bool,
}
fn reduce_meshes(
    client: &ClientSession,
    parts: &mut [Value],
    blobs: &mut crate::shared_blob::BlobMap,
) -> Result<()> {
    let mut groups = BTreeMap::<u64, MeshGroup>::new();
    let mut fixed = 0usize;
    for part in parts.iter() {
        if part["kind"] != "mesh" {
            if part["density"]["unit"] == "triangles" {
                fixed = fixed
                    .checked_add(part["density"]["delivered"].as_u64().unwrap_or(0) as usize)
                    .context("Fixed mesh triangles overflow")?;
            } else if part["kind"] == "voxel_grid" {
                fixed = fixed
                    .checked_add(part["params"]["triangles"].as_u64().unwrap_or(0) as usize)
                    .context("Voxel triangles overflow")?;
            } else if part["kind"] == "grid_map" {
                fixed = fixed
                    .checked_add(
                        part["params"]["tiles"]
                            .as_array()
                            .map_or(0, |tiles| tiles.len() * 2),
                    )
                    .context("Grid triangles overflow")?;
            }
            continue;
        }
        let draws = if let Some(draws) = part["params"]["mesh_draws"].as_array() {
            draws
                .iter()
                .map(|draw| {
                    Ok((
                        draw["blob_id"]
                            .as_u64()
                            .context("Missing retained mesh draw")?,
                        draw["pose_count"].as_u64().unwrap_or(1).max(1) as usize,
                    ))
                })
                .collect::<Result<Vec<_>>>()?
        } else {
            part["blob_ids"]
                .as_array()
                .context("Missing mesh IDs")?
                .iter()
                .map(|id| Ok((id.as_u64().context("Invalid mesh ID")?, copies(part))))
                .collect::<Result<Vec<_>>>()?
        };
        for (id, copies) in draws {
            if let Some(group) = groups.get_mut(&id) {
                group.copies = group
                    .copies
                    .checked_add(copies)
                    .context("Mesh copies overflow")?;
                group.static_data |= static_data(part);
                continue;
            }
            let frame = blobs.get(&id).context("Retained mesh payload missing")?;
            let header = Header::decode(frame)?;
            let (tile, texture) = if header.minor == 0 {
                (
                    rerun_xr_protocol::meshes::MeshTile::decode(&frame[24..])?,
                    0,
                )
            } else {
                rerun_xr_protocol::meshes::MeshTile::decode_minor1(&frame[24..])?
            };
            groups.insert(
                id,
                MeshGroup {
                    tile,
                    texture,
                    minor: header.minor,
                    entity: header.entity_idx,
                    copies,
                    static_data: static_data(part),
                },
            );
        }
    }
    let total = groups
        .values()
        .try_fold(fixed, |sum, group| {
            sum.checked_add((group.tile.indices.len() / 3).checked_mul(group.copies)?)
        })
        .context("Retained mesh total overflow")?;
    if total <= client.triangle_budget {
        return Ok(());
    }
    let available = client
        .triangle_budget
        .checked_sub(fixed)
        .context("Fixed voxel/grid triangles exceed budget after placement update")?;
    let demands = groups
        .values()
        .map(|group| -> Result<_> {
            let requested = group.tile.indices.len() / 3;
            let minimum = if requested == 0 {
                0
            } else {
                match rerun_xr_scene::simplify_mesh(&group.tile, 1) {
                    Ok(tile) => tile.indices.len() / 3,
                    Err(error) => {
                        error
                            .downcast_ref::<rerun_xr_scene::MeshBudgetError>()
                            .context("Mesh minimum cannot be determined")?
                            .retained_triangles
                    }
                }
            };
            Ok(Demand {
                requested,
                minimum,
                copies: group.copies,
                static_data: group.static_data,
            })
        })
        .collect::<Result<Vec<_>>>()?;
    let quotas = allocate(&demands, available)?;
    let mut replacements = BTreeMap::new();
    let mut counts = BTreeMap::new();
    for (((&id, group), demand), keep) in groups.iter().zip(&demands).zip(quotas) {
        if keep == demand.requested {
            counts.insert(id, keep);
            continue;
        }
        let tile = rerun_xr_scene::simplify_mesh(&group.tile, keep)?;
        let count = tile.indices.len() / 3;
        let payload = if group.minor == 0 {
            tile.encode()?
        } else {
            tile.encode_minor1(group.texture)?
        };
        let new_id = insert(blobs, *b"MESH", group.minor, group.entity, payload)?;
        replacements.insert(id, new_id);
        counts.insert(new_id, count);
    }
    for part in parts.iter_mut().filter(|part| part["kind"] == "mesh") {
        for id in part["blob_ids"]
            .as_array_mut()
            .context("Missing mesh references")?
        {
            if let Some(new) = id.as_u64().and_then(|id| replacements.get(&id)) {
                *id = json!(new);
            }
        }
        let count = if let Some(draws) = part["params"]["mesh_draws"].as_array_mut() {
            let mut count = 0usize;
            for draw in draws {
                let old = draw["blob_id"].as_u64().context("Missing mesh draw")?;
                let id = replacements.get(&old).copied().unwrap_or(old);
                draw["blob_id"] = json!(id);
                count = count
                    .checked_add(
                        counts[&id]
                            .checked_mul(draw["pose_count"].as_u64().unwrap_or(1).max(1) as usize)
                            .context("Mesh count overflow")?,
                    )
                    .context("Mesh count overflow")?;
            }
            count
        } else {
            part["blob_ids"]
                .as_array()
                .unwrap()
                .iter()
                .map(|id| counts[&id.as_u64().unwrap()] * copies(part))
                .sum()
        };
        part["density"]["delivered"] = json!(count);
        part["params"]["retained_lod_reason"] = json!(
            "triangle budget reapplied to retained immutable source geometry after pose cardinality changed"
        );
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn weighted_static_priority_preserves_presence_without_overspend() -> Result<()> {
        let values = [
            Demand {
                requested: 3,
                minimum: 1,
                copies: 2,
                static_data: true,
            },
            Demand {
                requested: 100,
                minimum: 1,
                copies: 1,
                static_data: false,
            },
        ];
        assert_eq!(allocate(&values, 9)?, [3, 3]);
        assert!(allocate(&values, 2).is_err());
        let indivisible = [
            Demand {
                requested: 10,
                minimum: 1,
                copies: 6,
                static_data: true,
            },
            Demand {
                requested: 10,
                minimum: 1,
                copies: 4,
                static_data: true,
            },
        ];
        let q = allocate(&indivisible, 13)?;
        assert_eq!(q, [1, 1]);
        Ok(())
    }
}

#[cfg(test)]
mod sdk_tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn logical_primitive_budget_rebuilds_whole_old_source_families_after_pose_representation_changes()
    -> Result<()> {
        use re_sdk_types::components as c;
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("retained_logical_instance_budget").memory()?;
        for frame in [0, 5] {
            rec.set_time_sequence("frame", frame);
            for path in ["world/a", "world/b"] {
                let x = if frame == 0 { 1. } else { 1000. };
                rec.log(
                    path,
                    &a::Ellipsoids3D::from_half_sizes([[0.1, 0.1, 0.1]; 4])
                        .with_centers((0..4).map(|i| [x + i as f32, 0., 2.]))
                        .with_fill_mode(c::FillMode::Solid),
                )?;
                let mut pose = a::InstancePoses3D::new().with_translations([[
                    if frame == 0 { 0. } else { 50. },
                    0.,
                    0.,
                ]]);
                if frame == 5 {
                    pose = pose.with_mat3x3([[[1., 0., 0.], [0.25, 1., 0.], [0., 0., 1.]]]);
                }
                rec.log(path, &pose)?;
            }
        }
        for frame in 0..30 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32, 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store.clone())?;
        client.timeline = "frame".into();
        client.time = 0;
        client.wire_minor = 1;
        client.instance_poses = true;
        client.placement_updates = true;
        client.cap = 1;
        client.scene(&mut hub)?;
        let original = client
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| {
                part["params"]["local_pose_baked"] == true
                    && part["params"]["primitive_counts"][1].is_u64()
            })
            .collect::<Vec<_>>();
        assert_eq!(original.len(), 2);
        assert!(original.iter().all(|part| part["kind"] == "instances"));
        let untouched = client.scene_parts.values();
        let paths = client.entities.keys().cloned().collect::<Vec<_>>();
        client.time = 7;
        client.instance_budget = 3;
        let mut frames = client.blobs.as_ref().clone();
        hub.with_transform_clock(&store, "frame", 7, 30, |hub| {
            let poses = pose_session::prepare(&client, hub, true, &paths, &mut frames)?;
            let refreshed = retained_placements::refresh(
                hub, &store, "frame", 7, &original, None, &poses, &frames,
            )?;
            assert!(refreshed.invalid.is_empty());
            let mut parts = refreshed.parts;
            frames.extend(refreshed.blobs);
            assert!(parts.iter().all(|part| part["kind"] == "mesh"));
            let mut impossible = client.clone();
            impossible.instance_budget = 1;
            let before = parts.clone();
            let mut rejected = parts.clone();
            assert!(reduce(&impossible, hub, &mut rejected, &mut frames, &poses).is_err());
            assert_eq!(rejected, before);
            reduce(&client, hub, &mut parts, &mut frames, &poses)?;
            assert_eq!(parts.len(), 2);
            let logical = parts
                .iter()
                .map(|part| part["params"]["primitive_counts"][1].as_u64().unwrap())
                .sum::<u64>();
            assert_eq!(logical, 3);
            for part in &parts {
                assert_eq!(part["kind"], "mesh");
                assert_eq!(part["params"]["sample_t"], 0);
                assert_eq!(part["params"]["primitive_counts"][0], 4);
                assert_eq!(part["params"]["root_from_geometry"][9], 7.);
                assert!(part["params"]["retained_lod_reason"].is_string());
                for id in part["blob_ids"].as_array().unwrap() {
                    let frame = &frames[&id.as_u64().unwrap()];
                    let (tile, _) =
                        rerun_xr_protocol::meshes::MeshTile::decode_minor1(&frame[24..])?;
                    assert!(
                        tile.positions
                            .iter()
                            .all(|point| point[0] > 50.8 && point[0] < 54.2)
                    );
                }
            }
            Ok(())
        })?;
        assert_eq!(client.scene_parts.values(), untouched);
        Ok(())
    }
    #[test]
    fn cardinality_growth_reduces_native_geometry_at_original_source_rows_and_rolls_back_impossible_presence()
    -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("retained_native_admission").memory()?;
        let triangles = (0..10u32)
            .flat_map(|y| {
                (0..10u32).flat_map(move |x| {
                    let a = y * 11 + x;
                    [[a, a + 1, a + 11], [a + 1, a + 12, a + 11]]
                })
            })
            .collect::<Vec<_>>();
        for frame in [0, 5] {
            rec.set_time_sequence("frame", frame);
            let offset = if frame == 0 { 0. } else { 1000. };
            rec.log(
                "world/cloud",
                &a::Points3D::new((0..100).map(|x| [offset + x as f32, 0., 2.])).with_radii([0.01]),
            )?;
            rec.log(
                "world/mesh",
                &a::Mesh3D::new(
                    (0..11).flat_map(|y| (0..11).map(move |x| [offset + x as f32, y as f32, 2.])),
                )
                .with_triangle_indices(triangles.clone())
                .with_vertex_colors([0xff0000ff]),
            )?;
            let translations = (0..if frame == 0 { 1 } else { 4 })
                .map(|x| [x as f32, 0., 0.])
                .collect::<Vec<_>>();
            for path in ["world/cloud", "world/mesh"] {
                rec.log(
                    path,
                    &a::InstancePoses3D::new().with_translations(translations.clone()),
                )?;
            }
        }
        for frame in 0..30 {
            rec.set_time_sequence("frame", frame);
            rec.log(
                "world",
                &a::Transform3D::from_translation([frame as f32 / 100., 0., 0.]),
            )?;
        }
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|entry| entry.recording)
            .unwrap()
            .store_id;
        let mut client = ClientSession::default();
        client.activate(&hub, store.clone())?;
        client.timeline = "frame".into();
        client.time = 0;
        client.wire_minor = 1;
        client.instance_poses = true;
        client.placement_updates = true;
        client.cap = 1;
        client.budget = 200;
        client.triangle_budget = 400;
        client.scene(&mut hub)?;
        let originals = client
            .scene_parts
            .values()
            .into_iter()
            .filter(|part| matches!(part["kind"].as_str(), Some("points" | "mesh")))
            .collect::<Vec<_>>();
        let untouched = client.scene_parts.values();
        let paths = client.entities.keys().cloned().collect::<Vec<_>>();
        client.time = 7;
        let mut frames = client.blobs.as_ref().clone();
        hub.with_transform_clock(&store, "frame", 7, 30, |hub| {
            let poses = pose_session::prepare(&client, hub, true, &paths, &mut frames)?;
            let refreshed = retained_placements::refresh(
                hub, &store, "frame", 7, &originals, None, &poses, &frames,
            )?;
            assert!(refreshed.invalid.is_empty());
            let mut parts = refreshed.parts;
            frames.extend(refreshed.blobs);
            let point = parts.iter().find(|part| part["kind"] == "points").unwrap();
            assert_eq!(point["density"]["delivered"], 400);
            assert_eq!(point["params"]["pose_count"], 4);
            let before = parts.clone();
            let before_frames = frames.len();
            let mut impossible = client.clone();
            impossible.budget = 3;
            let mut candidate = parts.clone();
            assert!(reduce(&impossible, hub, &mut candidate, &mut frames, &poses).is_err());
            assert_eq!(candidate, before);
            assert_eq!(frames.len(), before_frames);
            reduce(&client, hub, &mut parts, &mut frames, &poses)?;
            let point = parts.iter().find(|part| part["kind"] == "points").unwrap();
            assert_eq!(point["params"]["sample_time"], 0);
            assert_eq!(point["density"]["source"], 400);
            assert!(point["density"]["delivered"].as_u64().unwrap() <= 200);
            for id in point["blob_ids"].as_array().unwrap() {
                let frame = &frames[&id.as_u64().unwrap()];
                let header = Header::decode(frame)?;
                let (tile, _) =
                    rerun_xr_protocol::point_style::decode(&frame[24..], header.minor as u8)?;
                assert!(tile.points.iter().all(|point| point.position[0] < 100.));
            }
            // History epochs are separate mandatory presence units. A pose
            // cardinality update must reduce every original row, never collapse
            // the window to its first or newest geometry sample.
            let mut history=before.iter().find(|part|part["kind"]=="points").unwrap().clone();
            let old_ids=history["blob_ids"].clone();
            let selected=BTreeMap::from([(("/world/cloud".into(),"points".into()),5)]);
            let options=rerun_xr_ingest::pose_options::GeometryOptions{canonical_meshes:true,visible_paths:Some(BTreeSet::from(["/world/cloud".into()])),..Default::default()};
            let(_,source)=hub.with_retained_source_rows(&selected,|hub|hub.points_at_with_options(&store,"frame",7,1,&options))?;
            let source=source.into_iter().find(|source|source.path=="/world/cloud").unwrap();let mut later_ids=Vec::new();
            for(minor,payload)in source.encoded_tiles(100)?{later_ids.push(insert(&mut frames,*b"PNTS",u16::from(minor),history["entity_idx"].as_u64().unwrap()as u32,payload)?);}
            history["params"]["history_samples"]=json!([{"sample_time":0,"blob_ids":old_ids,"points":100},{"sample_time":5,"blob_ids":later_ids,"points":100}]);
            let mut all_ids=old_ids.as_array().unwrap().clone();all_ids.extend(later_ids.iter().map(|id|json!(id)));history["blob_ids"]=json!(all_ids);history["density"]=json!({"source":800,"delivered":800,"unit":"points"});
            let mut kept=vec![history.clone()];let mut impossible=client.clone();impossible.budget=7;assert!(reduce(&impossible,hub,&mut kept,&mut frames,&poses).is_err());assert_eq!(kept,vec![history.clone()]);
            reduce(&client,hub,&mut kept,&mut frames,&poses)?;let rows=kept[0]["params"]["history_samples"].as_array().unwrap();assert_eq!(rows.iter().map(|row|row["sample_time"].as_i64().unwrap()).collect::<Vec<_>>(),[0,5]);assert!(kept[0]["density"]["delivered"].as_u64().unwrap()<=200);
            for row in rows {assert!(row["points"].as_u64().unwrap()>0);for id in row["blob_ids"].as_array().unwrap(){let frame=&frames[&id.as_u64().unwrap()];let header=Header::decode(frame)?;let(tile,_)=rerun_xr_protocol::point_style::decode(&frame[24..],header.minor as u8)?;assert!(tile.points.iter().all(|point|if row["sample_time"]==0 {point.position[0]<100.}else{point.position[0]>=1000.}));}}
            let mesh = parts.iter().find(|part| part["kind"] == "mesh").unwrap();
            assert_eq!(mesh["params"]["sample_t"], 0);
            assert_eq!(mesh["density"]["source"], 800);
            assert!(mesh["density"]["delivered"].as_u64().unwrap() <= 400);
            for id in mesh["blob_ids"].as_array().unwrap() {
                let frame = &frames[&id.as_u64().unwrap()];
                let (tile, _) = rerun_xr_protocol::meshes::MeshTile::decode_minor1(&frame[24..])?;
                assert!(tile.positions.iter().all(|point| point[0] < 11.));
            }
            Ok(())
        })?;
        assert_eq!(client.scene_parts.values(), untouched);
        Ok(())
    }
}

fn primitive_key(part: &Value) -> Option<(u32, u32, String)> {
    part["params"]["primitive_counts"][1].as_u64()?;
    Some((
        part["view_id"].as_u64()?.try_into().ok()?,
        part["entity_idx"].as_u64()?.try_into().ok()?,
        part["params"]["archetypes"].to_string(),
    ))
}
fn reduce_instances(
    client: &ClientSession,
    hub: &mut StoreHub,
    parts: &mut Vec<Value>,
    blobs: &mut crate::shared_blob::BlobMap,
    poses: &pose_session::Plan,
) -> Result<()> {
    let mut groups = BTreeMap::<(u32, u32, String), (usize, bool, bool)>::new();
    for part in parts.iter() {
        if let Some(key) = primitive_key(part) {
            let value = groups.entry(key).or_insert((0, false, true));
            value.0 = value
                .0
                .max(part["params"]["primitive_counts"][1].as_u64().unwrap() as usize);
            value.1 |= static_data(part);
            value.2 &= part["params"]["local_pose_baked"] == true && part["kind"] != "unsupported";
        }
    }
    let total = groups
        .values()
        .try_fold(0usize, |sum, value| sum.checked_add(value.0))
        .context("Logical primitive count overflow")?;
    if total <= client.instance_budget {
        return Ok(());
    }
    let fixed = groups
        .values()
        .filter(|value| !value.2)
        .try_fold(0usize, |sum, value| sum.checked_add(value.0))
        .context("Fixed primitive count overflow")?;
    let available = client
        .instance_budget
        .checked_sub(fixed)
        .context("Fixed retained primitives exceed negotiated instance budget")?;
    let keys = groups
        .iter()
        .filter(|(_, value)| value.2)
        .map(|(key, _)| key.clone())
        .collect::<Vec<_>>();
    let demands = keys
        .iter()
        .map(|key| {
            let value = groups[key];
            Demand {
                requested: value.0,
                minimum: usize::from(value.0 > 0),
                copies: 1,
                static_data: value.1,
            }
        })
        .collect::<Vec<_>>();
    let quotas = allocate(&demands, available)?;
    let store = client
        .store
        .as_deref()
        .context("Missing retained primitive store")?;
    let mut replacements = BTreeMap::new();
    for (key, keep) in keys.into_iter().zip(quotas) {
        if keep == groups[&key].0 {
            continue;
        }
        let mut family = parts
            .iter()
            .filter(|part| primitive_key(part).as_ref() == Some(&key))
            .cloned()
            .collect::<Vec<_>>();
        for part in &mut family {
            part["params"]["baked_pose_identity"] = Value::Null;
        }
        let mut rebuilt = retained_placements::primitives::prepare_with_limit(
            hub,
            store,
            &client.timeline,
            client.time,
            &family,
            poses,
            blobs,
            keep,
        )?;
        for part in &mut rebuilt {
            ensure!(
                part["params"]["placement_blocked"].is_null(),
                "Retained primitive budget cannot preserve this source family"
            );
            part["params"]["retained_lod_reason"] = json!(
                "global primitive budget reapplied to first-N logical instances at the same source epoch"
            );
        }
        replacements.insert(key, rebuilt);
    }
    let replaced = replacements.keys().cloned().collect::<BTreeSet<_>>();
    let mut output = Vec::with_capacity(parts.len());
    for part in parts.drain(..) {
        let key = primitive_key(&part);
        if let Some(key) = key.filter(|key| replaced.contains(key)) {
            if let Some(rebuilt) = replacements.remove(&key) {
                output.extend(rebuilt);
            }
        } else {
            output.push(part);
        }
    }
    *parts = output;
    Ok(())
}
