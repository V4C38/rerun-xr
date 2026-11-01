# UI implementation and regression checks

Run `scripts/dev run -- python3 scripts/verify-ui.py --android` for production
Python lifecycle tests, managed loop checks, production Editor renders, captured-hand interaction, hand-cutout/overlay pixels, recorded
plot GPU comparisons, movable-window interactions, foreground menu rendering,
and an Android build with retained-feature package guards and the 500 MiB cap.
Build changes to scene/settings are restored from an exact source snapshot.
Evidence is written to external `Builds/ui-audit`; screenshots require inspection.
Empty-panel renders establish layout, not populated-data acceptance. Library
fixtures use synthetic metadata to test ordering; APK guards independently check
the four real bundled archives.

Run `scripts/dev run -- python3 scripts/verify-local.py --existing-build` for the
retained Rust/WebSocket/managed replay fixtures. `dotnet run --project
clients/dotnet/RerunXRClient.Tests -- loop-only` independently checks the playback
loop policy; this check also runs in `ui-regressions.yml`.

## Navigation contract

Home opens Desktop connection, Local replays, Settings or Panels. Connection
opens QR scan or computer/PIN selection; manual entry and pairing approval stay
in that branch. An already connected host exposes its recordings from connection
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

Resize floors use 0.35 degree text em height at 0.7 m with a half-default lower
bound. Saved scales are clamped on restoration. Wrist controls render after the
hand mask. Wrist playback is 24 cm wide and holds position during hover/capture.
Playback loop is one app-session setting shared by both timelines, initially
off; it repeats the full finite recording and preserves speed. Source/timeline
changes, pending seeks, pause and ineligible sources reset its restart latch.

## Evidence boundaries

The audit renders fourteen menu pages, thirteen recorded/workspace panels,
a populated README and both timelines. Layout assertions cover 118 controls,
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

The subsequent headset corrections and stronger original-data checks are described
in [UI_FOLLOWUP.md](UI_FOLLOWUP.md). The current gate also includes continuous MRI
drag, original-example playback/plots, and the managed pause-boundary regression.

The subsequent interaction, camera-depth, cancellation and CI changes are recorded in [UI polish](UI_POLISH.md). Portable unit suites run through `python3 scripts/run-unit-tests.py`, matching the automatic GitHub workflow.
