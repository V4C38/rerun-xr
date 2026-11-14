//! DimOS viewer side-channel adapter. This crate never connects unless explicitly configured.
//! Wire shapes match DimOS RerunWebSocketServer; successful delivery is not a navigation result.
pub mod dimos;

/// ARModule protocol v2. Independent of the legacy viewer side channel.
pub mod ar_module;

pub mod lease;

pub mod actor;

#[cfg(feature = "viewer")]
pub mod viewer;

pub mod control;

pub mod links;

pub mod navigation;

#[cfg(feature = "viewer")]
pub mod sync;

#[cfg(feature = "viewer")]
pub mod link_control;
