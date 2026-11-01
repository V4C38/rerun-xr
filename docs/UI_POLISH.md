# Headset interaction and UI polish

The main menu and windows now use a continuous captured-ray drag target without
switching translation modes or imposing a second movement-speed cap. Wrist pose
following continues during hover and slider capture; direct-touch scrubbing
compensates for wrist movement. The eye cursor setting covers world targets as
well as UI, and each input frame clears stale indicators before routing.

Back uses the standard button typography. Frame-control targets start at 37.5 mm,
grow at most 1.4× with distance, and keep the combined row inside the panel width.
Recorded Entities eyes have 144-unit targets and matching text/hover offsets.
Instructional text uses a measured description region rather than a fixed small
label laid over controls. The large timeline no longer has timeline-selector or
Hide buttons; its active timeline remains visible in the header.

Browse examples and its submenu were removed. Local replays retains bundled and
installed recordings. Cancelling an opening retires its owned work, hides the
scene, windows, wrist timeline and circle, and returns to the main menu. A newer
source cannot be cleared by an old completion. Verified offline files remain.

ARKit has one colour-image window and one recorded description window. Its right
column shows Depth and Camera position (m). The latter is explicitly derived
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
