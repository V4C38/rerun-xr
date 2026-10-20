//! Bounded ROS 2 CDR1 decoding; alignment starts after the encapsulation header.
use anyhow::{Context, Result, bail, ensure};
#[derive(Clone, Debug, PartialEq)]
pub struct Header {
    pub stamp_ns: i64,
    pub frame_id: String,
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Pose {
    pub translation: [f64; 3],
    pub rotation: [f64; 4],
}
pub struct CdrReader<'a> {
    bytes: &'a [u8],
    offset: usize,
    little: bool,
}
impl<'a> CdrReader<'a> {
    pub fn new(bytes: &'a [u8]) -> Result<Self> {
        ensure!(
            bytes.len() >= 4 && bytes[0] == 0 && matches!(bytes[1], 0 | 1),
            "Unsupported ROS CDR encapsulation (CDR1 required)"
        );
        ensure!(
            bytes.len() <= 64 * 1024 * 1024,
            "ROS message exceeds 64MiB admission limit"
        );
        Ok(Self {
            bytes,
            offset: 4,
            little: bytes[1] == 1,
        })
    }
    fn take<const N: usize>(&mut self, alignment: usize) -> Result<[u8; N]> {
        let padding = (alignment - (self.offset - 4) % alignment) % alignment;
        let start = self
            .offset
            .checked_add(padding)
            .context("CDR alignment overflow")?;
        let end = start.checked_add(N).context("CDR size overflow")?;
        let value = self
            .bytes
            .get(start..end)
            .context("Truncated ROS CDR field")?
            .try_into()?;
        self.offset = end;
        Ok(value)
    }
    pub fn u8(&mut self) -> Result<u8> {
        Ok(self.take::<1>(1)?[0])
    }
    pub fn bool(&mut self) -> Result<bool> {
        match self.u8()? {
            0 => Ok(false),
            1 => Ok(true),
            _ => bail!("Invalid CDR boolean"),
        }
    }
    pub fn i32(&mut self) -> Result<i32> {
        let b = self.take::<4>(4)?;
        Ok(if self.little {
            i32::from_le_bytes(b)
        } else {
            i32::from_be_bytes(b)
        })
    }
    pub fn u32(&mut self) -> Result<u32> {
        let b = self.take::<4>(4)?;
        Ok(if self.little {
            u32::from_le_bytes(b)
        } else {
            u32::from_be_bytes(b)
        })
    }
    pub fn f32(&mut self) -> Result<f32> {
        Ok(f32::from_bits(self.u32()?))
    }
    pub fn f64(&mut self) -> Result<f64> {
        let b = self.take::<8>(8)?;
        Ok(if self.little {
            f64::from_le_bytes(b)
        } else {
            f64::from_be_bytes(b)
        })
    }
    pub fn sequence_len(&mut self, max: usize) -> Result<usize> {
        let n = self.u32()? as usize;
        ensure!(n <= max, "ROS sequence exceeds element budget");
        Ok(n)
    }
    pub fn string(&mut self) -> Result<String> {
        let len = self.sequence_len(1024 * 1024)?;
        ensure!(len > 0, "CDR string lacks terminating NUL");
        let end = self
            .offset
            .checked_add(len)
            .context("CDR string length overflow")?;
        let value = self
            .bytes
            .get(self.offset..end)
            .context("Truncated CDR string")?;
        ensure!(value[len - 1] == 0, "CDR string lacks terminating NUL");
        ensure!(
            !value[..len - 1].contains(&0),
            "CDR string contains embedded NUL"
        );
        let value = std::str::from_utf8(&value[..len - 1])?.to_owned();
        self.offset = end;
        Ok(value)
    }
    pub fn bytes(&mut self) -> Result<&'a [u8]> {
        let len = self.sequence_len(64 * 1024 * 1024)?;
        let end = self
            .offset
            .checked_add(len)
            .context("CDR byte sequence overflow")?;
        let value = self
            .bytes
            .get(self.offset..end)
            .context("Truncated CDR byte sequence")?;
        self.offset = end;
        Ok(value)
    }
    pub fn duration_ns(&mut self) -> Result<i64> {
        let sec = self.i32()?;
        let ns = self.u32()?;
        ensure!(ns < 1_000_000_000, "Invalid ROS nanosecond field");
        Ok(i64::from(sec) * 1_000_000_000 + i64::from(ns))
    }
    pub fn header(&mut self) -> Result<Header> {
        Ok(Header {
            stamp_ns: self.duration_ns()?,
            frame_id: self.string()?,
        })
    }
    pub fn vec3(&mut self) -> Result<[f64; 3]> {
        Ok([self.f64()?, self.f64()?, self.f64()?])
    }
    pub fn quaternion(&mut self) -> Result<[f64; 4]> {
        Ok([self.f64()?, self.f64()?, self.f64()?, self.f64()?])
    }
    pub fn pose(&mut self) -> Result<Pose> {
        Ok(Pose {
            translation: self.vec3()?,
            rotation: self.quaternion()?,
        })
    }
    pub fn color(&mut self) -> Result<[f32; 4]> {
        Ok([self.f32()?, self.f32()?, self.f32()?, self.f32()?])
    }
    pub fn finish(&self) -> Result<()> {
        ensure!(
            self.bytes[self.offset..].len() < 8
                && self.bytes[self.offset..].iter().all(|b| *b == 0),
            "Unexpected trailing ROS CDR fields"
        );
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn alignment_is_relative_to_payload_and_endian_is_explicit() -> Result<()> {
        for little in [true, false] {
            let mut bytes = vec![0, u8::from(little), 0, 0, 127, 0, 0, 0, 0, 0, 0, 0];
            bytes.extend(if little {
                3.5f64.to_le_bytes()
            } else {
                3.5f64.to_be_bytes()
            });
            let mut reader = CdrReader::new(&bytes)?;
            assert_eq!(reader.u8()?, 127);
            assert_eq!(reader.f64()?, 3.5);
            reader.finish()?;
        }
        assert!(CdrReader::new(&[0, 3, 0, 0]).is_err());
        let mut invalid = CdrReader::new(&[0, 1, 0, 0, 255, 255, 255, 255])?;
        assert!(invalid.string().is_err());
        let mut invalid = CdrReader::new(&[0, 1, 0, 0, 2])?;
        assert!(invalid.bool().is_err());
        Ok(())
    }
}
