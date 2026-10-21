//! Web Mercator arithmetic stays f64 until clipped panel-space vertices are produced.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
pub const LAT_LIMIT: f64 = 85.0511287798066;
pub const EARTH_CIRCUMFERENCE: f64 = 40_075_016.685_578_49;
pub const MAX_TILES: usize = 16;
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
pub struct Viewport {
    pub center: [f64; 2],
    pub zoom: f64,
}
impl Viewport {
    pub fn checked(center: [f64; 2], zoom: f64) -> Result<Self> {
        ensure!(
            center.iter().all(|v| v.is_finite())
                && (-90.0..=90.0).contains(&center[0])
                && zoom.is_finite()
                && (0.0..=19.0).contains(&zoom),
            "Invalid map center/zoom"
        );
        Ok(Self {
            center: [center[0], wrap_lon(center[1])],
            zoom,
        })
    }
    pub fn world_pixels(&self) -> f64 {
        256.0 * 2f64.powf(self.zoom)
    }
    pub fn project(&self, p: [f64; 2]) -> [f64; 2] {
        let center = world(self.center);
        let point = world(p);
        let dx = (point[0] - center[0] + 0.5).rem_euclid(1.) - 0.5;
        [
            dx * self.world_pixels(),
            (point[1] - center[1]) * self.world_pixels(),
        ]
    }
    pub fn pan(&self, pixels: [f64; 2]) -> Self {
        let c = world(self.center);
        Self {
            center: latlon([
                c[0] - pixels[0] / self.world_pixels(),
                c[1] - pixels[1] / self.world_pixels(),
            ]),
            zoom: self.zoom,
        }
    }
    pub fn tiles(&self) -> Result<Vec<TilePlacement>> {
        let z = self.zoom.floor() as u8;
        let n = 1i64 << z;
        let center = world(self.center);
        let scale = 2f64.powf(self.zoom - z as f64);
        let half_x = 640. / 2. / 256. / scale;
        let half_y = 320. / 2. / 256. / scale;
        let cx = center[0] * n as f64;
        let cy = center[1] * n as f64;
        let mut result = Vec::new();
        for y in (cy - half_y).floor() as i64..=(cy + half_y).floor() as i64 {
            if y < 0 || y >= n {
                continue;
            }
            for x in (cx - half_x).floor() as i64..=(cx + half_x).floor() as i64 {
                result.push(TilePlacement {
                    z,
                    x: x.rem_euclid(n) as u32,
                    y: y as u32,
                    wrap: x.div_euclid(n) as i32,
                });
            }
        }
        ensure!(result.len() <= MAX_TILES, "Map viewport exceeds16 tiles");
        Ok(result)
    }
}
#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd, Hash, Serialize, Deserialize)]
pub struct TileKey {
    pub z: u8,
    pub x: u32,
    pub y: u32,
}
impl TileKey {
    pub fn validate(self) -> Result<Self> {
        ensure!(
            self.z <= 19 && self.x < (1u32 << self.z) && self.y < (1u32 << self.z),
            "Invalid map tile coordinate"
        );
        Ok(self)
    }
}
#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize, Deserialize)]
pub struct TilePlacement {
    pub z: u8,
    pub x: u32,
    pub y: u32,
    pub wrap: i32,
}
impl TilePlacement {
    pub fn key(self) -> TileKey {
        TileKey {
            z: self.z,
            x: self.x,
            y: self.y,
        }
    }
}
pub fn wrap_lon(lon: f64) -> f64 {
    if (-180.0..180.0).contains(&lon) {
        lon
    } else {
        (lon + 180.).rem_euclid(360.) - 180.
    }
}
pub fn world(p: [f64; 2]) -> [f64; 2] {
    let lat = p[0].clamp(-LAT_LIMIT, LAT_LIMIT).to_radians();
    [
        (wrap_lon(p[1]) + 180.) / 360.,
        (1. - (lat.tan() + 1. / lat.cos()).ln() / std::f64::consts::PI) / 2.,
    ]
}
pub fn latlon(p: [f64; 2]) -> [f64; 2] {
    [
        (std::f64::consts::PI * (1. - 2. * p[1].clamp(0., 1.)))
            .sinh()
            .atan()
            .to_degrees(),
        wrap_lon(p[0] * 360. - 180.),
    ]
}
/// Smallest longitude arc avoids zooming an antimeridian track out to the whole planet.
pub fn fit(points: impl IntoIterator<Item = [f64; 2]>) -> Viewport {
    let mut ys = Vec::new();
    let mut xs = Vec::new();
    for p in points {
        if p.iter().all(|v| v.is_finite()) {
            let w = world(p);
            xs.push(w[0]);
            ys.push(w[1]);
        }
    }
    if xs.is_empty() {
        return Viewport {
            center: [0., 0.],
            zoom: 1.,
        };
    }
    xs.sort_by(f64::total_cmp);
    let mut gap = (0., 0usize);
    for i in 0..xs.len() {
        let next = if i + 1 < xs.len() {
            xs[i + 1]
        } else {
            xs[0] + 1.
        };
        if next - xs[i] > gap.0 {
            gap = (next - xs[i], i);
        }
    }
    let start = xs[(gap.1 + 1) % xs.len()];
    let width = 1. - gap.0;
    let lo = ys.iter().copied().fold(f64::INFINITY, f64::min);
    let hi = ys.iter().copied().fold(f64::NEG_INFINITY, f64::max);
    let size = (((width * 256.) / 560.).max(((hi - lo) * 256.) / 240.)).max(2f64.powi(-16));
    Viewport {
        center: latlon([start + width / 2., (lo + hi) / 2.]),
        zoom: (-size.log2()).clamp(0., 16.),
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_equator_poles_dateline_fractional_tiles_and_roundtrip() -> Result<()> {
        assert_eq!(world([0., 0.]), [0.5, 0.5]);
        assert!((world([90., 0.])[1]).abs() < 1e-12);
        assert!((world([-90., 0.])[1] - 1.).abs() < 1e-12);
        let view = Viewport::checked([10., 179.9], 3.5)?;
        let point = view.project([10., -179.9]);
        assert!((point[0] - 1.6090607643000557).abs() < 1e-10);
        assert_eq!(point[1], 0.);
        let fitted = fit([[10., 179.9], [10., -179.9]]);
        assert!(fitted.zoom > 10. && fitted.center[1].abs() > 179.);
        for zoom in [0., 1.5, 19.] {
            for center in [[0., 0.], [90., 180.], [-90., -180.]] {
                let v = Viewport::checked(center, zoom)?;
                assert!(v.tiles()?.len() <= MAX_TILES);
                for tile in v.tiles()? {
                    tile.key().validate()?;
                }
            }
        }
        let v = Viewport::checked([55.1234567890123, 12.9876543210987], 19.)?;
        let changed = v.pan([1., -1.]);
        assert_ne!(v.center, changed.center);
        assert!(changed.center[0].to_bits() != v.center[0].to_bits());
        assert!(Viewport::checked([91., 0.], 1.).is_err());
        assert!(Viewport::checked([0., 0.], f64::NAN).is_err());
        Ok(())
    }
}
