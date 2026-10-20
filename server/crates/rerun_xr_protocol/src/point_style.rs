//! Minor-1 PNTS extension. Legacy header/positions/colors are unchanged; flag 2
//! selects signed UI-point radii and flag 4 appends one signed f32 per point.
use crate::{Point, PointTile};
use anyhow::{Result, ensure};

pub const SCREEN_RADIUS: u32 = 2;
pub const PER_POINT_RADII: u32 = 4;

pub fn encode(points: &[Point], radii: &[f32]) -> Result<(u8, Vec<u8>)> {
    ensure!(
        radii.len() == 1 || radii.len() == points.len(),
        "PNTS radius cardinality"
    );
    ensure!(
        radii.iter().all(|v| v.is_finite() && *v != 0.),
        "Invalid signed PNTS radius"
    );
    let uniform = radii.iter().all(|v| *v == radii[0]);
    let mut bytes = PointTile::encode(points, radii.iter().map(|v| v.abs()).fold(0., f32::max))?;
    if uniform && radii[0] > 0. {
        return Ok((0, bytes));
    }
    let flags = 1 | if uniform {
        SCREEN_RADIUS
    } else {
        PER_POINT_RADII
    };
    bytes[40..44].copy_from_slice(&flags.to_le_bytes());
    if !uniform {
        for radius in radii {
            bytes.extend(radius.to_le_bytes());
        }
    }
    Ok((1, bytes))
}

/// Validate the extension then delegate the legacy bounds/quantization checks.
pub fn decode(bytes: &[u8], minor: u8) -> Result<(PointTile, Vec<f32>)> {
    ensure!(bytes.len() >= 48, "Truncated PNTS");
    let count = u32::from_le_bytes(bytes[36..40].try_into()?) as usize;
    let flags = u32::from_le_bytes(bytes[40..44].try_into()?);
    ensure!(
        minor <= 1 && flags & !7 == 0 && flags & 1 != 0,
        "Invalid PNTS flags"
    );
    ensure!(minor == 1 || flags == 1, "PNTS extension requires minor 1");
    ensure!(flags & 6 != 6, "Ambiguous PNTS radii flags");
    let per_point = flags & PER_POINT_RADII != 0;
    let legacy_len = 48usize
        .checked_add(
            count
                .checked_mul(12)
                .ok_or_else(|| anyhow::anyhow!("PNTS overflow"))?,
        )
        .ok_or_else(|| anyhow::anyhow!("PNTS overflow"))?;
    ensure!(
        bytes.len() == legacy_len + if per_point { count * 4 } else { 0 },
        "PNTS size mismatch"
    );
    let mut legacy = bytes[..legacy_len].to_vec();
    legacy[40..44].copy_from_slice(&1u32.to_le_bytes());
    let tile = PointTile::decode(&legacy)?;
    let radii = if per_point {
        bytes[legacy_len..]
            .chunks_exact(4)
            .map(|v| f32::from_le_bytes(v.try_into().unwrap()))
            .collect()
    } else {
        vec![
            if flags & SCREEN_RADIUS != 0 {
                -tile.radius
            } else {
                tile.radius
            };
            count
        ]
    };
    ensure!(
        radii.iter().all(|v| v.is_finite() && *v != 0.),
        "Invalid PNTS radii"
    );
    Ok((tile, radii))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn optional_signed_radii_preserve_legacy_and_reject_malformed() -> Result<()> {
        let points = [
            Point {
                position: [0., 1., 2.],
                rgba: [1, 2, 3, 4],
            },
            Point {
                position: [3., 4., 5.],
                rgba: [5, 6, 7, 8],
            },
        ];
        assert_eq!(
            encode(&points, &[0.01])?,
            (0, PointTile::encode(&points, 0.01)?)
        );
        let (minor, bytes) = encode(&points, &[-3.])?;
        assert_eq!(&bytes[40..44], &[3, 0, 0, 0]);
        assert_eq!(decode(&bytes, minor)?.1, [-3., -3.]);
        assert!(decode(&bytes, 0).is_err());
        let (minor, mut bytes) = encode(&points, &[0.2, -5.])?;
        assert_eq!(&bytes[40..44], &[5, 0, 0, 0]);
        assert_eq!(&bytes[72..], &[0xcd, 0xcc, 0x4c, 0x3e, 0, 0, 0xa0, 0xc0]);
        assert_eq!(decode(&bytes, minor)?.1, [0.2, -5.]);
        bytes[72..76].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(decode(&bytes, minor).is_err());
        assert!(decode(&bytes[..bytes.len() - 1], minor).is_err());
        bytes[40] = 7;
        assert!(decode(&bytes, minor).is_err());
        Ok(())
    }
}
