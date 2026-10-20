use anyhow::Result;
use clap::{Parser, Subcommand};
use re_log_types::EntityPath;
use std::path::PathBuf;

#[derive(Parser)]
#[command(about = "M0: inspect Rerun point counts and transforms using upstream EntityDb")]
struct Args {
    #[command(subcommand)]
    command: Command,
}

#[derive(Subcommand)]
enum Command {
    /// Generate the reproducible three-entity, three-time RRD fixture.
    Fixture { output: PathBuf },
    /// Inspect any upstream-supported file, HTTP recording, MCAP, or gRPC proxy.
    Inspect {
        source: String,
        #[arg(long, default_value_t = 30)]
        seconds: u64,
        #[arg(long)]
        live_snapshot: bool,
        #[arg(long)]
        timeline: Option<String>,
        #[arg(long, value_delimiter = ',', allow_hyphen_values = true)]
        times: Vec<i64>,
        #[arg(long)]
        entity: Vec<String>,
        #[arg(long, default_value = "/")]
        target: String,
    },
    /// Page one entity/time from an RRD manifest without loading the whole recording.
    Lazy {
        path: PathBuf,
        #[arg(long)]
        timeline: String,
        #[arg(long, allow_hyphen_values = true)]
        time: i64,
        #[arg(long)]
        entity: String,
    },
    /// Inspect a local RRD at explicit times on a named timeline.
    Open {
        path: PathBuf,
        #[arg(long)]
        timeline: String,
        #[arg(
            long,
            value_delimiter = ',',
            required = true,
            allow_hyphen_values = true
        )]
        times: Vec<i64>,
        #[arg(long, required = true)]
        entity: Vec<String>,
        #[arg(long, default_value = "/")]
        target: String,
    },
}

fn main() -> Result<()> {
    match Args::parse().command {
        Command::Fixture { output } => rerun_xr_ingest::write_fixture(&output),
        Command::Inspect {
            source,
            seconds,
            live_snapshot,
            timeline,
            times,
            entity,
            target,
        } => {
            let (mut hub, report) = rerun_xr_ingest::source::load(
                &source,
                std::time::Duration::from_secs(seconds),
                live_snapshot,
            )?;
            let samples = if let Some(timeline) = timeline {
                let entities: Vec<_> = entity.into_iter().map(EntityPath::from).collect();
                hub.sample(&timeline, &times, &entities, &EntityPath::from(target))?
            } else {
                anyhow::ensure!(
                    times.is_empty() && entity.is_empty(),
                    "Provide --timeline with --times and --entity"
                );
                Vec::new()
            };
            println!(
                "{}",
                serde_json::to_string_pretty(
                    &serde_json::json!({"load": report, "catalog": hub.catalog(), "inventory": hub.inventory(), "samples": samples})
                )?
            );
            Ok(())
        }
        Command::Lazy {
            path,
            timeline,
            time,
            entity,
        } => {
            let sample = futures::executor::block_on(rerun_xr_ingest::lazy::sample(
                &path,
                &timeline,
                time,
                &EntityPath::from(entity),
            ))?;
            println!("{}", serde_json::to_string_pretty(&sample)?);
            Ok(())
        }
        Command::Open {
            path,
            timeline,
            times,
            entity,
            target,
        } => {
            let mut hub = rerun_xr_ingest::open_rrd(&path)?;
            let entities: Vec<_> = entity.into_iter().map(EntityPath::from).collect();
            let samples = hub.sample(&timeline, &times, &entities, &EntityPath::from(target))?;
            println!("{}", serde_json::to_string_pretty(&samples)?);
            Ok(())
        }
    }
}
