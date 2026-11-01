# Development and verification notes

These are the implementation notes preserved from the previous README. For current UI and unit-test verification, see [UI polish](UI_POLISH.md).

Rerun XR is a Unity Full Space OpenXR client for PICO Space Pro with a Rust host, `RerunXRServer`. The original [implementation brief](../docs/IMPLEMENTATION_BRIEF.md) defines the architecture and M0–M7 milestones.

**Active work: complete the contiguous 24-hour software soak.** The expanded host passes all five local installation routes and archived native macOS ARM64, Linux x86-64 and Linux ARM64 CI qualification. Standalone [source importing](../docs/SOURCE_IMPORT.md) and [source-bound goal feedback](../docs/GOAL_FEEDBACK.md) pass their software source, wire, Unity and signed-package gates. [Calibrated look-through cameras](../docs/CAMERA_LOOK_THROUGH.md), spatial parity, compressed transport and client connection recovery pass their software gates. Go2,
M3 presentation, calibrated RGB-D, video, native grid/voxel, affine geometry, images, recorded layouts, MRI volumes, tensor slices, Gaussian splats, graph views, bounded replay, dataframe tables, state timelines, bar charts and geographic maps pass their
software gates. See [Geo source provenance](../docs/recordings/geo.json) and [Geo protocol](../docs/PROTOCOL-GEO.md).
See [state/bar source semantics and limits](../docs/STATE_TIMELINE_BAR_CHART.md).
[Recorded component mappings](../docs/COMPONENT_MAPPINGS.md) now pass original-Go2 and
synthetic source/wire/Unity checks and a fresh signed Android package.
Independent retained transforms and calibration also pass original
Go2 replay and signed-package checks; see [retained placements](../docs/RETAINED_PLACEMENTS.md).
Authentic ROS scan/marker replay passes source/wire/Unity and
package checks; real finite-lifetime/DELETEALL evidence remains missing. Continue through the full [implementation brief](../docs/IMPLEMENTATION_BRIEF.md)
and [progress record](../docs/PROGRESS.md). Checkpoints cover entire visible features
through verification. Develop on **main**. The broader M2 catalogue remains tracked.

Recorded [Audio views](../docs/AUDIO.md), [DimOS controls and shared playback links](../docs/PROTOCOL_CONTROLS.md), [network budgets](../docs/NETWORK_TRANSPORT.md) and [saved workspace settings](../docs/presentation-settings.md) now have passing source, protocol, managed and actual Unity checks. Their fresh development-signed Android ARM64 IL2CPP package passes all retained-feature checks. Controls require explicit host configuration; a delivery acknowledgement does not establish robot arrival. Configured original robot-pose observations require fresh source-time and wall-time holds to complete a goal. Physical headset, audio, robot and performance gates remain open.

[XR recording navigation](../docs/RECORDING_BROWSER.md), [varying line/arrow radii and picking](../docs/LINE_RADII.md), [point hover/selection rims](../docs/POINT_HIGHLIGHTS.md) and compatible image/points/document/scalar views now pass integrated software and signed-package checks. The [live GC/query-cache fix](../docs/LIVE_MEMORY_QUALIFICATION.md) passes a continuous local 30-minute recording-derived qualification; the separate 24-hour soak is running.

External SSD setup precedes M0. See the [accepted setup plan](../docs/EXTERNAL_SSD_PLAN.md), [workspace guide](../docs/EXTERNAL_WORKSPACE.md), and [verification record](../docs/SETUP_VERIFICATION.md).

On this Mac, use the canonical checkout at `/Volumes/M2_EXT_1/Development/Repositories/pico-rerun-integration`.

```sh
scripts/dev check
scripts/dev shell
scripts/dev hub
scripts/dev usage
scripts/dev run -- cargo --version
```

Finder: open `~/Applications/Rerun XR Workspace.app` to start the existing Unity Hub with project storage on the SSD. `~/.local/bin/rerun-xr` provides the same commands from anywhere, including a clear failure when the SSD is disconnected. Each launch checks the configured mount and volume UUID before creating storage or starting tools.

See [development progress](../docs/PROGRESS.md) for implemented local checkpoints, reproduction commands and the remaining device gates. Setup smoke builds are separate from product milestone verification.

Local replay: `scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --robotics-fixture`. Open the host's printed local status URL, then use the Unity `Replay` scene's Connect wizard with its QR code or IP/PIN and matching-code approval. See [connectivity](../docs/CONNECTIVITY.md). The fixture shows points, a wireframe box, a trajectory and an unsupported-data diagnostic. Space toggles the workspace and arrow keys scrub. The [protocol](../PROTOCOL.md) describes this implemented subset. Run `scripts/dev run -- python3 scripts/verify-local.py` for portable verification.

Ordinary local files, supported dataset directories and HTTP inputs use the pinned upstream importers through `rerun-xr-server open PATH_OR_URL` or `--file PATH_OR_URL`. Images, video, raw Parquet and LeRobot preserve importer StoreIDs, source rows and clocks. Multi-episode imports require explicit recording selection; see [source importing](../docs/SOURCE_IMPORT.md) for admission bounds and optional-media requirements.

Ordinary RRD files now use indexed, bounded replay by default. `--replay-memory-mib`
sets the shared 512–16384 MiB allowance (default 2048); `--paging-cache` selects the
SSD index directory. `--replay-chunk-mib` sets the explicit per-chunk decode cap
(default 256, maximum 512 MiB); oversized chunks require a larger cap and sufficient
shared memory. `--eager-file` retains the compatibility loader. Full source
metadata and original clocks remain available while only required chunks are resident.
Recorded Dataframe views provide recycled tables, exact source provenance, filtering
and independent query windows; see [table replay](../docs/TABLE_REPLAY.md). Source,
Unity rendering and signed Android package checks pass; headset gates remain open.

The floating timeline accepts pointer input: drag its rail, step between actual recorded updates, play/pause, select 0.5×/1×/2×/3×/5×/10× speed, or switch timelines. Hiding suspends scene delivery after the fade while preserving the scene and GPU cache for reopening.

Tap visible points, calibrated depth clouds, lines/keypoint skeletons, meshes or voxel bricks to inspect their source. The bounded inspector shows original component previews and labels delivered primitive indices separately. Per-entity rate controls respect class caps and static precedence. Picking preserves playback and the hit's original view/time. Robot control and desktop synchronization pass software verification; physical navigation and synchronized-headset execution remain open.

Use `--mesh-fixture` for colored Mesh3D replay (two meshes plus three point entities). Meshes support UV/albedo textures, vertex colors, face modes and topology-preserving
triangle-budget simplification. Impossible topology/presence budgets reject atomically. The real Go2 costmap uses the shared texture cache. Updating meshes sample at 2 Hz by default. The [milestone status table](../docs/PROGRESS.md#overall-plan-status) tracks the full brief separately from local checkpoints.

Use `--depth-fixture` for a raw U16 depth cloud and pinhole frustum alongside points. Depth samples on a 5 Hz grid with calibrated GPU back-projection, adjustable pixel budgets and clear-aware replay. Raw image panels use `--image-fixture`; `--depth-formats-fixture` exercises raw U8/U16/F32 and PNG/TIFF/RVL depth with valid-block median reduction. The authentic TUM RGB-D source, transport and Unity demo pass; see the complete-feature evidence below.

Use `--image-fixture` for color and luminance image panels alongside points. Raw U8 L/RGB/RGBA images support 10 Hz sampling, pixel budgets, alpha, clears and cached hide/reopen.

Use `--encoded-image-fixture` for JPEG and PNG `EncodedImage` panels alongside points. In-budget containers pass through; oversized images are box-reduced and re-encoded.

Use `--camera-same-entity-fixture` for a JPEG and pinhole on one source entity, including clear/restart coverage. Use `--camera-image-fixture` for one child JPEG on a pinhole image plane, alongside the same three point entities and the frustum. The floating panel remains.

Use `--rgbd-fixture` for a raw depth cloud colored from the child image that shares its pinhole. The panel and the image plane remain. The app negotiates original scalar depth, all 12 pinned colormaps, registered color and independent depth panels. Legacy fixtures retain their U16 wire layout.

Static and time-varying `Volume3D` recordings use negotiated raw-f16 delivery,
full physical affine calibration and GPU ray marching. Volume data updates at up to
2 Hz; transforms remain independent. Compute uploads share the workspace allowance,
and the previous completed texture remains visible while its replacement uploads.
The authentic OpenNeuro T1/BOLD replay verifies repeated/reverse seeks, source hiding
and changing 4D epochs; headset performance remains pending. Evidence and setup are
tracked in [progress](../docs/PROGRESS.md#static-and-4d-mri-volumes-21-october).

Video replay accepts `VideoStream` and `AssetVideo`/`VideoFrameReference` from
RRD/MCAP recordings or supported video files opened with `--file` or `open`. The client negotiates actual H.264, H.265,
AV1, VP8 and VP9 decoder availability, with two 1280×720 decoders by default;
unsupported/oversized/additional streams use server JPEG fallback at 5 Hz.
The host needs FFmpeg on PATH for that fallback (or `RERUN_XR_FFMPEG` pointing to
its executable). Source timestamps and preceding-keyframe seeks are preserved.
The Android plugin uses platform MediaCodec; the macOS ARM64 Editor plugin needs
local FFmpeg shared libraries. See [video adapter setup](../native/video_decoder/README.md)
and [recorded verification](../docs/PROGRESS.md#recorded-video-replay-20-october).
The explicit Editor test option `--rerun-xr-max-video-px 2304000` negotiates native
1920×1200 streams; it does not change the default or establish device throughput.

The full [M2 completion checklist](../docs/M2_CHECKLIST.md) tracks software, real-recording demos and hardware gates. The [recording manifest](../docs/recordings/m2.json) records authentic Go2 and TUM RGB-D sources, checksums and licenses. Go2 replay software is complete against the supplied recording; hardware gates and the broader M2 catalogue remain. Authentic scan and marker/video recordings are acquired for the remaining features; authentic finite marker lifetime/DELETEALL events remain named acceptance inputs. The scan author’s published laser extrinsic is retained as separately attributed calibration.

### Unitree Go2: DimOS Navigation

The example records a Unitree Go2 quadruped using DimOS for apartment navigation.
Its camera, lidar, map, odometry and recorded motion commands share the replay timeline.
Odometry X/Y is measured in metres; commanded forward speed and yaw rate use separate
scales in m/s and rad/s. Gaps in the command data remain gaps.

Replay the supplied recording with:

```sh
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-server -- --file /Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd
```

The client negotiates camera panel/plane/frustum composition, textured costmaps,
map/lidar styles, frame arrows, odometry and recorded command-velocity plots, and an
entity browser. Plots use source-specific windows because this recording contains
long gaps. Camera, plots and spatial views have independent visibility controls.
The real-recording Unity acceptance runner is
`RerunXR.Spikes.Editor.Go2ReplayVerification.Run`; it requires the running source
server and its `RERUN_XR_TOKEN`. Reports, captures and Android packages stay under
the external `RERUN_XR_BUILDS` directory.

M3 presentation acceptance uses
`RerunXR.Spikes.Editor.Go2ReplayVerification.RunPresentation` with the same authentic
source server/token. It retains the complete Go2 checks and adds panel assets,
density, tabs, selection, class-cap controls, reduced motion, loading/error and
source-reopen checks. Reports/captures go to external `Builds/m3`.

Calibrated RGB-D replay uses the authentic `tum-fr3-sitting-xyz-rdf.rrd` conversion.
Run the source server with that file, then `scripts/verify-rgbd-replay.py` against
the original TUM PNG directory and the Unity entry point
`RerunXR.Spikes.Editor.RgbdReplayVerification.Run`. The portable suite covers all
11 scalar types, independent malformed wire fixtures, exact source indices and
legacy compatibility. The actual Unity checks cover original source pixels, GPU
backprojection and registered colors, all 12 colormaps, independent cloud/panel
visibility, reverse seeks and bounded playback. Evidence stays in external
`Builds/rgbd`; stereo, headset throughput and physical interaction remain open.


Continuous SDK sources use `--connect rerun+http://127.0.0.1:9876/proxy`.
For a local SDK endpoint, start the server with `--serve 127.0.0.1:9876`, then
connect the producer to `rerun+http://127.0.0.1:9876/proxy`. `--live-memory-mib`
sets the shared retention/cache limit (default 2048). The timeline's explicit
Live control follows new source data; scrubbing or pausing leaves follow-live.
Source growth updates recording metadata without resetting resource identities.
Remote SDK ingress, pairing and TLS pass software verification; physical-network and headset release qualification remain open.

Recorded rich panels support multi-column Scalars, SeriesLines, SeriesPoints and
Measurements with source styles and uncertainty bands; logs have severity/text
filters and paged recycled rows. Plain/Markdown documents and bounded CJK/emoji
fallbacks share the existing pointer controls. Ordinary-source Unity regression:
`scripts/dev run -- python3 scripts/verify-m2-renderers.py --only panels` after
exporting the SDK fixture and its independent reference. That fixture is synthetic;
the authentic Go2 recording remains the real robot replay regression.
