# Recording assistant

## Runtime

The persistent110mm glass/core/wisp sphere grows in with the logo. Voice interaction
unlocks only after tutorial completion or skip and works across menus and recordings.
English/Mandarin transcription, model reasoning and live speech use OpenAI directly;
all six current recordings and their verified knowledge companions stay on the
headset. A PC is optional. The selected Alloy Round 2 profile is shared by live
speech and 72 cached narration clips (36 per language). No local speech models are required. Spoken
subtitles are disabled. The sphere follows the current subject, animates from actual
audio and smoothed activity, and honors Reduced Motion. UI overlap is allowed to
avoid unnecessary relocation. Text/button screens narrate only their designated primary line. Authored lines
use verified bundled TTS clips immediately on fresh installs and in Unity
walkthroughs; display copy and audio share one catalogue. The narrator moves
continuously beside its focus and sweeps alongside the primary text during
actual playback. Other travel retains a valid current position, filters minor
retargets, and uses gentler speed/acceleration. Persistent subject/model-feature
labels are silent and do not take focus; action guidance and explicit answers
retain speech. The interior has slow independent rotation and soft breathing.
Labels float at least 10 cm toward the viewer from their highlight depth, including
tutorial card labels and the final sphere instruction. The outline remains on the
original surface; label smoothing cannot push the label behind it.
Its glass shell, combined interior glow layers and six flowing internal curtains
use three draw calls and 4,512 triangles. The animated interior stays inside the
glass; placement and raycasts retain the conservative 47 mm visual radius.

A five-second attention history records actual gaze, pointing and selections.
Activation preserves the preceding content reference; subsequent eye movement
cannot silently replace it. Actual microphone-frame and word timestamps refine a
reference when calibrated; otherwise activation remains the explicit fallback.

The standalone OpenAI Responses loop runs directly from the headset using the
private test credential. The host remains optional. Typed tools query evidence, focus and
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

The current six-recording delivery is documented in [bundled examples](BUNDLED_EXAMPLES.md). The specialist table and MRI inference details below record the earlier four-recording milestone; they describe retained capabilities and evidence, not the current catalogue or current MRI volume. Current MRI is a static 256×156×256 f16 volume with orthogonal slices, without inferred anatomy.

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

The standalone APK includes the six portable recording knowledge companions.
No PC or semantic broker is required for bundled recordings. An optional worker
can prepare imported recordings, export portable companions and serve trusted
PC-connected sources. Configure its loopback worker bearer token when using that gateway.

Live reasoning, transcription and TTS use OpenAI. The private review credential
is read from `~/.config/rerun-xr/pico-assistant/openai-api-key` (0600), or explicit
environment configuration. Private test builds inject it into a transient Unity
resource only during packaging, then remove that source resource. The APK is a
private credential-bearing test artifact; neither it nor its key belongs in Git.

Android owns capture and silence detection only. No speech inference libraries,
model weights or host-provisioned voice pack are required. Empty input is rejected;
a second click or 2.5 seconds of trailing silence ends capture before upload.

Authored clips are generated using `scripts/prepare-authored-narration.py
--generate /external/staging`, then imported with `--import-staged`. `--verify`
checks all 72 shipped clips (36 per language) without a network request. Both authored clips and
live replies use the exact selected Alloy Round 2 settings from `OpenAIVoice.json`.
The original displayed text is the synthesis input. The authored catalogue checks
profile identity, text hashes, PCM hashes and exact playback completion.
See [speech setup](../assistant/speech/README.md).

## Ownership and extension boundaries

The portable reducer is the single focus/intent/speech-state authority. Attention,
immutable artifacts, seeks and acknowledged conversation memory have separate
owners. Unity bridges delegate presentation, status feedback and orb rendering. Query,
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

At the historical four-recording milestone, live OpenAI reasoning against its four local recording companions passed using
the private key. PICO microphone/audio routing, gaze timing, network playback,
latency, memory pressure and long-session stability still require physical-headset
qualification. Unity rendering and capture/API fixtures are software evidence.
Do not launch an emulator without the user's explicit approval.

### Latest tutorial preview refinement

The orb is larger and brighter, using a110mm glass shell with stronger luminous
core, wisps and rim light. It retains the prior movement controller and reading
sweep. UI obstruction no longer launches avoidance flights, incidental targets
need a12cm change sustained for1.4s, and each screen retains one reading lane.
After Explore, the final Assistant step highlights the actual sphere and attaches
an authored label: “Click on me to ask me anything about the recording.” There is
no text/button screen. Clicking the sphere completes the tutorial and begins
normal voice input. A second click or2.5s of trailing silence after detected
speech finishes capture. Once a nonempty final transcript arrives, cached Alba
Moment PCM says “Hmm. Let me see.” while the model request starts concurrently.
It shares the same playback owner, yields to real responses/user interruption,
and preserves the original transcript timing for reference resolution. The
microphone is released before acknowledgement playback. Spoken narration has
no subtitles; error and listening status feedback remain. The introductory
brand sentence stays on one line, and the sphere scales up with the logo.
