//! Select original quantized records without a second float quantization. Colors,
//! padding and optional signed radii remain byte-exact for each selected original.
use anyhow::{Result, ensure};
use rerun_xr_protocol::{Header, blob_id, point_style};
pub fn count(frame: &[u8]) -> Result<usize> {
    let h = Header::decode(frame)?;
    ensure!(h.fourcc == *b"PNTS", "Expected PNTS");
    let (tile, _) = point_style::decode(&frame[24..], h.minor as u8)?;
    Ok(tile.points.len())
}
pub fn subset(frame: &[u8], keep: usize) -> Result<Vec<u8>> {
    let h = Header::decode(frame)?;
    ensure!(h.fourcc == *b"PNTS", "Expected PNTS");
    let payload = &frame[24..];
    let (tile, _) = point_style::decode(payload, h.minor as u8)?;
    let n = tile.points.len();
    ensure!(
        keep > 0 && keep <= n,
        "Network PNTS presence/size violation"
    );
    if keep == n {
        return Ok(frame.to_vec());
    }
    let flags = u32::from_le_bytes(payload[40..44].try_into()?);
    let per_radius = flags & 4 != 0;
    let mut p = Vec::with_capacity(48 + keep * if per_radius { 16 } else { 12 });
    p.extend(&payload[..48]);
    p[36..40].copy_from_slice(&(keep as u32).to_le_bytes());
    for i in 0..keep {
        let j = i * n / keep;
        p.extend(&payload[48 + j * 8..48 + (j + 1) * 8]);
    }
    for i in 0..keep {
        let j = i * n / keep;
        let at = 48 + n * 8 + j * 4;
        p.extend(&payload[at..at + 4]);
    }
    if per_radius {
        for i in 0..keep {
            let j = i * n / keep;
            let at = 48 + n * 12 + j * 4;
            p.extend(&payload[at..at + 4]);
        }
    }
    point_style::decode(&p, h.minor as u8)?;
    Header {
        blob_id: blob_id(*b"PNTS", &p),
        payload_len: p.len() as u32,
        ..h
    }
    .encode(&p)
}
#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_protocol::Point;
    #[test]
    fn quantization_and_signed_radii_are_original_records() {
        let points = (0..9)
            .map(|n| Point {
                position: [n as f32 * 0.731, 1.25, -3.],
                rgba: [n, 2, 3, 255],
            })
            .collect::<Vec<_>>();
        for radii in [
            vec![0.0125; 9],
            vec![-3.; 9],
            (0..9)
                .map(|n| if n % 2 == 0 { 0.03 } else { -4. })
                .collect(),
        ] {
            let (minor, p) = point_style::encode(&points, &radii).unwrap();
            let original = Header {
                fourcc: *b"PNTS",
                minor: minor as u16,
                flags: 0,
                blob_id: blob_id(*b"PNTS", &p),
                entity_idx: 88,
                payload_len: p.len() as u32,
            }
            .encode(&p)
            .unwrap();
            let out = subset(&original, 3).unwrap();
            let h = Header::decode(&out).unwrap();
            let (tile, r) = point_style::decode(&out[24..], h.minor as u8).unwrap();
            assert_ne!(h.blob_id, Header::decode(&original).unwrap().blob_id);
            assert_eq!(h.entity_idx, 88);
            assert_eq!(
                tile.points.iter().map(|p| p.rgba[0]).collect::<Vec<_>>(),
                [0, 3, 6]
            );
            assert_eq!(r, [radii[0], radii[3], radii[6]]);
            assert_eq!(&out[24..60], &original[24..60]);
            for (i, j) in [0usize, 3, 6].iter().enumerate() {
                assert_eq!(
                    &out[72 + i * 8..72 + (i + 1) * 8],
                    &original[72 + j * 8..72 + (j + 1) * 8]
                );
            }
            assert_eq!(count(&out).unwrap(), 3);
            assert_eq!(subset(&original, 9).unwrap(), original);
            assert!(subset(&original, 0).is_err());
        }
    }
}
