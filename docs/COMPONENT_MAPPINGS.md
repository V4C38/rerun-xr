# Recorded categorical component mappings

Build hashes and acceptance counts on this page record the original feature
milestone. See [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for
the latest inspected runtime, catalogue and APK.


The minor-1 `component_mappings` extension is scoped to `StateTimeline` and
`BarChart`. Negotiation also requires the corresponding provider and multi-view.
Legacy peers keep the existing payload and explicit unsupported-mapping cards.
This extension does not advertise arbitrary spatial-provider remapping.

Mapping instructions are the original active SDK UUIDs, resolved by their exact
recorded paths. A presentation retains its original view and entity IDs; lane/chart
identity additionally includes the instruction UUID. Invalid selectors diagnose the
named instruction while valid siblings continue rendering. Duplicate targets or
active IDs reject the invalid plan. Inactive instructions do not participate.

Selectors execute on original Arrow arrays using pinned `re_lenses_core`, including
struct/list navigation, variable-list indexing, optional/assert operators, pipes,
constants and packing. Target casts follow pinned reflection and the state's
numeric/bool/string polymorphism. Replacements always read original recording
components; they never read another replacement. Original chunks are immutable,
and original RowIds and integer source clocks survive shadowing/casting.

`Default` reads recorded view defaults. `Override` requires a nonempty original
instruction override; an absent/cleared value is a diagnostic. Implicit fallback
uses instruction override, recorded component, then view default. Range state
queries prepend static defaults without inventing temporal samples. Original
entity/ancestor clears terminate states even for blueprint values. Static phases
have `source_static` and no source start time. Mixed ranges expose recording and
fallback provenance separately, including original store/path/component/RowId/time.

The categorical visualizers do not supply annotation target components in pinned
Rerun, so explicit `AnnotationContext` mappings receive a precise diagnostic.
Likewise, the pinned engine does not implement indexing a `FixedSizeList` with
`.[0]`; that upstream diagnostic is retained. These are not silently substituted
with JSON indexing or fabricated support.

Queries admit at most 64 active instructions per source, 1024 mappings per
instruction and 4096 UTF-8 bytes per selector. Existing panel limits remain: eight
visible state lanes, 32768 phases, 2MiB state text, 16 bar charts and 32768 aggregate
bar vertices. Selector shape/pack expansion is admitted before Arrow execution;
scratch is bounded to 32MiB process-wide, with shared paged-source charges. Live
queries reserve their working memory. Temporary resource contention preserves the
previous scene and pending source dirtiness. Instruction settings borrow the
immutable recorded model instead of copying whole views.

Paged planning uses exact original replacement dependencies, ancestor clears,
window bootstrap, stable shape and the next transition. Timestamp interval counts
use bounded file binary searches. It does not map a full source clock or add page
dependencies to visible membership. Clear dependencies at the configuration cursor
are included even when the displayed state window is elsewhere. Live grouped
views dirty their owner when any original member changes.

Typed clients validate UUID-scoped uniqueness, original-row syntax, source/fallback
provenance and aggregate text/geometry bounds before replacing a scene. The panels
show instruction/selector labels and original-row hover details. The bounded
Mappings control cycles named errors using the existing State/Bar pointer paths.

## Verification inputs and execution

`export-mapping-corpus -- --synthetic output.rrd reference.json` creates an explicitly
synthetic SDK fixture: struct `.x`/`.z`, default/override states, clears, two bar
instructions and one deliberately unsupported pinned selector. It must never be
represented as real robot evidence.

`export-mapping-corpus -- original-go2.rrd output.rrd reference.json` copies original
Go2 scalar chunks unchanged, retaining RowIds/ChunkIds and source values. Only a
two-instruction component-mapped StateTimeline blueprint is authored. The reference
records original scalar bits, clocks and rows, plus source/output checksums and the
user-supplied recording's redistribution limitation.

Production Editor entry points are
`RerunXR.Spikes.Editor.ComponentMappingReplayVerification.Run` (synthetic) and
`RunGo2` (original source rows). `RERUN_XR_MAPPING_REFERENCE` selects the Go2 oracle.
The helpers assert original values/rows, repeated/reverse seeks, valid sibling
instructions, typed errors, actual panel pixels and existing pointer capture.
Actual Editor execution and a fresh signed Android package pass. Physical headset
execution remains a separate hardware gate.


Public transport checks use `scripts/verify-component-mappings.py` with an explicit
server binary, recording, reference and output. Run both eager and ordinary-paged
modes on the synthetic and original-Go2 inputs. The script owns and reaps its
private host; shutdown receipts accompany each result.

`scripts/verify-component-mappings-unity.py` serializes one production Editor run
against its owned host; it chooses `Run`/`RunGo2` from the reference's explicit
synthetic flag. Run it from the repository through `scripts/dev run` so all output
and Unity caches remain on the SSD. No feature producer runs Unity implicitly.

After a fresh signed Android build, run
`scripts/verify-mappings-package.py --apk <apk> --build-log <log>`.
It chains the accepted controls→Audio→Geo package checks and additionally requires
the new typed mapping models. Existing shaders and native plugins are reused.

## Accepted software evidence

The combined immutable host passes 590 Rust tests (18 ignored), strict workspace
all-target Clippy, formatting, 14 Python tests, managed checks and all ten portable
replay cases. Synthetic eager/paged transport each checks 98 original-source facts
and eight seeks; original Go2 eager/paged each checks 32 facts and 16 seeks. All cases
verify hidden/restore and explicit legacy diagnostics, and reap their private host.

Actual production Unity uses that same host: the authored synthetic recording
passes seven seeks and 214,203 rendered pixels, including exact original phase
colors and pointer capture/release. Original Go2 scalar chunks pass 16 seeks and
17,814 rendered pixels. Only the presentation blueprint is authored; no command
velocities are derived or substituted. Missing blueprint shares remain optional,
while authored nonempty share vectors retain strict cardinality checks.

Evidence: `Builds/mappings-next/{root-host-final/receipt.json,wire-root-final,
unity-synthetic-combined,unity-go2-combined,android}`. The development-signed ARM64
IL2CPP APK SHA256 is
`90182e4774585c97f595c30b2f1c0212bf9f8e1bc3520aaf903af54062381805`.
All retained package prerequisite checks pass. No headset execution is inferred.
