//! SPLT minor-0 layout:56-byte tile prefix,24-byte records,compact optional SH tail padded to4.
use anyhow::{Result, ensure};
use half::f16;
pub const MAX_TILE_SPLATS: usize = 65_536;
#[derive(Clone, Debug, PartialEq)]
pub struct Splat {
    pub center: [f32; 3],
    pub scale: [f32; 3],
    pub quaternion: [f32; 4],
    pub rgba: [u8; 4],
    pub sh: Vec<[f32; 3]>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct SplatTile {
    pub min: [f32; 3],
    pub max: [f32; 3],
    pub quantization: [f32; 3],
    pub degree: u8,
    pub splats: Vec<Splat>,
}
pub fn coefficients(degree: u8) -> usize {
    (degree as usize + 1).pow(2) - 1
}
fn pack_quaternion(mut q: [f32; 4]) -> Result<u32> {
    ensure!(q.iter().all(|v| v.is_finite()), "Nonfinite quaternion");
    let norm = q.iter().map(|v| f64::from(*v).powi(2)).sum::<f64>().sqrt();
    ensure!(norm.is_finite() && norm > 0., "Invalid quaternion");
    for v in &mut q {
        *v = (f64::from(*v) / norm) as f32;
    }
    let largest = (0..4)
        .max_by(|&a, &b| q[a].abs().total_cmp(&q[b].abs()).then(a.cmp(&b)))
        .unwrap();
    if q[largest] < 0. {
        for v in &mut q {
            *v = -*v;
        }
    }
    let mut bits = (largest as u32) << 30;
    let mut lane = 0;
    for (i, v) in q.into_iter().enumerate() {
        if i != largest {
            let x = ((v * std::f32::consts::SQRT_2 * 0.5 + 0.5) * 1023.)
                .round()
                .clamp(0., 1023.) as u32;
            bits |= x << (lane * 10);
            lane += 1;
        }
    }
    Ok(bits)
}
pub fn unpack_quaternion(bits: u32) -> [f32; 4] {
    let largest = (bits >> 30) as usize;
    let mut q = [0.; 4];
    let mut lane = 0;
    let mut sum = 0.;
    for (i, v) in q.iter_mut().enumerate() {
        if i != largest {
            *v = ((((bits >> (lane * 10)) & 1023) as f32 / 1023.) * 2. - 1.)
                / std::f32::consts::SQRT_2;
            sum += *v * *v;
            lane += 1;
        }
    }
    q[largest] = (1. - sum).max(0.).sqrt();
    q
}
impl SplatTile {
    pub fn encode(splats: &[Splat], degree: u8) -> Result<Vec<u8>> {
        ensure!(
            !splats.is_empty() && splats.len() <= MAX_TILE_SPLATS,
            "SPLT count must be1..65536"
        );
        ensure!(degree <= 3, "Unsupported SH degree");
        let n = coefficients(degree);
        let mut min = [f32::INFINITY; 3];
        let mut max = [f32::NEG_INFINITY; 3];
        for s in splats {
            ensure!(s.center.iter().all(|v| v.is_finite()), "Nonfinite center");
            ensure!(
                s.scale
                    .iter()
                    .all(|v| v.is_finite() && *v >= 0. && *v <= 65504.),
                "Unrepresentable scale"
            );
            ensure!(
                s.sh.len() >= n
                    && s.sh[..n]
                        .iter()
                        .flatten()
                        .all(|v| v.is_finite() && v.abs() <= 65504.),
                "Invalid SH coefficients"
            );
            for a in 0..3 {
                min[a] = min[a].min(s.center[a]);
                max[a] = max[a].max(s.center[a]);
            }
        }
        let scale: [f32; 3] = std::array::from_fn(|a| (max[a] - min[a]) / 65535.);
        ensure!(scale.iter().all(|v| v.is_finite()), "Bounds overflow");
        let mut b = Vec::with_capacity(56 + splats.len() * (24 + n * 6) + 3);
        for v in [min, max, scale] {
            for x in v {
                b.extend(x.to_le_bytes());
            }
        }
        b.extend((splats.len() as u32).to_le_bytes());
        b.extend((if degree > 0 { 8u32 } else { 0 }).to_le_bytes());
        b.extend(0f32.to_le_bytes());
        b.extend((degree as u32).to_le_bytes());
        b.extend(0u32.to_le_bytes());
        for s in splats {
            for a in 0..3 {
                let v = if scale[a] == 0. {
                    0
                } else {
                    ((s.center[a] - min[a]) / scale[a])
                        .round()
                        .clamp(0., 65535.) as u16
                };
                b.extend(v.to_le_bytes());
            }
            b.extend(0u16.to_le_bytes());
            for v in s.scale {
                b.extend(f16::from_f32(v).to_bits().to_le_bytes());
            }
            b.extend(0u16.to_le_bytes());
            b.extend(pack_quaternion(s.quaternion)?.to_le_bytes());
            b.extend(s.rgba);
        }
        for s in splats {
            for rgb in &s.sh[..n] {
                for v in rgb {
                    b.extend(f16::from_f32(*v).to_bits().to_le_bytes());
                }
            }
        }
        while b.len() % 4 != 0 {
            b.push(0);
        }
        Ok(b)
    }
    pub fn decode(b: &[u8]) -> Result<Self> {
        ensure!(b.len() >= 56, "Truncated SPLT");
        let u32at = |i| u32::from_le_bytes(b[i..i + 4].try_into().unwrap());
        let f32at = |i| f32::from_bits(u32at(i));
        let u16at = |i| u16::from_le_bytes(b[i..i + 2].try_into().unwrap());
        let min: [f32; 3] = std::array::from_fn(|a| f32at(a * 4));
        let max: [f32; 3] = std::array::from_fn(|a| f32at(12 + a * 4));
        let quantization: [f32; 3] = std::array::from_fn(|a| f32at(24 + a * 4));
        let count = u32at(36) as usize;
        let degree = u32at(48);
        ensure!(
            count > 0 && count <= MAX_TILE_SPLATS && degree <= 3,
            "Invalid SPLT count/degree"
        );
        let degree = degree as u8;
        let n = coefficients(degree);
        ensure!(
            u32at(40) == if degree > 0 { 8 } else { 0 } && u32at(44) == 0 && u32at(52) == 0,
            "Unknown SPLT flags/reserved"
        );
        let unpadded = 56 + count * 24 + count * n * 6;
        ensure!(b.len() == ((unpadded + 3) & !3), "SPLT length mismatch");
        ensure!(
            b[unpadded..].iter().all(|v| *v == 0),
            "Nonzero SPLT padding"
        );
        for a in 0..3 {
            ensure!(
                min[a].is_finite()
                    && max[a].is_finite()
                    && max[a] >= min[a]
                    && quantization[a].is_finite()
                    && quantization[a] >= 0.,
                "Invalid bounds"
            );
            ensure!(
                quantization[a] == (max[a] - min[a]) / 65535.,
                "Inconsistent quantization"
            );
        }
        let mut splats = Vec::with_capacity(count);
        for i in 0..count {
            let o = 56 + i * 24;
            ensure!(
                u16at(o + 6) == 0 && u16at(o + 14) == 0,
                "Nonzero record padding"
            );
            let center =
                std::array::from_fn(|a| min[a] + u16at(o + a * 2) as f32 * quantization[a]);
            let scale: [f32; 3] =
                std::array::from_fn(|a| f16::from_bits(u16at(o + 8 + a * 2)).to_f32());
            ensure!(
                scale.iter().all(|v| v.is_finite() && *v >= 0.),
                "Invalid scale"
            );
            let packed = u32at(o + 16);
            let quaternion = unpack_quaternion(packed);
            let largest = (packed >> 30) as usize;
            ensure!(
                quaternion.iter().map(|v| v * v).sum::<f32>() <= 1.005
                    && quaternion
                        .iter()
                        .all(|v| v.abs() <= quaternion[largest] + 0.005),
                "Invalid smallest-three quaternion"
            );
            let rgba = b[o + 20..o + 24].try_into().unwrap();
            let mut sh = Vec::with_capacity(n);
            for c in 0..n {
                let p = 56 + count * 24 + (i * n + c) * 6;
                let rgb: [f32; 3] =
                    std::array::from_fn(|a| f16::from_bits(u16at(p + a * 2)).to_f32());
                ensure!(rgb.iter().all(|v| v.is_finite()), "Invalid SH");
                sh.push(rgb);
            }
            splats.push(Splat {
                center,
                scale,
                quaternion,
                rgba,
                sh,
            });
        }
        Ok(Self {
            min,
            max,
            quantization,
            degree,
            splats,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn s() -> Splat {
        Splat {
            center: [1., 2., 3.],
            scale: [0.1, 0.2, 0.3],
            quaternion: [0., 0., 0., 1.],
            rgba: [255, 0, 0, 128],
            sh: vec![[0.1, -0.2, 0.3]; 15],
        }
    }
    #[test]
    fn degrees_layout_and_malformed() {
        for degree in 0..=3 {
            let b = SplatTile::encode(&[s()], degree).unwrap();
            assert_eq!(b.len(), (80 + coefficients(degree) * 6 + 3) & !3);
            let decoded = SplatTile::decode(&b).unwrap();
            assert_eq!(decoded.degree, degree);
            assert_eq!(decoded.splats[0].rgba, [255, 0, 0, 128]);
            for end in 0..b.len() {
                assert!(SplatTile::decode(&b[..end]).is_err());
            }
            let mut invalid = b.clone();
            invalid[52] = 1;
            assert!(SplatTile::decode(&invalid).is_err());
        }
    }
    #[test]
    fn quaternion_quantization() {
        for q in [
            [1., 0., 0., 0.],
            [0., 1., 0., 0.],
            [0., 0., 1., 0.],
            [0., 0., 0., 1.],
            [0.3, -0.7, 0.2, 0.6],
        ] {
            let out = unpack_quaternion(pack_quaternion(q).unwrap());
            let norm = q.iter().map(|v| v * v).sum::<f32>().sqrt();
            let dot = q
                .into_iter()
                .zip(out)
                .map(|(a, b)| a / norm * b)
                .sum::<f32>()
                .abs();
            assert!(dot > 0.99999);
        }
    }
}
#[cfg(test)]
mod independent_goldens {
    use super::*;
    #[test]
    fn independent_python_layout_and_unstable_archetype_goldens() {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../tests/fixtures/splats/splats.json"
        ))
        .unwrap();
        for case in fixture["cases"].as_array().unwrap() {
            let degree = case["degree"].as_u64().unwrap() as u8;
            let hex = case["payload_hex"].as_str().unwrap();
            let bytes: Vec<_> = hex
                .as_bytes()
                .chunks_exact(2)
                .map(|p| u8::from_str_radix(std::str::from_utf8(p).unwrap(), 16).unwrap())
                .collect();
            let source = Splat {
                center: [1., 2., 3.],
                scale: [0.5, 1., 2.],
                quaternion: case
                    .get("quaternion")
                    .map(|q| std::array::from_fn(|i| q[i].as_f64().unwrap() as f32))
                    .unwrap_or([0., 0., 0., 1.]),
                rgba: [255, 64, 0, 128],
                sh: (0..coefficients(degree))
                    .map(|i| {
                        let n = (i + 1) as f32;
                        [n / 16., -n / 32., n / 64.]
                    })
                    .collect(),
            };
            assert_eq!(SplatTile::encode(&[source], degree).unwrap(), bytes);
            let decoded = SplatTile::decode(&bytes).unwrap();
            assert_eq!(decoded.splats[0].scale, [0.5, 1., 2.]);
            for offset in [6, 14] {
                let mut bad = bytes.clone();
                bad[56 + offset] = 1;
                assert!(SplatTile::decode(&bad).is_err());
            }
            let mut bad = bytes.clone();
            bad[72..76].copy_from_slice(&0u32.to_le_bytes());
            assert!(SplatTile::decode(&bad).is_err());
        }
    }
}
