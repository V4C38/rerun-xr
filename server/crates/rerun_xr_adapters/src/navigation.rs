//! Explicit host calibration. DimOS global planner does not transform frame_id.
use crate::control::Source;
use anyhow::{Result, ensure};
use serde::Deserialize;

/// Row-major affine mapping from one exact recording/view origin into the
/// planner frame, in metres. A host must configure it; never infer calibration
/// from similarly named entities or from client-supplied coordinates.
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct NavigationFrame {
    #[serde(default)]
    pub feedback: Option<NavigationFeedback>,
    pub store_id: String,
    pub space_origin: String,
    pub frame_id: String,
    pub planner_from_origin: [f64; 16],
}
impl NavigationFrame {
    pub fn validate(&self) -> Result<()> {
        if let Some(feedback) = &self.feedback {
            feedback.validate()?;
        }
        ensure!(
            !self.store_id.is_empty() && self.store_id.len() <= 1024,
            "Exact source store identity is required"
        );
        ensure!(
            self.space_origin.starts_with('/') && self.space_origin.len() <= 4096,
            "Absolute source origin required"
        );
        ensure!(
            !self.frame_id.is_empty() && self.frame_id.len() <= 1024,
            "Planner frame required"
        );
        let m = &self.planner_from_origin;
        ensure!(
            m.iter().all(|x| x.is_finite()),
            "Nonfinite navigation calibration"
        );
        ensure!(
            m[12..] == [0., 0., 0., 1.],
            "Navigation calibration must be affine"
        );
        let det = m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8])
            + m[2] * (m[4] * m[9] - m[5] * m[8]);
        ensure!(
            det.is_finite() && det != 0.,
            "Singular navigation calibration"
        );
        Ok(())
    }
    pub fn resolve(&self, store_id: &str, origin: &str, pos: [f64; 3]) -> Result<Source> {
        self.validate()?;
        ensure!(
            store_id == self.store_id && origin == self.space_origin,
            "Picked recording/view origin has no configured navigation calibration"
        );
        ensure!(pos.iter().all(|x| x.is_finite()), "Nonfinite retained hit");
        let m = &self.planner_from_origin;
        let mapped = std::array::from_fn(|row| {
            m[row * 4] * pos[0] + m[row * 4 + 1] * pos[1] + m[row * 4 + 2] * pos[2] + m[row * 4 + 3]
        });
        ensure!(
            mapped.iter().all(|x| x.is_finite()),
            "Navigation calibration overflow"
        );
        Ok(Source {
            frame_id: self.frame_id.clone(),
            pos: mapped,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn calibration() -> NavigationFrame {
        NavigationFrame {
            feedback: None,
            store_id: "Recording:original".into(),
            space_origin: "/camera".into(),
            frame_id: "world".into(),
            planner_from_origin: [
                0., -0.001, 0., 10., 0.001, 0., 0., 20., 0., 0., 0.001, 30., 0., 0., 0., 1.,
            ],
        }
    }
    #[test]
    fn original_origin_units_rotation_and_translation_are_explicit() {
        let n = calibration();
        let s = n
            .resolve("Recording:original", "/camera", [1000., 2000., 3000.])
            .unwrap();
        assert_eq!(s.pos, [8., 21., 33.]);
        assert_eq!(s.frame_id, "world");
        assert!(n.resolve("Recording:other", "/camera", [0.; 3]).is_err());
        assert!(n.resolve("Recording:original", "/", [0.; 3]).is_err());
        assert!(
            n.resolve("Recording:original", "/camera", [f64::NAN, 0., 0.])
                .is_err()
        );
    }
    #[test]
    fn malformed_singular_projective_and_overflow_rejected() {
        let mut n = calibration();
        n.planner_from_origin[15] = 0.;
        assert!(n.validate().is_err());
        n = calibration();
        n.planner_from_origin[10] = 0.;
        assert!(n.validate().is_err());
        n = calibration();
        n.planner_from_origin[0] = f64::INFINITY;
        assert!(n.validate().is_err());
        n = calibration();
        n.planner_from_origin[0] = 1e200;
        assert!(
            n.resolve("Recording:original", "/camera", [1e200, 0., 0.])
                .is_err()
        );
    }
}

/// Explicit observation policy, independent of transport delivery acknowledgement.
#[derive(Clone, Debug, Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
pub struct NavigationFeedback {
    pub timeline: String,
    pub pose_path: String,
    pub planner_from_root: [f64; 16],
    pub distance_metres: f64,
    pub hold_seconds: f64,
    pub max_pose_age_seconds: f64,
    pub seconds_per_tick: f64,
}
impl NavigationFeedback {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            !self.timeline.is_empty() && self.timeline.len() <= 1024,
            "Exact feedback timeline required"
        );
        ensure!(
            self.pose_path.starts_with('/') && self.pose_path.len() <= 4096,
            "Absolute configured robot pose path required"
        );
        let n = NavigationFrame {
            feedback: None,
            store_id: "feedback-validation".into(),
            space_origin: "/".into(),
            frame_id: "planner".into(),
            planner_from_origin: self.planner_from_root,
        };
        n.validate()?;
        ensure!(
            self.distance_metres.is_finite() && (0.01..=1.).contains(&self.distance_metres),
            "Goal tolerance must be explicit 0.01..1 metre"
        );
        ensure!(
            self.hold_seconds.is_finite() && (0.2..=10.).contains(&self.hold_seconds),
            "Goal hold must be explicit 0.2..10 seconds"
        );
        ensure!(
            self.max_pose_age_seconds.is_finite()
                && (0.1..=5.).contains(&self.max_pose_age_seconds),
            "Pose age must be explicit 0.1..5 seconds"
        );
        ensure!(
            self.seconds_per_tick.is_finite()
                && self.seconds_per_tick > 0.
                && self.seconds_per_tick <= 1.,
            "Explicit source seconds-per-tick required"
        );
        Ok(())
    }
    pub fn planner_position(&self, root: [f64; 3]) -> Result<[f64; 3]> {
        self.validate()?;
        let m = &self.planner_from_root;
        let value = std::array::from_fn(|r| {
            m[r * 4] * root[0] + m[r * 4 + 1] * root[1] + m[r * 4 + 2] * root[2] + m[r * 4 + 3]
        });
        ensure!(
            value.iter().all(|v| v.is_finite()),
            "Pose calibration overflow"
        );
        Ok(value)
    }
}
#[cfg(test)]
mod feedback_tests {
    use super::*;
    fn policy() -> NavigationFeedback {
        NavigationFeedback {
            timeline: "frame".into(),
            pose_path: "/robot".into(),
            planner_from_root: [
                0., -0.001, 0., 10., 0.001, 0., 0., 20., 0., 0., 0.001, 30., 0., 0., 0., 1.,
            ],
            distance_metres: 0.1,
            hold_seconds: 0.5,
            max_pose_age_seconds: 1.,
            seconds_per_tick: 0.1,
        }
    }
    #[test]
    fn explicit_observation_calibration_and_conservative_tolerances() -> Result<()> {
        let mut p = policy();
        assert_eq!(p.planner_position([1000., 2000., 3000.])?, [8., 21., 33.]);
        p.distance_metres = 0.;
        assert!(p.validate().is_err());
        p = policy();
        p.hold_seconds = 0.;
        assert!(p.validate().is_err());
        p = policy();
        p.max_pose_age_seconds = f64::INFINITY;
        assert!(p.validate().is_err());
        p = policy();
        p.seconds_per_tick = 0.;
        assert!(p.validate().is_err());
        p = policy();
        p.planner_from_root[15] = 2.;
        assert!(p.validate().is_err());
        Ok(())
    }
}
