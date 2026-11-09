# AI assistant qualification — 2026-11-09

Implementation branch: `ai-assistant`. Setup and capability boundaries are in
[AI_ASSISTANT_IMPLEMENTATION.md](AI_ASSISTANT_IMPLEMENTATION.md).

## Completed software checks

- Portable assistant: **334 assertions**, covering immutable state, source and
  user-intent fences, locked attention, acknowledged memory, typed tools,
  narration completion, clear-highlights and late-reply rejection.
- Python UI/lifecycle regression suite: **45 tests**. Production Unity window,
  layout, input, tutorial variants, MRI interaction and all four original example
  replay checks passed on the completed runtime.
- All four portable/Unity/Android API/Editor compilation targets passed.
- Backend and semantic suite: **48 tests**; MRI coordinate invariants and actual
  installed-worker qualification passed. Native source preparation, original pose
  export, paired HTTP gateway and existing portable replay/source-switching checks
  passed with the rebuilt native host.
- Actual host speech inference: **20 TTS cases and 7 ASR round trips**. Android
  Java compilation and **50 JVM API checks** passed. These establish host inference
  and API compatibility, not headset JNI execution or headset recognition quality.
- Actual production Unity rendering proved visible original-data Go2/ARKit paths
  and inferred MRI surfaces, rather than counting label pixels. Plot hide/reveal
  retains the same source and requires a new completed camera frame. MRI checks
  exercised six simultaneous regions, clear, then a seventh region; original
  recording data, plots and historical memory survive clearing.
- APK qualification passed: original bundled recordings, audio contents and size,
  ARM64 speech libraries, actual DEX class definitions, pinned speech-pack identity,
  microphone permission and the nonexported private speech service. Voice model
  weights are provisioned separately from the paired host.

Independent subsystem agents reviewed the semantic pipeline, speech/narrator,
portable agent runtime and SOLID/state ownership. The final focused audit found
no remaining blocker in clear-highlights, pending-work ownership or late replies.

## Evidence

Evidence is retained under `/Volumes/M2_EXT_1/Development/Builds/ai-assistant`:

| Evidence | Location relative to that directory |
| --- | --- |
| Native/portable local replay | `verify-local-final.log` |
| Real paired host/worker HTTP and four source-bound catalogues | `host-final/verification.json` |
| Installed worker and retained wheel identities | `python-package/final-qualification.json`, `python-package/retention.json` |
| MRI source, inference and all 31 surfaces | `mri/all-regions-bundle-qualification.json`, `mri/all-regions-surface-qualification.json` |
| Final affected source render checks | `assistant-qualification/verification.json` |
| Actual MRI and path render receipts | `assistant-anatomy/verification.json`, `assistant-trajectory-go2/verification.json`, `assistant-trajectory-arkit/verification.json` |
| Narrator render captures and policy checks | `assistant-presentation/verification.json` |
| Completed UI software suites | `verify-ui-final.log`, `ui-audit/` |
| Final Android packaging checks | `verify-ui-package-final.log`, `ui-audit/bundled-apk.json`, `ui-audit/speech-package.json`, `ui-audit/source-identity.json` |
| Measured obsolete compiler-object cleanup | `final-cleanup.json` |

The full `verify-ui.py --android` invocation completed its software suites and
built the APK; its final fixture check initially used the task build directory
instead of the existing prepared examples directory. After correcting that
verification-script path, `verify-ui.py --package-only` passed. Its receipt
explicitly records reused software checks; it does not claim those suites reran.
No application runtime source changed between these checks.

The user-review package is directly in
`/Volumes/M2_EXT_1/Development/Review Data`. Its metadata binds the qualified APK,
runtime sources and inspected Unity walkthrough to the final milestone commit.

## Pending integration acceptance

Live OpenAI execution requires the user's host-side API key and remains untested.
Physical PICO acceptance must check JNI execution, microphone/audio routing,
first-word capture, gaze calibration, speech latency, memory/thermal behavior and
long-session stability. No emulator was used for these final qualification runs;
the user's explicit approval is required before starting one.

Prepared example replays remain partial previews. MRI regions are unreviewed
model estimates; simplified surfaces are display approximations. A stop does not
prove that a robot is stuck, and authored URDF animation is not measured motion.
