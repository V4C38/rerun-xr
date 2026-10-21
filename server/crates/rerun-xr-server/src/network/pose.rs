//! Optional view-local screen-area hints. They change preference, never visibility
//! or presence. Matrices are column-major clip_from_root; no guessed units/clock.
use anyhow::{Result, ensure};
use serde::Deserialize;
use std::collections::BTreeMap;
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ViewPose {
    pub view_id: u32,
    pub clip_from_root: [f64; 16],
}
#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ClientPose {
    pub views: Vec<ViewPose>,
}
#[derive(Clone, Default)]
pub struct Poses {
    pub received_at: Option<std::time::Instant>,
    pub views: BTreeMap<u32, [f64; 16]>,
}
impl Poses {
    pub fn update(&mut self, pose: ClientPose) -> Result<()> {
        ensure!(
            pose.views.len() <= 8,
            "Client pose exceeds8 active spatial views"
        );
        let mut next = BTreeMap::new();
        for view in pose.views {
            ensure!(
                view.clip_from_root
                    .iter()
                    .all(|v| v.is_finite() && v.abs() <= 1e12)
                    && view.clip_from_root.iter().any(|v| v.abs() > 1e-15),
                "Invalid clip matrix"
            );
            ensure!(
                next.insert(view.view_id, view.clip_from_root).is_none(),
                "Duplicate client pose view"
            );
        }
        self.views = next;
        self.received_at = Some(std::time::Instant::now());
        Ok(())
    }
    pub fn importance(
        &self,
        view: u32,
        min: [f64; 3],
        max: [f64; 3],
        root_from_geometry: Option<[f64; 12]>,
    ) -> f64 {
        if self
            .received_at
            .is_none_or(|at| at.elapsed() > std::time::Duration::from_millis(500))
        {
            return 1.;
        }
        let Some(clip) = self.views.get(&view) else {
            return 1.;
        };
        if min
            .iter()
            .zip(max)
            .any(|(lo, hi)| !lo.is_finite() || !hi.is_finite() || *lo > hi)
        {
            return 1.;
        }
        let mut lo = [f64::INFINITY; 2];
        let mut hi = [f64::NEG_INFINITY; 2];
        let mut behind = 0;
        for mask in 0..8 {
            let mut p = std::array::from_fn::<f64, 3, _>(|axis| {
                if mask & (1 << axis) == 0 {
                    min[axis]
                } else {
                    max[axis]
                }
            });
            if let Some(w) = root_from_geometry {
                let original = p;
                p = std::array::from_fn(|row| {
                    w[row] * original[0]
                        + w[3 + row] * original[1]
                        + w[6 + row] * original[2]
                        + w[9 + row]
                });
            }
            let q = std::array::from_fn::<f64, 4, _>(|row| {
                clip[row] * p[0] + clip[4 + row] * p[1] + clip[8 + row] * p[2] + clip[12 + row]
            });
            if q.iter().any(|n| !n.is_finite()) {
                return 1.;
            }
            if q[3] <= 1e-9 {
                behind += 1;
                continue;
            }
            for axis in 0..2 {
                let value = q[axis] / q[3];
                lo[axis] = lo[axis].min(value);
                hi[axis] = hi[axis].max(value);
            }
        }
        if behind == 8 {
            return 0.01;
        }
        if behind > 0 {
            return 1.;
        } // Crossing the eye plane is conservatively important.
        let width = (hi[0].min(1.) - lo[0].max(-1.)).max(0.);
        let height = (hi[1].min(1.) - lo[1].max(-1.)).max(0.);
        (width * height * 0.25).clamp(0.01, 1.)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn hints_are_optional_bounded_and_transactional() {
        let mut p = Poses::default();
        assert_eq!(p.importance(1, [0.; 3], [1.; 3], None), 1.);
        let identity = [
            1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
        ];
        p.update(ClientPose {
            views: vec![ViewPose {
                view_id: 1,
                clip_from_root: identity,
            }],
        })
        .unwrap();
        assert!((p.importance(1, [-0.1, -0.1, 0.], [0.1, 0.1, 0.], None) - 0.01).abs() < 1e-12);
        assert_eq!(p.importance(1, [-1.; 3], [1.; 3], None), 1.);
        assert_eq!(p.importance(1, [4.; 3], [5.; 3], None), 0.01);
        let invalid = ClientPose {
            views: vec![ViewPose {
                view_id: 2,
                clip_from_root: [f64::NAN; 16],
            }],
        };
        assert!(p.update(invalid).is_err());
        assert!(p.views.contains_key(&1));
        let mut translation = [0.; 12];
        translation[0] = 1.;
        translation[4] = 1.;
        translation[8] = 1.;
        translation[9] = 4.;
        assert_eq!(p.importance(1, [-1.; 3], [1.; 3], Some(translation)), 0.01);
        p.received_at = Some(std::time::Instant::now() - std::time::Duration::from_secs(1));
        assert_eq!(p.importance(1, [4.; 3], [5.; 3], None), 1.);
    }
}
