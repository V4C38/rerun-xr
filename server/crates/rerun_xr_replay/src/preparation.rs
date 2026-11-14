//! Prepared presentation contracts. Source databases and transports are deliberately absent.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::{BTreeSet, HashMap},
    sync::Arc,
};

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ReplayProfile {
    pub schema: u32,
    pub name: String,
    pub rates: Value,
    pub min_rates: f64,
    pub budgets: Value,
    pub max_minor: u16,
    pub extensions: Vec<String>,
    /// None selects all offered views; exported manifests store the resolved explicit list.
    pub selected_views: Option<Vec<u32>>,
    pub resource_limits: Value,
}
impl ReplayProfile {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.schema == 1 && !self.name.is_empty() && self.name.len() <= 256,
            "Invalid replay profile identity"
        );
        ensure!(
            self.max_minor == 1,
            "Prepared replay requires the minor1 presentation profile"
        );
        ensure!(
            self.min_rates.is_finite() && (1.0..=2.0).contains(&self.min_rates),
            "Invalid replay rate floor"
        );
        ensure!(
            self.rates.is_object() && self.budgets.is_object() && self.resource_limits.is_object(),
            "Replay limits must be objects"
        );
        for (name, value) in self.rates.as_object().unwrap() {
            let maximum = match name.as_str() {
                "points" | "images" | "depth" => 10.,
                "graphs" | "geo" | "splats" | "video_transcoded" => 5.,
                "meshes" | "volumes" => 2.,
                "transforms" => 30.,
                _ => anyhow::bail!("Unknown frozen rate: {name}"),
            };
            let rate = value
                .as_f64()
                .ok_or_else(|| anyhow::anyhow!("Invalid rate: {name}"))?;
            ensure!(
                rate.is_finite() && rate.fract() == 0. && rate >= self.min_rates && rate <= maximum,
                "Invalid frozen rate: {name}"
            );
        }
        for name in self.budgets.as_object().unwrap().keys() {
            ensure!(
                matches!(
                    name.as_str(),
                    "max_points"
                        | "max_triangles"
                        | "max_image_px"
                        | "max_texture_px"
                        | "max_depth_px"
                        | "max_instances"
                        | "max_instance_poses"
                        | "max_labels"
                        | "max_video_streams"
                        | "max_video_px"
                        | "max_splats"
                        | "max_splat_sh_degree"
                        | "max_splat_gpu_bytes"
                        | "max_volume_voxels"
                        | "max_volume_gpu_bytes"
                        | "max_volume_edge"
                        | "volume_storage_bytes_per_voxel"
                ),
                "Unknown or network-only frozen budget: {name}"
            );
        }
        if let Some(value) = self.budgets.get("max_depth_px") {
            let maximum = if self.supports("typed_depth") {
                rerun_xr_protocol::depth::MAX_SCALAR_DEPTH_PIXELS
            } else {
                rerun_xr_protocol::depth::MAX_DEPTH_PIXELS
            };
            ensure!(
                value.as_u64().is_some_and(|pixels| pixels > 0 && pixels <= maximum as u64),
                "Invalid frozen depth pixel budget"
            );
        }
        for (name, value) in self.resource_limits.as_object().unwrap() {
            let maximum = match name.as_str() {
                "blob_bytes" => 512 * 1024 * 1024,
                "image_staging_bytes" | "max_candidate_metadata_bytes" => 16 * 1024 * 1024,
                "image_resident_pixels" => 16_777_216,
                _ => anyhow::bail!("Unknown resource limit: {name}"),
            };
            ensure!(
                value.as_u64().is_some_and(|n| n > 0 && n <= maximum),
                "Invalid resource limit: {name}"
            );
        }
        ensure!(
            self.extensions.iter().collect::<BTreeSet<_>>().len() == self.extensions.len(),
            "Duplicate profile extension"
        );
        for feature in &self.extensions {
            ensure!(
                matches!(
                    feature.as_str(),
                    "entity_attachments"
                        | "multi_view"
                        | "recorded_blueprint"
                        | "retained_placements"
                        | "instance_poses"
                        | "typed_depth"
                        | "rich_series"
                        | "tensor_slices"
                        | "capsule_dimensions"
                        | "line_radii"
                        | "transform_axes"
                        | "arrow_radii"
                        | "splats"
                        | "volumes"
                        | "volume_f16"
                        | "large_volume_f16"
                        | "graph_panels"
                        | "geo_maps"
                        | "state_timelines"
                        | "bar_charts"
                        | "component_mappings"
                        | "table_panels"
                        | "audio_pcm"
                        | "video_streams"
                        | "instance_picking"
                        | "selection"
                        | "timeline_density"
                ),
                "Unknown or transport-only profile extension: {feature}"
            );
        }
        ensure!(
            !self.supports("large_volume_f16")
                || (self.supports("volumes") && self.supports("volume_f16")),
            "Large F16 preparation requires volumes and volume_f16"
        );
        for required in [
            "entity_attachments",
            "multi_view",
            "recorded_blueprint",
            "retained_placements",
            "instance_poses",
        ] {
            ensure!(
                self.supports(required),
                "Prepared profile requires {required}"
            );
        }
        if let Some(views) = &self.selected_views {
            ensure!(
                views.iter().collect::<BTreeSet<_>>().len() == views.len(),
                "Duplicate selected view"
            );
        }
        Ok(())
    }
    pub fn supports(&self, feature: &str) -> bool {
        self.extensions.iter().any(|value| value == feature)
    }
}

#[cfg(test)]
mod profile_depth_tests {
    use super::ReplayProfile;

    fn default_profile() -> ReplayProfile {
        serde_json::from_str(include_str!("../../../../profiles/pico-replay-v1.json"))
            .expect("checked-in replay profile")
    }

    #[test]
    fn offline_depth_can_match_ten_hertz_rgb_without_changing_defaults() {
        let mut profile = default_profile();
        assert_eq!(profile.rates["depth"], 5);
        profile.rates["depth"] = 10.into();
        profile.validate().expect("10 Hz frozen depth is admitted");
        assert_eq!(default_profile().rates["depth"], 5);
    }

    #[test]
    fn offline_depth_rejects_rates_above_ten_hertz() {
        let mut profile = default_profile();
        profile.rates["depth"] = 11.into();
        let error = profile
            .validate()
            .expect_err("11 Hz exceeds offline depth admission");
        assert!(error.to_string().contains("Invalid frozen rate: depth"));
    }

    #[test]
    fn ten_hertz_depth_survives_the_frozen_profile_serialization_contract() {
        let mut profile = default_profile();
        profile.rates["depth"] = 10.into();
        let encoded = serde_json::to_vec(&profile).expect("serialize profile");
        let restored: ReplayProfile = serde_json::from_slice(&encoded).expect("read profile");
        restored.validate().expect("round-trip admission");
        assert_eq!(restored.rates["depth"], 10);
        assert_eq!(restored.rates, profile.rates);
    }
    #[test]
    fn full_depth_pixel_budget_is_offline_typed_only_and_defaults_stay_unchanged() {
        let mut profile = default_profile();
        assert_eq!(profile.budgets["max_depth_px"], 76_800);
        profile.budgets["max_depth_px"] = 230_400.into();
        profile.validate().expect("opt-in full scalar depth grid");
        let encoded = serde_json::to_vec(&profile).unwrap();
        let restored: ReplayProfile = serde_json::from_slice(&encoded).unwrap();
        restored.validate().unwrap();
        assert_eq!(restored.budgets["max_depth_px"], 230_400);
        profile.budgets["max_depth_px"] = 230_401.into();
        assert!(profile.validate().is_err());
        profile.budgets["max_depth_px"] = 230_400.into();
        profile.extensions.retain(|feature| feature != "typed_depth");
        assert!(profile.validate().is_err());
        profile.budgets["max_depth_px"] = 76_800.into();
        assert!(profile.validate().is_ok());
        assert_eq!(default_profile().budgets["max_depth_px"], 76_800);
    }
}

#[derive(Clone, Debug)]
pub struct ReplaySelection {
    pub store: String,
    pub timeline: String,
    pub cursor: i64,
}

/// A detached result of actual reference extraction, before socket serialization or historical retention.
pub trait PreparedBlobs: Send + Sync {
    fn get(&self, id: u64) -> Option<&[u8]>;
}
impl PreparedBlobs for HashMap<u64, Vec<u8>> {
    fn get(&self, id: u64) -> Option<&[u8]> {
        self.get(&id).map(Vec::as_slice)
    }
}
pub struct PreparedFrame {
    pub selection: ReplaySelection,
    pub blueprint: Value,
    pub scene: Value,
    pub auxiliary: Vec<Value>,
    blobs: Arc<dyn PreparedBlobs>,
    required: BTreeSet<u64>,
    _source_lease: Option<Arc<dyn Send + Sync>>,
}
impl PreparedFrame {
    pub fn new(
        selection: ReplaySelection,
        blueprint: Value,
        scene: Value,
        blobs: Arc<dyn PreparedBlobs>,
        required: BTreeSet<u64>,
        auxiliary: Vec<Value>,
        source_lease: Option<Arc<dyn Send + Sync>>,
    ) -> Result<Self> {
        ensure!(
            required.iter().all(|id| blobs.get(*id).is_some()),
            "Reference extraction omitted a required resource"
        );
        Ok(Self {
            selection,
            blueprint,
            scene,
            auxiliary,
            blobs,
            required,
            _source_lease: source_lease,
        })
    }
    /// Sorted, borrowed framed bytes. Holding the frame retains the source's charged memory lease.
    pub fn blobs(&self) -> impl Iterator<Item = (u64, &[u8])> {
        self.required.iter().map(|id| {
            (
                *id,
                self.blobs.get(*id).expect("Validated prepared resource"),
            )
        })
    }
    pub fn framed_bytes(&self) -> u64 {
        self.blobs().map(|(_, bytes)| bytes.len() as u64).sum()
    }
}
