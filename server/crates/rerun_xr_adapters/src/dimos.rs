use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};

/// Exact messages accepted by the existing DimOS viewer side channel.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "snake_case", deny_unknown_fields)]
pub enum Message {
    Click {
        x: f64,
        y: f64,
        z: f64,
        entity_path: String,
        timestamp_ms: u64,
    },
    Twist {
        linear_x: f64,
        linear_y: f64,
        linear_z: f64,
        angular_x: f64,
        angular_y: f64,
        angular_z: f64,
    },
    Stop,
    Heartbeat {
        timestamp_ms: u64,
    },
}

impl Message {
    pub fn click(position: [f64; 3], entity_path: String, timestamp_ms: u64) -> Result<Self> {
        ensure!(
            position
                .iter()
                .all(|v| v.is_finite() && v.abs() <= f32::MAX as f64),
            "Click coordinates exceed finite render precision"
        );
        ensure!(
            !entity_path.is_empty() && entity_path.len() <= 4096 && !entity_path.contains('\0'),
            "Invalid clicked entity path"
        );
        let [x, y, z] = position;
        Ok(Self::Click {
            x,
            y,
            z,
            entity_path,
            timestamp_ms,
        })
    }

    pub fn twist(linear: [f64; 3], angular: [f64; 3]) -> Result<Self> {
        ensure!(
            linear.iter().chain(&angular).all(|v| v.is_finite()),
            "Nonfinite teleoperation velocity"
        );
        let [linear_x, linear_y, linear_z] = linear;
        let [angular_x, angular_y, angular_z] = angular;
        Ok(Self::Twist {
            linear_x,
            linear_y,
            linear_z,
            angular_x,
            angular_y,
            angular_z,
        })
    }

    pub fn encode(&self) -> Result<String> {
        // Revalidate even public enum values; serde_json otherwise turns NaN into null.
        match self {
            Self::Click {
                x,
                y,
                z,
                entity_path,
                timestamp_ms,
            } => {
                Self::click([*x, *y, *z], entity_path.clone(), *timestamp_ms)?;
            }
            Self::Twist {
                linear_x,
                linear_y,
                linear_z,
                angular_x,
                angular_y,
                angular_z,
            } => {
                Self::twist(
                    [*linear_x, *linear_y, *linear_z],
                    [*angular_x, *angular_y, *angular_z],
                )?;
            }
            _ => {}
        }
        Ok(serde_json::to_string(self)?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn exact_existing_viewer_shapes_and_no_nonfinite_nulls() -> Result<()> {
        let click = Message::click([1.5, 2.5, 0.], "/world/floor".into(), 5000)?;
        assert_eq!(
            serde_json::from_str::<serde_json::Value>(&click.encode()?)?,
            json!({"type":"click","x":1.5,"y":2.5,"z":0.,"entity_path":"/world/floor","timestamp_ms":5000})
        );
        let twist = Message::twist([0.1, -0.2, 0.], [0., 0., 0.5])?;
        assert_eq!(
            serde_json::from_str::<serde_json::Value>(&twist.encode()?)?,
            json!({"type":"twist","linear_x":0.1,"linear_y":-0.2,"linear_z":0.,"angular_x":0.,"angular_y":0.,"angular_z":0.5})
        );
        assert_eq!(Message::Stop.encode()?, "{\"type\":\"stop\"}");
        assert_eq!(
            Message::Heartbeat { timestamp_ms: 5000 }.encode()?,
            "{\"type\":\"heartbeat\",\"timestamp_ms\":5000}"
        );
        assert!(Message::twist([f64::NAN, 0., 0.], [0.; 3]).is_err());
        assert!(Message::click([f64::INFINITY, 0., 0.], "/world".into(), 0).is_err());
        let invalid = Message::Twist {
            linear_x: f64::NAN,
            linear_y: 0.,
            linear_z: 0.,
            angular_x: 0.,
            angular_y: 0.,
            angular_z: 0.,
        };
        assert!(invalid.encode().is_err());
        Ok(())
    }
}
