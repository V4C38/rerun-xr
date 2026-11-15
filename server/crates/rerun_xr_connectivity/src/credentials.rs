//! Functional run/source identifiers and opaque relay/session identifiers.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::fmt;
use subtle::ConstantTimeEq;
use url::Url;

pub fn random_hex<const N: usize>() -> Result<String> {
    let mut bytes = [0u8; N];
    getrandom::fill(&mut bytes)
        .map_err(|error| anyhow::anyhow!("Secure random source failed: {error}"))?;
    Ok(hex(&bytes))
}
pub fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|value| format!("{value:02x}")).collect()
}
pub fn digest(bytes: &[u8]) -> String {
    hex(&Sha256::digest(bytes))
}
pub fn canonical_hex(value: &str, bytes: usize) -> Result<String> {
    ensure!(
        value.len() == bytes * 2 && value.bytes().all(|c| c.is_ascii_hexdigit()),
        "Invalid hexadecimal identity"
    );
    Ok(value.to_ascii_lowercase())
}
pub fn secret_matches(expected: &str, actual: &str) -> bool {
    // Fixed-size digest comparison keeps token length/content out of the loop.
    bool::from(Sha256::digest(expected.as_bytes()).ct_eq(&Sha256::digest(actual.as_bytes())))
}
#[derive(Clone)]
pub struct Token(String);
impl Token {
    pub fn new(value: String) -> Result<Self> {
        ensure!(
            (24..=256).contains(&value.len()) && value.bytes().all(|c| c.is_ascii_graphic()),
            "Token must be24..256 printable ASCII bytes"
        );
        Ok(Self(value))
    }
    pub fn expose(&self) -> &str {
        &self.0
    }
    pub fn matches(&self, actual: &str) -> bool {
        actual.len() <= 256 && secret_matches(&self.0, actual)
    }
}
impl fmt::Debug for Token {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("Token([redacted])")
    }
}
/// Functional run/source identity, never an admission credential.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PublicIdentity {
    pub server_id: String,
    pub source_id: String,
}
impl PublicIdentity {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.server_id == canonical_hex(&self.server_id, 16)?
                && self.source_id == canonical_hex(&self.source_id, 32)?,
            "Invalid run/source identity"
        );
        Ok(())
    }
}
#[derive(Debug, Clone)]
pub struct RunIdentity {
    pub identity: PublicIdentity,
}
impl RunIdentity {
    pub fn new(source_origin: &str) -> Result<Self> {
        ensure!(
            !source_origin.is_empty() && source_origin.len() <= 8192,
            "Missing source origin"
        );
        Ok(Self {
            identity: PublicIdentity {
                server_id: random_hex::<16>()?,
                source_id: digest(source_origin.as_bytes()),
            },
        })
    }
    pub fn qr(&self, host: &str, port: u16) -> Result<String> {
        let address = endpoint(host, port)?;
        let authority = &address[url::Position::BeforeHost..url::Position::AfterPort];
        Ok(format!("rerun-xr://{authority}"))
    }
}
pub fn endpoint(host: &str, port: u16) -> Result<Url> {
    ensure!(
        port != 0
            && !host.is_empty()
            && host.len() <= 253
            && !host.chars().any(|c| c.is_control() || c.is_whitespace()),
        "Invalid host/port"
    );
    let mut url = Url::parse("ws://localhost/rerun-xr")?;
    url.set_host(Some(&if host.contains(':') {
        format!("[{}]", host.trim_start_matches('[').trim_end_matches(']'))
    } else {
        host.to_string()
    }))
    .map_err(|_| anyhow::anyhow!("Invalid host"))?;
    url.set_port(Some(port))
        .map_err(|_| anyhow::anyhow!("Invalid port"))?;
    Ok(url)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn endpoint_only_qr_and_functional_identity() -> Result<()> {
        let a = RunIdentity::new("source")?;
        let b = RunIdentity::new("source")?;
        assert_ne!(a.identity.server_id, b.identity.server_id);
        assert_eq!(a.identity.source_id, b.identity.source_id);
        assert_eq!(
            a.qr("192.168.0.101", 9880)?,
            "rerun-xr://192.168.0.101:9880"
        );
        assert_eq!(endpoint("::1", 9880)?.as_str(), "ws://[::1]:9880/rerun-xr");
        Ok(())
    }
}
