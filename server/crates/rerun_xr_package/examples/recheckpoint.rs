fn main() -> anyhow::Result<()> {
    let args: Vec<_> = std::env::args_os().collect();
    anyhow::ensure!(args.len() == 3, "usage: recheckpoint SOURCE DESTINATION");
    println!(
        "{}",
        rerun_xr_package::recheckpoint::recheckpoint(
            std::path::Path::new(&args[1]),
            std::path::Path::new(&args[2])
        )?
    );
    Ok(())
}
