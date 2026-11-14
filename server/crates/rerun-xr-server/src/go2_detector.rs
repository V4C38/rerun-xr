//! Owned detector child. Camera bytes never reach dimos-ar or a public Python listener.
use anyhow::{Context, Result, bail, ensure};
use serde_json::Value;
use std::{path::Path, time::Duration};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    process::{Child, ChildStdin, ChildStdout, Command},
};

const MAX_HEADER: usize = 4096;
const MAX_PIXELS: usize = 4 * 1024 * 1024;
const WORKER: &str = include_str!("go2_detector.py");

pub struct DetectorWorker {
    child: Child,
    input: ChildStdin,
    output: ChildStdout,
    pub ready: Value,
    failed: bool,
}

impl DetectorWorker {
    pub async fn spawn(python: &Path) -> Result<Self> {
        let mut child = Command::new(python)
            .args(["-u", "-c", WORKER])
            .stdin(std::process::Stdio::piped())
            .stdout(std::process::Stdio::piped())
            .stderr(std::process::Stdio::inherit())
            .kill_on_drop(true)
            .spawn()
            .context("start Go2 detector using configured Python")?;
        let input = child.stdin.take().context("detector stdin unavailable")?;
        let output = child.stdout.take().context("detector stdout unavailable")?;
        let mut worker = Self {
            child,
            input,
            output,
            ready: Value::Null,
            failed: false,
        };
        worker.ready = tokio::time::timeout(Duration::from_secs(30), worker.read_message())
            .await
            .context("Go2 detector startup timeout")??;
        ensure!(
            worker.ready["type"] == "ready" && worker.ready["version"] == 1,
            "invalid Go2 detector readiness"
        );
        ensure!(
            worker.ready["dictionary"] == "DICT_APRILTAG_36h11"
                && worker.ready["marker_id"] == 0
                && worker.ready["size_m"].as_f64() == Some(0.056),
            "Go2 detector marker profile mismatch"
        );
        Ok(worker)
    }

    /// Reaps an exited child as well as observing failures recorded by inference.
    pub fn failed(&mut self) -> bool {
        if !self.failed {
            self.failed = match self.child.try_wait() {
                Ok(None) => false,
                Ok(Some(_)) | Err(_) => true,
            };
        }
        self.failed
    }
    #[cfg(test)]
    pub(crate) fn process_id(&self) -> Option<u32> {
        self.child.id()
    }

    pub async fn detect(&mut self, metadata: Value, grayscale: Vec<u8>) -> Result<Value> {
        ensure!(
            !self.failed(),
            "Go2 detector is unavailable after a previous worker failure"
        );
        let width = metadata["width"].as_u64().context("camera width missing")?;
        let height = metadata["height"]
            .as_u64()
            .context("camera height missing")?;
        ensure!(
            (1..=2048).contains(&width)
                && (1..=2048).contains(&height)
                && width * height <= MAX_PIXELS as u64
                && grayscale.len() as u64 == width * height,
            "invalid camera grayscale dimensions"
        );
        let header = serde_json::to_vec(&metadata)?;
        ensure!(
            header.len() <= MAX_HEADER,
            "camera metadata exceeds detector bound"
        );
        let capture_id = metadata["capture_id"]
            .as_u64()
            .context("capture_id missing")?;
        let result = tokio::time::timeout(Duration::from_millis(500), async {
            self.input.write_u32_le(header.len() as u32).await?;
            self.input.write_all(&header).await?;
            self.input.write_all(&grayscale).await?;
            self.input.flush().await?;
            let reply = self.read_message().await?;
            ensure!(
                reply["type"] == "observation" && reply["capture_id"].as_u64() == Some(capture_id),
                "detector capture correlation mismatch"
            );
            Ok::<_, anyhow::Error>(reply)
        })
        .await;
        match result {
            Ok(Ok(reply)) => Ok(reply),
            failure => {
                self.failed = true;
                // A timeout leaves an unknown pipe boundary. Retire the entire process,
                // rather than letting an old answer masquerade as the next frame.
                let _ = self.child.kill().await;
                match failure {
                    Err(_) => bail!("Go2 detector frame exceeded 500ms processing deadline"),
                    Ok(Err(error)) => Err(error.context("Go2 detector frame failed")),
                    Ok(Ok(_)) => unreachable!(),
                }
            }
        }
    }

    async fn read_message(&mut self) -> Result<Value> {
        let length = self.output.read_u32_le().await? as usize;
        ensure!(
            (1..=MAX_HEADER).contains(&length),
            "detector reply exceeds bound"
        );
        let mut bytes = vec![0; length];
        self.output.read_exact(&mut bytes).await?;
        Ok(serde_json::from_slice(&bytes)?)
    }

    pub async fn shutdown(mut self) {
        let _ = self.input.shutdown().await;
        if tokio::time::timeout(Duration::from_secs(2), self.child.wait())
            .await
            .is_err()
        {
            let _ = self.child.kill().await;
        }
    }
}
