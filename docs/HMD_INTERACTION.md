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


## Current interaction recovery (October 29)

This section supersedes the older saved-placement, wrist-freeze and continuous
menu-follow behavior above. Explicitly opening a replay starts a fresh workspace
in front of the user, with default scale, panel placement and visibility. Device
preferences and trusted hosts remain available. Active transport recovery retains
the current session.

The initial menu uses a world-space anchor 70 cm ahead and 12 cm below the eyes.
It stays still inside a 30-degree viewing cone, then smoothly relocates after
150 ms outside the cone, or after 30 cm of head translation. Grabbing ends this
following behavior. Panels turn slowly around the vertical axis without roll or
pitch. The timeline remains at the front of the circle regardless of plate yaw.

The rotation rim has three 48-degree segments separated by 72-degree gaps. Only
the segments accept rim interactions and turn blue on hover. Plate-body rotation
turns the recording alone; rim rotation carries the workspace layout around the
actual circle center. Two hands can join and leave a gesture without a transform
jump. Recording scale changes at twice the normalized rate of circle scale.

The wrist timeline follows continuously, including while targeted or held. Its
compact transport exposes previous, play/pause, next, speed, time and the seek
rail. Direct fingertip contact and nearby pinch take priority over distant gaze
hover. Hand rays remain disabled. Captured moving controls use panel-local contact
coordinates so their motion does not invalidate the gesture.

Eye input accepts orientation-valid tracking with the tracked head as the origin,
and falls back to the PICO combined-eye provider. A large saccade no longer resets
acquisition repeatedly. Sustained loss displays a lower-view crossed-eye notice;
short provider interruptions are debounced. This is tracking availability feedback,
not a claim of calibrated eye accuracy.

Image mode controls form a taller footer attached to the active image panel; its
bottom drag bar sits below the footer. Connection starts with QR or Computer/PIN.
Discovered and recent hosts are inside Computer/PIN. Camera capture requests its
OpenXR extensions, waits for SDK initialization and permission, preserves capture
aspect ratio and reports bounded startup failures.

Validation includes the managed suite, Unity layout/input checks, Android package
checks, example archives and emulator menu hover/screenshot review. The final APK
was installed on the HMD and its installed bytes checked against the delivery APK.
Physical touch reliability, eye-provider availability and QR capture require headset
acceptance; emulator and editor tests do not establish those hardware results.


Gaze selection also supports distant circle manipulation without hand rays: look
at the disc or one of its rotation segments, pinch with either hand, then move the
hand. A second pinching hand joins the same gesture for scaling/rotation. Nearby
UI retains direct-touch priority; selection stays latched during the grab. Rim
segments sit 4 cm outside the disc and all panel/rim grab strokes are 25% thicker.
Gaps reject source-bounds fallthrough. Hand grab acquisition no longer depends on
a valid palm joint. Eye actions initialize in Awake and accept orientation-valid
OpenXR tracking without waiting for position validity or a separate isTracked bit.
The development log records XR_EYE_READY startup duration for hardware diagnosis.


## Spatial columns and large-volume recovery

Replay panels now occupy a deterministic three-column layout: overview and image
views in the center, recorded entities on the left, and analysis views on the
right. Side columns widen in fixed two-row slots. The previous collision solver
and upward displacement loop are removed. Docked columns move with the circle,
but retain physical sizes and spacing during recording scaling. Their shared
horizontal heading follows the opposite side of the user with a 3-degree deadband,
one-second response and 30-degree/second turn cap. The docked timeline shares this
heading, with its top edge 3 cm below and 1 cm beyond the disc, tilted up 45 degrees.

Dragging detaches a panel into room space. A pin action beside minimize returns
it to its default dock without resetting its user resize. The permanent timeline
supports drag and pin, and omits minimize/close buttons. The wrist transport uses
a wider 1000-by-240 layout with continuous smoothed following and matching hit
rectangles. Panel titles use the standard 18-point button text size; entity
visibility targets are 180 logical units wide with unchanged centered eye icons.

Both the disc and its offset handle segments use one-hand translation and two-hand
rotation/scaling. Neither rotates UI columns. Acquisition ignores all recording
geometry and bounds; only the disc and visible segments acquire a gesture. Scaling
integrates a smooth size-dependent sensitivity curve and a 120–250 ms scale spring.

Solid untextured/JPEG meshes use opaque depth-writing rendering; transparent source
materials retain the existing transparent path. Volume rendering adapts sampling
to headset GPU timing, and can reduce only the volume target while retaining native
UI and exact tensor slices. Its depth-aware composite uses bounded transient HDR
targets. Original volume texels, source values and residency budgets are unchanged.

Hand passthrough uses tighter joint/palm envelopes and continuous alpha feathering
rather than only MSAA coverage. Black-background mode preserves these real-hand
cutouts while making the rest of the environment black. This is intentionally not
a mode that disables all camera passthrough. The preference is global across replays.

Each replay gets an overview when no source README exists; bundled overviews use
the authored catalogue headline/description. The URDF example starts 1.5 times
larger. Image and graph panels use half-meter-wide defaults independent of recorded
blueprint fractions. Camera previews preserve their actual capture aspect ratio,
and pairing supports the compact pinned bootstrap described in PROTOCOL.md.

Verification covers fixed-column placement, room-space detach/pin, disc-only
acquisition, two-hand gestures, scale-pivot stability, continuous hand feathering,
actual volume GPU pixels/depth, opaque mesh depth and full-resolution scalar
retention. The authentic 30-second Go2 editor replay verifies exact reverse/forward
seeks, bounded preparation, resource caps and one-click rendered restart. Editor
playback timing and camera coverage remain unqualified for headset performance;
these checks do not establish the warm 1× fluidity acceptance targets. Physical
hand interaction, camera scanning and large-MRI headset frame time require HMD
acceptance with the installed build.


## Spatial refinement defaults

This section supersedes the wrist remapping, fixed column radius and MRI quality
switch described above. Wrist transport is a dedicated 19 × 6 cm surface with
Play/Pause, speed, scrub and elapsed/total time. Its drawing runs after the hand
cutout with depth testing disabled; its solid background restores compositor
coverage. The eye cursor is hidden by default and can be enabled in Settings.
Background mode also lives in Settings; MRI rendering is always adaptive.

Columns use actual image/video/depth content roles, including shared BGR raster
canvases. Empty raster views do not reserve image space. One authored README or
description replaces the generated fallback. Side columns use closer spacing and
fixed upward stacks. Their shared radius follows the actual rendered disc radius
with an 0.8-second response. Docked bodies reserve additional clearance for bars
and tabs so their controls remain at least 15 cm above the disc. The permanent
timeline retains its separate below-disc placement. Entities have seven rows and
a taller, higher dock. Manual placement remains unrestricted.

Window translation/resize has a 0.20-second response; automatic panel movement
uses 0.8 seconds. Bar dragging integrates a gain from 1× through the first 8 cm
up to 3× at 45 cm. Window action hit targets remain 28 mm across scales, with
22 mm surfaces and constant-size glyphs. Drag/resize strokes are thinner while
retaining the original handle hit regions. The menu follows vertical eye height
slowly without changing the existing horizontal cone triggers.

Two hands initially rotate without changing scale. An outward spread of 5 cm
unlocks inward/outward scaling until either hand releases. A separate disc-only
preview grows up to 3% near the gate and fades after crossing or release; it never
changes source content or column radius. Rotation uses filtered angular velocity
to give fine adjustments lower gain. The MRI tensor view has a full-width slice
slider above its value-range controls, including exact final-release indexing.

GPU checks verify wrist UI over opaque geometry and real-hand cutouts, along with
volume/scalar retention. Headset comfort, direct-touch reliability, camera scanning
and frame-time acceptance remain physical hardware checks.


## Captured hand dragging and bottom-based docking

This revision replaces the earlier motion speeds, outward-only gate, and fixed
entity layout. Header controls use 32 mm surfaces, 40 mm hit areas and 48 mm
spacing. Default floating windows grow 25%; both timelines retain their sizes.
Column windows dock from their actual bottom/control-bar clearance, 15 cm above
the disc, without the former README/entities height floors. README still stacks
above image streams when present. The permanent timeline title is lifted clear
of its transport row, and its complete header remains below the disc edge.

Windows use a 0.55-second manipulation response and 1.2-second automatic response.
Translation is capped at 0.8 m/s; corner resizing retains a coupled spring to keep
its fixed corner stable. Bar dragging integrates a gain from 1× through 2 cm to
5× at 80 cm. Columns unlock after 15 degrees of viewer-bearing change, follow
until motion stops, settle and lock again, with a two-second/12-degree-per-second
heading response. Manual placement remains independent.

Either a 5 cm inward or outward spread unlocks scaling. Pre-gate motion affects
only an 8% signed disc preview and stronger rim highlighting; source scale begins
at the crossed gate. Rotation continues throughout. Very close initial hand poses
show a spread-hands hint instead of reducing the threshold.

UI capture retains the selected hand and tracking joint. Eye gaze selects at
pinch onset; palm/wrist translation then drives timelines and tensor sliders,
including the final release position. Captured rays compensate moving wrist
surfaces and ignore later gaze changes. Direct touch permits lateral slider motion
until withdrawal instead of cancelling at 8 mm. Image-body selection no longer
invokes camera or focus operations; those require explicit controls.

The entity browser uses shared drawing/hit rectangles, nine reusable rows and
7–9 displayed rows depending on optional footer controls. Its filter, tabs, row
columns, details and pagination occupy separate bands. Wrist canvases use explicit
high sorting priority and the gear moves toward the forearm and off the skin.
GPU verification now uses actual Canvas text and an instanced hand mask, rather
than a mesh-only approximation. Physical headset comfort and tracking acceptance
still require hardware testing.


## Launch presentation and tour

Fresh app processes show the three-second Rerun XR intro and offer the tour every
time. Resume preserves the current step. Connection links wait for dismissal or
completion. Skip cancels tutorial-owned opening/playback and returns to empty Home;
completion keeps Go2 open. Wrist menu access pauses the guide and permits normal
settings use; an explicit source change ends the guide.

The guide intercepts input before ordinary hover/capture. The current action,
wrist recovery button and persistent Skip remain available. Its sequence uses the
actual bundled Go2 replay and `/world/global_costmap` visibility control. Intro
excerpts come from the pinned Go2 and ARKitScenes packages; regenerate them using
`scripts/prepare-onboarding-assets.py --examples PATH` with a Python environment
containing NumPy and CairoSVG. Asset provenance is retained beside the assets.

`RerunTheme.tutorialAccent` controls the purple outline, narration and annotations.
Shared button hover spreads from the gaze/contact hit in 0.2 seconds and retracts
in 0.15 seconds. Full workspace motion is the default; the obsolete reduced-motion
preference no longer controls startup. Opaque backgrounds use a bottom-to-top grey
sky gradient; passthrough remains the default.

The UI gate now includes `OnboardingVerification.Run` and `RunSkip`, production
input throughout the full tour, automatic narration timing, source retirement,
wrist pause/resume, deferred connections, nonempty GPU silhouette masks, hover
origin/spread/retraction, screenshot evidence and Android type/asset admission.
Headset comfort, stereo alignment and perceived audio level require physical
headset evidence separately from these software checks.

## Shared surface and launch behavior (November 2026)

Home now opens directly to the offline replay gallery. Unitree Go2 is the first
card and the guided tour targets that card directly. Connect and the complete
local library remain available; Settings is a compact header action.

Every cold start and subsequent Android launcher MAIN intent restarts the
three-second startup and skippable tutorial. Sleep, tracking loss, and brief
system settings visits resume the existing session. A loaded replay is paused
and retained until the user selects another recording. Skipping a restarted tour
returns to the gallery without disposing that retained replay.

Floating panels reveal over 700 ms: the full-height header expands horizontally
for 210 ms, then the body unfolds vertically for 490 ms. The top centre stays
fixed and closing reverses the sequence. Controls accept clicks only after the
reveal finishes. Wrist controls scale uniformly at their tracked wrist positions.
The timeline consumes the presented 3D-data pose directly, avoiding a second
positional spring. Home follows horizontal head direction at 1.1 m, 0.12 m below
eye height, with an 800 ms follower. The home menu retains its 1000 × 820 logical layout and uses a 75-percent root
scale. Other pages retain the same physical scale. A manual grab disables Home following until Pin; changing pages
or reopening Home preserves that session placement.

Hover fills the entire control in 100 ms and retracts in 75 ms. Frame control
bars use the same effect. Window chrome additionally fades in over 120 ms on
window hover, holds for one second after unhover, and fades out over 180 ms.
Hover bounds include the external controls and a 15 mm margin. Captured
manipulation keeps chrome visible; minimized restore surfaces remain visible. A separate soft gaze spot provides at most a ten-percent
brightness lift on UI surfaces, independent of the captured interaction ray.
The grab circle uses neutral black/grey/white feedback. Its scaling gate keeps
its bounce, while model preview is capped at half a percent; actual scale still
unlocks after five centimetres of separation change.

The large timeline is 20 percent narrower, without frame-step, pan, or zoom
buttons. Its scrub rail, playback, loop, speed, Live, Fit, All and view visibility
remain. ARKit retains its camera-position plot and omits the empty depth-image panel; recorded spatial depth remains available. Window action
buttons grow with distance up to 150 percent, preserving caption/icon ratios.
Control strokes share their physical width and have rounded, joined ends.


## November presentation update

Recording opening reveals 3D data at its final position, then the timeline,
then the remaining panels. In the tutorial only, the timeline and other windows
wait until scaling is completed. Guidance then waits for the reveal sequence
and a short stable interval before appearing. Panel headers retain full height
while expanding horizontally; the body unfolds afterward.
Normal step changes retract guidance over 180 ms before showing the next target.
The drag step is followed by “Scale the 3D data”, completing when scaling begins. Panel reveals wait for release and any scale
correction to settle. Grabbing likewise completes when the interaction begins. Before grabbing, “This is the robot” targets the
recorded camera with a generous angular gaze plane, bypassing scene colliders
and using head direction when eye tracking is unavailable. This avoids relying
on a tiny mesh collider or an unoccluded physics ray. Closing the tutorial menu
opens the reusable “You can now explore freely” completion screen.

Guidance labels smoothly follow their current target with a 350 ms positional
follower and billboard without sideways roll. After 350 ms outside that area, a 1.2-second
follower brings the label back into view. Leaders follow the live target through
the complete removal animation, with a purple edge where the leader meets its
label. The persistent skip control is parented directly below Continue when that action
is present. Otherwise it follows a bottom-centre viewport anchor, including pitch.
Camera and Recorded entities steps require a continuous 750 ms look;
head direction substitutes when eye tracking is unavailable. Persistent Skip is
below the reserved tracking-notification position. Desktop capture and brief gaze
loss do not show an eye-tracking warning; sustained unavailability does.

The immersive introduction plays seconds 12–18 of the original Go2 recording at
half speed, with a rolling half-second of scans capped at 50,000 points per frame.
It retains original point colours and metre units, uses a fixed middle-segment
origin and floor, and streams into a reusable mesh. Its binary frame data and
source provenance are regenerated with `prepare-onboarding-assets.py`.
The startup backdrop separately uses 1,280 soft, individually revealed points
with original recorded RGB and distance-dependent bokeh. Startup audio is a
deep operating-system-style chord with a brighter layer; text screens share a
separate fading ambient bed.
The dots finish revealing half a second before their fade starts; their fade
precedes the wordmark fade. Procedural dark brush volumes at varied depths support narrative text and
actions against the point cloud. Quiet one-shot cues accompany actions, guidance and narrative arrival. These
presentation changes do not establish headset comfort or perceived audio quality.


The invitation and robot introduction use `NarrativeScreen`, a reusable centred
text/actions composition that follows the user with the menu's horizontal head
framing. Its optional hero slot accepts 3D content. Go2 uses a pinned official
Unitree URDF/DAE model with illustrative camera/LiDAR callouts and a retained
BSD-3-Clause licence. Regenerate it with `scripts/prepare-go2-model.py`; the
illustration is a real Unity render made by `Go2ArtworkBake.Run`.
Every replay opening finishes its loading screen before showing the shared
introduction. Each bundled example has its own model and contextual callouts. The recording stays hidden during the robot and
three-second “what it sees” narration, then uses the workspace opening sequence.
Standalone introductions use Continue without an additional skip control. The
tutorial retains its Skip tutorial control.

Time-series panels now expose only icon-labelled Track time and All actions.
Their plot area expands into the removed navigation row. Recorded entities keeps
Filter and separates Windows with a divider and extra spacing; source rows use
pinch-drag, mouse wheel or controller vertical-axis scrolling instead of Later.
README panels use dark backgrounds, bright type and bounded document flow with headings, paragraphs,
local embedded figures and scrolling. Illustrations are transparent PNG renders;
Go2's robot image sits directly below its headline. Recorded document text is
preserved, and switching to ordinary documents restores the original row UI.

Review capture uses a scoped 30 Hz presentation clock and an injected local replay
clock. Each encoded frame comes from a completed application render, with typed
GPU geometry submitted once for that capture camera. Frames stream to the video
encoder; the Unity audio output is recorded directly. The review checks startup
frame coverage, contiguous simulation times, encoded frame counts and normal
replay point submissions. Video-only reviews do not build or claim an APK.

Delivered camera frustums in Go2 and ARKit carry persistent blue camera rings
while their sources are visible. The Go2 model camera callout uses the official
front-camera joint above LiDAR, at the small nose lens. Base rotation strokes
start disabled and receive geometry in LateUpdate as well as before rendering,
so a manually rendered review cannot display their default uninitialized line.


## Example context and interaction update

`ExampleIntroduction` owns immutable example profiles. `ExampleIntroductionController`
owns ordinary introduction sequencing independently of tutorial progress;
`NarrativeScreen` presents the headline and actions. After the headline appears,
it moves upward while the model scales in, then the sensor callouts draw.
Continue accepts input immediately. Titles have no subtitle. Go2 uses the pinned
official model, ARKit a procedural LiDAR iPad Pro matching the capture provenance,
URDF the recorded SO-ARM100 mesh, and MRI a procedural scanner. Sensor descriptions
are deliberately short; camera specifications use delivered calibration and image
activity rather than nominal hardware claims.

`PreviewRotation` owns yaw and hover state, the router retains pointer capture,
and `ExampleHero` alone applies model transforms. Horizontal dragging rotates
without translating. All heroes rotate automatically, including while hovered;
automatic rotation pauses only during active dragging. Hover eases to 103 percent
scale. A fresh introduction resets the initial orientation. Audio lifecycle and
visual sequencing have separate owners; startup has additional gain and scaling
a quieter cue. The XR companion letters overlap slightly.

Source presentation metadata travels explicitly with each local opening request.
A request identity prevents stale failures from cancelling a newer introduction;
metadata is assigned only when the source commits. Go2 and ARKit centering uses manifest-checked bounds scanned across the full
recording, including the Go2 costmap. Scale follows the original geometry fit
policy independently; full-recording bounds do not shrink the dataset. Ordinary animated recordings loop
by default and autoplay one second after their panels finish revealing. Static
MRI and guided tutorial playback remain explicit.

The tutorial keeps an opaque black-to-dark-grey sky gradient, independently of
the saved background preference. Background changes blend over 600 ms. Recording
capture forces this gradient and restores its temporary override on completion.
Hardware passthrough is enabled before revealing it and disabled after the
background becomes opaque.

After grabbing and scaling, the tutorial settles values below 50 percent up to
50 percent and values above 150 percent down to 150 percent of the Scale-step
entry scale. Values inside that inclusive range are preserved. It reveals the camera and other
panels while holding Recorded entities back. Camera gaze precedes Play. The
moving robot receives a five-second playback focus before Recorded entities
appears and the remaining tour continues. Subject captions read “Unitree Go2
robot” and “Phone Camera”; ordinary example openings receive them too. The first
robot gaze can advance while its annotation remains for three seconds.

Highlight entrance uses a drawn shape, then a drawn leader, then a label expanding
from its left edge. Shared timing functions avoid independent entrance schedules.
Example metadata, presentation state, input capture, background blending, audio
lifecycle and geometry rendering retain separate owners. Presentation eligibility
is read from the active phase and completed data/reveal state.

MRI starts with all layers visible and uses bottom layer navigation instead of
playback controls. Its image panel contains only the large image, layer slider
and style selector, with a one-time slider annotation. Its index reads
through the existing tensor slice parameters and sends requests through the same
bounded control path. The selected normalized layer fraction also clips the 3D
volume to that fraction of its displayed height, keeping the bottom portion.
Both normal and adaptive ray marching use the same affine height plane. The
original volume texture, geometry clock, source values and framing bounds remain
intact. GPU checks cover empty, one-third and full visibility, rotated/reflected
transforms, adaptive rendering, and original scalar fidelity.

The walkthrough includes standalone Go2, ARKit, URDF and MRI sections after the
startup, guided tour and normal main-menu navigation. These are production Unity
renders with scripted input and captured application audio, not headset footage.

Bundled README summaries stay below 80 words, omit the exploration section and
preserve illustration aspect ratios. Recorded entities uses All, 3D, Images and
Charts filters, type icons, complete-row hover targets and separate eye actions;
its details sit below the list and Windows is visibly separated. Hidden panels
retain their resources until the reverse reveal completes.

Computer discovery, address and PIN share one page. The keyboard has
aligned QWERTY rows, a symbol palette and a separate numeric PIN layout. Pairing
failures and timeouts report recovery actions. QR pairing returns to scanning
with feedback on failure and never requires a PIN screen.

Menu photographs preserve their original RGB assets. `MenuSpatialImage` adds
bounded stereo parallax from pinned DepthAnythingV2 Small depth maps, with a flat
fallback for unknown images and Reduced Motion. Image input, depth preparation,
rendering and verification remain separate concerns.

The tutorial timeline remains hidden during camera inspection and reveals at the
Play step. Readiness ignores surfaces held by the current tutorial phase. Side
panels retain their original role-specific sizes; only centre panels receive the
25-percent width increase. Illustrated README panels measure their content height
and scroll only when capped. Recorded entities omits the pagination footer and
uses the same visibility-button rectangle for icon placement, hover and input.

On application focus loss, pointer routing releases captures and suspends app
actions. This software behavior does not establish that the physical PICO system
menu gesture has been verified.

### Menu suspension and presentation revisions

The menu starts at 120 percent of its previous uniform scale. Opening it releases
active grabs, pauses a playing recording, and reverses the recording presentation
at twice normal speed. Closing restores the presentation and the previous playback
intent. Source replacement and tutorial restart discard stale resume intent.
The map base and status surface participate in suspension. Panel placement and
visibility choices are retained.

Recorded entities lists all sources without a filter control. Its eye region has
a stronger hover fill than the row. Shared surface gaze illumination uses a wider
soft spot with a brightness floor for dark panels; panel surfaces no longer use
the competing radial color write-back component. Tutorial menu title and resize
controls route through ordinary panel input, retaining captured gestures.

The example transition hold is 2.6 seconds. Recorded subject labels remain until
source replacement, and robot circles have half their previous radius. MRI uses
the CC0 Innerscene mesh with its modeled bore liner, head coil and patient table.
The iPad Pro presentation mesh is original authored geometry with a rounded
11-inch-style enclosure, dual rear cameras and LiDAR; it is not the unavailable
third-party model. Reproduction scripts and asset hashes are retained alongside
the resources. Physical headset appearance and eye-tracking behavior require
separate device verification.

Menu page bodies now scale independently of their outer chrome: ordinary pages
use 1.35× content scale, keyboard pages 1.1×, and the already-wide gallery/loading
pages retain their content scale. Control hit tests use the body frame; exported
tutorial bounds are converted to the outer panel frame. Routine description lines
are hidden. QR/comparison guidance and failures remain visible in the panel body.
The entity browser defaults to 800 × 920, with its selection hint 24 logical units
from the bottom. Narrative strokes use per-element seeds, taller geometry and a
smooth fades at both ends while retaining the blue/green/gold palette.

After binding the main review to a pushed commit, `scripts/dev run -- python3
scripts/create-playthrough.py` records a separate approximately 90-second tutorial
and ARKit playthrough. Its capture mode adds reading pauses, smooth camera
following and subtle head movement. It preserves the main walkthrough and emits
`playthrough.mp4` plus commit/APK provenance in the review folder.

The permanent recorded-subject annotation owns the Go2 robot name throughout the
LocateRobot and RobotPlayback tutorial steps. Those steps retain their gaze target
and timing without a second tutorial callout or outline. Annotation creation is
idempotent for the active recording, including tutorial restarts. The onboarding
regression checks assert exactly one permanent annotation and no tutorial label.

For a label-fix review before committing, `create-playthrough.py --draft` records
without claiming APK qualification. After checks and commit, `--bind-commit --apk`
verifies the existing video and runtime hashes and associates the qualified APK.
