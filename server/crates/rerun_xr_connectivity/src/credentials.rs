//! Per-run credentials. Discovery serializes only PublicIdentity, never Token.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{collections::BTreeMap, fmt};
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
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PublicIdentity {
    pub server_id: String,
    pub source_id: String,
    pub certificate_sha256: String,
}
impl PublicIdentity {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.server_id == canonical_hex(&self.server_id, 16)?
                && self.source_id == canonical_hex(&self.source_id, 32)?
                && self.certificate_sha256 == canonical_hex(&self.certificate_sha256, 32)?,
            "Noncanonical host identity"
        );
        Ok(())
    }
}
#[derive(Debug, Clone)]
pub struct RunCredentials {
    pub identity: PublicIdentity,
    token: Token,
}
impl RunCredentials {
    pub fn new(
        source_origin: &str,
        certificate_der: &[u8],
        override_token: Option<String>,
    ) -> Result<Self> {
        ensure!(
            !source_origin.is_empty() && source_origin.len() <= 8192 && !certificate_der.is_empty(),
            "Missing source/certificate binding"
        );
        Ok(Self {
            identity: PublicIdentity {
                server_id: random_hex::<16>()?,
                source_id: digest(source_origin.as_bytes()),
                certificate_sha256: digest(certificate_der),
            },
            token: Token::new(override_token.unwrap_or(random_hex::<32>()?))?,
        })
    }
    pub fn token(&self) -> &Token {
        &self.token
    }
    pub fn authorizes(&self, token: &str, server: &str, source: &str) -> bool {
        self.token.matches(token)
            && secret_matches(&self.identity.server_id, server)
            && secret_matches(&self.identity.source_id, source)
    }
    pub fn qr(&self, host: &str, port: u16) -> Result<String> {
        let address = endpoint(host, port)?;
        let authority = &address[url::Position::BeforeHost..url::Position::AfterHost];
        let mut url = Url::parse(&format!("rerun-xr://{authority}:{port}"))?;
        url.query_pairs_mut()
            .append_pair("token", self.token.expose())
            .append_pair("fp", &self.identity.certificate_sha256)
            .append_pair("server", &self.identity.server_id)
            .append_pair("source", &self.identity.source_id);
        ensure!(url.as_str().len() <= 2048, "Connect URI exceeds QR bound");
        Ok(url.into())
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
    let mut url = Url::parse("wss://localhost/rerun-xr")?;
    if let Ok(ip) = host
        .trim_start_matches('[')
        .trim_end_matches(']')
        .parse::<std::net::IpAddr>()
    {
        ensure!(
            !ip.is_unspecified() && !ip.is_multicast(),
            "Invalid host address"
        );
        url.set_ip_host(ip)
            .map_err(|_| anyhow::anyhow!("Invalid host address"))?;
    } else {
        url.set_host(Some(host)).context("Invalid host name")?;
    }
    url.set_port(Some(port))
        .map_err(|_| anyhow::anyhow!("Invalid port"))?;
    ensure!(
        url.username().is_empty() && url.password().is_none() && url.fragment().is_none(),
        "Invalid endpoint authority"
    );
    Ok(url)
}
#[derive(Debug, Clone)]
pub struct ConnectionDescriptor {
    pub endpoint: Url,
    pub identity: PublicIdentity,
    pub token: Token,
}
impl ConnectionDescriptor {
    pub fn parse(value: &str) -> Result<Self> {
        ensure!(
            value.len() <= 2048 && !value.chars().any(char::is_control),
            "Invalid connect URI length/control byte"
        );
        let mut url = Url::parse(value)?;
        ensure!(
            url.scheme() == "rerun-xr"
                && url.username().is_empty()
                && url.password().is_none()
                && url.fragment().is_none()
                && matches!(url.path(), "" | "/"),
            "Expected trusted rerun-xr URI"
        );
        let mut fields = BTreeMap::new();
        for (key, value) in url.query_pairs() {
            ensure!(
                matches!(key.as_ref(), "token" | "fp" | "server" | "source")
                    && fields
                        .insert(key.into_owned(), value.into_owned())
                        .is_none(),
                "Unknown or duplicate connect field"
            );
        }
        ensure!(
            fields.len() == 4 && url.host_str().is_some() && url.port().is_some_and(|p| p != 0),
            "Incomplete connect URI"
        );
        let identity = PublicIdentity {
            server_id: canonical_hex(&fields["server"], 16)?,
            source_id: canonical_hex(&fields["source"], 32)?,
            certificate_sha256: canonical_hex(&fields["fp"], 32)?,
        };
        let token = Token::new(fields.remove("token").unwrap())?;
        // Rebuild the URL instead of carrying token query parameters to HTTP.
        let address = endpoint(url.host_str().unwrap(), url.port().unwrap())?;
        url.set_query(None);
        Ok(Self {
            endpoint: address,
            identity,
            token,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn source_run_and_leaf_identity_bind_authentication_and_qr() -> Result<()> {
        let first = RunCredentials::new("file:/recordings/real.rrd", b"leaf DER", None)?;
        let second = RunCredentials::new("file:/recordings/other.rrd", b"leaf DER", None)?;
        assert!(!first.authorizes(
            second.token.expose(),
            &first.identity.server_id,
            &first.identity.source_id
        ));
        assert!(!first.authorizes(
            first.token.expose(),
            &second.identity.server_id,
            &first.identity.source_id
        ));
        assert!(!first.authorizes(
            first.token.expose(),
            &first.identity.server_id,
            &second.identity.source_id
        ));
        let parsed = ConnectionDescriptor::parse(&first.qr("192.168.1.2", 9880)?)?;
        assert_eq!(parsed.identity, first.identity);
        assert!(first.token.matches(parsed.token.expose()));
        assert_eq!(parsed.endpoint.as_str(), "wss://192.168.1.2:9880/rerun-xr");
        let ipv6 = ConnectionDescriptor::parse(&first.qr("::1", 9880)?)?;
        assert_eq!(ipv6.endpoint.as_str(), "wss://[::1]:9880/rerun-xr");
        assert!(!format!("{first:?}").contains(first.token.expose()));
        assert!(!serde_json::to_string(&first.identity)?.contains(first.token.expose()));
        Ok(())
    }
    #[test]
    fn malformed_or_ambiguous_uris_fail_closed() -> Result<()> {
        let run = RunCredentials::new("live:localhost", b"certificate", None)?;
        let valid = run.qr("127.0.0.1", 9880)?;
        for value in [
            format!("{valid}&token=another-token-with-24-bytes"),
            format!("{valid}&ignored=1"),
            valid.replace("fp=", "fp=xyz"),
            valid.replace("rerun-xr://", "ws://"),
            valid.replace("127.0.0.1", "user@127.0.0.1"),
            format!("{valid}#fragment"),
            valid.replace("?token=", "/unrelated?token="),
        ] {
            assert!(
                ConnectionDescriptor::parse(&value).is_err(),
                "Malformed connect code was accepted"
            );
        }
        assert!(Token::new("has\ncontrol-token-with-enough-bytes".into()).is_err());
        Ok(())
    }
}
