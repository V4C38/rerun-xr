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

Full M1 exit criteria remain open: QR scanning, Boxes3D, prefetch, a fully world-anchored interactive timeline/panel treatment and hidden-view subscriptions. There is no claim of measured headset refresh, stereo correctness, point-budget defaults, direct mapped-memory throughput or a Go2 demo. Live playback, other archetypes and later milestones remain pending. The [protocol](../PROTOCOL.md) lists the current supported subset.

Verified locally: 16 Rust tests, 9 storage-guard tests, portable C# golden/malformed-frame/cache/timing/motion assertions, and Rust-to-C# WebSocket integration passed. Unity Editor replay verification passed with three GPU-resident tiles and nonzero compute-generated indirect draw counts. The ARM64 IL2CPP/Vulkan APK rebuilt successfully with no point-shader errors; PICO/XR validation reports zero errors and one automatic-API-selection recommendation (the project pins API 35). Results: external `Builds/m1-unity-android-verified.log`, `Builds/m1-unity-replay-verification.log`, `Builds/m1/unity-replay-verification.json` and `Builds/m1/rerun-xr-replay.apk`. Unity's Quick Search indexer emitted an Editor startup exception; replay verification itself completed successfully.
