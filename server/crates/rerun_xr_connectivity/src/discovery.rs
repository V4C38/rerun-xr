//! Multicast is a locator. Neither the bearer credential nor PIN is advertised.
use crate::credentials::PublicIdentity;
use anyhow::{Result, ensure};
use mdns_sd::{ServiceDaemon, ServiceInfo};
use std::{collections::HashMap, net::IpAddr};
pub const SERVICE: &str = "_rerun-xr._tcp.local.";
pub struct Advertisement {
    daemon: ServiceDaemon,
    fullname: String,
}
impl Advertisement {
    pub fn metadata(
        identity: &PublicIdentity,
        name: &str,
        port: u16,
        addresses: &[IpAddr],
    ) -> Result<ServiceInfo> {
        identity.validate()?;
        ensure!(
            port != 0
                && !name.is_empty()
                && name.len() <= 96
                && !name.chars().any(char::is_control)
                && addresses.len() <= 16,
            "Invalid discovery metadata"
        );
        ensure!(
            addresses
                .iter()
                .all(|ip| !ip.is_unspecified() && !ip.is_multicast()),
            "Invalid advertised interface address"
        );
        let properties = HashMap::from([
            ("protocol".into(), "rerun-xr/1".into()),
            ("server".into(), identity.server_id.clone()),
            ("source".into(), identity.source_id.clone()),
            ("fp".into(), identity.certificate_sha256.clone()),
            ("tls".into(), "1".into()),
            ("path".into(), "/rerun-xr".into()),
            ("name".into(), name.into()),
        ]);
        let host = format!("rerun-xr-{}.local.", &identity.server_id[..16]);
        let instance = format!("RerunXR-{}", &identity.server_id[..16]);
        let info = ServiceInfo::new(SERVICE, &instance, &host, addresses, port, properties)?;
        Ok(if addresses.is_empty() {
            info.enable_addr_auto()
        } else {
            info
        })
    }
    pub fn publish(
        identity: &PublicIdentity,
        name: &str,
        port: u16,
        addresses: &[IpAddr],
    ) -> Result<Self> {
        Self::publish_on(identity, name, port, addresses, 5353)
    }
    pub fn publish_on(
        identity: &PublicIdentity,
        name: &str,
        port: u16,
        addresses: &[IpAddr],
        mdns_port: u16,
    ) -> Result<Self> {
        ensure!(mdns_port != 0, "Invalid discovery port");
        let info = Self::metadata(identity, name, port, addresses)?;
        let fullname = info.get_fullname().to_owned();
        let daemon = ServiceDaemon::new_with_port(mdns_port)?;
        daemon.accept_unsolicited(false)?;
        if let Err(error) = daemon.register(info) {
            let _ = daemon.shutdown();
            return Err(error.into());
        }
        Ok(Self { daemon, fullname })
    }
}
impl Drop for Advertisement {
    fn drop(&mut self) {
        let _ = self.daemon.unregister(&self.fullname);
        let _ = self.daemon.shutdown();
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::credentials::RunCredentials;
    #[test]
    fn published_txt_contains_only_bounded_public_identity() -> Result<()> {
        let run = RunCredentials::new("rrd:private-file", b"leaf", None)?;
        let info =
            Advertisement::metadata(&run.identity, "Robot lab", 9880, &["192.168.1.2".parse()?])?;
        assert_eq!(info.get_type(), SERVICE);
        assert_eq!(info.get_port(), 9880);
        let properties = info.get_properties();
        assert_eq!(properties.len(), 7);
        assert!(
            properties
                .iter()
                .all(|property| !property.key().contains("token")
                    && !property.val_str().contains(run.token().expose()))
        );
        assert!(Advertisement::metadata(&run.identity, &"x".repeat(97), 9880, &[]).is_err());
        Ok(())
    }
    #[tokio::test]
    #[ignore = "explicit local multicast announce/browse gate; no physical headset claim"]
    async fn original_mdns_daemon_locates_live_registration_on_isolated_test_port() -> Result<()> {
        let socket = std::net::UdpSocket::bind("0.0.0.0:0")?;
        let port = socket.local_addr()?.port();
        drop(socket);
        let run = RunCredentials::new("rrd:multicast-fixture", b"leaf", None)?;
        let browser = ServiceDaemon::new_with_port(port)?;
        browser.set_multicast_loop_v4(true)?;
        let events = browser.browse(SERVICE)?;
        let _advert =
            Advertisement::publish_on(&run.identity, "Local acceptance", 9880, &[], port)?;
        let expected = run.identity.server_id;
        let found = tokio::time::timeout(std::time::Duration::from_secs(10), async {
            loop {
                if let mdns_sd::ServiceEvent::ServiceResolved(service) = events.recv_async().await?
                    && service.get_property_val_str("server") == Some(expected.as_str())
                {
                    break Ok::<_, anyhow::Error>(service);
                }
            }
        })
        .await;
        let _ = browser.stop_browse(SERVICE);
        let _ = browser.shutdown();
        let service = found??;
        assert_eq!(service.get_port(), 9880);
        assert!(!service.get_addresses().is_empty());
        Ok(())
    }
}
