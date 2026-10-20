//! Recorded ROS transform lookup for marker creation-time snapshots.
use super::{RawRosMessage, cdr::CdrReader};
use anyhow::{Result, ensure};
use std::collections::{BTreeMap, BTreeSet};
#[derive(Clone, Debug)]
pub struct ResolvedFrame {
    pub root: String,
    pub root_from_frame: [f64; 12],
}
#[derive(Clone)]
struct Edge {
    stamp: i64,
    parent: String,
    matrix: [f64; 12],
    valid: bool,
    ordinal: usize,
    receipt: [i64; 2],
    topic: String,
}
#[derive(Default)]
pub struct TfBuffer {
    dynamic: BTreeMap<String, Vec<Edge>>,
    fixed: BTreeMap<String, Edge>,
    known: BTreeSet<String>,
    names: BTreeMap<String, String>,
    count: usize,
    invalid_edges: usize,
}
impl TfBuffer {
    pub fn consume(&mut self, message: &RawRosMessage<'_>) -> Result<bool> {
        if !matches!(
            message.schema,
            "tf2_msgs/msg/TFMessage" | "tf2_msgs/TFMessage"
        ) {
            return Ok(false);
        }
        let mut reader = CdrReader::new(message.data)?;
        let count = reader.sequence_len(100_000)?;
        ensure!(
            self.count + count <= 1_000_000,
            "Recorded TF index exceeds one million transforms"
        );
        // Decode the whole message before mutating the index.
        let mut pending = Vec::with_capacity(count);
        for _ in 0..count {
            let header = reader.header()?;
            let original_child = reader.string()?;
            let original_parent = header.frame_id.clone();
            let child = original_child.clone();
            let translation = reader.vec3()?;
            let rotation = reader.quaternion()?;
            let parent = clean(&header.frame_id);
            let child = clean(&child);
            ensure!(
                !parent.is_empty() && !child.is_empty() && parent != child,
                "Invalid ROS transform frame edge"
            );
            let evaluated = rigid(translation, rotation);
            let valid = evaluated.is_ok();
            let matrix = evaluated.unwrap_or([0.; 12]);
            pending.push((
                child,
                original_child,
                original_parent,
                Edge {
                    stamp: header.stamp_ns,
                    parent,
                    matrix,
                    valid,
                    ordinal: self.count + pending.len(),
                    receipt: [message.log_time, message.publish_time],
                    topic: message.topic.to_owned(),
                },
            ));
        }
        reader.finish()?;
        let fixed = message.topic.trim_end_matches('/').ends_with("tf_static");
        for (child, original_child, original_parent, edge) in pending {
            self.invalid_edges += usize::from(!edge.valid);
            self.names.entry(child.clone()).or_insert(original_child);
            self.names
                .entry(edge.parent.clone())
                .or_insert(original_parent);
            self.known.insert(child.clone());
            self.known.insert(edge.parent.clone());
            if fixed {
                self.fixed.insert(child, edge);
            } else {
                let values = self.dynamic.entry(child).or_default();
                let at = values
                    .partition_point(|old| (old.stamp, old.ordinal) <= (edge.stamp, edge.ordinal));
                values.insert(at, edge);
            }
            self.count += 1;
        }
        Ok(true)
    }
    pub fn supplement_static(
        &mut self,
        parent: &str,
        child: &str,
        matrix: [f64; 12],
    ) -> Result<()> {
        let p = clean(parent);
        let c = clean(child);
        ensure!(
            !p.is_empty() && !c.is_empty() && p != c && matrix.iter().all(|v| v.is_finite()),
            "Invalid supplemental static calibration"
        );
        ensure!(
            !self.dynamic.contains_key(&c) && !self.fixed.contains_key(&c),
            "Supplemental calibration cannot override recorded TF"
        );
        self.names.entry(p.clone()).or_insert(parent.to_owned());
        self.names.entry(c.clone()).or_insert(child.to_owned());
        self.known.insert(p.clone());
        self.known.insert(c.clone());
        self.fixed.insert(
            c,
            Edge {
                stamp: 0,
                parent: p,
                matrix,
                valid: true,
                ordinal: self.count,
                receipt: [0, 0],
                topic: "supplemental_static_calibration".into(),
            },
        );
        self.count += 1;
        Ok(())
    }
    /// Number of unavailable source TF samples retained as tombstones.
    pub fn invalid_edges(&self) -> usize {
        self.invalid_edges
    }
    /// Adds source-header clocks and explicit static semantics absent from upstream's generic TF scatter lens.
    pub fn record(&self, recorder: &re_sdk::RecordingStream) -> Result<()> {
        // Choosing the unique ROS TF root as the display origin is an explicit
        // coordinate-basis convention, not an estimated sensor extrinsic. Never
        // collapse disconnected graphs into one invented coordinate system.
        let roots = self
            .known
            .iter()
            .filter(|frame| !self.fixed.contains_key(*frame) && !self.dynamic.contains_key(*frame))
            .collect::<Vec<_>>();
        if let [root] = roots.as_slice() {
            recorder.log_static(
                "ros_tf_origin",
                &re_sdk_types::archetypes::Transform3D::IDENTITY
                    .with_parent_frame(
                        re_sdk_types::components::TransformFrameId::from_entity_path(
                            &re_log_types::EntityPath::root(),
                        ),
                    )
                    .with_child_frame(self.frame_name(root).unwrap_or(root)),
            )?;
        }
        for (child, fixed) in &self.fixed {
            self.record_edge(recorder, child, fixed, true)?;
        }
        for (child, values) in &self.dynamic {
            for edge in values {
                self.record_edge(recorder, child, edge, false)?;
            }
        }
        Ok(())
    }
    fn record_edge(
        &self,
        recorder: &re_sdk::RecordingStream,
        child: &str,
        edge: &Edge,
        fixed: bool,
    ) -> Result<()> {
        use re_sdk_types::archetypes as a;
        if !edge.valid {
            return Ok(());
        }
        let path = if fixed {
            format!("ros_tf_static/{}", super::path_segment(child))
        } else {
            edge.topic.clone()
        };
        let transform = a::Transform3D::from_mat3x3(std::array::from_fn::<f32, 9, _>(|i| {
            edge.matrix[i] as f32
        }))
        .with_translation([
            edge.matrix[9] as f32,
            edge.matrix[10] as f32,
            edge.matrix[11] as f32,
        ])
        .with_parent_frame(self.frame_name(&edge.parent).unwrap_or(&edge.parent))
        .with_child_frame(self.frame_name(child).unwrap_or(child));
        if fixed {
            recorder.log_static(path.as_str(), &transform)?;
        } else {
            super::set_times(recorder, edge.receipt[0], edge.receipt[1], edge.stamp);
            recorder.log(path.as_str(), &transform)?;
        }
        Ok(())
    }
    pub fn frame_name(&self, frame: &str) -> Option<&str> {
        self.names.get(&clean(frame)).map(String::as_str)
    }
    pub fn root_from_frame(&self, frame: &str, stamp_ns: i64) -> Result<Option<ResolvedFrame>> {
        let mut current = clean(frame);
        if !self.known.contains(&current) {
            return Ok(None);
        }
        let mut matrix = identity();
        let mut visited = BTreeSet::new();
        loop {
            ensure!(
                visited.insert(current.clone()) && visited.len() <= 256,
                "Recorded ROS transform graph contains a cycle or exceeds depth256"
            );
            let edge = self.fixed.get(&current).or_else(|| {
                self.dynamic.get(&current).and_then(|values| {
                    let end = values.partition_point(|edge| edge.stamp <= stamp_ns);
                    end.checked_sub(1).map(|i| &values[i])
                })
            });
            if let Some(edge) = edge {
                if !edge.valid {
                    return Ok(None);
                }
                matrix = compose(&edge.matrix, &matrix);
                current = edge.parent.clone();
            } else {
                if self.dynamic.contains_key(&current) || self.fixed.contains_key(&current) {
                    return Ok(None);
                }
                return Ok(Some(ResolvedFrame {
                    root: self.names.get(&current).cloned().unwrap_or(current),
                    root_from_frame: matrix,
                }));
            }
        }
    }
}
pub fn clean(frame: &str) -> String {
    frame.trim_start_matches('/').to_owned()
}
pub fn identity() -> [f64; 12] {
    [1., 0., 0., 0., 1., 0., 0., 0., 1., 0., 0., 0.]
}
pub fn point(matrix: &[f64; 12], value: [f64; 3]) -> [f64; 3] {
    std::array::from_fn(|r| {
        matrix[r] * value[0] + matrix[3 + r] * value[1] + matrix[6 + r] * value[2] + matrix[9 + r]
    })
}
pub fn compose(a: &[f64; 12], b: &[f64; 12]) -> [f64; 12] {
    let mut out = [0.; 12];
    for c in 0..3 {
        for r in 0..3 {
            out[c * 3 + r] = (0..3).map(|k| a[k * 3 + r] * b[c * 3 + k]).sum();
        }
    }
    out[9..12].copy_from_slice(&point(a, [b[9], b[10], b[11]]));
    out
}
pub fn rigid(translation: [f64; 3], rotation: [f64; 4]) -> Result<[f64; 12]> {
    ensure!(
        translation
            .iter()
            .chain(rotation.iter())
            .all(|v| v.is_finite()),
        "Nonfinite ROS transform"
    );
    let norm = rotation.iter().map(|v| v * v).sum::<f64>().sqrt();
    ensure!(norm > 1e-12, "Invalid zero ROS quaternion");
    let [x, y, z, w] = rotation.map(|v| v / norm);
    Ok([
        1. - 2. * (y * y + z * z),
        2. * (x * y + z * w),
        2. * (x * z - y * w),
        2. * (x * y - z * w),
        1. - 2. * (x * x + z * z),
        2. * (y * z + x * w),
        2. * (x * z + y * w),
        2. * (y * z - x * w),
        1. - 2. * (x * x + y * y),
        translation[0],
        translation[1],
        translation[2],
    ])
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn frozen_lookup_uses_recorded_time_static_edges_and_rejects_missing_or_cycles() -> Result<()> {
        let mut buffer = TfBuffer::default();
        buffer
            .known
            .extend(["world".into(), "moving".into(), "sensor".into()]);
        buffer.names.insert("world".into(), "/world".into());
        buffer.dynamic.insert(
            "moving".into(),
            vec![
                Edge {
                    stamp: 0,
                    parent: "world".into(),
                    matrix: rigid([1., 0., 0.], [0., 0., 0., 1.])?,
                    valid: true,
                    ordinal: 0,
                    receipt: [0, 0],
                    topic: "/tf".into(),
                },
                Edge {
                    stamp: 10,
                    parent: "world".into(),
                    matrix: rigid([11., 0., 0.], [0., 0., 0., 1.])?,
                    valid: true,
                    ordinal: 1,
                    receipt: [0, 0],
                    topic: "/tf".into(),
                },
            ],
        );
        buffer.fixed.insert(
            "sensor".into(),
            Edge {
                stamp: 100,
                parent: "moving".into(),
                matrix: rigid([0., 2., 0.], [0., 0., 0., 1.])?,
                valid: true,
                ordinal: 2,
                receipt: [0, 0],
                topic: "/tf".into(),
            },
        );
        for (time, expected) in [(5, [1., 2., 0.]), (15, [11., 2., 0.]), (5, [1., 2., 0.])] {
            let frame = buffer.root_from_frame("/sensor", time)?.unwrap();
            assert_eq!(frame.root, "/world");
            assert_eq!(point(&frame.root_from_frame, [0.; 3]), expected);
        }
        assert!(buffer.root_from_frame("sensor", -1)?.is_none());
        assert!(buffer.root_from_frame("missing", 5)?.is_none());
        buffer.fixed.insert(
            "world".into(),
            Edge {
                stamp: 0,
                parent: "sensor".into(),
                matrix: identity(),
                valid: true,
                ordinal: 3,
                receipt: [0, 0],
                topic: "/tf".into(),
            },
        );
        assert!(buffer.root_from_frame("sensor", 5).is_err());
        Ok(())
    }
    #[test]
    fn invalid_tracking_sample_blocks_stale_pose_without_poisoning_siblings() -> Result<()> {
        let mut buffer = TfBuffer::default();
        buffer
            .known
            .extend(["world".into(), "left".into(), "right".into()]);
        for (name, x) in [("left", 1.), ("right", 2.)] {
            buffer.dynamic.insert(
                name.into(),
                vec![Edge {
                    stamp: 0,
                    parent: "world".into(),
                    matrix: rigid([x, 0., 0.], [0., 0., 0., 1.])?,
                    valid: true,
                    ordinal: 0,
                    receipt: [0, 0],
                    topic: "/tf".into(),
                }],
            );
        }
        buffer.dynamic.get_mut("left").unwrap().push(Edge {
            stamp: 10,
            parent: "world".into(),
            matrix: [0.; 12],
            valid: false,
            ordinal: 1,
            receipt: [10, 10],
            topic: "/tf".into(),
        });
        assert!(buffer.root_from_frame("left", 10)?.is_none());
        assert_eq!(
            point(
                &buffer
                    .root_from_frame("right", 10)?
                    .unwrap()
                    .root_from_frame,
                [0.; 3]
            ),
            [2., 0., 0.]
        );
        assert_eq!(
            point(
                &buffer.root_from_frame("left", 9)?.unwrap().root_from_frame,
                [0.; 3]
            ),
            [1., 0., 0.]
        );
        Ok(())
    }
    #[test]
    fn independent_cdr_invalid_edge_does_not_drop_valid_tf_sibling() -> Result<()> {
        let payload = include_bytes!("../../../../tests/fixtures/ros/tf-invalid-sibling.cdr");
        let mut buffer = TfBuffer::default();
        buffer.consume(&RawRosMessage {
            topic: "/tf",
            schema: "tf2_msgs/msg/TFMessage",
            schema_definition: "",
            log_time: 10,
            publish_time: 10,
            data: payload,
        })?;
        assert_eq!(buffer.invalid_edges(), 1);
        assert!(buffer.root_from_frame("left", 10)?.is_none());
        assert_eq!(
            point(
                &buffer
                    .root_from_frame("right", 10)?
                    .unwrap()
                    .root_from_frame,
                [0.; 3]
            ),
            [2., 0., 0.]
        );
        Ok(())
    }
}
