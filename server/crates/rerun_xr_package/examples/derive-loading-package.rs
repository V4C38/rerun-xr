fn main() -> anyhow::Result<()> {
    let args: Vec<_> = std::env::args().collect();
    anyhow::ensure!(
        args.len() == 5,
        "usage: derive-loading-package derive|verify INPUT OUTPUT hocap|ur5-hanoi|go2-moving|lossless"
    );
    let profile = args[4].parse()?;
    let input = std::path::Path::new(&args[2]);
    let output = std::path::Path::new(&args[3]);
    let receipt = match args[1].as_str() {
        "derive" => rerun_xr_package::loading_derivative::derive(input, output, profile)?,
        "verify" => rerun_xr_package::loading_derivative::verify(input, output, profile)?,
        _ => anyhow::bail!("expected derive or verify"),
    };
    println!("{}", serde_json::to_string_pretty(&receipt)?);
    Ok(())
}
