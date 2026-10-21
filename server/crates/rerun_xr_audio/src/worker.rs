//! Process boundary: capped input/output, global single admission, deadline, kill AND reap.
use crate::{AudioManifest, DecodeRequest};
use anyhow::{Context as _, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use std::{
    io::{Read, Write},
    path::Path,
    process::{Child, ChildStdout, Command, Stdio},
    sync::atomic::{AtomicBool, Ordering},
    time::{Duration, Instant},
};
pub const DEADLINE: Duration = Duration::from_secs(120);
pub const HEAP_BYTES: usize = 32 * 1024 * 1024;
pub const HOST_RESERVATION: u64 = 96 * 1024 * 1024;
#[cfg(test)]
pub(crate) static TEST_SERIAL: std::sync::Mutex<()> = std::sync::Mutex::new(());
static ACTIVE: AtomicBool = AtomicBool::new(false);
struct Permit;
impl Permit {
    fn acquire() -> Result<Self> {
        ensure!(
            ACTIVE
                .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
                .is_ok(),
            "The single audio decoder is already active"
        );
        Ok(Self)
    }
}
impl Drop for Permit {
    fn drop(&mut self) {
        ACTIVE.store(false, Ordering::Release);
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct WorkerReply {
    pub ready: Option<AudioManifest>,
    pub error: Option<String>,
}
pub fn run_stdio() -> Result<()> {
    let mut bytes = Vec::new();
    std::io::stdin().take(8193).read_to_end(&mut bytes)?;
    ensure!(bytes.len() <= 8192, "Audio request exceeds bound");
    let result = serde_json::from_slice::<DecodeRequest>(&bytes)
        .map_err(anyhow::Error::from)
        .and_then(|v| crate::decode_file(&v));
    let reply = match result {
        Ok(m) => WorkerReply {
            ready: Some(m),
            error: None,
        },
        Err(e) => WorkerReply {
            ready: None,
            error: Some(e.to_string().chars().take(1024).collect()),
        },
    };
    let json = serde_json::to_vec(&reply)?;
    ensure!(json.len() <= 16 * 1024, "Audio reply exceeds bound");
    std::io::stdout().write_all(&json)?;
    Ok(())
}
pub struct WorkerJob {
    child: Child,
    stdout: ChildStdout,
    reply: Vec<u8>,
    started: Instant,
    deadline: Duration,
    output: std::path::PathBuf,
    complete: bool,
    permit: Option<Permit>,
}
impl WorkerJob {
    pub fn start(executable: &Path, request: &DecodeRequest) -> Result<Self> {
        Self::start_with_deadline(executable, request, DEADLINE)
    }
    pub fn start_with_deadline(
        executable: &Path,
        request: &DecodeRequest,
        deadline: Duration,
    ) -> Result<Self> {
        request.validate()?;
        ensure!(
            !deadline.is_zero() && deadline <= DEADLINE,
            "Invalid audio deadline"
        );
        let bytes = serde_json::to_vec(request)?;
        ensure!(bytes.len() <= 8192, "Audio request exceeds bound");
        let permit = Permit::acquire()?;
        let mut child = Command::new(executable)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .context(
                "Audio worker unavailable; install the sibling rerun-xr-audio-worker binary",
            )?;
        if let Err(e) = child.stdin.take().unwrap().write_all(&bytes) {
            let _ = child.kill();
            let _ = child.wait();
            return Err(e.into());
        }
        let stdout = child.stdout.take().unwrap();
        if let Err(e) = set_nonblocking(&stdout) {
            let _ = child.kill();
            let _ = child.wait();
            return Err(e);
        }
        Ok(Self {
            child,
            stdout,
            reply: Vec::new(),
            started: Instant::now(),
            deadline,
            output: request.output.clone(),
            complete: false,
            permit: Some(permit),
        })
    }
    pub fn pid(&self) -> u32 {
        self.child.id()
    }
    pub fn poll(&mut self) -> Result<Option<AudioManifest>> {
        let result = self.poll_inner();
        if result.is_err() {
            self.cancel();
        }
        result
    }
    fn poll_inner(&mut self) -> Result<Option<AudioManifest>> {
        ensure!(!self.complete, "Audio worker already completed");
        ensure!(
            self.started.elapsed() <= self.deadline,
            "Audio decoder exceeded its deadline"
        );
        let mut block = [0; 1024];
        loop {
            match self.stdout.read(&mut block) {
                Ok(0) => break,
                Ok(n) => {
                    ensure!(
                        self.reply.len() + n <= 16 * 1024,
                        "Audio worker exceeded output bound"
                    );
                    self.reply.extend_from_slice(&block[..n]);
                }
                Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => break,
                Err(e) => return Err(e.into()),
            }
        }
        let Some(status) = self.child.try_wait()? else {
            return Ok(None);
        };
        ensure!(
            status.success(),
            "Audio worker failed or exceeded memory bounds ({status})"
        );
        // Read any final pipe bytes after observing process exit, without blocking on inherited pipes.
        loop {
            match self.stdout.read(&mut block) {
                Ok(0) => break,
                Ok(n) => {
                    ensure!(
                        self.reply.len() + n <= 16 * 1024,
                        "Audio worker exceeded output bound"
                    );
                    self.reply.extend_from_slice(&block[..n]);
                }
                Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => break,
                Err(e) => return Err(e.into()),
            }
        }
        let reply: WorkerReply = serde_json::from_slice(&self.reply)?;
        match (reply.ready, reply.error) {
            (Some(m), None) => {
                self.complete = true;
                self.permit.take();
                Ok(Some(m))
            }
            (None, Some(e)) => bail!("Audio decode: {e}"),
            _ => bail!("Invalid audio worker reply"),
        }
    }
    pub fn cancel(&mut self) {
        if !self.complete {
            let _ = self.child.kill();
            let _ = self.child.wait();
            let _ = std::fs::remove_dir_all(&self.output);
            self.complete = true;
            self.permit.take();
        }
    }
}
impl Drop for WorkerJob {
    fn drop(&mut self) {
        self.cancel();
    }
}
#[cfg(unix)]
fn set_nonblocking(stdout: &ChildStdout) -> Result<()> {
    use std::os::fd::AsRawFd;
    let fd = stdout.as_raw_fd();
    // ChildStdout owns the valid descriptor; no ownership is transferred by fcntl.
    let flags = unsafe { libc::fcntl(fd, libc::F_GETFL) };
    ensure!(flags >= 0, "Cannot read audio pipe flags");
    ensure!(
        unsafe { libc::fcntl(fd, libc::F_SETFL, flags | libc::O_NONBLOCK) } >= 0,
        "Cannot make audio pipe nonblocking"
    );
    Ok(())
}
#[cfg(not(unix))]
fn set_nonblocking(_: &ChildStdout) -> Result<()> {
    bail!("Audio helper pipes are currently supported on Unix hosts only")
}
#[cfg(all(test, unix))]
mod tests {
    use super::*;
    #[test]
    fn subprocess_deadline_cancel_and_global_admission_reap() -> Result<()> {
        use std::os::unix::fs::PermissionsExt;
        let _serial = TEST_SERIAL.lock().unwrap();
        let d = tempfile::tempdir()?;
        let source = d.path().join("source");
        std::fs::write(&source, [1, 2, 3])?;
        let helper = d.path().join("helper");
        std::fs::write(&helper, "#!/bin/sh\nexec /bin/sleep 20\n")?;
        std::fs::set_permissions(&helper, std::fs::Permissions::from_mode(0o755))?;
        let request = DecodeRequest {
            encoded: source,
            output: d.path().join("out"),
            source_hash: "a".repeat(64),
            media_type: None,
            max_disk_bytes: crate::MAX_DISK,
        };
        let mut job = WorkerJob::start_with_deadline(&helper, &request, Duration::from_millis(40))?;
        let pid = job.pid();
        assert!(WorkerJob::start(&helper, &request).is_err());
        std::thread::sleep(Duration::from_millis(60));
        assert!(job.poll().is_err());
        assert_eq!(unsafe { libc::kill(pid as i32, 0) }, -1);
        let job = WorkerJob::start(&helper, &request)?;
        let pid = job.pid();
        drop(job);
        assert_eq!(unsafe { libc::kill(pid as i32, 0) }, -1);
        Ok(())
    }
}
