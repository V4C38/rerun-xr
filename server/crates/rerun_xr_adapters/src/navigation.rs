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
    pub store_id: String,
    pub space_origin: String,
    pub frame_id: String,
    pub planner_from_origin: [f64; 16],
}
impl NavigationFrame {
    pub fn validate(&self) -> Result<()> {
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
