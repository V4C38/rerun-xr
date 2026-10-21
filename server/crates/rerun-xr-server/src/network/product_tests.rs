//! Ordinary product upgrade/session path, independent from the transport harness.
use crate::*;
use futures::{SinkExt, StreamExt};
use tokio_tungstenite::{connect_async, tungstenite::Message as M};
type Peer =
    tokio_tungstenite::WebSocketStream<tokio_tungstenite::MaybeTlsStream<tokio::net::TcpStream>>;
struct Reader {
    pending: HashMap<u32, (u64, Vec<u8>, usize)>,
}
impl Reader {
    async fn frame(&mut self, peer: &mut Peer) -> Result<(bool, Vec<u8>)> {
        loop {
            let frame = tokio::time::timeout(Duration::from_secs(10), peer.next())
                .await?
                .context("Missing network reply")??;
            match frame {
                M::Text(text) => return Ok((true, text.as_bytes().to_vec())),
                M::Binary(bytes) => {
                    if !bytes.starts_with(b"NSEG") {
                        return Ok((false, bytes.to_vec()));
                    }
                    ensure!(
                        bytes.len() <= 16384 && bytes.len() >= 33,
                        "Bad segment size"
                    );
                    let id = u64::from_le_bytes(bytes[8..16].try_into()?);
                    let kind = u32::from_le_bytes(bytes[16..20].try_into()?);
                    let total = u32::from_le_bytes(bytes[24..28].try_into()?) as usize;
                    let offset = u32::from_le_bytes(bytes[28..32].try_into()?) as usize;
                    ensure!(
                        kind <= 1 && total <= 64 * 1024 * 1024 + 24,
                        "Bad segment bounds"
                    );
                    let entry = self
                        .pending
                        .entry(kind)
                        .or_insert_with(|| (id, vec![0; total], 0));
                    ensure!(
                        entry.0 == id
                            && entry.1.len() == total
                            && entry.2 == offset
                            && offset + bytes.len() - 32 <= total,
                        "Segment sequence mismatch"
                    );
                    entry.1[offset..offset + bytes.len() - 32].copy_from_slice(&bytes[32..]);
                    entry.2 += bytes.len() - 32;
                    if entry.2 == total {
                        let (_, body, _) = self.pending.remove(&kind).unwrap();
                        return Ok((kind == 1, body));
                    }
                }
                _ => bail!("Unexpected peer frame"),
            }
        }
    }
    async fn control(&mut self, peer: &mut Peer, kind: &str) -> Result<Value> {
        for _ in 0..64 {
            let (text, body) = self.frame(peer).await?;
            ensure!(text, "Unexpected binary before requested control");
            let value: Value = serde_json::from_slice(&body)?;
            if value["type"] == kind {
                return Ok(value);
            }
            ensure!(value["type"] != "error", "Server error: {value}");
        }
        bail!("Missing control {kind}")
    }
}
async fn command(peer: &mut Peer, value: Value) -> Result<()> {
    peer.send(M::Text((serde_json::to_string(&value)? + "\n").into()))
        .await?;
    Ok(())
}
#[tokio::test]
async fn negotiated_default_original_ids_failed_cap_and_explicit_uncapped_profile() -> Result<()> {
    let mut hub = StoreHub::default();
    for message in rerun_xr_ingest::deterministic_fixture()? {
        hub.ingest(&message)?;
    }
    let app = Router::new().route("/ws", get(upgrade)).with_state(App {
        adapters: Default::default(),
        geo_tiles: None,
        paged: None,
        hub: Arc::new(Mutex::new(hub)),
        auto_layout: false,
        live: None,
        token: Arc::new("network-test-token-at-least24characters".into()),
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let address = listener.local_addr()?;
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    let result=async {
  let(mut peer,_)=connect_async(format!("ws://{address}/ws")).await?;let mut reader=Reader{pending:HashMap::new()};
  command(&mut peer,json!({"type":"hello_request","protocol":PROTOCOL,"max_minor":1,"token":"network-test-token-at-least24characters","ts_client":1,"extensions":["network_budget"]})).await?;
  let hello=reader.control(&mut peer,"hello").await?;ensure!(hello["extensions"].as_array().unwrap().contains(&json!("network_budget")),"Network extension missing");
  let scene=reader.control(&mut peer,"scene").await?;assert_eq!(scene["network_budget"]["max_bitrate_mbps"],120.);
  let resource=scene["entities"].as_array().unwrap().iter().flat_map(|entity|entity["blob_ids"].as_array().into_iter().flatten()).find_map(Value::as_u64).context("Fixture has no resource")?;
  let status=reader.control(&mut peer,"network_status").await?;ensure!(status["wire_bytes"].as_u64().unwrap()>0,"Actual framed-byte counter missing");
  command(&mut peer,json!({"type":"budget_request","budgets":{"max_bitrate_mbps":0}})).await?;let failure=reader.control(&mut peer,"error").await?;assert_eq!(failure["code"],"request_failed");
  command(&mut peer,json!({"type":"blob_request","blob_ids":[resource]})).await?;let(text,frame)=reader.frame(&mut peer).await?;ensure!(!text,"Failed cap invalidated original resource");let h=Header::decode(&frame)?;assert_eq!(h.blob_id,resource);assert_eq!(rerun_xr_protocol::blob_id(h.fourcc,&frame[24..]),resource);
  command(&mut peer,json!({"type":"network_budget_request","request_id":2,"max_bitrate_mbps":null})).await?;let uncapped=reader.control(&mut peer,"scene").await?;assert_eq!(uncapped["network_budget"]["enabled"],false);assert_eq!(uncapped["entities"],scene["entities"]);assert_eq!(uncapped["network_budget"]["request_id"],2);
  let accepted=reader.control(&mut peer,"network_status").await?;assert_eq!(accepted["budget"]["request_id"],2);
  command(&mut peer,json!({"type":"network_budget_request","request_id":3,"max_bitrate_mbps":0})).await?;let rejected=reader.control(&mut peer,"error").await?;assert_eq!(rejected["code"],"network_budget_failed");assert_eq!(rejected["request_id"],3);
  command(&mut peer,json!({"type":"network_budget_request","request_id":4,"max_bitrate_mbps":120})).await?;let restored=reader.control(&mut peer,"scene").await?;assert_eq!(restored["network_budget"]["max_bitrate_mbps"],120.);assert_eq!(restored["network_budget"]["request_id"],4);
  peer.close(None).await?;Ok::<(),anyhow::Error>(())
 }.await;
    task.abort();
    result
}

#[test]
fn network_request_requires_explicit_limit_and_rejects_unknown_keys() {
    assert!(serde_json::from_value::<network::BudgetRequest>(json!({"request_id":1})).is_err());
    assert!(
        serde_json::from_value::<network::BudgetRequest>(
            json!({"request_id":1,"max_bitrate_mbps":120,"ignored":1})
        )
        .is_err()
    );
    assert!(
        serde_json::from_value::<network::BudgetRequest>(
            json!({"request_id":1,"max_bitrate_mbps":null})
        )
        .is_ok()
    );
}

#[test]
fn metadata_is_bounded_before_adaptation_clones() {
    let small = json!({"params":{"entity_path":"/real/source","sample_time":17},"blob_ids":[1,2]});
    assert!(super::metadata_charge(&small, 0).unwrap() > serde_json::to_vec(&small).unwrap().len());
    let mut nested = Value::Null;
    for _ in 0..65 {
        nested = Value::Array(vec![nested]);
    }
    assert!(super::metadata_charge(&nested, 0).is_err());
}
