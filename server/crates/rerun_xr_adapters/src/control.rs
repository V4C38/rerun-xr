//! Typed host-side controls. Resolve and validate source/view identity before acquiring transport.
use crate::dimos::Message;
use anyhow::{Result, ensure};
use serde::Deserialize;
#[derive(Clone, Debug, Deserialize)]
#[serde(tag = "kind", rename_all = "snake_case", deny_unknown_fields)]
pub enum Request {
    Click {
        request_id: u64,
        selection_request_id: u64,
        offer_id: u64,
    },
    Twist {
        request_id: u64,
        linear: [f64; 3],
        angular: [f64; 3],
    },
    Stop {
        request_id: u64,
    },
    Heartbeat {
        request_id: u64,
    },
}
#[derive(Clone, Debug)]
pub struct Source {
    pub frame_id: String,
    pub pos: [f64; 3],
}
pub struct Prepared {
    pub request_id: u64,
    pub kind: &'static str,
    pub message: Message,
}
impl Request {
    pub fn kind(&self) -> &'static str {
        match self {
            Self::Click { .. } => "click",
            Self::Twist { .. } => "twist",
            Self::Stop { .. } => "stop",
            Self::Heartbeat { .. } => "heartbeat",
        }
    }
    pub fn id(&self) -> u64 {
        match self {
            Self::Click { request_id, .. }
            | Self::Twist { request_id, .. }
            | Self::Stop { request_id }
            | Self::Heartbeat { request_id } => *request_id,
        }
    }
    pub fn prepare(
        self,
        timestamp_ms: u64,
        resolve: impl FnOnce(u64, u64) -> Result<Source>,
    ) -> Result<Prepared> {
        let request_id = self.id();
        ensure!(request_id != 0, "Writeback request_id must be positive");
        let (kind, message) = match self {
            Self::Click {
                selection_request_id,
                offer_id,
                ..
            } => {
                ensure!(
                    selection_request_id != 0 && offer_id != 0,
                    "Click requires a validated selection credential"
                );
                let source = resolve(selection_request_id, offer_id)?;
                // Both position and frame come from the retained validated hit, never a new client claim.
                (
                    "click",
                    Message::click(source.pos, source.frame_id, timestamp_ms)?,
                )
            }
            Self::Twist {
                linear, angular, ..
            } => ("twist", Message::twist(linear, angular)?),
            Self::Stop { .. } => ("stop", Message::Stop),
            Self::Heartbeat { .. } => ("heartbeat", Message::Heartbeat { timestamp_ms }),
        };
        Ok(Prepared {
            request_id,
            kind,
            message,
        })
    }
}
#[derive(Default)]
pub struct Sequence {
    last: u64,
}
impl Sequence {
    /// Consume IDs even when a later validation fails: a duplicate cannot repeat an action.
    pub fn admit(&mut self, request: &Request) -> Result<()> {
        let id = request.id();
        ensure!(id > self.last, "Writeback request_id must increase");
        self.last = id;
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retained_validated_hit_is_authoritative_for_position_and_frame() -> Result<()> {
        let request: Request = serde_json::from_str(
            r#"{"kind":"click","request_id":1,"selection_request_id":7,"offer_id":9}"#,
        )?;
        let prepared = request.prepare(5000, |selection, offer| {
            assert_eq!(selection, 7);
            assert_eq!(offer, 9);
            Ok(Source {
                frame_id: "/world".into(),
                pos: [1.5, 2.5, 0.0],
            })
        })?;
        assert_eq!(
            serde_json::from_str::<serde_json::Value>(&prepared.message.encode()?)?["entity_path"],
            "/world"
        );
        let request: Request = serde_json::from_str(
            r#"{"kind":"click","request_id":2,"selection_request_id":8,"offer_id":9}"#,
        )?;
        assert!(
            request
                .prepare(0, |_, _| anyhow::bail!("Selection expired or hidden"))
                .is_err()
        );
        Ok(())
    }
    #[test]
    fn exact_request_ids_no_duplicate_actions_and_strict_malformed_input() -> Result<()> {
        let mut sequence = Sequence::default();
        let stop: Request =
            serde_json::from_str(r#"{"kind":"stop","request_id":9007199254740993}"#)?;
        assert_eq!(stop.id(), 9_007_199_254_740_993);
        sequence.admit(&stop)?;
        assert!(sequence.admit(&stop).is_err());
        for raw in [
            r#"{"kind":"click","request_id":2,"selection_request_id":7,"offer_id":9,"pos":[1,2,3]}"#,
            r#"{"kind":"stop","request_id":1,"ignored":true}"#,
            r#"{"kind":"twist","request_id":1,"linear":[1,2],"angular":[0,0,0]}"#,
            r#"{"kind":"twist","request_id":1,"linear":[1e999,0,0],"angular":[0,0,0]}"#,
        ] {
            assert!(serde_json::from_str::<Request>(raw).is_err());
        }
        Ok(())
    }
}
