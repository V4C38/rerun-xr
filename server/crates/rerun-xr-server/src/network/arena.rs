//! Extra queued/conversion allocations are charged before ownership moves. One
//! live application entry per connection, including provided-hub scratch loans.
use super::*;
use std::sync::{
    OnceLock,
    atomic::{AtomicU64, Ordering},
};
const GLOBAL: u64 = 272 * 1024 * 1024 + 256 * 256;
const CONTROL_POOL: u64 = 16 * 1024 * 1024 + 256 * 256;
static QUEUED: OnceLock<Arc<AtomicU64>> = OnceLock::new();
/// Scratch borrows the admitted conversion arena; its retained-result floor
/// prevents using the same reservation for concurrent retained allocations.
pub struct WorkingArena(std::sync::Mutex<Arc<rerun_xr_ingest::paging::budget::PageCharge>>);
impl WorkingArena {
    pub fn new(charge: Arc<rerun_xr_ingest::paging::budget::PageCharge>) -> Arc<Self> {
        Arc::new(Self(std::sync::Mutex::new(charge)))
    }
    fn borrow(self: &Arc<Self>, bytes: u64, retained: u64) -> Result<transport::Lease> {
        let mut charge = self
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("Conversion arena poisoned"))?;
        anyhow::ensure!(
            charge.bytes().saturating_sub(retained) >= bytes,
            "Conversion scratch exceeds the admitted arena after retaining current scene"
        );
        let child = Arc::get_mut(&mut charge)
            .context("Conversion reservation shared outside its arena")?
            .split(bytes)?;
        Ok(Box::new(WorkingLoan {
            owner: self.clone(),
            charge: Some(child),
        }))
    }
    pub fn finish(self: Arc<Self>) -> Result<Arc<rerun_xr_ingest::paging::budget::PageCharge>> {
        let arena = Arc::try_unwrap(self)
            .map_err(|_| anyhow::anyhow!("Conversion scratch still borrowed"))?;
        arena
            .0
            .into_inner()
            .map_err(|_| anyhow::anyhow!("Conversion arena poisoned"))
    }
}
struct WorkingLoan {
    owner: Arc<WorkingArena>,
    charge: Option<Arc<rerun_xr_ingest::paging::budget::PageCharge>>,
}
impl Drop for WorkingLoan {
    fn drop(&mut self) {
        let mut parent = self
            .owner
            .0
            .lock()
            .unwrap_or_else(|error| error.into_inner());
        Arc::get_mut(&mut parent)
            .expect("Conversion reservation shared")
            .merge(self.charge.take().unwrap())
            .expect("Invalid conversion loan return");
    }
}
struct Local(Arc<AtomicU64>, u64);
impl Drop for Local {
    fn drop(&mut self) {
        self.0.fetch_sub(self.1, Ordering::AcqRel);
    }
}
struct Loan {
    _owner: Arc<Owner>,
    _local: Option<Local>,
    _source: Option<transport::Lease>,
    outbound: u64,
}
impl Drop for Loan {
    fn drop(&mut self) {
        self._local.take();
        self._source.take();
        if self.outbound > 0 {
            self._owner
                .queued
                .fetch_sub(self.outbound, Ordering::AcqRel);
            self._owner.released.notify_waiters();
        }
    }
}
#[derive(Default)]
struct Workspace {
    capacity: u64,
    used: u64,
    // The reservation is connection-owned; writer loans never reserve it again.
    charges: Vec<Arc<rerun_xr_ingest::paging::budget::PageCharge>>,
}
struct WorkspaceLoan {
    owner: Arc<Owner>,
    bytes: u64,
}
impl Drop for WorkspaceLoan {
    fn drop(&mut self) {
        let mut workspace = self
            .owner
            .workspace
            .lock()
            .unwrap_or_else(|error| error.into_inner());
        workspace.used -= self.bytes;
        self.owner.released.notify_one();
    }
}
#[derive(Clone)]
pub struct Account(Arc<Owner>);
struct Owner {
    queued: AtomicU64,
    workspace: std::sync::Mutex<Workspace>,
    released: tokio::sync::Notify,
    control: std::sync::Mutex<Option<transport::Lease>>,
    source: Option<Arc<paging_session::FileOwner>>,
    live: Option<rerun_xr_ingest::live::owner::ApplicationArena>,
    used: Arc<AtomicU64>,
}
impl Account {
    pub fn reserve_conversion(
        &self,
        arena: &Arc<WorkingArena>,
        bytes: usize,
        retained: u64,
    ) -> Result<transport::Lease> {
        let local = self.local(bytes as u64, false)?;
        let source = arena.borrow(bytes as u64, retained)?;
        Ok(Box::new(Loan {
            _owner: self.0.clone(),
            _local: Some(local),
            _source: Some(source),
            outbound: 0,
        }))
    }
    pub fn new(app: &App) -> Result<Self> {
        let account = Self(Arc::new(Owner {
            queued: AtomicU64::new(0),
            workspace: std::sync::Mutex::new(Workspace::default()),
            released: tokio::sync::Notify::new(),
            control: std::sync::Mutex::new(None),
            source: app.paged.clone(),
            live: app
                .live
                .as_ref()
                .map(|live| live.application_arena())
                .transpose()?,
            used: QUEUED.get_or_init(|| Arc::new(AtomicU64::new(0))).clone(),
        }));
        drop(account.reserve_priority(0, true)?);
        Ok(account)
    }
    fn local(&self, bytes: u64, control: bool) -> Result<Local> {
        let mut old = self.0.used.load(Ordering::Acquire);
        loop {
            let next = old
                .checked_add(bytes)
                .filter(|n| {
                    *n <= if control {
                        GLOBAL
                    } else {
                        GLOBAL - CONTROL_POOL
                    }
                })
                .context("Network working memory limit; current presentation retained")?;
            match self
                .0
                .used
                .compare_exchange_weak(old, next, Ordering::AcqRel, Ordering::Acquire)
            {
                Ok(_) => return Ok(Local(self.0.used.clone(), bytes)),
                Err(now) => old = now,
            }
        }
    }
    pub fn outbound(&self) -> transport::Admission {
        let account = self.clone();
        Arc::new(move |bytes, control| account.reserve_priority(bytes, control))
    }
    pub fn outbound_pending(&self) -> bool {
        self.0.queued.load(Ordering::Acquire) > 0
    }
    pub async fn wait_for_release(&self) {
        let notified = self.0.released.notified();
        tokio::pin!(notified);
        notified.as_mut().enable();
        if self.outbound_pending() {
            notified.await;
        }
    }
    pub fn workspace_missing(&self, bytes: u64) -> u64 {
        // Bounded growth steps prevent one reservation entry per changing byte.
        let step = 4 * 1024 * 1024;
        let target = bytes.div_ceil(step) * step;
        target.saturating_sub(
            self.0
                .workspace
                .lock()
                .unwrap_or_else(|error| error.into_inner())
                .capacity,
        )
    }
    pub fn grow_workspace(&self, charge: Arc<rerun_xr_ingest::paging::budget::PageCharge>) {
        let mut workspace = self
            .0
            .workspace
            .lock()
            .unwrap_or_else(|error| error.into_inner());
        workspace.capacity += charge.bytes();
        workspace.charges.push(charge);
    }
    fn borrow_workspace(&self, bytes: u64) -> Option<transport::Lease> {
        let mut workspace = self
            .0
            .workspace
            .lock()
            .unwrap_or_else(|error| error.into_inner());
        if bytes > workspace.capacity - workspace.used {
            return None;
        }
        workspace.used += bytes;
        Some(Box::new(WorkspaceLoan {
            owner: self.0.clone(),
            bytes,
        }))
    }
    fn reserve_priority(&self, bytes: usize, control: bool) -> Result<transport::Lease> {
        let bytes = u64::try_from(bytes)?;
        let local = self.local(bytes, control)?;
        let source: Option<transport::Lease> = if control {
            let mut pool = self
                .0
                .control
                .lock()
                .map_err(|_| anyhow::anyhow!("Network control pool poisoned"))?;
            if pool.is_none() {
                if let Some(source) = self.0.source.as_ref().and_then(|owner| owner.source()) {
                    *pool = Some(Box::new(source.budget.reserve(CONTROL_POOL)?));
                } else if let Some(live) = &self.0.live {
                    *pool = Some(Box::new(live.reserve(CONTROL_POOL)?));
                }
            }
            None
        } else if let Some(workspace) = self.borrow_workspace(bytes) {
            Some(workspace)
        } else if let Some(source) = self.0.source.as_ref().and_then(|owner| owner.source()) {
            Some(Box::new(source.budget.reserve(bytes)?))
        } else if let Some(live) = &self.0.live {
            Some(Box::new(live.reserve(bytes)?))
        } else {
            None
        };
        let outbound = if control { 0 } else { bytes };
        self.0.queued.fetch_add(outbound, Ordering::AcqRel);
        Ok(Box::new(Loan {
            _owner: self.0.clone(),
            _local: Some(local),
            _source: source,
            outbound,
        }))
    }
    pub fn reserve_with_hub(&self, hub: &mut StoreHub, bytes: usize) -> Result<transport::Lease> {
        let bytes = u64::try_from(bytes)?;
        let local = self.local(bytes, false)?;
        let source: Option<transport::Lease> =
            if let Some(source) = self.0.source.as_ref().and_then(|owner| owner.source()) {
                Some(Box::new(source.budget.reserve(bytes)?))
            } else if let Some(live) = &self.0.live {
                Some(Box::new(live.reserve_with_hub(hub, bytes)?))
            } else {
                None
            };
        Ok(Box::new(Loan {
            _owner: self.0.clone(),
            _local: Some(local),
            _source: source,
            outbound: 0,
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rerun_xr_ingest::paging::budget::PageBudget;
    fn account() -> Account {
        Account(Arc::new(Owner {
            queued: AtomicU64::new(0),
            workspace: std::sync::Mutex::new(Workspace::default()),
            released: tokio::sync::Notify::new(),
            control: std::sync::Mutex::new(None),
            source: None,
            live: None,
            used: Arc::new(AtomicU64::new(0)),
        }))
    }
    #[test]
    fn conversion_scratch_partitions_and_returns_the_existing_arena() -> Result<()> {
        let budget = PageBudget::new(128)?;
        let arena = WorkingArena::new(budget.reserve(128)?);
        let loan = arena.borrow(80, 48)?;
        assert_eq!(budget.used(), 128);
        assert!(arena.borrow(1, 48).is_err());
        drop(loan);
        let mut returned = arena.finish()?;
        assert_eq!(returned.bytes(), 128);
        Arc::get_mut(&mut returned).unwrap().shrink_to(48)?;
        assert_eq!(budget.used(), 48);
        drop(returned);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
    #[tokio::test]
    async fn queued_release_wakes_deferred_work_after_accounting_retires() -> Result<()> {
        let account = account();
        let loan = account.reserve_priority(1, false)?;
        assert!(account.outbound_pending());
        let waiting = account.clone();
        let task = tokio::spawn(async move {
            waiting.wait_for_release().await;
        });
        tokio::task::yield_now().await;
        drop(loan);
        tokio::time::timeout(std::time::Duration::from_secs(1), task).await??;
        assert!(!account.outbound_pending());
        assert_eq!(account.0.used.load(Ordering::Acquire), 0);
        tokio::time::timeout(
            std::time::Duration::from_millis(10),
            account.wait_for_release(),
        )
        .await?;
        Ok(())
    }
    #[test]
    fn retained_workspace_is_not_charged_again_and_outlives_the_connection() -> Result<()> {
        let budget = PageBudget::new(8 * 1024 * 1024)?;
        let account = account();
        account.grow_workspace(budget.reserve(account.workspace_missing(1))?);
        assert_eq!(budget.used(), 4 * 1024 * 1024);
        assert_eq!(account.workspace_missing(3 * 1024 * 1024), 0);
        let loan = account.reserve_priority(2 * 1024 * 1024, false)?;
        assert_eq!(budget.used(), 4 * 1024 * 1024);
        assert!(account.borrow_workspace(3 * 1024 * 1024).is_none());
        drop(loan);
        assert!(account.borrow_workspace(4 * 1024 * 1024).is_some());
        let last = account.reserve_priority(1, false)?;
        drop(account);
        assert_eq!(budget.used(), 4 * 1024 * 1024);
        drop(last);
        assert_eq!(budget.used(), 0);
        Ok(())
    }
}
