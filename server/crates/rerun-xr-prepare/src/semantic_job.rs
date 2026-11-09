//! Source-bound post-publication jobs, outside immutable replay manifests.
//! Only an explicitly configured local worker may consume these paths.
use anyhow::{Context, Result, ensure};
use serde_json::json;
use std::{
    fs,
    io::Write,
    path::{Path, PathBuf},
};

pub fn enqueue(
    package: &Path,
    source: &Path,
    replay_sha: &str,
    source_sha: &str,
    store_id: &str,
) -> Result<PathBuf> {
    ensure!(
        replay_sha.len() == 64 && replay_sha.bytes().all(|b| b.is_ascii_hexdigit()),
        "Invalid semantic job identity"
    );
    let package = fs::canonicalize(package)?;
    let source = fs::canonicalize(source)?;
    let directory = package
        .parent()
        .context("Package requires a parent")?
        .join(".semantic-jobs");
    fs::create_dir_all(&directory)?;
    ensure!(
        !fs::symlink_metadata(&directory)?.file_type().is_symlink(),
        "Semantic job directory cannot be a symbolic link"
    );
    // Equal immutable recordings can be exported at different locations. Their
    // jobs have distinct queue identities while the resulting semantic bundle
    // still uses the replay manifest hash as its content identity.
    let job_identity = rerun_xr_package::sha256(&serde_json::to_vec(
        &json!({"package":package,"replay":replay_sha}),
    )?);
    let destination = directory.join(format!("{job_identity}.json"));
    let bytes = serde_json::to_vec(&json!({
        "format":"rerun-xr-semantic-job/1", "job_id":job_identity,
        "package_path":package, "source_path":source,
        "source_sha256":source_sha, "replay_manifest_sha256":replay_sha,
        "store_id":store_id, "status":"pending_worker",
        "preview_admission":true,
        "action":"Run assistant.broker with --semantic-jobs pointing to this directory and explicit --semantic-allow-root directories"
    }))?;
    if destination.exists() {
        ensure!(
            fs::read(&destination)? == bytes,
            "Existing semantic job differs"
        );
    } else {
        let mut temporary = tempfile::NamedTempFile::new_in(&directory)?;
        temporary.write_all(&bytes)?;
        temporary.as_file().sync_all()?;
        temporary.persist_noclobber(&destination)?;
    }
    Ok(destination)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn source_bound_job_is_idempotent_and_does_not_mutate_package() -> Result<()> {
        let temporary = tempfile::tempdir()?;
        let package = temporary.path().join("package");
        fs::create_dir(&package)?;
        fs::write(package.join("manifest.json"), b"immutable")?;
        let source = temporary.path().join("original.rrd");
        fs::write(&source, b"original")?;
        let sha = "a".repeat(64);
        let job = enqueue(&package, &source, &sha, &"b".repeat(64), "original-store")?;
        assert_eq!(
            job,
            enqueue(&package, &source, &sha, &"b".repeat(64), "original-store")?
        );
        assert_eq!(fs::read(package.join("manifest.json"))?, b"immutable");
        assert_eq!(fs::read_dir(&package)?.count(), 1);
        assert!(enqueue(&package, &source, &sha, &"c".repeat(64), "original-store").is_err());
        let value: serde_json::Value = serde_json::from_slice(&fs::read(job)?)?;
        assert_eq!(value["source_sha256"], "b".repeat(64));
        assert_eq!(value["status"], "pending_worker");
        Ok(())
    }
}
