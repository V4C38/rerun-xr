//! Product negotiation and canonical identity, independent of the writer harness.
use super::*;
use futures::{SinkExt, StreamExt};
use rerun_xr_protocol::{Header, compression};
use std::collections::{BTreeMap, BTreeSet};
use tokio_tungstenite::{connect_async, tungstenite::Message as PeerMessage};
#[tokio::test]
async fn zstd_product_negotiation_preserves_canonical_resources_and_minor0_legacy() -> Result<()> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::images::fixture()? {
        hub.ingest(&message)?;
    }
    let router = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: true,
        live: None,
        token: Arc::new("zstd-product-token-at-least-24-characters".into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let url = format!("ws://{}/ws", listener.local_addr()?);
    let server = tokio::spawn(async move { axum::serve(listener, router).await.unwrap() });
    let result=async {
        let mut original=BTreeMap::new();
        for (minor,offer) in [(1,false),(1,true),(0,true)] {
            let negotiated=minor==1&&offer;
            let (mut peer,_)=connect_async(&url).await?;
            let mut extensions=vec!["entity_attachments","multi_view"];if offer {extensions.push("zstd");}
            let hello=json!({"type":"hello_request","protocol":PROTOCOL,"max_minor":minor,"token":"zstd-product-token-at-least-24-characters","ts_client":0,"extensions":extensions});
            peer.send(PeerMessage::Text((hello.to_string()+"\n").into())).await?;
            let mut hello_seen=false;let scene=loop {
                let frame=tokio::time::timeout(Duration::from_secs(10),peer.next()).await?.context("Product session closed")??;
                let value:Value=serde_json::from_str(frame.to_text()?)?;
                ensure!(value["type"]!="error","{value}");
                if value["type"]=="hello" {hello_seen=true;assert_eq!(value["extensions"].as_array().unwrap().contains(&json!("zstd")),negotiated);assert_eq!(value["capabilities"]["compression"],if negotiated{json!(["zstd"])}else{json!([])});}
                if value["type"]=="scene" {break value;}
            };assert!(hello_seen);
            let ids=scene["entities"].as_array().unwrap().iter().flat_map(|entity| std::iter::once(entity).chain(entity["attachments"].as_array().into_iter().flatten())).flat_map(|part|part["blob_ids"].as_array().into_iter().flatten()).filter_map(Value::as_u64).collect::<BTreeSet<_>>();ensure!(!ids.is_empty(),"No fixture resources");
            peer.send(PeerMessage::Text((json!({"type":"blob_request","blob_ids":ids}).to_string()+"\n").into())).await?;
            let mut remaining=ids;let mut compressed=0;
            while !remaining.is_empty() {
                let frame=tokio::time::timeout(Duration::from_secs(10),peer.next()).await?.context("Resource session closed")??;
                match frame {
                    PeerMessage::Binary(bytes)=>{let wire=Header::decode_wire(&bytes)?;ensure!(negotiated||wire.flags==0,"Unnegotiated compression");if wire.flags!=0 {compressed+=1;}let canonical=compression::decode(&bytes,negotiated)?;let header=Header::decode(&canonical)?;ensure!(remaining.remove(&header.blob_id),"Unexpected duplicate resource");if minor==1 {if offer {assert_eq!(original.get(&header.blob_id),Some(&canonical.to_vec()));}else{original.insert(header.blob_id,canonical.to_vec());}}},
                    PeerMessage::Text(text)=>{let value:Value=serde_json::from_str(&text)?;ensure!(value["type"]!="error","{value}");},
                    _=>bail!("Unexpected resource frame"),
                }
            }
            if negotiated {ensure!(compressed>0,"Negotiated image resource did not compress");}else{assert_eq!(compressed,0);}
            peer.close(None).await?;
        }
        Ok(())
    }.await;
    server.abort();
    result
}
