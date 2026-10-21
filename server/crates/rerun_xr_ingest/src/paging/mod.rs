//! Bounded finite-file replay; live ingest and footerless files retain eager semantics.
pub mod budget;
pub mod context;
pub mod footer;
pub mod index;
pub mod metadata;
pub mod plan;
pub mod prefetch;
pub mod prefetch_source;
pub mod snapshot;
pub mod sort;
pub mod source;
pub(crate) mod uniform_index;

#[cfg(all(test, feature = "ros"))]
mod tests;

pub(crate) mod video_index;

mod video_plan;

#[cfg(test)]
mod video_source_tests;

mod inspection;

mod placement;

#[cfg(test)]
mod concatenated_tests;
mod streams;
