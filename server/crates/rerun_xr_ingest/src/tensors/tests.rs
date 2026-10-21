use super::*;
use selection::{Axis, Selection};
fn tensor(shape: &[u64], buffer: TensorBuffer) -> TensorData {
    TensorData {
        shape: shape.to_vec().into(),
        names: None,
        buffer,
    }
}
fn image(tensor: &TensorData, selection: &Selection, cap: usize) -> Result<ScalarImage> {
    let dims = tensor
        .shape
        .iter()
        .map(|&size| Dimension { size, name: None })
        .collect::<Vec<_>>();
    slice(tensor, &selection::resolve(&dims, selection)?, cap)
}
fn floats(image: &ScalarImage) -> Vec<f32> {
    image
        .values
        .chunks_exact(4)
        .map(|b| f32::from_le_bytes(b.try_into().unwrap()))
        .collect()
}
#[test]
fn multidimensional_strides_indices_and_inversions_keep_exact_source_values() -> Result<()> {
    let tensor = tensor(
        &[2, 3, 4, 5, 6],
        TensorBuffer::U32((0..720).collect::<Vec<u32>>().into()),
    );
    let selection = Selection {
        width: Some(Axis {
            dimension: 4,
            invert: true,
        }),
        height: Some(Axis {
            dimension: 2,
            invert: false,
        }),
        indices: [(0, 1), (1, 2), (3, 3)].into(),
        sliders: None,
    };
    let selected = image(&tensor, &selection, 24)?;
    assert_eq!((selected.width, selected.height), (6, 4));
    let expected = (0..4)
        .flat_map(|y| (0..6).map(move |x| (618 + y * 30 + 5 - x) as f32))
        .collect::<Vec<_>>();
    assert_eq!(floats(&selected), expected);
    Ok(())
}
#[test]
fn named_axis_defaults_midpoint_and_recorded_clamping() -> Result<()> {
    let dims = vec![
        Dimension {
            size: 2,
            name: None,
        },
        Dimension {
            size: 3,
            name: Some("UP".into()),
        },
        Dimension {
            size: 4,
            name: Some("Left".into()),
        },
    ];
    let resolved = selection::resolve(&dims, &Selection::default())?;
    assert_eq!(resolved.indices[&0], 1);
    assert_eq!(resolved.sliders, vec![0]);
    let t = tensor(
        &[2, 3, 4],
        TensorBuffer::I32((0..24).collect::<Vec<i32>>().into()),
    );
    let v = floats(&slice(&t, &resolved, 12)?);
    assert_eq!(v[0], 23.);
    assert_eq!(v[11], 12.);
    let clamped = selection::resolve(
        &dims,
        &Selection {
            width: Some(Axis {
                dimension: 99,
                invert: false,
            }),
            height: None,
            indices: [(0, 99), (99, 4)].into(),
            sliders: Some(vec![0, 2, 99]),
        },
    )?;
    assert_eq!(clamped.indices[&0], 1);
    assert_eq!(clamped.sliders, vec![0]);
    Ok(())
}
#[test]
fn one_dimensional_rows_and_columns_and_fractional_reduction() -> Result<()> {
    let t = tensor(&[4], TensorBuffer::F32(vec![1., 2., 3., 4.].into()));
    let row = image(&t, &Selection::default(), 4)?;
    assert_eq!((row.width, row.height), (4, 1));
    let column = image(
        &t,
        &Selection {
            height: Some(Axis {
                dimension: 0,
                invert: true,
            }),
            ..Default::default()
        },
        4,
    )?;
    assert_eq!((column.width, column.height), (1, 4));
    assert_eq!(floats(&column), vec![4., 3., 2., 1.]);
    let t = tensor(
        &[3, 4],
        TensorBuffer::F32((0..12).map(|v| v as f32).collect::<Vec<_>>().into()),
    );
    let small = image(&t, &Selection::default(), 6)?;
    assert_eq!((small.width, small.height), (2, 2));
    for (actual, wanted) in floats(&small)
        .into_iter()
        .zip([11. / 6., 23. / 6., 43. / 6., 55. / 6.])
    {
        assert!((actual - wanted).abs() < 0.00001);
    }
    Ok(())
}
#[test]
fn every_numeric_family_and_direct_gpu_narrowing_preserve_f32_bits() -> Result<()> {
    macro_rules! check {
        ($variant:ident,$ty:ty) => {{
            let t = tensor(
                &[2, 2],
                TensorBuffer::$variant(vec![0 as $ty, 1 as $ty, 2 as $ty, 3 as $ty].into()),
            );
            assert_eq!(
                floats(&image(&t, &Selection::default(), 4)?),
                vec![0., 1., 2., 3.]
            );
        }};
    }
    check!(U8, u8);
    check!(U16, u16);
    check!(U32, u32);
    check!(U64, u64);
    check!(I8, i8);
    check!(I16, i16);
    check!(I32, i32);
    check!(I64, i64);
    check!(F32, f32);
    check!(F64, f64);
    #[cfg(feature = "volumes")]
    {
        let t = tensor(
            &[2, 2],
            TensorBuffer::F16([0., 1., 2., 3.].map(half::f16::from_f32).to_vec().into()),
        );
        assert_eq!(
            floats(&image(&t, &Selection::default(), 4)?),
            vec![0., 1., 2., 3.]
        );
    }
    let value = (1u64 << 63) + (1u64 << 39) + 1;
    assert_ne!((value as f64 as f32).to_bits(), (value as f32).to_bits());
    let t = tensor(&[1], TensorBuffer::U64(vec![value].into()));
    assert_eq!(
        floats(&image(&t, &Selection::default(), 1)?)[0].to_bits(),
        (value as f32).to_bits()
    );
    let bits = [0x80000000, 0x7fc00123, 0x7f800000, 0xff800000];
    let t = tensor(
        &[2, 2],
        TensorBuffer::F32(bits.map(f32::from_bits).to_vec().into()),
    );
    assert_eq!(
        image(&t, &Selection::default(), 4)?.values,
        bits.into_iter()
            .flat_map(u32::to_le_bytes)
            .collect::<Vec<_>>()
    );
    assert!(
        image(
            &tensor(&[3], TensorBuffer::F32(vec![1., 2.].into())),
            &Selection::default(),
            4
        )
        .is_err()
    );
    Ok(())
}
#[test]
fn thin_slices_obey_one_pixel_budget_and_user_defaults_do_not_discard_indices() -> Result<()> {
    let tensor = tensor(
        &[100],
        TensorBuffer::F32((0..100).map(|v| v as f32).collect::<Vec<_>>().into()),
    );
    for selection in [
        Selection::default(),
        Selection {
            height: Some(Axis {
                dimension: 0,
                invert: false,
            }),
            ..Default::default()
        },
    ] {
        let small = image(&tensor, &selection, 1)?;
        assert_eq!((small.width, small.height), (1, 1));
        assert_eq!(floats(&small), vec![49.5]);
    }
    let dimensions = vec![
        Dimension {
            size: 4,
            name: None,
        },
        Dimension {
            size: 4,
            name: None,
        },
    ];
    assert!(
        selection::validate_request(
            &dimensions,
            &Selection {
                indices: [(0, 1)].into(),
                ..Default::default()
            }
        )
        .is_err()
    );
    assert!(
        selection::validate_request(
            &dimensions,
            &Selection {
                sliders: Some(vec![0]),
                ..Default::default()
            }
        )
        .is_err()
    );
    Ok(())
}
#[test]
fn pinned_finite_statistics_ranges_and_nonfinite_reduction() -> Result<()> {
    for (values, range) in [
        (vec![0., 0.5, 1.], [0., 1.]),
        (vec![1., 2., 200.], [0., 255.]),
        (vec![400., 400.], [399., 401.]),
        (vec![-20., 300., f32::NAN], [-20., 300.]),
        (vec![f32::NAN, f32::INFINITY], [0., 1.]),
    ] {
        let t = tensor(&[values.len() as u64], TensorBuffer::F32(values.into()));
        assert_eq!(value_range(&t), range);
    }
    let t = tensor(
        &[2, 2],
        TensorBuffer::F32(vec![1., f32::NAN, f32::INFINITY, 3.].into()),
    );
    assert_eq!(floats(&image(&t, &Selection::default(), 1)?), vec![2.]);
    Ok(())
}
