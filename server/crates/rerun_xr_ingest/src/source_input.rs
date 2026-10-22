//! Finite-source admission before invoking the pinned importers.
use anyhow::{Context, Result, ensure};
use std::{
    io::{Read, Write},
    path::{Path, PathBuf},
    time::Duration,
};
#[derive(Clone, Copy, Debug)]
pub struct Limits {
    pub file_bytes: u64,
    pub input_bytes: u64,
    pub retained_chunk_bytes: u64,
    pub files: usize,
}
impl Default for Limits {
    fn default() -> Self {
        Self {
            file_bytes: 256 * 1024 * 1024,
            input_bytes: 2 * 1024 * 1024 * 1024,
            retained_chunk_bytes: 2 * 1024 * 1024 * 1024,
            files: 65536,
        }
    }
}
impl Limits {
    pub fn validate(self) -> Result<()> {
        ensure!(
            self.file_bytes > 0
                && self.file_bytes <= 512 * 1024 * 1024
                && self.file_bytes <= self.input_bytes
                && self.input_bytes <= 16 * 1024 * 1024 * 1024
                && self.retained_chunk_bytes > 0
                && self.retained_chunk_bytes <= 16 * 1024 * 1024 * 1024
                && self.files > 0
                && self.files <= 65536,
            "Invalid finite-source admission limits"
        );
        Ok(())
    }
}
pub struct Prepared {
    pub source: String,
    _temporary: Option<tempfile::TempDir>,
}
pub fn prepare(source: &str, timeout: Duration, limits: Limits) -> Result<Prepared> {
    limits.validate()?;
    if source.split_once("://").is_some_and(|(scheme, _)| {
        scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https")
    }) {
        let root = std::env::var_os("RERUN_XR_BUILDS")
            .map(|path| PathBuf::from(path).join("source-import-cache"))
            .unwrap_or_else(std::env::temp_dir);
        std::fs::create_dir_all(&root)?;
        let temporary = tempfile::tempdir_in(root)?;
        let mut response = ureq::get(source)
            .config()
            .timeout_global(Some(timeout))
            .build()
            .call()
            .context("HTTP source download failed")?;
        if let Some(length) = response
            .headers()
            .get("content-length")
            .and_then(|v| v.to_str().ok())
            .and_then(|v| v.parse::<u64>().ok())
        {
            ensure!(
                length <= limits.file_bytes,
                "HTTP source exceeds finite-source file byte limit"
            );
        }
        let content_type = response
            .headers()
            .get("content-type")
            .and_then(|v| v.to_str().ok())
            .unwrap_or("")
            .to_owned();
        let rest = source.split_once("://").map(|(_, rest)| rest).unwrap_or("");
        let clean = rest.split(['?', '#']).next().unwrap_or(rest);
        let path_part = clean.split_once('/').map(|(_, path)| path).unwrap_or("");
        let filename = path_part
            .rsplit('/')
            .next()
            .filter(|v| !v.is_empty() && v.len() <= 200)
            .unwrap_or("download");
        let partial = temporary.path().join(".partial");
        let mut file = std::fs::File::create(&partial)?;
        let mut reader = response.body_mut().as_reader().take(limits.file_bytes + 1);
        let mut buffer = [0; 65536];
        let mut bytes = 0u64;
        let mut magic = Vec::with_capacity(16);
        loop {
            let count = reader.read(&mut buffer)?;
            if count == 0 {
                break;
            }
            bytes += count as u64;
            ensure!(
                bytes <= limits.file_bytes,
                "HTTP source exceeds finite-source file byte limit"
            );
            if magic.len() < 16 {
                magic.extend_from_slice(&buffer[..count.min(16 - magic.len())]);
            }
            file.write_all(&buffer[..count])?;
        }
        drop(file);
        let filename = if Path::new(filename).extension().is_some() {
            filename.to_owned()
        } else {
            let suffix = if magic.starts_with(b"RRF") {
                "rrd"
            } else {
                match content_type.split(';').next().unwrap_or("") {
                    "image/png" => "png",
                    "image/jpeg" => "jpg",
                    "video/mp4" => "mp4",
                    "audio/wav" | "audio/x-wav" => "wav",
                    "application/vnd.apache.parquet" => "parquet",
                    _ => "bin",
                }
            };
            format!("{filename}.{suffix}")
        };
        let path = temporary.path().join(filename);
        std::fs::rename(partial, &path)?;
        return Ok(Prepared {
            source: path
                .to_str()
                .context("HTTP staging path is not UTF-8")?
                .to_owned(),
            _temporary: Some(temporary),
        });
    }
    if source.contains("://") {
        if let re_data_source::LogDataSource::File { path, .. } =
            re_data_source::LogDataSource::from_uri(
                re_log_msg::FileSource::Cli,
                source,
                &re_data_source::FromUriOptions {
                    accept_extensionless_http: true,
                },
            )
            .context("Source URI is not supported by the pinned source dispatcher")?
        {
            preflight(&path, limits, std::time::Instant::now() + timeout)?;
            return Ok(Prepared {
                source: path
                    .to_str()
                    .context("Local URI path must be UTF-8")?
                    .into(),
                _temporary: None,
            });
        }
    } else {
        preflight(
            Path::new(source),
            limits,
            std::time::Instant::now() + timeout,
        )?;
    }
    Ok(Prepared {
        source: source.into(),
        _temporary: None,
    })
}
fn preflight(root: &Path, limits: Limits, deadline: std::time::Instant) -> Result<()> {
    let mut pending = vec![std::fs::canonicalize(root)?];
    let mut files = 0usize;
    let mut entries = 0usize;
    let mut bytes = 0u64;
    while let Some(path) = pending.pop() {
        entries += 1;
        ensure!(
            entries <= limits.files && std::time::Instant::now() < deadline,
            "Finite-source input count/deadline exceeded"
        );
        let meta = std::fs::symlink_metadata(&path)?;
        ensure!(
            !meta.file_type().is_symlink(),
            "Finite-source directories cannot contain symbolic links"
        );
        if meta.is_dir() {
            for child in std::fs::read_dir(path)? {
                ensure!(
                    pending.len() + entries < limits.files,
                    "Finite-source file count limit exceeded"
                );
                pending.push(child?.path());
            }
        } else {
            ensure!(
                meta.is_file(),
                "Finite-source input must be a regular file or dataset directory"
            );
            files += 1;
            ensure!(
                files <= limits.files && meta.len() <= limits.file_bytes,
                "Finite-source file/count byte limit exceeded"
            );
            bytes = bytes
                .checked_add(meta.len())
                .context("Finite-source byte count overflow")?;
            ensure!(
                bytes <= limits.input_bytes,
                "Finite-source aggregate input byte limit exceeded"
            );
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn http_authority_credentials_are_never_a_staging_filename() -> Result<()> {
        use std::io::{Read, Write};
        for (credentials, query) in [
            ("", ""),
            ("alice:secret@", ""),
            ("", "?redirect=http://token.test"),
        ] {
            let listener = std::net::TcpListener::bind("127.0.0.1:0")?;
            let address = listener.local_addr()?;
            let server = std::thread::spawn(move || -> std::io::Result<()> {
                let (mut stream, _) = listener.accept()?;
                stream.set_read_timeout(Some(Duration::from_secs(5)))?;
                let mut bytes = [0; 8192];
                let _ = stream.read(&mut bytes)?;
                stream.write_all(b"HTTP/1.1 200 OK\r\nContent-Length: 3\r\nContent-Type: image/png\r\nConnection: close\r\n\r\nPNG")
            });
            let prepared = prepare(
                &format!("http://{credentials}{address}{query}"),
                Duration::from_secs(5),
                Limits {
                    file_bytes: 8,
                    input_bytes: 8,
                    retained_chunk_bytes: 8,
                    files: 8,
                },
            )?;
            let path = std::path::PathBuf::from(&prepared.source);
            assert_eq!(path.file_name().unwrap(), "download.png");
            assert!(!prepared.source.contains("secret") && !prepared.source.contains("alice"));
            assert_eq!(std::fs::read(&path)?, b"PNG");
            server.join().unwrap()?;
            drop(prepared);
            assert!(!path.exists());
        }
        Ok(())
    }
    #[test]
    fn admission_precedes_import_reads() -> Result<()> {
        let dir = tempfile::tempdir()?;
        std::fs::write(dir.path().join("one.png"), [0; 8])?;
        let tiny = Limits {
            file_bytes: 4,
            input_bytes: 8,
            retained_chunk_bytes: 8,
            files: 3,
        };
        assert!(prepare(dir.path().to_str().unwrap(), Duration::from_secs(1), tiny).is_err());
        std::fs::write(dir.path().join("one.png"), [0; 4])?;
        std::fs::write(dir.path().join("two.png"), [0; 4])?;
        assert!(prepare(dir.path().to_str().unwrap(), Duration::from_secs(1), tiny).is_ok());
        std::fs::write(dir.path().join("three.png"), [0; 1])?;
        assert!(prepare(dir.path().to_str().unwrap(), Duration::from_secs(1), tiny).is_err());
        Ok(())
    }
}
