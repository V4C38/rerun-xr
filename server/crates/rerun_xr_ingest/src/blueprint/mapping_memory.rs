//! Selector allocation admission before evaluation. All arithmetic is checked.
use anyhow::{Context, Result, ensure};
use re_chunk::external::arrow::array::Array;
use std::sync::atomic::{AtomicU64, Ordering};
const LIMIT: u64 = 32 * 1024 * 1024;
static WORKING: AtomicU64 = AtomicU64::new(0);
#[derive(Debug)]
pub struct MappingBusy;
impl std::fmt::Display for MappingBusy {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("Concurrent mapping scratch is busy; previous scene retained")
    }
}
impl std::error::Error for MappingBusy {}
pub struct Charge {
    bytes: u64,
}
impl Charge {
    pub fn acquire(bytes: u64) -> Result<Self> {
        ensure!(
            bytes <= LIMIT,
            "Mapping query needs more than 32 MiB scratch"
        );
        WORKING
            .fetch_update(Ordering::AcqRel, Ordering::Acquire, |old| {
                old.checked_add(bytes).filter(|new| *new <= LIMIT)
            })
            .map_err(|_| anyhow::Error::new(MappingBusy))?;
        Ok(Self { bytes })
    }
}
impl Drop for Charge {
    fn drop(&mut self) {
        WORKING.fetch_sub(self.bytes, Ordering::AcqRel);
    }
}
/// Conservative before-execution upper bound: pipes can multiply packed widths,
/// so nested pack counts compose multiplicatively rather than being summed.
/// Text is the parsed selector's canonical Display, not a loose JSON expression.
#[cfg(test)]
pub fn scratch_bytes(input: &dyn Array, canonical: &str) -> Result<u64> {
    scratch_for_cast(input, canonical, 64)
}
pub fn scratch_for_cast(input: &dyn Array, canonical: &str, bytes_per_value: u64) -> Result<u64> {
    fn shape(data: &re_chunk::external::arrow::array::ArrayData, depth: usize) -> Result<u64> {
        ensure!(depth <= 64, "Mapping input nesting exceeds bound");
        let mut count = data.len() as u64;
        for child in data.child_data() {
            count = count
                .checked_add(shape(child, depth + 1)?)
                .context("Mapping shape overflow")?;
        }
        Ok(count)
    }
    let count = shape(&input.to_data(), 0)?;
    let input_bytes = (input.get_buffer_memory_size() as u64)
        .checked_mul(if bytes_per_value >= 64 { 2 } else { 1 })
        .context("Mapping string expansion overflow")?;
    let mut bound = input_bytes
        .checked_add(
            count
                .checked_mul(bytes_per_value + canonical.len() as u64)
                .context("Mapping scratch overflow")?,
        )
        .context("Mapping scratch overflow")?;
    for _ in canonical.match_indices("pack(") {
        bound = bound
            .checked_mul(canonical.len() as u64 + 1)
            .context("Mapping pack scratch overflow")?;
        ensure!(
            bound <= LIMIT,
            "Mapping pack expansion exceeds scratch budget"
        );
    }
    ensure!(
        bound <= LIMIT,
        "Mapping source or selector exceeds scratch budget"
    );
    Ok(bound.max(4096))
}
#[cfg(test)]
mod tests {
    use super::*;
    use re_chunk::external::arrow::array::{Float64Array, NullArray};
    #[test]
    fn reject_zero_buffer_huge_cardinality_before_execution() {
        assert!(scratch_bytes(&NullArray::new(1_000_000), ".").is_err());
    }
    #[test]
    fn nested_packs_admit_or_fail_before_evaluation() -> Result<()> {
        let input = Float64Array::from(vec![1.0, 2.0]);
        assert!(scratch_bytes(&input, "pack(., .)")? >= 4096);
        assert!(
            scratch_bytes(&input, "pack(., .) | pack(., .) | pack(., .) | pack(., .)").is_err()
        );
        Ok(())
    }
}
