# Headset UI corrections

The main menu returns to a horizontal head-relative position 0.7 m ahead and
0.12 m below eye level on each open. It waits for tracking before showing or
accepting input. Page changes resize one chrome instance instead of rebinding
its root pose. Menu surfaces and their external controls render ahead of scene
geometry, before the hand cutout.

Window actions start at 30 mm, grow at most 1.4 times with distance, and fit their
combined row inside the window. Recorded Entities has no close action; its pin
and minimize controls move right. Panel translation has a 40 ms input filter,
without a second translation spring while held or nonlinear drag amplification.

## Recorded Entities

Windows occupy a separate two-column section with four entries per page. Window
close/reopen state is linked to view visibility; a minimized window is labelled
and its button restores it. Source eyes independently control recorded entities.
Eye hit areas are 104 units wide. All labels, surfaces and hit rectangles use the
same layout. Retired focus/reset widgets are no longer created.

The browser starts at 800 by 1040 units. Its corner handles resize content between
800 by 800 and 1600 by 2400 without changing text scale. Source-row capacity is
computed from available height and active footer controls. A bounded recycled
pool supports up to 32 rows. The default browser always uses the bottom of the
left workspace column, independent of recording blueprint and creation order.

## Playback and examples

Both timelines instantiate the same rail and gesture implementation. A captured
rail retains its interaction plane; hand input compensates for wrist movement.
Both loop actions use the same vector infinity icon. The wrist playback buttons
retain their layout.

MRI's slice target is 80 units high. The completed image remains visible and
interactive until a new slice is ready, so loading does not release a drag.
Disabled/destroyed tensor components cancel pending gestures. A source-session guard prevents
retired panels sending controls to another recording.

The scale limit for scene manipulation is 1000 instead of 1. Positive/finite
validation, normal fitting, and resize floors for UI panels remain separate.

The example is named **Unitree Go2: DimOS Navigation**, describing a Unitree Go2
quadruped using DimOS for apartment navigation. Its two recorded plot panels are
**Odometry X/Y (m)** and **Commanded motion**. The latter separates forward command
(m/s) and yaw command (rad/s) into independent scales. Follow uses a ten-second
window; manual pan/zoom leaves following, and Follow/All restore the respective
modes. Requests clamp to the exported interval without seeking geometry.

Original bundled data contains:

| Channel | Samples | Range |
| --- | ---: | --- |
| Odometry X | 563 | 1.133074–5.609762 m |
| Odometry Y | 563 | −0.406673–0.439835 m |
| Forward command | 242 | 0–0.548531 m/s |
| Yaw command | 242 | −0.55–0.55 rad/s |

The command streams have a 6.835-second gap. No synthetic values or derived
metrics replace these channels.

The new playback checks also exposed a pause boundary race: the last published
time snapshot could be covered while the actual clock had crossed into a later
state. Pause now freezes and samples the clock before checking coverage, keeping
the paused cursor inside the coherent presented frame. The managed package test
advances a fake clock without pumping a time snapshot to protect this case.

## ARKit comparison

Evidence is under external `Builds/ui-followup-investigation` and
`Builds/ui-audit/examples`. The public Rerun 0.40.0 source was independently
hashed and matches the bundled original:
`3460e6d41abaf6f65800d93b99cd9c78f86256f66a4a124acaa9c3275f9222a0`.

The web viewer was paused through its own API at 8312877000000,
8328962000000 and 8345047000000 ns on `time`; returned cursors were verified.
Matching early/middle/late Unity captures use the original local package.

The web capture uses false-colour depth points. XR registers the corresponding
recorded camera RGB onto depth points, which creates a natural-colour partial
surface around the current camera view. This is a depth cloud, not a texture
baked over the whole reconstructed room. The Pico profile samples depth at 5 Hz
and images at 10 Hz. The room mesh retains all 1,119,791 original triangles.
Camera intrinsics, extrinsics and depth-unit metadata remain source-derived.
These observations explain presentation differences; the captures use different
view cameras and are not a pixel-identical projection oracle.

A new HMD comparison is deferred to user review: PICO Guardian intercepted the
normal launch pending its boundary flow. That flow was not bypassed. Software
captures must not be described as current HMD captures.

## Regression gate

Run `scripts/dev run -- python3 scripts/verify-ui.py --android`. Besides lifecycle,
render, input, window and layout checks, it runs the original prepared Go2 managed
package checks, held MRI drag and GPU-value verification, and original Go2/ARKit/
URDF scene checks. Evidence includes populated browser states, independent plot
band/trace pixels, changing recorded plot windows, manual zoom without geometry
seeks, source switching and URDF scaling beyond the former maximum.

Run `scripts/dev run -- python3 scripts/verify-local.py --existing-build` for the
retained native WebSocket/managed transport suite when native code is unchanged.

The APK budget is 500 MiB, raised at the user’s request on November 1, 2026.
Unity, the APK-size verifier, and bundled-example admission enforce the same cap.
