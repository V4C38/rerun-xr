//! Bounded streaming adaptation of pinned re_renderer's PLY mesh semantics.
//! See UPSTREAM-DAE-PLY.json for source revision and original licenses.
use super::*;
use ply_rs_bw::ply::{Encoding, Property, PropertyAccess, PropertyType, ScalarType};
use std::collections::BTreeSet;

const KNOWN: [&str; 10] = [
    "x", "y", "z", "nx", "ny", "nz", "red", "green", "blue", "alpha",
];

/// Parse one scalar without letting the general PLY parser allocate untrusted lists.
struct Scalars<'a> {
    data: &'a [u8],
    offset: usize,
    encoding: Encoding,
}
impl Scalars<'_> {
    fn scalar(&mut self, kind: &ScalarType) -> Result<Property> {
        use ScalarType::*;
        if self.encoding == Encoding::Ascii {
            while self.offset < self.data.len() && self.data[self.offset].is_ascii_whitespace() {
                self.offset += 1;
            }
            let start = self.offset;
            while self.offset < self.data.len() && !self.data[self.offset].is_ascii_whitespace() {
                self.offset += 1;
            }
            let text = std::str::from_utf8(&self.data[start..self.offset])?;
            ensure!(
                !text.is_empty() && text.len() <= 128,
                "PLY scalar is missing or exceeds bounded token length"
            );
            return Ok(match kind {
                Char => Property::Char(text.parse()?),
                UChar => Property::UChar(text.parse()?),
                Short => Property::Short(text.parse()?),
                UShort => Property::UShort(text.parse()?),
                Int => Property::Int(text.parse()?),
                UInt => Property::UInt(text.parse()?),
                Float => Property::Float(text.parse()?),
                Double => Property::Double(text.parse()?),
            });
        }
        let n = match kind {
            Char | UChar => 1,
            Short | UShort => 2,
            Int | UInt | Float => 4,
            Double => 8,
        };
        let end = self
            .offset
            .checked_add(n)
            .context("PLY scalar offset overflow")?;
        let bytes = self
            .data
            .get(self.offset..end)
            .context("Truncated binary PLY scalar")?;
        self.offset = end;
        let little = self.encoding == Encoding::BinaryLittleEndian;
        macro_rules! value {
            ($ty:ty) => {{
                let a = bytes.try_into()?;
                if little {
                    <$ty>::from_le_bytes(a)
                } else {
                    <$ty>::from_be_bytes(a)
                }
            }};
        }
        Ok(match kind {
            Char => Property::Char(bytes[0] as i8),
            UChar => Property::UChar(bytes[0]),
            Short => Property::Short(value!(i16)),
            UShort => Property::UShort(value!(u16)),
            Int => Property::Int(value!(i32)),
            UInt => Property::UInt(value!(u32)),
            Float => Property::Float(value!(f32)),
            Double => Property::Double(value!(f64)),
        })
    }
    fn index(&mut self, kind: &ScalarType) -> Result<usize> {
        let n = match self.scalar(kind)? {
            Property::Char(v) => usize::try_from(v)?,
            Property::UChar(v) => v as usize,
            Property::Short(v) => usize::try_from(v)?,
            Property::UShort(v) => v as usize,
            Property::Int(v) => usize::try_from(v)?,
            Property::UInt(v) => usize::try_from(v)?,
            _ => bail!("PLY list counts and face indices require integers"),
        };
        Ok(n)
    }
}

fn integral(kind: &ScalarType) -> bool {
    !matches!(kind, ScalarType::Float | ScalarType::Double)
}

pub(super) fn load(bytes: &[u8], budget: &mut Budget<'_>) -> Result<CpuAsset> {
    // Bound the header before the third-party header parser creates strings/maps.
    let header_end = bytes
        .windows(11)
        .position(|v| v == b"end_header\n")
        .map(|i| i + 11)
        .or_else(|| {
            bytes
                .windows(12)
                .position(|v| v == b"end_header\r\n")
                .map(|i| i + 12)
        })
        .context("PLY is missing end_header")?;
    ensure!(header_end <= 64 * 1024, "PLY header exceeds64KiB admission");
    let header_text = std::str::from_utf8(&bytes[..header_end])?;
    ensure!(
        header_text.lines().count() <= 512 && header_text.lines().all(|v| v.len() <= 1024),
        "PLY header metadata exceeds admission"
    );
    budget.decoded(
        header_end
            .checked_mul(8)
            .context("PLY header budget overflow")?,
    )?;
    #[derive(Default)]
    struct Ignored;
    impl PropertyAccess for Ignored {
        fn new() -> Self {
            Self
        }
    }
    let mut reader = ply_rs_bw::parser::Reader::new(std::io::Cursor::new(&bytes[..header_end]));
    let header = ply_rs_bw::parser::Parser::<Ignored>::new().read_header(&mut reader)?;
    ensure!(header.elements.len() <= 64, "PLY element count exceeds64");
    let vertices = header
        .elements
        .get("vertex")
        .context("PLY mesh requires vertex element")?
        .count;
    ensure!(
        vertices > 0 && vertices <= budget.limits.vertices,
        "PLY vertex count exceeds admission before allocation"
    );
    let faces = header
        .elements
        .get("face")
        .context("PLY mesh requires a face element")?;
    ensure!(
        faces.count <= budget.limits.triangles,
        "PLY face count exceeds admission before allocation"
    );
    let face_property = ["vertex_indices", "vertex_index"]
        .into_iter()
        .find(|name| {
            faces.properties.get(*name).is_some_and(
                |p| matches!(&p.data_type, PropertyType::List(_, kind) if integral(kind)),
            )
        })
        .context("PLY mesh faces require vertex_indices or vertex_index as a list of integers")?;
    let mut source = Scalars {
        data: &bytes[header_end..],
        offset: 0,
        encoding: header.encoding,
    };
    let mut tile = MeshTile::default();
    budget.geometry(vertices, 0)?;
    tile.positions.try_reserve_exact(vertices)?;
    tile.normals.try_reserve_exact(vertices)?;
    tile.colours.try_reserve_exact(vertices)?;
    let mut ignored = BTreeSet::new();
    for (_, element) in &header.elements {
        ensure!(
            element.properties.len() <= 128
                && element.count <= budget.limits.vertices.max(budget.limits.triangles),
            "PLY element/properties exceed admission"
        );
        if element.name != "vertex" && element.name != "face" {
            ignored.insert(format!("element {}", element.name));
        }
        for _ in 0..element.count {
            let mut p = [None; 6];
            let mut c = [None; 4];
            for (_, property) in &element.properties {
                let selected = element.name == "face" && property.name == face_property;
                if let PropertyType::List(count_kind, value_kind) = &property.data_type {
                    ensure!(integral(count_kind), "PLY list count must be integer");
                    let count = source.index(count_kind)?;
                    // Every value requires at least one source byte. No huge reserve or
                    // per-face temporary Vec is ever created, even for ignored properties.
                    ensure!(
                        count <= bytes.len().saturating_sub(header_end + source.offset),
                        "PLY list exceeds remaining source payload"
                    );
                    ensure!(
                        count
                            <= budget
                                .limits
                                .vertices
                                .max(budget.limits.triangles)
                                .saturating_add(2),
                        "PLY list exceeds bounded scalar admission"
                    );
                    let mut first = 0;
                    let mut previous = 0;
                    for i in 0..count {
                        if selected {
                            let index = source.index(value_kind)?;
                            ensure!(index < vertices, "PLY face index is outside vertex array");
                            let index = u32::try_from(index)?;
                            if i == 0 {
                                first = index;
                            } else if i >= 2 {
                                budget.geometry(0, 1)?;
                                if tile.indices.len() + 3 > tile.indices.capacity() {
                                    let extra = 12_288usize
                                        .min(
                                            budget
                                                .limits
                                                .triangles
                                                .saturating_mul(3)
                                                .saturating_sub(tile.indices.len()),
                                        )
                                        .max(3);
                                    budget.decoded(
                                        extra
                                            .checked_mul(4)
                                            .context("PLY index allocation overflow")?,
                                    )?;
                                    tile.indices.try_reserve_exact(extra)?;
                                }
                                tile.indices.extend([first, previous, index]);
                            }
                            previous = index;
                        } else {
                            source.scalar(value_kind)?;
                        }
                    }
                    if !selected {
                        ignored.insert(format!("{}.{}", element.name, property.name));
                    }
                } else if let PropertyType::Scalar(kind) = &property.data_type {
                    let value = source.scalar(kind)?;
                    if element.name == "vertex" {
                        if let Some(i) = KNOWN.iter().position(|name| *name == property.name) {
                            if i < 6 {
                                p[i] = value.to_f32_lossy();
                            } else {
                                c[i - 6] = value.to_u8_color_lossy();
                            }
                        } else {
                            ignored.insert(format!("vertex.{}", property.name));
                        }
                    } else if !selected {
                        ignored.insert(format!("{}.{}", element.name, property.name));
                    }
                }
            }
            if element.name == "vertex" {
                tile.positions.push([
                    p[0].context("PLY mesh vertices require x")?,
                    p[1].context("PLY mesh vertices require y")?,
                    p[2].unwrap_or(0.),
                ]);
                tile.normals
                    .push(if let [Some(x), Some(y), Some(z)] = [p[3], p[4], p[5]] {
                        [x, y, z]
                    } else {
                        [0.; 3]
                    });
                tile.colours
                    .push(if let [Some(r), Some(g), Some(b)] = [c[0], c[1], c[2]] {
                        [r, g, b, c[3].unwrap_or(255)]
                    } else {
                        [255; 4]
                    });
            }
        }
    }
    validate(&tile)?;
    ensure!(
        !tile.indices.is_empty(),
        "PLY mesh requires at least one face with3 or more indices"
    );
    let mut asset = CpuAsset::default();
    if !ignored.is_empty() {
        asset.warnings.push(format!(
            "PLY ignored unsupported source fields: {}",
            ignored.into_iter().take(32).collect::<Vec<_>>().join(", ")
        ));
    }
    asset.meshes.push(tile);
    asset.instances.push(AssetInstance {
        mesh_index: 0,
        asset_from_mesh: identity(),
    });
    Ok(asset)
}
