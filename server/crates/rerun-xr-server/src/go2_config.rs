//! Saved showcase configuration is an explicit same-stack assertion, not discovery.
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{
    io::Read,
    path::{Path, PathBuf},
};
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Config {
    pub schema: u32,
    pub ar_endpoint: String,
    pub rerun_proxy: String,
    pub python: PathBuf,
    pub same_stack: bool,
    #[serde(default = "application")]
    pub application_id: String,
    #[serde(default = "timeline")]
    pub timeline: String,
    #[serde(default = "pose")]
    pub pose_path: String,
    #[serde(default = "lidar")]
    pub lidar_path: String,
    #[serde(default = "costmap")]
    pub costmap_path: String,
    #[serde(default = "origin")]
    pub space_origin: String,
    #[serde(default = "identity")]
    pub ar_from_native: [f64; 16],
}
fn application() -> String {
    "dimos".into()
}
fn timeline() -> String {
    "log_time".into()
}
fn pose() -> String {
    "/world/odom".into()
}
fn lidar() -> String {
    "/world/lidar".into()
}
fn costmap() -> String {
    "/world/global_costmap".into()
}
fn origin() -> String {
    "/".into()
}
fn identity() -> [f64; 16] {
    [
        1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
    ]
}
impl Config {
    pub fn load(path: &Path) -> Result<Self> {
        let file = std::fs::File::open(path).context("Open showcase configuration")?;
        let mut bytes = Vec::new();
        file.take(65537).read_to_end(&mut bytes)?;
        ensure!(bytes.len() <= 65536, "Showcase configuration exceeds64KiB");
        let value: Self = serde_json::from_slice(&bytes)?;
        value.validate()?;
        Ok(value)
    }
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.schema == 1 && self.same_stack,
            "Showcase requires schema1 and explicit same_stack:true"
        );
        ensure!(
            self.python.is_absolute() && self.python.is_file(),
            "Configured detector Python must be an existing absolute executable"
        );
        // Both endpoints belong to the already-running computer-local robot stack.
        let ar = self
            .ar_endpoint
            .strip_prefix("ws://")
            .context("AR endpoint must use ws://")?;
        let authority = ar.split('/').next().unwrap_or("");
        ensure!(
            authority.starts_with("127.0.0.1:")
                || authority.starts_with("localhost:")
                || authority.starts_with("[::1]:"),
            "AR endpoint must be computer-local"
        );
        let proxy = self
            .rerun_proxy
            .strip_prefix("rerun+http://")
            .context("Rerun proxy must use rerun+http://")?;
        let authority = proxy.split('/').next().unwrap_or("");
        ensure!(
            authority.starts_with("127.0.0.1:")
                || authority.starts_with("localhost:")
                || authority.starts_with("[::1]:"),
            "Rerun proxy must be computer-local"
        );
        ensure!(
            self.application_id.len() <= 256 && !self.application_id.is_empty(),
            "Invalid Rerun application identity"
        );
        ensure!(
            self.timeline == "log_time",
            "Showcase requires production log_time for freshness checks"
        );
        for path in [
            &self.pose_path,
            &self.lidar_path,
            &self.costmap_path,
            &self.space_origin,
        ] {
            ensure!(
                path.starts_with('/') && path.len() <= 4096 && !path.contains('\0'),
                "Invalid source path"
            );
        }
        ensure!(
            self.space_origin == "/",
            "Showcase root binding must be explicit /"
        );
        let m = &self.ar_from_native;
        ensure!(
            m.iter().all(|n| n.is_finite()) && m[12..] == [0., 0., 0., 1.],
            "Binding must be a finite affine matrix"
        );
        // Permit rigid gravity-preserving yaw+translation; XY correction is applied separately once.
        ensure!(
            m[2].abs() < 1e-9
                && m[6].abs() < 1e-9
                && m[8].abs() < 1e-9
                && m[9].abs() < 1e-9
                && (m[10] - 1.).abs() < 1e-9,
            "Binding must preserve metric gravity"
        );
        ensure!(
            (m[0] * m[0] + m[4] * m[4] - 1.).abs() < 1e-9
                && (m[1] * m[1] + m[5] * m[5] - 1.).abs() < 1e-9
                && (m[0] * m[1] + m[4] * m[5]).abs() < 1e-9
                && (m[0] * m[5] - m[1] * m[4] - 1.).abs() < 1e-9,
            "Binding must be rigid, without scale or reflection"
        );
        Ok(())
    }
    pub fn unmap(&self, p: [f64; 3], factor: f64) -> [f64; 3] {
        let m = &self.ar_from_native;
        let q = [p[0] / factor - m[3], p[1] / factor - m[7], p[2] - m[11]];
        std::array::from_fn(|r| m[r] * q[0] + m[4 + r] * q[1] + m[8 + r] * q[2])
    }
    pub fn map(&self, p: [f64; 3], factor: f64) -> [f64; 3] {
        let m = &self.ar_from_native;
        let mut q = std::array::from_fn(|r| {
            m[r * 4] * p[0] + m[r * 4 + 1] * p[1] + m[r * 4 + 2] * p[2] + m[r * 4 + 3]
        });
        q[0] *= factor;
        q[1] *= factor;
        q
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn correction_is_applied_once_after_rigid_binding() {
        let mut c:Config=serde_json::from_value(serde_json::json!({"schema":1,"ar_endpoint":"ws://127.0.0.1:8765","rerun_proxy":"rerun+http://127.0.0.1:9877/proxy","python":"/bin/sh","same_stack":true})).unwrap();
        c.validate().unwrap();
        assert_eq!(c.map([2., 4., 3.], 1.25), [2.5, 5., 3.]);
        c.ar_from_native[0] = 1.25;
        assert!(c.validate().is_err());
    }
}
