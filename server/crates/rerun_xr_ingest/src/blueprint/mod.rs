//! Bounded recorded blueprint reader over the pinned upstream JSON/reflection and entity filters.
mod history;
pub mod mapping_fixture;
mod mapping_memory;
pub mod mapping_query;
pub mod mappings;
mod model;
pub use history::{AuxiliaryHistory, HistoryPlan, HistorySample, PointHistory, auxiliary_bytes};
mod entity_overrides;
mod reader;
mod registry;
pub use model::*;
pub use reader::{BlueprintLimits, BlueprintReader};
pub use registry::BlueprintRegistry;
#[cfg(test)]
mod tests;

mod source;
pub use source::Origin;

mod plan;
pub use plan::{PlannedView, ViewPlan, ViewState};

pub mod fixture;

mod categorical;

#[cfg(test)]
mod mapping_source_tests;

#[cfg(feature = "paging")]
mod mapping_paged;
