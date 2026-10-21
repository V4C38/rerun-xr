//! Repack authored verification inputs into one indexed RRD without changing messages.
use anyhow::{Result, ensure};
use re_log_msg::LogMsg;
use std::io::{BufReader, Cursor, Write};
fn main() -> Result<()> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    ensure!(
        args.len() >= 3,
        "output.rrd input1.rrd input2.rrd [...] required"
    );
    ensure!(
        !std::path::Path::new(&args[0]).exists(),
        "Refusing to overwrite an existing recording"
    );
    let mut messages = Vec::new();
    for path in &args[1..] {
        ensure!(
            std::fs::metadata(path)?.len() <= 64 * 1024 * 1024,
            "Verification input exceeds64MiB"
        );
        let decoder = re_log_encoding::rrd::Decoder::<LogMsg>::decode_eager(BufReader::new(
            std::fs::File::open(path)?,
        ))?;
        for message in decoder {
            ensure!(messages.len() < 100_000, "Too many verification messages");
            messages.push(message?);
        }
    }
    let encoded = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    let decoded = re_log_encoding::rrd::Decoder::<LogMsg>::decode_eager(Cursor::new(&encoded))?
        .collect::<std::result::Result<Vec<_>, _>>()?;
    ensure!(decoded == messages, "Repack changed original LogMsg values");
    let mut file = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&args[0])?;
    file.write_all(&encoded)?;
    println!(
        "PASS: {} original LogMsg values round-trip unchanged into one indexed RRD ({} bytes)",
        messages.len(),
        encoded.len()
    );
    Ok(())
}
