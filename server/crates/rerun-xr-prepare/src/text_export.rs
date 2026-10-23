//! Original log/document components share the bounded spool, with a disjoint stream namespace.
use anyhow::{Context, Result};
use rerun_xr_package::{PackageWriter, json_bytes, text_case::TextCaseTable};
use rerun_xr_server::preparation::PreparationSource;
use serde_json::Value;
use std::{
    io::{BufWriter, Write},
    path::Path,
};

pub async fn export(
    source: &mut PreparationSource,
    writer: &mut PackageWriter,
    scratch: &Path,
    selections: &[(String, [i64; 2])],
) -> Result<Value> {
    let sources = source.text_sources()?;
    let mut spool = crate::plot_export::PlotSpool::new(scratch)?;
    for (timeline, range) in selections {
        let times = tempfile::NamedTempFile::new_in(scratch)?;
        let mut output = BufWriter::new(times.as_file());
        source.visit_source_times(timeline, |time| {
            if (range[0]..=range[1]).contains(&time) {
                output.write_all(&time.to_le_bytes())?;
            }
            Ok(())
        })?;
        output.flush()?;
        drop(output);
        let mut start = range[0];
        let mut count = 0;
        let mut previous = None;
        for time in crate::Times::open(times.path())? {
            let time = time?;
            if count == 512 {
                let end = previous.context("Missing text page endpoint")?;
                for batch in sources.chunks(64) {
                    source
                        .visit_text_components(timeline, [start, end], batch, |descriptor, rows| {
                            spool.append_text(timeline, descriptor, rows)
                        })
                        .await?;
                }
                start = end.checked_add(1).context("Text interval overflow")?;
                count = 0;
            }
            count += 1;
            previous = Some(time);
        }
        for batch in sources.chunks(64) {
            source
                .visit_text_components(timeline, [start, range[1]], batch, |descriptor, rows| {
                    spool.append_text(timeline, descriptor, rows)
                })
                .await?;
        }
    }
    writer.write(
        "queries/text-case.json",
        &json_bytes(&TextCaseTable::build())?,
    )?;
    spool.finish_as(writer, "queries/texts.json", 0x10000)
}
