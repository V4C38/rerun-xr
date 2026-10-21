//! Shared byte loans consume one application registry entry, not one entry per packet.
use super::*;
#[derive(Clone)]
pub struct ApplicationArena(Arc<Inner>);
struct Inner {
    lease: LiveApplicationLease,
    bytes: std::sync::atomic::AtomicU64,
    gate: Mutex<()>,
}
pub struct ApplicationCharge {
    arena: ApplicationArena,
    bytes: u64,
}
impl LiveSourceHandle {
    /// Initialize outside the StoreHub lock. All subsequent supplied-hub loans
    /// retain hub -> arena -> retention ordering.
    pub fn application_arena(&self) -> Result<ApplicationArena> {
        Ok(ApplicationArena(Arc::new(Inner {
            lease: self.reserve_application(0)?,
            bytes: std::sync::atomic::AtomicU64::new(0),
            gate: Mutex::new(()),
        })))
    }
}
impl ApplicationArena {
    pub fn reserve(&self, bytes: u64) -> Result<Arc<ApplicationCharge>> {
        let source = self.0.lease.source.clone();
        let mut hub = source
            .hub
            .lock()
            .map_err(|_| anyhow::anyhow!("StoreHub poisoned"))?;
        self.reserve_with_hub(&mut hub, bytes)
    }
    pub fn reserve_with_hub(
        &self,
        hub: &mut StoreHub,
        bytes: u64,
    ) -> Result<Arc<ApplicationCharge>> {
        let _gate = self
            .0
            .gate
            .lock()
            .map_err(|_| anyhow::anyhow!("Application arena poisoned"))?;
        let next = self
            .0
            .bytes
            .load(Ordering::Acquire)
            .checked_add(bytes)
            .context("Application loan overflow")?;
        self.0.lease.update_with_hub(hub, next)?;
        self.0.bytes.store(next, Ordering::Release);
        Ok(Arc::new(ApplicationCharge {
            arena: self.clone(),
            bytes,
        }))
    }
    pub fn bytes(&self) -> u64 {
        self.0.bytes.load(Ordering::Acquire)
    }
}
impl Drop for ApplicationCharge {
    fn drop(&mut self) {
        let _gate = self.arena.0.gate.lock().unwrap_or_else(|p| p.into_inner());
        let mut retention = self
            .arena
            .0
            .lease
            .source
            .shared
            .retention
            .lock()
            .unwrap_or_else(|p| p.into_inner());
        let previous = self.arena.0.bytes.load(Ordering::Acquire);
        debug_assert!(previous >= self.bytes);
        let next = previous.saturating_sub(self.bytes);
        if let Some(value) = retention.application_bytes.get_mut(&self.arena.0.lease.id) {
            *value = next;
            retention.options.external_bytes = retention
                .options
                .external_bytes
                .saturating_sub(self.bytes)
                .max(retention.base_external_bytes);
        }
        self.arena.0.bytes.store(next, Ordering::Release);
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn many_loans_share_one_entry_and_admit_under_owned_hub() -> Result<()> {
        let hub = Arc::new(Mutex::new(StoreHub::default()));
        let (mut source, _) =
            LiveSource::serve("127.0.0.1:0".parse()?, hub.clone(), LiveOptions::default())?;
        let base = source.handle().memory_usage()?.0;
        let arena = source.handle().application_arena()?;
        let loans = (0..100)
            .map(|_| arena.reserve(1024))
            .collect::<Result<Vec<_>>>()?;
        assert_eq!(arena.bytes(), 102400);
        assert_eq!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .application_bytes
                .len(),
            1
        );
        assert_eq!(source.handle().memory_usage()?.0, base + 102400);
        let extra = {
            let mut owned = hub.lock().unwrap();
            arena.reserve_with_hub(&mut owned, 4096)?
        };
        assert!(arena.reserve(u64::MAX).is_err());
        assert_eq!(arena.bytes(), 106496);
        drop(loans);
        assert_eq!(arena.bytes(), 4096);
        drop(extra);
        assert_eq!(arena.bytes(), 0);
        let after_close = arena.reserve(8192)?;
        source.close()?;
        drop(after_close);
        assert_eq!(arena.bytes(), 0);
        drop(arena);
        assert!(
            source
                .shared
                .retention
                .lock()
                .unwrap()
                .application_bytes
                .is_empty()
        );
        Ok(())
    }
}
