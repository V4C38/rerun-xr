# Grounded recording assistant implementation

The implementation is on `ai-assistant`. The full product and research plan is
[AI_VOICE_ASSISTANT_PLAN.md](AI_VOICE_ASSISTANT_PLAN.md). This document describes
what is implemented and how to run and verify it.

## Runtime

The persistent 110 mm glass/core/wisp sphere stays visible from the logo onward
and accepts explicit voice activation. English and Mandarin
recognition and synthesis run in the Android app's private local worker using
pinned Sherpa ONNX models. The requested final voice is calm, soft and female.
Replacement-model auditions are in progress; the interim Onyx/Yunxi profile in
this checkpoint is not an accepted final voice. Authored and dynamic speech
will use the same qualified profile at natural speed and pitch.
Captions support Simplified Chinese. The sphere follows
the current subject, avoids protected UI, animates from consumed audio, and honors
Reduced Motion. Text/button screens narrate only their designated primary line. Authored lines
use verified bundled TTS clips immediately on fresh installs and in Unity
walkthroughs; display copy and audio share one catalogue. The narrator moves
continuously beside its focus and sweeps alongside the primary text during
actual playback. Other travel retains a valid current position, filters minor
retargets, and uses gentler speed/acceleration. Persistent subject/model-feature
labels are silent and do not take focus; action guidance and explicit answers
retain speech. The interior has slow independent rotation and soft breathing.
Crowded views use a peripheral fallback, never an opacity fade.
Its glass shell, combined interior glow layers and six flowing internal curtains
use three draw calls and 4,512 triangles. The animated interior stays inside the
glass; placement and raycasts retain the conservative 47 mm visual radius.

A five-second attention history records actual gaze, pointing and selections.
Activation preserves the preceding content reference; subsequent eye movement
cannot silently replace it. Actual microphone-frame and word timestamps refine a
reference when calibrated; otherwise activation remains the explicit fallback.

The OpenAI Responses loop runs through the existing paired, certificate-pinned
host connection. The key stays on the host. Typed tools query evidence, focus and
highlight sources, display numbered/color-coded groups, move the timeline, control
playback, construct plots and show original-frame 3D paths. `xr_narrate_focus`
sequences short explanations with the corresponding visual focus and waits for
that cue's consumed PCM completion. It creates no background narration queue.

Source, user intent, turn and focus revisions fence asynchronous work. The app
checks source/package/graph identities, uses opaque evidence/seek/artifact handles,
and requires renderer or audio acknowledgements. Camera submission alone is not a
successful visual receipt. A confirmed preview cursor is reported separately from
an exact original event-frame replay.

## Data and examples

Every native prepared export emits a semantic preparation job. The configured
trusted-root worker extracts a source-bound SQLite companion, typed observations,
evidence and specialist assets; it publishes immutable bundles and registers them
with the query service. Ordinary exports use this same stage. A raw RRD opened
without preparation explicitly reports that preparation is required.

| Example | Available specialist evidence | Important boundary |
| --- | --- | --- |
| Go2 | Original scalar samples and frame-resolved robot-body path; 562 display vertices with original clocks and component provenance | A stop or zero command does not establish that the robot was stuck |
| ARKitScenes | Recorded furniture boxes and physical camera-center path; 323 original pose samples | Dense room-instance segmentation is unavailable |
| SO-ARM100 | Source-verified URDF links, joints and relationships; source geometry and authored animation | Animation is not measured physical joint history |
| MRI | Actual SynthSeg 1.0 inference on the original scan; 31 labeled regions and 31 bounded surfaces | Unreviewed model estimates, not clinical ground truth or calibrated confidence |

The MRI input preserves the original 512×512×212 f16 values. Patient LPS/RAS
coordinates and the recording's texture-center rendering affine remain separate;
the surface transform accounts explicitly for the half-voxel convention. Source
masks remain authoritative; decimated display surfaces are approximate.

Coverage is explicit and may remain partial. Unsupported measurements, missing
annotations, unknown object types and unavailable renderers remain unavailable.
Source-axis X/Y observations are not promoted to calibrated world paths. Gaps,
clears, original RowIDs and exact integer clocks are retained.

See [SEMANTIC_PREPARATION.md](SEMANTIC_PREPARATION.md) for preparation, specialist
installation, native pose export and allowed-root job configuration.

## Host and voice setup

Install the companion worker with `python3 -m pip install .` from the project root or its
qualified wheel. The base worker uses Python's standard library. MRI preparation
uses separately installed scientific dependencies; model weights and recordings
are not included in the wheel.

Configure `OPENAI_API_KEY` only in the worker's environment. Set the same separate
`RERUN_XR_ASSISTANT_TOKEN` (at least 32 characters) for the native host and worker.
The native host exchanges its existing paired credential for that loopback worker
token; the headset receives neither this token nor the provider key.

```sh
python3 scripts/prepare-local-speech.py --models
python3 -m assistant.broker --speech-pack /absolute/verified/speech-pack \
  --recording example /absolute/semantic-bundle /absolute/playback-package
```

The broker binds loopback port 9890 by default. `RERUN_XR_ASSISTANT_PORT` configures
the native gateway's matching worker port. Add `--semantic-jobs` and
`--semantic-allow-root` for automatic preparation; use an explicitly provisioned
`--semantic-preparer` for original-frame trajectory extraction.

The APK includes the inference runtime and pinned manifest identity. It installs
verified voice weights once from the paired host into private storage, checks
complete file lengths/hashes, then works offline for speech. Keeping the weights
outside the APK preserves the existing 500 MiB packaging limit. Source manifests,
pronunciation additions, inference tests and detailed setup are in
[assistant/speech/README.md](../assistant/speech/README.md).

Authored clip preparation is `python3 scripts/prepare-authored-narration.py`.
Use `--verify` to check shipped assets without inference dependencies. Regeneration
uses the pinned local speech G2P verification environment and current
`en-zh-v4-onyx-g2p` pack. The supported1.13.8 runtime uses US-English phonemization
for unfamiliar words and retains explicit Chinese pronunciation validation.
Dependency/source notices accompany the runtime and generated narration. The current voice profile uses the supported male `am_onyx` voice (English, speaker 17) and `zm_yunxi` (Mandarin, speaker 50) from Kokoro v1.0 int8. Authored English clips and dynamic local TTS share the same Onyx preset at natural speed 1.0; no pitch shifting is applied.

## Ownership and extension boundaries

The portable reducer is the single focus/intent/speech-state authority. Attention,
immutable artifacts, seeks and acknowledged conversation memory have separate
owners. Unity bridges delegate presentation, captions and orb rendering. Query,
model, presentation and narration capabilities use narrow interfaces.

Backend specialists and analyses use immutable, explicitly versioned registries
injected by trusted startup code. Registry revisions and artifact content affect
cache identity; analysis results carry operator versions. Model requests cannot
register handlers, execute code/SQL, select filesystem paths or control a physical
robot. New providers/operators do not require central orchestration branches.

## Verification and review

Software qualification covers actual source exports, worker installation from an
unrelated working directory, authenticated native/worker HTTP, exact source
queries, local model inference, Android Java/JVM API shapes, portable behavior,
and actual Unity rendering. Render checks separately prove that original-data
surface/path pixels appear rather than counting annotation labels as geometry.

```sh
scripts/dev run -- python3 scripts/verify-assistant-host.py --help
scripts/dev run -- python3 scripts/verify-assistant-presentation.py
scripts/dev run -- python3 scripts/verify-local.py --existing-build
scripts/dev run -- python3 scripts/verify-ui.py --android
```

When using a worktree, execute from that worktree explicitly: `scripts/dev` uses
the configured repository directory by default. Reuse the configured shared Cargo
and sequential Unity caches. Qualification reports and captures for this task are
under `Builds/ai-assistant`; the final user review is in `Development/Review Data`.

Live OpenAI execution requires the user's configured key and has not been claimed
as tested. Android JNI execution, PICO microphone/audio routing, gaze timing,
latency, memory pressure and long-session stability require physical-headset
qualification. Unity renders and host-model inference are software evidence.
Do not launch an emulator without the user's explicit approval.

### Latest tutorial preview refinement

The orb is larger and brighter, using a110mm glass shell with stronger luminous
core, wisps and rim light. It retains the prior movement controller and reading
sweep. UI obstruction no longer launches avoidance flights, incidental targets
need a12cm change sustained for1.4s, and each screen retains one reading lane.
After Explore, the final Assistant step highlights the actual sphere while Alba
Moment says: “You can ask me anything about the recording. I can show you things
and visualize them.” Get started completes the tutorial and removes the tutorial
highlight; the persistent sphere remains available for normal voice interaction.
