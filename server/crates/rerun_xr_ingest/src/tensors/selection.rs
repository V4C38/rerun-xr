//! Pinned tensor dimension-selection semantics, independent of extraction/delivery.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

#[derive(Clone, Debug, Default, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Axis {
    pub dimension: u32,
    #[serde(default)]
    pub invert: bool,
}
#[derive(Clone, Debug, Default, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Selection {
    pub width: Option<Axis>,
    pub height: Option<Axis>,
    #[serde(default, deserialize_with = "deserialize_indices")]
    pub indices: BTreeMap<u32, u64>,
    pub sliders: Option<Vec<u32>>,
}
#[derive(Clone, Debug, Serialize)]
pub struct Dimension {
    pub size: u64,
    pub name: Option<String>,
}
#[derive(Clone, Debug, Serialize)]
pub struct Resolved {
    pub width: Option<Axis>,
    pub height: Option<Axis>,
    pub indices: BTreeMap<u32, u64>,
    pub sliders: Vec<u32>,
    pub source_width: usize,
    pub source_height: usize,
}
pub fn resolve(shape: &[Dimension], selection: &Selection) -> Result<Resolved> {
    ensure!(
        !shape.is_empty() && shape.len() <= 32,
        "Tensor rank must be1..32"
    );
    ensure!(
        shape.iter().all(|d| d.size > 0
            && d.size <= usize::MAX as u64
            && d.name.as_ref().is_none_or(|name| name.len() <= 1024)),
        "Invalid tensor dimensions"
    );
    let last = shape.len() as u32 - 1;
    let clamp = |axis: &Axis| Axis {
        dimension: axis.dimension.min(last),
        invert: axis.invert,
    };
    let mut width = selection.width.as_ref().map(clamp);
    let mut height = selection.height.as_ref().map(clamp);
    if width
        .as_ref()
        .zip(height.as_ref())
        .is_some_and(|(w, h)| w.dimension == h.dimension)
    {
        height = None;
    }
    if shape.len() >= 2 {
        let (dw, dh) = default_axes(shape);
        if width.is_none() {
            let dimension = if height.as_ref().is_some_and(|h| h.dimension as usize == dw) {
                (0..shape.len()).find(|&d| d != dw).unwrap()
            } else {
                dw
            };
            width = Some(Axis {
                dimension: dimension as u32,
                invert: named(&shape[dimension]) == "left",
            });
        }
        if height.is_none() {
            let dimension = if width.as_ref().is_some_and(|w| w.dimension as usize == dh) {
                (0..shape.len()).find(|&d| d != dh).unwrap()
            } else {
                dh
            };
            height = Some(Axis {
                dimension: dimension as u32,
                invert: named(&shape[dimension]) == "up",
            });
        }
    } else if width.is_none() && height.is_none() {
        width = Some(Axis {
            dimension: 0,
            invert: false,
        });
    }
    let displayed = |dimension: u32| {
        width.as_ref().is_some_and(|a| a.dimension == dimension)
            || height.as_ref().is_some_and(|a| a.dimension == dimension)
    };
    let indices = shape
        .iter()
        .enumerate()
        .filter(|(i, _)| !displayed(*i as u32))
        .map(|(i, d)| {
            (
                i as u32,
                selection
                    .indices
                    .get(&(i as u32))
                    .copied()
                    .unwrap_or(d.size / 2)
                    .min(d.size - 1),
            )
        })
        .collect::<BTreeMap<_, _>>();
    let sliders = selection.sliders.as_ref().map_or_else(
        || indices.keys().copied().collect(),
        |sliders| {
            sliders
                .iter()
                .copied()
                .filter(|&d| d <= last && !displayed(d))
                .collect::<std::collections::BTreeSet<_>>()
                .into_iter()
                .collect()
        },
    );
    let source_width = width
        .as_ref()
        .map_or(1, |a| shape[a.dimension as usize].size as usize);
    let source_height = height
        .as_ref()
        .map_or(1, |a| shape[a.dimension as usize].size as usize);
    Ok(Resolved {
        width,
        height,
        indices,
        sliders,
        source_width,
        source_height,
    })
}
fn named(dimension: &Dimension) -> String {
    dimension.name.as_deref().unwrap_or("").to_lowercase()
}
fn default_axes(shape: &[Dimension]) -> (usize, usize) {
    let mut width = None;
    let mut height = None;
    for (i, d) in shape.iter().enumerate() {
        match named(d).as_str() {
            "w" | "width" | "right" | "left" => width = Some(i),
            "h" | "height" | "up" | "down" => height = Some(i),
            _ => {}
        }
    }
    let mut longest = 0;
    let mut second = 0;
    for (i, d) in shape.iter().enumerate() {
        if d.size > shape[longest].size {
            second = longest;
            longest = i;
        } else if d.size > shape[second].size {
            second = i;
        }
    }
    if longest == second {
        longest = 0;
        second = 1;
    }
    match (width, height) {
        (Some(w), Some(h)) if w != h => (w, h),
        (Some(w), _) => (w, if w == longest { second } else { longest }),
        (_, Some(h)) => (if h == longest { second } else { longest }, h),
        _ if (longest == 0 && second == 1) || (longest == 1 && second == 0) => (1, 0),
        _ => (longest, second),
    }
}

/// User controls are transactional: unlike recorded fallback settings, never clamp bad input.
pub fn validate_request(shape: &[Dimension], request: &Selection) -> Result<()> {
    let rank = shape.len() as u32;
    for axis in [&request.width, &request.height].into_iter().flatten() {
        ensure!(axis.dimension < rank, "Unknown tensor axis");
    }
    ensure!(
        request
            .width
            .as_ref()
            .zip(request.height.as_ref())
            .is_none_or(|(w, h)| w.dimension != h.dimension),
        "Tensor display axes must differ"
    );
    for (&dimension, &index) in &request.indices {
        ensure!(
            dimension < rank && index < shape[dimension as usize].size,
            "Tensor index outside shape"
        );
        ensure!(
            ![&request.width, &request.height]
                .into_iter()
                .flatten()
                .any(|a| a.dimension == dimension),
            "Tensor index overlaps display axis"
        );
    }
    let resolved = resolve(shape, request)?;
    ensure!(
        request
            .indices
            .keys()
            .all(|d| resolved.indices.contains_key(d)),
        "Tensor index overlaps a default display axis"
    );
    if let Some(sliders) = &request.sliders {
        ensure!(
            sliders.iter().all(|d| resolved.indices.contains_key(d)),
            "Tensor slider overlaps a default display axis"
        );
    }
    if let Some(sliders) = &request.sliders {
        let unique = sliders
            .iter()
            .copied()
            .collect::<std::collections::BTreeSet<_>>();
        ensure!(
            unique.len() == sliders.len()
                && sliders.iter().all(|&d| d < rank
                    && ![&request.width, &request.height]
                        .into_iter()
                        .flatten()
                        .any(|a| a.dimension == d)),
            "Invalid tensor slider dimensions"
        );
    }
    Ok(())
}

fn deserialize_indices<'de, D: serde::Deserializer<'de>>(
    deserializer: D,
) -> std::result::Result<BTreeMap<u32, u64>, D::Error> {
    struct Indices;
    impl<'de> serde::de::Visitor<'de> for Indices {
        type Value = BTreeMap<u32, u64>;
        fn expecting(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
            f.write_str("at most32 unique unsigned dimension keys")
        }
        fn visit_map<M: serde::de::MapAccess<'de>>(
            self,
            mut access: M,
        ) -> std::result::Result<Self::Value, M::Error> {
            use serde::de::Error as _;
            let mut indices = BTreeMap::new();
            while let Some((key, value)) = access.next_entry::<String, u64>()? {
                let dimension = key.parse::<u32>().map_err(M::Error::custom)?;
                if dimension.to_string() != key
                    || dimension >= 32
                    || indices.len() >= 32
                    || indices.insert(dimension, value).is_some()
                {
                    return Err(M::Error::custom(
                        "Invalid or duplicate tensor dimension key",
                    ));
                }
            }
            Ok(indices)
        }
    }
    deserializer.deserialize_map(Indices)
}
