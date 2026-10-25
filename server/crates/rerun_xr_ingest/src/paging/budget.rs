//! Reservations are shared by all recordings, page-cache entries and query leases.
//! Dropping a cache entry cannot release its reservation while a query still uses it.
use anyhow::{Result, ensure};
use std::sync::{
    Arc,
    atomic::{AtomicU64, Ordering},
};
#[derive(Debug)]
pub struct PageAdmissionError {
    pub limit: u64,
    pub resident: u64,
    pub requested: u64,
}
impl std::fmt::Display for PageAdmissionError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "Paging memory admission exceeds shared{}byte limit (resident{}, requested{})",
            self.limit, self.resident, self.requested
        )
    }
}
impl std::error::Error for PageAdmissionError {}
#[derive(Debug)]
pub struct PageBudget {
    limit: u64,
    used: AtomicU64,
    peak: AtomicU64,
}
impl PageBudget {
    pub fn new(limit: u64) -> Result<Arc<Self>> {
        ensure!(limit > 0, "Paging budget must be positive");
        Ok(Arc::new(Self {
            limit,
            used: AtomicU64::new(0),
            peak: AtomicU64::new(0),
        }))
    }
    pub fn limit(&self) -> u64 {
        self.limit
    }
    pub fn used(&self) -> u64 {
        self.used.load(Ordering::Acquire)
    }
    pub fn peak(&self) -> u64 {
        self.peak.load(Ordering::Acquire)
    }
    pub fn reserve(self: &Arc<Self>, bytes: u64) -> Result<Arc<PageCharge>> {
        let mut old = self.used();
        loop {
            let next = old.checked_add(bytes).filter(|&value| value <= self.limit);
            let Some(next) = next else {
                return Err(PageAdmissionError {
                    limit: self.limit,
                    resident: old,
                    requested: bytes,
                }
                .into());
            };
            match self
                .used
                .compare_exchange_weak(old, next, Ordering::AcqRel, Ordering::Acquire)
            {
                Ok(_) => {
                    self.peak.fetch_max(next, Ordering::Relaxed);
                    return Ok(Arc::new(PageCharge {
                        budget: self.clone(),
                        bytes,
                    }));
                }
                Err(value) => old = value,
            }
        }
    }
}
#[derive(Debug)]
pub struct PageCharge {
    budget: Arc<PageBudget>,
    bytes: u64,
}
impl PageCharge {
    /// Transfer ownership inside an admitted arena without changing process usage.
    /// Both resulting leases remain charged until their respective owners retire.
    pub fn split(&mut self, bytes: u64) -> Result<Arc<Self>> {
        ensure!(
            bytes <= self.bytes,
            "Cannot split beyond admitted reservation"
        );
        self.bytes -= bytes;
        Ok(Arc::new(Self {
            budget: self.budget.clone(),
            bytes,
        }))
    }
    /// Return a uniquely owned child after its temporary allocations retire.
    pub fn merge(&mut self, mut child: Arc<Self>) -> Result<()> {
        ensure!(
            Arc::ptr_eq(&self.budget, &child.budget),
            "Cannot merge different process budgets"
        );
        let child = Arc::get_mut(&mut child)
            .ok_or_else(|| anyhow::anyhow!("Cannot merge a borrowed reservation"))?;
        let total = self
            .bytes
            .checked_add(child.bytes)
            .ok_or_else(|| anyhow::anyhow!("Reservation merge overflow"))?;
        child.bytes = 0;
        self.bytes = total;
        Ok(())
    }
    pub fn bytes(&self) -> u64 {
        self.bytes
    }
    pub fn shrink_to(&mut self, bytes: u64) -> Result<()> {
        ensure!(
            bytes <= self.bytes,
            "Cannot grow an admitted memory reservation"
        );
        self.budget
            .used
            .fetch_sub(self.bytes - bytes, Ordering::AcqRel);
        self.bytes = bytes;
        Ok(())
    }
}
impl Drop for PageCharge {
    fn drop(&mut self) {
        let old = self.budget.used.fetch_sub(self.bytes, Ordering::AcqRel);
        debug_assert!(old >= self.bytes);
    }
}
#[derive(Clone, Default)]
pub struct PageGeneration(Arc<AtomicU64>);
#[derive(Clone)]
pub struct PageTicket {
    generation: Arc<AtomicU64>,
    value: u64,
}
#[derive(Debug)]
pub struct PageCancelled;
impl std::fmt::Display for PageCancelled {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("Paged source request was superseded")
    }
}
impl std::error::Error for PageCancelled {}
impl PageGeneration {
    pub fn next(&self) -> PageTicket {
        let value = self.0.fetch_add(1, Ordering::AcqRel).wrapping_add(1);
        PageTicket {
            generation: self.0.clone(),
            value,
        }
    }
    pub fn cancel(&self) {
        self.0.fetch_add(1, Ordering::AcqRel);
    }
}
impl PageTicket {
    pub fn check(&self) -> Result<()> {
        if self.generation.load(Ordering::Acquire) != self.value {
            Err(PageCancelled.into())
        } else {
            Ok(())
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn split_transfers_charge_and_failed_split_is_atomic() -> Result<()> {
        let budget = PageBudget::new(100)?;
        let mut parent = budget.reserve(100)?;
        let child = Arc::get_mut(&mut parent).unwrap().split(60)?;
        assert_eq!(budget.used(), 100);
        assert_eq!(parent.bytes(), 40);
        assert!(Arc::get_mut(&mut parent).unwrap().split(41).is_err());
        assert_eq!(parent.bytes(), 40);
        drop(parent);
        assert_eq!(budget.used(), 60);
        assert!(budget.reserve(41).is_err());
        drop(child);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
    #[test]
    fn merge_rejects_borrowed_or_foreign_leases_without_changing_the_parent() -> Result<()> {
        let budget = PageBudget::new(100)?;
        let mut parent = budget.reserve(100)?;
        let child = Arc::get_mut(&mut parent).unwrap().split(60)?;
        assert!(
            Arc::get_mut(&mut parent)
                .unwrap()
                .merge(child.clone())
                .is_err()
        );
        assert_eq!(parent.bytes(), 40);
        assert_eq!(budget.used(), 100);
        let other_budget = PageBudget::new(30)?;
        let other = other_budget.reserve(30)?;
        assert!(
            Arc::get_mut(&mut parent)
                .unwrap()
                .merge(other.clone())
                .is_err()
        );
        assert_eq!(parent.bytes(), 40);
        assert_eq!(other_budget.used(), 30);
        Arc::get_mut(&mut parent).unwrap().merge(child)?;
        assert_eq!(parent.bytes(), 100);
        assert_eq!(budget.used(), 100);
        drop(parent);
        drop(other);
        assert_eq!(budget.used(), 0);
        assert_eq!(other_budget.used(), 0);
        Ok(())
    }
    #[test]
    fn leases_preserve_charge_and_failed_admission_is_atomic() -> Result<()> {
        let budget = PageBudget::new(100)?;
        let cached = budget.reserve(70)?;
        let query = cached.clone();
        drop(cached);
        assert_eq!(budget.used(), 70);
        assert!(budget.reserve(31).is_err());
        assert_eq!(budget.used(), 70);
        let spare = budget.reserve(30)?;
        assert_eq!(budget.peak(), 100);
        drop(query);
        assert_eq!(budget.used(), 30);
        drop(spare);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
    #[test]
    fn stale_work_does_not_publish_after_reverse_seek_or_source_switch() -> Result<()> {
        let generation = PageGeneration::default();
        let a = generation.next();
        a.check()?;
        let b = generation.next();
        assert!(a.check().unwrap_err().is::<PageCancelled>());
        b.check()?;
        generation.cancel();
        assert!(b.check().is_err());
        Ok(())
    }
}
