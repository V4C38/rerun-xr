# Tutorial menu recovery — 8 November 2026

The wrist menu remains available through startup, tutorial steps and example
introductions. Its input is routed before tutorial restrictions, and a screen
recovery button appears when hand tracking is unavailable. Opening it pauses the
current introduction instead of discarding the introduction state.

Menu collapse is presentation state: layout bounds, map centre and manipulation
pivots retain their full-size values while content collapses and reappears. Hidden
content cannot be grabbed. Hiding one source closes its panel only when no other
visible sources share that view; hiding the costmap therefore preserves the LiDAR
scene. Camera panels retain their reveal admission when the
tutorial introduces the timeline, avoiding a second close/open cycle.

Menu image relief uses one stable reference per menu root after its opening
animation has completed. Every image profile uses 150 mm relief; page-body scaling
is compensated so internal content enlargement does not change relief strength.
The global gaze response has a smaller radius and lower gain, including its
additive contribution.

## Review sequence

For this milestone the user requested APK and both videos before tests. The
pre-review APK receipt records the restored runtime identity and APK hash.
`verify-ui.py --android --existing-apk` runs software qualification and then
inspects that exact artifact, rejecting changed runtime inputs or APK bytes.
`create-review.py --associate-apk` attaches qualification to the already recorded
walkthrough without replacing either video. Final commit binding verifies the
runtime and media hashes again.

Both recordings are Unity production rendering with scripted input, not physical
headset recordings. The shorter playthrough includes startup, the complete
tutorial and a brief ARKit visit. No headset is connected for this milestone.

## Qualification and media

- `scripts/dev run -- python3 scripts/verify-ui.py --android --existing-apk`
  passed on the completed code: 45 Python tests, managed loop policy, production
  renders, hand/eye input, window controls, menu relief, layout bounds, normal and
  small-scale tutorials, Skip, MRI/original examples and Android package checks.
- `scripts/dev run -- python3 scripts/verify-local.py --existing-build` passed
  against the unchanged native host, including source switching and cache reuse.
- The full walkthrough is 207.87 seconds; the paced playthrough is 102.37 seconds.
  Both include startup, the tutorial and normal menu use. The paced playthrough
  briefly visits ARKit and omits only the editor recovery HUD from rendering;
  wrist controls remain available in the application.
- Encoded videos and selected production screenshots were inspected before the
  final commit. The restored scene retains full workspace scale and LiDAR draw
  submissions after the tutorial menu closes. Home's first/reopened reference
  render is identical in the focused image-depth regression.
- The APK copied to Desktop was renamed by the user to `RerunXR_v3.apk`; its hash
  still matches the qualified APK. No physical-headset checks were performed.

User-requested storage cleanup removed 104 obsolete APKs and the unused old
`Builds/dotnet/bin` and `Builds/dotnet/obj` intermediates. Three recent APK builds,
source snapshots, datasets, reports and the shared Rust compiler cache were
preserved. The detailed removal inventory and measured filesystem recovery are
retained with the review package; logical file sizes were not used to estimate
reclaimed space.
