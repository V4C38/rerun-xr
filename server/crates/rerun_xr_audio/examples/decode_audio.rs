//! Bounded external-worker decode probe for private package/source acceptance.
use anyhow::{Context as _, Result, ensure};
use std::{io::Read as _, path::PathBuf, time::Duration};
fn main() -> Result<()> {
    let args = std::env::args().collect::<Vec<_>>();
    ensure!(
        args.len() == 4,
        "Usage: decode_audio encoded-file new-output-directory media-type"
    );
    let encoded = PathBuf::from(&args[1]);
    let mut file = std::fs::File::open(&encoded)?;
    let mut hash = blake3::Hasher::new();
    let mut buffer = [0; 65536];
    loop {
        let n = file.read(&mut buffer)?;
        if n == 0 {
            break;
        }
        hash.update(&buffer[..n]);
    }
    let helper = std::env::var_os("RERUN_XR_AUDIO_WORKER")
        .map(PathBuf::from)
        .context("Set absolute RERUN_XR_AUDIO_WORKER")?;
    let request = rerun_xr_audio::DecodeRequest {
        encoded,
        output: PathBuf::from(&args[2]),
        media_type: Some(args[3].clone()),
        source_hash: hash.finalize().to_hex().to_string(),
        max_disk_bytes: rerun_xr_audio::MAX_DISK,
    };
    let start = std::time::Instant::now();
    let mut job = rerun_xr_audio::worker::WorkerJob::start(&helper, &request)?;
    loop {
        if let Some(manifest) = job.poll()? {
            let reader = rerun_xr_audio::AudioReader::open(&request.output)?;
            ensure!(
                reader.manifest.source_frames == manifest.source_frames,
                "Manifest differs from checked cache"
            );
            println!(
                "{}",
                serde_json::json!({"manifest":manifest,"elapsed_seconds":start.elapsed().as_secs_f64(),"helper":helper})
            );
            return Ok(());
        }
        std::thread::sleep(Duration::from_millis(20));
    }
}
