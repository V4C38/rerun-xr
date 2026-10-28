//! PIN is a locator. Token release additionally requires trusted-host approval.
//! Both nonces are committed before revelation, binding the displayed comparison
//! to the actual TLS leaf and run/source identities (not discovery's assertion).
use crate::credentials::{
    PublicIdentity, RunCredentials, Token, canonical_hex, digest, random_hex, secret_matches,
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{
    collections::BTreeMap,
    net::IpAddr,
    time::{Duration, Instant},
};
const LIFE: Duration = Duration::from_secs(60);
const MAX_PENDING: usize = 8;
fn transcript(label: &str, identity: &PublicIdentity, fields: &[&str]) -> String {
    let mut bytes = Vec::new();
    for field in [
        "rerun-xr-pair-v1",
        label,
        &identity.server_id,
        &identity.source_id,
        &identity.certificate_sha256,
    ]
    .into_iter()
    .chain(fields.iter().copied())
    {
        bytes.extend_from_slice(&(field.len() as u32).to_le_bytes());
        bytes.extend_from_slice(field.as_bytes());
    }
    digest(&bytes)
}
pub fn client_commit(identity: &PublicIdentity, nonce: &str) -> Result<String> {
    identity.validate()?;
    let nonce = canonical_hex(nonce, 32)?;
    Ok(transcript("client-commit", identity, &[&nonce]))
}
pub fn server_commit(identity: &PublicIdentity, id: &str, nonce: &str) -> Result<String> {
    identity.validate()?;
    let nonce = canonical_hex(nonce, 32)?;
    let id = canonical_hex(id, 16)?;
    Ok(transcript("server-commit", identity, &[&id, &nonce]))
}
pub fn comparison(
    identity: &PublicIdentity,
    id: &str,
    client_nonce: &str,
    server_nonce: &str,
) -> Result<String> {
    identity.validate()?;
    let id = canonical_hex(id, 16)?;
    let client_nonce = canonical_hex(client_nonce, 32)?;
    let server_nonce = canonical_hex(server_nonce, 32)?;
    let hash = transcript("comparison", identity, &[&id, &client_nonce, &server_nonce]);
    let value = u32::from_str_radix(&hash[..8], 16)?;
    Ok(format!("{:06}", value % 1_000_000))
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Begin {
    pub pin: String,
    pub client_name: String,
    pub client_commit: String,
}
#[derive(Clone, Serialize, Deserialize)]
pub struct Challenge {
    pub id: String,
    pub identity: PublicIdentity,
    pub server_commit: String,
    pub expires_in_seconds: u32,
}
#[derive(Clone, Serialize, Deserialize)]
pub struct Revelation {
    pub id: String,
    pub server_nonce: String,
}
#[derive(Clone, Serialize)]
pub struct Pending {
    pub id: String,
    pub client_name: String,
    pub comparison: Option<String>,
    pub expires_in_seconds: u32,
}
pub enum Grant {
    Pending,
    Approved {
        identity: PublicIdentity,
        token: Token,
    },
}
struct AttemptWindow {
    start: Instant,
    count: u32,
}
impl AttemptWindow {
    fn new(now: Instant) -> Self {
        Self {
            start: now,
            count: 0,
        }
    }
    fn take(&mut self, now: Instant, limit: u32) -> bool {
        if now.saturating_duration_since(self.start) >= LIFE {
            *self = Self::new(now);
        }
        if self.count >= limit {
            return false;
        }
        self.count += 1;
        true
    }
}
struct Record {
    challenge: Challenge,
    client_name: String,
    client_commit: String,
    server_nonce: String,
    client_nonce: Option<String>,
    comparison: Option<String>,
    approved: bool,
    created: Instant,
}
pub struct Pairing {
    run: RunCredentials,
    pin: Option<String>,
    records: BTreeMap<String, Record>,
    ips: BTreeMap<IpAddr, AttemptWindow>,
    global: AttemptWindow,
}
impl Pairing {
    pub fn new(run: RunCredentials, now: Instant) -> Self {
        Self {
            run,
            pin: None,
            records: BTreeMap::new(),
            ips: BTreeMap::new(),
            global: AttemptWindow::new(now),
        }
    }
    pub fn set_pin(&mut self, pin: Option<String>) -> Result<()> {
        ensure!(
            pin.as_ref()
                .is_none_or(|pin| pin.len() == 6 && pin.bytes().all(|c| c.is_ascii_digit())),
            "Pairing PIN must have six ASCII digits"
        );
        if self.pin != pin {
            self.records.clear();
            self.pin = pin;
        }
        Ok(())
    }
    fn expire(&mut self, now: Instant) {
        self.records
            .retain(|_, record| now.saturating_duration_since(record.created) < LIFE);
        self.ips
            .retain(|_, window| now.saturating_duration_since(window.start) < LIFE);
    }
    /// Discovery supplies the address; trusted-host approval still gates every grant.
    pub fn begin_request(
        &mut self,
        ip: IpAddr,
        mut request: Begin,
        now: Instant,
    ) -> Result<Challenge> {
        request.pin = self.pin.clone().context("Pairing unavailable")?;
        self.begin(ip, request, now)
    }
    pub fn begin(&mut self, ip: IpAddr, request: Begin, now: Instant) -> Result<Challenge> {
        self.expire(now);
        ensure!(
            self.global.take(now, 30),
            "Pairing busy; retry after60seconds"
        );
        ensure!(
            self.ips.contains_key(&ip) || self.ips.len() < 128,
            "Pairing peer limit reached"
        );
        ensure!(
            self.ips
                .entry(ip)
                .or_insert_with(|| AttemptWindow::new(now))
                .take(now, 5),
            "Too many pairing attempts; retry after60seconds"
        );
        ensure!(
            self.pin
                .as_ref()
                .is_some_and(|pin| secret_matches(pin, &request.pin)),
            "PIN unavailable or incorrect"
        );
        ensure!(
            self.records.len() < MAX_PENDING,
            "Pairing is full; finish an existing request"
        );
        ensure!(
            !request.client_name.is_empty()
                && request.client_name.len() <= 64
                && !request.client_name.chars().any(char::is_control),
            "Invalid client name"
        );
        let commit = canonical_hex(&request.client_commit, 32)?;
        let id = random_hex::<16>()?;
        let nonce = random_hex::<32>()?;
        let challenge = Challenge {
            id: id.clone(),
            identity: self.run.identity.clone(),
            server_commit: server_commit(&self.run.identity, &id, &nonce)?,
            expires_in_seconds: 60,
        };
        self.records.insert(
            id,
            Record {
                challenge: challenge.clone(),
                client_name: request.client_name,
                client_commit: commit,
                server_nonce: nonce,
                client_nonce: None,
                comparison: None,
                approved: false,
                created: now,
            },
        );
        Ok(challenge)
    }
    pub fn reveal(&mut self, id: &str, nonce: &str, now: Instant) -> Result<Revelation> {
        self.expire(now);
        let record = self
            .records
            .get_mut(id)
            .context("Pairing expired or unknown")?;
        let nonce = canonical_hex(nonce, 32)?;
        ensure!(
            secret_matches(
                &record.client_commit,
                &client_commit(&record.challenge.identity, &nonce)?
            ),
            "Pairing commitment does not match TLS/source identity"
        );
        if let Some(previous) = &record.client_nonce {
            ensure!(secret_matches(previous, &nonce), "Pairing nonce changed");
        }
        record.comparison = Some(comparison(
            &record.challenge.identity,
            id,
            &nonce,
            &record.server_nonce,
        )?);
        record.client_nonce = Some(nonce);
        Ok(Revelation {
            id: id.into(),
            server_nonce: record.server_nonce.clone(),
        })
    }
    pub fn pending(&mut self, now: Instant) -> Vec<Pending> {
        self.expire(now);
        self.records
            .values()
            .map(|record| Pending {
                id: record.challenge.id.clone(),
                client_name: record.client_name.clone(),
                comparison: record.comparison.clone(),
                expires_in_seconds: LIFE
                    .saturating_sub(now.saturating_duration_since(record.created))
                    .as_secs() as u32,
            })
            .collect()
    }
    pub fn approve(&mut self, id: &str, code: &str, now: Instant) -> Result<()> {
        self.expire(now);
        let record = self
            .records
            .get_mut(id)
            .context("Pairing expired or unknown")?;
        ensure!(
            record
                .comparison
                .as_ref()
                .is_some_and(|expected| secret_matches(expected, code)),
            "Compare the codes on both devices before approval"
        );
        record.approved = true;
        Ok(())
    }
    pub fn poll(&mut self, id: &str, nonce: &str, now: Instant) -> Result<Grant> {
        self.expire(now);
        let record = self
            .records
            .get(id)
            .context("Pairing expired or already consumed")?;
        ensure!(
            record
                .client_nonce
                .as_ref()
                .is_some_and(|expected| secret_matches(expected, nonce)),
            "Pairing nonce is invalid or unrevealed"
        );
        if !record.approved {
            return Ok(Grant::Pending);
        }
        self.records.remove(id);
        Ok(Grant::Approved {
            identity: self.run.identity.clone(),
            token: self.run.token().clone(),
        })
    }
    pub fn reject(&mut self, id: &str) {
        self.records.remove(id);
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> Result<(Pairing, RunCredentials, Instant)> {
        let now = Instant::now();
        let run = RunCredentials::new("rrd:real-source", b"actual leaf", None)?;
        let mut host = Pairing::new(run.clone(), now);
        host.set_pin(Some("123456".into()))?;
        Ok((host, run, now))
    }
    fn begin(
        host: &mut Pairing,
        identity: &PublicIdentity,
        now: Instant,
    ) -> Result<(Challenge, String)> {
        let nonce = "ab".repeat(32);
        Ok((
            host.begin(
                "127.0.0.1".parse()?,
                Begin {
                    pin: "123456".into(),
                    client_name: "headset".into(),
                    client_commit: client_commit(identity, &nonce)?,
                },
                now,
            )?,
            nonce,
        ))
    }
    #[test]
    fn direct_request_requires_reveal_and_host_approval() -> Result<()> {
        let (mut host, run, now) = fixture()?;
        let nonce = "ab".repeat(32);
        let challenge = host.begin_request(
            "127.0.0.1".parse()?,
            Begin {
                pin: String::new(),
                client_name: "headset".into(),
                client_commit: client_commit(&run.identity, &nonce)?,
            },
            now,
        )?;
        assert!(host.poll(&challenge.id, &nonce, now).is_err());
        let revealed = host.reveal(&challenge.id, &nonce, now)?;
        assert!(matches!(
            host.poll(&challenge.id, &nonce, now)?,
            Grant::Pending
        ));
        let code = comparison(&run.identity, &challenge.id, &nonce, &revealed.server_nonce)?;
        host.approve(&challenge.id, &code, now)?;
        assert!(matches!(
            host.poll(&challenge.id, &nonce, now)?,
            Grant::Approved { .. }
        ));
        assert!(host.poll(&challenge.id, &nonce, now).is_err());
        Ok(())
    }
    #[test]
    fn independent_transcript_bytes_match_reference() -> Result<()> {
        let value: serde_json::Value =
            serde_json::from_str(include_str!("../tests/fixtures/pair-transcript.json"))?;
        let text = |key: &str| value[key].as_str().unwrap();
        let identity = PublicIdentity {
            server_id: text("server_id").into(),
            source_id: text("source_id").into(),
            certificate_sha256: text("certificate_sha256").into(),
        };
        assert_eq!(
            client_commit(&identity, text("client_nonce"))?,
            text("client_commit")
        );
        assert_eq!(
            server_commit(&identity, text("challenge_id"), text("server_nonce"))?,
            text("server_commit")
        );
        assert_eq!(
            comparison(
                &identity,
                text("challenge_id"),
                text("client_nonce"),
                text("server_nonce")
            )?,
            text("comparison")
        );
        Ok(())
    }
    #[test]
    fn token_stays_hidden_until_committed_identity_comparison_host_approval_and_one_use()
    -> Result<()> {
        let (mut host, run, now) = fixture()?;
        let (challenge, nonce) = begin(&mut host, &run.identity, now)?;
        assert!(host.approve(&challenge.id, "000000", now).is_err());
        assert!(host.poll(&challenge.id, &nonce, now).is_err());
        assert!(host.reveal(&challenge.id, &"cd".repeat(32), now).is_err());
        let revealed = host.reveal(&challenge.id, &nonce, now)?;
        assert_eq!(
            server_commit(&run.identity, &challenge.id, &revealed.server_nonce)?,
            challenge.server_commit
        );
        let code = comparison(&run.identity, &challenge.id, &nonce, &revealed.server_nonce)?;
        assert!(matches!(
            host.poll(&challenge.id, &nonce, now)?,
            Grant::Pending
        ));
        assert!(!serde_json::to_string(&host.pending(now))?.contains(run.token().expose()));
        host.approve(&challenge.id, &code, now)?;
        let Grant::Approved { identity, token } = host.poll(&challenge.id, &nonce, now)? else {
            panic!("approved token missing")
        };
        assert!(run.authorizes(token.expose(), &identity.server_id, &identity.source_id));
        assert!(host.poll(&challenge.id, &nonce, now).is_err());
        Ok(())
    }
    #[test]
    fn wrong_leaf_source_reveal_expiry_and_pin_rotation_never_release_token() -> Result<()> {
        let (mut host, run, now) = fixture()?;
        let mut impostor = run.identity.clone();
        impostor.certificate_sha256 = "ff".repeat(32);
        let (challenge, nonce) = begin(&mut host, &impostor, now)?;
        assert!(host.reveal(&challenge.id, &nonce, now).is_err());
        let (challenge, nonce) = begin(&mut host, &run.identity, now)?;
        host.reveal(&challenge.id, &nonce, now)?;
        assert!(host.poll(&challenge.id, &nonce, now + LIFE).is_err());
        let (challenge, nonce) = begin(&mut host, &run.identity, now + LIFE)?;
        host.set_pin(Some("654321".into()))?;
        assert!(host.reveal(&challenge.id, &nonce, now + LIFE).is_err());
        Ok(())
    }
    #[test]
    fn malformed_and_wrong_pin_attempts_share_a_bounded_rate_limit() -> Result<()> {
        let (mut host, run, now) = fixture()?;
        for _ in 0..5 {
            assert!(
                host.begin(
                    "192.168.1.2".parse()?,
                    Begin {
                        pin: "000000".into(),
                        client_name: "headset".into(),
                        client_commit: client_commit(&run.identity, &"ab".repeat(32))?
                    },
                    now
                )
                .is_err()
            );
        }
        assert!(
            host.begin(
                "192.168.1.2".parse()?,
                Begin {
                    pin: "123456".into(),
                    client_name: "headset".into(),
                    client_commit: client_commit(&run.identity, &"ab".repeat(32))?
                },
                now
            )
            .is_err()
        );
        assert!(begin(&mut host, &run.identity, now).is_ok());
        Ok(())
    }
}
