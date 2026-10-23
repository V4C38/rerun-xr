//! Host executable; reusable source preparation lives in the package library.
fn main() -> anyhow::Result<()> {
    rerun_xr_server::run_host()
}
