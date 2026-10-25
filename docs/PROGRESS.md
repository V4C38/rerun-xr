# Development progress

Local development is authorized. No verified PICO headset or DimOS robot session is connected. Device performance, passthrough, stereo correctness and robot integration remain unverified. The current execution contract and full product roadmap are in [IMPLEMENTATION_BRIEF.md](IMPLEMENTATION_BRIEF.md).

## Overall plan status

**Current delivery: movable XR panels, bundled offline examples, application navigation and replay.** Expanded native distribution qualification and the contiguous 24-hour software soak remain separate qualification work. Standalone source importing and source-bound goal feedback pass their complete software feature gates. Preserve accepted replay, renderer, control and lifecycle regressions while qualifying final artifacts on main. Local playback throughput remains unfinished; the emulator measurement below is not real-time acceptance.
Go2 G1–G6 software acceptance remains
recorded in [the feature table](M2_CHECKLIST.md#active-go2-feature-queue).

The remaining M2 catalogue is active, with Go2 retained as an integrated regression
target. No complete M0–M7 exit gate has passed because software and physical-device
gates are tracked separately.

| Milestone | Current state | Main remaining work |
| --- | --- | --- |
| M0 — Spikes | Local/remote read paths, SDK0.32 direct/proxy, standalone0.39 proxy and actual DimOS dispatcher verified | Physical DimOS runtime and S2–S6 device measurements |
| M1 — Walking skeleton | Local replay and production connection wizard software verified | Physical input refinement and Go2 headset demo |
| M2 — Robotics data/layout | Go2, RGB-D, video, grids/voxels, geometry/poses, images and recorded layouts software verified; authentic ROS source/Unity gates pass | Authentic finite-lifetime/DELETEALL evidence and hardware gates |
| M3 — Presentation | Software accepted: shared panels, density, linked selection, map base and lifecycle; authentic Go2 integration and signed Android package pass | Physical-device tuning, stereo, refresh, ergonomics and thermal review |
| M4 — Live/temporal/scale | Live source/serve, bounded replay/prefetch, retained transforms, partial class delivery, fixed GPU ring, source GC and trusted-host client recovery verified; contiguous local 30-minute soak passes | Real-time local playback throughput, 24-hour software soak, sustained Unity/device stress and hardware acceptance |
| M5 — Remaining views | Static/4D volumes, tensor slices, Gaussian splats, graph/dataframe views, state timelines, bar charts, geographic maps, text/Markdown, CJK/emoji and Audio software verified | Hardware gates; pinned unsupported selector operations remain named diagnostics |
| M6 — Write-back/sync | Picking, inspector/rates, DimOS controls, source-bound goal feedback and desktop/XR clock groups software accepted | Physical navigation, calibration, tap latency and synchronized-headset demo |
| M7 — Release | TLS/PIN/QR/discovery software accepted; production Unity and signed Android package pass | Distribution qualification, live/performance work, hardware connectivity and store submission |

M3 software is accepted; remaining software work continues through M4–M7 while
the named M2 evidence gaps stay open. Earlier M0/M1 and M3 hardware gates stay open. No calendar ETA or total completion percentage is
established here.

The sections below are historical implementation/verification notes. Older uses of
“checkpoint” describe partial work and do not define future checkpoint boundaries.
The Go2-first execution contract in the brief takes precedence over their sequencing.

## Replay memory, preparation and authentic ROS follow-up (October 25)

This follow-up supersedes the earlier server-admission failure and APK delivery
status below. Evidence is indexed under `Builds/replay-ros-final-20261025`.

The native host shares immutable payload allocations across retained scenes and
outbound writers, with the reservation following the last owner. Conversion
scratch borrows the already admitted conversion arena. Connections retain bounded
delivery workspace instead of probing and charging it again for every writer.
Temporary outbound pressure waits on actual lease retirement or a newer request.
Impossible admission remains explicit, and source data/quality budgets are unchanged.
The production `network_budget` path, including NSEG text/resource transfers and
zstd negotiation, passes an independent delivery run beyond the 30-second Go2
source point at the original 768 MiB limit. Peak **charged** memory is 779,290,449
bytes (743.19 MiB), below 805,306,368 bytes. It receives 357 complete binary frames;
this is admission/resource-delivery evidence, not GPU presentation qualification.
Optional speculation can still defer under pressure.

Local reconstruction now materializes detached typed scenes from validated
immutable templates instead of serializing/deserializing complete scenes again.
Arrays, parameters, attachments and query anchors remain detached, exact and
contextually validated. The bounded background worker also owns cached preparation;
synchronously completed reads cannot leave reconstruction on the presentation
thread. Pause now stops the monotonic clock during an overdue boundary even when
no replacement candidate has been published. A regression exercises that exact
case, alongside forward/reverse seeks, six rates, suspension, end/restart and
resource pressure. Shared cached payload validation and original row identities
remain intact.

**Playback timing remains unqualified at the user's request.** The emulator
renders roughly 26 submitted frames/sec in the foreground but can fall to about
2 in the background. Interrupted/unmatched captures cannot establish a fluidity
gain. The 30-second/90%-camera/<5%-buffering targets therefore remain open.
The development probe now observes after renderer LateUpdate, resolves actual
camera epochs by immutable resource identity, and keeps correctness separate from
performance acceptance. Query-grid anchors are not treated as original camera
sample timestamps. A larger image-upload-batch experiment passed exact GPU pixel
and memory checks but is deferred; the final code retains the established 1 MiB
chunk limit, 4 MiB scratch pool and 16 MiB combined image staging budget.

The full native workspace passes 721 tests (24 explicitly ignored), strict Clippy
and formatting. The managed suite, prepared Go2 checks and 46 Python checks pass.
Authentic ROS scan/marker public-wire regressions pass 7 scan and 15 marker seek
cases. Read-only inventory of 65,827 original markers found no positive lifetime
or DELETEALL. The strict evidence gate requires checksum-bound real-world publisher
provenance and independently testable expiry/DELETEALL boundaries; coincident
actions cannot hide a broken operation. Missing authentic input remains an M2
blocker. No simulated recording substitutes for that evidence. See
[the corpus follow-up](recordings/README.md#ros-lifecycle-evidence-follow-up-october-25).

The final installed APK passes all four cold-open sources in one process: moving
Go2, animated URDF, ARKit RGB-D/mesh, and MRI volume/tensor. Exact seeks,
Go2 end/restart and return Home pass. The installed APK hash matches the artifact;
the original emulator recording cache and pre-existing backups are restored.
The final local → host → local check reaches local rendering and the pinned exact
host seek, then fails during background streaming with `Network peer stalled`;
host-to-local is not reached. The long Android host run also loses that connection
at roughly 2 FPS. Those failed receipts remain preserved, and the production
Android streaming/transition gate stays open despite the passed independent native
admission test. Normal Home is verified afterward, with no presentation error.

The signed final APK is
`Builds/replay-ros-final-20261025/android-final-v3/audio/rerun-xr-replay.apk`
(181,667,888 bytes, SHA-256
`75966ffd7903059127d3962ddb295755e5f73a1be13720cd7de56f518f0be165`).
Package/audio guards, all four bundled archive identities, signature and alignment
pass. Compaction preserves all 467 application payloads. The previous validated
APK `Builds/replay-fluidity-20261025/android-final-v6/audio/rerun-xr-replay.apk`
remains available for rollback. HMD testing, video recording and the 24-hour soak
are outside this follow-up.

Task-owned server/emulator processes are stopped after Home verification; the APK
remains installed in the existing AVD. Cleanup removes this task's five Burst debug
folders, installer-test staging, managed client/test `bin`/`obj`, and generated
Python caches after checking processes/open files. Measured filesystem free space
increases by 4,108,288 bytes (3.92 MiB), leaving 64.48 GiB free. APKs, rollback,
source/evidence snapshots, shared Cargo/Unity caches, datasets, SDKs, signing
material and AVD data remain preserved. Exact folders and measurements are in
`Builds/replay-ros-final-20261025/cleanup.json`.

## Replay preparation, speeds and retained panel facing (October 25)

Local playback now keeps one coherent visible front and at most two future
states, including active preparation. It reuses unchanged reconstructed entities,
resource bytes, validated immutable payloads, geometry metadata and renderer
providers within the existing budgets. Full contextual validation still checks
dependencies, clears, transforms and original row identities. Rust partial
conversion shares unchanged scene groups. No recording, prepared profile, image
resolution, geometry or scientific value was rewritten.

Preparation advances toward the monotonic playback clock and coalesces overdue
states. Completed distinct camera candidates remain useful presentations.
Explicit seeks, paused inspection and forward/reverse steps remain exact; Pause
cancels optional work and keeps a coherent front. Diagnostics distinguish clock
time from presented source time and separate reconstruction, validation, reads,
decode, GPU staging and presentation. The speed selector, numeric protocol,
local/server clocks, linked playback, preferences and resume state all accept
0.5×, 1×, 2×, 3×, 5× and 10×; invalid rates fail explicitly.

Panels retain their facing while the base is stationary. Base dragging retargets
them smoothly through a final settle. A stationary panel starts a latched turn
only beyond 120°; individual dragging/resizing retains its displayed rotation.
Reopen/recenter resets facing, with reduced motion and existing Menu/palm controls
preserved. Production Editor assertions cover these transitions and saved
placement/scaling in `Builds/panel-facing-20261025/verification.json`.

The user-reported giant white/black plane behind the camera was an obsolete
wrist-toggle world canvas left enabled at startup with metre-scale icon geometry.
Startup no longer creates it, and legacy lifecycle paths hide and correctly scale
it. Before/after production Editor captures reproduce its removal even with no
recording open (`Builds/menu-icon-plane-20261025`). The user confirmed the plane
was gone in the installed Android build. Separately, Focus now recenters the
selected entity while retaining recording scale and full-scene bounds; it no
longer magnifies the surrounding map around a small optical frame. All 26 tested
source payload identities/hashes remain unchanged (`Builds/go2-focus-20261025`).

**Fluid playback acceptance remains open.** The unchanged prepared Go2 profile
contains 296 distinct camera updates over 30 seconds (median gap 100 ms), including
151 in the matching last-15-second comparison. These are prepared-profile source
updates, not application FPS or the raw RRD camera's reported frequency. The
quiet original APK took 43.137 wall seconds for that last 15 seconds and presented
151 identities. An intermediate build took 15.165 seconds with 122/151; the final
production-code build's all-rate probe took 30.391 seconds with only 10/151.
The source interval, profile, memory budgets and emulator configuration match;
background host load was not controlled. That large run-to-run variation does
not establish a comparable fluidity gain.

| Final production-code emulator probe | Source seconds | Wall seconds through final presentation | Camera identities | Rendered source rate |
| --- | ---: | ---: | ---: | ---: |
| 1×, complete interval | 30 | 31.423 | 23/296 | 0.940× |
| 0.5× | 30 | 60.107 | 266/296 | 0.499× |
| 2× | 30 | 15.301 | 76/296 | 1.968× |
| 3× | 30 | 10.388 | 32/296 | 2.845× |
| 5× | 30 | 6.951 | 12/296 | 4.321× |
| 10× | 30 | 6.417 | 5/296 | 6.349× |

The clock itself reached the end within 10% of all requested rates; rendered
progression failed that condition at 5× and 10×. Front lag occupied 97.8–99.9% of
these runs, and the 90% camera-coverage/5% buffering targets were not met. Queue
and resource bounds passed (two future states maximum). Editor 1× delivered
289/296 camera updates in 30.018 wall seconds, but still reported 75.46% front lag.
The `passed` probe result checks bounded resources, coherent end/reset and control
invariants, not the fluidity target; `summary.json` reports acceptance separately.
Evidence: `Builds/replay-fluidity-20261025/{baseline-quiet,editor-final,android-final-v3,android-final-v5}`.

An independent TLS/WebSocket client observed completed Rust-host scene rates
0.497×, 0.997×, 1.989×, 2.975×, 4.949× and 9.746×, all within 10% of the request.
These measurements verify host delivery rather than GPU presentation. That
rate probe also omits the production client's network-budget delivery path;
it does not qualify the production local/host transition gate. That Android
test passes local open, pinned TLS connection and exact host seek, then fails:
the server pauses after roughly 5–6 source seconds because its next admission
exceeds the unchanged 768 MiB process budget (705,205,065 resident bytes plus
101,190,487 requested bytes). The previous coherent scene remains visible.
The host-to-local phase is not reached. A fresh server reproduces the failure;
opt-in replay tracing now includes this admission diagnostic. A separate paged
client without the network-budget delivery extension completes 12 seconds at
1.003×. These differences need further host admission/delivery optimization.
Evidence: `Builds/replay-fluidity-20261025/host/{host-replay-smoke.json,emulator-host.log,paged-rates.json}`.

The full native workspace passes 714 tests (24 explicitly ignored), strict Clippy and
formatting; the managed suite and 36 Python tests pass. Managed package checks
cover exact/reverse seeks, all six rates, suspend while lagging, immediate pause,
memory pressure, intermediate clears/dependency changes and end/restart.
All evidence is indexed under `Builds/replay-fluidity-20261025`; headset testing
and video recording were excluded. This delivery does not close the real-time
local replay qualification gate.

The final APK is
`Builds/replay-fluidity-20261025/android-final-v6/audio/rerun-xr-replay.apk`
(181,655,600 bytes, SHA-256
`6b84e76b0c806e1e8d52ce238da73779a80343acfbd5b9c0c088f45677f09be2`).
Package baseline/audio guards, all four bundled archive identities, signature and
alignment pass. Compaction preserved all 467 application payloads. The installed
production emulator passes all four cold-open sources in one process, including
actual original GPU draws, exact seeks, Go2 finite-end/restart/reset and return
Home. Its final Go2 cold-open segment took 24.352 seconds for the last 15 source
seconds with only 6/151 camera identities. This smoke checks correctness and a
minimum of three camera transitions; it does not establish throughput acceptance.
The all-rate table above uses the same production playback code; the final APK's
only subsequent code change makes the smoke wait for the final coherent front
before asserting that playing intent has cleared.

Task servers are stopped, the final APK is installed and the app is back at Home
without verification intents. The original emulator recording cache is restored.
Cleanup removed test staging/generated fixtures, task Burst debug folders and
the managed client/test `bin`/`obj` outputs after checking processes/open files.
Measured external-drive free space increased by 3,829,760 bytes (3.7 MiB), leaving
67.1 GiB available. APK artifacts, rollback builds, evidence, original sources
and the shared Cargo/Unity caches remain intact. The complete folder list,
filesystem measurements and qualification results are retained in
`Builds/replay-fluidity-20261025/{cleanup.json,delivery.json}`.

## Movable panels and bundled examples (October 24)

Every common panel now has a bottom drag bar and lower-corner uniform scaling,
following the [Apple window-control reference](https://support.apple.com/en-us/118515).
Free XYZ placement and scale persist. Optional panels minimize in place or close
and reopen through Panels. Facing settles smoothly. The timeline sits ahead of
and below the data, with separated controls; the larger entity browser defaults
left with 60-pixel rows and eye targets. Workspace data supports grab and scale.

The nonmodal Home menu uses official Rerun branding, a shallow hero, one Back
stack, thumbnails and default-on example content. Menu access uses either palm
in XR and a viewport-edge control in the emulator. Android adaptive, round and
legacy launcher icons use the official artwork. The default menu is placed ahead
of the MRI so volume rendering does not cover its controls.

All four requested examples are bundled offline: full ARKitScenes geometry and
RGB-D, original 512×512×212 MRI plus exact tensor slices, the full 299.97-second
URDF animation, and a moving 30-second original Go2 interval. Source comparisons,
exact extraction, production GPU rendering, reverse seeks, source switching and
end/restart checks pass. URDF retains all 13 visuals and passed 54,030 original
source probes. See [bundle sizes, acceptance and limits](BUNDLED_EXAMPLES.md).

The integrated native suite passes 711 tests (24 explicitly ignored), strict
Clippy and formatting. The managed suite and 36 Python tests pass. Focused Unity
checks cover panel geometry/input, persistence, navigation, original MRI pixels
and actual Go2/ARKit/URDF GPU presentation. The Android cold-open run presents all
four examples in one process and returns Home; its four PNGs contain the actual
rendered frames. Evidence is retained under
`Builds/standalone/ui-usability-20261024`.

Native verification now reuses bounded forward reconstruction without removing
targets. Decoded model caches use byte-aware LRU and charged ownership across
paged snapshots. Repeated original URDF seeks reuse 13 models instead of 53
conversions. The pinned official SHA backend preserves all digests and measured
6.46× faster hashing on the retained mesh payload on this Mac.

Paged replay Pause now acknowledges the last committed front without requesting
another conversion arena. It fences old playing work, retains pending manual seek
and settings intent, and publishes a truthful paused clock when memory admission
rejects playback. The native regression holds the remaining source budget,
checks late-frame rejection, and verifies resume after releasing pressure.
The final Android APK also passes local Go2 → pinned Rust server → Play/Pause
→ local Go2 → Home in one process. Its host playback proof observes 16 completed
camera identities and 20 image uploads across 3.05 source seconds, then verifies
a settled paused scene and the original local manifest after returning.

The final signed APK is `Builds/standalone/ui-usability-20261024/`
`android-final-v4/audio/rerun-xr-replay.apk` (181,573,680 bytes; SHA-256
`e52b7a8ae70c9b5c534849921d9050b20873a2d5b141fc69bb9e6ae003202778`).
Archive/source identities, Android package guards, signature and alignment pass.
APK compaction preserves every application payload and the existing signer.

Playback performance remains open: in the final emulator example run, 15 Go2
source seconds took 64.59 wall seconds, including 31.73 seconds buffering.
The displayed 1× rate is not a real-time throughput claim. Packages retain
`complete:false`; HMD testing and video recording were excluded.

## Emulator menu recovery follow-up (October 25)

The viewport menu button no longer relies on Android hardware-name detection.
It stays inside the view, follows the latest head pose before rendering and draws
above scene geometry. Palm access remains available in addition. Its hit region
gets input priority over recording panels, matching the visible overlay.
Hide 3D leaves the timeline available with a Show 3D action, so hiding a recording
cannot remove its recovery controls. Lower-corner resize glyphs now face their
corners, and camera actions use a scalable code-drawn camera icon.

Navigation and panel editor checks pass. The final Android emulator check opens
original Go2, hides 3D, confirms the timeline and menu remain interactive, opens
the menu through production pointer routing and restores 3D through Show 3D.
The compositor capture confirms the entire Menu button lies inside the cropped
emulator view. APK signature/alignment, package guards and all four bundled
archive identities pass. Final APK: 181,585,968 bytes (173.17 MiB), SHA-256
`390227c3b2ce4fca0d7ac30b3cc8b4928fba8eff227522ad71595a454d71e485`.
Evidence and APK are under `Builds/standalone/menu-recovery-20261025/inset-v2`;
`emulator/home-android-frame.png` captures the final button placement.
Physical headset behavior remains unverified.

## Offline replay tables and application navigation (October 24)

Prepared offline table queries now reuse the table renderer with native sparse,
latest-at, candidate and presence indexes, bounded reads and cancellation/stale
result guards. Native/reference comparisons pass 102 SDK windows, 16 authentic
Go2 windows and an independent 142-cell source oracle. The full native workspace
passes 696 tests (22 ignored); strict Clippy, formatting, 36 Python tests and the
portable/managed host loops pass. See [table evidence and scope](TABLE_REPLAY.md).
These development packages remain `complete:false`; this does not close the
remaining full-feature offline provider or device gates.

Startup now offers one compact **Connect to Rerun / Local replays** menu. A small
persistent **Menu** button reopens it during a recording, with **Back to replay**
and routes to another local recording or the host connection flow. Navigation
preserves the current session until a replacement source is chosen. Panel titles
support controller-trigger and desktop-mouse dragging as well as grip/pinch;
controller aim and UI capture are verified, including hidden-title grab regions
and saved arc offsets (`Builds/standalone/panel-grab-fix-v1`). Follow-up
`Builds/standalone/timeline-map-grab-v1` verifies independent timeline dragging
and placement ahead of the actual base disk and 3D bounds. It also verifies
mouse/trigger map dragging, pivot-preserving scaling, captured scaling without
position jumps, click position preservation and UI capture isolation.

A fresh five-second original-Go2 package passes all 2,337 original-source reference
targets, native deep validation and portable seek/lifecycle checks. Actual Unity
verification (`Builds/standalone/actual-go2-current-v4`) passes local→Rust host→local,
camera/map/points/axes, reverse source identities, navigation, exact endpoint
presentation and normalized plot queries. The two odometry channels contain
samples in this slice; the two command channels correctly query empty. Opening a
plot window does not move the geometry clock. The navigation Android package also
renders this authentic package offline in the PICO emulator, with its camera,
plots, map and geometry visible. Headset performance remains unverified.

Startup now hides the legacy replay controls and empty browser before the first
frame; only the source chooser appears. The combined startup/timeline/map
interaction proof passes at `Builds/standalone/startup-single-chooser-v1`.
The final development-signed Android APK is
`Builds/standalone/replay-navigation-final-20261024/startup-fix/audio/rerun-xr-replay.apk`
(SHA-256 `5386256e59a4d23070aeb32202283c4ffc7e2128ad6b18197234a8f45907d054`).
All retained package/plugin guards and navigation/manipulation metadata checks
pass. Its Unity source digest matches the focused interaction proof:
`95a40ba77c7acc0f339bcb426737cd506a9d17ca5d0a31e2a4786c7244744db6`.
The final APK is installed in the emulator; its startup screenshot confirms the
chooser is the only app panel. The emulator retains the URP unsupported-VRS
startup diagnostic; presentation continues and the log is preserved.
The preceding combined APK also passes emulator pinned-TLS original-Go2 host
rendering without a process restart; its receipts remain under
`Builds/standalone/replay-navigation-final-20261024`.

The covered local playback marker now follows the clock without accepting a
pending seek early. Starting the existing single lookahead immediately after a
coherent commit removes one owner-update scheduling gap, without another queued
candidate. The authentic 1× comparison improved a five-second clip from 9.587s
to 8.207s Editor wall time and sampled buffering from 3.521s to 2.229s, with the
same 50 presented camera identities, 57 uploads and resource peaks. This is one
Editor comparison, still below real-time throughput. The production scheduling
regression, source switching and rendering pass in
`Builds/standalone/actual-go2-lookahead-v1`; the full portable suite also passes.

## Calibrated look-through camera: software accepted

The original Go2 source now passes a separate calibrated scene viewport, three independent pinhole pixel equations, actual near-pointer open/close, exact render-target release, unchanged headset pose and the full Go2 regression (182 scene revisions, 15 camera images over 30 seconds). The entity browser also exposes the camera action for titleless layouts. Portable malformed-input checks and the fresh signed Android ARM64 IL2CPP package pass (APK SHA-256 `baddfa83a5fb6f763d59490bc7944ffd5374f6a0289946fafe29278ce6f0e9ff`), including every retained package/plugin/license guard. See [camera behavior and verification](CAMERA_LOOK_THROUGH.md). Source-bound goal feedback is accepted separately below; navigation delivery ACKs continue to establish delivery only.

## Standalone source importing: software accepted

Ordinary image/video/Parquet/LeRobot inputs and bounded HTTP staging use the pinned upstream dispatcher, preserving importer StoreIDs, source rows and clocks, multi-episode selection and automatic Dataframe membership. Final wire verification passes seven source modes, 540 exact f32 comparisons and 24 repeated/reverse seeks. Actual Unity verifies the raw Parquet table and six exact independently decoded NV12 frames for each real LeRobot version, pointer controls and hide/reopen. V3 sequence PTS retain timescale zero. Sparse keyframe markers apply only at the sample time across eager replay, paged indexing and live GOP retention. Missing-media diagnostics distinguish actual samples from absent or codec-only streams. The earlier full native suite passed 655 tests (20 ignored); later focused source/video tests, strict Clippy, final ten managed loopbacks, 26 Python tests and signed Android guards pass. These overlapping native counts are not a new full-workspace rerun. Expanded native distribution qualification remains separate. See [source importing](SOURCE_IMPORT.md).

## Source-bound goal feedback: software accepted

Configured original pose observations drive conservative arrival feedback independently of delivery ACKs. Eager and paged source-wire checks preserve original rows and exclude unrelated geometry. Actual Unity v15 completes the hold after 32 fresh observations, sends exactly one calibrated point through the unmodified DimOS dispatcher and preserves the acknowledged marker until the hold completes (mapping error 2.22e-16 metres). This SDK corpus is supplemental software evidence, not physical robot arrival. Four causal transport/lifecycle regressions fail the prior implementation and pass the fix. Lookahead retains at most one complete future logical frame, respects negotiation/binary/partial-segment barriers and prevents publication after disposal. Final original-Go2 replay passes 30 seconds, 875 scene revisions and 59 completed camera images, including calibrated camera pointer controls (`Builds/source-goal-final-next/go2-camera/acceptance.json`). Fresh development-signed ARM64 IL2CPP APK SHA-256: `f17c7be8fde67abdf816aefdb869b83b7238a730757b8877ac049efe08549897`; every retained package/plugin guard passes. See [goal feedback](GOAL_FEEDBACK.md). Physical robot arrival, headset execution and throughput remain unverified.

## Standalone host distribution: expanded local qualification passes; native CI running

The expanded `f8c86e1` host passes all five fresh macOS ARM64 installation routes, actual worker decoding, 12 extracted-archive tests and original-Go2/public-DNA repeated/reverse comparisons. Cargo reproduces the admitted host/worker bytes exactly, and archive/wheel repeatability passes. The inventory contains 564 dependency records, 358 license texts and none missing. See [recipes, exact hashes and source-bound evidence](HOST_DISTRIBUTION.md). Fresh native three-platform [CI run 39718366426](https://github.com/V4C38/pico-rerun-integration/actions/runs/39718366426) is running against `f8c86e1`; the older baseline CI does not qualify this expanded runtime. No publication or notarization is claimed.

The frozen offline review draft at `Builds/store-submission-goal-refresh-next` is bound to accepted `f8c86e1`, APK `f17c7be8…` and checkpoint manifest `223451e3…`. Reproducible ZIP, integrity, three unchanged licensed CC0 captures and private-data/key/publication rejection checks pass. Owner/legal/privacy URL/branding/signing/portal fields, physical capture/assets, device/robot/performance, final native CI and the still-running 24-hour soak remain explicit gates. Nothing has been submitted.

## Spatial parity accepted

TransformAxes3D current/named frames, shared local geometry, native triangular heads and frame labels; round line caps/joins with matching picks; and primitive clamped styles/annotation colors/rotations now pass the feature gate. The fully merged release host passes 120 eager and 120 paged checks, with exact source bytes matching the actual Unity GPU input. Unity passes 36 checks/11 pixel probes, original Go2 compressed/30-second replay passes, and the merged workspace passes 643 Rust tests (19 ignored), strict Clippy and managed checks. Fresh signed ARM64 IL2CPP package guards pass (APK SHA-256 `eec9da4948f623015b0757a243a0d235f5120c2da098d602ca945bc2711dc6cb`). See [implementation and evidence](SPATIAL_PARITY.md). Authentic ROS finite-lifetime/DELETEALL evidence and physical gates remain open; this does not declare the overall M2 exit gate complete.

## Client connection recovery accepted

Bounded hello timeout/retry/cancel and exact original-source restoration pass actual Go2 transport interruptions, GPU comparisons, real pointer controls and complete Go2 replay. Hidden views/sources, playback speed and explicit query settings restore only against original identities and authoritative acceptance; old motion/goal/clock commands are revoked. Full managed/API checks and fresh signed ARM64 IL2CPP package guards pass (APK SHA-256 `e00fa2ed232be71b39e203acc11efa4510d78c24c0b9c9bf0029daaaa3d2cc77`). See [behavior, explicit window resets and evidence](TRANSPORT_RECOVERY.md). Physical Wi-Fi and robot stopping remain hardware gates.

## Negotiated compressed transport accepted

Bounded minor-1 zstd delivery preserves original canonical resource bytes, IDs and layout minors, including legacy resources. Independent Go2 and TUM RGB-D wire profiles, malformed-input/worker-budget regressions, managed real WebSocket checks, strict integrated Clippy and actual original-Go2 Unity replay pass. The fresh signed ARM64 IL2CPP APK and full retained package/license guards pass (SHA-256 `e5f38d1dc252b6581068e4b28e998728a4ff9138816b48a69657fb80e8c0c21c`). Source/limits and external evidence are detailed in [ZSTD_TRANSPORT.md](ZSTD_TRANSPORT.md). Physical network/headset throughput remains open.

## Full-plan audit: active software features

The renewed source audit found concrete gaps beyond the previously listed mappings,
live cache and distribution work. These stay open until their complete feature
acceptance passes:

- Transform-axis presentation, round line caps/joins and native primitive style parity now pass the complete feature gate below.
- DAE and PLY import is accepted below; retain its original-asset regression.
- Negotiated zstd transport and persistent resource caching now pass their complete software feature gates below.
- Client transport recovery now passes the complete feature gate above, including actual socket interruptions and explicit retry/cancel controls. Preserve the original-source restoration and authoritative-acceptance regressions.
- SDK file/gRPC compatibility passes on macOS ARM64 and Linux x86_64; final distribution qualification remains.

## Persistent resource caching (software accepted)

The client now reuses immutable recording mesh/material/pose/volume resources
through a bounded, atomic, checksum-validated disk cache. It preserves canonical
minor-0/1 bytes and content IDs, scopes entries to the verified host and original
recording/catalog/reader context, and runs the full typed validator before normal
memory/GPU admission. Camera/video/audio/point/plot samples are excluded.
Workspace settings exposes enable/disable, quota, clear and status.

The full managed suite passes, including 52 independent BLAKE3 goldens and actual
WebSocket restart/corruption/isolation/typed-invalid/cancellation cases. Original
Go2 Unity replay passes two resource-cache hits, three exact GPU comparisons and
seven pointer actions; its settings capture was visually reviewed. This integrated
Go2 run also caught and fixed the earlier arrowhead-radius metadata validator
mismatch, with strict malformed/atomic regression checks. The fresh signed Android
ARM64 IL2CPP APK passes every prior package guard and cache-code retention:
`339fc17dcb88bf9f74e73e14b2ca9c0668320aff51f25e0ec68fcde028ba77cd`.
Evidence: `Builds/resource-cache-next/root-unity-capture` and `android-build/audio`.
See [PERSISTENT_RESOURCE_CACHE.md](PERSISTENT_RESOURCE_CACHE.md). Physical storage
behavior and headset performance remain hardware gates. The offline store privacy
refresh discloses the optional default-enabled 512MiB cache; nothing was published.

## DAE and PLY asset replay (software accepted)

Bounded CPU import now covers pinned DAE triangle/material/node/up-axis semantics
and streamed ASCII/little-endian/big-endian PLY. Original licensed upstream assets
flow through existing MESH/IMG/POSE resources and the production renderer. Supported
geometry remains visible beside explicit warnings for unsupported source features.
No new ASST transport or runtime glTF importer is introduced.

The merged workspace passes 619 checks (19 ignored) and strict all-target Clippy.
An independent original-file oracle passes 821 checks; ordinary public-wire replay
passes 608 local-vertex checks across ten source snapshots. Actual Unity passes
1,017 source checks, 36 GPU payload checks and 9,921 pixel checks, with ten
clear/reverse/repeat seeks and source hide/reopen. Evidence lives at
`Builds/asset-formats-next/root-unity-final` and `wire-final`. Replay clocks,
placements and RowIds are derived, explicitly separate from authentic demos.
The full production client's bounded extraction uses an explicit 1GiB host budget;
the rejected 768MiB test attempt is preserved. Physical headset execution remains open.

## Concatenated recording browser replay (software accepted)

Indexed paging now accepts independent byte-concatenated RRD containers without
rewriting the recording. Footer CRCs, frame boundaries and chunk offsets are
validated within each original container; pinned SDK manifest merging preserves
original StoreIDs, RowIds, descriptors and values. Aggregate metadata/page budgets
and cancellation apply across the complete file.

Seven focused container regressions and 25 paging checks pass. The production
Unity browser passes switch/reopen/reverse/cancel against the original untouched
4,169,852-byte two-recording fixture (SHA256
`1525b8191a8093ad044066d768489d67792aea5bf67302fdbd79be84a72f4ac1`),
using the merged host, not the earlier repacked supplement. Evidence:
`Builds/concatenated-rrd-next/root-unity/acceptance.json`. The SDK-authored browser
fixture is synthetic; authentic Go2 regression acceptance remains separate.
See [CONCATENATED_RRD.md](CONCATENATED_RRD.md).

## SDK producer matrix (macOS and Linux software accepted)

Actual SDK 0.32.0, 0.36.0, 0.38.0 and pinned 0.39.0 producers each pass
file and gRPC ingestion against the same merged host: eight cases, 216 public-wire
checks and 56 exact-clock seeks. Original StoreIDs, source IDs, parent transforms,
image texels, points/colors, documents, recursive Clear and reverse/repeat seeks
are checked. The fixtures are synthetic, explicitly separate from authentic demo
acceptance. The portable runner preserves failures and reaps every owned host.
The same eight cases pass in actual [Linux x86_64 CI](https://github.com/V4C38/pico-rerun-integration/actions/runs/39691128976) at `ec35d34`; downloaded logs/recordings/receipts remain on the SSD.
See [SDK_COMPATIBILITY.md](SDK_COMPATIBILITY.md). Optimized distribution install
routes and Linux ARM64 qualification are separate.

## Recording and spatial workflows (software accepted)

XR recording selection/switch/reopen/cancel passes source activation fencing,
managed transaction/reset tests and ten actual Unity pointer dispatches. Varying
line/arrow radii and solid-arrow picking pass independent minor-0/minor-1 goldens,
eager/paged source-wire checks and 35 production GPU assertions. Point highlights
pass 28 GPU assertions plus the unchanged original Go2 hover/selection/rate/playback
replay. Compatible image/points/document/scalar archetypes retain one original
source ID across four independent views; eager/paged wire passes and Unity passes
6,942 assertions with 16,726 differential/pixel checks across ten clear/reverse seeks.
The authored regression corpus supplements the authentic Go2 evidence.

Fresh development-signed Android ARM64 IL2CPP APK SHA
`7b983d069422b6cb8d0af52d10cd23d1a4f892e5863f5c2a14d3cbfd0a40db04`
passes the full retained package guard chain. Physical headset gates remain open.

## Recorded categorical mappings (software accepted)

StateTimeline/BarChart mappings pass 590 Rust tests (18 ignored), strict all-target
Clippy, formatting, 14 Python tests, managed checks and ten portable replay cases.
Four eager/paged transport cases preserve original IDs/RowIds/clocks, simultaneous
source replacements, defaults/overrides, clears, multiple instruction identities,
hidden/restore and explicit legacy diagnostics. Actual Unity against the same
immutable host passes seven authored synthetic seeks (214,203 pixels) and 16 seeks
of original Go2 scalar chunks (17,814 pixels). Only the blueprint is authored.
The fresh signed ARM64 IL2CPP package passes every retained prerequisite check.
See [component mappings](COMPONENT_MAPPINGS.md) for scope, limits and provenance.

The actual layout demo caught and fixed omitted blueprint shares serialized as
invalid empty arrays. Authored nonempty shares remain strictly validated. The image
adapter now validates its own descriptors rather than rejecting unrelated document,
scalar or malformed Audio components; eight image source regressions pass. Full
mixed-provider presentation remains in the active feature list above.

The source archive now includes the Audio worker Rust entry point, which the
previous generic `bin/` ignore rule omitted. A narrow exception corrects clean
checkout reproducibility. Actual Volume teardown checks also preserve uninitialized
imported materials while releasing the renderer's owned material/cube/staging.
Earlier immutable checkpoint archives are retained as history; use this corrected
source checkpoint for clean builds.

## Controls, Audio, Network and saved settings (software accepted)

The combined implementation passes 577 Rust tests (18 intentionally ignored),
14 Python checks and all ten portable Rust-to-managed replay cases. Independent
managed checks pass the bounded network assembler and saved-settings recovery,
count limits, credential rejection and nonfatal storage failures. These results
are bound to the combined server executable, not inferred from earlier hosts.

Actual Unity Audio replay passes original CC0 Musopen source checks, production
waveform rendering (2,644 GPU pixels), reverse seeks, captured waveform input,
non-1x silence and hide/reopen disposal. Source PCM and waveform probes retain
original source provenance. Continuous PCM admission is separately verified over
Network segmentation, including fixed-rate rejection and recovery.

The combined controls wire proof passes all six shared-clock mode/speed cases,
a selected original Go2 point through the unmodified DimOS dispatcher, exclusive
motion ownership and watchdog Stop delivery. Actual Unity also passes 13 Twist
and five Stop acknowledgements, group join/leave, validated original-source goal
selection, 4,180 production goal-ring pixels and hidden stale-ack suppression.
A regression fixes immediate leave after an acknowledged join without letting the
old sender continuation erase the newer request. Camera hints require a real visible spatial hero and pause across subscription changes; the actual table-only hide/reopen regression passes without invented view0 camera feedback. The unmodified pinned native
Viewer passes exact repeated/reverse cursor synchronization and desktop cursor-only
import through the combined broker. No robot is connected.

Actual Unity preferences pass real PlayerPrefs reload, production title grabs,
scale restoration, fresh panels after reconnect, pointer20 reset/forget controls,
unchanged source cursor and preservation of the linked group clock on reset.
Initial no-scene network rejection and real pointer recovery also pass with an
explicitly synthetic depth-floor fixture. Fresh authentic Go2/RGB-D network checks
and a development-signed Android ARM64 IL2CPP package pass, including retained
controls/settings/network/Audio types, shaders, fonts, plugins and all earlier
package prerequisites. APK SHA256: `380d86fecf128668008104cc19a50098edb83f19b96652e941576009c5e01b41`.
Complex blueprint mappings and installed distribution routes are being qualified
independently. The live soak exposed missing upstream store-event publication
after GC, leaving latest-at caches referencing collected chunks on reconnect. A
causal fix and fresh contiguous 30-minute run are required; no partial soak is
counted as a pass. Physical audibility, robot arrival, calibration,
headset performance and the authentic ROS finite-TTL/DELETEALL gap remain open.

## SDK0.32 live compatibility (local software verified)

The actual DimOS environment's rerun-sdk0.32.0 passes both direct `connect_grpc`
and `RecordingStream.serve_grpc` upstream-proxy delivery into the pinned0.39 host.
Each direction checks three entities at three sequence times, repeated/reverse,
with original Go2 vertex/RGBA values and independently authored transform placements
(18 entity checks per direction). New clocks, RowIds and placements are explicitly
derived. This does not establish a physical DimOS/robot session or claim a separate
standalone0.39 Viewer CLI was executed by that fixture. Separately, the frozen
pinned native Viewer actually serves the official0.39 DNA example through
`--serve-grpc`; host `--connect` passes 15 exact point-count checks including
reverse/repeat. Direct official public-URL EntityDb inspection also passes nine
counts and nine independently predicted TransformForest matrices. The 647,365-byte
example is explicitly synthetic and validates the S1 read path, not an authentic
robotics demo. Checksums, original HTTP headers and provenance stay on the SSD.
Evidence remains under `Builds/m4-soak-next/{compat032,proxy039}`. Physical DimOS
`:9877` and S2–S6 hardware measurements remain unverified.

## Geographic maps and tiles (software accepted)

Recorded Map views now retain original f64 latitude/longitude, native source clocks
and RowIds through indexed replay, source inspection, independent viewports and
production clipped geographic rendering. Original NOAA Katrina observations and
explicitly derived Natural Earth tiles provide authentic public-source evidence;
the RRD layout, observed-track prefixes and styles are derived visualizations.
Actual Unity verifies 41 independent GPU pixels, pointer18 pan/reset, two-ray zoom,
independent shared-source views, reverse seeks and hide/reopen with two shared
graphic batches. No public-provider requests were made during acceptance.

The shared image cache's top-row texture origin is honored by map UVs. Normal and
rapid reactivation resend full source arrays; queued limits survive background
delivery, and late tile growth rejects transactionally without closing the source
session. Source, licensed tile bytes, malformed input, bounded service/cache,
original member inspection and budget rollback pass ordinary-RRD wire checks.
All 502 Rust tests (17 ignored), strict Clippy, formatting, managed checks, focused renderer/portable regressions
and a fresh signed Android package pass. See [Geo protocol and bounds](PROTOCOL-GEO.md)
and [source provenance](recordings/geo.json). Public-provider/account behavior and
physical headset rendering, ergonomics and throughput remain unverified.

APK SHA256: `bee2402058af2ed541a811c008127e561953a2e7c330bd873de03531836f9ebe`.

## State timeline and bar chart panels (software accepted)

State timeline and bar chart views now replay through indexed source extraction,
negotiated delivery, independent recorded views, production uGUI and pointer
controls. Original NetworkX Zachary observations preserve all 34 club labels and
78 recorded ties; degree bars are explicitly derived (sum 156). Transitions,
clears, million-bin density and all eleven numeric types are separate authored
regressions. Visible windows, lane paging, legend controls, hide/restore and
continued playback pass 24 actual Unity seek cases and 1,121 source proofs.
Production GPU checks caught and fixed double color conversion in the uGUI
renderer. Rust passes 482 tests (16 ignored), formatting and strict Clippy.
The fresh signed Android package passes retained baseline and categorical
package checks. Focused Go2/ROS/graph/table replay regressions and ten portable
loopbacks pass. APK SHA256:
`96b6215d28ddf7edec3d7ed818f10e235c2454e576a96b1a62235ef02fad6584`.

Recorded categorical selectors/replacements are now accepted as described above;
pinned unsupported operations remain visible diagnostics. Headset execution,
ergonomics and throughput remain unverified. See [panel semantics and provenance](STATE_TIMELINE_BAR_CHART.md).

## Independent retained placements (software accepted)

Geometry, tree transforms and calibration now have independent source clocks and
rate controls. Indexed replay loads exact selected owner and retained geometry
rows without expanding view membership; reverse seeks, clears and inspection
retain original source identities. The negotiated extension preserves legacy
binary layouts. All 463 Rust tests (16 ignored), strict Clippy, formatting,
managed checks and 14 Python checks pass. Authored and original Go2 Unity/source
checks, all eleven M2 and seven M5 renderer cases, ten portable loopbacks and the
fresh signed Android package pass. ROS expectations resolve original raw-CDR TF
at the delivered owner query time without weakening the source-ray tolerance.
The log-panel test now waits for actual interactivity before clicking. Player
code is unchanged after the signed package build. Physical gates and the named
broader M2 recording gap remain open. See [retained placements](RETAINED_PLACEMENTS.md).

## Connectivity (21 October, software accepted)

LAN TLS, source/certificate-bound QR and committed PIN pairing, bounded discovery,
IP/PIN/paste fallback, optional camera scanning, Android deep links and the local
status dashboard are integrated. Credentials remain in memory. Pairing requires
host approval of the matching comparison; relay registration is explicit opt-in.
The source memory allowance reserves a fixed 96 MiB network floor before listeners
open. Eager source memory is labelled unavailable rather than inferred from paging.

The exact integrated Rust source passes 440 tests (16 ignored), formatting and
strict Clippy. Isolated managed checks pass. Actual TLS/PIN production C# sessions
pass against original Go2 and paged TUM recordings with bounded shutdown. Unity
wizard execution and the fresh signed package pass. The production wizard verifies
3,572 text pixels, eight camera orientation cases, original QR decoding, pointer
IP/PIN entry, approval before hello and original Go2 paged workspace/status.
Per-connection pinned `SslStream` transport covers Unity Mono, whose built-in
WebSocket ignores its certificate callback. Independent upgrade goldens, rejected
certificates/tokens/sources and stalled-handshake cancellation/disposal pass.
All ten portable loopbacks, 14 Python checks and retained baseline package checks
pass. APK SHA256: `440ffb0c857d83780732fe26430295a4135b39401b7d338277977dc79d14b472`. See [connection use and
hardware gates](CONNECTIVITY.md) and [wire details](PROTOCOL_CONNECTIVITY.md).

## Bounded recording replay and dataframe tables (21 October, software accepted)

Ordinary RRD replay now uses checksum-bound indexed paging with exact source
clocks and dependency snapshots. Source chunks, metadata, conversion, old/current
models, decoder work and speculative resources share the configured memory bound.
Current work takes precedence; complete point/pose epochs remain visible during
normal playback. Explicit seeks, source changes and hidden views cancel obsolete
work. Optional history and prefetch release before new conversion; publication
acknowledgements prevent three overlapping scene working sets. Query headroom
keeps bounded control/index requests possible while conversion runs.
Native-video continuation pages resolve the pinned query engine's overlapping
manifest dependencies at each packet cursor. A 160-packet SDK regression fails
at packet 128 without the fix and passes with it; original H264 transport and
production recorded-video canvases also pass. Slice validation uses the committed
source snapshot and its entity-rate overrides.
The authentic cactus recording has a single chunk above the default decode cap.
Its explicit 512 MiB chunk / 4096 MiB shared profile passes paged replay, checking
48 original samples across five repeated states with 2,156,873,124 peak charged
bytes. Default caps remain unchanged. Source preparation failures reach legacy
clients as ordinary errors instead of leaving them waiting for a scene.
Negotiated recorded Graph views include topology pages before extraction; a
separately flushed SDK graph regression checks static nodes/edges and hidden-view
page release. Derived layout scopes/flags remain local to one job; request and
commit revisions prevent layout ticks from replacing a pending source seek. The
independent graph wire verifier passes progressive layouts, clear/restart/reverse,
styles, hidden views and transactional controls. Unsupported peers retain cards.

The integrated source passes 422 Rust tests (15 existing ignored checks), strict
Clippy and managed/API checks. Original Go2 and over-budget TUM RGB-D wire proofs
pass. A 617,538,780-byte synthetic recording plays for 30 seconds under 576 MiB,
with complete scenes in every second, bounded residency and paused prefetch;
playing speculation defers under pressure. This supplements authentic replay.

Dataframe views use 12 recycled rows by 5 columns and independent bounded query
windows. Eager and paged source proofs each verify 318 exact Go2 values/RowIds/clocks.
Actual production Unity verifies 172 scalar proofs, 47 glyph GPU checks, pointer 14,
filtering, reverse/auto scrolling, stale replies and hide/restore. The rows are
original Go2 data; the two-table layout is SDK-authored, not a recorded Go2 layout.
See [the table contract](TABLE_REPLAY.md). All 11 M2 and seven M5 renderer cases,
four authentic picking cases, ten portable loopbacks and 14 Python tests pass.
The fresh signed ARM64 IL2CPP package and retained-type/plugin checks pass.
Its SHA256 is `cad799c9459aa368752eaf78e53fcda18f86624334e858ab64fa4975dfff4273`.
Per-case server hashes and the source-change audit preserve verified regression
reuse across immutable binaries; see external `Builds/combined-next/source-impact.json`.
Hardware gates and authentic ROS finite-lifetime/DELETEALL evidence remain open.

## Picking, source inspection and entity rates (21 October, software accepted)

Visible points, calibrated depth, lines/keypoint skeletons, affine meshes and voxel
bricks support bounded asynchronous picking. GPU tests use actual indirect LOD
counts, depth sample selection, visible radii, alpha/face filtering, original
triangles and independent view origins. Mesh colliders bake in at most two jobs;
current and retiring owners share a 256 MiB/two-million-triangle admission budget. Cancel,
clear and disposal retain native meshes until worker completion.

Server-issued offered-scene credentials preserve the original source/view/time
through playback. Explicit seeks, source switches and actual subscription changes
revoke them; identical subscriptions remain idempotent. Component previews are
bounded to 64 components, 8 KiB each and 64 KiB total. Delivered resource indices
are labelled separately from original Arrow instances. The inspector's entity
rates preserve class/manual/adaptive caps, static precedence, minimum rates and
transactional rollback. General tree-W scheduling remains the next M4 feature;
the existing transform-rate control is labelled **Instance poses**.

Authentic Unity demos pass for the original Go2 lidar and textured costmap, TUM
calibrated RGB-D depth, and recorded EgoViz ROS hand line markers. They check real
GPU hits, authoritative source previews/rates, continued playback, hide/reopen,
shared bytes and cancellation. The MCAP receipt identifies its SDK-generated
import-session UUID separately from the original file checksum and raw CDR oracle.
This adds no authentic finite-lifetime/DELETEALL evidence; those M2 blockers remain.

Every source/renderer acceptance uses the immutable main server executable
`7dd51caaca2d1c953ce6a319b44250a8bd8b6901eb0faa1d200e9169b1d97ccd`;
its source manifest and per-demo binary receipts are archived. Local membership,
control-value and panel-interactivity facts drive the regression oracles.

380 Rust tests pass (14 ignored), strict Clippy, all ten portable loopbacks and
14 Python tests pass. Actual Unity passes 56 picking GPU/lifecycle checks plus
skeleton source/render/pick checks and all seventeen recorded-renderer cases.
One ROS attempt crashed in Unity's native Burst compiler before its test ran;
the archived failure was followed by a successful run. The package runner was corrected
to quit after building and verify baseline packed assets; its incremental retry
exited successfully and all package checks pass. The fresh development-signed
Android ARM64 IL2CPP package retains the compute shader, worker-bake and inspector
types and passes decoder/font/license checks (SHA256 `a68c6ae417fd32618fdf2bb18012e359c762d3cd41bc00cbe3ba1f3b38a682a4`).
Evidence/captures are in `Builds/picking`, with an immutable commit/tree-bound
archive. Physical tap latency, stereo, throughput and robot execution remain
unverified. This accepts the selection feature; DimOS and viewer sync remain open.

## Graph views (21 October, software accepted)

Ordinary GraphNodes/GraphEdges sources now replay through source-scoped IDs,
transactional pinned fjadra0.2.1 layouts, atomic negotiated graph scene parts and
functional uGUI panels. Recorded forces, fixed positions, bounds, backgrounds,
source colors and per-view overrides are retained. Panels support pan, zoom, fit,
source selection, parallel/directed/self edges and 64 recycled labels. Admission
is 2,048 nodes/1,536 edges per panel, 16 active panels and 2 MiB aggregate JSON;
invalid or over-budget candidates retain the previous scene with explicit errors.
Source and derived updates share the actual 5 Hz cap. Paused layout ticks reuse the
original source snapshot, and grouped live-source updates commit transactionally.

Authentic observed topology comes from the published Zachary karate-club network:
34 original people and 78 relationships, independently extracted from the pinned
NetworkX source. Coordinates, colors and authored blueprint overrides are derived
presentation. Separate synthetic data covers directed/parallel/self edges and
clear/reverse events; it is not labelled an authentic observed lifecycle.
Public WebSocket acceptance passes 25 progressive snapshots, original identities,
styles, multiple views, clear/reverse/repeated seeks, hidden extraction and invalid
budget rollback. Actual Unity passes 41 GPU pixel checks, source topology, pointer
capture, reverse/clear and hidden-view behavior. The pixel oracle checks the theme's
actual linear framebuffer color, rather than an assumed brighter gray.

360 Rust tests pass (14 ignored), strict Clippy, managed tests, all ten portable
loopbacks and fourteen Python tests pass. All seventeen recorded-renderer cases
pass. The fresh signed ARM64 IL2CPP APK retains the actual graph types and all
seven existing rendering assets; decoder/font/license checks pass (SHA256
`32d450f3bfa2c84403b6713440a2e38eb3ba28d547481c454bf8ca9357cd6448`). External evidence/captures are in `Builds/graph` and
`Builds/graph-next`, with a commit/tree-bound immutable delivery manifest.
This completes graph software acceptance; remaining M5 views and physical-device
performance/ergonomics remain open.

## Gaussian splats (21 October, software accepted)

GaussianSplats3D now replays from ordinary SDK sources through negotiated SPLT
resources, immutable GPU arenas, stable GPU radix sorting, covariance projection,
spherical harmonics, opaque-depth occlusion and acknowledged density/SH controls.
All visible view/pose copies count against the one-million-splat and aggregate GPU
limits. Source updates use the 5 Hz grid; retained affine placement updates remain
independent. Completed epochs survive playback prearrival; seeks, clears, hidden
views, shared ownership and disposal are verified.

The authentic CC0 Steam Studio cactus contains 1,935,120 original splats. Replay
selects one million distinct original samples across sixteen tiles. Actual Unity
acceptance checks 144 original GPU samples, 90,575 rendered pixels, acknowledged
controls and hide/reopen, with peak residency 97,786,796 bytes. Source coordinates
have no declared physical units; RDF is an explicit import convention. Separate
SDK-authored temporal fixtures cover eleven repeated/reverse/clear seeks and are
labelled synthetic. Production GPU checks include 130 independent pinned-projection
cases, five packed-record goldens, a stable one-million-item sort, alpha/depth and
epoch lifecycle assertions. Exact f32 quantization validation also covers Mono's
widened floating temporaries without relaxing wire validation.

353 Rust tests pass (14 ignored), strict Clippy, managed tests, all ten portable
loopbacks and fourteen Python tests pass. All sixteen recorded renderer cases pass,
including Go2, RGB-D, ROS, video, volumes, tensors, layouts and splat lifecycle. The
fresh development-signed ARM64 IL2CPP APK passes actual packed shader/compute,
decoder, font and license checks (SHA256 `b966c042ab39548dd4877a7d27d67f66bb44ee98ceb0d0a022128a1c2574d7c1`). Evidence and captures are
external in `Builds/splats` and `Builds/splats-next`; the immutable delivery manifest
binds the accepted commit/tree and artifacts. Physical stereo, refresh, sorting
cost and device throughput remain open. This completes splat software acceptance;
full M2/M5 exits are not claimed.

## Tensor slices and recorded layouts (21 October, software accepted)

Tensor sources now use negotiated minor-1 raw-f32 scalar images, preserving source
bits through bounded GPU uploads. Independent NumPy source oracles, all twelve
pinned palettes, nearest/linear/bicubic scalar filtering, gamma, ranges and strict
transactional slice controls pass. Authentic OpenNeuro MRI replay passes nine
snapshots, 1,345,536 exact GPU values, three independent orthogonal views of the
same source, five changing BOLD epochs and pointer controls. Peak scalar-buffer
residency is 856,064 bytes. The original NIfTI data has no Rerun blueprint; the
four-view regression layout was authored with the pinned SDK and is labelled as such.

Recorded blueprints now drive Horizontal, Vertical, Grid and Tabs containers,
origins, filters, shares, backgrounds, active/maximized tabs, source overrides,
visible history and independent view membership. The ordinary SDK fixture passes
public-wire reverse/repeated seeks and actual Unity checks, including three exact
RGB/depth GPU histories, shared immutable resources, multiple spatial origins,
hide/reopen and document clearing. Unsupported later views retain explicit cards.
Metadata is bounded, chunked and published atomically. Playing suppresses unchanged
blueprints while retaining scene/time delivery; the original MRI playback deadline
passes without relaxing the test.

Mixed native/JPEG recorded canvases pass actual Unity validation: sixteen source
frames, 96 original-video GPU pixel checks, sixteen affine overlay tags, held-frame
metadata/pixel fault injection, pointer capture and hide/disposal.
Their original EgoViz packets and PTS are authentic; layout, green overlays and
pending-resource fault injection are explicitly synthetic. This fixture does not
replace missing authentic ROS lifecycle evidence. All ten portable loopbacks,
337 Rust tests (13 ignored), fourteen Python tests and strict Clippy pass. The fresh signed ARM64 IL2CPP package passes plugin, font,
license and all five actual packed rendering asset checks (SHA256
`d450de784a8709cac4f6a3a360dfa64d9e60db1e49328c5b744b6041cf33db2c`).
All eleven existing recorded renderer cases and the three new tensor/layout/canvas
cases pass. This completes tensor and recorded-layout software acceptance; full
M2/M5 and hardware exits are not claimed.
Evidence: external `Builds/tensors`, `Builds/blueprint`, `Builds/blueprint-video`
and `Builds/tensors-next`. Physical execution and performance remain open.

## Static and 4D MRI volumes (21 October)

The complete Volume3D path is integrated: ordinary SDK sources, negotiated raw-f16
VOLM resources, aggregate static-first admission, current affine placement, bounded
compute uploads, retained completed playback epochs, ray marching and workspace
controls. Authentic CC0 OpenNeuro ds000114 T1 and sixteen BOLD frames provide
source/transport evidence with original scalar bytes and full physical calibration.
Production Unity passes all twelve palettes, bounded uploads, reflection,
camera-inside, opaque-depth termination and epoch/disposal checks. Authentic replay
passes fourteen snapshots, 84 original-scalar GPU checks, four changing BOLD epochs,
reverse/repeated seeks and source/workspace hide/reopen. Peak volume residency is
26,853,376 bytes. Captures show the MRI in the actual workspace after its fade settles.
The checks caught and fixed categorical-palette precision at gamma 1 and opaque-depth
copy ordering. All eleven recorded renderer cases pass. A fresh development-signed ARM64 IL2CPP
package passes plugin, font, license and actual packed volume shader/compute checks.
The full Rust workspace passes 294 tests (13 ignored); final server tests, the new
shared-cache pressure regression, strict Clippy, managed tests, all ten portable
loopbacks and fourteen Python tests pass. Evidence is in `Builds/volumes` and
`Builds/volumes-next`; headset rendering and throughput remain unverified.

## Measured-load feedback (21 October)

Adaptive update rates now pass the authentic Go2 replay integration test. Injected
CPU/GPU pressure produces real budget requests and acknowledged rate reduction;
sustained headroom restores rates without exceeding manual caps. Missing GPU timing
produces no speculative adjustment. A rejected budget preserves the scene and
connection, and a subsequent valid request succeeds. The portable governor checks
and all ten source-to-managed loopbacks pass. The first timeline-status line visibly
shows the reduction warning; the rendered label and capture pass. A fresh development-
signed ARM64 IL2CPP package passes plugin, font, shader and license validation.
Production telemetry uses actual XR
refresh and fresh frame timings; this Editor test does not establish headset
performance or timing availability. Remaining resource admission, independent
transforms, paging/prefetch and stress acceptance are separate M4 work.

## Recorded panels and live integration (21 October, accepted software checkpoint ed51f57)

Ordinary SDK-recorded rich panels now pass source/wire/managed and actual Unity
checks: five multi-column scalar/measurement signals, variance bands, dynamic
styles, exact i64 visible windows, filtered/paged logs, fourteen recycled text rows,
plain/Markdown documents, clear/reverse/repeated seeks, hidden-view suppression and
CJK/emoji fallback. Independent GPU pixels distinguish the aggregate trace from the
envelope midpoint and verify the uncertainty band. The authentic Go2 regression
also passes, including thirty seconds of bounded sustained replay. Evidence is in
external `Builds/panels/verification.json`, `source-panels.png`,
`uncertainty-trace-gpu.png` and `Builds/panels-next/root-go2-rich-aggregation.log`.
A fresh development-signed Android ARM64 IL2CPP package passes plugin, font,
shader and license checks (SHA256 `d05c4afb9c33096635b13b4d709657775c3feaf4b7886cb529bf1d2f314a0335`).
All nine recorded renderer cases pass: panels, Go2, images, poses, RGB-D, grids,
ROS scans, ROS markers and video. Portable loopbacks, 275 Rust tests (12 ignored),
14 Python tests, managed tests, formatting and strict Clippy pass. Final focused
server tests also pass after the follow-live pause and canonical mesh metadata fixes.

The live SDK source owner, loopback serve endpoint, follow/pause/scrub semantics,
source catalog updates, per-view/class dirty delivery, global source/cache admission
and fixed GPU point ring are integrated. Actual SDK→gRPC→WebSocket tests pass;
Unity's production ring passes 128 updates and 522 exact GPU payload checks, preserving
static slots and queued-draw pins in the same fixed arena. Live video GC preserves
the latest complete GOP even after reconstructible caches are discarded. Independent
transform scheduling, paging/prefetch, load adaptation and sustained hardware/stress
acceptance remain open M4 work. The actual SDK→gRPC→WebSocket→Unity functional check also passes: 80 source frames,
follow/pause/scrub/resume, new entities with stable IDs, clear/reverse/repeated seeks
and bounded residency. Pausing preserves the last delivered cursor rather than the
older replay-clock anchor. Its report is `Builds/m4-next/live-replay/verification.json`.

## General geometry, poses and image composition (21 October)

The general geometry feature now delivers `InstancePoses3D` through negotiated
minor-1 affine POSE resources. Whole clouds, raw meshes and local GLB/glTF/OBJ/STL
assets share immutable geometry across placements. The implementation preserves
`W * pose * node` under noncommuting, reflected, sheared and singular transforms;
cleared poses restore identity and quaternion-only updates reset prior matrix data
atomically. Primitive arrays zip with repeated last values, with bounded global
instance/pose admission and explicit reductions. All four solid primitive types
retain default transparent fill plus wire edges and major/dense wire-only modes.
Capsules retain their source length/radius ratio, including transformed draw bounds.
Source annotations, keypoint skeletons and bounded nearest labels retain their
source/pose identities and use the same clear/rate handling.

The ordinary SDK pose recording supplies regression cases absent from the real
robot corpus. Its independent analytical reference does not call the production
transform resolver or asset importer. Unity verifies 12 repeated/reverse seeks,
600 source positions, exact GPU pose bytes and 13 positive rendered pixel probes,
including singular surface recovery, whole-cloud instancing, textured affine nodes
and capsule frustum culling. These cases are explicitly synthetic, not authentic
robot evidence. External `Builds/poses/verification.json` and captures preserve that
boundary.

Image replay now covers the pinned SDK's 55 numeric/color-model combinations and
all 14 packed YUV/Bayer formats. Original pinned GPU shaders supply independent
pixel/color conversion references, including NaN/Inf behavior and I420 edge
addressing. Segmentation inherits annotation colors and alpha. Several raster
archetypes can coexist on one entity with independent affine, opacity, filtering
and draw order. All five image-coordinate overlay families, labels and keypoint
connections compose in the actual uGUI canvas. Descendant overlays survive a flat
raster Clear as an explicit pixel-free canvas; no replacement sensor image is made.
Actual GPU probes verify nearest/alpha, linear and bicubic sampling, clipping and
clear behavior. The full ordinary-file replay checks 69 formats, 81 seeks, three
raster layers, five overlay families, shared-resource hide/reopen and five seconds
of continuous playback.

Texture admission runs before conversion and charges shared source images once,
including the preceding complete composition during updates/resizing. Grid textures
participate in the same transactional admission. Overlay geometry and label quotas
charge every visible canvas copy, preserve whole source shapes, prefer static data
and reject impossible presence budgets. Metadata, Unicode labels, GPU arenas,
decode staging and uploads remain bounded. Converted 2D archetypes no longer appear
as falsely unsupported spatial cards. Minor-0 binary layouts remain unchanged;
new affine poses and capsule dimensions require explicit minor-1 negotiation.

Verification passes 224 workspace Rust tests (12 explicitly ignored corpus/native
checks), formatting, strict all-target Clippy, 14 Python checks and all ten managed
WebSocket replay loopbacks. The complete eight-case Unity sweep passes images,
poses, authentic Go2, TUM RGB-D, recorded sensor-derived grids, authentic ROS scans
and markers, and authentic video. The Go2 sustained run observed 139 scene updates
and 18 camera uploads in 30 seconds; the RGB-D run retained 5 Hz depth and the video
run completed 164 frames. These are functional/resource checks, not device speed
claims. `scripts/verify-m2-renderers.py` reproduces the ordinary-file sweep; the
2.3 MP video corpus explicitly negotiates `max_video_px=2304000` for its two-native/
two-JPEG test. The product default remains 921600 and correctly uses JPEG fallback
for these larger sources. Legacy clients receive an explicit unsupported card for
active poses and resume compatible geometry after poses clear.

The fresh development-signed ARM64 IL2CPP APK is 94,504,429 bytes, SHA-256
`214854981617dc7c4dc8718a2c5e7259a2816950f0e3a0a5d2c94919f624ef30`.
Package checks verify signature, ABI, IL2CPP/native decoder, Android MediaCodec
classes, required image/pose geometry shaders, bounded TMP font atlas and notices;
Editor FFmpeg is excluded. Evidence and commit/tree bindings are retained in
external `Builds/{poses,images}/delivery-manifest.json`. Previous accepted artifacts
were archived before the integrated regression sweep.

Rich plots/logs and recorded blueprint layouts remain M2 software work. Authentic
positive finite marker lifetime and DELETEALL evidence is still missing. Physical
PICO execution, stereo, ergonomics and sustained device performance remain open.
The full M4–M7 roadmap remains authorized; staged external work is not counted as
implemented application behavior.

## Recorded grids, voxels and ROS replay (21 October)

Source, public-wire and Unity checks now pass for native GridMap, VoxelGridMap and
solid uniform voxel boxes. The corpus is derived from 93 original recorded DimOS
Go2 lidar frames through the recorded replay/mapping path. It contains 23 snapshots
and 1,778 genuine removed cells; generated sensor data is not used. External
`Builds/grids/verification.json` records 30 forward/reverse/repeated seeks, exact
GPU mesh/texture data, 30 raster and 41 voxel source-color pixel checks, changed and
removed bricks, shared immutable meshes, independent visibility and bounded replay.
Joint mesh/voxel/raster admission, static precedence, whole-cell coarsening and
texture epoch overlap are tested. Impossible topology or presence budgets reject
transactionally. Meshopt preserves material/UV/normal/color boundaries.

The unchanged MIT real-robot ROS recording provides 662 scans and 4,611 recorded
TF messages. Its original author's separately published base-to-laser calibration
is checksum-bound and explicitly marked supplemental, rather than recorded TF.
Seven public-wire and Unity seeks compare original registered rays, counts and
exact GPU payloads; source-only rendering verifies 3,326 geometry pixels. Original
header and receipt clocks remain distinct.

The unchanged CC-BY-4.0 EgoViz MCAP supplies 900 MarkerArray messages containing
1,332 ADD and 468 DELETE events. Fifteen source/wire/Unity cases verify positions,
full instance basis/scale/color, line endpoints/radii/colors, original lifecycle,
reverse identity and source visibility. Independent original-CDR checks found 246
invalid ADD geometries and invalid tracking samples. Invalid members produce named
cards and unavailable-frame tombstones while preserving valid siblings; DELETE
ignores irrelevant NaNs. The source-only production render verifies 87,383 pixels.
Unconverted channels keep topic/schema/rate/provenance cards. The pinned MCAP
importer has a private lens registry; the bounded local supplemental pass preserves
upstream lenses, source clocks and the same StoreId (see `rerun_xr_ingest/src/ros`).

Canonical GLB/glTF, OBJ/MTL and STL assets preserve immutable mesh resources,
materials and affine node placements. Independent managed/GPU checks cover full-u64
references, shared buffers, rank-two/sheared placements, reflected winding and
transformed bounds. Source labels and keypoint skeletons share clear/rate/annotation
handling; nearest-label selection recycles at most 200 TMP objects with bounded
plain text and one packaged Inter SDF atlas. These implementations support the
remaining general geometry feature; InstancePoses3D and complete capsule rendering
are still pending and are not marked accepted by the grid/ROS checks.

Portable verification: 191 Rust tests pass (12 environment/recording checks ignored
in the general run), strict workspace/all-target Clippy passes, 14 Python checks
pass, managed goldens/malformed-input tests pass, and all ten Rust-to-C# replay
loopbacks pass. The authentic server grid admission/reverse/hidden test also passes
separately. Go2's current Unity regression passes with 150 scene revisions and 13
completed camera images over 30 seconds. Authentic RGB-D and video regressions also
pass after integration. A fresh development-signed ARM64 IL2CPP package passes PICO
validation, signature/ABI/plugin checks, all four spatial shaders, the bounded Inter
atlas/mobile TMP shader and license inclusion. APK SHA-256:
`0dc5806c7d24e8882a020b90095d2a0376f78d37877aeac9b3f3cf44ec09ca7e`.
Commit-bound evidence is under external `Builds/grids/delivery-manifest.json` and
`Builds/ros/delivery-manifest.json`.

Authentic finite marker lifetimes and DELETEALL remain missing acceptance evidence.
An additional original physical Franka recording was inspected (46,119 Marker
events) and contains neither. Synthetic fixtures verify both lifecycle operations
without replacing the missing real-recording gate. Physical execution, stereo and
device performance remain unverified. Full M2 and M4–M7 remain open.

## Recorded video replay (20 October)

The unchanged CC-BY-4.0 EgoViz recording supplies four original H.264 streams,
450 frames each at 1920×1200. Source SHA-256:
`9855f15293e6d4f12c792ee275d2ebfe07d63c628946cc002006480a0c3d871a`.
MCAP receipt time selects the recording cursor; source protobuf timestamps remain
exact signed-i64 nanoseconds. Pinned upstream demux/keyframe indexing also covers
AssetVideo/VideoFrameReference, with independent MP4 B-frame and EOF regressions.
Source ingestion and immutable indexes are bounded and reused across subscriptions.

Minor-1 video negotiation supports H.264, H.265, AV1, VP8 and VP9. Source-shared
decoders use fresh seek epochs, preceding-keyframe delivery, source PTS selection,
consumption-based credits, bounded queues and cancellation of obsolete work.
Hidden views stop delivery; hiding one camera preserves other source decoders.
Unsupported codecs, negotiated size limits, decoder limits and current-generation
runtime failures select server JPEG fallback on the independent 5 Hz grid.
Transcoding runs outside the store lock, with one bounded host decoder job and a
bounded result cache. Texture budgets reserve native planes and pending fallback
frames before asynchronous delivery, preserving transactional request validation.

The Android AAR uses platform MediaCodec and stride/crop-aware ImageReader planes;
it includes no FFmpeg. The Editor backend uses local host FFmpeg. Both deliver
pooled Y/UV leases through the same production uGUI YUV shader, with BT.601/BT.709
full/limited conversion. Absent source color metadata is visibly marked inferred
and follows the pinned decoder’s BT.601 limited input semantics. Panels share
source decoders, textures and focus behavior. Paused loading waits for matching
scene cursor identity, source target PTS and the actually presented frame.

Authentic public-transport acceptance verifies every delivered encoded byte and
original timestamp, eight forward/reverse/repeated GOP seeks, independent views,
and two-native/two-JPEG fallback. Unity verifies exact original-frame NV12 hashes,
60 independent source-color GPU samples, all five codec backends, four color
standards, four simultaneously visible non-overlapping camera panels, panel
hide/reopen and 270 presented frames during 12 seconds of bounded
playback. Evidence: external `Builds/video/transport-verification.json`,
`video/verification.json`, `video/source-reference.json`, source-derived captures,
`video-decoder/codec-regressions/results.json` and `video-decoder/focused-final.log`.
Software acceptance passes 117 Rust tests (eight external/system corpus tests
separately gated), strict workspace/all-target Clippy, formatting, 14 Python tests,
managed malformed-input/credit/cursor checks and all ten managed replay loopbacks.
The fresh signed ARM64 IL2CPP APK is 94,184,807 bytes, SHA-256
`32599c2de727ceb9abc09d9f7cdab81a6b56ce03804089523b2b3eac99c3a69b`.
Signature/ABI/decoder classes/production shaders/notices pass package validation;
Editor FFmpeg is excluded. See external `Builds/video/delivery-manifest.json` for
the commit, tree and hashes of all evidence. Physical decoding, stereo, headset
throughput and thermal behavior remain unverified.

## Calibrated RGB-D replay software (20 October)

The authentic TUM fr3 sitting recording retains all 1,261 original RGB frames,
1,231 raw U16 depth frames and timestamps. The canonical conversion explicitly logs
RDF camera-local axes, published undistorted calibration and meter 5000; it omits
the trajectory. Source SHA-256: `dc1dbe7809823e5510effc0aba757c67d2843169a62b5ab0c67f067c257d43ed`.
All 2,492 source image hashes match the earlier retained conversion.

Negotiated minor-1 typed depth preserves original numeric bytes and selected source
pixels for all 11 SDK scalar types. Minor-0 encoders and fixtures remain unchanged.
Clouds and independent affine depth panels share immutable buffers; valid-block lower
medians preserve exact representative pixels. Current-cursor transforms/calibration
remain independent of source-sample RGB registration. Nearest original RGB within
34 ms colors each cloud using an explicit immutable image dependency. Cloud rates
follow both depth and image caps; panels retain 5 Hz. Four bounded snapshots per
source, pooled image resources and explicit seek cancellation prevent stale pairs.

All 12 pinned colormaps use the same shaders for panels/clouds. The independent
GPU oracle executes original upstream WGSL on Metal (98,880 palette components and
144 normalization cases). Production uGUI and indirect cloud pixel checks exercise
actual integer material bindings, opacity, legacy depth and typed source indices.
The mesh pixel test also checks production property-block overrides.

The public transport proof compares every delivered median/index with original PNGs
at 15 forward/repeated/reverse cursors across 42.56 seconds. Unity validates exact
GPU payloads, backprojection, original RGB pixels and actual cloud raster colors,
independent panel/3D visibility, hide/reopen and bounded 15-second playback: 88 scene
updates and 61 completed depth frames. Go2/M3 regression also passes (30 seconds,
123 scene revisions, 20 completed camera images).

The portable baseline passes 98 Rust tests (six corpus tests separately gated),
14 Python checks, ten Rust-to-C# fixture sessions and typed managed loopbacks. The
additional default-timeline regression passes: sensor `recording` takes precedence
over conversion `log_time`. Formatting and strict workspace Clippy pass. Evidence:
`Builds/rgbd/{transport-verification,verification}.json`, `Builds/rgbd/*.png`,
`Builds/rgbd-portable-final.log`, `Builds/rgbd-clippy-final.log`,
`Builds/rgbd-unity-real.log` and `Builds/rgbd-go2-regression.log`.

The feature delivery includes the fresh development-signed ARM64 IL2CPP APK
(94,137,350 bytes; SHA-256 `d4987f2ceebc4ef9a7c73074d72355a5d993a874c2d19a8c95ea14b0a16c8719`) and
shader/plugin/font/notice validation in `Builds/rgbd`, bound to the delivery tree
by its external `delivery-manifest.json`. Physical decoding, stereo and device
performance remain unverified. Broader M2 remains open; video is active next.

## M3 presentation software verification (20 October)

The authentic Go2 presentation runner passes the shared panel workspace, recorded
source density and physical workspace/lifecycle checks. The panels use pinned Inter
and JetBrains Mono fonts, upstream icons and four packaged license notices. Camera,
plots, browser and timeline share chrome, source-linked selection and nearest-surface
pointer capture. Tabs, restore-views and authoritative class-rate controls are tested.

Both source timelines contain 35,216 unique nonstatic rows. The negotiated histogram
preserves distinct row IDs at equal timestamps, deduplicates projected chunks and
uses exact integer bin boundaries. Portable tests cover malformed replacements,
source isolation, live growth and class-cap rollback.

The workspace includes a bounded map disc, loading/error chip, selection bounds,
interruptible motion, a persistent reduced-motion control and filtered grab/scale,
panel-title and wrist/controller paths. Before-render anchors follow the workspace
pose while floating panels retain room-space size. The runner asserts all initial
panels are inside the capture frustum and do not overlap, then exercises loading,
connection errors and reconnection through real local connections.

Evidence is on the SSD: `Builds/m3/verification.json`, `Builds/m3/*.png`,
`Builds/m3-unity-replay.log` and `Builds/m3-portable.log`. The final Editor run
includes a 30-second authentic Go2 replay with 136 scene revisions and 19 completed
camera images within bounded blob, texture, decode and instance residency. The
portable suite passes 82 Rust tests (five corpus tests ignored in the generic run),
14 Python tests and ten Rust-to-C# fixture sessions; formatting and strict Clippy pass.
Hardware refresh, stereo, ergonomics, thermal behavior and native decoder execution
remain explicit device gates.

The fresh development-signed ARM64 IL2CPP APK passes decoder/signature/ABI validation,
font and shader build inclusion, packaged notice/provenance hashes, application ID,
Internet permission and PICO project validation (zero required errors). Package:
`Builds/m3/rerun-xr-replay.apk`, 94,081,064 bytes; SHA-256
`3c87f4fa2cd4d6fa4cea98704bff9d42572b17ed5491403e3962b6a70076d6c7`.
Reports: `Builds/m3/package-verification.json`,
`Builds/m3/presentation-package-verification.json`, and `Builds/m3/delivery-manifest.json`.
Build log: `Builds/m3-android-build.log`.

**M3 software complete; hardware gates pending.** Continue with calibrated RGB-D,
then the remaining complete M2 features and full M4–M7 roadmap.

## Complete Go2 replay feature delivery (20 October)

Implemented G1–G6 together on `main`, with source extraction, negotiated wire formats,
portable readers, Unity rendering and pointer controls. The shared recording is used
unchanged; no generated sensor or command data replaces its streams.

- Camera: same-source JPEG panel, plane and frustum; calibrated focus, clear/restart,
  reverse seeks and immutable texture sharing across independent views.
- Costmap/spatial: real mesh UV texture, material/face semantics and GPU pixel checks;
  annotation palettes, signed/per-point radii, named coordinate frames, robot fill and
  wires, and solid instanced arrows with source/default sizing.
- Plots/workspace: four recorded scalar channels, indexed visible windows and min/max
  buckets, gap handling, separate command units, cursor markers, pan/zoom, blueprint
  container layout and a filtered, recycled 18-row entity browser.
- Playback: server clock, pause/play/speeds, indexed actual-update steps, sparse source
  activity markers, transactional budgets and generation-ordered blob history.
- Delivery: transport fragments assemble off the Unity context; completed frames apply
  on the owner. Pulls deduplicate with at most 256 outstanding blobs. Images finish one
  selected frame per source before selecting the newest, retaining the last completed
  texture and associated calibration. Pauses/seeks cancel obsolete work.

The full portable run passed 75 Rust tests (plus four separately executed authentic
recording tests), 14 Python tests and all ten Rust-to-C# fixture sessions. Managed
checks include an actual delayed-fragment WebSocket test proving bounded context
posts and owner-only scene/cache mutation. Formatting and strict Clippy pass.

Authentic transport checks cover 26 timestamps across the entire sparse extent,
repeated/reverse seeks, per-view visibility, actual-update steps, 0.5×/1×/2× playback,
instance reduction and transactional budget failure. Unity verifies actual source
textures, visible per-series traces, camera/browser visibility, map source controls,
plot pan/zoom and pointer focus. The final active-camera 30-second run completed 166 scene
revisions and 13 presented camera images within bounded residency. Throughput on a
physical PICO remains unverified.

The camera's 2,078 rows occupy only the first approximately 149 seconds. Later source
timestamps hold the last image; testing active camera updates uses the recorded early
interval, rather than assuming the final six-hour timeline segment contains frames.
All datasets, captures, reports and packages remain on the external SSD.

Current evidence: `Builds/go2/verification.json`, `Builds/go2/*.png`,
`Builds/go2-feature-transport-full-range-final.json`, `Builds/go2-portable-final.log`
and `Builds/go2-unity-replay-final.log`, plus a complete cold-server repeat in
`Builds/go2-unity-replay-cold.log`. The acceptance runner waits for a fresh
scene revision after each seek, including cold source startup.

The fresh development-signed Android ARM64 IL2CPP build passes package validation:
81,159,604 bytes; SHA-256
`061cc93445b9507f02af229e32d48716a7755df530425226c6770903a0af9a72`.
`Builds/go2/package-verification.json` verifies signature, ARM64-only libraries,
decoder exports/system dependencies, notices and generated IL2CPP call sites.
PICO/XR validation reports zero required errors and one API-selection recommendation.
Build log: `Builds/go2-android-build-final.log`; package:
`Builds/go2/rerun-xr-replay.apk`. Physical load/execution is unverified.

**Go2 replay software complete; hardware gates pending.** This closes the supplied
recording’s G1–G6 software delivery, not the full M2 catalogue or its RGB-D/ROS demos.
Historical upload-budget notes below are superseded: current aggregate allowance is
6 MiB/frame normally and below 2 MiB while manipulating; the image time guard remains.

Expansion limits outside the supplied recording remain: minor-1 encoded textures
above the decoder’s 16 MiB staging capacity need explicit admission/reduction, and
the fixed point arena can exhaust tile slots before the advertised 8M-point cap
on highly fragmented sources. Cover these in broader M2 texture admission and M4
scale/residency work; the Go2 camera, costmap and point set fit the measured limits.

## M0 local checkpoint

- Rust uses the exact Rerun 0.39.0 release commit, `da3164fcb09437b5b32375460a8626cd3f960ddd`. Those crates were not available as 0.39.0 on crates.io during setup, so the workspace pins the upstream Git revision and tracks Cargo.lock.
- `rerun-xr-read-path` creates a synthetic RRD with three entities at three times, reads latest-at point counts and hierarchical transforms, and uses upstream importers for file/HTTP/proxy sources.
- Six Rust tests cover changing counts and inherited poses, between-row latest-at queries, replay deduplication, malformed input, absent timelines, selective LazyStore loading, and equivalent file/HTTP ingestion. The lazy fixture loads one of five manifest chunks for `/world/b` at frame 10 and returns four points.
- Unity 6000.3.26f1 project uses URP 17.3, Vulkan, ARM64 IL2CPP, OpenXR single-pass rendering, MSAA 4×, PICO Full Space, hands and passthrough features. Configuration and build entry points are scripted.
- PICO Unity SDK 6.1.1 is installed from the full official distribution with a pinned SHA-256. `scripts/bootstrap-sdk.py` verifies the SSD and distribution and creates an ignored local SDK link. Native SDK libraries are excluded from Git.
- Platform probe records display/hand/passthrough capabilities, refresh rates, foveation caps, frame timings and mapped-buffer API results. It explicitly leaves direct GPU mapping unproven until driver/device evidence exists.
- On this M2 Mac, Burst compilation crashed in LLVM during Editor shutdown. Batch setup/build uses `--burst-disable-compilation`; this is a local build workaround and supplies no headset performance evidence.

This is a local checkpoint, not completion of all M0 exit criteria. Pending: live 0.32/0.39 proxy compatibility, MCAP and external LaserScan lens, downloaded public recording, mock DimOS click publication, and S2–S6 device measurements. Later local milestones may proceed while these gates remain open.

## Reproduce

```sh
scripts/dev check
scripts/bootstrap-sdk.py
scripts/dev run -- cargo test --manifest-path server/Cargo.toml -j 2
scripts/dev shell
# Inside that shell:
cargo run --manifest-path server/Cargo.toml -p rerun-xr-read-path -- fixture "$RERUN_XR_DATASETS/example.rrd"
exit
scripts/dev build unity --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.PlatformProbeBuild.Configure
# First-time PICO loader setup may request a compilation reload; repeat Configure.
scripts/dev build unity --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.PlatformProbeBuild.Android
```

Build logs and binaries live under external `Development/Builds`. The platform APK is `m0/rerun-xr-platform-probe.apk`. Install and launch with the project's Android SDK tools once a headset is available, then retrieve `Android/data/com.rerunxr.platformprobe/files/m0-platform.json` from device storage.

## M1 local replay checkpoint (20 October)

Implemented: authenticated loopback WebSocket server, bounded upstream snapshot/file/fixture modes, per-client paused cursor, root-space transforms, deterministic RateGrid, spatial point tiles, density reduction that retains every point entity, explicit reduction metadata, and transactional request validation. The portable netstandard2.1 C# package owns session I/O, atomic scene replacement, a visible-set-aware byte LRU, integer-precise timing and an analytic spring.

The Unity replay scene adds a persistent 128 MiB raw point arena, GPU frustum/point-budget compute passes and indirect point draws with shader dequantization. Uploads copy PNTS bytes and have a frame byte budget. Workspace appearance/disappearance and manipulation use spring targets. Desktop controls accept URL/token and cursor steps; controllers support grip manipulation, left primary-button visibility and right thumbstick scrubbing. Tracked hand pinches manipulate the map; a wrist-contact gesture toggles it. Wrist visuals, filtering and OS-gesture coexistence still need work and device review. The headset can receive URL/token via Android activity extras; pairing tokens are not saved in preferences.

Reproduce the portable integration checks:

```sh
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev build unity --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.WalkingSkeletonBuild.Android
```

Run the server with `scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --fixture`. Open `clients/unity/Assets/RerunXRUnityClient/Replay.unity` and enter the printed token in Play mode. Space toggles the workspace; arrow keys scrub. For a USB-connected Android headset:

```sh
adb reverse tcp:8787 tcp:8787
adb install -r "$RERUN_XR_BUILDS/m1/rerun-xr-replay.apk"
adb shell am start -n com.rerunxr.client/com.unity3d.player.UnityPlayerActivity \
  --es rerun_xr_url ws://127.0.0.1:8787/ws --es rerun_xr_token YOUR_SESSION_TOKEN
```

Run those Android commands inside `scripts/dev shell`, with the Unity Android SDK platform-tools directory on PATH.

Full M1 exit criteria remain open: QR scanning, solid Boxes3D and prefetch. Interactive timeline controls and hidden-view subscriptions were added in the later checkpoint below. Later local work is recorded below. There is no claim of measured headset refresh, stereo correctness, point-budget defaults, direct mapped-memory throughput or a Go2 demo. Live playback, other archetypes and later milestones remain pending. The [protocol](../PROTOCOL.md) lists the current supported subset.

Verified locally: 16 Rust tests, 9 storage-guard tests, portable C# golden/malformed-frame/cache/timing/motion assertions, and Rust-to-C# WebSocket integration passed. Unity Editor replay verification passed with three GPU-resident tiles and nonzero compute-generated indirect draw counts. The ARM64 IL2CPP/Vulkan APK rebuilt successfully with no point-shader errors; PICO/XR validation reports zero errors and one automatic-API-selection recommendation (the project pins API 35). Results: external `Builds/m1-unity-android-verified.log`, `Builds/m1-unity-replay-verification.log`, `Builds/m1/unity-replay-verification.json` and `Builds/m1/rerun-xr-replay.apk`. Unity's Quick Search indexer emitted an Editor startup exception; replay verification itself completed successfully.

## M2 initial robotics geometry checkpoint

Implemented: root-space LineStrips3D and wireframe Boxes3D (center, quaternion or axis-angle rotation, inherited transform, per-strip colors, uniform world/pixel radius). Other archetypes become visible diagnostics. Unsupported data on a point entity adds a diagnostic without replacing its points or duplicating its entity index. Recording metadata stays out of the visual tree, and diagnostics follow latest-at availability.

The portable client validates LINE headers, strip offsets and finite positions using an independent shared fixture. Unity keeps line buffers in a separate 32 MiB LRU owned by GpuResidency. Large line uploads are split across frames; incomplete buffers stay hidden until all bytes arrive. The combined point/line upload budgets are 2 MiB normally and 256 KiB during manipulation. Line vertices are expanded on the GPU. The initial scene fits before appearance; its lower bound sits at the workspace base. The status/timeline surface is world anchored and follows its own motion spring.

The robotics fixture contains three point entities, one trajectory, one box and an unsupported document. A later TextDocument on a point entity checks that unsupported-data diagnostics respect time without hiding points. The local verification script runs both fixture modes through Rust → WebSocket → C# and scrubs to frame 20.

```sh
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --robotics-fixture
# In another terminal:
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev build unity --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.WalkingSkeletonBuild.RoboticsAndroid
```

For Editor/GPU verification, run the fixture server on localhost:8787 with a token supplied through `RERUN_XR_TOKEN`, then use the same environment token inside `scripts/dev shell`:

```sh
RERUN_XR_VERIFY_ROBOTICS=1 scripts/dev unity -batchmode -buildTarget Android \
  --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run \
  -logFile "$RERUN_XR_BUILDS/m2-unity-robotics-verification.log"
```

Verification checks three resident point tiles, GPU-generated point draw counts, two complete LINE uploads containing 14 segments, the unsupported document, axis conversion, and a byte-for-byte chunked GPU upload. It saves `Builds/m2/unity-robotics-verification.json` and a settled mono capture at `Builds/m2/local-replay.png`. The desktop camera has a 90° field of view for the workspace fixture; actual headset projection remains runtime controlled.

This is a partial M2 checkpoint. Meshes, voxel maps, solid primitives/INST, POSE, pinholes/depth, labels, images/video, series/log panels, MCAP lenses and recorded blueprints remain pending. Auxiliary class rate caps, recursive clears, custom components without archetypes, network pairing and full device input/presentation remain open. M0 hardware gates and the full M1/M2 exit criteria have not been declared complete.

Verified: all 19 Rust tests and 9 storage tests pass; both C# integration fixtures pass, including frame-20 scrubbing and additional-archetype visibility. Cargo formatting and Clippy with warnings denied pass. Unity GPU verification, byte-exact chunked uploads and the settled mono capture pass. The final Android build succeeds, contains only ARM64 native libraries, includes IL2CPP and Internet permission, and reports zero required PICO/XR validation errors (one API-selection recommendation). The 91.3 MB APK is external `Builds/m2/rerun-xr-replay.apk`; build log: `Builds/m2-unity-android.log`. Temporary verification servers were stopped. No headset or robot result is inferred from these checks.

## Interactive timeline and hidden-view checkpoint

The floating panel now has previous/next controls, a draggable time rail, an exact integer cursor label, timeline switching and a hide button. A mouse, tracked right-controller trigger ray, right-hand pinch ray or direct index-finger contact uses the same panel hit handler. A captured timeline gesture prevents a simultaneous map grab. Controller and hand input paths compile; their tracking quality and ergonomics still require device checks.

The server owns the cursor. Pointer updates are coalesced to at most 10 requests per second, and the thumb follows time facts. Changing timelines starts at that timeline's range minimum. The portable range mapper preserves exact i64 endpoints and nanosecond epochs, including a full signed-i64 range.

After the workspace finishes hiding, the client unsubscribes view 0. The server acknowledges the subscription and skips scene extraction while hidden. Cursor facts can still advance; the last scene and its blobs remain available. Unity skips the 3D draws and disables the settled hidden canvas while retaining GPU buffers. Reopening subscribes the view and receives a new scene at the server cursor. Rendering tracks the applied scene revision so a newly received snapshot cannot be mistaken for a completed GPU upload.

Portable integration now tests hide → hidden scrub → show for both fixtures, checking that the hidden scene/cache remain intact and that reopening uses the current cursor. Unity verification cycles every fixture timeline, scrubs to frame 20 through the actual panel ray handler, hides through its button, checks the hidden subscription/canvas and retained scene/cache/GPU arena, and reopens. Enable this path with `RERUN_XR_VERIFY_TIMELINE=1` alongside the existing robotics verification environment. Results are saved to external `Builds/interaction/verification.json` and `Builds/interaction/local-replay.png`.

```sh
scripts/dev build unity --burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.WalkingSkeletonBuild.InteractionAndroid
```

The updated APK is external `Builds/interaction/rerun-xr-replay.apk`. Hardware validation, playback, QR scanning, prefetch and the other M2 data classes remain open. The original M0–M7 exit criteria remain unchanged.

Verified at this checkpoint: 20 Rust tests, 9 storage tests and both portable C# integration fixtures pass; Clippy with warnings denied passes. The Unity interaction/GPU check passes, including a disabled hidden canvas and retained buffers. The final 91.3 MB ARM64 IL2CPP APK builds with zero required PICO/XR validation errors and one API-selection recommendation. Build log: external `Builds/interaction-unity-android.log`.

## Rate-grid replay correctness

A regression reproduced stale points after a recursive clear between sampling boundaries. Rerun's query cache already handles clears; the older sample query bypassed a clear at the actual cursor. Point extraction now checks actual-cursor visibility before sampling. When data restarts after a clear, the first post-clear row starts a deterministic sample lifetime until the next regular grid boundary. New entities also appear from their first row rather than waiting for a complete grid cell. Static points retain Rerun's precedence over temporal data and clears and keep a zero source update rate.

Regression coverage includes flat versus recursive clears, clearing a parent or its child, post-clear data, reverse scrubbing, temporal sampling, repeated queries in one grid cell, first appearance, static data and re-logging later at the same timestamp as a clear. The wire layout and Unity client are unchanged by this host-side fix; it works with the interaction APK above. This closes the sampled Points3D Clear-archetype gap; lines and boxes already query the actual cursor. It does not add live ingest or the remaining archetypes.

Verified: all 26 Rust tests pass, including six new replay regressions. Formatting and Clippy with warnings denied pass. The full local verifier also passed both Rust-to-C# fixture integrations and the nine storage tests after the extraction change.

## M2 colored mesh checkpoint

Mesh3D now travels from the pinned Rerun query engine through MESH blobs to Unity. Supported: indexed/non-indexed triangles, inherited root-space transforms, uniform or per-vertex RGBA8, and a uniform albedo factor multiplied in linear color space. Clears, reverse scrubs and geometry updates use exact latest-at queries. The renderer is explicitly unlit and double-sided; normals are unused. Texture/UV/class-color data and single-sided face modes show diagnostics. This adds colored costmap-style surfaces, while textured DimOS costmaps remain pending.

`max_triangles` defaults to 2,000,000 and accepts 1–2,000,000. Allocation retains at least one triangle per nonempty mesh; an insufficient budget rolls back the request. Deterministic evenly spaced triangle subsampling compacts vertices and reports source/delivered triangle counts and a reduction badge. This preview can leave holes: topology-preserving simplification remains open.

GpuResidency owns a separate 64 MiB mesh LRU and copies aligned wire bytes incrementally. Partial uploads stay hidden. Combined point/line/mesh upload caps remain 2 MiB normally and 256 KiB during manipulation. The shader pulls indices and colored vertices directly from raw buffers, including 32-bit indices. This is a local alternative to the planned MeshData path, without colliders/picking or instance poses. GPU memory limits and upload throughput still require headset measurement.

```sh
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --mesh-fixture
# In another terminal:
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev build unity --burst-disable-compilation \
  -executeMethod RerunXR.Spikes.Editor.WalkingSkeletonBuild.MeshAndroid
```

The mesh fixture includes three point entities and two meshes. A clear at frame 5 hides the costmap until it is logged again at frame 10; frame 20 changes its geometry. Shared independent MESH bytes exercise counts, bounds, alpha, 64-bit identities, truncation, invalid indices and non-finite positions in both Rust and C#. The local verifier runs all three fixtures through WebSocket replay and checks mesh reduction, failed-budget rollback and hidden-view retention.

With the mesh server on localhost:8787 and the same `RERUN_XR_TOKEN` in the Editor environment:

```sh
RERUN_XR_VERIFY_MESHES=1 RERUN_XR_VERIFY_TIMELINE=1 scripts/dev unity \
  -batchmode -buildTarget Android --burst-disable-compilation \
  -executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run \
  -logFile "$RERUN_XR_BUILDS/meshes-unity-interaction-verification.log"
```

This verifies three point tiles, two mesh blobs, three triangles, exact GPU bytes, hidden partial uploads, a rendered capture containing the expected vertex colors, timeline switching, frame-20 pointer scrubbing and hide/show retention. Results and the mono capture are external `Builds/meshes/verification.json` and `Builds/meshes/local-replay.png`. The Android output path is `Builds/meshes/rerun-xr-replay.apk`.

M2 remains partial. Images, pinholes/depth, textured meshes, voxel/grid maps, solid instances/poses, labels/arrows/skeletons, plots/log panels, video, MCAP lenses and recorded blueprints remain open, alongside auxiliary rate caps and all original demo/device gates.

Verified: 29 Rust tests, nine storage tests and all three portable C# replay integrations pass. Cargo formatting and Clippy with warnings denied pass. Unity mesh/GPU/color and timeline interaction checks pass, including byte-exact chunked LINE and MESH uploads. The final 91.3 MB Android APK builds successfully with ARM64-only native libraries, IL2CPP, Internet permission and a valid APK signature. PICO/XR validation reports zero required errors and one API-selection recommendation. Build log: external `Builds/meshes-unity-android.log`; APK checks: `Builds/meshes/apk-verification.json`. The temporary fixture server was stopped. No headset performance, stereo or robot result is inferred.

## M2 calibrated depth and pinhole checkpoint

Raw U16 DepthImage now replays as a calibrated 3D cloud, with pinhole frustums and camera metadata. Camera poses combine inherited transforms, local transforms logged alongside the pinhole, and camera axes. World depth is `raw / meter`; logged color ranges are converted from source units. Turbo and Grayscale are supported. Zero pixels never produce geometry. The implementation follows the pinned Rerun renderer's integer-pixel convention, without adding a half-pixel offset.

Points and depth now share the existing deterministic sampling implementation, including first appearance, static precedence, flat/recursive clears, post-clear lifetimes and reverse scrubbing. Depth defaults to a 5 Hz cap and accepts integer 1–5 Hz requests; the source/delivered rates and sampled time are reported. `max_depth_px` defaults to 76,800 per image. Integer-stride reduction adjusts the focal lengths and principal point; if the grid misses every valid depth, its origin shifts to retain a valid ray. Invalid or unsupported calibration/data produces a visible diagnostic.

Unity uploads aligned DPTH bytes into a separate 16 MiB LRU owned by GpuResidency. The GPU reads packed U16 samples directly, back-projects them and draws one indirect quad pass per cloud. This initial packed-buffer path precedes the planned R16 texture implementation. Uploads are incremental and hidden until complete. All four geometry classes share the existing 2 MiB/256 KiB frame upload caps. Depth and PNTS also share the visible-point limit: depth can reserve at most half when point tiles are visible, and point LOD receives the remainder. Per-entity draw argument buffers are retained for visible clouds and released when no longer referenced.

The fixture has three point entities, a camera frustum and a changing 64×48 depth image. Its source is 30 Hz on the conventional sequence clock, delivered at 5 Hz; a clear at frame 4 tests immediate removal and the first post-clear row at frame 5. Additional tests cover a sparse one-pixel preview, alternate camera axes, a local camera translation, static depth across a temporal clear, unsupported numeric formats, missing cameras and additional archetypes.

```sh
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --depth-fixture
# In another terminal:
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev build unity --burst-disable-compilation \
  -executeMethod RerunXR.Spikes.Editor.WalkingSkeletonBuild.DepthAndroid
```

For Editor verification, provide the same `RERUN_XR_TOKEN` as the fixture server on localhost:8787:

```sh
RERUN_XR_VERIFY_DEPTH=1 RERUN_XR_VERIFY_TIMELINE=1 scripts/dev unity \
  -batchmode -buildTarget Android --burst-disable-compilation \
  -executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run \
  -logFile "$RERUN_XR_BUILDS/depth-unity-verification.log"
```

The shared independent DPTH fixture tests odd-width padding, malformed buffers and meter values in Rust and C#. Unity checks byte-exact chunked uploads, compares GPU back-projection with independently calculated coordinates, checks zero suppression, and renders the expected depth colors. The replay check verifies eight frustum segments, 3,072 depth samples, shared point budgeting under a 1,000-point cap, timeline cycling, pointer scrubbing and hide/show. Results: external `Builds/depth/verification.json` and `Builds/depth/local-replay.png`. The Android output is `Builds/depth/rerun-xr-replay.apk`.

This remains a partial M2 checkpoint. RGB/image panels and registered color, encoded and non-U16 depth, other colormaps, skewed/nested pinholes, explicit frame archetypes, 2D image transforms, picking and image↔panel linking remain open. Depth and pinhole must currently be separate parent/child entities with matching source resolutions. Device throughput, stereo/input validation, and the original RGB-D/Go2/ROS demo gates remain unverified. The broad M2 view/layout work and earlier M0/M1 gaps remain open.

Verified: 34 Rust tests, nine storage tests and all four Rust→C# replay fixtures pass. Cargo formatting and Clippy with warnings denied pass. The Unity calibration/GPU/color/shared-budget/timeline checks pass. The final 91.3 MB Android APK builds successfully and passes signature, ARM64-only, IL2CPP and Internet-permission checks. PICO/XR validation reports zero required errors and one API-selection recommendation. Logs: external `Builds/depth-portable-verification.log`, `Builds/depth-unity-verification.log` and `Builds/depth-unity-android.log`; APK details: `Builds/depth/apk-verification.json`. The temporary fixture server was stopped. These are local results, without headset or robot validation.

## M2 raw image panel checkpoint

Raw U8 luminance, RGB and RGBA images now replay through IMG blobs into standalone world-space image panels. The server caps images at 10 Hz, samples deterministically across clears and reverse scrubs, converts to straight-alpha sRGB RGBA8, and applies bounded integer-box reduction. Default image budget is 921,600 pixels, with a 16,777,216-pixel visible texture limit and at most 16 panels. Insufficient total texture budgets reject the request transactionally; automatic total-budget distribution remains open.

Unity uploads rows through a small staging texture into a bounded RenderTexture LRU. Incomplete textures stay hidden. Completed textures survive hide/reopen and are shared by blob identity. Panels preserve aspect ratio and top-down image orientation, multiply logged opacity with the workspace fade, and show entity/rate captions. A two-column auto layout places them above the geometry at a readable world size. A screenshot review caught overlap caused by the XR scale factor; spacing/sizing were corrected and the capture check now requires equally visible red and green quadrants.

Combined PNTS/LINE/MESH/DPTH/IMG payload uploads remain bounded to 2 MiB/frame or 256 KiB while manipulating, preserving enough PNTS allowance for one maximum-sized tile. These are byte limits, not device frame-time measurements. The row-copy path has local Metal GPU evidence; Android Vulkan throughput and stereo presentation still require a headset.

Verification:

- 37 Rust tests and nine storage-guard tests; formatting and Clippy with warnings denied. Rust assertions include RGB expansion and alpha-weighted reduction.
- Portable C# golden-frame/malformed-layout assertions and five Rust→WebSocket→C# fixtures. Image assertions cover source pixels/alpha, static luminance, 10 Hz sampling, size/rate changes, clear/restart/reverse scrub, invalid-budget rollback and hidden-scene/cache retention.
- Unity GPU readback matches every RGBA byte, including alpha, after row-chunked uploads. A partial image stays hidden and a cached image uploads zero additional bytes.
- Unity render capture verifies red/green/blue orientation and panel overlap. Pointer timeline cycling, frame-20 scrubbing, hide/reopen and image texture identity are checked together.

Reproduce portable checks:

```sh
scripts/dev run -- python3 scripts/verify-local.py
scripts/dev run -- cargo fmt --manifest-path server/Cargo.toml --all --check
scripts/dev run -- cargo clippy --manifest-path server/Cargo.toml --workspace --all-targets -j 2 -- -D warnings
```

Start `--image-fixture` with a test token, then run Editor verification with `RERUN_XR_VERIFY_IMAGES=1 RERUN_XR_VERIFY_TIMELINE=1` and `-executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run`, using the same commands and local Burst workaround as the depth checkpoint. Use `WalkingSkeletonBuild.ImageAndroid` to build `Builds/images/rerun-xr-replay.apk`. Local artifacts: `Builds/images/local-replay.png`, `Builds/images/verification.json`, and `Builds/images-*-verification.log` / `images-unity-android.log`.

M2 and every original M0–M7 exit gate remain open. This slice supports raw U8 images and nearest filtering only. Other pixel formats, image-plane/frustum linking, calibrated RGB-D registration, overlays/draw order, independent image-panel controls and the full RGB-D demo remain pending. The overall 15–20% scope estimate remains approximate.

The Android image checkpoint builds successfully: 91,348,869 bytes, ARM64 only, IL2CPP present, Internet permission and APK signature v2 verified. PICO/XR validation has zero required errors and one API-selection recommendation. APK details are in `Builds/images/apk-verification.json`. These remain local build results without headset or robot evidence.

The existing depth/frustum/shared-point-budget/timeline Unity verification also passes with the new combined upload allocation (`Builds/images-depth-regression.log`). Temporary fixture servers were stopped after verification.

## M2 encoded JPEG/PNG panel checkpoint

JPEG and PNG `EncodedImage` rows now replay through the same IMG blobs and standalone panels as raw images. Format 1 is JPEG and format 2 is PNG. Format 4 remains byte-identical sRGB RGBA8. Format 3 and every other format stay rejected. A container passes through when each side is 1–4096, the pixel count is within the image budget, and the container is at most 4 MiB. Larger images are decoded, reduced with the existing integer-box premultiplied sRGB average, and re-encoded: opaque results as baseline JPEG, results that still have non-opaque alpha as PNG. The WebSocket frame cap is 4 MiB plus the 24-byte header and 8-byte IMG prefix, so a full-budget RGBA frame and a maximum pass-through container both fit. Containers above 4 MiB are re-encoded rather than split.

`--encoded-image-fixture` keeps the three point entities and adds a static alpha PNG, a static quadrant JPEG, a 30 Hz JPEG cleared at frame 4, and one unsupported media type. At the initial cursor the scene has 7 entities. A nonzero draw order stays `kind:"image"` and sets the existing reason; it is not applied. Only nearest filtering is implemented. An entity that logs both `Image` and `EncodedImage` is one diagnostic. Panels are still standalone. Camera image planes, frustum linking and RGB-D registration are not in this slice.

Unity decodes each JPEG or PNG once on the main thread with `ImageConversion.LoadImage`, checks the decoded size, and keeps the existing chunked RGBA upload. The PNG alpha fixture matches the decoded buffer exactly, including the GPU readback. JPEG DCT is not pixel-exact; the capture checks quadrant orientation with a color tolerance. The brief's off-thread `libturbojpeg.so` path remains pending. Headset JPEG throughput is unmeasured.

Verification:

- 40 Rust tests and nine storage-guard tests; formatting and Clippy with warnings denied. Rust assertions cover pass-through bytes, PNG alpha, over-budget re-encode, unsupported media type, clear/restart/reverse scrub and the draw-order diagnostic.
- Portable C# golden JPEG/PNG frames and malformed layouts, plus six Rust→WebSocket→C# fixtures. The encoded fixture checks 10 Hz sampling, in-budget pass-through, pixel-budget re-encode, clear/restart, invalid-budget rollback and hidden-scene cache retention.
- Unity batch verification with `RERUN_XR_VERIFY_ENCODED_IMAGES=1` and `RERUN_XR_VERIFY_TIMELINE=1` expects 7 entities, does not use the raw `ImageVerification.Ready` check, and writes `Builds/encoded-images/verification.json` and `Builds/encoded-images/local-replay.png`. Log: `Builds/encoded-images-unity-verification.log`.

Reproduce:

```sh
scripts/dev run -- cargo test --manifest-path server/Cargo.toml -j 2
scripts/dev run -- python3 scripts/verify-local.py
```

Start `--encoded-image-fixture` with a test token, then run Editor verification with `RERUN_XR_VERIFY_ENCODED_IMAGES=1 RERUN_XR_VERIFY_TIMELINE=1` and `-executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run`, using `--burst-disable-compilation`. `WalkingSkeletonBuild.EncodedImageAndroid` is the Android build entry and writes into `Builds/encoded-images`. This checkpoint did not build that APK. The temporary fixture server was stopped. These are local results, without headset or robot validation.

## M2 camera image plane checkpoint

A child image under a usable pinhole now keeps its floating panel and also draws on that camera's image-plane rectangle. The corners are the four frustum corners already produced by `world()`: pixels `(0,0)`, `(w,0)`, `(w,h)`, `(0,h)` at the ancestor pinhole's logged resolution and image-plane distance. They use the exact paused cursor. The texture keeps the image's 10 Hz sample. Scene JSON adds `params.camera_path` and `params.image_plane` on the image, and `image_entity_idx` on that pinhole record. `projection.image_plane_distance` is stored when the frustum is built. There is no new blob.

An image with no ancestor pinhole stays a standalone panel. `--image-fixture` and `--encoded-image-fixture` are unchanged. Skew, nested pinholes and a 2D transform below the camera keep the panel, set `params.reason`, and do not invent a plane. `Pinhole` together with `Image` or `EncodedImage` on one entity stays the existing diagnostic. The supported shape is a child, such as `camera/image`.

Unity draws one unlit double-sided quad from the panel texture once the upload is complete. The top image row lies on the `(0,0)–(w,0)` edge. Nearest filtering is unchanged. Quad opacity is the logged image opacity times the workspace fade. The four corners join the workspace fit. The floating panel still exists. Registration of depth color is still pending, and headset placement is unmeasured.

`--camera-image-fixture` conflicts with `--file`, `--connect` and every other fixture flag. It keeps the three point entities, adds one pinhole and one child quadrant JPEG, and has no depth cloud. At the initial cursor the scene has 5 entities.

Verification:

- 42 Rust tests and nine storage-guard tests; formatting and Clippy with warnings denied. Rust assertions match the four corners to `world()` and to the frustum strips, keep a camera-less image without a plane, and keep a skewed ancestor's panel without inventing a plane. A 2×2 image under an 8×4 pinhole uses the pinhole rectangle.
- Portable C# checks cover `camera_path`, the four corners and the pinhole image index. `scripts/verify-local.py` now runs seven Rust→WebSocket→C# fixtures.
- Unity batch verification with `RERUN_XR_VERIFY_CAMERA_IMAGES=1` and `RERUN_XR_VERIFY_TIMELINE=1` expects 5 entities, does not call `ImageVerification.Ready`, and writes `Builds/camera-images/verification.json` and `Builds/camera-images/local-replay.png`. The capture hides the panel and checks quadrant orientation on the plane. The panel and the plane share one texture. Log: `Builds/camera-images-unity-verification.log`.

Reproduce:

```sh
scripts/dev run -- cargo test --manifest-path server/Cargo.toml -j 2
scripts/dev run -- python3 scripts/verify-local.py
```

Start `--camera-image-fixture` with a test token, then run Editor verification with `RERUN_XR_VERIFY_CAMERA_IMAGES=1 RERUN_XR_VERIFY_TIMELINE=1` and `-executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run`, using `--burst-disable-compilation`. `WalkingSkeletonBuild.CameraImageAndroid` is the Android build entry and writes into `Builds/camera-images`. This checkpoint did not build that APK. The temporary fixture server was stopped. These are local results, without headset or robot validation.

## M2 RGB-D color registration checkpoint

A depth cloud whose `camera_path` matches a camera-child image now samples that image on the GPU. The link is `params.color_entity_idx` on the depth entity, the first image in sorted entity-path order that shares the camera. There is no new blob. A delivered depth pixel `(x,y)` is source pixel `sample_origin + (x,y) * sample_stride`, stored on the existing projection as `source_resolution`, `sample_origin` and `sample_stride`. The headset samples the image texture at the center of that source pixel with nearest filtering. The depth sample stays on its 5 Hz grid and the image stays on its 10 Hz grid. A cleared image, or a texture that is not ready, leaves the cloud on Turbo or Grayscale. A cleared depth hides the cloud and leaves the image. The floating panel and the image plane both remain.

`--rgbd-fixture` conflicts with `--file`, `--connect` and every other fixture flag. It uses the depth fixture layout plus a static RGBA quadrant image at `world/camera/color`. At the initial cursor the scene has 6 entities. Frame 4 clears the depth and keeps the color image.

Verification:

- 43 Rust tests and nine storage-guard tests; formatting and Clippy with warnings denied. The new assertion checks full-resolution and stride-2 source pixels, and that clearing the depth leaves the color image.
- Portable C# checks cover the shared camera path, color index, source stride and resolution, the image-plane corners, and the frame-4 clear. `scripts/verify-local.py` now runs eight Rust→WebSocket→C# fixtures.
- Unity batch verification with `RERUN_XR_VERIFY_RGBD=1` and `RERUN_XR_VERIFY_TIMELINE=1` expects 6 entities, does not call `ImageVerification.Ready`, and writes `Builds/rgbd/verification.json` and `Builds/rgbd/local-replay.png`. The capture hides the panel and the image plane, then checks red, green and blue on the depth cloud. The cloud and the panel share one texture. Log: `Builds/rgbd-unity-verification.log`.

Reproduce:

```sh
scripts/dev run -- cargo test --manifest-path server/Cargo.toml -j 2
scripts/dev run -- python3 scripts/verify-local.py
```

Start `--rgbd-fixture` with a test token, then run Editor verification with `RERUN_XR_VERIFY_RGBD=1 RERUN_XR_VERIFY_TIMELINE=1` and `-executeMethod RerunXR.Spikes.Editor.ReplayVerification.Run`, using `--burst-disable-compilation`. `WalkingSkeletonBuild.RgbdAndroid` is the Android build entry and writes into `Builds/rgbd`. This checkpoint did not build that APK. The temporary fixture server was stopped. These are local results, without headset or robot validation. Encoded depth, other colormaps, look-through cameras and same-entity `Pinhole` plus image remain pending.


## Corrective audit milestone — 20 October 2026

The five findings in [the implementation audit](IMPLEMENTATION_AUDIT_2026-10-20.md)
are corrected locally. The audit describes the original revision; its reproduction
results remain historical evidence, not current expected behavior.

- Failed image blobs settle with entity-specific diagnostics and remain terminal until
  session reset. Valid peers render. Textures are allocated only after worker success;
  failure, cancellation, eviction, reset and destruction have explicit cleanup.
- JPEG/PNG decode now runs through pinned libjpeg-turbo/libpng native plugins on one
  worker, with two waiting jobs and 16 MiB reserved decoded/staging capacity. Old jobs
  are cancelled by required-set identity and session generation; an active obsolete
  native decode completes, then discards its result. Queue saturation defers admission.
  Uploaded buffers and encoded resource references are released. macOS ARM64 Editor
  and Android ARM64 binaries, reproducible build source and licenses are included.
- Upload scheduling preserves 32/256 KiB allowances and adds a configurable 1 ms
  deadline before allocations and bounded row chunks. Zero upload allowance performs
  no GPU allocation or upload. Timing and occupancy counters are public. The deadline
  gates starting work; an in-progress driver call can exceed it.
- Image-plane depth/coverage now matches geometry: no blending, MSAA alpha-to-coverage,
  and explicit zero discard. Owned plane meshes are destroyed centrally. Ordinary
  workspace hide/reopen retains completed resources.
- Points retain positions/colors and explicitly report ignored radii, labels, class IDs,
  keypoint IDs and show-label fields. Diagnostics name the 0.01 m world-space fallback.
  Per-point and screen-space radius rendering remains future work.

Permanent verification and local evidence (external `Builds/corrective-*`):

- Portable verifier passes: 44 Rust tests, 12 Python checks (including native ABI),
  standalone managed queue assertions and all eight Rust/WebSocket/C# replay fixtures.
  Formatting and workspace/all-target Clippy with warnings denied pass.
- Native ABI checks compare exact top-first PNG RGBA/alpha, JPEG alpha, every truncated
  fixture, actual/header dimension mismatch, undersized output and canary boundaries,
  and a generated 1280×720 maximum-size image. Queue tests cover one worker, saturation,
  stale scrub results, active reset with reused blob IDs, terminal failure and staging caps.
- `CorrectiveVerification.Run` passes mixed malformed PNG/JPEG with a valid peer,
  repeated failed applies, zero-byte allocation checks, and five create/remove/reset
  lifetimes. Native texture and owned mesh counts return to baseline after player-frame
  deferred destruction. MSAA4 zero/full/partial alpha and opacity fades pass over the
  actual Points, Meshes and Depth shaders. Measured background green is 1.0 at zero
  coverage and approximately 0.737 at half coverage after sRGB readback. A permanent
  maximum-size Unity fixture uploads 3,686,400 bytes under the 32 KiB allowance and
  1 ms deadline, releases staging, and records about 0.30 ms peak apply in this local
  run. This is workstation evidence, not a PICO timing measurement.
- All three Cursor replay scenarios pass through the permanent
  `scripts/verify-image-replays.py`: encoded images, camera planes and RGB-D, each with
  timeline cycling, frame-20 pointer scrub, hide/reopen and retained caches.

Reproduce native builds with `scripts/dev run -- python3 scripts/build-image-decoder.py`;
run portable checks with `scripts/dev run -- python3 scripts/verify-local.py`. Run
`RerunXR.Spikes.Editor.CorrectiveVerification.Run` through guarded Unity batch mode,
then `scripts/dev run -- python3 scripts/verify-image-replays.py`. Build the player
with `WalkingSkeletonBuild.RgbdAndroid`; Configure includes the native plugins and
image-plane material/shader references. See [native build details](../native/image_decoder/README.md).

A fresh Android ARM64 IL2CPP APK builds successfully (65,966,757 bytes), including
the complete decoder notices in StreamingAssets. Package inspection finds the stripped ARM64 decoder, exported
`rx_decode`, only system `libm`/`libdl`/`libc` dependencies, and the generated
`RerunXRClient.cpp` P/Invoke call site. `scripts/verify-android-decoder.py` records
this evidence and explicitly marks runtime loading unverified.

No Android/PICO device is connected (`adb devices` is empty). IL2CPP runtime decoder
loading, PICO Vulkan stereo, sustained loads, frame timing and thermal acceptance
remain hardware verification. This corrective milestone does not close the full image
or M2 exit gate. Known Unity Quick Search startup exceptions remain unrelated to the
passing product checks.


## M2 depth formats and median reduction — 20 October 2026

Depth replay now accepts raw grayscale U8/U16/F32 and `EncodedDepthImage`
PNG U8/U16, single-image grayscale TIFF U8/U16/F32, and ROS compressedDepth
RVL (integer and inverse-depth variants). All decode happens on the server.
The pinned Rerun RVL decoder and pinned Rust PNG/TIFF dependencies are used.
PNG/TIFF signatures are sniffed without media type; RVL requires an explicit
`application/rvl`. Conflicting media types, malformed containers, unsupported
TIFF layouts, invalid meters and unrepresentable positive depths produce
entity diagnostics while valid peers remain available.

Encoded/raw buffers and decoded source/normalized buffers are capped at 64 MiB.
Dimensions and decoded sizes are checked before pixel allocation; codecs have
allocation limits. TIFF retains its stricter initial 1 MiB IFD-value limit.
DPTH format 1 and all existing wire, residency and upload limits remain unchanged.
Integer samples preserve source values and meter (default 1000). Floating samples
apply the source meter before conversion to U16 millimeters with meter 1000;
nonfinite/nonpositive samples become zero. Positive samples that cannot round into
1–65535 millimeters are diagnosed rather than clamped. Scene params expose source
format/meter, output quantization step, source invalid-sample count and reduction
method. Logged depth color ranges retain source units before meter conversion.

Budget-derived square blocks now select the lower median of valid depths.
Partial edges participate and empty blocks produce zero. Stride 1 is unchanged.
Each block anchors at its top-left source pixel; intrinsics divide by stride and
RGB-D samples that same anchor. The shifted-grid fallback has been removed.
Bounds use the delivered valid samples. Depth and image rate grids stay independent.

Validation completed locally:

- Portable verifier passes: 50 Rust tests, 12 Python checks, managed client checks
  and all nine Rust/WebSocket/C# fixtures, including `--depth-formats-fixture`.
  Independent Python struct/zlib fixtures cover both PNG depths, TIFF U8/U16/F32,
  both RVL variants and fractional F32. Tests assert bytes, units, quantization,
  projection, malformed/truncated containers, size limits, format conflicts,
  mixed valid/invalid entities, median outliers/holes/even counts/partial edges,
  sparse/all-invalid images, clears and reverse scrubbing.
- Rust formatting and Clippy with `--all-targets -- -D warnings` pass.
- Unity depth, raw images, encoded images, camera images and RGB-D regressions pass.
  The new depth-format RGB-D replay also passes: 3072 source pixels reduce to 768,
  with stride 2, registered rendered colors, independent rate grids, clear and reverse
  scrub checks, pointer timeline interaction, and hide/reopen resource retention.
- A fresh Android ARM64 IL2CPP APK builds successfully: 65,968,927 bytes, packaged
  native image decoder and notices, generated IL2CPP native call site, Internet
  permission and APK signature v2 verified. PICO/XR validation reports zero required
  errors and one recommendation. Build-generated scene changes were discarded.

Reproduce portable checks with `scripts/dev run -- python3 scripts/verify-local.py`.
Run all six Unity scenarios with `scripts/dev run -- python3 scripts/verify-image-replays.py`;
`--only depth raw depth-formats` selects the new/relevant checks. The format fixture
cycles PNG, TIFF and RVL through one depth entity, with temporal color images.
Use `WalkingSkeletonBuild.RgbdAndroid` for the unchanged DPTH client build.
The replay harness allows sixty seconds for server readiness during cold/concurrent
builds. Local evidence is under external `Builds/depth-formats-*` and
`Builds/corrective-{depth,raw,encoded,camera,rgbd,depth-formats}-replay.log`.
The reduced render and report are `Builds/depth-formats/local-replay.png` and
`Builds/depth-formats/verification.json`; the APK is `Builds/rgbd/rerun-xr-replay.apk`.

No Android/PICO device is connected (`adb devices` is empty). Runtime loading,
PICO stereo and sustained performance remain pending device verification.
Other colormaps, same-entity pinholes, arbitrary calibration, depth panels and
look-through interaction remain subsequent work. This does not close the M2 exit gate.


## M2 wire, view identity and authentic corpus checkpoint — 20 October 2026

M2 remains incomplete. The [full checklist](M2_CHECKLIST.md) is the persistent
implementation/automation/recording/hardware acceptance record; no milestone
scope has been reduced. The top-level summaries now include the previously
completed raw and PNG/TIFF/RVL depth-format milestone.

Implemented in this checkpoint:

- Fixed-layout INST (44-byte records), POSE (40-byte records), SERS envelopes and
  optional bands, and VSMP source-PTS payloads have typed Rust encoders/readers and
  portable C# readers. Independent Python struct goldens and malformed cases cover
  flags, padding, counts, truncation, nonfinite values, quaternion validity, ordered
  bands/times and exact signed-i64 timestamps. Existing minor-0 layouts/goldens
  remain unchanged. New spatial/plot/video extraction and rendering, and negotiated
  minor-1 extensions, remain pending. VSMP is explicitly rejected without a decoder
  session rather than accumulating in the ordinary blob cache.
- Scene snapshots, image-panel instances and depth draw buffers use
  `(view_id, entity_idx)` identity. Blobs and decoded image resources stay keyed by
  content ID. Managed checks cover two views referencing one source/blob, removal
  of one view and atomic duplicate-key rejection. Multi-view subscription delivery
  and PanelLayout remain pending.
- LineStrips3D/wire Boxes3D and Mesh3D now use the shared deterministic sampling and
  clear-lifetime logic. Geometry uses the point cap; meshes default to 2 Hz and may
  be lowered to 1 Hz. Source/delivered rates and sampled times are reported, including
  rate decimation. Static data retains precedence. Tests cover recursive clears
  between grid boundaries, first post-clear rows, reverse seeks, independent class
  grids and transactional mesh-budget rollback. With the mesh cap enabled,
  `min_rates` now accepts 1–2 Hz. Cursor transforms still use exact paused queries.
- Authentic recordings and conversions are on the SSD, with provenance in
  [recordings/m2.json](recordings/m2.json). The user-supplied Go2 RRD includes camera,
  recorded cmd_vel/odom scalar channels, map and textured costmap. The separate
  read-only `go2_short.db` inventory records 855 color images, 461 scans, 1122 odometry
  poses and 108 embedded images; replay export preserves these counts via DimOS's
  ReplayStream and message logging conversion. Source hashes are unchanged.
- Official TUM fr3 sitting_xyz data was acquired and converted with all 1261 RGB
  and 1231 depth timestamps and its published calibration. Exporters close the RRD
  sink before calculating final output hashes. The transport probe checks real
  server blob delivery, source-depth medians, units, rates, repeated/reverse seeks
  and hidden/reopened requests. See [corpus reproduction](recordings/README.md).

Validation:

- 54 Rust tests, 14 Python checks, managed wire/cache/identity checks and all nine
  Rust/WebSocket/C# fixture scenarios pass. Formatting and workspace Clippy with
  all targets and warnings denied pass.
- All six Unity depth/raw-image/encoded-image/camera/RGB-D/depth-format scenarios
  pass, including pointer timeline cycling, reverse scrub and hide/reopen. The
  first composite-key attempt exposed an image-panel sort failure; panel ordering
  now sorts by view then source entity, and the regression scenarios pass.
- Authentic TUM server transport passes: delivered depth is 5 Hz, 320×240 from
  640×480, meter 5000, linked to its color image, with every delivered sample equal
  to independently computed valid-block lower medians from the original PNGs.
  Source blob identities are stable across repeated/reverse seeks. This is server
  transport evidence; the real-recording Unity capture/demo remains open.
- The authentic Go2 probe correctly returns `missing_software`: map points render
  through the server, but the same-entity camera/pinhole combination, textured
  costmap and scalar plots are still unsupported. The probe records those failures
  instead of passing a synthetic replacement. The ROS 2 MCAP recording is still a
  named missing input, requested from the user.
- A fresh Android ARM64 IL2CPP APK builds: 92,874,167 bytes, signature v2 verified,
  ARM64-only native libraries, IL2CPP, Internet permission, packaged native decoder
  and generated native decoder call sites verified. PICO/XR validation reports
  zero required errors and one recommendation. Build-generated scene/settings
  changes are discarded; the scripted build regenerates them. Physical execution,
  stereo, ergonomics, native decoding and performance remain hardware gates.

Evidence is external `Builds/m2-foundation-{portable,rust,unity,clippy}.log`,
`Builds/m2-corpus-tests.log`, `Builds/m2-real-{go2,rgbd}-transport.{json,log}`,
`Builds/m2-foundation-unity-android.log`, `Builds/m2-foundation-apk.json` and
`Builds/m2-foundation-android-decoder.json`. The fresh APK is
`Builds/rgbd/rerun-xr-replay.apk`. This checkpoint does not declare M2 software complete.

Live GC and query-cache qualification: [implementation and measured local 30-minute evidence](LIVE_MEMORY_QUALIFICATION.md). The 24-hour software soak and hardware gates remain open.


## Native distribution qualification resumed — 23 October 2026

Archived CI run 39718366426 passes on macOS ARM64, Linux x86-64 and Linux ARM64
for source feature commit `f8c86e1`. Rechecking the retained artifacts confirms
all 455 committed server files match on every platform, native binary machine
types are correct and every installation/public-source report passes. macOS
covers native/pip/Cargo/binstall/Homebrew; Linux covers the first four routes.
The independent receipt SHA-256 is
`d2cdae5bfb22f86d0073656c770fa3bde0d5be92be137399cf6f387bab7df33b`;
see [host distribution](HOST_DISTRIBUTION.md) for the retained evidence location.
Current remote CI status was unavailable because this session lacks GitHub CLI
authentication; these results come from the archived jobs and artifacts.

The prior 24-hour soak stopped without a result after 28,017.590 seconds.
A fresh detached run now uses the final packaged host and starts its elapsed-time
requirement from zero. Startup source-value and memory checks pass; the duration
gate remains open. See [live qualification](LIVE_MEMORY_QUALIFICATION.md).
Authentic ROS lifetime/DELETEALL input, physical verification and publisher/store
inputs remain open. Existing untracked Unity XRI files and the standalone replay
plan were preserved.
