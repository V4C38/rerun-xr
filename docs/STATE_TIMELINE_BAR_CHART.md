# StateTimeline and BarChart feature

This feature adds complete recorded StateTimeline and BarChart panels through the
existing per-view source, transactional scene, pointer and presentation paths.
It introduces no binary layout changes and leaves minor-0 readers untouched.

The source implementation follows the repository-pinned Rerun revision
`da3164fcb09437b5b32375460a8626cd3f960ddd`. Relevant primary source paths are
`crates/views/re_view_state_timeline/src/visualizer.rs`,
`crates/views/re_view_bar_chart/src/visualizer_system.rs`, and the generated
`StateChange`, `StateConfiguration`, `BarChart`, `TimeAxis`, `PlotLegend` and
`VisualizerComponentMapping` SDK schemas. Verify exact source names against the
pinned checkout when updating the upstream revision; these archetypes are
explicitly unstable upstream.

## Source and presentation contract

State windows query original rows and neighboring transitions rather than
sampling at a geometry rate. They preserve original lane indices, null/empty
gaps, repeated-state suppression, RowId ordering for same-time rows, recursive
clears, configured visibility, first-match labels/colors and static null clocks.
The independently indexed pager reserves the bootstrap, shape, next boundary,
configuration and clear dependencies without broadening view membership.
Visibility filters and the viewport remain independent.

Bars preserve all eleven native tensor buffer kinds through extraction and
convert display geometry to f64, matching the pinned viewer's precision limits.
The source inspector remains the way to inspect original U64/I64 bytes. Widths
are signed and broadcast the last supplied value; abscissa is a left edge and a
short supplied abscissa truncates by zip. Nonfinite geometry is counted. A
segment-tree interval algorithm preserves visible extrema for unordered or
widely overlapping bars without allocating a source-count-by-pixel matrix.
All visible copies share one vertex budget, and metadata exposes the reduction.

Recorded view filters, titles, titlebar visibility, time viewport and visibility
ranges, state configuration, bar width/color overrides, plot bounds and legend
corner survive source-to-client delivery. Active StateVisualizer source-component
bindings support native scalar, Boolean and string batches. Unsupported selectors,
replacement sources, multiple active instructions on one source and tensor
replacement overrides produce visible diagnostics. They are never silently
interpreted as an arbitrary instruction or as the source's native archetype.

The Unity panels use existing theme/chrome/fonts, clipping, arc placement,
workspace animation and the production nearest/captured pointer router. Pointer
16 belongs to state panels and 17 to bars. Shared source selection honors
non-interactive overrides. Controls request actual source windows and lane pages;
the previous complete canvas stays visible while a request is in flight. Eight
bounded geometry parts and 48 recycled text objects per panel avoid growing lists.

## Verification and evidence

`export-categorical-corpus` produces a normal SDK RRD from the accepted original
NetworkX Zachary source. `/observed/club` contains the 34 original static club
observations. `/observed/degrees` contains counts derived from the original 78
undirected ties, summing to 156. The dataset contains no temporal observations;
all transitions, clears, numeric edge cases and million-bin stress data live
under `/synthetic`. The recorded layout is SDK-authored presentation, not an
original empirical recording layout.

Run `scripts/verify-categorical-replay.py` against a freshly compiled server and
that RRD for actual paged public-WebSocket source checks. The script owns its
local host and performs repeated/reverse seeks, original source proofs, all
native types, controls, rollback, hide/restore and legacy negotiation checks.

Unity entry points (root serializes Editor execution):

- `RerunXR.Spikes.Editor.CategoricalRenderingVerification.VerifyAndExit` tests
  production uGUI colors, alpha, clipping and pointers on authored analytic data.
- `RerunXR.Spikes.Editor.CategoricalReplayVerification.Run` tests the empirical
  corpus and explicitly separate supplements through the actual app. Set
  `RERUN_XR_CATEGORICAL_SOURCE` to the `.rrd.provenance.json` and the existing
  replay endpoint/token CLI settings to the corresponding source server.

The replay driver writes `RERUN_XR_BUILDS/categorical/verification.json` and PNG
captures before pixel assertions. Actual Unity, integrated regression and signed
Android package gates must pass before acceptance; portable DLL compilation alone
is not a rendering claim. Headset ergonomics and throughput remain hardware gates.
