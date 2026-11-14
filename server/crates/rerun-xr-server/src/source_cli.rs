//! Source-mode spellings from the public brief; legacy long flags remain unchanged.
use anyhow::{Context, Result, ensure};
use std::ffi::OsString;

pub fn normalize(args: impl IntoIterator<Item = OsString>) -> Result<Vec<OsString>> {
    let mut args: Vec<_> = args.into_iter().collect();
    match args.get(1).and_then(|value| value.to_str()) {
        Some("open") => args[1] = "--file".into(),
        Some("connect") => args[1] = "--connect".into(),
        Some("serve") => {
            let mut port = 9876u16;
            if let Some(index) = args.iter().position(|value| value == "--port") {
                port = args
                    .get(index + 1)
                    .and_then(|value| value.to_str())
                    .context("serve --port requires an integer")?
                    .parse()?;
                ensure!(port > 0, "serve --port must be nonzero");
                args.drain(index..=index + 1);
            }
            args[1] = "--serve".into();
            args.insert(2, format!("127.0.0.1:{port}").into());
        }
        _ => {}
    }
    Ok(args)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn parsed(input: &[&str]) -> Result<super::super::Args> {
        use clap::Parser;
        Ok(super::super::Args::try_parse_from(normalize(
            input.iter().map(|value| OsString::from(*value)),
        )?)?)
    }
    #[test]
    fn promised_source_modes_keep_legacy_options_and_loopback_ingress() -> Result<()> {
        assert_eq!(
            parsed(&["host", "open", "https://example.test/data.png"])?
                .file
                .unwrap()
                .to_str(),
            Some("https://example.test/data.png")
        );
        assert_eq!(
            parsed(&["host", "connect", "rerun+http://127.0.0.1:9877/proxy"])?
                .connect
                .as_deref(),
            Some("rerun+http://127.0.0.1:9877/proxy")
        );
        assert_eq!(
            parsed(&["host", "serve", "--port", "12345"])?
                .serve
                .unwrap()
                .to_string(),
            "127.0.0.1:12345"
        );
        assert_eq!(parsed(&["host", "serve"])?.serve.unwrap().port(), 9876);
        assert!(parsed(&["host", "serve", "--port"]).is_err());
        assert!(parsed(&["host", "serve", "--port", "0"]).is_err());
        assert_eq!(
            parsed(&["host", "--file", "recording.rrd"])?
                .file
                .unwrap()
                .to_str(),
            Some("recording.rrd")
        );
        Ok(())
    }
    #[test]
    fn showcase_doctor_does_not_weaken_source_exclusivity() {
        assert!(parsed(&["host"]).is_err());
        assert!(parsed(&["host", "--serve", "127.0.0.1:9876", "--fixture"]).is_err());
        assert!(parsed(&["host", "--go2-showcase", "showcase.json"]).is_ok());
        assert!(parsed(&["host", "--doctor", "--go2-showcase", "showcase.json"]).is_ok());
        assert!(parsed(&["host", "--go2-showcase", "showcase.json", "--fixture"]).is_err());
    }
}
