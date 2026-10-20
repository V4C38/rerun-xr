# Implementation audit — 20 October 2026

**Verdict: the implementation cannot be signed off as fully correct or compliant with the brief.** The local replay checkpoints have real, reproducible functionality and their existing tests pass. Additional probes reproduce four correctness/resource defects, and the encoded-image decoder still bypasses the real-time architecture required by the brief. No full M0–M7 exit gate is verified.

## Basis and scope

- Audited HEAD: `5c79588616b9e97686ad45b3470613a998b95adf` on `main`.
- Governing source: `/Users/johannestscharn/Downloads/brief.md`. It is byte-identical to `docs/IMPLEMENTATION_BRIEF.md`; both SHA-256 hashes are `660beaeb4fc1ba315693344ebed85fd4fc5d10658854a4cd0f2273bdb61e0edd`.
- Reviewed all three Cursor commits and their changes across ingest, protocol, session state, GPU resources, shaders, presentation, verification and checkpoint documentation. Reviewed the earlier replay architecture and its supported geometry, sampling, budgets, sources and interactions against the brief as well.
- The tree was clean at the beginning. Product code was left at the audited revision. Temporary Rust/Unity probes were removed; their sources and results are preserved externally.
- No headset or robot is connected. Local Metal rendering, portable tests and Android packaging cannot establish PICO Vulkan stereo, tracking quality, refresh rate, latency, thermal behavior, live producer compatibility or robot behavior.

## Findings requiring correction

### 1. P1 — Failed encoded-image decoding leaks unaccounted GPU textures and retries

**Introduced by:** `76a33cb` (encoded images).

**Code:** `clients/unity/Assets/RerunXRUnityClient/Runtime/ImagePanelRenderer.cs:112–115`, `WorkspacePresenter.cs:32,133,192`; host pass-through at `server/crates/rerun_xr_ingest/src/images.rs:387–401`; shallow container validation in `server/crates/rerun_xr_protocol/src/images.rs` and portable `ImageTile.cs`.

An in-budget PNG is classified using only its signature/IHDR dimensions. A 24-byte truncated PNG with no valid complete IHDR, image data or end chunk is accepted as a supported image with no diagnostic. Unity allocates and creates `RenderTexture` **before** calling `Decode`. If `LoadImage` fails, that texture is neither registered in the resource dictionary nor released. It is also absent from the pixel counter, so the LRU cannot bound or reclaim it.

The presenter catches the exception and clears `dirty`, but `appliedSceneRevision` still differs from the session revision. `Loading` remains true, causing the same failing apply to retry on later frames. `OnDestroy` can only clean up registered resources.

**Reproduction:** the Rust probe confirms the undecodable container becomes `tile: Some` with `reason: None`. Five Unity apply attempts produce five decode exceptions and **five additional native RenderTextures**, while `ResidentPixels` remains **zero**.

**Required outcome:** release all allocations on every failure path, prevent repeated attempts for an unchanged failed blob, and preserve other valid entities with an explicit image diagnostic. Validate container/decode failures at an appropriate boundary without sacrificing valid encoded pass-through.

**Brief:** §§1.1–1.2 (bounded ownership and explicit failures), 6.5–6.7 (resource/upload lifecycle), 8 (malformed data and flat memory).

### 2. P1 — Fully transparent image planes occlude geometry

**Introduced by:** `2aa7a46` (camera image planes).

**Code:** `clients/unity/Assets/RerunXRUnityClient/Shaders/ImagePlane.shader:10–16,40–41`.

The shader uses the opaque Geometry queue and `ZWrite On` together with alpha blending. A texel with zero alpha, or a plane whose logged opacity is zero, still writes depth across the quad. Later geometry behind that invisible surface fails its depth test. Partial opacity and workspace fades also have incorrect occlusion/compositing behavior.

**Reproduction:** render a green quad behind a front image plane with fully transparent texels. Without the front plane the center pixel has green **1.0**; with the invisible front plane it is **0.0**. This was measured with the actual image-plane shader in Unity, not inferred solely from its render-state declarations.

**Required outcome:** choose a consistent coverage/depth strategy for image planes. Zero coverage must not occlude the scene, and partial transparency/fades must behave correctly with depth clouds and other geometry. A simple zero-alpha discard alone does not establish correct partial-opacity behavior.

**Brief:** presence over rate; §§6.4, 6.6–6.7 and 6.9 (rendering, opacity and workspace fades).

### 3. P1 — Encoded decode bypasses the main-thread/apply budget

**Introduced by:** `76a33cb`; acknowledged as deferred in `PROGRESS.md`, but still incompatible with the full brief.

**Code:** `ImagePanelRenderer.cs:115–120,135–159`; called from `WorkspacePresenter.Update`.

Every new JPEG/PNG is synchronously decoded with `ImageConversion.LoadImage`, read back into `Color32[]`, and copied/flipped into another RGBA array before the row-upload allowance is checked. `LoadImage` also creates/uploads a complete temporary texture. Multiple new blobs can all decode in the same call, even once the upload allowance is exhausted. `LastUploadBytes` counts only the later staging-row copies.

**Reproduction:** call `Apply` with a valid 1280×720 PNG and **zero** upload bytes. It still decodes **921,600 pixels** and allocates the resource. The call took **15.927 ms** locally while reporting **0 uploaded bytes**. This is a single local sample, not a PICO timing estimate, but it establishes that the byte counter does not govern the expensive work.

**Required outcome:** worker-side decode with bounded queues and CPU staging, cancellation/failure handling, and a main-thread upload/apply scheduler that accounts for the actual work. Prove frame-time behavior under representative multi-stream load. Main-thread `LoadImage` is not completion of the planned decoder.

**Brief:** §1 design rule 4, and §§6.3, 6.7 and 7.3. The encoded checkpoint is functional prototype work, not verified real-time image support.

### 4. P2 — Removing image planes leaks their native meshes

**Introduced by:** `2aa7a46`.

**Code:** `ImagePanelRenderer.cs:63–71,201–205,235–238`.

Each plane allocates its own `new Mesh`. Removal, reconnect/reset and component destruction destroy the plane GameObject, but never destroy `PlaneMesh`. A MeshFilter does not own the lifetime of a separately created mesh assigned through `sharedMesh`.

**Reproduction:** create one plane, remove it through `SetScene(empty, ...)`, and wait ten Editor updates/play-mode frames for deferred object destruction. One native mesh named `Image plane` remains allocated. Repeated entity lifetimes can accumulate these resources outside the residency counters.

**Required outcome:** explicitly destroy the owned mesh on every removal/reset/destruction path. Add repeated create/clear/reconnect lifecycle checks, including native resource counts.

**Brief:** §§1.1, 6.5–6.6 and 8 (ownership and bounded memory).

### 5. P2 — Logged point radii are silently replaced

**Predates Cursor:** M1 point extraction in `983b22e`.

**Code:** `server/crates/rerun_xr_ingest/src/geometry.rs:79–149`; `robotics.rs:118–137`; hard-coded `PointTile::encode(..., 0.01)` in `rerun-xr-server/src/main.rs`.

Point extraction reads positions and colors, but does not inspect logged radii. The auxiliary pass removes the supported Points3D archetype and produces no warning for unsupported fields within it. Consequently the server substitutes 0.01 for both world-space and screen-space/per-point radius data without a diagnostic. `PROTOCOL.md` says per-point and screen-space variants are not accepted, but the source data is currently accepted and silently changed.

**Reproduction:** log two points with radii **0.25 and 0.5**. Extraction succeeds, the auxiliary diagnostics list is empty, and the current encoder path yields radius **0.01**.

**Required outcome:** implement the supported radius variants or explicitly diagnose unsupported point fields. Do not silently substitute the fallback for explicitly logged data. Extend this review to other unsupported fields within otherwise supported archetypes, such as class/keypoint/label semantics.

**Brief:** §§1.2, 2.1, 4.6 and 6.5. Negative screen-space radii matter to the intended DimOS input path.

## Checkpoint claims versus evidence

| Commit | Claimed slice | Fresh audit result |
|---|---|---|
| `76a33cb` | JPEG/PNG pass-through, reduction/re-encode and panels | Portable and Unity encoded replay pass. Valid PNG alpha and JPEG orientation work in the fixtures. Failure handling and real-time decode have findings 1 and 3. |
| `2aa7a46` | Camera image plane sharing the panel texture and pinhole rectangle | Portable and Unity camera replay pass, including texture sharing and corner/orientation checks. Transparency and mesh lifecycle have findings 2 and 4. |
| `5c79588` | Depth color from a child image sharing the pinhole | Portable and Unity RGB-D replay pass, including source-pixel metadata and depth-clear behavior. The demonstrated association is the first sorted image sharing a pinhole, not general registration between separately calibrated RGB/depth cameras. |
| Earlier checkpoints | Local replay, points/lines/boxes/meshes/depth, timeline and cache foundations | The full existing verifier passes. Point radii have finding 5. Earlier documented reductions/subsets remain partial relative to the brief. |

The Cursor progress entries explicitly say they did **not** build their Android APKs and that worker decoding/device measurements remain pending. These omissions are documented, not fabricated build/device evidence. The broad label “RGB-D color registration” should be read narrowly as shared-pinhole source-pixel texture lookup; it does not establish arbitrary camera calibration, temporal alignment quality or the full RGB-D performance/demo gate.

## Full-brief coverage

| Area | Actual state | Missing before brief compliance |
|---|---|---|
| Sources and M0 S1 | Local RRD and bounded file/HTTP/proxy snapshot foundations; separate LazyStore experiment | Sustained 0.32/0.39 producer interoperability, serve/reconnect, integrated paging/GC/memory limit/history truncation, real MCAP/lenses and adapter spike. |
| Time and scheduling | Per-client paused cursor; deterministic point/depth/image grids; clears and reverse scrubbing | Playback, follow-live, dirty scheduling, visible time ranges/accumulation, prefetch, per-entity rate overrides; other class caps. |
| Presence and budgets | Some point/triangle/depth/image limits and reduction metadata | Automatic BudgetGovernor integration, whole-session GPU/network caps, bitrate adaptation, all class reducers, unsupported field diagnostics, complete entity-tree/selection badges. Too-small total texture budgets currently reject instead of reallocating density. |
| Points/lines/boxes | GPU point tiles, line strips and wireframe boxes | Logged point radii/semantic attributes, solid primitives/INST, POSE, arrows, keypoint skeletons, labels and picking. |
| Meshes/maps | Unlit vertex-colored meshes with preview triangle selection | Textured costmaps/Asset3D, topology-preserving mesh simplification, GridMap, VoxelGridMap, instance poses and picking. Triangle subsampling can leave holes. |
| Depth/cameras | Raw U16 cloud, limited pinhole model, frustums, image planes and shared-pinhole color | Encoded/other numeric depth, planned median-of-valid block reducer (current method is stride sampling), other colormaps, broader frame/transform semantics, general RGB-D demo and device performance. |
| Images | U8 L/RGB/RGBA and JPEG/PNG panels, nearest filtering | Worker/native compressed decode, other pixel formats including YUV/Bayer, segmentation/annotations, 2D overlays/draw order, failures above and representative stream tests. |
| Layout and UI | One auto Spatial3D view, simple image grid, timeline/status, theme and springs | Recorded BlueprintReader/filter semantics, independent views/subscriptions, persistent PanelLayout, panel/frustum interaction, full chrome/fonts, selection, map base and refined loading/error presentation. |
| Platform/input | PICO/URP/OpenXR configuration and build scripts; local input implementations | Every S2/S3/S5 device measurement, stereo/indirect driver verification, passthrough/input proof, current-pose manipulation and refresh/latency validation. |
| Video/audio and other views | Advertised unavailable or absent | MediaCodec/transcoding, PCM, plots/Measurements, logs, entity tree, tensors, states, tables, graphs, geo, Markdown and remaining views. |
| Large/transparent 3D | Not implemented | Volumes, splats, sorting/compositing and S6/M5 hardware exits. |
| Robot/sync | Explicitly unavailable | Picking, DimOS adapter, teleop/stop safety behavior, ViewerControlAdapter and link groups. |
| Connectivity/release | Loopback token for development and manual connection | Network pairing/TLS/mDNS/QR workflow, packaging, persistence, automated conformance/CI coverage and store release work. |

The broad omissions above are incomplete planned work, not all newly introduced regressions. They prevent declaring M0, M1 or M2 complete and leave M3–M7 largely ahead. A milestone count or a precise total percentage would overstate the available evidence.

## Verification performed

- Existing verifier: **43 Rust tests** (server 4, ingest 27, protocol 9, scene 3), **9 storage checks**, portable C# golden/malformed/cache/timing assertions and **8 Rust→WebSocket→C# replay fixtures** all pass.
- Cargo formatting and workspace Clippy with warnings denied pass on the audited product tree.
- Fresh Unity replay checks pass for **encoded images**, **camera planes** and **RGB-D**, each with timeline cycling, frame-20 pointer scrub, hide/reopen and retained cache checks.
- Separate adverse probes establish findings 1, 2, 4 and 5; a full-budget PNG timing probe establishes finding 3. These probes deliberately measure current failures and are not included in the 43 passing product tests.
- Fresh Android ARM64 IL2CPP build through `WalkingSkeletonBuild.RgbdAndroid` passes. APK size: **91,358,537 bytes**; ARM64-only native libraries, IL2CPP, Internet permission and signature v2 verified. PICO/XR validation: **0 required errors, 1 API-selection recommendation**. The checkpoint documentation correctly said this APK had not been built previously; this is new audit evidence. It supplies no headset runtime evidence.

A repeated Unity Quick Search startup `ArgumentOutOfRangeException` also appears in logs. The replay checks complete successfully after it; it is not counted as a product test failure or evidence of one of the findings.

## Evidence and reproduction

Local evidence directory: `/Volumes/M2_EXT_1/Development/Builds/audit-2026-10-20/`.

- `audit_probe.rs`, `rust-probes.log`: invalid PNG and silently replaced point radii.
- `AuditVerification.cs`, `unity-probes.json`, `unity-probes.log`: actual native texture/mesh lifecycle and transparent-plane rendering probes, plus zero-budget full-image decode timing.
- `budget-probe.img`: deterministic 1280×720 RGBA PNG container in the implemented IMG framing, 3,688,308 container bytes.
- `rgbd-unity.log`, `encoded-unity.log`, `camera-unity.log`: fresh checkpoint replay verification.
- `format.log`, `clippy.log`, `android.log`, `apk-verification.json`, `audited-head.txt`, `audited-tree.tar`.
- New APK: `/Volumes/M2_EXT_1/Development/Builds/rgbd/rerun-xr-replay.apk`.
- Full existing verifier output: `/Volumes/M2_EXT_1/Development/Builds/audit-portable.log`.

To rerun the Rust adverse probes, copy `audit_probe.rs` temporarily into `server/crates/rerun_xr_ingest/tests/`, then run `scripts/dev run -- cargo test --manifest-path server/Cargo.toml -p rerun_xr_ingest --test audit_probe -- --nocapture` and remove the temporary file.

To rerun the Unity probes on this workspace, copy `AuditVerification.cs` temporarily into `clients/unity/Assets/RerunXRUnityClient/Editor/`, then run `scripts/dev unity -batchmode -buildTarget Android --burst-disable-compilation -executeMethod AuditVerification.Run -logFile /Volumes/M2_EXT_1/Development/Builds/audit-2026-10-20/unity-probes.log`. The script uses the preserved local `budget-probe.img` and exits itself; remove the temporary script and its generated meta afterwards. Use no server token for this isolated probe.

The first corrections should address failed-decode cleanup/retry and transparent-plane occlusion, followed by mesh lifecycle and explicit point-field handling. Worker decoding and representative stress/device tests are required before accepting the real-time image milestone.

The scripted Android build runs Configure, which regenerates the replay/probe scenes and creates the image-plane material/reference missing from the checked-in scene. That build preparation succeeded. After verification, generated tracked-file changes and the new generated material were restored/removed so the audited implementation remains unchanged. Use the scripted configure/build path when reproducing the player; the Editor Shader.Find fallback alone is not evidence of player shader inclusion.
