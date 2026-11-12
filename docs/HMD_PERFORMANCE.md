# Headset playback performance

The headset render policy applies to both standalone prepared recordings and host
sessions. It changes rendering work, not recording contents, source timestamps or
requested playback speed. Desktop defaults remain unchanged.

## Rendering budget

On the first active XR frame, the client caps the point/depth draw budget at
750,000 points, targets three pixels per point, and caps URP render resolution
scale at 0.9. A smaller explicitly configured point budget remains authoritative.
Volumes begin with 64 raymarch steps and a 0.5 volume target scale on XR (128
steps and full resolution on desktop), retaining the existing
bounded resolution/step adaptation.

The local policy samples measured CPU work and XR GPU time at 0.5-second intervals.
CPU presentation waits are excluded. When Unity supplies no GPU counter, measured
application frame cadence still detects missed display deadlines; it is never
reported as GPU work or used to infer GPU headroom. Sustained work above 90% of the display
budget reduces the point budget by 20% every two seconds, down to 250,000 or a
smaller configured ceiling. Sustained headroom below 65% restores 50,000 points
after ten seconds. Missing or invalid GPU timings never cause restoration. Focus
loss, hidden content and timing gaps reset pressure windows. A source reset
restores the initial point budget. The resolution scale follows the budget down to 0.7, and supported fixed foveation
uses Unity SRP at low strength. Missing GPU counters also use measured late frames
to reduce volume raymarch work, retaining its existing lower bounds. Active reductions appear in the timeline load
status. The host delivery-rate governor remains separate.

The Android build requests supported native 72 Hz, giving a 13.89 ms frame budget;
60 application FPS corresponds to 16.67 ms. Compositor refresh is not application
FPS, and a 90 Hz runtime does not prove the app submits 90 frames per second.

## Indexed mesh rendering

Production mesh draws now submit the original triangle index stream directly to
the GPU. Previously every index invoked a vertex shader that fetched an index
again, preventing post-transform vertex-cache reuse. ARKit retains all 1,119,791
triangles and its 602,786 source vertices. The change reuses its existing GPU
allocation with index/raw buffer targets; it creates no reduced mesh or extra
geometry copy. Picking retains the original triangle order. Production shader
comparisons cover opaque, alpha and reflected draws against the old path.

## Point overlap

Points previously used spherical shading on a flat depth-writing billboard.
Intersecting points at similar depths therefore competed over entire overlapping
discs. Points now write the corresponding curved hemisphere depth while keeping
the original projected footprint, radius and center. GPU picking evaluates the
same surface. The production-shader regression checks overlapping red/blue points
in both draw orders at left, center and right eye positions. Near-camera projected
LOD demand is clamped before conversion to integers to avoid overflowing uint.

## Bounded volume pass data

Unity pools RenderGraph pass-data objects without resetting their fields. The
adaptive volume pass previously appended to its pooled draw list each frame,
repeatedly drawing old volumes and progressively saturating the GPU. It now
assigns a fresh current-frame snapshot. The regression fails on the original
code at the second render (two draws) and requires exactly one draw per render
for 80 consecutive renders. Hidden or disabled volumes do not submit passes.

## Headset volume shader

A fixed 320 KiB GPU texture precomputes 4,096 linear colors for each continuous
palette. The headset raymarch shader samples this lookup instead of evaluating
the full palette dispatcher and sRGB powers at every ray step. Original scalar
values, normalization, clipping and Beer–Lambert integration remain unchanged.
Categorical maps use the analytic shader to preserve exact class boundaries.
The fast shader passes the independent volume pixel oracle for all 12 palettes,
including reflection, camera-inside and opaque-depth cases. Desktop rendering
retains the analytic shader.

## High-speed replay

At playback multipliers of 3x and above, a fully prepared, due replacement can
supersede an obsolete candidate before GPU staging. The coherent displayed front
is retained until its replacement is complete. Source clocks, exact paused seeks,
finite-end behavior and the front-plus-two-future memory bound are preserved.
Normal-speed replay retains the existing finish-useful-camera-work policy.
The presenter retains pending staging across ordinary front-frame/UI updates.
Previously those updates repeatedly canceled useful decodes and partial uploads.
A completed staged epoch is reused while awaiting its exact presentation time.
At 3x and above, measured preparation latency supplies a bounded 33–200 ms
lookahead. Candidates remain hidden until their source timestamps are due;
slowing playback discards distant futures without moving the clock or front.
Preparation remains bounded to two futures and one active reconstruction.
Random access in newly prepared packages uses checkpoints after one delta,
while readers retain support for existing v1 chains of up to 256. Bundling rejects
longer chains. Existing recordings can be losslessly re-encoded with
`rerun-xr-prepare recheckpoint --package SOURCE --output DESTINATION` (or the
`rerun_xr_package` `recheckpoint` Cargo example). The tool preserves asset IDs,
compares every original boundary and adjacent timestamp plus sensor-step indexes,
and publishes its output only after verification. Source packages stay intact.
The three moving bundled examples have been re-encoded; MRI stays unchanged.

Eight reusable file handles avoid repeatedly opening and checking the same packs.
Reads retain two-worker/byte admission, serialized shared-handle offsets,
64 KiB cancellation boundaries and full blob validation. Existing background
workers continue package work directly instead of repeatedly scheduling nested
thread-pool jobs; presentation-context callers still dispatch to a worker.

Encoded image alpha classification runs on the bounded decoder worker rather
than scanning every uploaded camera frame on the Unity thread. Raw RGBA uploads
retain incremental alpha checking. Transparent PNGs retain their original alpha.

## Qualification

The point-depth (12 checks), picking (56), point highlight (28), indexed mesh
(four pixel-exact cases), volume palettes and 80-frame volume draw regressions
pass. The physical MRI candidate measured approximately 78 FPS after fixing
pooled draw accumulation. That is an intermediate APK measurement, not a result
for the final 72 Hz build.

The final Unity high-speed software run measured p95 presentation lag of 88.8 ms
at 3x, 123.9 ms at 5x and 146.5 ms at 10x. The selected clock speeds were retained,
no scene appeared before its source time, and each camera image decoded once.
Earlier failing traces are retained alongside the passing evidence under
`Builds/hmd-performance`; the final software receipt is
`high-speed-qualified.json`. Workstation timings do not establish HMD FPS.

Software qualification passed on the final runtime: English/Chinese UI renders,
input, windows and onboarding; original-example switching and plot following;
MRI drag/palette/axis GPU checks; 3x/5x/10x presentation; package contracts; and
native-host loopbacks after rebuilding the preparation/server tools. The follow
plot scenario now crosses its fixed ten-second window explicitly. Passed
unchanged suites were retained, affected suites rerun, and the APK separately
rebuilt/inspected with `verify-ui.py --package-only`. The aggregate receipt is
`Builds/hmd-performance/software-qualification.json`.

The inspected review videos and screenshot index are in `Development/Review Data`.
The final APK is `Builds/ui-audit/android/audio/rerun-xr-replay.apk`, SHA256
`e55905519917d401b0f0669d46c984ce8a1850a22f6571f1251cf88834b7b173`.
Narration verification retries transient transport failures and resumes successful
recognition only when all capture/audio/video/catalogue hashes match.

Physical qualification of the final APK remains unavailable: the headset first
blocked application launch at its play-boundary confirmation, then lost power
and disconnected. The final APK includes subsequent replay fixes and therefore
must replace the earlier candidate left on the headset. No final >60 FPS or
human stereo-appearance qualification is claimed. No emulator was used.

## Verification

Run the production point overlap regression with:

```
scripts/dev unity -batchmode -projectPath clients/unity -buildTarget Android -burst-disable-compilation -executeMethod RerunXR.Spikes.Editor.PointDepthVerification.Run -logFile /Volumes/M2_EXT_1/Development/Builds/hmd-performance/point-depth.log
```

Physical-device collection (does not start an emulator):

```
scripts/dev run -- python3 scripts/verify-hmd-performance.py --serial PB3310PGL7221010G --adb-port 5038 --launch --automate --seconds 1800 --output /Volumes/M2_EXT_1/Development/Builds/hmd-performance/optimized
```

The explicitly enabled development benchmark visits Go2, ARKit, URDF and MRI;
measures paused presentation and supported 1x/3x/5x/10x playback; then performs a
ten-minute 3x Go2 soak. Normal launches do not enable it. The collector retains raw
frame intervals, measured CPU/GPU work, draw budgets, runtime information and
thermal observations. It excludes unfocused and warmup samples, deduplicates app
observations and reports p95/p99 slow frames separately from average FPS. Loading
while playback is underway remains included. Unavailable measurements are not a
pass. `--apk` installs without clearing the application's recordings/preferences.

Software qualification remains `scripts/dev run -- python3 scripts/verify-ui.py
--android` plus `scripts/dev run -- python3 scripts/verify-local.py
--existing-build` when the native host is unchanged. Physical FPS results and
human stereo appearance observations are distinct from software render evidence.
