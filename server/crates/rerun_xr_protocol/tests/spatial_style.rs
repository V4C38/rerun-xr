use anyhow::Result;
use rerun_xr_protocol::{Header, instances::Instances, point_style};
fn fixture(kind: &str) -> Vec<u8> {
    let json: serde_json::Value = serde_json::from_str(include_str!(
        "../../../../tests/fixtures/spatial-style-wire.json"
    ))
    .unwrap();
    let hex = json[kind].as_str().unwrap();
    (0..hex.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect()
}
#[test]
fn independent_signed_and_per_point_radii_and_screen_arrow_goldens() -> Result<()> {
    for (key, expected) in [
        ("PNTS_SCREEN", vec![-1.5, -1.5]),
        ("PNTS_RADII", vec![0.25, -5.]),
    ] {
        let frame = fixture(key);
        let h = Header::decode(&frame)?;
        let (tile, radii) = point_style::decode(&frame[24..], h.minor as u8)?;
        assert_eq!(radii, expected);
        assert_eq!(tile.points[1].position, [1., 2., 3.]);
        assert_eq!(point_style::encode(&tile.points, &radii)?.1, frame[24..]);
        assert!(point_style::decode(&frame[24..], 0).is_err());
        for n in 0..frame.len() - 24 {
            assert!(point_style::decode(&frame[24..24 + n], 1).is_err());
        }
    }
    let frame = fixture("INST_SCREEN");
    let inst = Instances::decode_minor(&frame[24..], 1)?;
    assert!(inst.screen_space);
    assert_eq!(inst.instances[0].pose.scale, [1.5, 1.5, 0.2]);
    assert_eq!(inst.encode()?, frame[24..]);
    assert!(Instances::decode(&frame[24..]).is_err());
    Ok(())
}
