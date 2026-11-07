# Headset interaction and UI polish

The main menu and windows now use a continuous captured-ray drag target without
switching translation modes or imposing a second movement-speed cap. Wrist pose
following continues during hover and slider capture; direct-touch scrubbing
compensates for wrist movement. The eye cursor setting covers world targets as
well as UI, and each input frame clears stale indicators before routing.

Back uses the standard button typography. Frame-control targets start at 37.5 mm,
grow at most 1.5× with distance, and keep the combined row inside the panel width.
Recorded Entities eyes have 144-unit targets and matching text/hover offsets.
Instructional text uses a measured description region rather than a fixed small
label laid over controls. The large timeline no longer has timeline-selector or
Hide buttons; its active timeline remains visible in the header.

Browse examples and its submenu were removed. Local replays retains bundled and
installed recordings. Cancelling an opening retires its owned work, hides the
scene, windows, wrist timeline and circle, and returns to the main menu. A newer
source cannot be cleared by an old completion. Verified offline files remain.

ARKit has one colour-image window and one recorded description window. Its right
column shows Camera position (m) above Depth. The latter is explicitly derived
from 324 recorded camera-transform samples in the original root RFU frame, with
original integer timestamps and gap markers. Its bounded, hashed presentation
index leaves source scenes and the recorded blueprint unchanged. Follow, All,
pan and zoom reuse the existing plot renderer without seeking geometry.

Opaque calibrated camera images write depth before transparent scene decoration.
Transparent/fading layers retain blending; the floor/grab circle participates in
depth testing and normal transparent sorting. Nearer content remains visible.
Verified metric bundled recordings have a reversible 1:1 scale detent with the
same 5 cm travel resistance as the initial two-hand scale gate. Scaling beyond
1:1 remains available.

## Launch, tutorial and replay navigation

Every launch repeats the branded 3.5-second startup and offers the tutorial.
The wordmark draws for two seconds, holds for half a second and fades for one.
The XR companion has tight internal letter spacing; the separator after Rerun
is retained. A quieter consonant pad, animated gradient strokes and sparse,
blurred points projected from the original Go2 LiDAR accompany the logo.

The introduction places a bounded Go2 LiDAR snapshot around the user in original
metre units. Only translation and heading align the cloud with the tracked floor
(or a 1.65-metre head-height fallback). Points build over 1.5 seconds and the
accent sentence softly reveals from left to right over 1.6 seconds. Continue is
highlighted after three seconds and the scene waits for it; audio and content
fade out together over 0.6 seconds.

Tutorial outlines start after their target has fully appeared, draw in half a
second, and use the theme's 0.24-degree apparent stroke width. Panel geometry,
grab-circle widths and the stereo silhouette compensate for viewing distance.
Guidance selects the visible recorded-camera window rather than its hidden
source canvas. Labels fit their text, face the user, avoid the highlighted
content in projection, and smoothly move with a leader attached to the outline
and the label's lower-left border.

The main menu has one wide hero, a gear settings action, a two-card carousel
starting with Go2 and ARKit, All replays and a separate desktop-connect action.
Arrow presses move one card over 0.25 seconds. Back preserves the carousel
position; a fresh launch resets it. Whole-menu visibility uses the shared panel
reveal, while submenu navigation crossfades content over 0.12 seconds without
replaying the panel reveal.

Recording opening shows the selected preview and title, a determinate bar aligned
with Cancel, and actual completion stages. Optional progress callbacks on bundle
extraction and package verification report processed bytes. Transfer, extraction,
verification, preparation and initial presentation map to monotonic progress;
progress never advances merely because time passes. Original package formats,
checksums, cancellation and source ownership remain unchanged.

User-review builds use `scripts/create-review.py` to produce the launch, complete
tutorial and normal-menu walkthrough (including carousel navigation), selected
screenshots and APK/source provenance in `Development/Review Data` before the
final review commit. After committing, `--bind-commit` verifies the runtime, APK
and video hashes and updates only provenance. The recording
uses production Unity rendering and synchronized app soundtrack assets. Physical
headset verification and installation are reported separately.

## Verification

`scripts/dev run -- python3 scripts/verify-ui.py --android` includes production
renders, pointer and drag checks, original-data replay, held MRI interaction,
window visibility and package/signing/source-inventory guards. Added checks cover
continuous high-speed dragging, direct-touch wrist compensation, cursor settings,
360 wrist-follow pose samples, two camera-eye offsets for depth ordering, and
actual Cancel presses during validation/staging followed by opening another source.

`scripts/run-unit-tests.py` is shared by local and GitHub-hosted unit runs. Client
checks include Python lifecycle tests and full C# protocol, package, preferences,
network and audio suites. Rust runs all non-ignored workspace library/bin tests;
authentic external-corpus integration cases remain explicitly separate.

The automatic Unit tests workflow replaces the old loop-only UI workflow. Manual
host-distribution and SDK compatibility workflows remain. Both hosted jobs and
the aggregate check passed at commit `5bf23bf`:
https://github.com/V4C38/pico-rerun-xr/actions/runs/41318282757

GitHub currently rejects branch protection/rulesets for this private repository
with HTTP 403, requiring GitHub Pro or a public repository. The workflow fails if
any unit job fails or is unexpectedly skipped; server-enforced merge protection
requires the account feature. The repository remains private.

README images are actual Unity runtime captures. Physical HMD checks are reported
separately; no capture or software test implies completed headset acceptance.
