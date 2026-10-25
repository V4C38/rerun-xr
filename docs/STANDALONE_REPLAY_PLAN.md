# Dual-mode immersive replay: implementation specification

October 25 implementation update: bounded front-plus-two preparation and monotonic
playback coalescing supersede the historical boundary-freezing implementation
notes below. Exact seeks/steps and original package data are preserved. The
selector, host/local clocks, linked playback and saved state support 0.5×, 1×,
2×, 3×, 5× and 10×. See [development progress](PROGRESS.md) for measured acceptance
and remaining lag targets; historical passing checks do not imply real-time
Android or headset qualification.

**Status:** implementation in progress, starting from `5397c4a` on 23 October 2026.

## Current execution contract (24 October 2026)

- Implement directly in the existing `main` checkout. Do not create branches or worktrees.
- The user pauses the other development agent. Preserve existing uncommitted changes.
- The initial execution order paused emulator testing until local playback was complete. On 24 October the user explicitly requested emulator verification and a 90-second remote/local walkthrough; resume that requested testing now. Continue Rust, portable C#, Unity Editor and build verification during development. A walkthrough does not establish full emulator or physical-device acceptance.
- Offline scope includes all currently accepted replay renderers and interactive queries, including tables, logs, tensors, categorical panels, graphs, volumes, splats, maps, audio, video, picking and inspection.
- Preparation quality stays fixed. Live ingestion, write-back, external synchronization and source-quality re-extraction remain host operations.
- Prepare both native video and JPEG fallback. Maps retain navigation everywhere with background tiles inside declared package coverage.
- Reuse current indexed ingest, independent retained affine placements, resource ownership and accepted host behavior. Historical research statements below describe the October 20 baseline, not current limitations.
- The external baseline receipt and original working-file backup are in `Builds/standalone/baseline`. Do not modify the running emulator-related host or its cache while implementing offline playback.

## Implementation progress — package foundation

The shared Rust crate now owns playback clocks, source-derived layouts, attachment coalescing, scalar-depth scene assembly and transactional scene parts/resource ownership. The host calls these shared implementations. Binary resource validation is shared in portable C# rather than duplicated for packages.

The package foundation implements immutable file publication, checksummed manifests, strict bounded JSON, RXPK indexes, canonical shared blobs, state packs, bounded checkpoint/delta reconstruction and original source-step navigation. Rust and C# read an independent Python-authored contract. A synthetic 600-state Rust-written package exercises the actual C# reader, canonical point payload validation and reverse seeks across automatic checkpoints. `scripts/dev run -- python3 scripts/verify-standalone.py` records this narrowly scoped evidence under `Builds/standalone/foundation-verification.json` and removes its disposable package outputs.

The host executable now composes a library, with per-source extraction isolated from socket entrypoints. A socket-free preparation API reuses indexed ingestion and the same query worker; returned frames share immutable blob storage and retain source-memory leases. Synthetic RRD and original-Go2 tests cover original timestamps, required images/costmap/scalar views and A→B→A identity. The desktop `rerun-xr-prepare` CLI now implements `export`, `inspect` and structural `verify --deep`. Export uses a monotone streaming candidate merge and disk-backed unsigned-ID blob sorting, then verifies staging before publication. Strict export is deliberately blocked while normalized interactive/media providers are pending; `--allow-diagnostics` emits an explicitly incomplete development package. The supplied development profile is not a qualified headset preset.

Image scheduling now derives logical consumers from scene metadata, never the binary header entity index. Production Unity tests passed with IMG owners rewritten to zero: all 69 image formats/81 seeks and the original Go2 sustained replay. The current receipts are `Builds/standalone/image-owners-images-v2`, `image-owners-go2-v1` and `image-owners-rgbd-v5`; none is hardware acceptance. The RGB-D canonical-header run passed 61 scene updates and 60 completed depth frames in15seconds with the thresholds unchanged. The first image-v1 run is historical evidence qualified for concurrent source changes, not the current gate. Unity verification restores generated scene/configuration outputs and preserves any concurrent code edits rather than overwriting them.

The completed connection-dialog fix was fast-forward merged from `fix/connect-dialog-completion` as `11c5389`; its regression test passes. Development continues only on `main`.

An authentic Go2 development interval `[1792351400732557000,1792351400932557000]` exported to `Builds/standalone/go2-slice-v1` (manifest `06a40a84e51560913f476bdb628fa7d74064855db3d6610222b57977d1728ab7`). Portable C# loads18representations and938854framed bytes, validates every typed asset and passes A→B→A. Query-anchor provenance is reconstructed at exact requested cursors; typed-depth source timestamps and RGB association remain literal. The socket-free backend shares byte arrays across explicit candidate/presentation/cache leases, enforces two candidate slots and bounded framed bytes, and rejects stale generations.

`RerunXRSession` now exposes a local opening path, typed playback/view controls and separate pending/presented revisions. Host WebSocket construction, framed reads and send serialization moved into a host-only lazy transport. Unity local opening and `SceneApplySystem` now stage front/candidate GPU resources before committing; the first actual Editor run rendered the source and passed reverse seeks, then caught a playback cursor publication defect. The correction keeps public cursor anchors on the presented frame. `Builds/standalone/local-unity-v2` subsequently passed offline Editor rendering, A→B→A and end-of-interval playback, with no host started and an explicit assertion that no WebSocket was created. The later `Builds/standalone/local-switches-v8` Editor gate passed local → host → local → host, stopping the owned host during both local phases. It uses `go2-slice-reference-v2` (manifest `0e16c85edaad54214f829180d387523e7ca619c1e7135d9534adf58bc397eddc`), which passed 54 exact original-source boundary/interior comparisons before publication. This remains an incomplete interval package and is not hardware acceptance. Future Editor receipts also record the exact Unity source-tree digest.

The installed-recording library now publishes complete packages by atomic directory rename after streaming file hashes, canonical asset identity checks, reconstruction of every indexed epoch, original-step validation and resource-reference closure. Verified files survive cancellation and are reused on retry. Active recording leases prevent deletion; unsupported installed features are shown as incompatible. The source chooser has an **Open recording** page with pagination and confirmed deletion. The Unity HTTP adapter writes directly to file, bounds downloads, pins the expected manifest identity, rejects unexpected encodings/redirects, and cancels outstanding requests on component shutdown. `Builds/standalone/library-switches-v1` passed the chooser and full source-switch sequence. `library-download-v3` passed actual Unity HTTP installation/reuse/corruption rejection; portable tests also reject checksum-valid malformed indexes. Catalogue browsing is now implemented as described in §10; the bundled demo, accepted example collection and full retained-feature preparation remain pending. Installed recordings now persist exact timeline/cursor/speed outside the immutable package, restore in paused mode, reject obsolete out-of-range state, and save on pause/focus loss or orderly source closure. `Builds/standalone/resume-state-unity-v1` verifies actual Unity atomic replacement/reload alongside HTTP installation; portable tests cover both i64 endpoints, corruption, identity isolation and deletion.

Normalized interactive-query implementation now has a separate source-component row path. Rust writes bounded stream packs/indexes and portable C# reads arbitrary ranges, static values and latest-at bootstrap without coalescing equal-time rows. Source extraction reuses the original host component/clear queries through the admitted indexed snapshot, with a separate working-memory reservation and no SERS rendering. SDK-authored tests compare full/paged source streams, variance, style bootstrap, NaN gaps and ancestor recursive clears. Independent Python golden data tests unsigned original RowIds, signed zero/NaN payload bits, Unicode and RGBA byte order in Rust/C#. The CLI now emits `queries/plots.json` and normalized stream files for retained plot sources. Scene and query phases drain their workers before opening the next source budget; duplicate bootstrap/shared-source rows are verified on disk. The portable local query provider implements the host's column/style/clear/variance rules and all six aggregation policies. Typed session requests use one active and one replaceable pending target per view, seed prepared series identities, and publish independently of geometry/cursor revisions. Query arenas admit 64 MiB, style registries 16 MiB, and displayed plot results 32 MiB. Renderer hooks keep the committed plot window until its result is ready while composing repeated navigation against desired state. SDK corpus evidence is in `Builds/standalone/plot-query-v1` (manifest `2388dffc6f4947807e6699cb5609bbaf1ae5600eef7410dc72e98dc1dece08a8`); native source-reference export, all six reference windows, seeded identities, 100-request supersession and shutdown pass portable tests. `scripts/verify-standalone-unity.py --plots --package <SDK-corpus-package> --output <fresh-output>` adds actual renderer/navigation acceptance; the `Builds/standalone/local-plot-unity-v1` gate passed actual two-press zoom composition, deferred committed-window publication, 2,056 drawn trace vertices, unchanged geometry cursor/revisions and plot-window retention through a seek. Its exact source fingerprint and image are retained in the receipt; this uses the SDK corpus, not authentic Go2 or hardware acceptance. Strict export remains blocked by the other retained query/media/inspection providers.

Normalized text queries now export `queries/texts.json`, the sparse preparer Unicode case table in `queries/text-case.json`, and original indexed log/document components. `utf8_text` preserves complete bodies up to the shared 8 MiB row admission; log rows contain original text and its native lowercase search text. Oversized rows fail preparation instead of silently truncating searchable content. Native uppercase severity normalization and prepared Unicode mappings preserve contextual sigma and case expansions independently of the player's ICU version. Log queries stream bodies one at a time (at most 8 MiB per row and 128 MiB of scan I/O, separately from the retained-range reader’s 64 MiB arena), retain bounded keyset candidates, enforce the native limits of 100,000 source rows, 32 MiB of source text and 1 MiB per page, and truncate display text only at UTF8 boundaries. Style metadata admits 32 MiB; displayed log pages admit 16 MiB. Session requests keep one active/one replaceable pending target per view, cancel obsolete navigation work, and publish typed pages independently of geometry revisions. Automatic local refresh waits for an active request and retries cancellation caused by initial subscriptions; recreated panels continue their request sequence. Installation and native deep verification reject checksum-valid mismatched source identities and missing streams.

`Builds/standalone/text-query-v3` (manifest `b9094c544196122724e4ceca19bed50a3365712c4134c828c65e754091450412`) passed native source-reference export and exact portable logs/documents comparisons, including a multibyte boundary and a Unicode search term beyond the displayed truncation. Portable tests also pass bursts of 100 superseding requests, scope invalidation, suspension, shutdown and both Unicode casing directions across 2,013 native cases. `local-text-unity-final` passes actual pointer severity/keyset paging, production search input, rendered rows, document clear/reverse, hidden-view reopen, CJK/emoji fallbacks and no socket creation. `text-plot-unity-final` preserves the plot acceptance gate with the same corpus. Static-only text export and portable navigation pass under `static-text-v5`; text, placement and splat query lookups use the existing derived navigation context while the original database clock inventory remains empty. `local-static-text-unity` also passes actual document rendering with an empty resource set and no timed log rows. The text checkpoint passes all 690 Rust tests (21 ignored), strict workspace Clippy, the full portable suite and the focused native/portable/Unity query gates. These are synthetic regression corpora; authentic full-range/device qualification and the remaining providers remain pending.

Prepared bar queries now export `queries/bars.json`, fixed-view settings in `queries/bar-views.json`, and complete original values/abscissa, widths, color and effective-clear streams. Values convert to f64 with the same rules as the native bar renderer, while the presented descriptor retains original dtype, source time and RowId. This is a bar-query representation, not a general tensor or exact-integer inspection store. `bar_rows_v1` adds `f64_tensor`: little-endian u32 cell count, u32 presence flag (0 = missing, 1 = present), then f64 cells. Missing and present-empty vectors remain distinct; each vector admits at most one million cells and 8 MiB. The indexed latest-at reader loads one greatest-RowId row with native static precedence, avoiding retained history for large vectors.

The portable reducer preserves original indices, short abscissa truncation, last-width broadcast, negative/zero widths, nonfinite counts, overlapping-bin coverage and inclusive pixel extrema. Queries use a serial worker with a 64 MiB source arena, one active/one replaceable pending request per view, 32,768 aggregate bar vertices and 4 MiB of displayed metadata. Results publish independently of geometry revisions, retain the desired viewport through seeks, and refresh on changed source dependencies. Native chart descriptors now include resolved component indices in `source_components`, so offscreen width/abscissa changes invalidate local queries even when the initial reduced chart is unchanged. Pending/error status distinguishes an updating or retained previous result. Source/component mapping support remains excluded from compatible library installation until its provider is implemented.

Bar-query evidence: `Builds/standalone/bar-query-v3` (manifest `755587479ea530f98c0c7c29db3a874adcadcbe3f322630702e90572a14d23bf`) passes native SDK export/reference windows and checksum-valid source/stream corruption rejection. Portable checks match every native window and provenance field, exercise one million overlapping bars, preserve missing/empty tensors and IEEE bits through an independent Python-authored golden, supersede 100 requests, and verify rollback/status, seek refresh, hide, suspend and shutdown. `local-bars-unity-v5` and `host-bars-unity-v1` pass real pointer zoom/legend/fit controls and source refresh, with 3,144 zoomed vertices and 56 fitted vertices. The receipts share Unity source digest `fe45c014f5337e7aeb1169659061103c0c0a609caea1a0112e2514ef32336ee0`. The Unity check caught and fixed a shared categorical numeric parser that rounded doubles through runtime-dependent display strings. The checkpoint passes 693 Rust tests (21 ignored), strict workspace Clippy, the full portable suite and 36 Python tests. These SDK corpora and Editor receipts do not qualify authentic full-range exports, mapped bar sources, emulator or physical-device playback.

**This is not milestone 1 completion.** Strict/full-range RRD export, complete backend/facade migration, full-scope Unity coherent presentation, interactive feature providers, bundled demo/accepted example collection and remaining library UI, and device acceptance remain unfinished. The fixture generator is explicitly synthetic verification tooling, not `rerun-xr-prepare` or a substitute for an authentic recording. Reports retain `milestone_1_complete:false` and `hardware_verified:false`.

## 1. Required result

Retain the host-connected mode and add a standalone recording mode. Both use the same immersive workspace, renderers, controls, resource accounting and diagnostics. Local mode must work with the PC stopped, USB disconnected and networking disabled after installation of the recording.

A prepared recording contains renderable data, scene changes and query indexes, not a movie of the desktop viewer. Users can walk around 3D data, manipulate the workspace, select panels and scrub the common timeline. Preparation runs on a developer computer, build machine or later a container service. No Rust server, loopback socket, Rerun database or full Rerun viewer runs inside the standalone app.

Version one supports one active workspace source at a time. Host → local → host switching is required. Simultaneously merging a host recording and a local recording into one workspace, with independent clocks, is deferred. An ongoing package download may coexist with either playback mode within the same bounded I/O budget.

This is an addition to [the implementation brief](IMPLEMENTATION_BRIEF.md), not a replacement for its visualization scope. Supporting a new Rerun archetype remains a separate end-to-end feature. The exporter cannot convert an unsupported renderer into a supported one. Do not silently cut visualization types under this plan; record supported features, explicit omissions and per-example acceptance.

Four milestones are defined in §12. Each ends with working behavior and evidence, rather than a collection of protocol-only tasks.

## 2. Research baseline and feasibility

### 2.1 What was inspected

Baseline HEAD during research: `f7df9c3ddca96cf27c9a404a520ab6e13956ca41`, **plus substantial uncommitted application changes**. Reinspect the named boundaries before editing; do not overwrite unrelated work or assume HEAD alone contains the features described here.

The source was inspected across the Rust workspace, protocol, portable C# package, Unity presenters/shaders, build scripts, authentic recording inventories, and existing verification runners. Official Unity 6.3, Android and HTTP documentation was checked; sources are linked in §15.

| Existing component | Observed behavior | Design consequence |
| --- | --- | --- |
| [`main.rs`](../server/crates/rerun-xr-server/src/main.rs), `ClientSession` | Roughly 1,600 lines combine command transactions, layout, sampling/reduction, encoding, blob retention and socket lifecycle | Extract the replay engine into a library shared by host and exporter; leave transport and authentication in the binary |
| [`playback.rs`](../server/crates/rerun-xr-server/src/playback.rs) | Exact relative-time playback with 0.5×/1×/2× speeds, bounds and end pause | Use it as the behavioral reference for a portable local clock |
| [`views.rs`](../server/crates/rerun-xr-server/src/views.rs) | Source-inventory-derived images, scalar groups, spatial view and entity browser | Export this existing layout first; arbitrary recorded blueprints are not already implemented |
| [`lib.rs`](../server/crates/rerun_xr_ingest/src/lib.rs), `open_rrd` | Eager `.rrd` decoding into `EntityDb` | Acceptable preparation baseline with an explicit memory limit; not a headset runtime dependency |
| [`lazy.rs`](../server/crates/rerun_xr_ingest/src/lazy.rs) | Selective loading is a spike, not integrated into full extraction | Do not claim exporter memory is bounded by an integrated lazy store that does not exist |
| [`sampling.rs`](../server/crates/rerun_xr_ingest/src/sampling.rs) | Rate-grid sampling plus current-cursor presence, static precedence, recursive clears and first-row/restart exceptions | Export transition times, not just regularly spaced frames or raw source timestamps |
| [`geometry.rs`](../server/crates/rerun_xr_ingest/src/geometry.rs) | Points are transformed into root space before tile encoding | Reuse initially; measure transform-induced storage amplification before scaling |
| [`series.rs`](../server/crates/rerun_xr_ingest/src/series.rs) | Indexed scalar windows, greatest-RowId tie resolution, clear/gap rows and min/max buckets | Export normalized scalar records and query locally; do not bake one plot window |
| [`temporal.rs`](../server/crates/rerun_xr_ingest/src/temporal.rs) | Original-time navigation and image-activity ranges; existing timestamp cache capped at two million | Preserve source step markers separately from export transitions; page large indexes |
| [`RerunXRSession.cs`](../clients/unity/Packages/com.rerunxr.client/Runtime/RerunXRSession.cs) | WebSocket client, JSON/binary parsing, mutable scene/cache/timeline, missing-blob scheduling and server epoch clock in one class | Partial rewrite: keep its name as the shared facade, extract networking into a backend |
| [`SceneState.cs`](../clients/unity/Packages/com.rerunxr.client/Runtime/SceneState.cs) | Validates full scene replacements; identities are `(view_id, entity_idx)` with attached representations; cache pins current references | Reuse validation and models; add candidate/presented ownership and memory admission |
| [`WorkspacePresenter.cs`](../clients/unity/Assets/RerunXRUnityClient/Runtime/WorkspacePresenter.cs) | Direct network commands, receive loop, GPU application, fit/layout, plots and lifecycle | Split source opening and scene application out of this composition root |
| [`ImageDecodeQueue.cs`](../clients/unity/Packages/com.rerunxr.client/Runtime/ImageDecodeQueue.cs) | Existing native JPEG/PNG worker with queue, generation and 16 MiB decoded-output reservation | Extend this lifecycle; do not introduce a second image decoder for local playback |
| [`ImagePanelRenderer.cs`](../clients/unity/Assets/RerunXRUnityClient/Runtime/ImagePanelRenderer.cs) | Per-source pending/complete images, texture sharing, generation-sensitive reset and unavailable-blob handling; some scheduling still reads `Header.EntityIndex` | Keep bounded decode/upload behavior, but replace header-derived source ownership before canonicalizing package headers |
| [`GpuResidency.cs`](../clients/unity/Assets/RerunXRUnityClient/Runtime/GpuResidency.cs) | Fixed point slots, separate line/mesh/depth budgets, incremental uploads; typed tile objects retain frame arrays | Account for retained managed arrays as well as GPU memory; local cache eviction alone does not free them |
| Existing verification | Portable console harness, independent Python goldens, Unity fixture runners and actual Go2 replay runner | Extend these paths, including host regressions; do not create an unrelated test architecture |

The saved external `Builds/go2/verification.json` reports a passed real-Go2 Unity software run: camera/frustum, textured costmap, four scalar channels, instances, reverse identity, visibility, plot controls and 30-second playback. It explicitly reports `hardware_verified: false`. This is existing evidence, not a fresh run in this investigation. Older summaries/checklists lag this working tree; retain the distinction between code presence, historical acceptance evidence and fresh verification.

The [current protocol](../PROTOCOL.md) still restricts the host to loopback; upstream connect mode captures a bounded snapshot. This plan preserves those capabilities and does not claim LAN pairing/TLS/live operation already works.

### 2.2 Feasibility conclusion and uncertainties

**Feasible:** the present renderers consume ordinary scene metadata and typed blobs, not `EntityDb` queries. A C# backend can reconstruct equivalent metadata and supply those blobs from local files. The .NET package is `netstandard2.1`, C# 9, and its Unity assembly forbids engine references. No Android Rust port is required for this approach.

**Not yet measured:** package expansion, conversion wall/CPU time, checkpoint reconstruction latency, managed/native/GPU peaks, file I/O, device decoding, stereo, thermal performance or battery impact. No exporter or standalone runtime exists to benchmark yet. Milestone 1 must produce the measurements rather than assume feasibility implies performance.

A read-only arithmetic experiment in this investigation exhaustively checked 20,835 scaled integer cases for inverse temporal-grid boundaries, including negative timestamps. It confirmed the formula in §6.3, not the complete exporter semantics. That experiment must become an independent focused regression when implementing the exporter.

### 2.3 Alternatives considered

| Option | Advantage | Why it is not the selected implementation |
| --- | --- | --- |
| Rust/Rerun engine inside Android app | Open arbitrary `.rrd`; reuse query behavior directly | Adds Android dependency/build/native lifecycle and database memory work; unnecessary for prepared recordings |
| Full Rerun viewer/OpenXR port | Reuse many visualizations | Changes the rendering/UI strategy and introduces an XR renderer integration project; separate feasibility effort |
| Capture and replay WebSocket traffic | Fast demonstration | Captures only requested times/windows/budgets; cannot implement arbitrary seeks, plot zoom or reliable resource lifetimes |
| Local fake WebSocket server | Reuses current client superficially | Retains transport coupling, startup/authentication complexity and copying; does not solve local query logic |
| Unity AssetBundles/Addressables | Familiar Unity distribution | Adds platform/build-specific asset generation for data already understood by portable readers; retain ordinary immutable files |
| Normalized source components plus a C# Rerun query engine | Compact and flexible | Reimplements upstream component semantics, transforms and archetype interpretation on device |
| **Prepared presentation states + assets + scalar indexes** | Reuses current extraction and renderers; native headset work stays small | Selected, with explicit fixed-profile limitations and a measured transform-storage decision |

## 3. Architecture: a focused partial rewrite

Rewrite orchestration, not rendering. Do not maintain two scene pipelines.

```mermaid
flowchart LR
  R[RRD / host source] --> E[Shared Rust replay engine]
  E --> H[RerunXRServer / WebSocket]
  E --> X[rerun-xr-prepare]
  X --> P[Immutable recording package]
  H --> W[WebSocketReplayBackend]
  P --> L[PackageReplayBackend]
  W --> S[RerunXRSession facade]
  L --> S
  S --> A[SceneApplySystem]
  A --> V[Existing Unity renderers and panels]
  U[Shared playback / XR controls] --> S
```

### 3.1 Ownership and threading

| Concern | Sole authority |
| --- | --- |
| Source data / Rerun semantics | Rust engine during host operation or preparation |
| Host cursor and dynamic queries | Host session; the client predicts display time but does not override authority |
| Local cursor and fixed-profile queries | `PackageReplayBackend` |
| Validated desired/pending/presented client state | Shared `RerunXRSession` facade |
| Reads and missing-blob requests | Shared demand loader using backend asset access |
| Framed bytes / pin leases / admission | Session-scoped `BlobCache` |
| Image decode | Existing `ImageDecodeQueue`, with generation-aware cancellation |
| GPU resources and presentation commit | Unity `SceneApplySystem` and existing owners |
| Disk installation, catalogue, deletion | Unity `RecordingLibrary` |
| XR movement / panel placement / opacity | Existing `MotionSystem` and presentation components |

Mutable scene/cache/UI state has one owner: Unity's main thread, or the test harness's explicit owner loop. File reads, JSON decoding, checkpoint reconstruction, checksums, scalar reduction and network framing run in bounded workers. Completed work enters a bounded inbox; `session.Pump(...)` validates generations and publishes state on the owner thread.

Do not rely on an `async` method automatically moving work off-thread. Unity uses a main-thread synchronization context. Portable code uses ordinary Tasks/threads with explicit scheduling; Unity-specific dispatch and HTTP adapters stay outside the `noEngineReferences` assembly. Do not use APIs available only in the net9 test executable.

### 3.2 Concrete repository changes

| Path / proposed component | Implementation action |
| --- | --- |
| `server/crates/rerun_xr_replay/` (new) | Extract query/profile/layout/scene assembly from `ClientSession`; depend on ingest, scene and protocol; no Axum/WebSocket dependency |
| `server/crates/rerun_xr_package/` (new) | Package DTOs, deterministic writer/reader/validator, indexes, export schedule and reports; depend on replay engine |
| `server/crates/rerun-xr-prepare/` (new binary) | CLI entry points `export`, `verify`, `inspect`; thin orchestration |
| `server/crates/rerun-xr-server/src/main.rs` | Keep parsing/auth/socket loop; compose shared engine; preserve wire replies and transactional commands |
| `server/crates/rerun-xr-server/src/playback.rs`, `views.rs` | Move reusable behavior to the replay library; keep reexports only if needed during migration |
| `server/crates/rerun_xr_ingest/src/series.rs` | Separate normalized scalar-row resolution from window reduction; reuse both in server and exporter |
| `server/crates/rerun_xr_ingest/src/sampling.rs` | Introduce a reusable immutable temporal/dependency index instead of repeated physical-chunk scans; preserve semantics with differential checks |
| `server/Cargo.toml` | Register new crates, retain existing upstream pin and lockfile discipline |
| Portable `Runtime/RerunXRSession.cs` | Become source-neutral facade/state owner; retain read-only property compatibility where useful |
| Portable `Runtime/Replay/` (new) | Backend contract, typed commands, clock, snapshots, capabilities and demand loader |
| Portable `Runtime/Replay/WebSocketReplayBackend.cs` | Extract current framing/handshake/send/receive; one receive loop and one serialized send path |
| Portable `Runtime/Packages/` (new) | Strict package parsers, indexed reader, reconstruction, local backend and plot reducer |
| Portable `Runtime/SceneState.cs` | Split files if useful; add validation, requirements/leases, revisions and reset; no Unity objects |
| Unity `Runtime/SceneApplySystem.cs` (new) | Move resource staging/readiness/commit out of `WorkspacePresenter.Update` |
| Unity `Runtime/ReplaySourceController.cs` (new) | Open/connect/switch/close lifecycle, generation tokens, suspension handling |
| Unity `Runtime/RecordingLibrary.cs`, `RecordingDownload.cs` (new) | Installed manifest registry and file-backed HTTP installation |
| Unity existing timeline/panels/pointer components | Call typed facade commands and read common state; no transport branches or JSON commands |
| Unity existing renderers/shaders | Preserve algorithms; add reset/readiness/commit hooks and correct header-derived image ownership; broader changes only if measured transform factoring is selected |
| Tests and scripts | Extend existing console harness, Unity runners, Python goldens; add package/differential verification |
| `PROTOCOL.md`, progress/docs | Document retained host behavior and link this implementation; do not rewrite historical acceptance claims |

Avoid a dependency cycle: `rerun_xr_scene` currently has no ingest dependency, while ingest already depends on scene. Put orchestration above both, not inside `rerun_xr_scene`.

### 3.3 Rust engine contract

Introduce concrete DTOs around the existing JSON protocol representation. Keep serialization at the boundary; do not require a wholesale strongly typed rewrite of every renderer parameter.

```rust
// Proposed shape, to be implemented in rerun_xr_replay.
struct ReplayProfile { /* existing caps, budgets, payload minor, extensions */ }
struct ReplaySelection { /* store, timeline, cursor, subscribed views */ }
struct PreparedFrame {
    blueprint: serde_json::Value,
    scene: serde_json::Value,
    blobs: std::collections::BTreeMap<u64, Vec<u8>>,
    // source/sample provenance and resource accounting
}
// prepare_frame(hub, selection, profile, plot_query_policy) -> Result<PreparedFrame>
```

Move encoding/extraction/coalescing and identity assignment into the engine. Server blob-retention LRU, authentication, periodic ticking, request validation/rollback and socket serialization remain server concerns. Export does not inherit the server's 256 MiB historical-frame retention: write new blobs to disk incrementally and retain only bounded frame-comparison state.

Assign source IDs from a stable sorted inventory per store; retain `(view_id, entity_idx)` presentation keys and one representation of each kind per key. The host and exporter must not independently invent IDs/layouts. Preserve inherited annotation, frame, clear, pinhole and texture semantics through the same ingest functions.

Export with all included views selected and a fixed profile. Host mode continues to compute dynamic subscribed-view allocation. Exact comparison uses the same all-view selection/profile; hiding views locally does not promise host-style reallocation.

Make `plot_query_policy` an enum: `InlineWindow` for the host's current SERS delivery, `DescriptorsOnly` for export. Exported plot descriptors identify view, series/source IDs, units, time type and default window, but do not reference a fixed-window SERS blob. The facade merges independently queried `PlotFrame` results into presentation state with their own revision. Differential scene checks compare these descriptors; differential plot checks compare query results separately. Otherwise a changing plot window would accidentally invalidate or duplicate recording geometry.

### 3.4 Portable facade and backend contract

Retain `RerunXRSession` as the public state owner to reduce changes in panels, tests and presenters. Its constructor/opening path chooses a backend; remove its internal WebSocket. Keep compatibility `ConnectAsync` and raw `SendAsync` only temporarily while migrating current tests, then remove UI reliance on them.

```csharp
// Proposed API sketch; explicit DTO classes/constructors use C# 9 / netstandard2.1.
public interface IReplayBackend : IDisposable
{
    Task OpenAsync(ReplayOpenRequest request, CancellationToken token);
    Task ExecuteAsync(ReplayCommand command, CancellationToken token);
    Task<byte[]> ReadBlobAsync(ulong id, CancellationToken token);
    bool TryDequeue(out ReplayBackendEvent update);
    Task CloseAsync(CancellationToken token);
}
// Facade owner-thread operations:
// Pump(nowTicks, maxEvents, maxBytes), SeekAsync, SetPlayingAsync,
// SetSpeedAsync, StepAsync, SelectTimelineAsync, SetViewsAsync,
// SetPlotWindowAsync, SelectRecordingAsync, MarkPresented(revision).
```

`ExecuteAsync` completion means command accepted/enqueued or sent, not rendered. Expose separate state/revision notifications for completion. The existing wire protocol has no command correlation IDs; the host adapter cannot promise a request-specific reply acknowledgement without a protocol extension. Tests wait for state predicates with deadlines, not arbitrary sleeps.

Keep these independent counters:

- `SourceGeneration`: increments on source replacement/close.
- `QueryGeneration`: increments on seek, timeline/recording/profile changes and incompatible visibility changes.
- `SceneRevision`: increments for a validated pending replacement.
- `PresentedRevision`: advances only when the workspace is coherent and ready.
- Per-view `PlotGeneration`: plot-window changes cancel only that view's query.
- `AssetRevision`: assets can become available without a new scene revision.

Tag jobs/events with their source/query identity; stale completions cannot change active state. Unrelated plot navigation should not invalidate geometry reads. Raw immutable blobs may be reused within the same source even after a seek if still demanded; an old completion never counts as new-scene completion merely because its ID matches.

Capabilities distinguish source-supported operations from renderer-supported data types. Host supports its negotiated dynamic budgets; local supports a declared fixed profile. Preserve errors and failed-request rollback. A local package advertises only validated requirements, not fabricated host `hello` or clock-sync messages.

Required command DTOs and semantics:

| Command | Fields | Rules |
| --- | --- | --- |
| `SelectRecording` | store ID | Host selects an offered store; local accepts only its package store. Clear pending scene/plot state on change |
| `Seek` | timeline ID, exact i64 target, optional paused/playing intent | Reject an out-of-range target without state change, matching the current host; increment query generation only for a valid request; coalesce rail updates and preserve explicit final target |
| `SetPlayback` | optional mode and supported speed | Reanchor without changing cursor; unsupported speeds fail transactionally |
| `Step` | direction -1 or +1 | Strict previous/next original source timestamp; pause when moving, retain cursor at boundary |
| `SelectTimeline` | timeline ID | Open its range minimum and discard previous-timeline queries |
| `SetViews` | distinct known view IDs | Empty set hides data delivery; retaining hidden state must not trigger asset demand |
| `SetPlotWindow` | view ID, inclusive i64 bounds, pixel count | Require known plot and start < end; clamp/validate pixels 1–4096, increment only plot generation |
| `SetBudget` | existing rates/budget DTO | Host sends validated wire request; fixed-profile local returns unsupported without changing state |

Backend events are a closed set: `Opened` (recording/capability metadata), `RecordingChanged`, `CursorChanged`, `SceneCandidate` (associated timeline/cursor/blueprint and immutable snapshot), `PlotReady`, `AssetAvailable`, `Diagnostic` and `Closed`. Attach source/query/plot identity where applicable. Do not expose mutable backend dictionaries through events. `Pump` returns after its event/byte/time budget; terminal errors are delivered even when ordinary candidates are coalesced. Start with at most two queued scene candidates and a byte-limited asset-completion inbox; stop reads through demand backpressure rather than letting completed arrays grow without bound.

Typed blob validation dispatch belongs in a single registry with FourCC, allowed minor/features, parser and renderer availability. A parser registration without a renderer/decoder cannot satisfy a package requirement. Keep immutable decoded metadata separate from Unity resource handles. Use explicit DTO references or narrow AOT preservation declarations for all deserialized event/package types.

### 3.5 Host adapter migration details

Move the existing `ReadFrameAsync` behavior, UTF-8/newline limits, fragmented-frame assembly, handshake and send serialization to `WebSocketReplayBackend`. Keep binary validation in one shared `BlobValidator`, invoked by both backends. Preserve the existing `BlobUnavailable` handling, including obsolete retained-image candidates.

The adapter serially associates a scene with its preceding authoritative `time` and blueprint facts. A standalone `time` update while hidden updates the cursor without replacing the retained scene. Do not treat arrival time as recording time. Keep the latest complete scene group, while required blob completions and terminal errors are not lost by coalescing.

A network blob request registers its pending completion before send, deduplicates IDs and preserves the 256-request batching limit. On close, resolve/cancel all waiters and stop sender/receiver tasks. On current required blob failure, report a terminal candidate failure; obsolete failures remain nonfatal as today. The facade centrally derives dependency demand; do not leave a second competing request scheduler inside the adapter.

## 4. Package contract: `rerun-xr-package/1`

Implement a versioned directory of immutable files. Its HTTP form is the same directory under an immutable URL prefix. No mandatory ZIP, SQL database, custom native library or new compression dependency is required. A folder of individually bounded files simplifies random reads, interrupted downloads and integrity verification.

```text
<manifest-sha256>/
  manifest.json
  metadata/recording.json
  metadata/blueprint.json
  metadata/diagnostics.json
  timelines/0000/directory.json
  timelines/0000/checkpoints-0000.idx
  timelines/0000/transitions-0000.idx
  timelines/0000/steps-0000.idx
  timelines/0000/state-0000.pack
  plots/0000/directory.json
  plots/0000/samples-0000.bin
  blobs/directory.json
  blobs/index-0000.bin
  blobs/data-0000.pack
  preview.jpg
```

Numeric path components are assigned IDs; never put entity paths or remote filenames directly into filesystem paths. This avoids slash/Unicode/path traversal ambiguities. Every file must be listed in the manifest, with length and SHA-256. The manifest does not list/hash itself: package identity is SHA-256 of its exact UTF-8 bytes, supplied by catalogue/install metadata. This avoids self-referential hashes.

### 4.1 Manifest fields and compatibility

Required fields: `format`, schema major/minor, exporter git revision, upstream Rerun revision, source SHA-256, original store/application identity, source recording size, selected timeline IDs/default timeline, fixed profile, required feature IDs, payload minor/extensions, file table, expected resource maxima, provenance/attribution, omitted-feature summary and complete preparation report location.

Use a deterministic serializer: sorted object keys and stable ordered arrays, invariant finite numeric values, UTF-8 without BOM. Readers parse known typed DTOs and bounded parameter objects. Do not enable arbitrary CLR type loading (`TypeNameHandling`). Unknown optional fields may be ignored; unknown major version, required feature or required binary kind fails before activation. A newer minor may be accepted only if all required features/kinds are known.

Use hex strings for package hashes and manifest blob IDs, and decimal strings for exact i64 times in browser-facing catalogue/manifest metadata. State records may reuse the existing integer-aware Newtonsoft representation. Binary timestamps remain signed i64. Never parse them through `double` or JavaScript `Number`.

The profile freezes rate caps, point/triangle/instance allocation limits, image/depth sizes, selected views and payload versions. A profile change selects another independently prepared package. Do not add a runtime reducer that claims to reproduce arbitrary host budget requests from already reduced data.

The repository profile file should reuse the existing wire names: `rates`, `min_rates`, `budgets`, `max_minor`, `extensions`; add package-only `name`, `schema`, `selected_views` and `resource_limits`. Populate an initial baseline from the current server defaults (points/images/depth/meshes 10/10/5/2 Hz) and current renderer/cache limits, then derive accepted dataset-specific limits from measured admission. Keep source density caps separate from `PointRenderer.maxVisiblePoints` (currently one million). Validate every field against shared engine constraints; fail unknown mandatory keys and missing required fields rather than silently replacing a requested budget. Record the resolved profile in the manifest, including any source-specific reductions. An initial baseline is not automatically a validated PICO quality preset.

### 4.2 Bounded file layout

Set these initial constants in Rust and C# and cover them with shared goldens:

| Limit | Initial value / rule |
| --- | --- |
| Manifest, directory page, checkpoint or state-record JSON | 4 MiB maximum each; reject before allocation |
| Fixed-record index page | At most 1 MiB of records plus header |
| Normal state/blob pack | Target 8 MiB, adjustable by exporter option and measured later |
| One oversized existing framed blob | Dedicated pack; existing 64 MiB payload plus 24-byte header remains hard maximum |
| Checkpoint replay bound | At most 256 transition transactions and 4 MiB delta JSON after the selected checkpoint |
| Candidate metadata | At most 16 MiB decoded scene metadata; stricter max-entity count negotiated with renderer profile |
| Reader opened streams | At most 8 cached file handles; no one-handle-per-blob design |
| Local I/O workers | 2, with at most 16 MiB ordinary read reservations; large single-frame reads require explicit admission |

These are software bounds, not measured PICO performance settings. Enforce both object count and byte bounds. Directory pages describe sorted index pages by min/max keys, file ID, offset, count and checksum; recursively page directories if a root would exceed 4 MiB. No full recording index must be loaded into a single managed dictionary. Byte-limited LRU applies to directory/index pages.

Each fixed-record binary index/sample file starts with a 32-byte little-endian header:

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | 4 ASCII bytes | `RXPK` |
| 4 | u16 | schema major = 1 |
| 6 | u16 | kind: 1 blob index, 2 transitions, 3 checkpoints, 4 steps, 5 scalar samples |
| 8 | u32 | header bytes = 32 |
| 12 | u32 | record stride |
| 16 | u64 | record count |
| 24 | u64 | reserved = 0 |

Validate exact file length with checked arithmetic. Reject unsupported kinds/strides/reserved fields, unsorted records, overlapping ranges and pointers outside listed files. No `MemoryMappedFile` requirement; a small page reader over `FileStream` works in portable tests and Android. Concurrent reads must use independent streams or serialize seek/read on a handle. Do not share mutable `Position` unsafely.

Record layouts:

- **Blob index, 64 bytes:** `u64 id`, `u32 file_id`, `u32 framed_length`, `u64 offset`, FourCC (4 bytes), `u16 payload_minor`, `u16 reserved=0`, SHA-256 (32 bytes). Sorted by unsigned ID. SHA covers canonical framed bytes.
- **Transition index, 32 bytes:** `i64 time`, `u64 ordinal`, `u32 file_id`, `u32 length`, `u64 offset`. Sorted strictly by time; one atomic transaction per time. Ordinals are contiguous.
- **Checkpoint index, 32 bytes:** `i64 time`, `u64 next_transition_ordinal`, `u32 file_id`, `u32 length`, `u64 offset`. Time is the fully applied checkpoint state time.
- **Step records, 8 bytes:** original `i64` source timestamp; strictly increasing, static sentinel excluded.
- **Scalar records, 24 bytes:** `i64 time`, `f64 value`, `u32 flags`, `u32 reserved=0`. Flag 1 = finite sample; flag 2 = gap/clear with value zero. Exactly one flag permitted. Static scalar value is a separate series-metadata field, not a fake timestamp.

Page min/max/count metadata belongs in the directory. State packs are concatenated UTF-8 JSON records addressed by indexes; length/offset delimit records, so no JSON-line scanning or additional prefix is necessary. Blob packs concatenate framed binary blobs without modifying the existing payload bytes. Page/file checksums are verified when installing, and per-blob checksums permit independent streamed validation.

`IPackageStore` exposes `ReadAsync(fileId, offset, length, cancellation)` and file length/identity metadata from the validated manifest. A read must return exactly the requested length or fail. `PackageReader` owns directory lookups and integrity checks; stores own transport only. Return caller-owned byte buffers or explicit disposable leases, never an undocumented borrowed array. Begin with exact byte arrays to match current typed tile readers; add pooling only when lifetimes are explicit. Reserve a read's bytes before scheduling and release reservations on every failure/cancellation path. Do not run synchronous nested reads on the same saturated bounded worker pool or share a seekable stream across concurrent jobs without locking.

### 4.3 State and delta semantics

A checkpoint contains a complete scene snapshot, its blueprint/coordinate state, and provenance descriptors for the selected timeline. Reuse the existing `SceneEntity`/attachments/params structure. Preserve dependency lists, pinholes, source/delivered quantities and explicit unsupported diagnostics.

Implement explicit DTOs: `PackageCheckpoint { timeline_id, t, next_ordinal, scene, blueprint, provenance }` and `PackageDelta { timeline_id, t, ordinal, replace_entities, remove_keys, pinholes?, blueprint?, decimated?, provenance_updates }`. Times and IDs inside state records use the same integer-aware parsing as the current protocol. `remove_keys` is an array of `{view_id, entity_idx}` objects. Absence of an optional replacement retains prior state; an explicit empty array clears it. Do not overload null to mean both retain and clear. Delta index time/ordinal must match the addressed JSON and timeline directory. Checkpoint `next_ordinal` must match its index and the first unapplied transaction.

A delta transaction contains arrays `replace_entities` and `remove_keys`, optional full replacements for `pinholes`, `blueprint` and `decimated`, and provenance updates. Replacing an entity replaces all its parts/attachments; absent parts do not survive. Removal identifies `(view_id, entity_idx)`. Duplicate keys, contradictory remove/replace operations and duplicate representation kinds fail validation. Apply the transaction to a candidate map, validate, then publish together.

Checkpoints represent state **after** every transaction at their timestamp; replay starts at `next_transition_ordinal`. Seeking `t` selects the latest checkpoint at or before `t` and applies transitions with time `<= t`. At the first timeline bound, always write a checkpoint, including an empty scene if appropriate. Forward playback may retain the reconstructed map; reverse seek uses checkpoints rather than attempting to invert deltas.

Create a new checkpoint before a delta chain would exceed either bound in §4.2. The bound counts actual transactions/bytes, not elapsed recording duration; do not emit checkpoints across empty six-hour gaps just because time advanced. At a checkpoint that replaces a large transaction, the next ordinal excludes that already-applied transaction.

### 4.4 Blob identity and dependency correctness

Current IDs are low 64 bits of BLAKE3(FourCC + payload), **excluding the frame header**. Header `entity_idx` can differ when two presentations share the same payload. Deduplicating whole frames and calling different headers a hash collision would be wrong.

For packages, canonicalize the header's nonauthoritative `entity_idx` to zero, retain ID/FourCC/payload, and select a validated consistent payload minor. Source ownership always comes from scene references. Validate that equal IDs have identical FourCC/payload and compatible interpretation; a true payload collision or incompatible interpretation fails export. Do not collapse distinct incompatible minor interpretations just because IDs match. V1 export uses a declared minor-1 profile and validates every blob with its typed reader.

**Required integration correction:** current `ImagePanelRenderer.Apply` still derives source IDs from `BinaryHeader.EntityIndex`/`tile.Header.EntityIndex` when managing `pendingBySource` and `completedBySource`. This conflicts with shared immutable blobs and would make canonicalized images all appear to belong to source zero. Before enabling canonical headers, pass an explicit image-demand map from the candidate scene into the renderer: `(source_generation, entity_idx) → requested blob`, plus `(view_id, entity_idx) → presentation snapshot`. Track a blob's many source consumers separately from the one shared decode/texture resource. A decode completion satisfies every still-current consumer of that blob; a mesh-only texture has resource demand but no camera playback stream. Preserve pending image progress per logical source using these maps in **both modes**. Remove scheduling/ownership uses of header entity IDs; do not merely disable `Playing` in local mode to conceal the issue.

Use SHA-256 in the package index so local C# integrity checking needs no new BLAKE3 implementation. Rust still computes and validates wire IDs. Package scope plus ID is the logical cache key; first release clears RAM/GPU caches on source switch. A future global cache must also validate canonical content/schema, rather than trust the 64-bit ID alone.

Compute closure through `blob_ids`, every attachment's references, `resource_blob_ids`, embedded mesh texture IDs and linked camera/depth resources. Validate that the closure is complete and feature-compatible at export time. Shared mesh textures must not become floating image panels just because they appear in the asset table.

## 5. Deterministic extraction and export

### 5.1 Preparation CLI

CLI commands now exist for development packages; strict export remains blocked while interactive/media stores are incomplete. The original full-range command shape below requires explicit cache/scratch paths and `--allow-diagnostics` during development. `--verify-reference` checks all candidate boundaries at t−1/t/t+1 and seeded interval probes against original extraction before publication. Completed packages must pass that gate; structural `verify --deep` alone does not claim source equality. Commands are extended in milestone 2:

```sh
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-prepare -- export \
  --file "$RERUN_XR_DATASETS/m2/go2-ar-nyboesgade-1.rrd" \
  --store 'Recording:dimos:4f8fe84a2b9f4af4a73c449977ab3511' \
  --timeline log_time --profile profiles/pico-replay-v1.json \
  --cache "$RERUN_XR_BUILDS/standalone/preparation-cache" \
  --scratch "$RERUN_XR_BUILDS/standalone/export-scratch" \
  --allow-diagnostics --verify-reference \
  --output "$RERUN_XR_DATASETS/prepared/go2-v1"
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-prepare -- verify \
  --package "$RERUN_XR_DATASETS/prepared/go2-v1" --deep
```

`inspect` prints requirements, timelines, bytes and preparation diagnostics without starting a server. Support one store per package; require `--store` for multi-store inputs. `--timeline` is repeatable, and selected timelines are independently exported with shared immutable assets. Explicitly report excluded timelines; their selection is unavailable locally. Handle static-only input through an explicit synthetic local timeline `static`, range `[0,0]`, no playback/step capability; do not modify host timeline semantics to achieve this.

Profiles are portable versioned repository JSON, not machine-specific paths. The source file stays read-only. Export into a sibling staging directory, stream assets to disk, perform deep verification, then atomically publish the output. Refuse an existing output unless a separate explicit replacement workflow is requested. No authentication tokens or host addresses enter the package. External dataset/build storage rules apply to generated fixtures, packages and reports.

Eager ingest is initially allowed under a configured memory budget and source-size admission check; decoded size is not equivalent to file size. Report OOM/resource limitations honestly. Integrating `LazyStore` for large source preparation is a separate optimization if selected recordings require it. Do not accumulate every exported blob in memory while processing.

### 5.2 Stable source index and query dependencies

Build one immutable index per store/timeline: original row timestamps, per-component update timestamps/RowIds, static data indicators, clear events, frame edges, annotations/calibration and component dependencies. Reuse upstream indexed chunks and tie resolution. Existing `sampling.rs` reconstructs timestamp sets on repeated queries; move that work out of the export inner loop. Cache invalidation for future live-host ingest uses a store revision; a frozen package export has no changing revision.

In v1, use a conservative global union of all timeline component changes, not an optimistic entity-local dependency graph. Any source transform, annotation, origin/filter or calibration change may invalidate derived presentations. This costs more queries but avoids missing named-frame/ancestor dependencies. Dependency-directed invalidation can optimize the same API later.

Keep row tie ordering in Rerun, not in the package. At each candidate time the shared extractor queries the completed database and yields the final state for that time. This resolves simultaneous data and clear events consistently. Collect the original step index from upstream timeline navigation semantics and compare against `step_recorded`, not a filtered list of visible entities.

## 6. Export schedule: source timestamps alone are insufficient

### 6.1 What must be preserved

Current output depends on two times: the rate-sampled query for a data class, and the actual cursor for transforms/presence/clears. Static values can override temporal values. A payload may become visible at the first source row before a grid boundary, disappear immediately at a clear, or restart inside a partially sampled interval.

The exporter must match the current all-view fixed-profile extractor at arbitrary cursor times for every retained feature. Do not introduce a second 30 Hz quantization of the recording in addition to the declared class caps. Headset frame refresh and recording-state change times are different concepts.

### 6.2 Candidate generation algorithm

For each selected timeline:

1. Add timeline start/end and **all** original component/clear/frame/annotation timestamps, clipped to its valid range. This covers current-cursor changes and first/restart exceptions.
2. For every retained extractor family, declare its sampling inputs and configured cap. For every timestamp in the conservative union, add its effective sampled transition under each applicable capped class using §6.3. This also covers style updates that do not coincide with position/image-buffer updates.
3. Uncapped/static classes need only source/current-cursor candidates. Preserve the existing source-rate decision; do not infer that a nominal camera rate always exceeds its cap when the current implementation averages over a long sparse extent.
4. Sort/deduplicate candidates in bounded/external sorting if necessary. Query the shared engine at each candidate. Compare canonical semantic output and append deltas only for actual changes.
5. Separately emit the original step index and normalized scalar samples. Plot windows are not part of this state schedule.
6. Deep-verify every boundary and randomized interior times against the reference engine. Any newly retained extractor whose state is not piecewise constant under this schedule must supply its own transitions, or export must fail that feature explicitly.

Do not generate every empty grid tick across a long source gap. The next delivered state can change only when a relevant row becomes query-visible, or an actual-cursor dependency changes. Conservative union/inverse mapping gives work proportional to source changes and retained class count, rather than recording duration times display frequency.

### 6.3 Exact integer temporal mapping

Existing temporal sampling in `rerun_xr_scene` is:

```text
q(t) = floor(floor(t*h/D) * D/h),  D = 1,000,000,000; h = integer cap Hz
```

For a source change at `s`, the earliest cursor with `q(t) >= s` is:

```text
k = ceil(s*h/D)
effective(s) = ceil(k*D/h)
```

Use Euclidean floor and signed ceil division with i128 intermediates in Rust, including negative timestamps. Clip only after computing; do not overflow `s*h` in i64. At 3 Hz, `s=333,333,333` becomes grid-visible at cursor `333,333,334`, not `333,333,333`. Floating-point rounding or replacing this with `ceil(s / period)` loses the boundary.

For sequence sampling `stride=ceil(playback_hz/cap_hz)`, the equivalent effective time is `ceil(s/stride)*stride`. Include the raw `s` candidate as required by first appearance, current-cursor clears and uncapped dependencies. Static sentinels are never passed into these formulas.

The finite arithmetic check described in §2.2 verifies these formulas only. Add exhaustive small-domain comparisons against the actual sampling function plus full-size boundary tests at `long` endpoints. Avoid assuming correctness from a few positive timestamps.

### 6.4 Canonical differences and provenance

Do not compare the server's serialized messages wholesale: wall-clock facts, prefetch/LRU retention and plot queries are transport/runtime details. Compare resolved scene entities/parts, source identity, payload references, pose/calibration, visibility, annotations, reductions and blueprint state.

Some `sample_t`/`sample_time` fields currently carry the **query anchor**, which can advance on a grid even when the latest source row/payload does not change. Blindly diffing those fields recreates a dense timer stream. Classify each parameter explicitly:

- Visual/behavioral values are always included in semantic diffs.
- Actual source sample provenance is stored with a change.
- Query-anchor provenance is reconstructed from the stored sampling policy and current cursor, with the same first/restart rules; never delete it merely to pass equality tests.

Implement and test this parameter classification in the shared engine. If a current renderer uses an allegedly diagnostic value for behavior, it is not safe to omit it. Verify RGB-D image association and sample timing in particular. If classification cannot be proven for a kind, retain its extra transitions and report the metadata cost rather than silently altering semantics.

## 7. Geometry reuse and the transform decision

Start with root-space payloads identical to the host output. The point/line/mesh renderers currently draw shared root-space buffers, and `pos/quat/scale` in scene metadata do not by themselves provide a complete independent per-entity transform pipeline.

Milestone 1 reports, per entity, source geometry changes, resolved-transform changes, unique blob bytes and duplicated geometry attributable to transforms. Compare a stationary geometry fixture with a moving parent and the real Go2 source. Illustration only: 100,000 points at 16 bytes each and ten unique updates/second are about 960 MB/minute before headers. Package bytes are not bounded by compressed `.rrd` size.

Keep root-space v1 if measured selected packages meet agreed download/storage budgets. Otherwise implement **geometry factoring as part of milestone 2**, using an explicit feature such as `local_geometry_affine_v1`, supported by both modes:

- Separate local geometry from resolved 3×4 affine transform tracks; preserve shear/reflection and stepwise latest-at transforms.
- Preserve transform effects on world-space radii and inverse-transpose normals; retain screen-space radii semantics.
- Extend scene parts with an affine matrix under negotiated wire capability; legacy host clients continue receiving baked root-space payloads.
- Point tiles retain local bounds and gain presentation/transform indirection for compute culling and draw; shared geometry used by multiple entities needs independent draw instances, not an ID-only visible list.
- Lines/meshes need per-draw affine properties; depth already has camera/world projection matrices and must not be transformed twice. INST contains per-instance transforms and requires an explicit composition rule.
- Transform bounds for fitting/focus and both-eye culling; avoid assuming TRS or uniform scale. Preserve the recording-to-Unity axis conversion in one place after source-space transforms.
- Root-space and factored outputs must match within defined quantization tolerance, including mirrored/nonuniform-scaled fixtures. Profile/version negotiation and old wire goldens remain valid.

Do not quietly ship huge duplicated scenes or undertake this renderer change before its measurements justify it. Record the selected representation and evidence in the milestone report. This is the one deliberate conditional design branch; all ordinary package/session decisions in this document are fixed.

## 8. Scalar plots without a host query

A single exported SERS tile would lock the user to a preselected plot window. Export normalized scalar records instead, and share a typed plot presentation path across host/local modes.

### 8.1 Normalize once in Rust

Refactor `series.rs` into `resolve_series_rows(...)` plus the existing reducer. Resolve greatest upstream RowId at identical timestamps, static precedence, empty/nonfinite values and direct/recursive clears. Store finite f64 values and explicit gap rows. Represent a static scalar separately so a local query can synthesize it at the requested window start, matching current behavior without inventing a permanent source time.

An invalid value or clear at a timestamp competes with a sample according to upstream row ordering. Export one resolved record, not two ambiguous records. Use the same finite-f32-admissibility rule as current reduction; record unsupported multi-value scalar behavior rather than expanding it silently.

Index sample blocks by min/max timestamp and series identity. Read only intersecting blocks and process records as a stream; the portable reader must not load an arbitrarily long full series just to pan a plot.

### 8.2 Local query and shared rendering

Introduce immutable `PlotFrame`/series view data with exact `long[]` times, float min/max, optional bands, break flags, window metadata and source names. Existing `SeriesData` can be adapted; provide constructors/factories in the portable assembly. Add `SeriesPanelRenderer.Apply(PlotFrame)`; keep SERS parsing only in the host decoding adapter. Local plots no longer need to generate fake hashed SERS blobs or add BLAKE3 to C#.

Port `reduce` exactly: inclusive `[start,end]`, 1–4096 pixels, integer bucket boundaries, min/max retention, endpoint representative-time rule and break handling within one bucket. Use decimal or checked wide arithmetic for `((t-start)*pixels)/(end-start)`; never subtract absolute i64 times into an overflowing long. Differential fixtures must cover a clear inside one bucket and source rows at both edges.

The existing default plot window is the last 30 seconds/900 sequence ticks of each group's source extent, not a global cursor-centered window. Preserve that initial behavior. User pan/zoom updates only the selected view generation; other panels remain synchronized to the cursor. Local and host may use different data acquisition but must render equivalent `PlotFrame` results.

Keep current allocation guards (at most 64 paths per plot and pixel bounds). If very large raw windows exceed local latency goals, add a min/max hierarchy preserving gap information, or fail a declared profile limit; naive min/max summaries that bridge clears are unacceptable. Complete chart styles/bar charts remain visualization work, not hidden dependencies of standalone playback.

## 9. Local runtime, resource admission and presentation

### 9.1 Clock and controls

`PackageReplayBackend` uses injected monotonic ticks/frequency, an exact integer anchor cursor and rational speed. Convert elapsed ticks using decimal/wide arithmetic, clamp before converting back to long, and reanchor on pause/seek/speed changes. Do not use Unix epoch or server clock synchronization locally. Include full-range signed-i64 tests and clock injection so tests do not sleep.

Distinguish three boundary policies: automatic playback clamps and pauses at the recording end; explicit out-of-range cursor commands fail transactionally like the host; UI fraction input clamps to `[0,1]` before mapping through the existing `TimelineRange`. Do not conflate them into a generic seek clamp.

Preserve current controls: play/pause, 0.5×/1×/2×, strict previous/next source update, timeline switch, view subscriptions, plot windows and source/entity visibility. The original source-step index may point to a time whose reduced visible state is unchanged; that is expected. Reaching the end pauses. Changing timeline starts at its range minimum as the host does. Seek requests from a dragged rail are coalesced, but the final released target is always honored.

### 9.2 Opening and mode switching

State machine: `Closed → Opening → ReadyPaused ↔ Playing`, with `Seeking`, `Buffering`, `Suspended`, `Failed` and `Closing` substates. Keep authoritative playback intent separate from resource readiness.

1. Validate new source metadata/capabilities in staging while current source continues. Network credentials stay in the host adapter and are never persisted into local package metadata.
2. On accepted switch, increment source generation, stop old command submission, cancel and asynchronously drain its tasks. Suspend/hide workspace presentation and release old pins/resources through one reset contract.
3. Activate the new source, reconstruct its initial state and reveal only after required resources are ready. If post-commit loading fails, return to the chooser with a clear error; do not promise the disposed old source can magically continue. Its reopen descriptor/cursor may be retained for an explicit retry.
4. Source-open failures before commit leave the existing source untouched. Closing the active source returns to the chooser. Host disconnect never silently selects a local recording.

Avoid `Thread.Join`/`.Wait()` on the Unity thread during mode switches. Existing image decode cannot necessarily be interrupted inside native code; signal generation cancellation, hide/reset presentation, and await disposal/drain outside the frame-critical path. Retain reservations until the old decoder/read actually finishes. All tasks, including Editor play-mode tasks, have an exit/lifetime token.

### 9.3 Seek reconstruction

Binary-search checkpoint directory, load the latest checkpoint at/before the target, apply its bounded delta chain and derive the subscribed representation set. Validate an entire reconstructed snapshot with `SceneState` before publication. Then compute resource closure and schedule missing assets. Original blueprint/layout is source state; user workspace placement and visibility preferences are UI state and do not get overwritten on every seek.

Generation cancellation applies at file/block reads, reconstruction, plot reduction and decode completion. File I/O may complete after cancellation; discard stale results or admit only still-required immutable bytes. One slow read cannot publish an old cursor after a newer seek. Reverse-seek is random access, not replay from recording start.

### 9.4 Coherent presentation and readiness

Existing `WorkspacePresenter.Update` applies buffers/panels incrementally. Some image logic intentionally keeps an older completed image while a newer decode is pending. That is useful for host streaming, but it cannot count as a fully presented local seek target.

`SceneApplySystem` must expose `BeginCandidate`, budgeted `ApplyPending`, `CandidateStatus` and `ResetSource`. Track readiness for points, lines, meshes, textures, depth/color association, INST construction, plots, camera planes/frustums and panel layout. Instances and linked resource readiness must participate; checking only primary blob existence is insufficient.

For explicit local seeks, hide **data content** while staging; keep the shell/timeline/loading controls and XR tracking alive. Once all required representations are ready, commit one revision and reveal the workspace. This avoids allocating two complete GPU scenes. Do not reuse `MotionSystem.requested=false` as the loading gate: that currently unsubscribes the workspace and could deadlock the load. Add a separate presentation-ready gate consumed by draw/panel visibility.

For forward playback, keep a ready next candidate prefetched. If not ready at its transition, keep the last complete state, show buffering, and reanchor the local clock at the last presented cursor. Resume when the coherent candidate is ready. Do not let geometry advance while an old camera is labelled as current. Implement scene/asset backpressure so large upload workloads cannot be canceled every 33 ms before ever completing. Coalesce superseded candidates only at safe boundaries, never terminal asset/error events.

Host mode retains host authority and current useful image completion behavior during normal streaming. Explicit host seeks may use the same coherent staging gate, but local buffering must not send false authoritative time back to the server. A source policy chooses presentation behavior within the same apply system; do not fork all renderers.

### 9.5 Memory ownership and caches

Introduce pin leases for a candidate dependency set rather than changing one global `required` set prematurely. Admission checks visible framed bytes, decoded images, metadata/plot buffers, GPU allocation and temporary staging. For single-scene transition, release/reset the old scene before admitting a candidate that cannot coexist; for smooth transition, prove both fit.

Existing limits to preserve/account for initially:

- Framed blob cache defaults to 256 MiB.
- Point arena is 128 MiB, with fixed slots of `48 + 16384*16` bytes. Profile validation must count tile slots, not only point count; many tiny entities can exhaust slots.
- Line, mesh and depth GPU caches are respectively 32, 64 and 16 MiB in current code.
- Native image queue reserves 16 MiB of decoded output and allows one active/two waiting jobs.
- Instance resources, decoded textures, staging pools, indirect buffers and parser-retained frame arrays consume additional memory. These values do not sum to a proven device-safe budget.

`PointTile`, `MeshTile`, `DepthTile` and decoder inputs can retain the original byte arrays after `BlobCache` eviction. Track ownership/reference retention; either release frame references after upload when the renderer can do so safely, or include them in resident managed-byte reporting. Do not claim a bounded heap based only on the cache's `Bytes` field.

CPU decoding and GPU upload have independent quotas. Reads reserve expected bytes before allocation. Prefetch is lower priority than demand and never pins unbounded future data. A permanently invalid required asset fails once per source/query and surfaces a diagnostic; it cannot remain `Loading` forever or retry each frame.

Add explicit source reset hooks: clear point visible slots/count, line/mesh/instance visible lists, depth draws/reserved points, image decoder/panels/textures/failure maps, plot GameObjects, browser rows/filter/layout IDs, pending commands, bounds/fit and focus references. GPU arenas may stay allocated if their entries/identity mapping are reset correctly. Session-level source separation prevents accidental ID reuse.

### 9.6 Lifecycle and fixed quality

Local lifecycle suspension is implemented: Android pause/focus callbacks freeze the local clock, preserve speed/play intent, stop new lookahead and cancel outstanding plot requests. Local pause bypasses transport shutdown. `Builds/standalone/local-lifecycle-unity-v2` passed the actual pause/resume callback, offline rendering, reverse seeks and interval-end playback; portable active-Go2 checks also simulate 60 seconds of background elapsed time and commits while suspended. Installed-library resume-state persistence is implemented and verified separately; complete device lifecycle qualification remains pending.

On Android pause/focus loss, suspend local elapsed time and save exact cursor/timeline/source descriptor. Cancel low-priority work; never advance by background wall time on resume. Reopen/rebuild resources if the application/device lifecycle invalidated them. Host mode reports connection state and reuses its existing reconnect policy when implemented, rather than pretending a disconnected host remains authoritative.

A local fixed profile may skip decode/upload of hidden views but retains their state indexes for reopening at the current cursor. Hiding does not reallocate baked spatial density. Only supported GPU LOD controls remain dynamic. Unsupported quality controls are disabled with a short explanation; all reductions remain visible using existing source/delivered badges.

### Normalized component-row extension under implementation

`component_rows_v1` adds RXPK index kind 6 with 40-byte rows: signed i64 source time at offset 0, original unsigned u128 RowId in little-endian bytes at offset 8, u32 pack-file ID at offset 24, u32 payload length at offset 28, and u64 offset at offset 32. Rows sort strictly by `(time, RowId)`; distinct rows at the same timestamp remain distinct. Numeric directory IDs assign filesystem paths. Each stream directory identifies original timeline/entity/component, its encoding and paged first/last composite keys/counts. Existing kind-5 scalar indexes remain unchanged.

A row payload begins with a little-endian u32 cell count, followed by a homogeneous `f64`, `f32`, `u32`, `u8`, `bool`, `rgba8` or `utf8` vector. The declared `bar_rows_v1` extension also supports presence-prefixed `f64_tensor` vectors as described above. Floats retain their IEEE bits, including NaN gap markers and signed zero. RGBA cells are four channel bytes in R/G/B/A order, not an ambiguous packed numeric color. UTF-8 cells use u32 byte lengths with strict Unicode validation. Empty vectors preserve authored empty/clear data. Ancestor recursive clears are projected into an effective-clear stream that retains original time/RowId provenance; style and variance query rules stay separate.

Index pages remain at most 1 MiB and row packs/payloads at most 8 MiB. Text rows declare `text_rows_v1` alongside `component_rows_v1`: `TextLog:text` uses `utf8_text` with an original/search pair, while `TextDocument:text` contains one original body. The text catalogue binds every stream to the original entity/path/timeline and includes effective clears, native-normalized levels, colors and document media types. A requested range admits at most one million rows/cells and 64 MiB of raw result bytes. Static source rows participate in every range; style bootstrap adds the greatest original row key at/before the lower bound, while scalar/variance data do not bootstrap. Package readers do not infer styled results from previously rendered plot windows. Exports with plot sources now require `rich_series` and declare `component_rows_v1`. The local provider bootstraps effective clears as well as style components, matching upstream latest-at suppression after a pre-window clear. Scalar/variance data never bootstrap. The new SDK-corpus Unity gate passes; broader example/device acceptance remains pending, and it does not complete the remaining interactive providers.

Merged responsiveness checkpoint (`06f83ac` plus interval-coverage correction): 685 Rust tests passed (21 ignored), the full portable suite passed, and the active Go2 package exercised 0.5×/1×/2× lookahead plus underrun recovery. `Builds/standalone/merged-local-plots-v2` passed the actual Unity plot gate. `Builds/standalone/merged-source-switch-v4` passed local → host → local → host, including offline playback to the exported interval end. Local loading now tests whether the presented epoch covers the continuous cursor, rather than requiring equality with its original state timestamp. Portable checks reject the old epoch at the next indexed boundary. These receipts do not qualify complete exports or emulator/hardware playback.

## 10. Downloaded library and optional remote packages

### 10.1 Installed library

Use `Application.persistentDataPath/Recordings/<manifest-sha256>/` for complete packages and a separate partial-download directory. Android app-specific storage needs no broad external-storage permission; uninstall normally removes it. Persist installed-library records, resume cursor and UI placement under package identity. A changed catalogue entry does not mutate an installed package.

Library UI has two peer actions, **Connect to host** and **Open recording**. Keep endpoint/token handling; add downloaded/bundled examples, progress/cancel/delete and compatibility status. An installed recording opens without contacting a catalogue. Bundle one small demo; copy it from Android StreamingAssets through UnityWebRequest into verified package storage when a normal filesystem path is needed. Avoid shipping large recordings directly inside the APK.

Use UnityWebRequest plus `DownloadHandlerFile` in the Unity adapter. Download each listed file directly to disk, verify length/hash in bounded workers, and mark the package ready only after dependency-complete validation. Pause/cancel and interrupted-install recovery operate at file granularity initially; retain verified files and redownload incomplete ones. Verify free space including partial files and an update's old version. Deleting a playing package first closes it or defers deletion until file leases end.

Use the manifest hash from catalogue metadata as the identity root; without a trusted catalogue this provides corruption detection, not publisher authenticity. Keep file paths relative and inside the install root; reject absolute paths, `..`, symlink escapes and duplicate manifest paths. This is ordinary package parser correctness, not a separate approval workflow.

### 10.2 Streaming after complete offline playback

`IPackageStore` provides bounded reads from local files; the later HTTP implementation fetches immutable packs or validated ranges through the same API. Initial streaming may download whole 8 MiB packs and cache them, simplifying integrity and buffering. It does not need a runtime compute service.

Range optimization must check `206`, exact `Content-Range`, byte count and pinned object identity. For `200` when Range is ignored, stream the complete object to a bounded disk install/cache path or reject it; do not parse byte zero as the requested offset. Treat `416` as an index/object mismatch. Do not treat multipart ETag as a SHA checksum. Disable transparent content encodings that would invalidate byte offsets; verify SHA-256 from the manifest/index independently.

A package session pins one immutable revision. Network loss pauses when demand cannot be satisfied; verified cached data remains usable. Only a complete installation is labelled **Available offline**. Streaming is optional work after milestone 4, not a hidden prerequisite for local playback.

### 10.3 Preparation service later

A future upload service invokes the same versioned exporter in a CPU container, validates output, then publishes an immutable manifest URL. It can expose job status and quotas without participating in playback. No new cloud dependency is required for the first ten examples or host mode. Storage hosting and source/data redistribution permissions remain separate from technical compatibility.

## 11. Feature scope and example acceptance

Build a committed `docs/recordings/standalone-examples.json` matrix during implementation. For each pinned recording include source URL/revision/hash/license, timelines, expected views/kinds, omissions, profile/package hash, reference times and software/device acceptance evidence.

Start with a small retained-feature set exercising points, lines/boxes/arrows, meshes/textures, JPEG/PNG panels and pinholes, supported depth/RGB-D, scalar plots, entity controls and playback. Go2 and TUM are integration fixtures; public gallery content should be selected from actual inspected recordings with redistribution rights. Do not call ten selected examples supported because a thumbnail loads or because unsupported cards are present.

Parser-only POSE/VSMP support does not imply working visualization/video playback. Require an implemented renderer/decoder and a real acceptance recording before allowing that required feature in a strict package. Video/GOP support, graphs, state timelines, general 2D overlays and tensor/volume renderers can enter later through the same package feature registry. No automatic full-viewer parity is claimed.

Default export policy is `strict`: fail when required visible data cannot be represented. A deliberate `allow-diagnostics` mode may produce an exploratory package with explicit omissions and an incomplete status; it is not accepted as a fully supported example. Retain valid peers when one optional representation is omitted, preserving current composite-entity behavior.

## 12. Four delivery milestones

### Milestone 1 — One architecture, one real standalone vertical slice

**User-visible result:** the Unity app can connect to the existing host or open one prepared recording locally, using the same basic workspace and controls.

Implementation sequence:

1. Record current host behavior and verification artifacts; preserve uncommitted changes. Follow repository main-branch/storage rules. Freeze existing wire goldens before refactoring.
2. Extract the Rust replay engine and make the host call it. Preserve minor negotiation, attachments, all-view/multi-view layout, source IDs, command rollback and blob retention.
3. Extract the WebSocket backend; turn `RerunXRSession` into the facade and migrate presenter/control calls to typed operations. Move bounded resource apply/reset into `SceneApplySystem`.
4. Implement package schema, index readers/writer and initial exporter with conservative event schedule. Normalize scalar rows but complete interactive plot handling may finish in milestone 2.
5. Implement one-timeline package backend, basic clock/seek and source controller. Render a small adversarial fixture and an authentic source interval using existing renderers with the PC process stopped.
6. Measure root-space geometry expansion, conversion peak RAM/time, package bytes, first-open, seek-to-present and resource peaks. Choose baked/factored geometry under §7 and document the decision.

Required evidence: existing host portable tests and relevant Unity checks pass; no wire-golden drift; root-transform/clear/texture dependencies match reference; local A→B→A reverse seek is deterministic; host→local→host switches do not retain old geometry or accept late callbacks. Include a paused scene with multiple image/mesh references to one texture. A small authentic interval is acceptable only with explicitly recorded original timestamps and interval bounds; full-range acceptance belongs to milestone 2.

Deliverables include shared engine/backend contracts, package format fixtures, runnable CLI/portable reader, Editor opening path, measurement report and revised estimate. A schema parser alone does not complete this milestone. If a headset is available, run the small slice early; lack of a device does not justify skipping software integration.

### Milestone 2 — Complete offline replay for the retained feature set

**User-visible result:** full-range Go2 plus RGB-D/retained-feature recordings play without a server, with exact timeline navigation, interactive plots and bounded resources.

Implementation sequence:

1. Complete temporal dependency index, exact candidate schedule, provenance classification, checkpoints/deltas and paged source-step navigation. Export all selected timelines independently.
2. Implement scalar sample export/local query and typed PlotFrame rendering for both host/local. Preserve per-source plot extents, gaps and row ties.
3. Complete candidate pin/admission, asset validation, staging/readiness and coherent local seek/forward playback. Handle large frames, resource pressure and permanent errors without retry loops.
4. Implement selected transform factoring only if milestone-1 evidence requires it; preserve legacy host rendering and add negotiated capability.
5. Complete mode switch/reset, hidden/reopen, timeline changes, suspension, last-target scrub completion and source-neutral diagnostics. Address code-retained byte arrays in memory accounting.
6. Deep-verify full packages against reference extraction and independent source fixtures. Include real sparse Go2 gaps rather than shrinking the timeline to an easy clip.

Required evidence: portable and Unity package replay checks; random/forward/reverse seeks with identical semantic state; each retained visual class captured; all four real Go2 scalar channels locally queried over multiple windows; TUM units/median/color association preserved; no socket created in local tests; stress through repeated mode switches and cancellation. Package report states worst required bytes/slot counts and no missing dependencies. Profile errors are explicit and transactional.

### Catalogue deployment and implemented browsing

`WorkspacePresenter.recordingCatalogueUrl` configures a direct HTTPS JSON endpoint (loopback HTTP is allowed for verification). An empty setting shows a clear unavailable message. Opening installed recordings never fetches this endpoint. **Open recording → Browse examples** loads at most 1 MiB/128 entries, shows title/description/licence/size and compatibility, exposes source attribution, and installs through the existing verified library with progress and cancellation. Refresh results are generation guarded. A changed catalogue never modifies an installed immutable package. There is no shipped catalogue endpoint, bundled demo or accepted public example set yet.

The catalogue object has integer `schema: 1` and a `recordings` array. Each entry requires exactly these fields:

| Field | Meaning |
| --- | --- |
| `manifest_sha256` | Lowercase SHA-256 of the exact manifest bytes |
| `title`, `description`, `license` | Bounded nonempty UTF-8 display/attribution text |
| `source_url` | Original source attribution URL |
| `package_url` | Direct immutable HTTPS directory URL ending in `/`; no query, fragment, credentials or redirects |
| `download_bytes` | Canonical positive decimal **string**, including manifest plus every declared payload file |
| `payload_minor` | Integer package payload minor version |
| `required_features` | Distinct bounded feature names used for compatibility filtering |

Installation validates the pinned complete manifest, exact total bytes, minor version and feature set against the entry before downloading payloads. It then hashes and deeply verifies the package through the normal installer; catalogue declarations do not bypass compatibility or completeness checks. Source/licence declarations must be reviewed when selecting real redistributed examples. The HTTP runner uses a synthetic independent contract recording solely as test evidence.

`Builds/standalone/catalogue-unity-v1` passed real chooser pointer controls, incompatible-entry filtering, licence display, file-backed HTTP installation/reuse, canceled-refresh result rejection and catalogue/manifest mismatch rejection before payload download. The full portable suite passes exact sizes beyond JavaScript's safe integer range, strict schema/URL bounds, identity pinning and immutable catalogue data. `Builds/standalone/catalogue-unity-v2` additionally passes the detail page and copying the exact original source URL. Device acceptance remains pending.

### Milestone 3 — Headset library and prepared example gallery

**User-visible result:** launch the app, choose a host or a recording, download compatible examples, and reopen installed recordings offline.

Implement library/install/download state machine, bundled demo, manifests/catalogue, progress/cancel/delete/resume-at-file-boundary, immutable updates, saved cursor/placement, compatibility filtering and deployment documentation. Add approximately ten **accepted** examples where the retained feature set and licensing allow; report a smaller accepted set explicitly rather than weakening checks to reach ten.

Required evidence: clean install and first launch with bundled demo; no catalogue access needed for installed playback; interrupted download/relaunch/corrupt file/disk-full handling; active package deletion; manifest/version mismatch; downloads can run during host/local playback without unbounded I/O. Keep large assets/builds on external storage and commit only manifests/provenance/fixtures permitted by repository policy.

### Milestone 4 — Device acceptance and dual-mode release

**User-visible result:** one signed ARM64 IL2CPP application demonstrates both modes on physical PICO hardware, with sustained offline playback and dependable switching.

Run strict formatting/Clippy, portable checks, relevant Unity regressions/captures and fresh Android build/plugin checks. Validate actual native decoding, both-eye transforms/culling, passthrough/input, loading gate behavior, suspend/resume and storage. Playback must work with the PC stopped, USB disconnected and Wi-Fi disabled. Test host mode separately through its currently supported transport; LAN/TLS readiness is its own tracked gate.

Measure at least 30 minutes of play, seeks, hide/reopen, plot navigation and source switches. Record device/OS, refresh rate, profile, package versions, frame-time percentiles, memory categories, decoder/I/O backlog, seek latency, temperature/thermal throttling if observable, and failures. Keep software and hardware acceptance separate in the report. An APK build or Editor screenshot cannot close this milestone.

Optional follow-up work after these milestones: range streaming, multiple precomputed profiles, uploaded-recording preparation service, larger-source ingest and simultaneous multi-source workspaces. None should delay proving the core dual-mode architecture.

## 13. Verification contract and implementation commands

### 13.1 Test matrix

| Area | Required cases / oracle |
| --- | --- |
| Rust engine extraction | Before/after host snapshots and typed payload goldens at identical profile/times; wrong commands retain prior state |
| Export boundaries | Negative/large i64, odd caps, immediately before/at/after source and inverse-grid boundaries; uncapped classes and sparse gaps |
| Rerun semantics | Static precedence, same-time RowId ordering, partial component updates, recursive clear/restart, moving ancestors/named frames, calibration/annotation changes |
| Reconstruction | Checkpoint exact-time inclusion, zero state, 256-transaction limit, dense bursts, missing/deleted attachments and metadata, A→B→A reverse seeks |
| Identity/resources | Same payload with different header entity ID, two camera sources sharing identical bytes, zeroed package header IDs, conflicting payload under one ID, mesh-only texture without camera stream, panel/plane sharing, source-switch ID reuse |
| Plots | Static scalar at arbitrary window start, gaps/clears/nonfinite, same-bucket break, exact endpoint bucket, min/max extrema, negative timestamps and pan/zoom cancellation |
| Concurrency | Rapid seek/timeline/profile changes, late network/blob/decode completion, missing current/obsolete blobs, bounded inbox and prefetch backpressure |
| Presentation | All retained kinds ready before local commit; old image not counted ready; data gate does not unsubscribe; failure terminates loading |
| Memory | Fixed point slots with many tiny entities, frame arrays retained by tiles, oversize required set, repeated switch/seek, worker reservations released on all failures |
| Package/install | Truncation, invalid lengths/offsets/counts/paths, unknown major/features, wrong hashes, interrupted download, disk full, duplicate manifest paths |
| Platform | netstandard build, IL2CPP stripping/JSON DTO preservation, file-backed downloads, native image plugin, lifecycle and physical stereo |

Two oracles are necessary: (a) shared reference engine against reconstructed package and (b) independently known source fixtures/goldens. Sharing extraction code cannot detect every semantic bug. Test raw source expectations directly for units, camera association, clears, original step times and extrema. Compare semantic JSON numerically, not incidental property order; blob payloads should match exactly unless a documented factoring/quantization tolerance applies.

Do not run random validation only at exported event times. For each boundary test `t-1,t,t+1` if representable; sample interval interiors and random targets across the complete recording. Persist random seed and selected targets. Fail export deep verification on discrepancy, with the entity/field and reference/package state in the report.

### 13.2 Harness integration

The existing portable tests are an executable, not a conventional `dotnet test` suite. `clients/dotnet/RerunXRClient/RerunXRClient.csproj` compiles all portable `Runtime/**/*.cs`; new files there automatically join both environments. The tests run on net9, which must not hide use of APIs absent from the portable target. Add package/local modes to the console harness or a separate package executable referencing the same portable assembly.

Retain the current host suite:

```sh
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev run -- cargo fmt --manifest-path server/Cargo.toml --all -- --check
scripts/dev run -- cargo clippy --manifest-path server/Cargo.toml --workspace --all-targets -- -D warnings
```

Add proposed `scripts/verify-standalone.py` to generate/export fixtures, deep-verify packages, execute portable local-mode tests and record reports in `RERUN_XR_BUILDS/standalone`. Add `StandaloneReplayVerification.Run` in the existing Unity Editor verification style and reuse checks from Go2/mesh/depth/image runners. Migrate existing Editor tests that call `p.Session.SendAsync(...)` to typed commands rather than keeping JSON coupling forever.

A proposed focused runner should accept `--package`, `--source`, `--profile`, `--seed`, `--report` and `--mode portable|unity|device`; do not invent a CLI flag in documentation without implementing it. Scripts distinguish commands that exist today from these future entry points. Maintain `hardware_verified` truthfully in every report.

### 13.3 Resource and performance evidence

Export report: source hash/bytes, effective feature/profile, input peak RAM, preparation wall and CPU time, query count, original rows, candidate transitions, emitted transactions/checkpoints, canonical unique blob bytes, transform-induced duplication, package total, worst visible references/slot occupancy and validation targets/results.

Runtime report: first-open and seek-to-present distributions, target/presented cursor lag, main-thread metadata/reconstruction work, actual upload/decode costs, disk reads, page-cache hits, pinned bytes, decoded reservations, managed arrays retained outside blob cache, native textures/GPU resources, and source-switch cleanup.

Initial **provisional** goals: local seek p95 below 500 ms for the selected installed corpus; under 2 ms p95 additional main-thread replay bookkeeping; stable post-warmup memory; render within the selected device refresh budget. These are not measured results or universal promises. Establish source/profile-specific limits in milestone 1, tune in milestone 4, and document any revised target with measurements. Do not hide missing visuals to satisfy performance goals.

## 14. Agent execution rules and completion

An implementing agent should begin with milestone 1, preserve unrelated working changes, follow the existing brief's main-branch/storage requirements and complete each milestone end to end before reporting it complete. This research plan does not authorize silently changing the project's current execution priority; record integration with ongoing Go2 work when implementation is requested.

Treat the component/file map as the intended integration, not permission to build a second isolated viewer. Keep renderer APIs stable unless a documented lifecycle or measured transform change requires a rewrite. Use shared DTOs/fixtures/feature IDs and update protocol/package documentation with their implementations. Keep scope cuts explicit and traceable to the example matrix.

Effort must be re-estimated after milestone 1. No fixed number of weeks is justified before measuring storage expansion and the readiness/lifetime refactor. New visualization types, full recorded-blueprint parity and device performance are independent sources of additional work.

Definition of done: the same signed app opens host sources and installed packages through the common session/presentation path; local mode uses no runtime server/network; required scene/panel state remains synchronized; exact seek/step/plot behavior and bounded memory have evidence; source switches and lifecycle events are reliable; accepted example features are explicit; host regressions and physical-device acceptance are independently recorded.

## 15. External technical sources

These support platform/distribution constraints. Architectural decisions above derive from the linked repository implementation, not claims of an already-working standalone runtime.

- [Unity 6.3 asynchronous continuations](https://docs.unity3d.com/6000.3/Documentation/Manual/async-awaitable-continuations.html): Unity main-thread context, explicit background work and cancellation on exit; informs §3.1/§9.2.
- [Unity 6.3 IL2CPP limitations](https://docs.unity3d.com/6000.3/Documentation/Manual/scripting-restrictions.html): AOT/reflection/serialization preservation. Add explicit DTO references or narrow `link.xml` entries and validate on IL2CPP; passing net9 tests is insufficient.
- [Unity 6.3 persistentDataPath](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Application-persistentDataPath.html): persistent package storage path; pair with Android lifecycle rules.
- [Unity 6.3 DownloadHandlerFile](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Networking.DownloadHandlerFile.html): downloads to disk with low memory overhead; informs installed library design.
- [Android app-specific storage](https://developer.android.com/training/data-storage/app-specific): storage permissions, space and uninstall behavior; downloaded installations are not promised to survive uninstall.
- [RFC 9110, Range and partial responses](https://www.rfc-editor.org/rfc/rfc9110.html#name-range-requests): optional streaming must handle complete responses and validators, not assume every range succeeds.
- [R2 object API](https://developers.cloudflare.com/r2/api/workers/workers-api-reference/): optional range retrieval and ETag metadata; object hosting does not require a compute service during playback.

Timeline acceptance follow-up: the owner-thread session now emits an ordered scene-acceptance receipt after validation. Seek and point presentation gates latch the matching revision, so a later coherent scene can be presented even when two accepted scenes arrive between Unity frames. Command completion and actual presentation remain separate obligations, including presentation arriving before send completion. Timeline gestures preserve pre-gesture play intent; Play/Pause while seeking updates only the final target, and source/view changes or a new target cancel obsolete resume work. Portable regressions cover skipped scenes, wrong timeline/revision, completion ordering, coalesced targets, failed/reset requests and Play during a pending seek. `Builds/standalone/seek-intent-unity-v2` passes the real local pointer route with Play during seek, preserving playing gestures, and Pause during seek; its receipt records the exact Unity source digest. `Builds/standalone/seek-intent-host-unity-v2` passes the same real pointer controls against an owned Rust host and the authentic short Go2 recording. The full portable suite passes, including real WebSocket receipt ordering/owner-context checks. Emulator/device acceptance remains pending.

Local deadline admission follow-up: clock pumping checks the presented epoch's next boundary even before a lookahead job starts. A staged candidate covers only its own indexed interval; a stall spanning further missing epochs freezes the last coherent front and resumes at the ready candidate. Playback preparation preserves a previously detected underrun. Injected-clock active-Go2 checks cover unadmitted lookahead and a multi-boundary stall; all three speed cases pass. `Builds/standalone/local-late-lookahead-unity-v1` also passes the production offline pointer/playback gate.

Typed-control migration follow-up: recording selection, class-rate requests and splat density/degree requests now have portable facade methods. Known class limits (including the native 5 Hz graph cap), minimum rates, available host recording membership, cancellation and optional splat fields are validated before sending. Requests own mutable rate inputs. Local source selection accepts only the currently opened package store; dynamic quality requests reject without changing clocks, revisions, profile or transport state. Unity recording selection, adaptive/manual class rates, recovery rates and splat quality controls use these methods. Local class controls are disabled with a fixed-quality explanation. Other raw compatibility controls and the complete backend event/command migration remain unfinished.

Typed-control evidence: the full portable suite passes real WebSocket validation/serialization/owned-input checks, and the active Go2 package passes rejected-local-operation revision/profile/socket assertions. `Builds/standalone/typed-replay-unity-v2` passes the local fixed-quality UI and timeline controls; `typed-replay-host-unity-v1` passes the same host controls after a real native 9 Hz point-class request is acknowledged in scene state. These are Editor/software receipts, not emulator or hardware acceptance.

Step/timeline interaction follow-up: original-source stepping cancels any queued seek and its pending resume, while changing timelines explicitly requests paused playback at the new range minimum. `Builds/standalone/replay-step-unity-v1` and `replay-step-host-unity-v1` pass the actual local/host pointer route, a step superseding a queued Play/seek, and a playing → timeline switch → paused-minimum transition. Portable lane regressions cover canceled resume ownership and explicit paused intent.


## Development emulator walkthrough (24 October 2026)

Development builds can expose an explicitly labeled **Preloaded development recording / Incomplete export · playback preview** card under **Connect → Open recording** when an existing package is preloaded at `Application.persistentDataPath/DevelopmentRecordings/preloaded/`. This card invokes the normal verified package store and local presentation pipeline with the existing diagnostics opt-in. It does not install the package, change its `complete` flag, bypass integrity validation, or qualify the remaining providers. Release builds omit the entry. The normal installed library continues to reject incomplete exports.

Use the package directory as-is, including `manifest.json`, indexes, query catalogs and blobs. On Android, the development location is `/sdcard/Android/data/com.rerunxr.client/files/DevelopmentRecordings/preloaded/`. The walkthrough must show remote host replay and local replay, actual controller playback/seek inputs, and local progress after stopping the owned walkthrough host. Keep raw capture, observation receipts, package/APK identities and the final 90-second video outside Git under the configured external build root.
