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
Tracked hand meshes use the Unity XR Hands 1.7.3 visualizer models with a dedicated
stereo overlay material; the original sample license accompanies the imported assets.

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
