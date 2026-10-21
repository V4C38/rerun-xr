//! Pinned re_renderer::RobustBounds two-pass framing semantics, using original
//! finite source centers above peak alpha5 (all centers if none meet alpha5).
//! Geometry culling uses separate full covariance bounds in the client.
use rerun_xr_protocol::splats::Splat;
pub fn region(source: &[Splat]) -> Option<([f32; 3], [f32; 3])> {
    let opaque = source
        .iter()
        .any(|s| s.rgba[3] >= 5 && s.center.iter().all(|v| v.is_finite()));
    let statistics = |bounds: Option<([f64; 3], [f64; 3])>| {
        let mut count = 0u64;
        let mut sum = [0f64; 3];
        let mut squares = [0f64; 3];
        for s in source {
            if (opaque && s.rgba[3] < 5) || s.center.iter().any(|v| !v.is_finite()) {
                continue;
            }
            let p = s.center.map(f64::from);
            if bounds.is_some_and(|(lo, hi)| (0..3).any(|a| p[a] < lo[a] || p[a] > hi[a])) {
                continue;
            }
            count += 1;
            for a in 0..3 {
                sum[a] += p[a];
                squares[a] += p[a] * p[a];
            }
        }
        if count < 2 {
            return None;
        }
        let mean = std::array::from_fn::<_, 3, _>(|a| sum[a] / count as f64);
        let sigma = std::array::from_fn::<_, 3, _>(|a| {
            (squares[a] / count as f64 - mean[a] * mean[a])
                .max(0.)
                .sqrt()
        });
        Some((mean, sigma))
    };
    let (mean, sigma) = statistics(None)?;
    let lo = std::array::from_fn(|a| mean[a] - 2. * sigma[a]);
    let hi = std::array::from_fn(|a| mean[a] + 2. * sigma[a]);
    let (mean, sigma) = statistics(Some((lo, hi)))?;
    Some((
        std::array::from_fn(|a| (mean[a] - 2. * sigma[a]) as f32),
        std::array::from_fn(|a| (mean[a] + 2. * sigma[a]) as f32),
    ))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_source_outliers_do_not_dominate_or_change_with_delivered_density() {
        let mut source: Vec<_> = (0..20)
            .map(|i| Splat {
                center: [i as f32 / 20., i as f32 / 10., 0.],
                scale: [0.1; 3],
                quaternion: [0., 0., 0., 1.],
                rgba: [0, 0, 0, 128],
                sh: vec![],
            })
            .collect();
        source.push(Splat {
            center: [10000.; 3],
            rgba: [0, 0, 0, 4],
            ..source[0].clone()
        });
        source.push(Splat {
            center: [1000.; 3],
            ..source[0].clone()
        });
        let (lo, hi) = region(&source).unwrap();
        assert!(lo[0] > -1. && hi[0] < 2. && hi[1] < 3. && hi[2] == 0.);
    }
}
