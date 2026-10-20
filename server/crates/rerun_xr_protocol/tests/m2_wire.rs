use anyhow::Result;
use rerun_xr_protocol::{
    Header,
    instances::{Instances, Poses, Primitive},
    series::SeriesTile,
    video::{Codec, VideoSample},
};
fn fixture(kind: &str) -> Vec<u8> {
    let value: serde_json::Value =
        serde_json::from_str(include_str!("../../../../tests/fixtures/m2-wire.json")).unwrap();
    let hex = value[kind].as_str().unwrap();
    (0..hex.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect()
}
fn decode(kind: &str, bytes: &[u8]) -> Result<Vec<u8>> {
    let h = Header::decode(bytes)?;
    anyhow::ensure!(h.fourcc == kind.as_bytes(), "Wrong fixture type");
    match kind {
        "INST" => Instances::decode(&bytes[24..])?.encode(),
        "POSE" => Poses::decode(&bytes[24..])?.encode(),
        "SERS" => SeriesTile::decode(&bytes[24..])?.encode(),
        "VSMP" => VideoSample::decode(&bytes[24..])?.encode(),
        _ => unreachable!(),
    }
}
fn corrupt(kind: &str, offset: usize, value: &[u8]) {
    let mut bytes = fixture(kind);
    bytes[offset..offset + value.len()].copy_from_slice(value);
    assert!(
        decode(kind, &bytes).is_err(),
        "Accepted malformed {kind} at {offset}"
    );
}
#[test]
fn independent_wire_goldens() -> Result<()> {
    for kind in ["INST", "POSE", "SERS", "VSMP"] {
        let bytes = fixture(kind);
        assert_eq!(Header::decode(&bytes)?.blob_id, 18446744073709551600);
        assert_eq!(decode(kind, &bytes)?, bytes[24..]);
        // Correct the envelope length so truncation reaches the payload reader too.
        for n in 24..bytes.len() {
            let mut short = bytes[..n].to_vec();
            short[20..24].copy_from_slice(&((n - 24) as u32).to_le_bytes());
            if kind != "VSMP" || n <= 40 {
                assert!(
                    decode(kind, &short).is_err(),
                    "Accepted truncated {kind} at {n}"
                );
            }
        }
        let mut trailing = bytes.clone();
        trailing.push(0);
        trailing[20..24].copy_from_slice(&((bytes.len() - 23) as u32).to_le_bytes());
        if kind != "VSMP" {
            assert!(decode(kind, &trailing).is_err());
        }
    }
    let i = Instances::decode(&fixture("INST")[24..])?;
    assert_eq!(i.primitive, Primitive::Cone);
    assert_eq!(i.instances[0].rgba, [255, 128, 0, 64]);
    assert_eq!(i.instances[0].pose.scale, [2., -3., 0.]);
    let s = SeriesTile::decode(&fixture("SERS")[24..])?;
    assert_eq!(s.view_id, 9);
    assert_eq!(s.series[0].times, [i64::MIN, 1700000000000000001]);
    assert_eq!(s.series[1].times, [i64::MAX]);
    assert_eq!(s.series[1].band, Some((vec![3.], vec![7.])));
    let v = VideoSample::decode(&fixture("VSMP")[24..])?;
    assert_eq!(v.codec, Codec::H264);
    assert!(v.keyframe);
    assert_eq!(v.pts, -1700000000000000001);
    Ok(())
}
#[test]
fn malformed_flags_counts_values_and_order() {
    for (kind, offset) in [("INST", 28), ("POSE", 24), ("SERS", 28), ("SERS", 36)] {
        corrupt(kind, offset, &u32::MAX.to_le_bytes());
    }
    for offset in [24, 25, 26, 27] {
        corrupt("INST", offset, &[255]);
    }
    for (kind, offset) in [
        ("INST", 32),
        ("INST", 44),
        ("POSE", 28),
        ("POSE", 40),
        ("SERS", 60),
        ("SERS", 100),
    ] {
        corrupt(kind, offset, &f32::NAN.to_le_bytes());
    }
    corrupt("INST", 56, &0_f32.to_le_bytes()); // zero quaternion
    corrupt("POSE", 52, &0_f32.to_le_bytes());
    corrupt("SERS", 40, &2_u32.to_le_bytes());
    corrupt("SERS", 60, &1_f32.to_le_bytes()); // min exceeds max
    corrupt("SERS", 44, &i64::MAX.to_le_bytes()); // times reversed
    corrupt("SERS", 76, &4_u32.to_le_bytes()); // duplicate series id
    for offset in [28, 29, 30, 31] {
        corrupt("VSMP", offset, &[255]);
    }
}
