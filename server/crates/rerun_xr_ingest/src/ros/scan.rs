//! sensor_msgs/LaserScan to a calibrated local-frame point cloud.
use super::{
    RawRosMessage,
    cdr::{CdrReader, Header},
    path_segment,
    tf::TfBuffer,
};
use anyhow::{Result, ensure};
use re_sdk::RecordingStream;
use re_sdk_types::archetypes as a;
#[derive(Clone, Debug)]
pub struct LaserScan {
    pub header: Header,
    pub angle_min: f32,
    pub angle_max: f32,
    pub angle_increment: f32,
    pub time_increment: f32,
    pub scan_time: f32,
    pub range_min: f32,
    pub range_max: f32,
    pub ranges: Vec<f32>,
    pub intensities: Vec<f32>,
}
impl LaserScan {
    pub fn decode(bytes: &[u8]) -> Result<Self> {
        let mut reader = CdrReader::new(bytes)?;
        let header = reader.header()?;
        let (
            angle_min,
            angle_max,
            angle_increment,
            time_increment,
            scan_time,
            range_min,
            range_max,
        ) = (
            reader.f32()?,
            reader.f32()?,
            reader.f32()?,
            reader.f32()?,
            reader.f32()?,
            reader.f32()?,
            reader.f32()?,
        );
        ensure!(
            [
                angle_min,
                angle_max,
                angle_increment,
                time_increment,
                scan_time,
                range_min,
                range_max
            ]
            .iter()
            .all(|v| v.is_finite()),
            "Nonfinite LaserScan calibration"
        );
        ensure!(
            time_increment >= 0. && scan_time >= 0. && range_min >= 0. && range_max >= range_min,
            "Invalid LaserScan angle/range/time calibration"
        );
        ensure!(
            !header.frame_id.is_empty(),
            "LaserScan lacks source frame_id"
        );
        let count = reader.sequence_len(1_000_000)?;
        ensure!(
            angle_increment != 0. || count <= 1,
            "Multi-beam LaserScan requires nonzero angular increment"
        );
        let ranges = (0..count)
            .map(|_| reader.f32())
            .collect::<Result<Vec<_>>>()?;
        let count = reader.sequence_len(1_000_000)?;
        let intensities = (0..count)
            .map(|_| reader.f32())
            .collect::<Result<Vec<_>>>()?;
        ensure!(
            intensities.is_empty() || intensities.len() == ranges.len(),
            "LaserScan intensity/range cardinality mismatch"
        );
        reader.finish()?;
        Ok(Self {
            header,
            angle_min,
            angle_max,
            angle_increment,
            time_increment,
            scan_time,
            range_min,
            range_max,
            ranges,
            intensities,
        })
    }
    /// Turbo maps the finite intensities of valid rays; missing intensity stays the default point style.
    pub fn colors(&self) -> Option<Vec<[u8; 4]>> {
        if self.intensities.is_empty() {
            return None;
        }
        let values = self
            .ranges
            .iter()
            .enumerate()
            .filter(|(_, range)| {
                range.is_finite() && **range >= self.range_min && **range <= self.range_max
            })
            .map(|(i, _)| self.intensities[i])
            .collect::<Vec<_>>();
        let min = values
            .iter()
            .copied()
            .filter(|v| v.is_finite())
            .map(f64::from)
            .fold(f64::INFINITY, f64::min);
        let max = values
            .iter()
            .copied()
            .filter(|v| v.is_finite())
            .map(f64::from)
            .fold(f64::NEG_INFINITY, f64::max);
        Some(
            values
                .into_iter()
                .map(|v| {
                    if !v.is_finite() {
                        return [160, 160, 160, 255];
                    }
                    let t = if max > min {
                        ((f64::from(v) - min) / (max - min)) as f32
                    } else {
                        0.5
                    };
                    crate::palettes::colormap_srgba(crate::palettes::Colormap::Turbo, t)
                })
                .collect(),
        )
    }
    pub fn points(&self) -> Vec<[f32; 3]> {
        self.ranges
            .iter()
            .enumerate()
            .filter_map(|(i, &range)| {
                if !range.is_finite() || range < self.range_min || range > self.range_max {
                    return None;
                }
                let angle = f64::from(self.angle_min) + i as f64 * f64::from(self.angle_increment);
                Some([
                    (f64::from(range) * angle.cos()) as f32,
                    (f64::from(range) * angle.sin()) as f32,
                    0.,
                ])
            })
            .collect()
    }
}
pub fn record(
    message: &RawRosMessage<'_>,
    recorder: &RecordingStream,
    transforms: &TfBuffer,
) -> Result<usize> {
    let scan = LaserScan::decode(message.data)?;
    let path = format!("ros_scans/{}", path_segment(message.topic));
    super::set_times(
        recorder,
        message.log_time,
        message.publish_time,
        scan.header.stamp_ns,
    );
    let frame = transforms
        .frame_name(&scan.header.frame_id)
        .unwrap_or(&scan.header.frame_id);
    recorder.log(path.as_str(), &a::CoordinateFrame::new(frame))?;
    let points = scan.points();
    let count = points.len();
    // Empty scans replace the previous cloud too; missing TF is never replaced by an invented extrinsic.
    let mut cloud = a::Points3D::new(points);
    if let Some(colors) = scan.colors() {
        cloud = cloud.with_colors(colors);
    }
    recorder.log(path.as_str(), &cloud)?;
    let metadata = serde_json::json!({"source":"rerun-xr-lens","kind":"ros_laser_scan","topic":message.topic,"schema":message.schema,"frame_id":scan.header.frame_id,"recorded_header_stamp":scan.header.stamp_ns,"source_beams":scan.ranges.len(),"valid_points":count,"intensity_colormap":if scan.intensities.is_empty(){None}else{Some("Turbo")},"intensity_mapping":"finite intensity min/max over valid rays; nonfinite intensity gray; constant intensity midpoint","time_increment":scan.time_increment,"scan_time":scan.scan_time});
    recorder.log(
        path.as_str(),
        &re_sdk_types::AnyValues::default().with_component::<re_sdk_types::components::Text>(
            super::SOURCE_COMPONENT,
            [metadata.to_string()],
        ),
    )?;
    Ok(count)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_cdr_endian_goldens_preserve_ranges_and_calibration() -> Result<()> {
        for data in [
            include_bytes!("../../../../tests/fixtures/ros/laser-scan-le.cdr").as_slice(),
            include_bytes!("../../../../tests/fixtures/ros/laser-scan-be.cdr").as_slice(),
        ] {
            let scan = LaserScan::decode(data)?;
            assert_eq!(scan.header.stamp_ns, 1_000_000_023);
            assert_eq!(scan.header.frame_id, "/laser");
            assert_eq!(scan.intensities, vec![10., 20., 30., 40., 50.]);
            let points = scan.points();
            assert_eq!(points.len(), 2);
            for (got, expected) in points.iter().zip([[1., 0., 0.], [0., 2., 0.]]) {
                for (a, b) in got.iter().zip(expected) {
                    assert!((*a - b).abs() < 1e-5);
                }
            }
            for len in [0, 3, 12, data.len() - 1] {
                assert!(LaserScan::decode(&data[..len]).is_err());
            }
        }
        Ok(())
    }
}
#[cfg(test)]
mod authentic_tests {
    use super::*;
    #[test]
    #[ignore = "requires original real ROS SQLite-derived CDR oracle on external SSD"]
    fn authentic_scan_payloads_match_independent_source_rays() -> Result<()> {
        let root = std::path::PathBuf::from(std::env::var("RERUN_XR_ROS_ORACLE")?);
        let report: serde_json::Value =
            serde_json::from_slice(&std::fs::read(root.join("reference.json"))?)?;
        assert_eq!(report["scan_count"].as_u64(), Some(662));
        for sample in report["samples"].as_array().unwrap() {
            let scan =
                LaserScan::decode(&std::fs::read(root.join(sample["cdr"].as_str().unwrap()))?)?;
            assert_eq!(
                scan.header.stamp_ns,
                sample["header_stamp"].as_i64().unwrap()
            );
            assert_eq!(scan.header.frame_id, sample["frame_id"].as_str().unwrap());
            let points = scan.points();
            assert_eq!(
                points.len(),
                sample["valid_points"].as_u64().unwrap() as usize
            );
            let valid = scan
                .ranges
                .iter()
                .enumerate()
                .filter(|(_, r)| r.is_finite() && **r >= scan.range_min && **r <= scan.range_max)
                .map(|(i, _)| i)
                .collect::<Vec<_>>();
            for ray in sample["rays"].as_array().unwrap() {
                let source_index = ray["source_index"].as_u64().unwrap() as usize;
                let delivered = valid.binary_search(&source_index).unwrap();
                for (got, expected) in points[delivered]
                    .iter()
                    .zip(ray["point"].as_array().unwrap())
                {
                    assert!((f64::from(*got) - expected.as_f64().unwrap()).abs() < 2e-5);
                }
            }
        }
        Ok(())
    }
}
