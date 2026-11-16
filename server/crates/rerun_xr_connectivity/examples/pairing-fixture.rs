//! Synthetic local-only interoperability fixture. Never registers a public relay.
use anyhow::Result;
use axum::{
    Extension, Router,
    extract::{WebSocketUpgrade, ws::Message},
    response::Response,
    routing::get,
};
use rerun_xr_connectivity::{
    server::{Config, Server},
    session::{self, SessionGate},
    shutdown,
};
use serde_json::{Value, json};
async fn websocket(ws: WebSocketUpgrade, Extension(gate): Extension<SessionGate>) -> Response {
    ws.max_message_size(64*1024).max_frame_size(64*1024).on_upgrade(move |mut socket|async move{
  let operation=async{
   let first=tokio::time::timeout(session::hello_timeout(),socket.recv()).await?.ok_or_else(||anyhow::anyhow!("Closed"))??;
   let Message::Text(text)=first else{anyhow::bail!("Expected JSON")};
   let hello:Value=serde_json::from_str(&text)?;
   session::connected("Managed connection fixture")?;
   let reply=json!({"type":"hello","minor":1,"extensions":[],"host_identity":session::identity(),"time_sync":{"ts_client":hello["ts_client"],"ts_server":hello["ts_client"]}});
   socket.send(Message::Text((serde_json::to_string(&reply)?+"\n").into())).await?;
   tokio::select!{_ =session::cancelled()=>{},_ =socket.recv()=>{}}
   let _=socket.send(Message::Close(None)).await;Ok(())
  };
  let _=gate.scope(operation).await;
 })
}
#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<()> {
    let output = std::env::args()
        .nth(1)
        .ok_or_else(|| anyhow::anyhow!("Expected external fixture output path"))?;
    let server = Server::start(
        Config {
            bind: "127.0.0.1:0".parse()?,
            status_bind: "127.0.0.1:0".parse()?,
            advertise_host: Some("127.0.0.1".into()),
            name: "Synthetic connection interoperability".into(),
            source_name: Some("Synthetic session fixture".into()),
            source_origin: "synthetic:connection-interoperability".into(),
            discovery: false,
            relay: None,
        },
        |_| Router::new().route("/rerun-xr", get(websocket)),
    )
    .await?;
    std::fs::write(
        output,
        serde_json::to_vec(
            &json!({"origin":format!("http://{}/",server.address),"status":format!("http://{}/",server.status_address.unwrap()),"pin":server.gate.host().unwrap().pin()?,"synthetic":true,"pid":std::process::id()}),
        )?,
    )?;
    tokio::select! {_ =tokio::time::sleep(std::time::Duration::from_secs(180))=>{},result=shutdown::signal()=>result?}
    server.stop().await?;
    Ok(())
}
