//! Host installation diagnostics; optional decoders never prevent ordinary replay startup.
use serde_json::{Value, json};
use std::{
    io::Read,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    time::{Duration, Instant},
};
const SDK_VERSION: &str = "0.39.0";
fn executable(path: &Path) -> bool {
    if !path.is_file() {
        return false;
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        path.metadata()
            .is_ok_and(|m| m.permissions().mode() & 0o111 != 0)
    }
    #[cfg(not(unix))]
    {
        true
    }
}
fn locate(
    override_path: Option<std::ffi::OsString>,
    paths: Option<std::ffi::OsString>,
) -> Option<PathBuf> {
    if let Some(path) = override_path {
        return Some(path.into());
    }
    let paths = paths?;
    std::env::split_paths(&paths)
        .map(|p| {
            p.join(if cfg!(windows) {
                "ffmpeg.exe"
            } else {
                "ffmpeg"
            })
        })
        .find(|p| executable(p))
}
fn version_output(path: &Path, argument: &str, label: &str) -> Result<String, String> {
    if !executable(path) {
        return Err(format!("configured {label} path is not an executable file"));
    }
    let mut child = Command::new(path)
        .arg(argument)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .map_err(|e| format!("{label} could not start: {e}"))?;
    let output = child.stdout.take().ok_or("Missing FFmpeg output pipe")?;
    let (sender, receiver) = std::sync::mpsc::sync_channel(1);
    std::thread::spawn(move || {
        let mut bytes = Vec::new();
        let result = output.take(65536).read_to_end(&mut bytes);
        let _ = sender.send((result, bytes));
    });
    let deadline = Instant::now() + Duration::from_secs(2);
    let status = loop {
        match child.try_wait() {
            Ok(Some(status)) => break Ok(status),
            Ok(None) if Instant::now() < deadline => std::thread::sleep(Duration::from_millis(10)),
            Ok(None) => {
                let _ = child.kill();
                let _ = child.wait();
                break Err(format!("{label} version probe timed out"));
            }
            Err(error) => {
                let _ = child.kill();
                let _ = child.wait();
                break Err(format!("{label} probe failed: {error}"));
            }
        }
    };
    let status = status?;
    let (result, bytes) = receiver
        .recv_timeout(deadline.saturating_duration_since(Instant::now()))
        .map_err(|_| format!("{label} output did not close before the probe deadline"))?;
    result.map_err(|e| format!("{label} output failed: {e}"))?;
    if !status.success() {
        return Err(format!("{label} version probe returned {status}"));
    }
    let first = String::from_utf8_lossy(&bytes)
        .lines()
        .next()
        .unwrap_or_default()
        .chars()
        .take(1024)
        .collect::<String>();
    Ok(first)
}
fn probe(path: &Path) -> Result<String, String> {
    let first = version_output(path, "-version", "FFmpeg")?;
    if !first.starts_with("ffmpeg version ") {
        return Err("configured executable did not identify itself as FFmpeg".into());
    }
    Ok(first)
}
fn audio_probe(path: &Path) -> Result<String, String> {
    let version = version_output(path, "--version", "Audio worker")?;
    let expected = format!(
        "rerun-xr-audio-worker {} SDK {}",
        env!("CARGO_PKG_VERSION"),
        rerun_xr_audio::SDK_REV
    );
    if version != expected {
        return Err("Audio worker version/SDK does not match this host".into());
    }
    Ok(version)
}
pub fn diagnostics() -> Value {
    let worker = rerun_xr_audio::cache::worker_path();
    let audio_path = worker.as_ref().ok();
    let audio_version = audio_path.map(|p| audio_probe(p));
    let audio_available = cfg!(unix) && matches!(&audio_version, Some(Ok(_)));
    let audio_reason = if !cfg!(unix) {
        Some("Bounded Audio worker transport currently supports Unix hosts".to_owned())
    } else if let Err(error) = &worker {
        Some(error.to_string())
    } else if let Some(Err(error)) = &audio_version {
        Some(error.clone())
    } else {
        None
    };

    let override_path = std::env::var_os("RERUN_XR_FFMPEG");
    let path = locate(override_path.clone(), std::env::var_os("PATH"));
    let result = path.as_deref().map(probe);
    let available = matches!(&result, Some(Ok(_)));
    let reason = match &result {
        Some(Err(error)) => Some(error.clone()),
        None => Some("optional FFmpeg executable was not found on PATH".into()),
        _ => None,
    };
    json!({"schema":1,"server_version":env!("CARGO_PKG_VERSION"),"rerun_version":SDK_VERSION,"protocol":"rerun-xr/1","platform":{"os":std::env::consts::OS,"arch":std::env::consts::ARCH},"audio":{"required_for":"AssetAudio playback/waveform views only","available":audio_available,"path":audio_path.map(|p|p.to_string_lossy().into_owned()),"version":audio_version.as_ref().and_then(|v|v.as_ref().ok()),"reason":audio_reason,"decoder":"pinned Symphonia0.6.1 CPU worker","max_rust_heap_bytes":33554432,"setup":"Build/install both host binaries (cargo build -p rerun-xr-server --bins); installed packages include the sibling. RERUN_XR_AUDIO_WORKER may select an absolute executable path. Audio does not use FFmpeg."},"ffmpeg":{"required":false,"available":available,"path":path.as_ref().map(|p|p.to_string_lossy().into_owned()),"source":if override_path.is_some(){"RERUN_XR_FFMPEG"}else{"PATH"},"version":result.as_ref().and_then(|r|r.as_ref().ok()),"reason":reason,"used_for":"H.264/H.265/VP8/VP9 host decoding and JPEG fallback; native AV1 and ordinary non-video replay remain available","setup":"Install FFmpeg separately (macOS: brew install ffmpeg; Debian/Ubuntu: apt install ffmpeg), or set RERUN_XR_FFMPEG to its executable. No automatic download or install is performed."}})
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn explicit_override_never_silently_falls_back() {
        let configured = PathBuf::from("/definitely-missing-ffmpeg");
        assert_eq!(
            locate(
                Some(configured.clone().into_os_string()),
                std::env::var_os("PATH")
            ),
            Some(configured.clone())
        );
        assert!(probe(&configured).is_err());
    }
    #[test]
    fn absent_decoder_is_explicit_and_optional() {
        assert!(locate(None, None).is_none());
        assert!(
            locate(
                None,
                Some(std::ffi::OsString::from("/nonexistent-rerun-xr-path"))
            )
            .is_none()
        );
        let report = diagnostics();
        assert_eq!(report["ffmpeg"]["required"], false);
        assert_eq!(report["protocol"], "rerun-xr/1");
        assert_eq!(report["rerun_version"], SDK_VERSION);
    }
    #[test]
    #[cfg(unix)]
    fn audio_worker_identity_and_deadline_are_checked() {
        use std::os::unix::fs::PermissionsExt;
        let parent =
            std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT").expect("Explicit external test root");
        let root = PathBuf::from(parent).join(format!("doctor-audio-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let path = root.join("worker");
        let write = |body: &str| {
            std::fs::write(&path, format!("#!/bin/sh\n{body}\n")).unwrap();
            std::fs::set_permissions(&path, std::fs::Permissions::from_mode(0o755)).unwrap();
        };
        let expected = format!(
            "rerun-xr-audio-worker {} SDK {}",
            env!("CARGO_PKG_VERSION"),
            rerun_xr_audio::SDK_REV
        );
        write(&format!(
            "[ \"$1\" = --version ] || exit 9\necho '{expected}'"
        ));
        assert_eq!(audio_probe(&path).unwrap(), expected);
        write("echo 'rerun-xr-audio-worker wrong-version SDK wrong-pin'");
        assert!(audio_probe(&path).unwrap_err().contains("version/SDK"));
        write("exec /bin/sleep 5");
        let started = Instant::now();
        assert!(audio_probe(&path).unwrap_err().contains("timed out"));
        assert!(started.elapsed() < Duration::from_secs(4));
        std::fs::remove_dir_all(root).unwrap();
    }
}
