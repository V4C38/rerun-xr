//! Bounded secondary camera lane. Its ticket attaches to an existing main controller.
use crate::App;
use anyhow::{Context, Result, ensure};
use axum::{
    extract::{
        State, WebSocketUpgrade,
        ws::{Message, WebSocket},
    },
    response::Response,
};
use rerun_xr_connectivity::session::SessionGate;
use serde_json::{Value, json};
use std::time::{Duration, Instant};
const MAX_HEADER: usize = 4096;
const MAX_PIXELS: usize = 4 * 1024 * 1024;
pub async fn upgrade(
    ws: WebSocketUpgrade,
    State(app): State<App>,
    gate: Option<axum::Extension<SessionGate>>,
) -> Response {
    ws.max_message_size(MAX_PIXELS + MAX_HEADER + 4)
        .max_frame_size(MAX_PIXELS + MAX_HEADER + 4)
        .on_upgrade(move |socket| async move {
            let op = run(socket, app);
            let result = if let Some(axum::Extension(gate)) = gate {
                gate.scope(op).await
            } else {
                op.await
            };
            if let Err(error) = result {
                eprintln!("Go2 camera lane ended: {error:#}");
            }
        })
}
async fn send(ws: &mut WebSocket, value: Value) -> Result<()> {
    tokio::time::timeout(
        Duration::from_secs(1),
        ws.send(Message::Text(serde_json::to_string(&value)?.into())),
    )
    .await??;
    Ok(())
}
async fn run(mut ws: WebSocket, app: App) -> Result<()> {
    let hello = tokio::select! {_=rerun_xr_connectivity::session::cancelled()=>return Ok(()),v=tokio::time::timeout(Duration::from_secs(5),ws.recv())=>v?.context("Camera hello missing")??};
    let Message::Text(text) = hello else {
        anyhow::bail!("Camera hello must be JSON")
    };
    ensure!(text.len() <= MAX_HEADER, "Camera hello oversized");
    let hello: Value = serde_json::from_str(&text)?;
    ensure!(hello["type"] == "go2_camera_hello", "Camera hello required");
    let token = hello["token"].as_str().context("Camera token missing")?;
    ensure!(
        rerun_xr_connectivity::session::authorize(token, hello.get("host_identity"), &app.token),
        "Unauthorized camera attachment"
    );
    let service = app
        .adapters
        .go2
        .as_ref()
        .context("Go2 showcase is not configured")?
        .clone();
    let attachment = service.camera_owner(
        hello["ticket"]
            .as_str()
            .context("Camera attachment ticket missing")?,
    )?;
    let owner = &attachment.state;
    rerun_xr_connectivity::session::authenticated("Go2 camera attachment")?;
    send(&mut ws,json!({"type":"go2_camera_ready","version":1,"max_header_bytes":MAX_HEADER,"max_pixels":MAX_PIXELS,"detector":service.detector_ready,"detector_status":service.detector_status()})).await?;
    let mut previous_capture = 0;
    let mut last_frame = Instant::now() - Duration::from_secs(1);
    loop {
        let frame = tokio::select! {_=rerun_xr_connectivity::session::cancelled()=>break,v=ws.recv()=>{let Some(v)=v else{break};v?}};
        match frame {
            Message::Close(_) => break,
            Message::Ping(bytes) => {
                ws.send(Message::Pong(bytes)).await?;
                continue;
            }
            Message::Binary(bytes) => {
                let parsed = parse(&bytes)?;
                let metadata = parsed.0;
                let capture = metadata["capture_id"]
                    .as_u64()
                    .context("Capture id missing")?;
                ensure!(capture > previous_capture, "Capture ids must increase");
                previous_capture = capture;
                let stamp = owner.lock().unwrap().admit_capture(&metadata);
                let started = Instant::now();
                let outcome = async {
                    let stamp = stamp?;
                    ensure!(
                        service.detector_status()["available"] == true,
                        "Detector unavailable; restarting"
                    );
                    ensure!(
                        service.capture_binding_current(stamp.0),
                        "Live source binding is not ready"
                    );
                    ensure!(
                        last_frame.elapsed() >= Duration::from_millis(180),
                        "Camera upload limited to5Hz"
                    );
                    last_frame = Instant::now();
                    let mut worker = service.detector.try_lock().context("Detector is busy")?;
                    let mut result = worker
                        .as_mut()
                        .context("Detector unavailable")?
                        .detect(metadata.clone(), parsed.1.to_vec())
                        .await?;
                    ensure!(
                        started.elapsed() <= Duration::from_millis(500)
                            && owner.lock().unwrap().capture_current(stamp)
                            && service.capture_binding_current(stamp.0),
                        "Observation expired or motion/reference changed"
                    );
                    owner
                        .lock()
                        .unwrap()
                        .qualify_observation(&mut result, stamp)?;
                    Ok::<_, anyhow::Error>(result)
                }
                .await;
                let result = match outcome {
                    Ok(mut value) => {
                        value["type"] = json!("go2_observation");
                        value["source_generation"] = metadata["session_generation"].clone();
                        value
                    }
                    Err(error) => {
                        let mut value = metadata.clone();
                        value["type"] = json!("go2_observation");
                        value["qualified"] = json!(false);
                        value["outline_eligible"] = json!(false);
                        value["reason"] = json!(error.to_string());
                        value
                    }
                };
                send(&mut ws, result).await?;
            }
            _ => anyhow::bail!("Camera lane accepts binary capture packets only"),
        }
    }
    Ok(())
}
fn parse(bytes: &[u8]) -> Result<(Value, &[u8])> {
    ensure!(
        bytes.len() >= 4 && bytes.len() <= MAX_HEADER + MAX_PIXELS + 4,
        "Invalid capture packet bound"
    );
    let n = u32::from_le_bytes(bytes[..4].try_into().unwrap()) as usize;
    ensure!(
        (1..=MAX_HEADER).contains(&n) && bytes.len() >= 4 + n,
        "Invalid camera metadata bound"
    );
    let metadata: Value = serde_json::from_slice(&bytes[4..4 + n])?;
    let pixels = &bytes[4 + n..];
    let width = metadata["width"].as_u64().context("Camera width missing")?;
    let height = metadata["height"]
        .as_u64()
        .context("Camera height missing")?;
    ensure!(
        (1..=2048).contains(&width)
            && (1..=2048).contains(&height)
            && width * height <= MAX_PIXELS as u64
            && pixels.len() as u64 == width * height,
        "Camera grayscale length/dimensions differ"
    );
    Ok((metadata, pixels))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn capture_lengths_are_exact() {
        let m = serde_json::to_vec(&json!({"width":2,"height":2})).unwrap();
        let mut bytes = (m.len() as u32).to_le_bytes().to_vec();
        bytes.extend(m);
        bytes.extend([1, 2, 3, 4]);
        assert!(parse(&bytes).is_ok());
        bytes.push(5);
        assert!(parse(&bytes).is_err());
        assert!(parse(&[1, 0, 0]).is_err());
    }
}
