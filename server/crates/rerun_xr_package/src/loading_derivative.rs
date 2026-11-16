//! Deterministic display derivatives of retained, verified v1 packages. No missing
//! source RRD is reconstructed, and no original-source qualification is invented.
use crate::{PackageReader, PackageWriter, blobs, index, json, spool::BlobSpool, timeline};
use anyhow::{Context as _, Result, ensure};
use rerun_xr_protocol::{Header, depth::ScalarDepthTile};
use serde::Serialize;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet},
    path::Path,
    str::FromStr,
};

const METHOD: &str = "package-derived-loading-v1";
const MAX_EPOCHS: usize = 1_000_000;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Profile {
    Hocap,
    Ur5,
    Go2,
    Lossless,
}
impl Profile {
    pub fn name(self) -> &'static str {
        match self {
            Self::Hocap => "hocap",
            Self::Ur5 => "ur5-hanoi",
            Self::Go2 => "go2-moving",
            Self::Lossless => "lossless",
        }
    }
}
impl FromStr for Profile {
    type Err = anyhow::Error;
    fn from_str(value: &str) -> Result<Self> {
        Ok(match value {
            "hocap" => Self::Hocap,
            "ur5-hanoi" => Self::Ur5,
            "go2-moving" => Self::Go2,
            "lossless" => Self::Lossless,
            _ => anyhow::bail!("Unknown loading profile"),
        })
    }
}

#[derive(Debug, Serialize)]
pub struct Receipt {
    pub schema: u32,
    pub result: &'static str,
    pub method: &'static str,
    pub profile: &'static str,
    pub source_sha256: String,
    pub input_manifest_sha256: String,
    pub replay_manifest_sha256: String,
    pub store_id: String,
    pub checked_boundaries: u64,
    pub required_framed_bytes: u64,
    pub transformed_depth_blobs: usize,
    pub transformed_point_blobs: usize,
    pub input_bytes: u64,
    pub output_bytes: u64,
}

fn open(path: &Path) -> Result<PackageReader> {
    let bytes = std::fs::read(crate::resolve_file(path, "manifest.json")?)?;
    ensure!(bytes.len() <= crate::MAX_JSON, "Manifest exceeds bound");
    let manifest: crate::Manifest = json::parse(&bytes)?;
    PackageReader::open(
        path,
        None,
        &manifest.required_features.iter().cloned().collect(),
    )
}
fn records(reader: &PackageReader) -> Result<BTreeMap<u64, index::BlobRecord>> {
    let file = reader
        .manifest
        .files
        .iter()
        .find(|f| f.path == "blobs/directory.json")
        .context("Missing blob directory")?;
    let directory: blobs::BlobDirectory =
        json::parse(&reader.read(file.id, 0, file.length.try_into()?)?)?;
    let mut result = BTreeMap::new();
    for page in directory.pages {
        let file = reader.file(page.file_id)?;
        let bytes = reader.read(file.id, 0, file.length.try_into()?)?;
        let rows = index::decode(&bytes, index::Kind::Blobs)?;
        ensure!(
            rows.len() / 64 == page.count as usize,
            "Blob directory count mismatch"
        );
        for row in rows.chunks_exact(64) {
            let record = index::BlobRecord::read(row)?;
            ensure!(
                result.insert(record.id, record).is_none(),
                "Duplicate blob ID"
            );
        }
    }
    Ok(result)
}
fn directory(reader: &PackageReader, number: usize) -> Result<timeline::TimelineDirectory> {
    let path = format!("timelines/{number:04}/directory.json");
    timeline::read_directory(
        reader,
        reader
            .manifest
            .files
            .iter()
            .find(|f| f.path == path)
            .context("Missing timeline")?
            .id,
    )
}
fn epochs(
    reader: &PackageReader,
    directory: &timeline::TimelineDirectory,
) -> Result<BTreeSet<i64>> {
    let mut times = BTreeSet::new();
    for (pages, kind) in [
        (&directory.checkpoints, index::Kind::Checkpoints),
        (&directory.transitions, index::Kind::Transitions),
    ] {
        for page in pages {
            for record in timeline::page_records(reader, page, kind)? {
                times.insert(record.time);
                ensure!(times.len() <= MAX_EPOCHS, "Too many state epochs");
            }
        }
    }
    Ok(times)
}
fn auxiliary(path: &str) -> bool {
    !path.starts_with("blobs/") && !path.starts_with("timelines/")
}
fn frame(mut header: Header, payload: &[u8]) -> Result<Vec<u8>> {
    header.entity_idx = 0;
    header.payload_len = payload.len().try_into()?;
    header.blob_id = rerun_xr_protocol::blob_id(header.fourcc, payload);
    header.encode(payload)
}

/// Copy exact stored scalar bits and original source indices, never synthesize a
/// new depth value or a new source ray.
fn depth_subset(bytes: &[u8], profile: Profile) -> Result<Vec<u8>> {
    let header = Header::decode(bytes)?;
    ensure!(header.fourcc == *b"DPTH", "Expected depth");
    let old = ScalarDepthTile::decode(&bytes[24..], header.minor)?;
    let expected = if profile == Profile::Hocap {
        (320, 240)
    } else {
        (640, 360)
    };
    ensure!(
        (old.width, old.height) == expected,
        "Depth dimensions do not match pinned loading profile"
    );
    let width = old.width / 2;
    let height = old.height / 2;
    let unit = old.datatype.byte_width();
    let mut values = Vec::with_capacity(width as usize * height as usize * unit);
    let mut indices = old
        .source_indices
        .as_ref()
        .map(|_| Vec::with_capacity(width as usize * height as usize));
    for y in 0..height as usize {
        for x in 0..width as usize {
            let at = (y * 2 * old.width as usize + x * 2) * unit;
            values.extend_from_slice(&old.values[at..at + unit]);
            if let (Some(source), Some(output)) = (&old.source_indices, &mut indices) {
                output.push(source[y * 2 * old.width as usize + x * 2]);
            }
        }
    }
    frame(
        header,
        &ScalarDepthTile {
            width,
            height,
            datatype: old.datatype,
            meter: old.meter,
            values,
            source_indices: indices,
        }
        .encode()?,
    )
}

/// Preserve quantization min/scale and raw records. Decoding and re-encoding
/// points with tighter bounds would change retained coordinates.
fn point_subset(bytes: &[u8], parity: usize) -> Result<(Vec<u8>, usize)> {
    let header = Header::decode(bytes)?;
    ensure!(header.fourcc == *b"PNTS", "Prior map is not points");
    let payload = &bytes[24..];
    let (_, radii) = rerun_xr_protocol::point_style::decode(payload, header.minor.try_into()?)?;
    let count = u32::from_le_bytes(payload[36..40].try_into()?) as usize;
    let flags = u32::from_le_bytes(payload[40..44].try_into()?);
    let per_point = flags & 4 != 0;
    let selected: Vec<_> = (0..count)
        .filter(|i| (i + parity).is_multiple_of(2))
        .collect();
    ensure!(!selected.is_empty(), "Prior-map tile loses every point");
    let mut output = payload[..48].to_vec();
    output[36..40].copy_from_slice(&(selected.len() as u32).to_le_bytes());
    for &i in &selected {
        output.extend_from_slice(&payload[48 + i * 8..48 + (i + 1) * 8]);
    }
    for &i in &selected {
        output.extend_from_slice(&payload[48 + count * 8 + i * 4..48 + count * 8 + (i + 1) * 4]);
    }
    if per_point {
        for &i in &selected {
            output.extend_from_slice(
                &payload[48 + count * 12 + i * 4..48 + count * 12 + (i + 1) * 4],
            );
        }
    }
    ensure!(radii.len() == count, "Point radius count mismatch");
    Ok((frame(header, &output)?, count))
}

fn references(value: &Value, ids: &mut BTreeSet<u64>) {
    match value {
        Value::Object(map) => {
            for (key, value) in map {
                if key == "blob_ids" || key == "resource_blob_ids" {
                    if let Some(list) = value.as_array() {
                        for id in list {
                            if let Some(id) = id.as_u64()
                                && id != 0
                            {
                                ids.insert(id);
                            }
                        }
                    }
                } else if (key == "blob_id" || key.ends_with("_blob_id"))
                    && let Some(id) = value.as_u64()
                    && id != 0
                {
                    ids.insert(id);
                }
                references(value, ids);
            }
        }
        Value::Array(list) => {
            for value in list {
                references(value, ids);
            }
        }
        _ => {}
    }
}

struct Context<'a> {
    reader: &'a PackageReader,
    original: BTreeMap<u64, index::BlobRecord>,
    profile: Profile,
    changed: BTreeMap<u64, (u64, usize)>,
    point_parities: BTreeMap<u64, usize>,
    lengths: BTreeMap<u64, u64>,
    new_hashes: BTreeMap<u64, String>,
    retained: BTreeSet<u64>,
    max_bytes: u64,
    depth_count: usize,
    point_count: usize,
}
impl<'a> Context<'a> {
    fn new(reader: &'a PackageReader, profile: Profile) -> Result<Self> {
        let original = records(reader)?;
        let lengths = original
            .iter()
            .map(|(&id, r)| (id, u64::from(r.length)))
            .collect();
        Ok(Self {
            reader,
            original,
            profile,
            changed: BTreeMap::new(),
            point_parities: BTreeMap::new(),
            lengths,
            new_hashes: BTreeMap::new(),
            retained: BTreeSet::new(),
            max_bytes: 0,
            depth_count: 0,
            point_count: 0,
        })
    }
    fn blob(
        &mut self,
        id: u64,
        point_parity: Option<usize>,
        spool: &mut Option<&mut BlobSpool>,
    ) -> Result<(u64, usize)> {
        if let Some(parity) = point_parity
            && let Some(previous) = self.point_parities.insert(id, parity)
        {
            ensure!(
                previous == parity,
                "Shared map tile has inconsistent global sampling phase"
            );
        }
        if let Some(found) = self.changed.get(&id) {
            return Ok(*found);
        }
        let original = self
            .original
            .get(&id)
            .context("Referenced resource absent")?;
        let bytes = blobs::read_blob(self.reader, original)?;
        let (output, count) = if let Some(parity) = point_parity {
            self.point_count += 1;
            point_subset(&bytes, parity)?
        } else {
            self.depth_count += 1;
            (depth_subset(&bytes, self.profile)?, 0)
        };
        let header = Header::decode(&output)?;
        let hash = crate::sha256(&output);
        if let Some(previous) = self.new_hashes.insert(header.blob_id, hash.clone()) {
            ensure!(previous == hash, "Derived resource content-ID collision");
        }
        self.lengths.insert(header.blob_id, output.len() as u64);
        if let Some(spool) = spool {
            spool.append(&output)?;
        }
        self.changed.insert(id, (header.blob_id, count));
        Ok((header.blob_id, count))
    }
    fn projection(parameters: &mut Value) -> Result<()> {
        let params = parameters
            .as_object_mut()
            .context("Depth parameters must be an object")?;
        let stride = params
            .get("sample_stride")
            .and_then(Value::as_u64)
            .context("Missing depth sample stride")?;
        ensure!(stride == 1 || stride == 2, "Unexpected depth sample stride");
        params.insert("sample_stride".into(), json!(stride * 2));
        let intrinsics = params
            .get_mut("intrinsics")
            .and_then(Value::as_array_mut)
            .context("Missing depth intrinsics")?;
        ensure!(intrinsics.len() == 4, "Invalid depth intrinsics");
        for value in intrinsics {
            let number = value.as_f64().context("Invalid depth intrinsics")?;
            ensure!(number.is_finite(), "Nonfinite depth intrinsics");
            *value = json!(number / 2.0);
        }
        let resolution = params
            .get_mut("resolution")
            .and_then(Value::as_array_mut)
            .context("Missing depth resolution")?;
        ensure!(resolution.len() == 2, "Invalid depth resolution");
        for value in resolution {
            let number = value.as_f64().context("Invalid depth resolution")?;
            *value = json!(number / 2.0);
        }
        params.insert(
            "reduction_method".into(),
            json!("exact-stride-two-subset-of-retained-prepared-samples"),
        );
        params.insert("loading_derivation".into(),json!({"method":METHOD,"sample_selection":"old tile pixel (2*x,2*y); original scalar bits and source index retained","rgb_unchanged":true}));
        Ok(())
    }
    fn representation(
        &mut self,
        entity: &mut Value,
        spool: &mut Option<&mut BlobSpool>,
    ) -> Result<()> {
        let kind = entity.get("kind").and_then(Value::as_str).unwrap_or("");
        if (self.profile == Profile::Hocap || self.profile == Profile::Ur5)
            && (kind == "depth" || kind == "depth_panel")
        {
            let ids = entity["blob_ids"]
                .as_array()
                .context("Depth resource IDs missing")?
                .clone();
            for (i, id) in ids.iter().enumerate() {
                entity["blob_ids"][i] = json!(
                    self.blob(id.as_u64().context("Invalid depth ID")?, None, spool)?
                        .0
                );
            }
            let parameters = entity
                .get_mut("params")
                .context("Depth parameters missing")?;
            if parameters.get("depth_samples").is_some() {
                let common = parameters.clone();
                let samples = parameters["depth_samples"]
                    .as_array()
                    .context("Invalid grouped depth samples")?
                    .clone();
                let mut output = Vec::with_capacity(samples.len());
                for mut sample in samples {
                    let mut effective = common.clone();
                    effective.as_object_mut().unwrap().remove("depth_samples");
                    for (key, value) in sample["projection"]
                        .as_object()
                        .context("Missing depth sample projection")?
                    {
                        effective[key] = value.clone();
                    }
                    Self::projection(&mut effective)?;
                    sample["projection"] = effective;
                    sample["blob_id"] = json!(
                        self.blob(
                            sample["blob_id"]
                                .as_u64()
                                .context("Invalid depth sample ID")?,
                            None,
                            spool
                        )?
                        .0
                    );
                    output.push(sample);
                }
                parameters["depth_samples"] = Value::Array(output);
            } else {
                Self::projection(parameters)?;
            }
            if let Some(delivered) = entity["density"]["delivered"].as_u64() {
                entity["density"]["delivered"] = json!(delivered / 4);
            }
        } else if self.profile == Profile::Go2
            && kind == "points"
            && entity["params"]["entity_path"] == "/world/prior_map"
        {
            let ids = entity["blob_ids"]
                .as_array()
                .context("Missing prior map")?
                .clone();
            let mut ordinal = 0usize;
            for (i, id) in ids.iter().enumerate() {
                let (new, count) = self.blob(
                    id.as_u64().context("Invalid map ID")?,
                    Some(ordinal % 2),
                    spool,
                )?;
                entity["blob_ids"][i] = json!(new);
                ordinal += count;
            }
            ensure!(
                ordinal == 400_000,
                "Prior map does not match pinned 400000-point input"
            );
            entity["density"]["delivered"] = json!(200_000);
            entity["params"]["loading_derivation"] = json!({"method":METHOD,"retained_points":200000,"selection":"even global ordinal in original ordered tile list; quantized position/color/radius bytes unchanged"});
        }
        if let Some(attachments) = entity.get_mut("attachments").and_then(Value::as_array_mut) {
            for attachment in attachments {
                self.representation(attachment, spool)?;
            }
        }
        Ok(())
    }
    fn scene(&mut self, scene: &mut Value, mut spool: Option<&mut BlobSpool>) -> Result<()> {
        for entity in scene["entities"]
            .as_array_mut()
            .context("Scene entities missing")?
        {
            self.representation(entity, &mut spool)?;
        }
        let mut ids = BTreeSet::new();
        references(scene, &mut ids);
        let mut bytes = 0u64;
        for id in ids {
            bytes = bytes
                .checked_add(
                    *self
                        .lengths
                        .get(&id)
                        .context("Scene resource missing from source/derivative")?,
                )
                .context("Framed resource overflow")?;
            if self.original.contains_key(&id) {
                self.retained.insert(id);
            }
        }
        self.max_bytes = self.max_bytes.max(bytes);
        Ok(())
    }
    fn descriptor(&self) -> Value {
        json!({"method":METHOD,"profile":self.profile.name(),"input_manifest_sha256":self.reader.identity,"source_sha256":self.reader.manifest.source_sha256,"source_reference_verification_repeated":false,"all_source_clocks_and_rgb_preserved":true})
    }
}

pub fn derive(source: &Path, destination: &Path, profile: Profile) -> Result<Receipt> {
    ensure!(!destination.exists(), "Derivative output already exists");
    let input = open(source)?;
    input.verify_files()?;
    let staging = destination.with_extension(format!("loading-{}", std::process::id()));
    ensure!(!staging.exists(), "Derivative staging already exists");
    let result = (|| -> Result<Receipt> {
        let mut writer = PackageWriter::create(&staging)?;
        for file in &input.manifest.files {
            if auxiliary(&file.path) {
                let target = staging.join(&file.path);
                std::fs::create_dir_all(target.parent().context("Missing parent")?)?;
                std::fs::copy(crate::resolve_file(source, &file.path)?, target)?;
                writer.files.push(file.clone());
            }
        }
        let scratch = destination
            .parent()
            .context("Output needs parent")?
            .canonicalize()?;
        let mut spool = BlobSpool::create(&scratch)?;
        let mut context = Context::new(&input, profile)?;
        for (number, name) in input.manifest.timelines.iter().enumerate() {
            let dir = directory(&input, number)?;
            let mut cursor = timeline::TimelineCursor::new(&input, &dir)?;
            let mut output = timeline::TimelineWriter::new(
                &mut writer,
                number.try_into()?,
                name.clone(),
                dir.validate()?,
            )?;
            for time in epochs(&input, &dir)? {
                let state = cursor.at(time)?;
                let mut scene = state.scene.clone();
                context.scene(&mut scene, Some(&mut spool))?;
                output.append(scene, state.blueprint.clone(), state.provenance.clone())?;
            }
            for page in &dir.steps {
                let bytes = input.read(
                    page.file_id,
                    0,
                    input.file(page.file_id)?.length.try_into()?,
                )?;
                for row in index::decode(&bytes, index::Kind::Steps)?.chunks_exact(8) {
                    output.source_step(i64::from_le_bytes(row.try_into()?))?;
                }
            }
            output.finish()?;
        }
        for (&id, record) in &context.original {
            if !context.changed.contains_key(&id) || context.retained.contains(&id) {
                spool.append(&blobs::read_blob(&input, record)?)?;
            }
        }
        spool.finish(&mut writer)?;
        let mut manifest = input.manifest.clone();
        manifest.resource_maxima["required_framed_bytes"] = json!(context.max_bytes);
        manifest.provenance["loading_derivative"] = context.descriptor();
        writer.finish(manifest)?;
        let receipt = verify(source, &staging, profile)?;
        std::fs::rename(&staging, destination)?;
        Ok(receipt)
    })();
    if result.is_err() {
        let _ = std::fs::remove_dir_all(&staging);
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_protocol::{Point, depth::ScalarDatatype};

    fn depth_frame(width: u16, height: u16, indexed: bool) -> Result<Vec<u8>> {
        let count = width as usize * height as usize;
        let mut values = Vec::with_capacity(count * 2);
        for i in 0..count {
            values.extend(((i % 2000) as u16).to_le_bytes());
        }
        let indices = indexed.then(|| {
            (0..count)
                .map(|i| {
                    ((i / width as usize) * 2 * (width as usize * 2) + (i % width as usize) * 2 + 1)
                        as u32
                })
                .collect()
        });
        let payload = ScalarDepthTile {
            width,
            height,
            datatype: ScalarDatatype::U16,
            meter: 1000.,
            values,
            source_indices: indices,
        }
        .encode()?;
        frame(
            Header {
                fourcc: *b"DPTH",
                minor: 1,
                flags: 0,
                blob_id: 0,
                entity_idx: 0,
                payload_len: 0,
            },
            &payload,
        )
    }
    #[test]
    fn exact_depth_subset_preserves_original_values_indices_rays_and_color_pixels() -> Result<()> {
        for (profile, width, height, indexed, stride) in [
            (Profile::Hocap, 320, 240, true, 2),
            (Profile::Hocap, 320, 240, false, 1),
            (Profile::Ur5, 640, 360, false, 1),
        ] {
            let source = depth_frame(width, height, indexed)?;
            let output = depth_subset(&source, profile)?;
            let before = ScalarDepthTile::decode(&source[24..], 1)?;
            let after = ScalarDepthTile::decode(&output[24..], 1)?;
            assert_eq!((after.width, after.height), (width / 2, height / 2));
            assert_eq!(before.meter, after.meter);
            assert_eq!(before.datatype, after.datatype);
            let source_width = width as usize * stride;
            for y in 0..after.height as usize {
                for x in 0..after.width as usize {
                    let old = 2 * y * width as usize + 2 * x;
                    let new = y * after.width as usize + x;
                    assert_eq!(
                        &before.values[old * 2..old * 2 + 2],
                        &after.values[new * 2..new * 2 + 2]
                    );
                    let source_pixel = |tile: &ScalarDepthTile, i: usize, tile_stride: usize| {
                        tile.source_indices
                            .as_ref()
                            .map(|v| v[i] as usize)
                            .unwrap_or(
                                (i / tile.width as usize) * tile_stride * source_width
                                    + (i % tile.width as usize) * tile_stride,
                            )
                    };
                    let a = source_pixel(&before, old, stride);
                    let b = source_pixel(&after, new, stride * 2);
                    assert_eq!(a, b);
                    for component in [a % source_width, a / source_width] {
                        let old_ray = (component as f64 / stride as f64 - 123.25) / 234.5;
                        let new_ray =
                            (component as f64 / (stride * 2) as f64 - 123.25 / 2.) / (234.5 / 2.);
                        assert_eq!(old_ray, new_ray);
                    }
                }
            }
            assert!(output.len() < source.len() / 3);
        }
        Ok(())
    }
    #[test]
    fn point_subset_keeps_quantization_and_per_point_styles_exact() -> Result<()> {
        let points: Vec<_> = (0..7)
            .map(|i| Point {
                position: [i as f32, i as f32 * 0.125, 2.],
                rgba: [i, 2, 3, 255],
            })
            .collect();
        let radii = [0.01, -0.02, 0.03, -0.04, 0.05, -0.06, 0.07];
        let (minor, payload) = rerun_xr_protocol::point_style::encode(&points, &radii)?;
        let source = frame(
            Header {
                fourcc: *b"PNTS",
                minor: minor.into(),
                flags: 0,
                blob_id: 0,
                entity_idx: 0,
                payload_len: 0,
            },
            &payload,
        )?;
        for parity in [0, 1] {
            let (output, count) = point_subset(&source, parity)?;
            assert_eq!(count, 7);
            let (before, old_radii) = rerun_xr_protocol::point_style::decode(&source[24..], minor)?;
            let (after, new_radii) = rerun_xr_protocol::point_style::decode(&output[24..], minor)?;
            assert_eq!(before.min, after.min);
            assert_eq!(before.scale, after.scale);
            let keep: Vec<_> = (0..7usize)
                .filter(|i| (i + parity).is_multiple_of(2))
                .collect();
            assert_eq!(
                after.points,
                keep.iter().map(|&i| before.points[i]).collect::<Vec<_>>()
            );
            assert_eq!(
                new_radii,
                keep.iter().map(|&i| old_radii[i]).collect::<Vec<_>>()
            );
        }
        Ok(())
    }
    fn fixture(root: &Path) -> Result<()> {
        let mut writer = PackageWriter::create(root)?;
        let report = writer.write("metadata/report.json", b"{\"reference_verified\":false}")?;
        writer.write(
            "metadata/recording.json",
            b"{\"entities\":[{\"entity_idx\":3,\"path\":\"/depth\"}]}",
        )?;
        let source = depth_frame(640, 360, false)?;
        let id = Header::decode(&source)?.blob_id;
        let rgb = frame(
            Header {
                fourcc: *b"IMG ",
                minor: 0,
                flags: 0,
                blob_id: 0,
                entity_idx: 0,
                payload_len: 0,
            },
            b"preserved bytes",
        )?;
        let rgb_id = Header::decode(&rgb)?.blob_id;
        let mut spool = BlobSpool::create(root.parent().unwrap())?;
        spool.append(&source)?;
        spool.append(&rgb)?;
        spool.finish(&mut writer)?;
        let scene = json!({"timeline":"recording","t":0,"entities":[{"view_id":1,"entity_idx":3,"kind":"depth","blob_ids":[id],"resource_blob_ids":[rgb_id],"density":{"source":230400,"delivered":230400,"unit":"pixels"},"params":{"entity_path":"/depth","resolution":[640,360],"source_resolution":[640,360],"sample_stride":1,"sample_origin":[0,0],"intrinsics":[500.,500.,320.,180.],"color_blob_id":rgb_id}}],"pinholes":[],"decimated":[]});
        let mut timeline =
            timeline::TimelineWriter::new(&mut writer, 0, "recording".into(), [0, 10])?;
        timeline.append(scene, json!({"views":[]}), json!({"retained":true}))?;
        timeline.source_step(0)?;
        timeline.source_step(10)?;
        timeline.finish()?;
        writer.finish(crate::Manifest {
            format: crate::FORMAT.into(),
            major: 1,
            minor: 0,
            exporter_revision: "test".into(),
            upstream_revision: "test".into(),
            source_sha256: "a".repeat(64),
            source_bytes: 3,
            store_id: "source-store".into(),
            application_id: "test".into(),
            default_timeline: "recording".into(),
            timelines: vec!["recording".into()],
            profile: json!({}),
            required_features: vec![],
            payload_minor: 1,
            extensions: vec![],
            resource_maxima: json!({"required_framed_bytes":source.len()+rgb.len()}),
            provenance: json!({}),
            omissions: vec!["original status".into()],
            complete: false,
            report_file: report,
            files: vec![],
        })?;
        Ok(())
    }
    #[test]
    fn derivative_roundtrip_verifier_preserves_rgb_source_clocks_and_rejects_tampered_profile()
    -> Result<()> {
        let temporary = tempfile::tempdir()?;
        let source = temporary.path().join("source");
        let output = temporary.path().join("output");
        fixture(&source)?;
        let receipt = derive(&source, &output, Profile::Ur5)?;
        assert_eq!(receipt.transformed_depth_blobs, 1);
        assert!(receipt.output_bytes < receipt.input_bytes / 2);
        assert_eq!(
            verify(&source, &output, Profile::Ur5)?.replay_manifest_sha256,
            receipt.replay_manifest_sha256
        );
        assert!(verify(&source, &output, Profile::Lossless).is_err());
        let path = output.join("manifest.json");
        let mut manifest: Value = serde_json::from_slice(&std::fs::read(&path)?)?;
        manifest["source_sha256"] = json!("b".repeat(64));
        std::fs::write(path, crate::json_bytes(&manifest)?)?;
        assert!(verify(&source, &output, Profile::Ur5).is_err());
        Ok(())
    }

    #[test]
    fn grouped_depth_projections_rebind_every_sample_and_preserve_color_raster() -> Result<()> {
        let temporary = tempfile::tempdir()?;
        let source = temporary.path().join("source");
        fixture(&source)?;
        let reader = open(&source)?;
        let original = records(&reader)?;
        let depth = original.values().find(|r| r.fourcc == *b"DPTH").unwrap().id;
        let rgb = original.values().find(|r| r.fourcc == *b"IMG ").unwrap().id;
        let mut scene = json!({"entities":[{"kind":"depth","blob_ids":[depth],"resource_blob_ids":[rgb],"density":{"source":230400,"delivered":230400},"params":{"intrinsics":[500.,500.,320.,180.],"resolution":[640,360],"source_resolution":[640,360],"sample_origin":[0,0],"sample_stride":1,"color_blob_id":rgb,"depth_samples":[{"blob_id":depth,"sample_time":0,"projection":{"intrinsics":[600.,600.,300.,160.]}},{"blob_id":depth,"sample_time":1,"projection":{}}]}}]});
        let mut context = Context::new(&reader, Profile::Ur5)?;
        context.scene(&mut scene, None)?;
        let entity = &scene["entities"][0];
        let derived_id = entity["blob_ids"][0].as_u64().unwrap();
        assert_ne!(derived_id, depth);
        for sample in entity["params"]["depth_samples"].as_array().unwrap() {
            assert_eq!(sample["blob_id"], derived_id);
            assert_eq!(sample["projection"]["sample_stride"], 2);
            assert_eq!(sample["projection"]["source_resolution"], json!([640, 360]));
            assert_eq!(sample["projection"]["resolution"], json!([320., 180.]));
            assert_eq!(sample["projection"]["color_blob_id"], rgb);
        }
        assert_eq!(
            entity["params"]["depth_samples"][0]["projection"]["intrinsics"],
            json!([300., 300., 150., 80.])
        );
        assert_eq!(
            entity["params"]["depth_samples"][1]["projection"]["intrinsics"],
            json!([250., 250., 160., 90.])
        );
        assert_eq!(context.depth_count, 1);
        Ok(())
    }

    #[test]
    fn verifier_rejects_changed_rgb_even_when_pack_and_manifest_checksums_are_recomputed()
    -> Result<()> {
        let temporary = tempfile::tempdir()?;
        let source = temporary.path().join("source");
        let output = temporary.path().join("output");
        fixture(&source)?;
        derive(&source, &output, Profile::Ur5)?;
        let reader = open(&output)?;
        let rows = records(&reader)?;
        let rgb = rows.values().find(|r| r.fourcc == *b"IMG ").unwrap();
        let pack = reader.file(rgb.file_id)?;
        let path = output.join(&pack.path);
        let mut bytes = std::fs::read(&path)?;
        bytes[rgb.offset as usize + 24] ^= 1;
        std::fs::write(path, &bytes)?;
        let mut manifest = serde_json::to_value(&reader.manifest)?;
        for file in manifest["files"].as_array_mut().unwrap() {
            if file["id"] == rgb.file_id {
                file["sha256"] = json!(crate::sha256(&bytes));
            }
        }
        std::fs::write(output.join("manifest.json"), crate::json_bytes(&manifest)?)?;
        // Full member hashes now pass; the independently authenticated blob does not.
        open(&output)?.verify_files()?;
        let error = verify(&source, &output, Profile::Ur5).unwrap_err();
        assert!(error.to_string().contains("Blob SHA256 mismatch"));
        Ok(())
    }
}

/// Read-only independent pass over published bytes, checking exact expected state
/// transforms at both readers' boundaries and adjacent clocks, all resource hashes,
/// unchanged auxiliary file bytes/IDs, and original step indexes.
pub fn verify(source: &Path, destination: &Path, profile: Profile) -> Result<Receipt> {
    let input = open(source)?;
    let output = open(destination)?;
    input.verify_files()?;
    output.verify_files()?;
    let mut context = Context::new(&input, profile)?;
    let original_aux: BTreeMap<_, _> = input
        .manifest
        .files
        .iter()
        .filter(|f| auxiliary(&f.path))
        .map(|f| (f.id, (&f.path, f.length, &f.sha256)))
        .collect();
    let output_aux: BTreeMap<_, _> = output
        .manifest
        .files
        .iter()
        .filter(|f| auxiliary(&f.path))
        .map(|f| (f.id, (&f.path, f.length, &f.sha256)))
        .collect();
    ensure!(
        original_aux == output_aux,
        "Derivative changed source metadata/query/component files"
    );
    let mut checked = 0u64;
    for number in 0..input.manifest.timelines.len() {
        let before = directory(&input, number)?;
        let after = directory(&output, number)?;
        let range = before.validate()?;
        ensure!(
            range == after.validate()? && before.timeline_id == after.timeline_id,
            "Derivative changed timeline identity/range"
        );
        let mut times = epochs(&input, &before)?;
        times.extend(epochs(&output, &after)?);
        times.extend(range);
        let mut a = timeline::TimelineCursor::new(&input, &before)?;
        let mut b = timeline::TimelineCursor::new(&output, &after)?;
        for time in times
            .into_iter()
            .flat_map(|t| [t.checked_sub(1), Some(t), t.checked_add(1)])
            .flatten()
            .filter(|t| *t >= range[0] && *t <= range[1])
        {
            let source = a.at(time)?;
            let actual = b.at(time)?;
            let mut expected = source.scene.clone();
            context.scene(&mut expected, None)?;
            ensure!(
                source.t == actual.t
                    && expected == actual.scene
                    && source.blueprint == actual.blueprint
                    && source.provenance == actual.provenance,
                "Derivative state mismatch at {time}"
            );
            checked += 1;
        }
        ensure!(
            before.steps.len() == after.steps.len(),
            "Derivative changed step page count"
        );
        for (x, y) in before.steps.iter().zip(&after.steps) {
            ensure!(
                x.first == y.first && x.last == y.last && x.count == y.count,
                "Derivative changed step bounds"
            );
            ensure!(
                input.read(x.file_id, 0, input.file(x.file_id)?.length.try_into()?)?
                    == output.read(y.file_id, 0, output.file(y.file_id)?.length.try_into()?)?,
                "Derivative changed source-step bytes"
            );
        }
    }
    let actual = records(&output)?;
    for (&id, hash) in &context.new_hashes {
        let row = actual.get(&id).context("Derived blob absent")?;
        ensure!(
            crate::sha256(&blobs::read_blob(&output, row)?) == *hash,
            "Derived scalar/point bytes differ"
        );
    }
    for (&id, row) in &context.original {
        if !context.changed.contains_key(&id) || context.retained.contains(&id) {
            let retained = actual.get(&id).context("Retained resource absent")?;
            ensure!(
                retained.sha256 == row.sha256
                    && retained.length == row.length
                    && retained.fourcc == row.fourcc
                    && retained.minor == row.minor,
                "Derivative changed retained RGB/resource"
            );
            // A matching index row is insufficient: authenticate the actual output
            // payload even if an attacker recomputes the containing pack checksum.
            let _ = blobs::read_blob(&output, retained)?;
        } else {
            ensure!(
                !actual.contains_key(&id),
                "Unreferenced original transformed payload retained"
            );
        }
    }
    ensure!(
        actual.len()
            == context.new_hashes.len()
                + context
                    .original
                    .keys()
                    .filter(|id| !context.changed.contains_key(id) || context.retained.contains(id))
                    .count(),
        "Unexpected output blob"
    );
    let mut expected = input.manifest.clone();
    expected.files = output.manifest.files.clone();
    expected.resource_maxima["required_framed_bytes"] = json!(context.max_bytes);
    expected.provenance["loading_derivative"] = context.descriptor();
    ensure!(
        serde_json::to_value(expected)? == serde_json::to_value(&output.manifest)?,
        "Derivative changed source/profile/completeness metadata"
    );
    if profile == Profile::Hocap || profile == Profile::Ur5 {
        ensure!(
            context.depth_count > 0,
            "Depth profile changed no resources"
        );
    }
    if profile == Profile::Go2 {
        ensure!(
            context.point_count > 0,
            "Go2 profile changed no prior-map resources"
        );
    }
    Ok(Receipt {
        schema: 1,
        result: "passed",
        method: METHOD,
        profile: profile.name(),
        source_sha256: input.manifest.source_sha256.clone(),
        input_manifest_sha256: input.identity.clone(),
        replay_manifest_sha256: output.identity.clone(),
        store_id: input.manifest.store_id.clone(),
        checked_boundaries: checked,
        required_framed_bytes: context.max_bytes,
        transformed_depth_blobs: context.depth_count,
        transformed_point_blobs: context.point_count,
        input_bytes: input.manifest.files.iter().map(|f| f.length).sum(),
        output_bytes: output.manifest.files.iter().map(|f| f.length).sum(),
    })
}
