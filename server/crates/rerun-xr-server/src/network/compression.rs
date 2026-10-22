//! One process-wide CPU compression worker. Input, queue permits and accounting
//! outlive cancellation until a running blocking job actually exits.
use super::transport::{Admission, Lease};
use anyhow::{Context as _, Result};
use axum::body::Bytes;
use std::sync::{Arc, LazyLock};
use tokio::{
    sync::{OwnedSemaphorePermit, Semaphore},
    task::JoinHandle,
};
static CPU: LazyLock<Arc<Semaphore>> = LazyLock::new(|| Arc::new(Semaphore::new(1)));
#[derive(Clone)]
pub struct Pin {
    _queue: Arc<OwnedSemaphorePermit>,
    _blob: Option<Arc<OwnedSemaphorePermit>>,
    _memory: Option<Arc<Lease>>,
}
impl Pin {
    pub fn new(
        queue: Arc<OwnedSemaphorePermit>,
        blob: Option<Arc<OwnedSemaphorePermit>>,
        memory: Option<Arc<Lease>>,
    ) -> Self {
        Self {
            _queue: queue,
            _blob: blob,
            _memory: memory,
        }
    }
}
pub struct Prepared {
    // Field drop order is deliberate: free detached output before its allocation loan.
    pub frame: Option<Vec<u8>>,
    _pin: Pin,
}
pub struct Job(JoinHandle<Result<Prepared>>);
impl Job {
    pub fn start(frame: Bytes, pin: Pin, admission: Option<Admission>) -> Self {
        Self(tokio::spawn(async move {
            let permit = CPU.clone().acquire_owned().await?;
            // Compression is optional. A raw frame already admitted to the writer
            // remains deliverable when extra codec workspace cannot be reserved.
            let context = match admission {
                Some(admit) => match admit(
                    rerun_xr_protocol::compression::CONTEXT_BOUND + 64 * 1024,
                    false,
                ) {
                    Ok(lease) => lease,
                    Err(_) => {
                        return Ok(Prepared {
                            frame: None,
                            _pin: pin,
                        });
                    }
                },
                None => {
                    return Ok(Prepared {
                        frame: None,
                        _pin: pin,
                    });
                }
            };
            tokio::task::spawn_blocking(move || {
                let _context = (permit, context);
                #[cfg(test)]
                // Only the isolated writer fixture may consume this pause;
                // concurrent real source integration tests must never steal it.
                if frame.starts_with(b"TEST")
                    && let Some(pause) = TEST_PAUSE.lock().unwrap().take()
                {
                    pause
                        .entered
                        .store(true, std::sync::atomic::Ordering::Release);
                    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(3);
                    while !pause.release.load(std::sync::atomic::Ordering::Acquire)
                        && std::time::Instant::now() < deadline
                    {
                        std::thread::sleep(std::time::Duration::from_millis(1));
                    }
                }

                let output = rerun_xr_protocol::compression::encode(&frame)?;
                Ok(Prepared {
                    frame: output,
                    _pin: pin,
                })
            })
            .await
            .context("Compression worker stopped")?
        }))
    }
    pub async fn complete(&mut self) -> Result<Prepared> {
        (&mut self.0)
            .await
            .context("Compression preparation cancelled")?
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        self.0.abort();
    }
}

#[cfg(test)]
pub static TEST_PAUSE: std::sync::Mutex<Option<Arc<TestPause>>> = std::sync::Mutex::new(None);
#[cfg(test)]
#[derive(Default)]
pub struct TestPause {
    pub entered: std::sync::atomic::AtomicBool,
    pub release: std::sync::atomic::AtomicBool,
}
