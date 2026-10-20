# Development progress

Local development is authorized. No PICO headset or DimOS robot session is connected. Device performance, passthrough, stereo correctness and robot integration remain unverified. The original milestone definitions remain in [IMPLEMENTATION_BRIEF.md](IMPLEMENTATION_BRIEF.md).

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
