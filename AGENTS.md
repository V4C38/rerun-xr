# Build storage and cleanup

These instructions apply to this repository and its agents' outputs under
`/Volumes/M2_EXT_1/Development`. The user has authorized routine cleanup of
obsolete, reproducible build artifacts. Perform that cleanup as part of build
work without asking for approval again.

## Avoid accumulating compiler outputs

- Reuse the configured external `CARGO_TARGET_DIR` (normally
  `Development/Caches/cargo-target`) for compatible sequential builds. Cargo already
  reuses and replaces its outputs; do not create a new compiler cache for every
  task, feature, checkpoint, or verification attempt.
- Install required runnable preparation and host tools under
  `Development/Toolchains/rerun-xr/bin`, outside disposable `Builds` outputs.
  Compiler caches are reproducible; installed tools must remain available when
  build artifacts are removed.
- Use a separate target directory only when concurrent builds, incompatible
  toolchains/options, or an explicit isolation requirement justify it. Never
  copy or clone a complete existing compiler cache into a new task directory.
- Treat isolated Rust targets, Unity disposable-project intermediates, managed
  `bin`/`obj`, and installer-test staging directories as temporary. Once the task
  is validated and any required artifacts/evidence are saved, remove the
  temporary outputs created by that task before reporting completion.
- Do not run blanket `cargo clean` against the shared target directory. Preserve
  shared tools and binaries needed by ongoing work.

## Preserve working builds and evidence

- Before deleting anything, inspect running processes and open files. Never
  delete an executable, library, compiler output, installation, or data/cache
  directory used by a running build, server, emulator, verification, or soak
  test. Finder browsing a directory alone does not make it an active build.
- Keep the latest validated runnable build for each supported platform and one
  previous known-good build for rollback. Do not replace a known-good build
  until its replacement passes validation. If the current build cannot be
  identified reliably, preserve it and clean only clearly disposable outputs.
- Preserve source code, uncommitted changes, signing material, datasets, SDKs,
  toolchains, emulator data, checkpoint archives, and evidence referenced by
  documentation or manifests. Some `Builds` subdirectories contain unique
  source snapshots, scripts, reports, or captures: never delete the whole
  `Builds` tree or infer disposability from its name alone.
- The server observed during the October 23 cleanup runs from
  `Builds/distribution-expanded-next/installs-v2/native/bin/rerun-xr-server`
  and uses `Builds/pico-integration-20261023`. Preserve those paths while in
  use; recheck actual processes on future tasks rather than assuming these
  will always be the current build.
- Clean other agents' outputs only after confirming they are obsolete,
  reproducible, and unused. Coordinate with agents doing concurrent work.

## Check space and finish cleanup

- Check external-drive free space before large builds and after cleanup. Below
  30 GiB free, clean confirmed obsolete generated outputs before starting a
  large build; do not silently fill the drive with another isolated cache.
- Remove obsolete intermediate outputs rather than retaining all old builds.
  Older runnable packages beyond the retention rule may be removed only when
  reproducible and not required by retained evidence or an active task.
- Report the folders removed, actual space recovered, and remaining free space.
  APFS clones and hard links share storage, so directory sizes cannot be summed
  to predict reclaimed space; measure filesystem free space before and after.

# Test scope and timing

- During implementation, use only focused checks that resolve a concrete
  uncertainty in the code being changed. Skip interim test runs when inspection
  is sufficient. Do not run broad or long test suites after each small feature,
  edit, or implementation step.
- Finish the requested implementation before running one full validation pass
  covering the relevant scope and required qualification gates. Batch related
  changes into that final pass; do not treat each small feature as a separate
  reason to repeat full validation.
- If final validation fails, fix the failures and rerun only the affected tests
  and their actual dependents. Preserve passing results whose inputs remain
  unchanged. Do not restart the full suite after each fix, harness adjustment,
  or retry.
- Repeat a broad suite only when changes invalidate its coverage across that
  scope, or the user explicitly requests it. Before doing so, explain what
  changed and why targeted checks cannot establish the required confidence.
- Select the smallest useful test command. Check what an aggregate verification
  script runs before invoking it; do not use an aggregate script for a targeted
  check if it also restarts unrelated expensive suites, builds, or packaging.
- For documentation-only changes, inspect the diff and formatting; do not run
  application tests or builds.

# UI regression verification

- Before committing Unity UI, input, navigation or playback changes, run
  `scripts/dev run -- python3 scripts/verify-ui.py --android` on the final code.
  This gates Python lifecycle tests, the managed loop policy, production UI
  renders, hand/eye input, window controls, layout bounds and Android packaging.
- After fixing a failed check, rerun the affected suites and their actual
  dependents. When software checks on the completed code have passed separately,
  `scripts/dev run -- python3 scripts/verify-ui.py --package-only` builds and
  inspects the APK without restarting those checks; it does not claim to rerun
  software verification. Preserve and report the separate evidence.
- Inspect the generated screenshots. Passing geometry assertions alone does not
  establish readable text, sensible icon spacing or balanced layouts.
- Retain the portable replay/source-switching regressions through
  `scripts/dev run -- python3 scripts/verify-local.py --existing-build` when using
  an already qualified, unchanged native host. Rebuild native code first if it
  changed. Report physical headset checks separately from software evidence.

# Milestone workflow and commits

- Before committing or pushing to main, run the test suite on the completed
  changes and resolve failures. Run `scripts/dev run -- python3
  scripts/run-unit-tests.py all`, plus the applicable Unity and Android checks
  below. A successful build does not substitute for passing tests. Inspect the
  remote CI results after pushing and fix any failures before handing off.

For a milestone or large change, follow this order:

1. Complete all implementation changes in the milestone.
2. Run one full validation pass for the relevant scope on the completed changes,
   including required qualification. Fix failures and rerun only the affected
   checks and their actual dependents, following "Test scope and timing" above.
   Preserve valid results for unchanged inputs.
3. Create and inspect the walkthrough video and selected review screenshots.
4. Create the milestone commit and push it. Bind the existing review media to
   that commit after checking its source, APK and video hashes.

- Use one coherent final commit per milestone. Do not commit every small fix,
  test failure, retry or build invocation.
- For genuinely long work, use an occasional substantial checkpoint only when
  needed to protect incomplete work before an interruption, risky operation or
  handoff. Label it WIP, explain what remains, and do not claim it is validated.
  A validation retry alone is not a checkpoint milestone.
- Do not leave an entire long task unsaved, but avoid excessive commit churn.
  If the user requests consolidation, fold the task's WIP commits into its final
  milestone commit and use a lease when pushing rewritten history.
- Keep commits focused and descriptive. Preserve unrelated user changes and do
  not commit secrets, compiler outputs, disposable frames or unrelated artifacts.
- When pushing is authorized, push the completed milestone and report its ID.

# Review media for user-review builds

- Keep walkthroughs and other review videos directly in
  `/Volumes/M2_EXT_1/Development/Review Data`, with `index.html` at the top level.
  Put voice auditions in `voice/`, selected images in `screenshots/`, and review
  metadata, logs and supporting evidence in `metadata/`. Preserve the existing
  `soundscape/` collection. This organization follows the user's latest review
  preference and supersedes the previous flat-folder rule.
  On each completed review, replace the usual `walkthrough.mp4` and remove obsolete
  review files after checking they are unused. Keep index/media links and hash
  binding compatible with the organized layout. Internal test builds do not
  require new review media.
- When the user requests video without an APK, run `scripts/dev run -- python3
  scripts/create-review.py --video-only --keep-staging`. Do not build an APK.
  Bind the inspected runtime and video hashes; APK checks apply only to APK reviews.
- After build qualification, run `scripts/dev run -- python3 scripts/create-review.py`
  to create the review package without rebuilding or installing the APK.
- Create and inspect the walkthrough video and selected screenshots BEFORE
  creating the final user-review commit. This order is mandatory. If review
  reveals an issue, fix it and refresh the required checks/media before committing.
- After the final commit, run
  `scripts/dev run -- python3 scripts/create-review.py --bind-commit` to attach
  its identity to the existing media. Binding must verify the qualified runtime,
  APK and video hashes; it must not re-record or replace the video after commit.
- The video must always show these three parts, in order:
  1. The startup / launch screen.
  2. The tutorial flow.
  3. A short walkthrough of the normal main menu outside the tutorial.
- Capture real application rendering and transitions. Clearly identify Unity
  captures versus physical-headset recordings; do not present a slideshow or
  fabricated animation as an application recording.
- Include a short index with the build/commit identity, APK location, screenshot
  captions, and video chapter times. Link the folder and video in the handoff.
- Inspect the selected screenshots and the encoded video before handing them
  over. Remove disposable raw capture frames after the review video is verified,
  while preserving the review package and its build provenance.

# Emulator approval

- Do not start or run the PICO/Android emulator without the user's explicit
  approval. General implementation or verification requests do not grant that
  approval. Use host tests, compilation and Unity software rendering when emulator
  approval has not been given, and report device runtime qualification separately.

# Button activation

- Every visible application button must reject activation for its first 0.5 seconds.
  Use the shared button visibility/admission owner; do not add per-screen timers.
  Hiding and showing a button, or returning from application focus/pause loss,
  restarts admission. A rejected early press must be released before a new press
  can activate the button; holding through the delay must never activate it.

# Spatial UI orientation and narrator controls

- Keep application text and button surfaces gravity-upright through the shared UI
  orientation policy. Head roll must never rotate their baselines sideways. Apply
  the policy at pose owners so content, chrome and hit tests use the same frame.
  The anatomical wrist menu is the explicit exception: preserve its wrist plane.
- Wrist and bottom-circle timelines must billboard toward the viewer in both yaw
  and vertical pitch. Pitch is allowed; sideways roll is forbidden. Use the shared
  viewer-facing no-roll policy for their rendered and interactive surface frame,
  including filtered motion and freely placed timelines.
- Keep Skip at a fixed world size of 180 x 56 mm and its centre exactly 180 mm
  below the rendered narrator sphere along world up. Head pose, distance,
  narration/caption changes and sphere breathing must not reposition or scale it.
  Reserve its slot and place captions below it rather than moving Skip. Caption
  wrapping may change its bounded footprint, but head pose and viewport edges
  must not translate the sphere-relative caption anchor.
- Narrator placement has one owner, selected in this priority order:

  | Priority | Placement context | World-space seat |
  | --- | --- | --- |
  | 1 | Tutorial or recording-introduction text | Authored reading position when present; otherwise beside the active text bounds. |
  | 2 | Main menu | Established upper-left seat outside the actual menu left edge. |
  | 3 | Recording | Immediately outside the right-hand panel column right edge, vertically centered on the column. |
  | 4 | Startup before UI | One initial world-space position until a UI context exists. |

- Derive seats from presented text/panel bounds, including chrome. Reserve the
  recording column slot while panels load or temporarily hide. Reserve the whole
  companion group (sphere, fixed Skip slot and captions) with a 25 mm gap from
  adjacent UI. Recording placement must never derive from camera heading.
- Store placement context kind, logical owner identity, world anchor and local
  drag offset together. Dragging follows that anchor within the current view;
  view changes reset the offset and destination/path caches while preserving
  movement velocity and the existing speed/acceleration limits. Collision
  adjustments stay local to the selected seat, without previous-view fallbacks.
- Tutorial/intro text keeps priority over an open menu until the text disappears.
  Closing the menu returns to recording; ending an intro returns to the current
  menu or recording seat. Preserve intentional sphere-over-text choreography
  while protecting Skip, captions and controls during travel and reveal.
- Placement and narration ownership are independent. Ordinary answer captions,
  eye hover, selection, LLM focus and metadata enrichment cannot change placement
  context. Placement changes cannot restart VO or change stable narration IDs;
  deliberate recording reopenings still create fresh narration identities.
- Preserve the shared 0.5-second button admission rule. Verify orientation,
  placement and matching hit geometry in production rendering fixtures; report
  physical-headset observations separately from software evidence.

# Recording manipulation, lasers, and hands

- Recording-content grabs acquire actual presented geometry, independently of
  selection/writeback. Capture the presented pose and local material point; the
  first unchanged sample must not move the data, including during settling.
- Explicit content dragging/scaling preserves the full XYZ grabbed point.
  Automatic bottom anchoring and disc/rim gestures remain separate. Panel resize
  handles retain their opposite-corner behavior.
- Laser-only drag displacement uses D=0.30 m, u=clamp(r/(2D),0,1),
  f=D*(2u-u*u), limited to 0.5 m/s. The 30 cm bound is world displacement per grab,
  not hand travel or elapsed time. Eye/direct-hand manipulation is unchanged.
- Laser visibility requires existing reach/mode gates plus anatomical palm roll
  from -25 through inward 90 degrees, mirrored by hand; reentry uses a 2 degree
  inset. Rendered skin, head roll and ray pitch must not define this angle.
  Invalid targets hide immediately; valid held captures remain targets. Boot,
  including tracking wait and branding, suppresses and resets laser visuals.
- Beams/tips draw once after application UI, sphere and hands, before final blit
  on the original XR target. Do not infer native SPI correctness from paired
  ordinary cameras, or reintroduce independent endpoint smoothing.
- Hand alignment changes require raw tracked versus rendered landmark evidence,
  correct XR origin/update phase, and independent measured anatomy. Never patch
  misalignment with guessed global offsets. Cuff depth and visible coverage must
  agree, and smooth normals must preserve anatomical seams.
- Preserve the previous known-good APK under a distinct rollback filename when
  replacing the shared/Desktop APK. Candidate source/config restoration and
  installed hashes are software gates; native stereo and wearer hand alignment
  are separate acceptance gates. Explicit user authorization can permit delivery
  before physical acceptance, but the unverified status must remain recorded.
