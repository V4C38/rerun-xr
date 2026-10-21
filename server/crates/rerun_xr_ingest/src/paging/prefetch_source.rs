use super::prefetch::PrefetchRequest;
use anyhow::Result;
use std::collections::BTreeSet;
/// Speculative times for admitted visible source paths. Dependency paths (TF,
/// inherited annotations and registered RGB) are planned for each candidate;
/// they do not invent visible streams. At most64 distinct clocks are inspected
/// and256 nearest times retained. More clocks defer to ordinary current queries.
/// This proposal never changes actual source sampling or timestamps.
pub fn visible_times(
    source: &super::source::PagedSource,
    page: &super::plan::CompiledPage,
    request: PrefetchRequest,
    ticket: &super::budget::PageTicket,
) -> Result<Vec<i64>> {
    request.window()?;
    let mut candidates = BTreeSet::new();
    let mut clocks = BTreeSet::new();
    'paths: for path in &page.visible_paths {
        for entry in source.index.entries_for(&page.store, path, &page.timeline) {
            ticket.check()?;
            if entry.key.component.starts_with('@')
                || entry.key.component.ends_with("#nonempty")
                || clocks.contains(&entry.sha256)
            {
                continue;
            }
            if clocks.len() >= 64 {
                break 'paths;
            }
            clocks.insert(&entry.sha256);
            let Some(times) = source.index.times(&entry.key, ticket)? else {
                continue;
            };
            let source_hz = source
                .index
                .source_rate(&entry.key, request.temporal)
                .unwrap_or(0.);
            let per_source = PrefetchRequest {
                source_hz,
                ..request
            };
            for time in per_source.times(times.as_ref())? {
                candidates.insert((
                    (time as i128 - request.cursor as i128).abs(),
                    time < request.cursor,
                    time,
                ));
                if candidates.len() > request.limit {
                    candidates.pop_last();
                }
            }
        }
    }
    Ok(candidates.into_iter().map(|(_, _, time)| time).collect())
}
