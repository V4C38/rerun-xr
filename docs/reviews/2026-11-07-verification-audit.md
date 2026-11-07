# Verification cost audit — 7 November 2026

The excessive turnaround has two causes: repeated execution of already-passed
checks, and a genuinely expensive release Android build. There is no evidence of
a required cyclic dependency that needs the full gate to restart repeatedly.

## Confirmed duplication

| Finding | Evidence | Correction |
| --- | --- | --- |
| Shared managed suites execute 10 times during portable verification. | `scripts/verify-local.py` invokes the managed executable for 10 fixtures. `clients/dotnet/RerunXRClient.Tests/Program.cs` runs its shared suites before dispatching fixture arguments. The retained portable log contains 10 passes each for pose-derived plots, placement preferences and archive integrity. | Build the managed harness once, run shared suites once, then run only each fixture's transport assertions. |
| A full Android UI gate launches Unity 9 times, plus another launch for review capture. | `scripts/verify-ui.py`: four edit-mode suites, two onboarding scenarios, MRI, original examples, Android build. `scripts/create-review.py` launches Unity again. | Batch compatible suites in a warm Editor. Extract result-returning suite methods: the present entrypoints call `EditorApplication.Exit`, so simply chaining them will not work. Keep fixture isolation. |
| APK baseline checks are repeated through a diamond-shaped subprocess chain. | Audio → Geo → Categorical → Placement. Placement runs both Table → Splat → Presentation and Connectivity → Presentation. Both Presentation runs invoke the Android decoder checker. | Build one package-inspection context; read/hash the APK and metadata once, run each distinct assertion once, and retain separate feature results. |
| Targeted UI invocations still rerun global preflight suites. | `--checks onboarding` still runs Python discovery and managed `loop-only`; `--android` also unconditionally runs prepared-package, MRI and original-example checks. | Make phase selection explicit and independently runnable. Cache successful results by relevant input fingerprints. |
| Failed attempts discard the practical value of passed results. | The runner has no resume receipts and overwrites logs at fixed paths. | Store per-phase inputs, status, elapsed time and outputs; rerun failed or invalidated phases and actual dependents. Preserve per-attempt timing logs. |
| Layout-only rendering missed a production overlay interaction until the video review. | The hero rendered correctly in the edit-mode fixture but its custom gradient material was replaced in play mode. | The render check now applies the production overlay and asserts custom-material retention, catching this before another expensive build. |
| Python preflight creates seven separate temporary C# harness builds. | Seven test call sites use `tests/csharp_harness.py`, which creates a fresh project and runs `dotnet run`. | Keep these focused checks, but group compatible harnesses or cache compilation by source hash. This is a smaller cost than Unity/native compilation. |

The APK call graph is a repeated common dependency, not a cycle:

```mermaid
flowchart LR
  Audio --> Geo --> Categorical --> Placement
  Placement --> Table --> Splat --> Presentation[Presentation: invoked twice]
  Placement --> Connectivity --> Presentation
  Presentation --> Decoder[Decoder: invoked twice]
```

## Cost observed in this milestone

- I started six full `verify-ui.py --android` attempts in this session, alongside
  targeted diagnostic runs. Earlier full attempts failed before Android
  packaging. Repeating all four static Unity suites after small harness fixes
  was unnecessary orchestration on my part.
- Several retries corrected harness issues: reflection arguments and assertions
  that used editor wall time or read state before enough rendered frames.
  Genuine application issues were also found, including the hidden camera target
  and grayscale texture import. Those fixes needed checks, but not a full restart
  of every unaffected suite after each correction.
- The successful gate performed one actual Android build, with 2,379 Bee build
  actions. IL2CPP code generation alone took 239 seconds and native linking took
  53 seconds; native compilation was the dominant remaining build cost. The
  build uses Release IL2CPP optimization even though it is a Development player.
  The subsequent review found a real hero-material override bug; its focused
  rerun and incremental APK rebuild are necessary because shipped code changed.
  That is distinct from restarting all unrelated suites for a harness-only fix.
- Editor initialization markers in this run appeared at 84.3 seconds for the
  complete tour, 42.6 seconds for Skip, 94.5 seconds for MRI and 82.7 seconds for
  original examples. These are process-relative markers, not isolated timing
  measurements of startup, and must not be presented as exact test durations.
- Logs are overwritten between attempts, so a precise total for all historical
  retries cannot be reconstructed reliably. Future timing receipts are needed.

## Revised execution policy

Finish the milestone's implementation before the acceptance pass. Run checks,
fix failures and rerun the affected checks and their real dependents. Preserve
passed evidence when its relevant inputs have not changed. Create and inspect
video/screenshots next, then make and push the milestone commit. Bind that commit
to the existing review package without changing the recorded video.

The repo rules now state this order. `verify-ui.py --package-only` now allows
packaging to resume without rerunning separately completed software checks, and
its receipt explicitly records that narrower scope. The other structural runner
optimizations above remain audit recommendations, not implemented changes.

## Optimization order

1. Fix managed dispatch so shared suites run once, and build its executable once.
2. Flatten nested APK checks into one inspection with unique assertions.
3. Add phase timing and fingerprinted resume receipts, including relevant assets,
   build settings and native plugins rather than only source code or commit IDs.
4. Batch the four edit-mode Unity suites, then consider sharing play-mode startup
   and recording the required walkthrough during the verified tutorial run.
5. Reuse a qualified APK when player inputs are unchanged, especially after an
   Editor-only harness or documentation correction. Keep a distinct, measured
   iteration-build option; do not silently trade away headset runtime performance
   by changing Release optimization everywhere.

Do not remove source-fidelity, cancellation, hand/eye routing or visible-layout
assertions merely to reduce time. Opening the same dataset for rendering and
cancellation tests can cover different behavior; select those groups based on
changed code rather than treating every repeated dataset open as a duplicate.
Physical headset checks remain separate from software qualification.
