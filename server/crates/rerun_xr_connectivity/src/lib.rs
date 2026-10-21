//! Bounded host discovery, explicit trust/pairing and authenticated local status.
//! Source extraction/scene delivery stay in the existing server.
pub mod credentials;
pub mod discovery;
pub mod host;
pub mod pairing;
pub mod qr;
pub mod relay;
pub mod server;
pub mod session;
pub mod shutdown;
pub mod status;
pub mod transport;

/// Conservative process-wide allowance:16×4MiB status snapshots plus bounded TLS/HTTP scratch.
pub const NETWORK_MEMORY_ALLOWANCE: u64 = 96 * 1024 * 1024;
