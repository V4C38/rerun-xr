//! DimOS viewer side-channel adapter. This crate never connects unless explicitly configured.
//! Wire shapes match DimOS RerunWebSocketServer; successful delivery is not a navigation result.
pub mod dimos;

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
