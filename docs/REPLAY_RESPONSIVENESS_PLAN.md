# Replay responsiveness: investigation and implementation plan

Status: historical investigation, 2026-10-23; implementation followed in section 11 and subsequent main-branch changes. The user authorized an isolated rebuild of the existing connection-dialog fix to obtain Android measurements. Preserve the distinction between that fix, measurement, and future optimization.

## 1. Intended outcome and scope

Make the XR viewer approach the normal Rerun viewer's responsiveness for the same source interval: immediate timeline feedback, prompt exact seeks, regular camera/LiDAR presentation, and recorded time progressing at the selected speed. Maintain XR tracking/rendering, bounded memory, source semantics, and reliable source switching.

Cover both host streaming and prepared local replay. Network removal alone does not remove client scheduling, parsing, decoding, GPU upload, or presentation costs. Do not build a second renderer pipeline or replace the local-playback work underway.

This is a performance supplement to [STANDALONE_REPLAY_PLAN.md](STANDALONE_REPLAY_PLAN.md), especially sections 3, 9, and 13. That document includes older baseline descriptions; inspect the actual implementation before acting. Do not silently reduce its feature scope to meet a performance number.

## 2. Evidence and its limits

Evidence directory: `/Volumes/M2_EXT_1/Development/Builds/replay-fluidity-audit-20261023/`.

Relevant artifacts: `summary.json`, `host-probe.json`, `host-probe-extra.json`, `recording-metadata.json`, `client-probe.json`, frozen portable client inputs under `client-probe/lib/`, and `followup-observation/`. Diagnostic sources from the first investigation are preserved there for reproducibility; they are not application implementation.

### Measured host baseline

Original source: `Datasets/m2/go2-ar-nyboesgade-1.rrd`, SHA-256 `af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864`.

Host executable: `Builds/distribution-expanded-next/installs-v2/native/bin/rerun-xr-server`, SHA-256 `768e87ca0614805ba258f53ecadd6be4a475788f489b02926cbc5e5ac0fed506`. Existing host uses a 1024 MiB replay budget, TLS, and the existing indexed page cache.

Each profile below observed about 12 seconds in the active camera interval, at 1x. The emulator was running, but these probes received resources directly on the host without Unity rendering. Zstd was not negotiated in these Python probes; original JPEGs remained encoded. Rates count distinct referenced camera resources and scene metadata, not actual screen presentations.

| Image profile | Scene Hz | Camera resource Hz | Average measured wire Mbps | Seek to available resources, uncached client |
| --- | ---: | ---: | ---: | --- |
| Original 1280x720, 120 Mbps cap | 30.0 | 9.9 | 17.1 | 41–60 ms |
| Original 1280x720, uncapped | 30.1 | 9.9 | 17.3 | 14–20 ms |
| 307,200-pixel budget, producing 739x415 | 6.6 | 6.6 | 10.8 | 174–176 ms |
| 640x360 | 16.9 | 9.8 | 14.2 | 85–98 ms |

Original-resolution reverse seeks with client resources retained took about 12–15 ms. These are warm-source loopback samples, not disk-cold opening, Android rendering, physical Wi-Fi qualification, or statistically stable performance guarantees. Different profile runs also have different cache histories. Uncapping did not materially improve sustained throughput.

The first original camera JPEG was 96,531 bytes. The resized 739x415 JPEG was 112,522 bytes; 640x360 was 89,413 bytes. Current resizing decodes and box-reduces the source and re-encodes at JPEG quality 95 during extraction, while the original encoded image can pass through. Lowering resolution alone is not an adequate optimization in this path.

One rapid transition between probe connections hit shared-memory admission pressure. Subsequent profiles ran with spacing between clients. Keep this failure in the evidence; do not represent every opening as successful or memory admission as solved.

### Portable C# scheduling experiment

Frozen `RerunXRClient.dll` SHA-256: `ba3977156f277cda2fa4ce93a3f73ea24e09c401af113912a28f25135c6fdfcb`.

The compressed C# receive path, without Unity rendering, produced these single-seek observations:

| Owner scheduling | Scene available | All required resource bytes available |
| --- | ---: | ---: |
| Unrestricted async execution | 69 ms | 113 ms |
| Simulated 60 Hz owner-context pump | 82 ms | 415 ms |
| Simulated 30 Hz owner-context pump | 105 ms | 717 ms |

The 60 Hz run still consumed 360 scene messages in roughly 12 seconds. Do not claim the receive path is universally limited to a few scenes per second. The experiment shows seek sensitivity to owner scheduling; it does not measure image decode, GPU upload, or Android/IL2CPP behavior. The simulated owner loop is not an exact Unity PlayerLoop replica. The runs also differ in cache/prefetch behavior, and frame-bound runs returned error messages; trace those codes before making causal claims from them. Its image-observation counter samples current scene references on IMG receipt, so it is not a reliable presented-image FPS metric.

Historical Unity evidence: `Builds/standalone/image-owners-go2-v1/unity.log` reports 118 scene revisions and 118 presented camera changes over 30 seconds, about 3.9 Hz. That run used the image-owner verification path and is not the installed Android APK. The Go2 test permits only 20 scene revisions and 5 camera changes in 30 seconds; passing that threshold does not establish fluidity.

### Recording navigation and emulator limitations

The `log_time` range lasts 21,283.31 seconds, about 5.91 hours. The rail is 474 UI units wide: about 44.9 seconds per unit before projection/controller precision. Camera activity is concentrated in approximately 145 seconds near the beginning. The reference active-playback cursor used in the probes is `1792330155551222000` on `log_time`. Test within a source-active interval; sparse recording gaps must not be classified as dropped frames.

The originally installed APK hash was `1926518f6532ddb88221384142bded77ef859a0215463cc39f4007b6a9619cee`. It connected and rendered, but its connection dialog did not finish closing. `TimelinePointerInput.Submit` gives an interactive connection dialog exclusive input routing even when a ray misses it. Moving the camera past the plane therefore does not establish that timeline input reaches the rail. A follow-up observation confirmed ready/paused state with no fatal error; it did not establish active replay performance.

Isolated rebuild and subsequent Android results belong in section 10. Never turn an input-routing failure into a multi-second seek-latency measurement.

## 3. Current code findings and confidence

| Finding | Evidence / impact | Confidence |
| --- | --- | --- |
| Held rail input repeats unchanged targets | `TimelinePanel.Pointer` calls `SeekFraction` every held frame; `FlushTimeRequest` sends at up to 10 Hz without target deduplication. Explicit server submits invalidate earlier preparation. | Confirmed code behavior; contribution to observed delay requires UI trace. |
| Thumb waits for authoritative time | `TimelinePanel.Refresh` reads `Timeline.Current.t`; there is no separate requested-position marker. A valid click can look ignored while work is pending. | Confirmed. |
| Host seeks clear visible points immediately | `QueueTime` calls `CancelPointPresentation`, resetting epochs before replacement data is ready. The local implementation now explicitly bypasses that host reset. | Confirmed; avoid reintroducing it into local mode. |
| XR load adaptation can sacrifice replay cadence | `AdaptiveBudgetGovernor` reduces active class caps to 80% under sustained pressure, with a 1 Hz minimum and slow recovery. | Confirmed policy; activation in the user's replay is not yet measured. |
| Image upload can make no progress under a time limit | `ImagePanelRenderer.Apply` starts its 1 ms timer before demand-set construction, locking, pruning, and sorting, then checks elapsed time before allocation/upload. Preparatory overhead can consume the allowance. | Plausible starvation mechanism; measure skip reasons and oldest job age. |
| Byte allowances are allocated rather than charged by actual use | Presenter reserves per-family quotas with `Allow` even if that family uploads little or nothing. | Confirmed scheduling behavior; quantify wasted allowance before changing it. |
| Client work depends on owner-context publication | Transport assembles fragments off-thread, but session processing/validation and renderer application have owner-thread work and serial continuations. | Confirmed boundary; frame-pump experiment suggests latency sensitivity. |
| Resizing can add expensive repeated work | `images.rs` preserves encoded pass-through at original resolution, otherwise resizes and encodes at quality 95. | Measured degradation in current Go2 path. |
| Prepared local playback still has avoidable serial work | `AdvanceLocalAsync` prepares the sampled current cursor; preparation calls `BufferAt`; commit seeks/reanchors the clock. `LocalReplayBackend` reconstructs from a checkpoint and serially looks up/reads new resource IDs. Index pages are reread/validated on lookup. | Current in-progress code, not a completed feature regression. |
| Repeated local staging rebuilds front/candidate sets | `SceneApplySystem.Stage` builds a union cache/type lists each call; the ordinary presenter then applies the committed scene. | Current in-progress behavior; profile and consolidate instead of forking. |
| Android image progress falls far below offered cadence | Rebuilt APK: 500 scene revision changes but only 12 completed image uploads in 35.68 app seconds; sampled host camera delivery metadata remained 10 Hz. | Fresh emulator evidence under concurrent host load; exact receive/decode/upload split still unmeasured. |
| Extended streaming can reset the session | Rebuilt APK diagnostics reset scene/image counters and host client registrations changed while the Android app PID remained alive. Host log contains additional `Network writer stopped` entries. | Session resets observed; the precise triggering failure is not established. |

## 4. Integration contract with local replay work

At research time HEAD was `11c53892208c32d71e2cd032d5361b856cf9c310` with substantial uncommitted local-playback work. Re-read the working tree and obtain the active implementation's completion status before editing overlapping files. Preserve all unrelated changes. Do not assume the proposed interface names in the older standalone document already exist.

Actual current boundaries include:

- `RerunXRSession.LocalReplay.cs`: typed seek/play/speed/step/view commands, source/query generations, `PendingLocalFrame`, loaded/presented/asset revisions, and fixed-profile capability checks.
- `Replay/LocalReplayBackend.cs`: prepared-frame leases, cancellation, shared framed-byte admission, and resource loans.
- `Replay/LocalReplayClock.cs`: exact monotonic source clock and explicit buffering/suspension.
- `Replay/WebSocketReplayTransport.cs`: socket lifecycle, framing, and serialized sends. Much host orchestration remains in the facade.
- `WorkspacePresenter.LocalReplay.cs` and `SceneApplySystem.cs`: candidate staging and owner-thread presentation commit.
- `ImageSourceDemands.cs`, point epochs, and resource owners: canonical package headers have entity index zero; consumers come from scene demand, never header ownership.

Required invariants:

1. One active source, one owner-thread state authority, existing renderers. Extend the shared application boundary; do not create separate optimized host/local renderers.
2. Keep source/query/per-view generations distinct. Completion of command transport is not presentation completion. Do not fabricate host acknowledgements or a package WebSocket handshake.
3. All retained front, candidate, parser, decode, native, GPU, and in-flight buffers remain admitted and charged. Bounded read workers and immutable identity/integrity checks remain in force.
4. Exact signed i64 source clocks and u64 IDs, clears, source stepping, original provenance, transforms, shared textures, calibration and depth/color pairing survive all optimizations.
5. Local quality remains baked. Do not send host budget requests or invent runtime RRD re-extraction in local mode. Changing exported quality may require a new package/profile and identity.
6. Prefer retaining a complete front scene while an admitted replacement stages. Where overlap cannot fit, use the standalone plan's explicit content-only loading fallback; keep controls/tracking alive. Do not wait forever for impossible overlap or unsubscribe by hiding the entire workspace.
7. Local forward playback freezes only on a real underrun and on suspension, not as the normal cost of every preparation. Host authority remains host authority; client buffering must not send false host time.

## 5. Ordered implementation work

### A. Establish a trustworthy runtime baseline

- Build and identify a frozen APK containing existing connection fix `11c5389`; verify successful closure, reconnect, cancellation, stale hello, and input-release behavior. Keep the existing APK for rollback. Run the app against the same frozen host and source used above.
- Add bounded, opt-in observations at existing facade/staging/renderer boundaries. Use monotonic timings and ring buffers/histograms, not per-frame unbounded logs. Never record credentials.
- For each seek capture input arrival, target acceptance, dispatch, first scene/candidate, last required asset, decode start/end, upload start/end, commit, and first rendered frame. Include source/query/presented identities, target cursor, status, and timeout/failure.
- For playback capture actual displayed camera blob/sample IDs and point presentation epochs, their source timestamps, intervals, presented source-time advance, outstanding demand age, decoder/IO queue age, upload bytes/time/skipped-work reason, GC/allocation and frame CPU/GPU timing. A scene message or decoded image alone is not a presentation.
- Record source rate, requested cap, acknowledged/prepared cap, measured presentation rate, and reasons for every governor change. Separate emulator measurements from physical headset acceptance.
- Validate existing one-second Android diagnostics for coarse state only; obtain sub-frame seek metrics through a bounded trace rather than inferring 100 ms events from those snapshots.
- The host status registry also throttles scene publication to once per 500 ms. Its `scene_revision` is a status-publication counter, not the WebSocket scene rate; do not compare it numerically with the client's scene revision. The rates endpoint reports sampled scene metadata/declared rates, not measured rendered cadence.

Exit: one reproducible active Go2 interval, reference desktop Rerun comparison if available, and a timing breakdown that assigns time to stages without conflating metadata, decoded resources, and displayed content.

### B. Make input responsive and eliminate redundant seeks

Touch `TimelinePanel`, `TimelinePointerInput`, presenter seek dispatch, and typed facade commands.

- Introduce separate requested, authoritative, and presented cursor state. Update requested position immediately on the owner thread; visually distinguish pending requested position from the delivered/presented position. Display buffering/failure without pretending the target is rendered.
- Deduplicate target requests by source generation, timeline, exact target, command mode, and relevant view/query identity. A held stationary click must issue one logical seek. A changed source/view invalidates deduplication appropriately.
- Coalesce drag previews into a bounded latest-target slot. Keep at most one active preparation and one replaceable desired target per relevant query lane. Do not append a FIFO of obsolete seeks or continually restart unchanged decode/upload work.
- Final release dispatches the final exact target promptly and is never lost behind preview throttling. A click has immediate feedback and should not inherit an unnecessary 100 ms preview delay. Define whether previews may present an intermediate coherent scene while dragging; final release must resolve exactly.
- Invalid targets fail transactionally and restore a truthful requested-state indicator. Maintain pause/play intent and robot/writeback stop safety; do not remove existing source-change safety actions as a latency shortcut.
- Add shared timeline zoom/pan and an explicit fit-to-activity action. Preserve full-range access, density display, original timestamps and source stepping. Never silently skip recorded gaps, choose a different timeline, or snap arbitrary clicks to sampled timestamps.

Exit: real pointer click/hold/drag/release tests demonstrate immediate feedback, no repeated stationary seeks, no request backlog, and exact final selection in both modes.

### C. Finish the shared presentation coordinator

Build on `SceneApplySystem` and the local prepared/presented contract. Reconcile its current supported-provider subset with the standalone scope; a local Go2 slice does not prove every provider is ready.

- Assemble and validate candidate dependency closure once per candidate/asset change, rather than rebuilding all sets, typed views, layouts and status strings on every upload attempt.
- Separate visible front resources from staged candidate resources. Retain old leases until their renderer/GPU reads retire. Explicit seeks commit a coherent target including required attachments, image overlays, poses, textures, RGB-D, plots, instances and media targets.
- Preserve useful per-source completion during ordinary host playback; one slow panel must not unnecessarily stall unrelated host content. Report per-source age and buffering. Local coherent playback must not label stale camera pixels as the current exact candidate.
- Reuse already-uploaded content-addressed resources across unchanged revisions and view consumers. Avoid resetting image pending/completed state merely because a clock fact changed. Ensure shared images/mesh textures cannot become false camera sources.
- When a new target replaces a candidate, cancel obsolete demand and release its loans; immutable bytes may survive only if still demanded and admitted. Never discard a complete old scene before the replacement is admitted solely to simplify bookkeeping.

Exit: repeated A→B→A seeks, clears, shared textures, visibility changes and host→local→host transitions remain correct; failed candidates preserve a usable front scene or explicit loading fallback.

### D. Remove avoidable receive and main-thread costs

- Keep socket reads, segmentation, bounded decompression and eligible immutable parsing off the presentation context. Publish through a bounded owner inbox with both event/byte and elapsed-work limits. Preserve wire ordering where it carries semantics.
- Coalesce replaceable scene/time facts only after validating dependency/control boundaries. Do not coalesce protocol negotiation, source resets, errors, transfer cancellation, query completion or ordered video packets as if they were ordinary snapshots.
- Ensure demand requests and completed resources progress while many scene/control messages arrive. Priority should prevent old scene/status traffic from starving camera/LiDAR or an explicit seek. Preserve existing lookahead, transfer-fence and disposal regressions.
- Trace disconnect/recovery reasons, writer deadlines, queue occupancy and last successful read/write. Test an explicit pause/seek while the client is several seconds behind. Old queued playing snapshots must not indefinitely hide a newer accepted control, and reconnect must not repeatedly recreate the same backlog. Keep terminal/source events ordered and preserve accurate authority; do not just discard arbitrary messages to make the cursor look current.
- Cache validated typed resource descriptors by source/content identity and parser version where safe. Avoid repeated large validation walks, material/layout resets and LINQ allocations on every frame. Keep scene-dependent validation on the correct candidate; a validated raw blob does not prove new dependency semantics.
- Inspect the small-message path: host explicitly sets TCP_NODELAY; `PinnedWebSocket` currently constructs `TcpClient` without explicit `NoDelay`. Measure request timestamps and delayed-ACK behavior on Android before treating this as a fix. Preserve pinned TLS and transport security.
- Keep one bounded worker/queue design unless measurements justify changing concurrency. Adding threads or unbounded prefetch is not a substitute for reducing owner-thread work.

Exit: seek latency shrinks in actual Unity/Android traces without owner-thread stalls, unbounded allocations, stale publication, or new transport failures.

### E. Make decoding and GPU staging progress predictably

- Split demand bookkeeping, validation, decode and upload timing. Determine whether the 1 ms image timer expires before any actual upload. Record oldest pending age and no-progress frames.
- Make immutable dependency plans incremental. Charge actual family upload bytes, returning unused quota to the shared scheduler rather than reserving every maximum unconditionally. Bound scheduling overhead as well as upload work.
- Guarantee a bounded, admitted unit can eventually progress; do not simply raise the time budget or allow arbitrary overshoot. Handle a single indivisible upload larger than the ordinary allowance with explicit admission/error behavior. Keep manipulation allowances and XR frame protection.
- Keep an in-progress useful camera decode/upload long enough to finish, while replacing obsolete waiting work with the newest useful candidate. Apply fairness across sources/views and required geometry dependencies. Avoid both FIFO latency growth and latest-frame cancellation starvation.
- Reuse staging textures and validated resources, and measure ANGLE/Vulkan copy/fence behavior. Treat native video separately from JPEG image streams; preserve decoder random-access dependencies and depth/color association.

Exit: stable presentation cadence and bounded data age under normal playback, manipulation, and multiple views; no stuck loading when required assets are valid.

### F. Complete efficient local scheduling and package access

This completes requirements already present in standalone section 9.4; do not implement a competing local backend.

- Schedule from actual prepared transition boundaries. Between transitions, advance only display-clock state; do not reconstruct an identical checkpoint/state for every Unity Update or every unchanged arbitrary cursor.
- Maintain a ready next candidate within the existing bounded front/candidate admission. Prepare ahead while the current clock runs. Commit when due; enter buffering only when a required candidate misses its deadline. On underrun reanchor/freeze exactly as specified, then resume without adding preparation duration to every normal tick.
- Verify source-time progress against monotonic elapsed time at 0.5x/1x/2x. A system that presents many revisions while replaying 60 seconds of source over several wall-clock minutes is failing.
- Use bounded incremental forward reconstruction, with checkpoint binary search as the random/reverse-seek fallback. Cache validated index pages and decoded index records by package identity. Current per-ID asset lookup rereads and scans a whole index page; batch IDs by page and reuse the parsed result.
- Use the existing two admitted file workers for independent demand where useful; avoid serial lookup/read/hash round trips for every new resource. Coalesce adjacent reads only within declared ranges and scratch/admission bounds. Preserve per-blob integrity checks.
- Avoid opening a pack file for every tiny read if measured significant; consider an admitted handle cache within the specification's eight-handle bound. No source-path/symlink or length-validation bypass.
- Reuse staged resources at commit; avoid immediately repeating full application after staging. Keep borrowed CPU arrays and GPU fence lifetimes accounted after old frame retirement.

Exit: local active playback tracks wall time without artificial per-frame buffering; sparse intervals perform little or no preparation work; warm seeks reuse index/resource work; cancellation and memory pressure remain correct.

### G. Choose quality and adaptation from measured presentation cost

- Retain original encoded pass-through when it is cheaper and sufficient. For 360p/480p-style previews, precompute during package preparation, or cache deterministic host variants by original content ID plus complete resize/codec/quality policy. Bound that cache and count memory. Do not recompress a previously recompressed image repeatedly.
- Evaluate JPEG quality with actual encoded sizes and image readability. Preserve aspect ratio, provenance, camera intrinsics/image-from-pixel mappings, overlays, source inspection and registered RGB-D. Scalar/depth/segmentation data remain lossless under existing semantics; do not apply photo quality reductions indiscriminately.
- Track input sensor rate versus package/prepared/requested cap versus actual presentation. Current default points/images caps are 10 Hz. Raising a cap cannot invent source samples; increasing them is a separate measured policy change after existing 10 Hz is delivered reliably.
- Diagnose the governor before retuning it. Distinguish draw/GPU pressure, CPU scheduling, bandwidth, and decode/upload backlog. Class-rate cuts cannot fix all rendering costs, and repeatedly reducing rates can hide the symptom while leaving old data visible.
- Preserve hysteresis and report recovery. In local mode retain fixed data quality; runtime presentation scheduling may adapt within that profile but must disclose skipped transitions/buffering and never imply re-extraction succeeded.

Exit: a quality/cadence tradeoff table with real displayed FPS, data age, decode/upload time and memory. Select defaults from this evidence, not resolution alone.

## 6. Acceptance targets and reporting

These are proposed engineering targets, not measured promises. Establish a named device/profile and baseline in A; record any justified changes to targets. Keep emulator and physical-device results separate.

| Behavior | Initial target |
| --- | --- |
| Pointer acknowledgement/requested thumb | Next rendered frame; p95 under 50 ms |
| Stationary held rail | One logical seek until target/context changes |
| Warm explicit seek, typical admitted Go2/RGB-D target | Physical headset p95 <=250 ms host / <=150 ms local; provisional emulator goal <=500 ms. Report full input-to-visible-target distribution. |
| Sustained active playback at a 10 Hz prepared/requested cap | At least 90% of eligible distinct source transitions presented; p95 presentation gap <=200 ms, no unexplained >500 ms freezes |
| Visible source age at 10 Hz | p95 <=250 ms in the defined normal workload; count buffering separately and report its duration |
| Playback clock | 60 source seconds at 1x take approximately 60 wall seconds when not buffering; wall time includes and separately reports all buffering. Test 0.5x/2x as well. |
| XR rendering | Preserve the named display's frame budget; report CPU/GPU p50/p95/p99, missed frames, and thermal state. Do not sacrifice tracking to meet replay cadence. |
| Bounds/lifecycle | No growth beyond declared framed/decoded/native/GPU/read/queue bounds; no stale scene commit, false readiness, or source leak |

For exact seek tests wait for the requested generation/cursor and first visible complete presentation, not `SendAsync`, `SceneRevision`, raw blob arrival, an arbitrary sleep, or a diagnostic file's `ready` flag alone.

Use two cadence workloads: a sustainable source/profile that must present every eligible transition, and an overload workload where bounded skipping/buffering is allowed and explicitly measured. Count eligible transitions after clears/rate sampling; static resources and sparse gaps are not missing frames. At 2x, account for twice the wall-time delivery requirement.

## 7. Verification matrix and delivery order

1. Connection fix in a frozen APK, cold launch and reconnect; real pointer reaches timeline. Preserve rollback build.
2. Click, stationary hold, small drag, fast drag, final release, reverse seek, repeated A→B→A, source step, timeline switch, invalid target and sparse gap. Test pointer/controller/hand paths where supported.
3. Active Go2 camera/LiDAR/costmap/poses/plots at 0.5x/1x/2x, authentic RGB-D, shared image/mesh textures, and native video plus fallback. Compare original and prepared local equivalents with identical documented quality.
4. Manipulation, hide/reopen, view membership and independent plot queries; cancellation during disk read, decode, upload and presentation; source switching while work is pending.
5. Adversarial slow worker, decode longer than one scene tick, many tiny entities, unavailable/malformed resource, oversized candidate, overlap admission failure, empty intervals, large checkpoint chain, repeated package open, suspension/resume and source disposal.
6. First run 60-second focused cadence/seek captures; after fixes pass, run the existing 30-minute device acceptance with memory/thermal/backlog evidence. Long soaks do not replace precise latency tests.

Extend existing portable owner-hop/transport-fence/lookahead tests, package checks, point epoch tests, and Unity Go2/RGB-D verification. Add independent behavioral assertions for duplicate input, no-progress starvation, clock speed, bounded latest-target queues and actual presentation events. Replace the permissive Go2 fluidity threshold for a new performance gate without erasing historical test evidence.

Land work in reviewable stages: A baseline/instrumentation; B input; C–E shared scheduling/presentation; F local read/clock efficiency; G measured quality/adaptation; then full dual-mode acceptance. Rebase these steps on the local agent's actual result. Keep performance changes separate from unrelated archetype support and package-library UI.

## 8. Definition of done for the later implementation agent

- Report before/after input-to-presentation distributions, per-source presentation cadence/data age, source-time speed, frame time and all memory categories for both backends.
- Explain the measured primary bottleneck and the contribution of each fix. Distinguish observed device behavior, simulator results, source inspection and remaining hypotheses.
- Include source/package/profile/APK/host identities, active source interval, device/OS/refresh rate, build type, transport settings, warm/cold cache state and exact commands in evidence.
- Preserve semantic/differential regressions and existing resource/security/lifecycle guarantees. Explicitly list any feature/profile that cannot meet the target and its reason.
- Update this plan with completed steps and remaining work, without labeling a low-rate visual smoke pass as Rerun-like performance.

## 9. Investigation-only constraints

The investigation writes this Markdown plan and saves diagnostic/build evidence. It does not implement the responsiveness work above. The isolated APK is authorized only to include the existing dialog fix and established emulator baseline; do not slip optimization experiments or unfinished local replay into that comparison build. The active local-playback checkout and its build outputs must remain untouched by the rebuild.

## 10. Isolated Android rebuild and runtime follow-up

Build evidence: `/Volumes/M2_EXT_1/Development/Builds/replay-fluidity-build-20261023/`.

The independent project used commit `11c5389` plus the frozen pre-local-replay emulator baseline from `Builds/standalone/baseline/working-files/clients`. `source-manifest.json` records exact inputs. Unity output, Bee cache and GI cache were isolated. No unfinished local replay or responsiveness optimization was added to the comparison APK.

Tested APK: `apk/audio/rerun-xr-replay.apk`, SHA-256 `990112fcb7275e8a60f39566ecd091c8e7e088ad01f4b008f1a8e9f93a6c3df5`.

### Build and UI results

- Unity Android build succeeded. The existing connection lifecycle regression passed against the frozen source, including supersession, cancellation, synchronous hello and production wizard closure.
- The package guard chain passed, including signing/ARM64 decoder call sites, connectivity and retained rendering/audio assets. Guards inspected the isolated project's own IL2CPP output, not the active checkout's output.
- Installed the APK in PICO 6.1 emulator `RerunXR` (4 GiB RAM, 4 guest cores, ANGLE). The actual dialog disappeared after verified host connection. Real desktop/controller pointer input reached timeline route kind 1. Play and speed controls worked; speed was set to 1x for the playback capture.
- A subsequent explicit cold activity launch and verified deep-link delivery also connected without the blocker. From that fresh paused session, a held rail selection changed `log_time` from `1792330119422336000` to `1792334850222208005` and reached `loading=false`, with camera/map content visible. This establishes working UI routing/seek behavior, not a sub-frame latency percentile.
- One automated force-stop/deep-link relaunch attempt left no app process. Its failed observer result is preserved in `emulator-cold-seek/verification.json`; the explicit activity launch/deep-link retry succeeded. Do not claim unconditional cold-launch reliability. Stale diagnostic files can survive a stopped process: always check PID and observation freshness before interpreting state.
- A separate short 0.15-second click probe did not change the timestamp within its approximately four-second capture. Do not treat that as a measured backend seek: input-edge delivery/hit handling needs instrumentation. The successful rail selection used a longer hold, which also exercises the duplicate-seek issue. Preserve unsuccessful/inconclusive input attempts rather than calling all interactions passed.

### Actual Android playback observations

`emulator-playback/observations.jsonl` and `runtime-summary.json` describe the initial 1x playback window:

| Counter | Observation |
| --- | --- |
| App observation span | 35.676 seconds |
| Game frames | 1,475, averaging 41.34 FPS |
| Scene revision changes | 500 |
| Completed image uploads | 12, approximately 0.34 per second |
| Source cursor progress | 29.868 source seconds |
| Sampled host camera declared delivery rate | 10 Hz throughout the synchronized follow-up samples |
| Host sampled camera time ahead of app cursor | Approximately 3.77–7.10 seconds in coarse observations |

Completed uploads include all image resources; **0.34 uploads/s is not a direct camera presentation FPS measurement**. Android state updates once per second and the host rates endpoint is sampled/throttled, so the lag range is approximate. The result nevertheless reproduces very poor image progress while scene metadata continues advancing. Governor rate reduction was not observed in the sampled host camera metadata; it cannot explain this particular capture's 10 Hz offered versus much lower completed-image rate.

The same metadata reports camera source rate about 13.94 Hz, global-map source rate about 1.56 Hz, and LiDAR about 0.96 Hz. These source-rate estimates must not be confused with measured presentation rates or used to invent missing source geometry. Check actual source sample transitions against Rerun when setting per-source cadence targets; camera and geometry have different eligible rates.

Longer playback and control attempts showed session resets without a process restart, scene/image counter resets, and changing authenticated host client registrations. `click-seek.json` includes such a reset; it is not a clean isolated seek benchmark. `runtime.log` contains Vulkan warnings about missing `_Lines`, `_Mesh`, and `_Poses` buffers and skipped draws. Track those warnings in presentation-readiness regressions; their causal contribution to low cadence is unproven. No fatal Android exception was observed in the captured playback logs.

The local-playback agent's Unity/Rust work continued on this 8 GiB machine; it was not stopped or edited. `host-resource-observation.txt` records a load sample. Treat these numbers as emulator-under-concurrent-load evidence, not physical headset qualification or a controlled idle-host benchmark. The plan requires a later stage trace and a controlled device comparison to assign the delay precisely.

### Direct host route follow-up

A later check found `adb reverse --list` empty. A lost reverse mapping can independently break the emulator connection; do not attribute the earlier reconnects to replay backpressure without a trace. Reconnected the same installed APK using the emulator's direct host alias `10.0.2.2:19880`, preserving verified certificate/server/source credentials. No transport code or security settings changed. `direct-route-idle/` passed a 15-second paused observation; `direct-route-half-speed/` then passed a 40-second playing observation without readiness failures, PID changes or counter resets. `direct-half-desktop.png` confirms the actual UI was playing at 0.5x.

Across 40.427 seconds of app time, the half-speed capture advanced 1,695 game frames (41.93 FPS), 743 scene revisions and 26 completed image uploads (0.64/s); the cursor advanced 18.217 source seconds. Seven entities initially grew to twelve, so this includes initial resource population. These upload counters still cover all images, not camera presentation FPS. The load snapshot `direct-route-host-load.txt` showed no Unity/Rust compiler among the leading processes; emulator and host remained substantial CPU consumers. This is not a controlled same-interval speed/route A/B benchmark, but it reproduces poor image progress at lower playback speed with a stable direct connection and without the earlier competing build load. Removing the reverse-route failure does not resolve the image throughput problem. Do not infer the exact decode/upload bottleneck from these aggregate counters.

Phase A must also preserve the original transport writer failure. In `server/crates/rerun-xr-server/src/network/transport.rs`, the writer stores its error in `Shared.error`, but the inspected module never reads it: `recv()` can return `None`, and send/ack paths report only `Network writer stopped`. Sink-send timeouts can produce `Network peer stalled`, but the existing evidence does not establish that this was the actual failure. Propagate a safely redacted original cause into diagnostics alongside queue occupancy/age and connection generation. Do not begin by increasing deadlines or retries. In emulator acceptance, record the route and mapping state, gate on a live PID and fresh connected state, and distinguish infrastructure disconnects from client backlog.

Further read-only testing with the current once-per-second diagnostics cannot reliably separate receive/owner queue delay, decode cancellation/starvation, upload-budget starvation and actual presentation. Implement the phase A trace before repeating long runs or choosing a resolution reduction. The isolated build environment remains deleted; this follow-up reused the retained APK and existing emulator.

### Requested cleanup completed

After validating dialog closure and real timeline input in the emulator, checked for open files and removed the isolated `source/` Unity project clone, `bee-cache/`, and `gi-cache/`. No additional project/environment remains there. `cleanup.json` records measured recovery of 8,592,908,288 bytes (8.00 GiB), leaving 111,038,971,904 bytes (103.4 GiB) free at cleanup time. The APK, source manifest, regression/package reports and runtime evidence are retained. The active local-playback checkout, its caches and artifacts were not cleaned or reset.

## 11. Parallel implementation (October 23)

Implementation branch: `perf/replay-responsiveness`, based on local replay core `d74f775`, library/install commit `30c7ff2`, and normalized-component foundation `85e193d`. The active local agent's checkout is separate and was not reset or edited. Its later plot/export work will be integrated by that agent after this branch is pushed.

### Implemented behavior

- Development-only opt-in stage observations use an 8,192-event ring, exact numeric/string identities, a monotonic clock and overwrite counts. An explicit `replay-trace-request` file exports a bounded trace; normal production tracing remains disabled. The Android latest-state report includes requested/presented cursors, upload/decode state and local cache diagnostics. `scripts/capture-replay-trace.py` rejects stale frames, PID changes and scene-counter resets; `scripts/summarize-replay-trace.py` restricts metrics to observation frames and reports receive/decompression/decode/presentation proxies separately.
- Timeline requests use one active lane and one replaceable target. A stationary hold does not resend its target. Click feedback is immediate, previews are limited to 10 Hz, and final release bypasses that limit. Command completion does not release a preview before presentation; final targets can supersede obsolete staging. Host drag supersession does not cancel an in-progress socket write. Context changes, failures and source shutdown reset the lane. Picking remains blocked while a seek is pending.
- Separate requested, authoritative and presented markers retain truthful pending feedback. Zoom, pan, full-range and fit-to-recorded-activity controls change only the visible range; original timestamps, gaps and strict source stepping remain accessible. Density geometry is clipped to the viewport.
- Immutable transport decompression now completes inside the bounded background transport read, removing an extra owner-context return per compressed resource. Typed publication/scene validation stays ordered on the owner, and the existing one-successor/burst limits remain. Transport tests still require cancellation/disposal to prevent late publication; the decode-disposal fixture now gates the background codec at its new boundary.
- Complete image fronts survive paused-target staging and play/pause changes. Pending/presented image dependencies are registered with the session instead of being renderer-only demands. Host point fronts remain retained while waiting for exact seek replacement; explicit source reset/hide still releases them. Ordinary host content can progress per source; this is not a claim that every retained provider has gained a new global atomic host commit.
- Image bookkeeping is outside the upload timer. An admitted row/chunk can make bounded progress after setup consumes the time slice; an over-time first chunk is capped at 64 KiB or one row. Zero bytes still forbids texture allocation/upload. Impossible decode admission reports failure. The renderer reserves 4 MiB of its existing 16 MiB staging limit for pooled upload textures, including textures awaiting Unity's deferred destruction; decoder output uses the remaining allowance. Geometry/instance families return unused upload quota by charging actual work.
- Local replay prepares the next actual checkpoint/transition in one admitted lookahead slot. Clock-only ticks in sparse intervals do not reconstruct scenes. Ready candidates wait for their deadline without normal buffering/reanchoring; genuinely missed staging deadlines freeze at the coherent front and resume when ready. Candidate and presented revisions are distinct in renderer updates. Play/pause UI follows local playback intent even while buffering.
- Local staging caches its front/candidate dependency/type plan under explicit resource loans and releases it on supersession/commit/disposal. Validated asset/state index caches are bounded and scoped to an immutable reader. Cache identities include index kind and directory bounds, preventing cached-page aliasing from bypassing validation. Forward reconstruction retains one detached validated state (up to 16 MiB encoded), preserving cumulative checkpoint-chain count/byte limits, cancellation and independent caller mutation. Reverse/random seeks retain the checkpoint fallback. Cache bytes are observable.

No wire/package schema, image-quality default, class-rate default, TLS pinning or source semantics were changed. Further owner-thread parsing/coalescing and resolution changes should follow the new stage trace, rather than weakening ordering or choosing image dimensions speculatively.

### Verification and evidence

Evidence root: `/Volumes/M2_EXT_1/Development/Builds/replay-responsiveness-20261023/`.

- `go2-active/`: authentic five-second active Go2 interval, 160 prepared transitions, independently compared against 2,313 original-source targets. Manifest identity `28c3f41f0c259e80ac80f03bfe0c1c282d420a8e35a6e1b349c62f69ec764665`. It remains explicitly an incomplete development export; source-provider completeness is the other agent's scope.
- `portable-results.json`: isolated full portable suite passed; active-package checks exercised all three 0.5x/1x/2x lookahead cases, exact seek/reverse behavior, deadline underrun/resumption and resource bounds. The incremental reader reduced the active-package verification/check run to approximately four seconds on this machine. Runtime counters are not physical display qualification.
- `unity-results.json`, `editor-input-final/verification.json`: actual Unity pointer-router tests passed immediate requested feedback, stationary hold deduplication, exact click/final release, bounded dispatch and viewport navigation without seeking.
- `editor-images-final/corrective-unity.json`: actual native decoder/GPU tests passed zero-byte admission, progress after an exhausted time slice, malformed images, maximum-image upload bounds, coverage and five native-resource teardown cycles. Existing fixtures were brought up to current source-resolution/calibrated-plane conventions; pooled scratch and decoded output are asserted separately without hiding their total budget.
- A baseline trace reproduced multi-second camera presentation gaps, while decoded images usually reached the renderer within roughly 25–160 ms. This supports prioritizing earlier receive/demand scheduling rather than blindly lowering resolution. The baseline was under emulator/host load and is not a controlled physical-device result.
- The full portable suite initially hit a short socket-recovery deadline under heavy emulator/Unity load; an idle rerun passed. The emulator was temporarily paused for isolated checks and must be resumed for APK acceptance.
- The owned Rust transport file compiled successfully. The initial `network::transport` test filter selected zero tests, so this is compilation evidence, not a successful behavioral transport test. Final integration must run the existing network/product/compression tests and full Rust suite.

The local-playback agent explicitly accepted final integration ownership after this branch is finished/pushed: merge on main, resolve conflicts, run Rust/portable/Unity checks and both prepared-local and Rust-server-connected emulator acceptance, then fix/commit/push on main. Physical-headset cadence, GPU frame timing and thermal acceptance remain separate device gates. Preserve the retained rollback APK and evidence, and clean only this task's unused generated intermediates after validation.
