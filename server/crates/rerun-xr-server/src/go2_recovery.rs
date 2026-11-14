//! Detector process supervision is independent of camera requests and robot control.
use crate::go2_detector::DetectorWorker;
use serde_json::{Value, json};
use std::{
    path::PathBuf,
    sync::{Arc, Weak},
    time::Duration,
};
use tokio::sync::{Mutex, watch};
use tokio_util::sync::CancellationToken;

pub fn start(
    python: PathBuf,
    workers: Weak<Mutex<Option<DetectorWorker>>>,
    status: watch::Sender<Value>,
    cancelled: CancellationToken,
    retired: Arc<dyn Fn() + Send + Sync>,
) -> tokio::task::JoinHandle<()> {
    let expected_profile = status
        .borrow()
        .get("profile")
        .cloned()
        .unwrap_or(Value::Null);
    tokio::spawn(async move {
        let mut generation = 1u64;
        let mut attempt = 0u64;
        let mut recovering = false;
        loop {
            tokio::select! {biased;_=cancelled.cancelled()=>return,_=tokio::time::sleep(Duration::from_millis(100))=>{}}
            let Some(slot) = workers.upgrade() else {
                return;
            };
            let failed = match slot.try_lock() {
                Ok(mut worker) => {
                    if worker.as_mut().is_some_and(DetectorWorker::failed) {
                        worker.take()
                    } else {
                        None
                    }
                }
                Err(_) => continue,
            };
            let empty = match slot.try_lock() {
                Ok(worker) => worker.is_none(),
                Err(_) => false,
            };
            drop(slot);
            if let Some(worker) = failed {
                generation = generation.saturating_add(1);
                attempt = 0;
                recovering = true;
                status.send_replace(json!({"available":false,"generation":generation,"restarting":true,"reason":"Detector worker exited or failed; restarting","attempt":0}));
                retired();
                tokio::select! {biased;_=cancelled.cancelled()=>return,_=worker.shutdown()=>{}}
            }
            if !empty && !recovering {
                continue;
            }
            // Neither this sleep nor the potentially 30s import probe holds the slot or Service alive.
            attempt = attempt.saturating_add(1);
            let backoff = Duration::from_secs(attempt.min(5));
            tokio::select! {biased;_=cancelled.cancelled()=>return,_=tokio::time::sleep(backoff)=>{}}
            if workers.strong_count() == 0 {
                return;
            }
            let replacement = tokio::select! {biased;_=cancelled.cancelled()=>return,result=DetectorWorker::spawn(&python)=>result};
            let replacement = match replacement {
                Ok(worker)
                    if !expected_profile.is_null()
                        && worker.ready["profile_hash"] != expected_profile["profile_hash"] =>
                {
                    worker.shutdown().await;
                    Err(anyhow::anyhow!(
                        "Detector profile changed during restart; restore the configured Go2 profile"
                    ))
                }
                other => other,
            };
            match replacement {
                Ok(worker) => {
                    let Some(slot) = workers.upgrade() else {
                        worker.shutdown().await;
                        return;
                    };
                    let profile = worker.ready.clone();
                    let mut destination = tokio::select! {biased;_=cancelled.cancelled()=>{worker.shutdown().await;return},value=slot.lock()=>value};
                    if cancelled.is_cancelled() {
                        drop(destination);
                        drop(slot);
                        worker.shutdown().await;
                        return;
                    }
                    *destination = Some(worker);
                    drop(destination);
                    drop(slot);
                    status.send_replace(json!({"available":true,"generation":generation,"restarting":false,"reason":null,"attempt":attempt,"profile":profile}));
                    recovering = false;
                    attempt = 0;
                }
                Err(error) => {
                    recovering = true;
                    status.send_replace(json!({"available":false,"generation":generation,"restarting":true,"reason":format!("Detector restart failed: {error:#}"),"attempt":attempt}));
                }
            }
        }
    })
}

#[cfg(all(test, unix))]
mod tests {
    use super::*;
    use anyhow::{Context, Result, ensure};
    use std::{
        os::unix::fs::PermissionsExt,
        sync::atomic::{AtomicUsize, Ordering},
        time::Instant,
    };
    const FIXTURE: &str = r#"import json,struct,sys,time
mode=open(sys.argv[1]).read().strip()
def send(value):
 data=json.dumps(value).encode();sys.stdout.buffer.write(struct.pack('<I',len(data))+data);sys.stdout.buffer.flush()
send({'type':'ready','version':1,'dictionary':'DICT_APRILTAG_36h11','marker_id':0,'size_m':0.056,'profile_hash':'lifecycle-fixture'})
if mode=='eof':sys.exit(0)
while True:
 prefix=sys.stdin.buffer.read(4)
 if len(prefix)!=4:break
 n=struct.unpack('<I',prefix)[0];header=json.loads(sys.stdin.buffer.read(n));sys.stdin.buffer.read(header['width']*header['height'])
 if mode=='hang':time.sleep(30)
 send({'type':'observation','capture_id':header['capture_id'],'qualified':False,'reason':'lifecycle-fixture'})
"#;
    fn fixture(mode: &str) -> Result<(tempfile::TempDir, PathBuf, PathBuf)> {
        let root = std::env::var_os("RERUN_XR_PACKAGE_TEST_ROOT")
            .context("Set external RERUN_XR_PACKAGE_TEST_ROOT")?;
        std::fs::create_dir_all(&root)?;
        let dir = tempfile::Builder::new()
            .prefix("go2-detector-recovery-")
            .tempdir_in(root)?;
        let script = dir.path().join("fixture.py");
        let state = dir.path().join("mode");
        let python = dir.path().join("python-fixture");
        std::fs::write(&script, FIXTURE)?;
        std::fs::write(&state, mode)?;
        // A real executable protocol peer; it ignores the production -c script argument.
        std::fs::write(
            &python,
            format!(
                "#!/bin/sh\nexec /usr/bin/python3 -u '{}' '{}'\n",
                script.display(),
                state.display()
            ),
        )?;
        std::fs::set_permissions(&python, std::fs::Permissions::from_mode(0o755))?;
        Ok((dir, python, state))
    }
    async fn case(mode: &str) -> Result<()> {
        let (_dir, python, state) = fixture(mode)?;
        let worker = DetectorWorker::spawn(&python).await?;
        let old_pid = worker.process_id().context("Fixture pid missing")?;
        let slot = Arc::new(Mutex::new(Some(worker)));
        let (tx, mut status) = watch::channel(json!({"available":true,"generation":1}));
        let cancel = CancellationToken::new();
        let retired = Arc::new(AtomicUsize::new(0));
        let calls = retired.clone();
        let task = start(
            python.clone(),
            Arc::downgrade(&slot),
            tx,
            cancel.clone(),
            Arc::new(move || {
                calls.fetch_add(1, Ordering::SeqCst);
            }),
        );
        if mode == "hang" {
            let started = Instant::now();
            let mut worker = slot.lock().await;
            let error = worker
                .as_mut()
                .unwrap()
                .detect(json!({"capture_id":1,"width":1,"height":1}), vec![0])
                .await
                .unwrap_err();
            ensure!(
                error.to_string().contains("500ms") && started.elapsed() < Duration::from_secs(2),
                "Inference did not enforce bounded timeout"
            );
        }
        std::fs::write(&state, "healthy")?;
        tokio::time::timeout(Duration::from_secs(6), async {
            loop {
                let value = status.borrow_and_update().clone();
                if value["available"] == true && value["generation"] == 2 {
                    break;
                }
                if value["available"] == false {
                    let guard = tokio::time::timeout(Duration::from_millis(50), slot.lock())
                        .await
                        .expect("Recovery held the camera slot during startup/backoff");
                    drop(guard);
                }
                status.changed().await.unwrap();
            }
        })
        .await
        .context("Failed worker did not recover")?;
        ensure!(
            retired.load(Ordering::SeqCst) == 1,
            "Failure should invalidate observations once"
        );
        {
            let mut lock = slot.lock().await;
            let worker = lock.as_mut().context("Recovered worker missing")?;
            ensure!(
                worker.process_id() != Some(old_pid),
                "Recovery reused failed child"
            );
            let reply = worker
                .detect(json!({"capture_id":101,"width":1,"height":1}), vec![0])
                .await?;
            ensure!(
                reply["capture_id"] == 101 && !worker.failed(),
                "Replacement failed correlated inference"
            );
        }
        ensure!(
            !std::process::Command::new("/bin/kill")
                .args(["-0", &old_pid.to_string()])
                .stdout(std::process::Stdio::null())
                .stderr(std::process::Stdio::null())
                .status()?
                .success(),
            "Failed detector process remains alive"
        );
        cancel.cancel();
        tokio::time::timeout(Duration::from_secs(2), task).await??;
        let generation = status.borrow().clone();
        if let Some(worker) = slot.lock().await.take() {
            worker.shutdown().await;
        }
        tokio::time::sleep(Duration::from_millis(150)).await;
        ensure!(
            *status.borrow() == generation,
            "Cancelled supervisor restarted a worker"
        );
        Ok(())
    }
    #[tokio::test]
    async fn real_eof_child_is_reaped_and_healthy_worker_replaces_it() -> Result<()> {
        case("eof").await
    }
    #[tokio::test]
    async fn real_hung_child_times_out_then_healthy_worker_replaces_it() -> Result<()> {
        case("hang").await
    }
    #[tokio::test]
    async fn owner_loss_does_not_keep_an_idle_supervisor_alive() -> Result<()> {
        let slot = Arc::new(Mutex::new(None));
        let (tx, _) = watch::channel(Value::Null);
        let cancel = CancellationToken::new();
        let task = start(
            PathBuf::from("/not-launched"),
            Arc::downgrade(&slot),
            tx,
            cancel,
            Arc::new(|| {}),
        );
        drop(slot);
        tokio::time::timeout(Duration::from_millis(500), task).await??;
        Ok(())
    }
    #[tokio::test]
    async fn cancellation_during_backoff_prevents_replacement_with_live_owner() -> Result<()> {
        let (_dir, python, state) = fixture("eof")?;
        let worker = DetectorWorker::spawn(&python).await?;
        let slot = Arc::new(Mutex::new(Some(worker)));
        let (tx, mut status) = watch::channel(json!({"available":true,"generation":1}));
        let cancel = CancellationToken::new();
        let task = start(
            python,
            Arc::downgrade(&slot),
            tx,
            cancel.clone(),
            Arc::new(|| {}),
        );
        tokio::time::timeout(Duration::from_secs(2), async {
            loop {
                if status.borrow_and_update()["available"] == false {
                    break;
                }
                status.changed().await.unwrap();
            }
        })
        .await?;
        std::fs::write(state, "healthy")?;
        cancel.cancel();
        tokio::time::timeout(Duration::from_secs(2), task).await??;
        tokio::time::sleep(Duration::from_millis(1200)).await;
        ensure!(
            slot.lock().await.is_none(),
            "Recovery spawned after cancellation"
        );
        Ok(())
    }
}
