//! Decoder allocations are isolated from the host and bounded before System allocation.
//! Returning null invokes Rust's worker-only allocation failure path; the host reports it.
use std::alloc::{GlobalAlloc, Layout, System};
use std::sync::atomic::{AtomicUsize, Ordering};
struct BudgetAllocator;
static USED: AtomicUsize = AtomicUsize::new(0);
fn reserve(n: usize) -> bool {
    USED.fetch_update(Ordering::Relaxed, Ordering::Relaxed, |used| {
        used.checked_add(n)
            .filter(|v| *v <= rerun_xr_audio::worker::HEAP_BYTES)
    })
    .is_ok()
}
unsafe impl GlobalAlloc for BudgetAllocator {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        if !reserve(layout.size()) {
            return std::ptr::null_mut();
        }
        let p = unsafe { System.alloc(layout) };
        if p.is_null() {
            USED.fetch_sub(layout.size(), Ordering::Relaxed);
        }
        p
    }
    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        if !reserve(layout.size()) {
            return std::ptr::null_mut();
        }
        let p = unsafe { System.alloc_zeroed(layout) };
        if p.is_null() {
            USED.fetch_sub(layout.size(), Ordering::Relaxed);
        }
        p
    }
    unsafe fn dealloc(&self, ptr: *mut u8, layout: Layout) {
        unsafe { System.dealloc(ptr, layout) };
        USED.fetch_sub(layout.size(), Ordering::Relaxed);
    }
    unsafe fn realloc(&self, ptr: *mut u8, layout: Layout, size: usize) -> *mut u8 {
        let extra = size.saturating_sub(layout.size());
        if !reserve(extra) {
            return std::ptr::null_mut();
        }
        let p = unsafe { System.realloc(ptr, layout, size) };
        if p.is_null() {
            USED.fetch_sub(extra, Ordering::Relaxed);
        } else if size < layout.size() {
            USED.fetch_sub(layout.size() - size, Ordering::Relaxed);
        }
        p
    }
}
#[global_allocator]
static ALLOCATOR: BudgetAllocator = BudgetAllocator;
fn main() {
    let args = std::env::args_os().skip(1).collect::<Vec<_>>();
    if args.len() == 1 && args[0] == "--version" {
        println!(
            "rerun-xr-audio-worker {} SDK {}",
            env!("CARGO_PKG_VERSION"),
            rerun_xr_audio::SDK_REV
        );
        return;
    }
    if !args.is_empty() {
        eprintln!(
            "Usage: rerun-xr-audio-worker [--version]; decoder request is bounded JSON on stdin"
        );
        std::process::exit(2);
    }

    if let Err(e) = rerun_xr_audio::worker::run_stdio() {
        eprintln!("Audio worker: {e}");
        std::process::exit(1);
    }
}
