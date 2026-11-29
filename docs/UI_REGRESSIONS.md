# UI implementation and regression checks

Run `scripts/dev run -- python3 scripts/verify-ui.py --android` for production
Python lifecycle tests, managed loop checks, production Editor renders, captured-hand interaction, hand-cutout/overlay pixels, recorded
plot GPU comparisons, movable-window interactions, foreground menu rendering,
and an Android build with retained-feature package guards and the 599,000,000-byte cap.
Build changes to scene/settings are restored from an exact source snapshot.
Evidence is written to external `Builds/ui-audit`; screenshots require inspection.
Private user-review builds with live voice use `scripts/dev run -- python3
scripts/verify-ui.py --android --private-voice`. This mode requires the configured
local credential, verifies its packaged resource and runs an uncached live voice
chain; public CI and public APKs remain credential-free.

For a private HMD review, always pass `--private-voice` explicitly when producing
its final APK. A later public package can replace the APK at the same path;
old private-voice receipts do not qualify that replacement. Match each receipt's
APK SHA256 to the artifact being installed.

The physical headset voice gate accepts a separate ADB server, including the
isolated server used when another Android app holds the default connection:

```sh
scripts/dev run -- python3 scripts/verify-private-voice-device.py \
  --serial PB3310PGL7221010G --adb-port 5038 \
  --apk /path/to/qualified-private.apk --existing-install \
  --normal-flow --output /path/to/normal-voice-observation.json
```

The gate verifies the exact installed APK and observes normal sphere activation,
actual speech, transcription, model response, captions and completed playback.
It requires the wearer to speak; the default automated microphone/provider smoke
alone does not qualify normal spoken interaction. Omit `--existing-install` to
install the selected APK using the same ADB server before qualification.

For a separately materialized recording selection, pass `--selection-root`
with the same output directory used by the preparation pipeline, or set
`RERUN_XR_SELECTION_ROOT`. The replay suites and APK inspection use that one
selection root; existing qualified package directories are preserved.
Empty-panel renders establish layout, not populated-data acceptance. Library
fixtures use synthetic metadata to test ordering; APK guards independently check
the real bundled archives.

Run `scripts/dev run -- python3 scripts/verify-local.py --existing-build` for the
retained Rust/WebSocket/managed replay fixtures. `dotnet run --project
clients/dotnet/RerunXRClient.Tests -- loop-only` independently checks the playback
loop policy. The automatic [unit-test workflow](../.github/workflows/unit-tests.yml)
runs the Python/managed client and Rust suites; Unity/Android qualification uses
the local gate above.

## Navigation contract

Home opens Desktop connection, Local replays, Settings or Panels. Connection
opens QR scan or six-digit PIN location; manual host address entry stays
in that branch. These use plain LAN HTTP/WebSocket without computer approval. An already connected host exposes its recordings from connection
options. Local replays expose installed/bundled recordings and, when configured,
the downloadable example catalogue and its details. Settings contains resource
cache and saved hosts. Panels restores closed/minimized windows without closing
the active recording. Log details use the same external Back action as menus.

Back cancels page-owned operations before returning one level. Closing the menu
preserves the current recording. Recovery Back cancels recovery before returning
Home. Paging and refreshing the current page do not push history. Internal
legacy entry names remain suppressed to avoid duplicate navigation controls.

## Shared UI rules

`UiButton` owns shared rounded surfaces, raised feedback and caption padding
for navigation and recorded-panel toolbars, including graph, map, audio, table,
categorical, tensor and selection controls. Navigation icons reserve their own
space rather than relying on caption whitespace. `RerunTheme` and `RerunPanelChrome` remain the common color,
font, surface and header sources. External Back belongs to
`PanelWindowController`, alongside pin/minimize/close, with distance-aware visual
and hit sizes. Controls use the same rectangles for rendering and input.
Menus no longer scale all their content rectangles after creating their labels.

Default recording-window seating has one rule in every layout: the designated
primary recorded camera/image is centered, with the README directly above it;
the recorded-entities browser is on the left, and every auxiliary window is on
the right. Presentation metadata selects the primary view, and stable view
identities determine auxiliary ordering. Tabs, camera stacks, asynchronous
creation and source switching must not override these seats. Opening/resetting
uses this rule; intentional manual placement remains available, and pin/reset
restores the canonical seat. Missing recorded imagery does not create a
substitute image. Original blueprint rectangles remain available to scientific
offscreen views rather than deciding these world-space seats.

Resize floors use 0.35 degree text em height at 0.7 m with a half-default lower
bound. Saved scales are clamped on restoration. Wrist controls render after the
hand mask. Wrist playback is 24 cm wide and holds position during hover/capture.
Playback loop is one app-session setting shared by both timelines, initially
off; it repeats the full finite recording and preserves speed. Source/timeline
changes, pending seeks, pause and ineligible sources reset its restart latch.

Recorded entities displays only current contributors with a visibility eye toggle,
retaining original IDs. Catalogue-only rows without a current presentation are omitted.
Available panel height determines row count (normally eight with three/four
windows, at most 32 recycled rows). Contextual Page up/down buttons and range text
reach the remaining entries. Tests cover actionable-only counts and paging, page bounds,
resize, source switching and visibility actions. Optional controls occupy space
only while shown. This is separate from the five-recordings-per-page host browser.

Every visible button uses the shared 0.5-second admission delay. Hiding/showing or
focus/pause recovery restarts admission; an early rejected press must be released
before another press can activate it.

## Evidence boundaries

The audit renders fourteen menu pages, thirteen recorded/workspace panels,
a populated README and both timelines. Layout assertions cover production controls,
including header clearance, minimum hit size, containment and overlap. Frames
grow above existing data/control areas, and workspace fit uses those real sizes.
The inspector, linked playback and teleoperation use larger text and standard
60-unit controls. The group keyboard uses the same minimum targets. Production
pointer checks cover join/leave, joystick capture/release, goal and emergency stop
while disconnected; they dispatch local events without a robot connection. The populated README
fixture also protects against indexing a ten-row pool after switching to its
seven-row presentation, and checks return to the ten-row ordinary layout with
normal typography and no stale media, including identical-text entity switches.
Source fingerprints reject verification across mixed
versions of the application. The
retained plot GPU oracle covers populated recorded data; portable regressions
cover source values, source switching and transport recovery. These checks do
not establish physical headset readability, tracking quality, sustained playback
throughput or Wi-Fi/thermal acceptance. Android installation and in-headset input
must be reported separately from Editor and package checks.

The current gate includes continuous MRI drag, original-example playback/plots,
and the managed pause-boundary regression. `UiExamplesReplayVerification` invokes
`RecordingCancellationVerification.Check`; do not launch a competing duplicate
cancellation scenario. [Loading evidence](EXAMPLE_LOADING.md) records the final
content delivery and source-bound benchmark. Portable unit suites run through
`python3 scripts/run-unit-tests.py`, matching the automatic GitHub workflow.

## English and Simplified Chinese

Settings ends with a language action cycling **Headset language → English →
简体中文**. English is the default on fresh installs. The choice is saved on the device. Headset language selects Simplified
Chinese for Chinese system locales and English for other locales; the Android
system configuration is rechecked when the application regains focus. This choice
also selects authored Mandarin narration and the assistant response language.
The same Alloy voice settings apply to English and Mandarin. Every English
narration line has a separately generated, hash-qualified Mandarin recording.

English source strings are explicit localization keys in the paired catalogs under
`Resources/RerunXR/Localization`. Translate complete templates with matching format
arguments. Recording data, protocol choices, source paths and technical identifiers
remain source-owned. Only explicit app-copy call sites use localization; live label
refresh tracks string reference identity so a recording containing the same words
as a UI caption is not rewritten. Never localize renderer kernel names or transport
values such as tensor filter identifiers.

`verify-ui.py` requires English only by default. Chinese runtime qualification is
optional: select `--locales zh-Hans` or `--locales en,zh-Hans` explicitly when needed.
Locale evidence lives below `Builds/ui-audit/<locale>`.
Android packaging runs before the long runtime scenarios so the inspection APK is
available sooner. A built APK remains unqualified until the software and source
stability checks finish; candidate reports retain all failures. Compatible
synchronous locale checks share one Unity launch and retain individual results in
`synchronous.json`. The unit and UI entry points share a Python test receipt;
reuse requires identical source, interpreter, dependency and environment inputs.
The localization check validates key and placeholder coverage, Chinese glyphs and
paired narration. Render checks also measure button captions against their actual
font and available height. Both languages retain the shared layout and control
bounds. Review captures accept `create-review.py --language zh-Hans` to select
Chinese UI and real Mandarin narration in the production Unity recording.
The macOS narration verifier uses the system ICU transliterator to compare
Traditional Chinese ASR output with Simplified Chinese captions. It retains the
raw transcripts and requires the same content coverage in both audio tracks;
the recognizer receives no expected narration text.

TextMeshPro overlay handling must preserve each `TMP_SubMeshUI` fallback material's
SDF shader and atlas, including CJK and emoji. Replacing a fallback material with
the generic wrist UI material produces solid glyph rectangles even when font
coverage and layout assertions pass. The localization check now exercises a mixed
Latin/Chinese overlay and saves `mixed-script-overlay.png`; review inspection must
also check actual narration frames in the encoded video.
Keep TMP-managed fallback materials cached; do not copy/reassign them on every
text reveal frame. Their parent-owned overlay material supplies the font styling.

## Final-pass and repair workflow

Finish implementation before the full relevant validation pass. The current
selection is `Development/Builds/example-loading`; use
`--selection-root /Volumes/M2_EXT_1/Development/Builds/example-loading`.
`--defer-package` places packaging after software qualification instead of the
default early build. After targeted repairs, rerun affected checks and actual
dependents only. `--package-only` builds/inspects the APK using separately retained
software evidence; it does not rerun software checks.

When a failed Python full pass has separately proven targeted repairs, the
explicit `--python-repair-coverage SPEC` receipt records that provenance as
`passed_with_targeted_repairs`; never edit a receipt to imply a fresh full pass.
[Current integration evidence](SIX_RECORDINGS_INTEGRATION.md) identifies the
qualified build. Its fresh visual review is English; Chinese visual qualification
remains opt-in even though both language catalogues receive structural checks.
