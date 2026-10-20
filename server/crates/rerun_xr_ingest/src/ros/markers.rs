//! Marker messages become time-indexed standard SDK geometry. Lifecycle is
//! evaluated in original MCAP receipt order, then logged for reversible queries.
use super::{
    RawRosMessage,
    cdr::{CdrReader, Header, Pose},
    path_segment,
    tf::TfBuffer,
};
use anyhow::{Context, Result, ensure};
use std::{
    cmp::Reverse,
    collections::{BTreeMap, BinaryHeap},
    path::PathBuf,
    sync::Arc,
};

#[derive(Clone, Debug)]
pub struct Marker {
    pub header: Header,
    pub namespace: String,
    pub id: i32,
    pub kind: i32,
    pub action: i32,
    pub pose: Pose,
    pub scale: [f64; 3],
    pub color: [f32; 4],
    pub lifetime_ns: i64,
    pub frame_locked: bool,
    pub points: Vec<[f64; 3]>,
    pub colors: Vec<[f32; 4]>,
    pub text: String,
    pub mesh_resource: String,
    pub mesh_filename: String,
    pub mesh_data: Vec<u8>,
    pub mesh_use_embedded_materials: bool,
    pub texture_resource: String,
    pub texture_format: String,
    pub texture_data: Vec<u8>,
    pub uv: Vec<[f32; 2]>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MarkerTimes {
    pub log_time: i64,
    pub publish_time: i64,
    pub header_stamp: i64,
}
impl MarkerTimes {
    fn after(self, delta: i64) -> Result<Self> {
        Ok(Self {
            log_time: self
                .log_time
                .checked_add(delta)
                .context("Marker lifetime timestamp overflow")?,
            publish_time: self
                .publish_time
                .checked_add(delta)
                .context("Marker publish lifetime overflow")?,
            header_stamp: self
                .header_stamp
                .checked_add(delta)
                .context("Marker header lifetime overflow")?,
        })
    }
}
#[derive(Clone, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct MarkerKey {
    pub topic: String,
    pub namespace: String,
    pub id: i32,
}
impl MarkerKey {
    pub fn path(&self) -> String {
        format!(
            "/ros_markers/{}/{}/{}",
            path_segment(&self.topic),
            path_segment(&self.namespace),
            self.id
        )
    }
}
#[derive(Clone, Debug)]
pub enum MarkerChange {
    Add(Arc<Marker>),
    Clear,
}
#[derive(Clone, Debug)]
pub struct MarkerCommand {
    pub key: MarkerKey,
    pub times: MarkerTimes,
    pub change: MarkerChange,
}
#[derive(Clone)]
struct Event {
    topic: String,
    times: MarkerTimes,
    ordinal: u64,
    marker: Arc<Marker>,
}
#[derive(Clone)]
struct Expiry {
    key: MarkerKey,
    times: MarkerTimes,
    generation: u64,
}
#[derive(Default)]
pub struct MarkerDecoder {
    events: Vec<Event>,
    bytes: usize,
    resource_root: Option<PathBuf>,
    invalid_events: usize,
}
fn has_field(definition: &str, name: &str) -> bool {
    definition.lines().any(|line| {
        line.split('#')
            .next()
            .unwrap_or("")
            .split_whitespace()
            .last()
            == Some(name)
    })
}
fn marker(reader: &mut CdrReader<'_>, definition: &str) -> Result<Marker> {
    let header = reader.header()?;
    let namespace = reader.string()?;
    let id = reader.i32()?;
    let kind = reader.i32()?;
    let action = reader.i32()?;
    let pose = reader.pose()?;
    let scale = reader.vec3()?;
    let color = reader.color()?;
    let lifetime_ns = reader.duration_ns()?;
    let frame_locked = reader.bool()?;
    let count = reader.sequence_len(1_000_000)?;
    let mut points = Vec::with_capacity(count);
    for _ in 0..count {
        points.push(reader.vec3()?);
    }
    let count = reader.sequence_len(1_000_000)?;
    let mut colors = Vec::with_capacity(count);
    for _ in 0..count {
        colors.push(reader.color()?);
    }
    let mut texture_resource = String::new();
    let mut texture_format = String::new();
    let mut texture_data = Vec::new();
    let mut uv = Vec::new();
    if has_field(definition, "texture_resource") {
        texture_resource = reader.string()?;
        let _texture_header = reader.header()?;
        texture_format = reader.string()?;
        texture_data = reader.bytes()?.to_vec();
        let count = reader.sequence_len(1_000_000)?;
        uv.reserve(count);
        for _ in 0..count {
            uv.push([reader.f32()?, reader.f32()?]);
        }
    }
    let text = reader.string()?;
    let mesh_resource = reader.string()?;
    let (mesh_filename, mesh_data) = if has_field(definition, "mesh_file") {
        (reader.string()?, reader.bytes()?.to_vec())
    } else {
        (String::new(), Vec::new())
    };
    let mesh_use_embedded_materials = reader.bool()?;
    ensure!(
        matches!(action, 0 | 2 | 3),
        "Unsupported ROS marker action {action}"
    );
    Ok(Marker {
        header,
        namespace,
        id,
        kind,
        action,
        pose,
        scale,
        color,
        lifetime_ns,
        frame_locked,
        points,
        colors,
        text,
        mesh_resource,
        mesh_filename,
        mesh_data,
        mesh_use_embedded_materials,
        texture_resource,
        texture_format,
        texture_data,
        uv,
    })
}
impl Marker {
    /// Geometry has no meaning for DELETE/DELETEALL. Semantically invalid ADDs
    /// remain admitted events so replacement clears old geometry and valid
    /// siblings in one structurally valid MarkerArray survive.
    pub fn validate_add(&self, times: MarkerTimes) -> Result<()> {
        ensure!(
            self.pose
                .translation
                .iter()
                .chain(&self.pose.rotation)
                .chain(&self.scale)
                .all(|v| v.is_finite())
                && self
                    .color
                    .iter()
                    .chain(self.colors.iter().flatten())
                    .all(|v| v.is_finite())
                && self.points.iter().flatten().all(|v| v.is_finite())
                && self.uv.iter().flatten().all(|v| v.is_finite()),
            "Marker contains nonfinite geometry/color"
        );
        ensure!(
            self.colors.is_empty() || self.colors.len() == self.points.len(),
            "Marker color count must match point count"
        );
        if self.lifetime_ns > 0 {
            times.after(self.lifetime_ns)?;
        }
        Ok(())
    }
}
impl MarkerDecoder {
    pub fn new(resource_root: Option<PathBuf>) -> Self {
        Self {
            resource_root,
            ..Self::default()
        }
    }
    /// Semantic ADD failures are retained as clear+diagnostic source events.
    pub fn invalid_events(&self) -> usize {
        self.invalid_events
    }
    pub fn consume(&mut self, message: &RawRosMessage<'_>) -> Result<()> {
        let array = matches!(
            message.schema,
            "visualization_msgs/msg/MarkerArray" | "visualization_msgs/MarkerArray"
        );
        ensure!(
            array
                || matches!(
                    message.schema,
                    "visualization_msgs/msg/Marker" | "visualization_msgs/Marker"
                ),
            "Not a ROS marker message"
        );
        let mut reader = CdrReader::new(message.data)?;
        let count = if array {
            reader.sequence_len(16384)?
        } else {
            1
        };
        ensure!(
            self.events.len() + count <= 100_000,
            "Marker conversion exceeds 100000 event budget"
        );
        let mut decoded = Vec::with_capacity(count);
        for _ in 0..count {
            decoded.push(marker(&mut reader, message.schema_definition)?);
        }
        reader.finish()?;
        let next_bytes = self
            .bytes
            .checked_add(message.data.len())
            .context("Marker buffer size overflow")?;
        ensure!(
            next_bytes <= 256 * 1024 * 1024,
            "Marker conversion exceeds 256MiB admission budget"
        );
        for marker in decoded {
            let ordinal = self.events.len() as u64;
            let times = MarkerTimes {
                log_time: message.log_time,
                publish_time: message.publish_time,
                header_stamp: marker.header.stamp_ns,
            };
            if marker.action == 0 && marker.validate_add(times).is_err() {
                self.invalid_events += 1;
            }
            self.events.push(Event {
                topic: message.topic.to_owned(),
                times,
                ordinal,
                marker: Arc::new(marker),
            });
        }
        self.bytes = next_bytes;
        Ok(())
    }
    /// Plan all lifetimes before writing rows, so expiry from an old generation
    /// can never clear a replacement logged on the same namespace/id.
    pub fn commands(&self) -> Result<Vec<MarkerCommand>> {
        let mut events = self.events.iter().collect::<Vec<_>>();
        events.sort_by_key(|e| (e.times.log_time, e.ordinal));
        let mut active: BTreeMap<MarkerKey, u64> = BTreeMap::new();
        let mut expiries = Vec::<Expiry>::new();
        let mut heap = BinaryHeap::<Reverse<(i64, usize)>>::new();
        let mut output = Vec::new();
        let expire = |until: i64,
                      active: &mut BTreeMap<MarkerKey, u64>,
                      heap: &mut BinaryHeap<Reverse<(i64, usize)>>,
                      output: &mut Vec<MarkerCommand>,
                      expiries: &[Expiry]| {
            while heap.peek().is_some_and(|Reverse((time, _))| *time <= until) {
                let Reverse((_, index)) = heap.pop().unwrap();
                let expiry = &expiries[index];
                if active.get(&expiry.key) == Some(&expiry.generation) {
                    active.remove(&expiry.key);
                    output.push(MarkerCommand {
                        key: expiry.key.clone(),
                        times: expiry.times,
                        change: MarkerChange::Clear,
                    });
                }
            }
        };
        for event in events {
            expire(
                event.times.log_time,
                &mut active,
                &mut heap,
                &mut output,
                &expiries,
            );
            let marker = &event.marker;
            let key = MarkerKey {
                topic: event.topic.clone(),
                namespace: marker.namespace.clone(),
                id: marker.id,
            };
            match marker.action {
                0 => {
                    let generation = event.ordinal + 1;
                    active.insert(key.clone(), generation);
                    output.push(MarkerCommand {
                        key: key.clone(),
                        times: event.times,
                        change: MarkerChange::Add(marker.clone()),
                    });
                    if marker.lifetime_ns > 0 && marker.validate_add(event.times).is_ok() {
                        let times = event.times.after(marker.lifetime_ns)?;
                        let index = expiries.len();
                        expiries.push(Expiry {
                            key,
                            times,
                            generation,
                        });
                        heap.push(Reverse((times.log_time, index)));
                    }
                }
                2 => {
                    active.remove(&key);
                    output.push(MarkerCommand {
                        key,
                        times: event.times,
                        change: MarkerChange::Clear,
                    });
                }
                3 => {
                    let keys = active
                        .keys()
                        .filter(|key| {
                            key.topic == event.topic
                                && (marker.namespace.is_empty()
                                    || key.namespace == marker.namespace)
                        })
                        .cloned()
                        .collect::<Vec<_>>();
                    for key in keys {
                        active.remove(&key);
                        output.push(MarkerCommand {
                            key,
                            times: event.times,
                            change: MarkerChange::Clear,
                        });
                    }
                }
                _ => unreachable!(),
            }
        }
        expire(i64::MAX, &mut active, &mut heap, &mut output, &expiries);
        Ok(output)
    }
    pub fn finish(self, rec: &re_sdk::RecordingStream, tf: &TfBuffer) -> Result<()> {
        rec.set_log_time_enabled(false);
        rec.set_log_tick_enabled(false);
        for command in self.commands()? {
            super::set_times(
                rec,
                command.times.log_time,
                command.times.publish_time,
                command.times.header_stamp,
            );
            let path = command.key.path();
            // Type replacement must remove every previous archetype and child asset.
            rec.log(path.as_str(), &re_sdk_types::archetypes::Clear::recursive())?;
            if let MarkerChange::Add(marker) = command.change
                && let Err(error) = marker.validate_add(command.times).and_then(|()| {
                    super::marker_geometry::log_marker(
                        rec,
                        &path,
                        &marker,
                        command.times,
                        tf,
                        self.resource_root.as_deref(),
                    )
                })
            {
                let document=serde_json::json!({"source":"rerun-xr-lens","kind":"ros_marker_diagnostic","topic":command.key.topic,"namespace":marker.namespace,"id":marker.id,"marker_type":marker.kind,"reason":error.to_string()}).to_string();
                let doc = re_sdk_types::archetypes::TextDocument::new(document.clone())
                    .with_media_type("application/json");
                let metadata = re_sdk_types::AnyValues::default()
                    .with_component::<re_sdk_types::components::Text>(
                        super::SOURCE_COMPONENT,
                        [document],
                    );
                let components: [&dyn re_types_core::AsComponents; 2] = [&doc, &metadata];
                rec.log(path.as_str(), &components)?;
            }
        }
        Ok(())
    }
}

/// Explicit synthetic catalog for independent end-to-end marker regression, not
/// authentic demonstration evidence. Exact row clocks make reverse seeks useful.
pub fn fixture() -> Result<Vec<re_log_msg::LogMsg>> {
    use re_sdk_types::archetypes as a;
    let (rec, storage) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_ros_marker_catalog_fixture").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::FLU())?;
    let mut tf = TfBuffer::default();
    tf.supplement_static("world", "map", super::tf::identity())?;
    tf.record(&rec)?;
    let mut decoder = MarkerDecoder::default();
    let base = 1_700_000_000_000_000_001;
    for kind in 0..=11 {
        let points = match kind {
            0 => vec![[0., 0., 0.], [1., 0., 0.]],
            4 | 5 => vec![[0., 0., 0.], [1., 0., 0.], [1., 1., 0.], [0., 1., 0.]],
            6..=8 => vec![[0., 0., 0.], [0.5, 0.5, 0.5]],
            11 => vec![[0., 0., 0.], [1., 0., 0.], [0., 1., 0.]],
            _ => vec![],
        };
        let marker = Marker {
            header: Header {
                stamp_ns: base,
                frame_id: "map".into(),
            },
            namespace: "catalog".into(),
            id: kind,
            kind,
            action: 0,
            pose: Pose {
                translation: [(kind % 4) as f64 * 2., (kind / 4) as f64 * 2., 0.],
                rotation: [0., 0., 0., 1.],
            },
            scale: if kind == 0 {
                [0.1, 0.2, 0.3]
            } else if matches!(kind, 4 | 5 | 8) {
                [0.05, 0.05, 0.05]
            } else {
                [0.5, 0.6, 0.7]
            },
            color: [0.2, 0.7, 0.9, 0.8],
            lifetime_ns: if kind == 7 { 2_000_000_000 } else { 0 },
            frame_locked: kind % 2 == 0,
            points,
            colors: vec![],
            text: "Recorded marker label".into(),
            mesh_resource: if kind == 10 {
                "embedded://triangle.obj".into()
            } else {
                String::new()
            },
            mesh_filename: "triangle.obj".into(),
            mesh_data: b"v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n".to_vec(),
            mesh_use_embedded_materials: false,
            texture_resource: String::new(),
            texture_format: String::new(),
            texture_data: vec![],
            uv: vec![],
        };
        decoder.events.push(Event {
            topic: "/marker_catalog".into(),
            times: MarkerTimes {
                log_time: base,
                publish_time: base,
                header_stamp: base,
            },
            ordinal: kind as u64,
            marker: Arc::new(marker),
        });
    }
    // Replacement changes type and clears old geometry; finite sphere expiry is
    // represented independently of later receipt rows.
    let mut replacement = (*decoder.events[2].marker).clone();
    replacement.kind = 1;
    replacement.header.stamp_ns = base + 1_000_000_000;
    decoder.events.push(Event {
        topic: "/marker_catalog".into(),
        times: MarkerTimes {
            log_time: base + 1_000_000_000,
            publish_time: base + 1_000_000_000,
            header_stamp: base + 1_000_000_000,
        },
        ordinal: 12,
        marker: Arc::new(replacement.clone()),
    });
    replacement.action = 3;
    replacement.namespace.clear();
    replacement.header.stamp_ns = base + 3_000_000_000;
    decoder.events.push(Event {
        topic: "/marker_catalog".into(),
        times: MarkerTimes {
            log_time: base + 3_000_000_000,
            publish_time: base + 3_000_000_000,
            header_stamp: base + 3_000_000_000,
        },
        ordinal: 13,
        marker: Arc::new(replacement),
    });
    decoder.finish(&rec, &tf)?;
    rec.flush_blocking()?;
    Ok(storage.take())
}

#[cfg(test)]
mod tests {
    use super::*;
    const GOLDENS: &str = include_str!("../../../../../tests/fixtures/ros-markers/goldens.json");
    fn bytes(hex: &str) -> Vec<u8> {
        (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect()
    }
    fn example() -> Marker {
        let vectors: serde_json::Value = serde_json::from_str(GOLDENS).unwrap();
        let data = bytes(vectors[0]["hex"].as_str().unwrap());
        let mut reader = CdrReader::new(&data).unwrap();
        marker(&mut reader, "").unwrap()
    }
    fn event(
        decoder: &mut MarkerDecoder,
        time: i64,
        namespace: &str,
        id: i32,
        action: i32,
        lifetime: i64,
    ) {
        let mut marker = example();
        marker.namespace = namespace.into();
        marker.id = id;
        marker.action = action;
        marker.lifetime_ns = lifetime;
        let ordinal = decoder.events.len() as u64;
        decoder.events.push(Event {
            topic: "/markers".into(),
            times: MarkerTimes {
                log_time: time,
                publish_time: time + 100,
                header_stamp: time + 200,
            },
            ordinal,
            marker: Arc::new(marker),
        });
    }
    #[test]
    fn independent_cdr_goldens_classic_modern_both_endians_and_arrays() {
        let vectors: Vec<serde_json::Value> = serde_json::from_str(GOLDENS).unwrap();
        for vector in vectors {
            let data = bytes(vector["hex"].as_str().unwrap());
            let modern = vector["modern"].as_bool().unwrap();
            let array = vector["array"].as_bool().unwrap();
            let message = RawRosMessage {
                topic: "/markers",
                schema: if array {
                    "visualization_msgs/msg/MarkerArray"
                } else {
                    "visualization_msgs/msg/Marker"
                },
                schema_definition: if modern {
                    "string texture_resource\nvisualization_msgs/MeshFile mesh_file"
                } else {
                    ""
                },
                log_time: 1_700_000_001_000_000_001,
                publish_time: 1_700_000_001_000_000_000,
                data: &data,
            };
            let mut decoder = MarkerDecoder::default();
            decoder.consume(&message).unwrap();
            let marker = &decoder.events[0].marker;
            assert_eq!(marker.header.stamp_ns, 1_700_000_000_123_456_789);
            assert_eq!(marker.namespace, "hand/left");
            assert_eq!(marker.id, -7);
            assert_eq!(marker.points, [[0., 0., 0.], [1., 2., 3.]]);
            assert_eq!(marker.lifetime_ns, 2_000_000_005);
            assert!(marker.frame_locked);
            assert_eq!(marker.text, "actual source label");
            assert_eq!(
                marker.mesh_data,
                if modern { b"glTF".as_slice() } else { &[] }
            );
            assert_eq!(
                marker.texture_data,
                if modern { b"PNG".as_slice() } else { &[] }
            );
            // Each truncation is rejected transactionally, with no partial marker admission.
            for n in 0..data.len() {
                let mut bad = MarkerDecoder::default();
                let truncated = RawRosMessage {
                    data: &data[..n],
                    ..message
                };
                if bad.consume(&truncated).is_ok() {
                    assert!(
                        data[n..].iter().all(|b| *b == 0),
                        "nonpadding truncation accepted: {} at {n}",
                        vector["name"]
                    );
                } else {
                    assert!(bad.events.is_empty());
                    assert_eq!(bad.bytes, 0);
                }
            }
        }
    }
    #[test]
    fn independent_invalid_add_keeps_siblings_and_nan_delete_clears() -> Result<()> {
        let value: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../../tests/fixtures/ros-markers/invalid-add-array.json"
        ))?;
        let data = bytes(value["hex"].as_str().unwrap());
        let mut decoder = MarkerDecoder::default();
        // Existing geometry for the soon-to-be-invalid replacement and DELETE.
        event(&mut decoder, 0, "hand/left", 2, 0, 0);
        event(&mut decoder, 0, "hand/left", 3, 0, 0);
        let message = RawRosMessage {
            topic: "/markers",
            schema: "visualization_msgs/msg/MarkerArray",
            schema_definition: "",
            log_time: 10,
            publish_time: 10,
            data: &data,
        };
        decoder.consume(&message)?;
        assert_eq!(decoder.invalid_events(), 1);
        let commands = decoder.commands()?;
        assert_eq!(
            commands.iter().filter(|c| c.times.log_time <= 10).count(),
            5
        );
        assert!(matches!(commands[4].change, MarkerChange::Clear));
        assert_eq!(commands[4].key.id, 3);
        // Finish must clear invalid replacement, log its diagnostic and retain good sibling.
        let (rec, storage) =
            re_sdk::RecordingStreamBuilder::new("invalid_marker_siblings").memory()?;
        let mut tf = TfBuffer::default();
        tf.supplement_static("world", "map", super::super::tf::identity())?;
        tf.record(&rec)?;
        decoder.finish(&rec, &tf)?;
        rec.flush_blocking()?;
        let mut hub = crate::StoreHub::default();
        for message in storage.take() {
            hub.ingest(&message)?;
        }
        let id = hub
            .catalog()
            .into_iter()
            .find(|c| c.recording)
            .unwrap()
            .store_id;
        let db = &hub
            .recordings
            .iter()
            .find(|(id0, _)| id0.to_string() == id)
            .unwrap()
            .1
            .db;
        let timeline = db
            .timelines()
            .into_keys()
            .find(|t| t.as_str() == "message_log_time")
            .unwrap();
        let query = re_chunk_store::LatestAtQuery::new(timeline, 10);
        let doc = re_sdk_types::archetypes::TextDocument::descriptor_text().component;
        let path = |id| {
            re_log_types::EntityPath::from(
                MarkerKey {
                    topic: "/markers".into(),
                    namespace: "hand/left".into(),
                    id,
                }
                .path(),
            )
        };
        let diagnostic = db
            .latest_at(&query, &path(2), [doc])
            .component_batch::<re_sdk_types::components::Text>(doc)
            .unwrap();
        assert!(diagnostic[0].0.as_str().contains("nonfinite"));
        assert!(
            db.latest_at(&query, &path(3), [doc])
                .component_batch::<re_sdk_types::components::Text>(doc)
                .is_none_or(|v| v.is_empty())
        );
        Ok(())
    }
    #[test]
    fn lifetime_overflow_is_marker_diagnostic_without_losing_siblings() {
        let vectors: serde_json::Value = serde_json::from_str(GOLDENS).unwrap();
        let data = bytes(vectors[0]["hex"].as_str().unwrap());
        let message = RawRosMessage {
            topic: "/markers",
            schema: "visualization_msgs/msg/Marker",
            schema_definition: "",
            log_time: i64::MAX - 1,
            publish_time: 0,
            data: &data,
        };
        let mut decoder = MarkerDecoder::default();
        decoder.consume(&message).unwrap();
        assert_eq!(decoder.events.len(), 1);
        assert!(
            decoder.events[0]
                .marker
                .validate_add(decoder.events[0].times)
                .is_err()
        );
        assert_eq!(decoder.commands().unwrap().len(), 1); // no overflowing expiry
        event(&mut decoder, 0, "negative", 1, 0, -1);
        assert_eq!(decoder.commands().unwrap().len(), 2);
    }

    #[test]
    fn expiry_replacement_and_deleteall_are_generation_and_namespace_safe() {
        let mut decoder = MarkerDecoder::default();
        event(&mut decoder, 0, "a", 1, 0, 10);
        event(&mut decoder, 5, "a", 1, 0, 20);
        event(&mut decoder, 6, "b", 2, 0, 0);
        event(&mut decoder, 12, "a", 3, 0, 0);
        event(&mut decoder, 15, "a", 0, 3, 0);
        event(&mut decoder, 30, "", 0, 3, 0);
        let commands = decoder.commands().unwrap();
        let clears = commands
            .iter()
            .filter(|c| matches!(c.change, MarkerChange::Clear))
            .map(|c| (c.times.log_time, c.key.namespace.as_str(), c.key.id))
            .collect::<Vec<_>>();
        assert_eq!(clears, [(15, "a", 1), (15, "a", 3), (30, "b", 2)]);
        assert_eq!(commands[0].times.header_stamp, 200);
    }
    #[test]
    fn exact_expiry_and_delete_cancel_old_expiry_on_reverse_query_source_rows() {
        let base = 1_700_000_000_000_000_001;
        let mut decoder = MarkerDecoder::default();
        event(&mut decoder, base, "ns", 1, 0, 9);
        event(&mut decoder, base + 2, "ns", 2, 0, 50);
        event(&mut decoder, base + 3, "ns", 2, 2, 0);
        let commands = decoder.commands().unwrap();
        let clears = commands
            .iter()
            .filter(|c| matches!(c.change, MarkerChange::Clear))
            .map(|c| (c.times.log_time, c.key.id))
            .collect::<Vec<_>>();
        assert_eq!(clears, [(base + 3, 2), (base + 9, 1)]);
        assert_eq!(commands.last().unwrap().times.publish_time, base + 109);
        assert_eq!(commands.last().unwrap().times.header_stamp, base + 209);
        assert_eq!(
            MarkerKey {
                topic: "/a/b".into(),
                namespace: "a/b".into(),
                id: -1
            }
            .path(),
            "/ros_markers/%2Fa%2Fb/a%2Fb/-1"
        );
        assert_ne!(path_segment("a/b"), path_segment("a%2Fb"));
    }
}
