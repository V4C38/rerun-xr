//! Immutable prepared recordings. No network, Unity, or Rerun database dependency.
pub mod blobs;
pub mod components;
pub mod index;
pub mod json;
pub mod loading_derivative;
pub mod recheckpoint;
pub mod spool;
pub mod state;
pub mod text_case;
pub mod timeline;

use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeSet,
    fs,
    io::{Read, Seek, SeekFrom},
    path::{Path, PathBuf},
};

pub const FORMAT: &str = "rerun-xr-package/1";
pub const MAX_JSON: usize = 4 * 1024 * 1024;
pub const MAX_METADATA: usize = 16 * 1024 * 1024;
pub const PACK_BYTES: usize = 8 * 1024 * 1024;
pub const MAX_FRAME: usize = rerun_xr_protocol::MAX_PAYLOAD + rerun_xr_protocol::HEADER_SIZE;
pub const MAX_LARGE_VOLUME_FRAME: usize =
    rerun_xr_protocol::volumes::MAX_F16_PAYLOAD + rerun_xr_protocol::HEADER_SIZE;
pub fn frame_limit(fourcc: [u8; 4], minor: u16) -> usize {
    if fourcc == *b"VOLM" && minor == 1 {
        MAX_LARGE_VOLUME_FRAME
    } else {
        MAX_FRAME
    }
}
pub const MAX_CHAIN: usize = 256;

pub fn sha256(bytes: &[u8]) -> String {
    Sha256::digest(bytes)
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect()
}
pub fn valid_hash(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
}
/// Serialize through Value so nested typed structs also have sorted object keys.
pub fn json_bytes(value: &impl Serialize) -> Result<Vec<u8>> {
    let bytes = canonical_json_bytes(value)?;
    ensure!(bytes.len() <= MAX_JSON, "JSON record exceeds4MiB");
    Ok(bytes)
}

pub(crate) fn canonical_json_bytes(value: &impl Serialize) -> Result<Vec<u8>> {
    fn sort(value: &mut Value) {
        match value {
            Value::Object(map) => {
                map.sort_keys();
                for value in map.values_mut() {
                    sort(value);
                }
            }
            Value::Array(values) => {
                for value in values {
                    sort(value);
                }
            }
            _ => {}
        }
    }
    let mut value = serde_json::to_value(value)?;
    sort(&mut value);
    Ok(serde_json::to_vec(&value)?)
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct PackageFile {
    pub id: u32,
    pub path: String,
    pub length: u64,
    pub sha256: String,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Manifest {
    pub format: String,
    pub major: u16,
    pub minor: u16,
    pub exporter_revision: String,
    pub upstream_revision: String,
    pub source_sha256: String,
    pub source_bytes: u64,
    pub store_id: String,
    pub application_id: String,
    pub default_timeline: String,
    pub timelines: Vec<String>,
    pub profile: Value,
    pub required_features: Vec<String>,
    pub payload_minor: u16,
    pub extensions: Vec<String>,
    pub resource_maxima: Value,
    pub provenance: Value,
    pub omissions: Vec<String>,
    pub complete: bool,
    pub report_file: u32,
    pub files: Vec<PackageFile>,
}
impl Manifest {
    pub fn validate(&self, supported: &BTreeSet<String>) -> Result<()> {
        ensure!(
            self.format == FORMAT && self.major == 1,
            "Unsupported package major/format"
        );
        ensure!(self.payload_minor <= 1, "Unsupported payload minor");
        ensure!(valid_hash(&self.source_sha256), "Invalid source SHA256");
        ensure!(
            self.profile.is_object()
                && self.resource_maxima.is_object()
                && self.provenance.is_object(),
            "Invalid package metadata object"
        );
        ensure!(
            !self.store_id.is_empty() && !self.application_id.is_empty(),
            "Missing source identity"
        );
        ensure!(
            !self.timelines.is_empty()
                && self.timelines.iter().collect::<BTreeSet<_>>().len() == self.timelines.len(),
            "Invalid timeline inventory"
        );
        ensure!(
            self.timelines.contains(&self.default_timeline),
            "Missing default timeline"
        );
        ensure!(
            self.required_features.iter().collect::<BTreeSet<_>>().len()
                == self.required_features.len(),
            "Duplicate required feature"
        );
        for feature in &self.required_features {
            ensure!(
                supported.contains(feature),
                "Unsupported required feature: {feature}"
            );
        }
        ensure!(
            !self.complete || self.omissions.is_empty(),
            "Complete package declares omissions"
        );
        ensure!(
            !self
                .required_features
                .iter()
                .any(|v| v == "large_volume_f16")
                || (self.payload_minor == 1
                    && self.required_features.iter().any(|v| v == "volume_f16")
                    && self.required_features.iter().any(|v| v == "volumes")),
            "Large F16 package requires minor1 raw volume features"
        );
        let mut paths = BTreeSet::new();
        let mut ids = BTreeSet::new();
        for file in &self.files {
            validate_path(&file.path)?;
            ensure!(
                file.path != "manifest.json" && paths.insert(&file.path) && ids.insert(file.id),
                "Duplicate/reserved package file"
            );
            ensure!(valid_hash(&file.sha256), "Invalid file checksum");
            ensure!(
                file.length <= self.file_limit(&file.path) as u64,
                "Package file exceeds hard bound"
            );
        }
        ensure!(
            ids.contains(&self.report_file),
            "Missing preparation report"
        );
        Ok(())
    }
}

impl Manifest {
    pub fn large_f16_volumes(&self) -> bool {
        self.payload_minor == 1
            && self
                .required_features
                .iter()
                .any(|v| v == "large_volume_f16")
    }
    fn file_limit(&self, path: &str) -> usize {
        if self.large_f16_volumes() && path.starts_with("blobs/data-") && path.ends_with(".pack") {
            MAX_LARGE_VOLUME_FRAME
        } else {
            MAX_FRAME
        }
    }
}

pub fn validate_path(path: &str) -> Result<()> {
    ensure!(
        !path.is_empty() && path.len() <= 1024 && !path.contains(['\\', ':', '\0']),
        "Invalid package path"
    );
    ensure!(
        path.split('/')
            .all(|part| !part.is_empty() && part != "." && part != ".."),
        "Invalid relative package path"
    );
    Ok(())
}

/// Reject linked components before opening. Installed package roots are immutable and app-owned.
pub fn resolve_file(root: &Path, relative: &str) -> Result<PathBuf> {
    validate_path(relative)?;
    ensure!(
        !fs::symlink_metadata(root)?.file_type().is_symlink(),
        "Linked package root"
    );
    let mut path = root.to_owned();
    for part in relative.split('/') {
        path.push(part);
        ensure!(
            !fs::symlink_metadata(&path)?.file_type().is_symlink(),
            "Linked package entry"
        );
    }
    ensure!(path.is_file(), "Package entry is not a file");
    Ok(path)
}

/// File table metadata is bounded by the manifest. Index/blob histories remain paged on disk.
pub struct PackageReader {
    root: PathBuf,
    pub manifest: Manifest,
    pub identity: String,
}
impl PackageReader {
    pub fn open(
        root: &Path,
        expected_hash: Option<&str>,
        supported: &BTreeSet<String>,
    ) -> Result<Self> {
        let path = resolve_file(root, "manifest.json")?;
        ensure!(
            fs::metadata(&path)?.len() <= MAX_JSON as u64,
            "Manifest exceeds4MiB"
        );
        let bytes = fs::read(path)?;
        let identity = sha256(&bytes);
        if let Some(hash) = expected_hash {
            ensure!(
                valid_hash(hash) && hash == identity,
                "Manifest identity mismatch"
            );
        }
        let manifest: Manifest = json::parse(&bytes)?;
        manifest.validate(supported)?;
        for file in &manifest.files {
            let path = resolve_file(root, &file.path)?;
            ensure!(
                fs::metadata(path)?.len() == file.length,
                "File length mismatch: {}",
                file.path
            );
        }
        Ok(Self {
            root: root.to_owned(),
            manifest,
            identity,
        })
    }
    pub fn file(&self, id: u32) -> Result<&PackageFile> {
        self.manifest
            .files
            .iter()
            .find(|file| file.id == id)
            .context("Unlisted package file ID")
    }
    pub fn read(&self, id: u32, offset: u64, length: usize) -> Result<Vec<u8>> {
        let file = self.file(id)?;
        ensure!(
            length <= self.manifest.file_limit(&file.path)
                && offset
                    .checked_add(length as u64)
                    .is_some_and(|end| end <= file.length),
            "Read outside package file"
        );
        let mut stream = fs::File::open(resolve_file(&self.root, &file.path)?)?;
        ensure!(
            stream.metadata()?.len() == file.length,
            "Package changed after opening"
        );
        stream.seek(SeekFrom::Start(offset))?;
        let mut bytes = vec![0; length];
        stream.read_exact(&mut bytes)?;
        Ok(bytes)
    }
    pub fn read_json<T: serde::de::DeserializeOwned>(
        &self,
        id: u32,
        offset: u64,
        length: usize,
    ) -> Result<T> {
        ensure!(length <= MAX_JSON, "JSON record exceeds4MiB");
        json::parse(&self.read(id, offset, length)?)
    }
    pub fn verify_files(&self) -> Result<()> {
        let mut buffer = [0; 64 * 1024];
        for file in &self.manifest.files {
            let mut stream = fs::File::open(resolve_file(&self.root, &file.path)?)?;
            let mut digest = Sha256::new();
            let mut total = 0_u64;
            loop {
                let n = stream.read(&mut buffer)?;
                if n == 0 {
                    break;
                }
                total += n as u64;
                ensure!(total <= file.length, "Package grew during verification");
                digest.update(&buffer[..n]);
            }
            let hash: String = digest
                .finalize()
                .iter()
                .map(|b| format!("{b:02x}"))
                .collect();
            ensure!(
                total == file.length && hash == file.sha256,
                "Package checksum mismatch: {}",
                file.path
            );
        }
        Ok(())
    }
}

/// Incremental immutable-file writer. Manifest publication is the final operation.
pub struct PackageWriter {
    root: PathBuf,
    files: Vec<PackageFile>,
}
impl PackageWriter {
    pub fn create(root: &Path) -> Result<Self> {
        ensure!(
            !root.exists(),
            "Output already exists; choose a new immutable package destination"
        );
        fs::create_dir_all(root)?;
        Ok(Self {
            root: root.to_owned(),
            files: vec![],
        })
    }
    pub fn write(&mut self, path: &str, bytes: &[u8]) -> Result<u32> {
        validate_path(path)?;
        ensure!(
            path != "manifest.json" && !self.files.iter().any(|f| f.path == path),
            "Duplicate/reserved output path"
        );
        ensure!(
            bytes.len() <= MAX_FRAME
                || (path.starts_with("blobs/data-")
                    && path.ends_with(".pack")
                    && bytes.len() <= MAX_LARGE_VOLUME_FRAME
                    && rerun_xr_protocol::Header::decode(bytes)
                        .is_ok_and(|h| h.fourcc == *b"VOLM"
                            && h.minor == 1
                            && rerun_xr_protocol::volumes::large_f16_payload(&bytes[24..], 1))),
            "Output file exceeds hard bound"
        );
        let id = self
            .files
            .iter()
            .map(|file| file.id)
            .max()
            .map_or(Some(0), |id| id.checked_add(1))
            .context("Package file ID exhausted")?;
        let target = self.root.join(path);
        fs::create_dir_all(target.parent().context("Missing output parent")?)?;
        let mut file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(target)?;
        std::io::Write::write_all(&mut file, bytes)?;
        file.sync_all()?;
        self.files.push(PackageFile {
            id,
            path: path.to_owned(),
            length: bytes.len() as u64,
            sha256: sha256(bytes),
        });
        Ok(id)
    }
    pub fn finish(self, mut manifest: Manifest) -> Result<String> {
        manifest.files = self.files;
        manifest.validate(&manifest.required_features.iter().cloned().collect())?;
        let bytes = json_bytes(&manifest)?;
        let identity = sha256(&bytes);
        let temp = self.root.join("manifest.partial");
        let mut file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&temp)?;
        std::io::Write::write_all(&mut file, &bytes)?;
        file.sync_all()?;
        fs::rename(temp, self.root.join("manifest.json"))?;
        fs::File::open(&self.root)?.sync_all()?;
        Ok(identity)
    }
}

/// Equal content IDs may have different source header ownership. Only payload/minor matter.
pub fn canonical_blob(frame: &[u8]) -> Result<Vec<u8>> {
    let mut header = rerun_xr_protocol::Header::decode(frame)?;
    ensure!(
        header.blob_id == rerun_xr_protocol::blob_id(header.fourcc, &frame[24..]),
        "Blob content identity mismatch"
    );
    header.entity_idx = 0;
    header.encode(&frame[24..])
}
