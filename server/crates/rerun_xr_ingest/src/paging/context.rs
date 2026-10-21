//! Synchronous scoped source index, analogous to the existing live-sampling scope.
//! Never keep this scope across `.await`; paging completes before extraction.
use super::{budget::PageTicket, index::TimeIndex};
use anyhow::Result;
use std::{cell::RefCell, collections::BTreeSet, sync::Arc};
#[derive(Clone)]
pub struct SourceIndexScope {
    pub index: Arc<TimeIndex>,
    pub stores: Arc<BTreeSet<String>>,
    pub ticket: PageTicket,
    pub(crate) uniform: Arc<super::uniform_index::UniformIndex>,
    pub(crate) video: Arc<super::video_index::VideoIndex>,
}
thread_local! {static ACTIVE:RefCell<Option<SourceIndexScope>>=const{RefCell::new(None)};}
pub fn with_index<T>(scope: SourceIndexScope, operation: impl FnOnce() -> Result<T>) -> Result<T> {
    struct Restore(Option<SourceIndexScope>);
    impl Drop for Restore {
        fn drop(&mut self) {
            ACTIVE.with(|cell| *cell.borrow_mut() = self.0.take());
        }
    }
    scope.ticket.check()?;
    let _restore = Restore(ACTIVE.with(|cell| cell.replace(Some(scope))));
    operation()
}
pub(crate) fn current(store: &str) -> Option<SourceIndexScope> {
    ACTIVE.with(|cell| {
        cell.borrow()
            .as_ref()
            .filter(|source| source.stores.contains(store))
            .cloned()
    })
}
