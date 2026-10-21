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
struct Local(Arc<AtomicU64>, u64);
impl Drop for Local {
    fn drop(&mut self) {
        self.0.fetch_sub(self.1, Ordering::AcqRel);
    }
}
struct Loan {
    _owner: Arc<Owner>,
    _local: Local,
    _source: Option<transport::Lease>,
}
#[derive(Clone)]
pub struct Account(Arc<Owner>);
struct Owner {
    control: std::sync::Mutex<Option<transport::Lease>>,
    source: Option<Arc<paging_session::FileOwner>>,
    live: Option<rerun_xr_ingest::live::owner::ApplicationArena>,
    used: Arc<AtomicU64>,
}
impl Account {
    pub fn new(app: &App) -> Result<Self> {
        let account = Self(Arc::new(Owner {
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
        } else if let Some(source) = self.0.source.as_ref().and_then(|owner| owner.source()) {
            Some(Box::new(source.budget.reserve(bytes)?))
        } else if let Some(live) = &self.0.live {
            Some(Box::new(live.reserve(bytes)?))
        } else {
            None
        };
        Ok(Box::new(Loan {
            _owner: self.0.clone(),
            _local: local,
            _source: source,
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
            _local: local,
            _source: source,
        }))
    }
}
