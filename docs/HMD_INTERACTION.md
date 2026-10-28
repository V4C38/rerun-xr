# Headset interaction revision

The default targeting mode is eyes + pinch. The Android build enables the OpenXR
Eye Gaze Interaction Profile and PICO eye tracking/calibration metadata. At runtime
it requests eye permission, checks gaze tracking, and falls back to a visible hand
ray. Settings offers an explicit Hand rays mode. A tracked index finger can also
press a nearby surface; entering its hover region alone does not activate it.

A pinch latches its initial aim. Moving a captured window uses hand displacement
rather than continuing to chase gaze. Either hand may initiate a pinch; one active
capture owns the interaction until release. The current implementation does not
provide simultaneous independent two-hand UI captures.

The screen Menu button is restricted to editor/emulator runtimes. Headsets use
round wrist gear controls or the existing controller shortcut. Summoned navigation
follows the head until grabbed. Recording panel sizes stay independent of recording
scale; anchors move relative to the recording. The bottom bar moves a window and
retargets its facing; corner handles resize without changing facing. Stationary
panels retain facing. Scaling can latch a turn above 60 degrees, with slower easing.

The timeline is wider and half its former logical height. Its normal status omits
delivery counters and shows entity count, a readable temporal clock and elapsed
source time. README documents use the central elevated slot and larger text.
Visible hand models are disabled. Invisible, instanced joint envelopes write
depth so real passthrough hands can obscure UI. Their alignment, edge quality
and interaction with the PICO compositor still require a hardware pass.

QR capture on Android uses PICO CameraPack instead of selecting an arbitrary Unity
WebCamTexture. Unsupported capture, denial and startup timeout retain IP/PIN entry.
The capture/decode path remains bounded to one decode at a time.

MRI retains its original texture/scalar values. The adaptive interaction tier uses
32 ray-march samples and restores the 128-sample ceiling after 500 ms of inactivity.
This is not the planned half-resolution/depth-aware compositing path. That path,
and on-device performance profiling remain unfinished. Settings can disable the adaptive tier for full-quality rendering throughout.

## Verification boundary

Editor verification checks disjoint timeline controls, production bottom-bar and
corner captures, saved placement/scale, the new facing policy, and nonmodal routing.
It does not establish physical pinch accuracy, eye calibration, skin alignment,
stereo comfort, QR reliability or MRI performance. The headset was unavailable
while charging; these require a subsequent hardware pass. The prior validated APK
is retained for rollback.

## Second HMD feedback pass

Panel grabs retain input ownership when the hand enters touch range, begin at the
visible pose, and use actual hand displacement. Hover contrast is stronger, and
window handles update hover even before capture. Gaze remains visible for this
iteration, with pose sanity checks, a short reacquisition interval and smoothing.
Wrist controls sit 25 mm above the tracked wrist surface. Windows are 25%
smaller; a new placement namespace establishes a spaced arc rather than reusing
the previous center placements. Opening a recording shows centered text and an
indeterminate progress bar, since not every importer reports a trustworthy total.

The development-only `rerun_xr_ui_review` intent audits menu hover states and
accepts bounded page/control requests in the app-private `ui-review` directory
for emulator screenshot review. Normal launches do not enable this probe.

The timeline receives a further 50% physical reduction, with its top edge a few
centimetres below the recording disc. Panels initially face the user and use a
spaced arc. Bottom-bar dragging permits free placement outside the disc, including
across the original panel plane. Panel scale can reach 15% of its logical size;
handle hit areas retain a 22 mm physical minimum. Saved free positions and small
scales survive reopening.

## Independent workspace layout and wrist transport

Plate rotation changes recording yaw; the narrow outer rim rotates recording and
layout yaw together. Translation carries both. The timeline is a user-facing dock,
with its top edge 3 cm below the disc and 2 cm beyond the front edge. Panels retain
physical size during recording scaling. Normalized content size R and circle size C
obey R = 2C - 1; saved recording scale retains its previous meaning. Layout yaw is
an optional backward-compatible journal field.

Automatic panels use measured dimensions, 8 cm gutters, stable side ordering and
vertical overflow. README has an elevated opposite slot and larger typography;
Recorded entries gets the first left slot and a semantic 3D filter. Manual placements
are obstacles and are never adjusted by reflow. Explicit rim rotation also rotates
these reserved slots; the timeline is exempt.

The opposite wrist pose from the settings gear reveals a separate half-size replay
surface after 200 ms. It hides after 300 ms outside the pose, follows the selected
wrist, and freezes while targeted or captured. It controls the existing replay
session. Direct fingertip presses require a front approach and retreat before
rearming. Gaze OpenXR actions are enabled before opening a recording; a visible
hand laser is the fallback. Shared hover feedback covers data toolbars as well as
navigation. Settings is paginated into general preferences and saved hosts.

Hand envelopes are smaller and use per-sample depth coverage with the existing
4x MSAA renderer to soften edges, rather than an extra fullscreen mask pass. This
preserves depth ordering and avoids an additional framebuffer allocation. Physical
tracking alignment, feather appearance and wrist comfort still need headset review.

The initial menu is positioned 10 cm below its previous head-relative anchor and
uses a 300 ms positional follower in addition to the existing pose spring. Grabbing
ends following. Corner controls now have an 8 mm physical frame offset and no
legacy text-glyph copies. Pinch input accepts the PICO/Meta aim-hand index action
when available, with a joint-distance fallback; fingertip approach detection also
considers the previous tracked position to avoid missing a fast surface crossing.

Startup regression checks cover input reset before any recording, semantic 3D
filtering, gaze-plus-pinch activation and direct-touch button dispatch with the
recording still unready. These checks do not replace physical gesture acceptance.

Hand-ray fallback was subsequently removed at the user's request. Far hand aiming
and ray-based hand workspace grabs are disabled. Tracked eyes may still target
controls, while direct fingertip pressing uses a 6 cm signed approach zone and
physical contact. Nearby pinches manipulate window handles. Controller rays remain
available when actual controllers are used. The obsolete hand-ray setting is gone.
