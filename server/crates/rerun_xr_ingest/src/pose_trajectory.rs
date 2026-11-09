//! Exact original-source frame queries. Never uses plot axes or render sampling clocks.
use crate::StoreHub;
use anyhow::{Context, Result, ensure};
use re_log_types::TimeInt;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

impl StoreHub {
    pub fn pose_trajectory(
        &mut self,
        store: &str,
        timeline: &str,
        path: &str,
        window: [i64; 2],
        maximum_gap: i64,
    ) -> Result<Value> {
        ensure!(
            window[0] <= window[1] && maximum_gap > 0,
            "Invalid pose trajectory window/gap"
        );
        let (_, recording) = self
            .recordings
            .iter()
            .find(|(id, _)| id.to_string() == store)
            .context("Unknown pose recording")?;
        let name = recording
            .query_timelines()
            .into_keys()
            .find(|name| name.as_str() == timeline)
            .context("Unknown pose clock")?;
        let time_type = self
            .timeline_info(store)?
            .into_iter()
            .find(|t| t.name == timeline)
            .context("Missing pose clock type")?
            .time_type;
        let mut candidates = BTreeSet::from([window[0], window[1]]);
        let mut clears = BTreeSet::new();
        // Group the original atomic row across its component columns. Distinct
        // source RowIDs at one time and original ChunkIDs are retained.
        let mut evidence: BTreeMap<(i64, String, String, String), BTreeSet<String>> =
            BTreeMap::new();
        let mut pinhole = false;
        for chunk in recording.db.storage_engine().store().physical_chunks() {
            for descriptor in chunk.component_descriptors() {
                let component = descriptor.component.to_string();
                let relevant = ["Transform3D:", "CoordinateFrame:", "Pinhole:", "Clear:"]
                    .iter()
                    .any(|p| component.starts_with(p));
                if !relevant {
                    continue;
                }
                pinhole |=
                    chunk.entity_path().to_string() == path && component.starts_with("Pinhole:");
                for (time, row) in chunk.iter_component_indices(name, descriptor.component) {
                    let time = if time == TimeInt::STATIC {
                        i64::MIN
                    } else {
                        time.as_i64()
                    };
                    if time > window[1] {
                        continue;
                    }
                    if time >= window[0] {
                        candidates.insert(time);
                        if component.starts_with("Clear:") {
                            clears.insert(time);
                        }
                    }
                    evidence
                        .entry((
                            time,
                            format!("{:032x}", row.as_u128()),
                            chunk.id().to_string(),
                            chunk.entity_path().to_string(),
                        ))
                        .or_default()
                        .insert(component.clone());
                    ensure!(
                        evidence.len() <= 10000 && candidates.len() <= 10000,
                        "Pose history exceeds bounded query; narrow the interval"
                    );
                }
            }
        }
        let paths = BTreeSet::from([path.to_owned()]);
        let mut vertices = Vec::new();
        let mut unresolved = Vec::new();
        let mut previous = None;
        let mut root_frame = None;
        let mut dependencies = BTreeSet::new();
        let mut break_pending = true;
        let mut previous_source_frame = None;
        for time in candidates {
            if clears.contains(&time) {
                break_pending = true;
                previous = None;
                continue;
            }
            let placement = self
                .spatial_placements_at(store, timeline, time, &paths)?
                .remove(0);
            if let Some(expected) = &root_frame {
                ensure!(
                    *expected == placement.root_frame,
                    "Recording root frame changed; split the requested interval"
                );
            }
            let Some(matrix) = placement.root_from_geometry else {
                ensure!(unresolved.len() < 1024, "Too many unresolved pose gaps");
                unresolved.push(json!({"time":time.to_string(),"reason":placement.reason}));
                break_pending = true;
                previous = None;
                continue;
            };
            root_frame = Some(placement.root_frame.clone());
            dependencies.extend(placement.dependency_paths);
            let position = if pinhole {
                let camera = self
                    .camera_placements_at(store, timeline, time, &paths)?
                    .remove(0);
                let Some(projection) = camera.projection else {
                    break_pending = true;
                    previous = None;
                    continue;
                };
                [
                    f64::from(projection.root_from_rdf[9]),
                    f64::from(projection.root_from_rdf[10]),
                    f64::from(projection.root_from_rdf[11]),
                ]
            } else {
                [matrix[9], matrix[10], matrix[11]]
            };
            let gap = previous.is_some_and(|last: i64| {
                i128::from(time) - i128::from(last) > i128::from(maximum_gap)
            });
            let frame_changed = previous_source_frame
                .as_ref()
                .is_some_and(|old| old != &placement.source_frame);
            let vertex = json!({"time":time.to_string(),"position":position,"break_before":break_pending||gap||frame_changed,"source_frame":placement.source_frame});
            // A path is a display derivative. Omit identical held positions while
            // retaining every original contributing component row as evidence.
            if break_pending
                || gap
                || frame_changed
                || vertices
                    .last()
                    .is_none_or(|old: &Value| old["position"] != vertex["position"])
            {
                vertices.push(vertex);
            }
            previous_source_frame = Some(placement.source_frame);
            previous = Some(time);
            break_pending = false;
        }
        ensure!(
            vertices.len() >= 2,
            "No dynamic resolved pose history in this interval"
        );
        let moving = vertices
            .windows(2)
            .any(|p| p[0]["position"] != p[1]["position"]);
        ensure!(moving, "Static poses do not establish a motion trajectory");
        let mut evidence_paths = dependencies.clone();
        evidence_paths.insert(path.to_owned());
        evidence_paths.insert("/".into());
        for entry in evidence_paths.clone() {
            let mut current = re_log_types::EntityPath::from(entry);
            while let Some(parent) = current.parent() {
                evidence_paths.insert(parent.to_string());
                current = parent;
            }
        }
        let provenance=evidence.into_iter().filter(|((_,_,_,entity),_)|evidence_paths.contains(entity)).map(|((time,row,chunk,entity),components)|json!({
            "time":if time==i64::MIN{Value::Null}else{json!(time.to_string())},"static":time==i64::MIN,
            "row_id":row,"chunk_id":chunk,"entity_path":entity,"components":components
        })).collect::<Vec<_>>();
        let result = json!({"timeline":timeline,"time_type":time_type,"entity_path":path,"range":[window[0].to_string(),window[1].to_string()],
            "coordinate_space":"recording_root","units":Value::Null,"root_frame":root_frame,"vertices":vertices,
            "frame_provenance":provenance,"dependency_paths":dependencies,"unresolved":unresolved,"maximum_gap_ticks":maximum_gap.to_string(),
            "position_kind":if pinhole{"pinhole_3d_optical_center"}else{"entity_frame_origin"},
            "method":"Original source LatestAt frame graph; original transform candidate clocks plus window boundaries; no interpolation or render rate cap",
            "clear_policy":"Break at original clear events and unresolved frames; no line crosses an explicit source gap"});
        ensure!(
            serde_json::to_vec(&result)?.len() <= 1800 * 1024,
            "Pose trajectory exceeds response admission; narrow the interval"
        );
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use re_sdk_types::archetypes as a;
    #[test]
    fn original_named_frame_motion_keeps_row_ids_and_breaks_clears_and_gaps() -> Result<()> {
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("pose_trajectory_named_original_frames")
                .memory()?;
        rec.log_static("/", &a::CoordinateFrame::new("world"))?;
        rec.log_static("robot_visual", &a::CoordinateFrame::new("base"))?;
        for t in [0, 1, 3, 5] {
            rec.set_time_sequence("frame", t);
            rec.log(
                "different/entity/tree",
                &a::Transform3D::from_translation([10. + t as f32, 20., 30.])
                    .with_parent_frame("world")
                    .with_child_frame("base"),
            )?;
        }
        rec.set_time_sequence("frame", 2);
        rec.log("different/entity/tree", &a::Clear::flat())?;
        rec.flush_blocking()?;
        let mut hub = StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let store = hub
            .catalog()
            .into_iter()
            .find(|r| r.recording)
            .unwrap()
            .store_id;
        let result = hub.pose_trajectory(&store, "frame", "/robot_visual", [0, 10], 2)?;
        let vertices = result["vertices"].as_array().unwrap();
        assert_eq!(
            vertices
                .iter()
                .map(|v| v["time"].as_str().unwrap())
                .collect::<Vec<_>>(),
            ["0", "1", "3", "5", "10"]
        );
        assert_eq!(vertices[0]["position"], json!([10., 20., 30.]));
        assert_eq!(vertices[2]["position"], json!([13., 20., 30.]));
        assert_eq!(vertices[2]["break_before"], true);
        assert_eq!(vertices[4]["break_before"], true);
        assert!(
            result["frame_provenance"]
                .as_array()
                .unwrap()
                .iter()
                .all(|r| r["row_id"].as_str().unwrap().len() == 32
                    && !r["chunk_id"].as_str().unwrap().is_empty())
        );
        assert!(
            result["dependency_paths"]
                .as_array()
                .unwrap()
                .iter()
                .any(|p| p == "/different/entity/tree")
        );
        Ok(())
    }
}
