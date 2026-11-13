# AI assistant qualification — 2026-11-09

Current release status: [release qualification](RELEASE_QUALIFICATION.md). Device qualification is user-owned; historical measurements below are evidence for their recorded builds.

Implementation branch: `ai-assistant`. Setup and capability boundaries are in
[AI_ASSISTANT_IMPLEMENTATION.md](AI_ASSISTANT_IMPLEMENTATION.md).

## Current cloud speech and standalone qualification

The selected voice is **Cedar Lower**. All 36 authored lines match the live
OpenAI profile; manifest, original text and PCM integrity checks passed. Earlier
local speech findings below are historical and do not describe the current APK.
Local inference models, ONNX runtime and provisioning have been removed.

- Direct OpenAI reasoning with the production local knowledge provider passed
  across all four examples: 10 provider calls, no fabricated evidence references.
- Local knowledge parity passed 439 C# checks and 215 independent Python queries.
  The installed worker converted the original Go2 recording and emitted its
  portable knowledge companion; its 40 packaged source files match this checkout.
- Actual production cloud speech passed two live API calls: Cedar Lower streamed
  68,400 PCM frames with a matching content receipt, and transcription recovered
  the selected sample. No microphone or audio device was used.
- Cloud speech passed 24 transport/PCM assertions, 7 Java capture/VAD assertions,
  Android SDK compilation and four Unity API compilations. The 2.5-second endpoint
  and empty-input rejection were exercised without a physical microphone.
- Final `verify-ui.py --android` passed all production UI groups, both tutorial
  scales and skip, MRI interaction, all four original examples and APK packaging.
  Source identity remained unchanged throughout. The Go2 tutorial asserts its
  label is at least 7.5 cm forward of the highlighted card.
- Portable replay/source switching passed again with the unchanged native host.
- Private APK key presence and complete source/index exclusion passed.
- All five assistant render checks passed: narrator, authored PCM, anatomy,
  original Go2 path and original ARKit path. The app-control fixture passed.
- Both final walkthroughs passed independent saved-audio verification and were
  visually inspected before commit. Captures are real Unity rendering; batch
  process output is muted without changing system volume.
  No emulator was started. Physical headset microphone, eye tracking, network
  playback and comfort remain device checks.

Evidence: `cloud-speech-api`, `local-knowledge`, `direct-openai`, and
`python-package/standalone-cloud-qualification.json` under the build directory.

## Earlier software checks (historical local speech build)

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

Live OpenAI reasoning subsequently passed against all four recording companions; see AI_ASSISTANT_IMPLEMENTATION.md.
Physical PICO acceptance must check JNI execution, microphone/audio routing,
first-word capture, gaze calibration, speech latency, memory/thermal behavior and
long-session stability. No emulator was used for these final qualification runs;
the user's explicit approval is required before starting one.

Prepared example replays remain partial previews. MRI regions are unreviewed
model estimates; simplified surfaces are display approximations. A stop does not
prove that a robot is stuck, and authored URDF animation is not measured motion.

## Persistent narrator follow-up

The follow-up replaces the textured sphere with a 78 mm glass/core/wisp object
(three draw calls, 4,384 triangles). A dedicated final render pass preserves its
visibility above menu and narrative UI without an extra scene copy. Actual opaque
UI pixel tests, not just hierarchy flags, verify this behavior. Motion checks at
30/72/90 Hz measure returned navigation poses, retargeting, bounded braking,
head turns, protected-UI detours and crowded-view continuity. Hero reading lanes
are also checked at 0/10/20-degree downward view angles.

The user selected **Michael**, a calm/deeper American male voice. Authored and
dynamic English speech use the same Kokoro v1.0 speaker16 at natural speed and
pitch; Mandarin uses male Yunxi50. The qualified local runtime is sherpa-onnx
1.13.8 with its supported US-English G2P frontend. The newer2.0.1 frontend rejected
or omitted words outside its lexicon; it is retained for rollback rather than
used for the new voice profile. Notices include the corresponding eSpeak/source
licenses; the runtime is not described as Apache-only.

All33 authored clips are shipped as small lossless assets, so primary screens
speak before native-model setup. Their shared catalogue, imported PCM hashes,
real DSP cursor, completion/cancellation and captured envelope are verified.
The capture driver waits for narration and records a real speech stem, primary
cue receipts, and the same visible orb identity on every frame. Post-encode
qualification runs pinned ASR on the actual speech stem and encoded mixed audio;
it never adds a separate voiceover.

Follow-up evidence under the same build directory includes
`narrator-qualification.json`, `narrator-final-ui.log`,
`authored-narration/unity-playback-verification.json`, `speech-api/`,
`host-male-g2p/verification.json`, and `python-package/narrator-qualification.json`.
The current review folder retains `narration.json`, `narration-stem.f32`, and
`narration-verification.json` alongside the encoded walkthrough.

The host speech audit at `local-speech-male-g2p-us/verification.json` retains its
strict diagnostic result honestly: all24 synthesized samples are finite and
unclipped and8/9 keyword roundtrips match exactly; the remaining recognition is
“HIP A CAMPUS” for “hippocampus.” This is a recognized spelling/segmentation limit,
not evidence that a strict exact-word test passed. Physical-headset and live
OpenAI acceptance remain pending as described above.

### Short narrated preview checkpoint

The short Unity preview is available at
`/Volumes/M2_EXT_1/Development/Review Data/narrator-preview.mp4`.
It covers startup, the invitation/introduction/Go2 hero text and the normal main
menu; it deliberately skips the remainder of the tour and is not full-tour or
physical-headset qualification. Its encoded video SHA-256 is
`cc0164ee079888d2c1d5d44d1f2c617b2f16620587c57c229cd1b093406e6dce`.

The real speech stem and encoded mixed audio both passed pinned ASR for all
three primary cues. The orb was observed continuously across all 1,057 frames.
Encoded frame samples were inspected. Evidence is retained under
`Builds/ai-assistant/narrator-short-review/`; disposable raw frames were removed.
The post-preview narrator/authored Unity regressions and all four actual Unity
API compilation targets passed. Final Android packaging and the full narrated
review remain pending at this checkpoint. No emulator was started.

Work is saved on `ai-assistant` in substantial WIP commits `0cc7f9d` and
`0a364a3`, with final milestone qualification tracked separately.

### Updated tutorial and narrator requirements (implementation checkpoint)

The next compact preview must demonstrate the complete tutorial, including all
18 meaningful stages, before the normal home menu. The previous35-second preview
above is historical evidence of the Michael checkpoint, not acceptance of these
new requirements.

The updated implementation uses the deeper natural Onyx17 preset consistently
for bundled and dynamic English speech. The immutable v4 pack SHA-256 is
`7de4af0c38dc220b5ca1f551e9591f249f8369d7af9c9582e8439b39cb814bce`;
the33-clip authored manifest is
`91c8d66d4586703f0439f314b04b684dea80e18d5663a902ecd84510aaf5132a`.
Text reveal begins from the real playback-start receipt instead of waiting for
orb arrival. Primary glyphs blend in with a restrained stagger and fade out on
retirement. Hero text keeps a fixed final position and the orb's reading sweep
is limited to0.32m over the measured text bounds. Its softer nested core and
six folded interior curtains use4,512 triangles and the same three render passes.
Actual integrated renders, full-tutorial media and final Android qualification
are pending at this implementation checkpoint.

### Pronunciation correction checkpoint

The complete70.3-second Onyx draft demonstrates all tutorial stages and the normal
home menu; its sphere remains in view across2,109 frames. Standard, small-scale
and skip onboarding checks, portable334-assertion assistant checks and replay
regressions passed. Independent Whisper also identified the original short
ellipsis transition as ambiguous, so that draft remains labelled as a draft.

The same-word terminal-period policy corrects the transition in both independent
English and bilingual ASR. It applies only to English synthesis punctuation;
display copy stays unchanged and Mandarin is untouched. Python/Java/C# agree on
21 shared vectors. Clip metadata records exact spoken source, synthesis text,
hashes and policy, which the runtime validates. Eight integrity tests and the
51 AAR API checks, six pack guards and Java compilation passed.

The regenerated33-clip manifest is
`22145789c05b9bcf2a086636d2712d1ee70100650b8868b584a21885c8ac6f55`
(2,718,372 WAV bytes). The v4 model-pack pin remains unchanged. The old strict
host diagnostics and before-fix recordings are preserved; no recognition aliases
or thresholds were relaxed. New encoded-review verification and final Android
packaging remain pending at this checkpoint.

### Calmer travel, living interior and persistent-label silence

User review rejected the Onyx voice and requested a different TTS model; Onyx is
therefore a temporary implementation profile, not an accepted final voice. The
Android build was intentionally stopped and its source snapshot restored before
these additional changes. No emulator was started.

Nonreading travel now uses0.18m/s and0.45m/s² limits, a4cm deadband, brief incidental
retarget dwell, nearest-side placement and retention of a still-valid position
after a cue. New explicit focus and urgent UI/view safety take precedence. The
reading controller and reading decorative motion remain unchanged. Actual Unity
checks at30/72/90Hz verify the new limits, jitter/transient suppression, explicit
focus, sticky idle and urgent escape as well as the retained reading behavior.

Persistent recorded-subject and model-feature labels (robot, camera, etc.) are
silent and do not steal narrator focus. Action guidance and explicit assistant
responses retain narration. The real annotation-presented regression verifies
that persistent labels produce neither speech nor a focus change.

The interior now has independent slow counter-rotating currents, visible roll,
soft breathing and restrained shimmer. A fixed-body real render comparison
changes29,934 pixels after six seconds; Reduced Motion leaves the corresponding
image static. The three-pass/4,512-triangle budget and bounds are preserved.
Actual narrator qualification passed after these changes; a new final recording
and Android qualification remain pending while replacement TTS models are
being auditioned. Evidence: `calm-narrator.log` and
`assistant-presentation/verification.json` under the existing build directory.

### Selected Chatterbox Alba Moment implementation checkpoint

The user selected Chatterbox Turbo with Alba MacKenna's licensed “A Moment By”
reference. English authored and dynamic synthesis now share the pinned q8 model,
fixed conditioning and greedy/repetition policy. Source profile, reference and
conditioning hashes are validated; attribution and licenses accompany the
runtime and generated clips. Mandarin retains a separate local female backend.

All33 authored clips are regenerated as real24kHz PCM (2,753,772 WAV bytes).
The authored manifest SHA is
`bfd27938f798953c2fe10bdc9cb3cad018ff1aeb971b30a741d9554474aea222`;
installed-model pack SHA is
`fe7f6edc648996b49d1b9bdca40bbce1e7e22a84c24e4f6e30548fe8ec1e7619`.
The pack is external to the APK, and its bounded inventory supports2GiB total.
Android uses pinned ONNX Runtime1.24.3 alongside the separate Sherpa runtime;
authored generation used ONNX Runtime1.24.4. These are recorded separately.

`tutorial-walkthrough.mp4` was captured from real Unity rendering and inspected.
It demonstrates the complete tutorial, paced camera movement, current calmer
orb/interior, and no external Menu button. Its actual DSP and encoded audio both
passed the five primary-line checks; all2,344 frames retain the same visible orb.
The separate extended `walkthrough.mp4` also passed its13 primary narration pairs.
One bilingual recognizer false negative was independently checked with pinned
English Whisper: the same English recognizer recovered the complete content in
both original DSP and encoded mixed-track windows. The original failed result
and both transcripts are retained; matching thresholds are unchanged. Both names and their
independent proof/identity chains are now part of the normal generation workflow.
Voice files, screenshots and supporting evidence use the organized review layout.

This is not a live-latency qualification. The original ONNX CPU audition was too
slow for conversational use. Actual host Java ONNX Runtime1.24.3 inference now
matches all74 generated speech codes from the Python reference, including start
and stop. It produces74,400 finite samples (3.1s at24kHz), and cancellation
terminates native inference in0.1144s without emitting audio. First generation,
including lazy loading, takes21.8997s (7.06 times audio duration), with877MiB peak
RSS excluding Unity, ASR and the Mandarin backend. This is host evidence, not
Android/PICO execution, and it does not establish responsive conversation.
Evidence: `speech-api-chatterbox/native-inference.json` and `verification.json`.

A CPU-only native GGML experiment improves language-token generation but leaves
a slow vocoder, so it is not silently substituted for the selected model. The
installed assistant-worker wheel also passed actual HTTP pack delivery from an
unrelated working directory: pinned manifest, all53 assets, bounded chunks and
authentication/path/range rejection. This serves the Alba pack above; it must be
refreshed after any voice-profile change. Evidence:
`python-package/chatterbox-qualification.json`. Final Android packaging, complete
review association and physical-headset/live-provider acceptance remain pending.

The current preview restores the selected Alba Moment profile and all33 original
clips, plus one newly generated final assistant-introduction line. The previous movement controller and approved reading sweep are restored;
only normal travel speed/acceleration and target hysteresis are adjusted modestly.
The rejected world-space following rewrite and alternate Alba Casual voice are
not active. This is a video-only revision; no new APK qualification is claimed.
