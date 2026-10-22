# Rerun XR for PICO Space Pro — Implementation Plan

*19 Oct 2026 · Johannes Tscharn · delivery plan revised 20 Oct 2026*

**What it is:** a PICO Space Pro app built with Unity 6 as a Full Space OpenXR app, plus a host-side process, **`RerunXRServer`** (Rust). Together they turn any Rerun session — live from a robot or replayed from an `.rrd` — into a room-scale workspace:

- The 3D view becomes a life-size, grabbable scene. It is rendered GPU-driven, so dense, time-varying data stays at display refresh: LiDAR maps, live scans, RGB-D depth clouds, CT/MRI volumes, Gaussian splats, voxel maps and meshes.
- Every 2D view becomes a floating panel: plots, cameras, video, logs, tensors, state timelines, graphs, tables, maps, audio, the entity tree.
- All views follow one time cursor.
- For DimOS, a click in the scene sends a navigation goal to the robot, and a teleop pad drives it.

**Governing rule — presence over rate.** Every entity Rerun would show is shown. When data arrives faster or denser than the headset can draw, it is reduced in update rate first and spatial density second, never dropped. A 30 Hz RGB-D stream replays at 5 Hz; a 512³ MRI is shown at 256³. Every reduction is visible in the UI (6.9.6).

## 0. Current execution contract — finish source importing, navigation feedback and distribution qualification

The active delivery is **complete standalone source importing, source-bound goal
feedback and native distribution qualification**. Go2, M3 presentation, calibrated RGB-D, video, grids/voxels, geometry,
image composition, recorded layouts, paging, remaining panels, controls and desktop
synchronization pass their software gates. Spatial parity, persistent caching,
compressed transport and client recovery also pass. Calibrated look-through camera
presentation passes authentic Go2 source/projection/Unity and signed-package
checks; see [CAMERA_LOOK_THROUGH.md](CAMERA_LOOK_THROUGH.md). Goal-marker arrival feedback from explicitly configured
original robot poses is implementation in progress, separately from delivery ACKs. Preserve the supplied Go2
recording as the integrated regression baseline.

The source audit found a concrete gap in the promised Open-mode contract (§3):
non-RRD/MCAP inputs are routed into the RRD loader, and the pinned image, video,
Parquet and LeRobot importers are disabled. Finish this as one entire feature:
ordinary path/directory/URL → pinned importer → original recording store → normal
scene extraction → client replay, with source provenance, explicit failures,
bounded resource admission and regression coverage. Keep indexed RRD replay intact.
Do not manufacture sensor semantics for unrelated native table-store messages.

All five local macOS ARM64 install routes pass. Native macOS ARM64, Linux x86-64
and Linux ARM64 CI is running; it must qualify the final source feature as well.
The separate 24-hour software soak remains running. Authentic ROS finite-lifetime
and DELETEALL input, physical headset/robot verification and publisher/store
inputs remain named gates. Implementation is accepted only after its complete
source, wire, client and applicable Unity/package checks pass. See
[PROGRESS.md](PROGRESS.md) for evidence. Continue all independent software work
without treating external gates as completed milestones.

- Develop, commit and push on **`main`**. Do not create/switch branches or worktrees.
- The user authorizes continuing through the **entire plan, all milestones**, with
  validated feature commits and pushes between deliveries. Close remaining M2
  software dependencies and proceed through the full roadmap. Do not stop
  for another scope-selection discussion. Name external/hardware blockers and keep
  progressing on independent software; publishing or physical-device execution is
  not inferred from a software build.
- A **feature checkpoint** includes the full recorded-source → server → wire → client
  → Unity → controls → verification path. Individual decoders/readers, payloads,
  fixtures, refactors and builds are tasks within a feature, not checkpoint exits.
- Complete each feature against its required authentic recording, then continue to the next
  without another scope-selection discussion. Keep implementation tests focused and
  do broad build/regression runs at feature/integration boundaries.
- Video formats, voxel grids, RGB-D and ROS lenses have passed their software checks.
  Recorded blueprints have passed their software checks. Authentic finite-lifetime and
  DELETEALL ROS evidence remains missing. Preserve the distinction between Go2
  completion and the full M2 catalog.
- Hardware verification remains separate. Do not use a hardware-only gate to hide
  unfinished software, or a synthetic fixture to replace real recording evidence.

## Names

| Role | Name |
|---|---|
| Product | Rerun XR |
| Host process (Rust binary `rerun-xr-server`) | `RerunXRServer` |
| Per-connection state inside the server | `ClientSession` |
| Wire peers | `server` and `client` (fields `time_sync.ts_client` / `time_sync.ts_server`) |
| Contract | `PROTOCOL.md`, version string `rerun-xr/1` |
| Portable client logic (pure C#, no `UnityEngine` references) | `RerunXRClient` |
| Client-side connection state machine | `RerunXRSession` |
| Unity composition root | `RerunXRUnityClient` |
| Write-back integrations | adapters: `DimOSAdapter`, `ViewerControlAdapter` |
| Server-side sampling of high-rate data | `RateGrid` (inside `SceneExtractor`) |

**Do not call `RerunXRServer` a "bridge".** In DimOS, "Rerun bridge" already means `RerunBridgeModule` (`dimos/visualization/rerun/bridge.py`), which logs DimOS topics *into* Rerun.

---

## 1. Design

1. **`RerunXRServer` runs on the host and uses Rerun's own crates, pinned to Rerun 0.39.0.** It ingests the Rerun stream into an `EntityDb` and answers "what is visible at time *t*". The headset never parses Rerun's `v1alpha1` protocol.
2. **One WebSocket connects server and client.** It carries newline-terminated JSON control messages and little-endian binary frames tagged with a FourCC. The pattern follows `spectacles-dimensional-os/dimos-ar/PROTOCOL.md`: handshake with clock sync, capability gating, broadcast for shared data, and axis conversion done by the client.
3. **The headset app is Unity 6.3 LTS (6000.3) on the PICO Unity SDK for PICO OS 6, as a Full Space OpenXR app.** It renders with URP on Vulkan with multiview and passthrough. Portable logic sits in `RerunXRClient`; `RerunXRUnityClient` renders and handles input.
4. **3D rendering is GPU-driven.**
   - Binary payloads are laid out on the wire the way the GPU reads them, and are written straight into persistent `GraphicsBuffer`s and textures.
   - Culling and level of detail run in compute; points are drawn with indirect draws.
   - Depth images are back-projected in the vertex shader.
   - Per-frame CPU cost does not grow with data size.
5. **Presence over rate (4.5).**
   - Each data class has a delivery rate cap and a density cap, declared by the client.
   - The server samples high-rate entities on a fixed grid in recording time and reduces density after that.
   - Sampling on a fixed grid makes reduced data deterministic: scrubbing, replay and prefetch hit the same samples and the same cache entries.
   - Each entity reports its delivered rate and density next to the source values.
6. **Write-back goes through adapters.** `DimOSAdapter` speaks DimOS's existing viewer side channel. DimOS source is not changed.

### 1.1 One owner per concern

| Concern | Owner | Everyone else |
|---|---|---|
| Rerun data (all recordings, blueprints) | `StoreHub` in `RerunXRServer` (one `EntityDb` per store, optionally over a `LazyStore`) | Query it; never copy it |
| Time cursor per client (or per link group) | `ClientSession` in `RerunXRServer` | The client sends `time_request`. It derives the playhead from the last `time` fact plus clock offset and never stores its own cursor. |
| Visible set, delivered rate and delivered density per entity | `SceneExtractor` in `RerunXRServer` (`RateGrid` for rate, density reducers per class) | The client displays the reported values; it never resamples or drops data itself |
| Rate and density caps | Declared by the client (`hello_request.rates`, `budgets`); lowered under load by `BudgetGovernor` via `budget_request`; per-entity overrides via `rate_request` | The server applies caps and never raises them |
| Encoded blobs (point tiles, meshes, images, depth, volumes, splats, audio) | `BlobEncoder` + server blob LRU | Content-addressed; the same id always means the same bytes |
| Blob bytes held on the headset | `BlobCache` in `RerunXRClient` (compressed payloads, LRU by bytes) | The server never tracks what the client holds. The client pulls missing blobs with `blob_request`. |
| GPU resources (point arena, live ring, depth textures, meshes, textures, volumes, splats) | `GpuResidency` in `RerunXRUnityClient`, keyed by blob id, LRU under `max_gpu_bytes` | Presenters reference GPU resources by blob id and never create or destroy them |
| Points drawn per frame | `PointLodPass` (GPU compute) against `max_visible_points` | `BudgetGovernor` sets `max_visible_points`; nothing on the CPU counts points per frame |
| Connection phase | `RerunXRSession` in `RerunXRClient` | UI derives status from it |
| Panel placement | `PanelLayout` in `RerunXRClient`, persisted per `application_id` | — |
| Workspace shown / hidden | `WorkspacePresenter` in `RerunXRUnityClient` (`WorkspaceVisibility`, derived from `workspaceRequested` + whether motion is at rest) | The wrist toggle only flips `workspaceRequested` |
| Transforms and opacity of `WorkspaceRoot`, panel anchors, `SceneVolume` | `MotionSystem` (critically damped springs) | Presenters and gestures set targets; they never write transforms directly |
| Colours, type, radii, spring settings | `RerunTheme` (one `ScriptableObject`) | Every UI element and shader reads them; no literal colours elsewhere |
| Map tiles | `GeoTileFetcher` in `RerunXRServer` | The headset never contacts tile providers |
| Graph layout | `GraphLayout` in `RerunXRServer` (`fjadra`, as Rerun's graph view) | The panel draws the positions it receives |
| Robot commands | the adapter's target system (DimOS) | The client sends `writeback_request` and never assumes the effect |

### 1.2 Explicit failures and visible reductions

Any required value that is missing or invalid fails loudly. Nothing is silently replaced with a default. Reductions under the presence-over-rate rule are always labelled.

| Condition | Behaviour |
|---|---|
| Protocol version mismatch | `error{code:"protocol_mismatch"}` and close |
| Missing or wrong pairing token | `error{code:"unauthorized"}` and close |
| Source unreachable or stream ends | `recordings` entry marked `state:"disconnected"` with reason; the UI shows it |
| Rerun archetype not supported | The entity appears as an `unsupported` card naming the archetype |
| Recording has no blueprint | Auto layout, sent as `blueprint{source:"auto"}`. The UI labels it. Rerun's viewer does the same. |
| More than one recording available | The client must pick one; with exactly one, it is selected |
| Entity faster than its rate cap | Sampled on the rate grid (4.5). `scene.entities[].rate` carries delivered and source rate; the UI shows a rate badge. |
| Entity denser than its density cap (points, depth pixels, voxels, splats, SH degree, texture size, triangles) | Reduced by the class reducer (4.5). `scene.entities[].density` carries delivered and source size; the UI shows a density badge. |
| Visible data exceeds `max_visible_points` | `PointLodPass` draws a uniform subset (6.5). This is level of detail, not data loss: the full tile stays resident and returns as the user moves closer. |
| Video codec without a hardware decoder, or more video streams than `max_video_streams` | The server decodes the stream (`re_video`) and sends it as JPEG frames at the `video_transcoded` rate. The panel badge reads "transcoded". |
| Transcoding needed but no decoder on the host (ffmpeg CLI missing for H.264/H.265/VP8/VP9) | The panel shows the reason |
| Decoder output format other than `YUV_420_888` | The video panel shows the format name as the reason |
| Proxy buffer already dropped old history | `recording.history_truncated:true` |
| `.rrd` without a footer manifest and larger than the memory limit | Loaded fully until the memory limit; `history_truncated:true` |
| Map view: host offline, provider refuses, or Mapbox selected without `RERUN_MAPBOX_ACCESS_TOKEN` | The map panel shows the reason; geo points and lines still draw on a blank background |
| Audio while playing at a speed other than 1× | Muted; the audio panel shows "muted at 2×" |
| MCAP channel with no conversion (neither Rerun's nor the server's lenses, 4.2) | A card listing topic, schema and message rate |
| Passthrough unavailable or denied | Status chip on the map base names the reason; the workspace renders on Rerun's background colour |
| Hand tracking lost while hands are the input | Wrist toggle hides; it moves to the left controller when controllers are in use (6.9.4) |

The teleop stop is deliberate and documented, not a silent fallback. The server sends `stop` when a teleoperating client disconnects or goes silent for 500 ms.

---

## 2. Platform facts the design relies on

### 2.1 Rerun

Repository `rerun-io/rerun`: `main` is at 0.40.0-alpha; the latest release is 0.39.0 (8 Oct 2026). All crates below have `publish = true` and versions in lockstep. None of them depend on egui.

**Ingest, store and query**

| Use | Crate / module |
|---|---|
| Live stream reader | `re_grpc_client::stream(&AsyncRuntimeHandle, re_uri::ProxyUri) -> re_log_channel::LogReceiver` (`crates/data_flow/re_grpc_client/src/read.rs`). It calls `MessageProxyService.ReadMessages`, the same path the native viewer uses. |
| Proxy semantics | `crates/store/re_protos/proto/rerun/v1alpha1/sdk_comms.proto`: a reader first gets the whole buffer, then stays subscribed. Store info and blueprint data always arrive before ordinary data. The buffer is memory-bounded and drops the oldest ordinary data first. |
| In-process proxy | `re_grpc_server::spawn_with_recv(ServerListener, ServerOptions, Shutdown) -> (LogReceiver, MessageProxyHandle)`. `ServerOptions::default().memory_limit` is 1 GiB. |
| `.rrd` files | `re_log_encoding` (`rrd::decoder`, `DecoderApp`). Streams from 0.23 onward decode, and `re_sorbet` migrates older chunks. Newer-than-local streams only log a warning (`rrd/frames.rs`). |
| On-demand loading of large `.rrd` files | `re_chunk_store::LazyStore` ("A `ChunkStore` backed by a `ChunkProvider`, with index loaded but chunks loaded on demand"), with `latest_at_relevant_chunks_for_all_components`, `range_relevant_chunks_for_all_components` and `load_chunks`. The file provider is `re_log_encoding::rrd::RrdChunkProvider::from_reader(reader, source, raw_manifest)`, which reads the footer manifest. Rerun's changelog notes that its OSS server "still loads everything into RAM before serving it". |
| Store and queries | `re_entity_db::EntityDb::{add_log_msg, latest_at, latest_at_component, timelines, time_range_for, sorted_entity_paths, gc_with_target}`; cached queries in `re_query`; `re_chunk::LatestAtQuery::new(timeline, t)`; table queries in `re_dataframe` (`crates/store_app/re_dataframe`). `add_log_msg` returns `ChunkStoreEvent`s. Inserting a `ChunkId` that already exists does nothing (`re_chunk_store/src/writes.rs`), so replays after a reconnect are safe. |
| Transforms | `re_tf::TransformResolutionCache` (fed by `process_store_events`) and `re_tf::TransformForest::new(&EntityDb, &cache, &LatestAtQuery)` with `transform_from_to(target, sources, …)`. Covers implicit `tf#/path` frames, `CoordinateFrame`/`Transform3D` frames, and pinhole trees. No interpolation: transforms take their latest-at value. |
| Importers | `re_data_source::LogDataSource::{File, HttpUrl, Stdin, RedapProxy, RedapDatasetSegment}` and `re_importer` (`crates/data_flow/re_importer/src/lib.rs`). Supported files: `rrd`/`rbl`; images; depth images `rvl`/`png`; video `mp4`; audio; meshes `glb`/`gltf`/`obj`/`ply`/`stl`/`dae`; point clouds `ply`; `parquet`; text `txt`/`md`. Also MCAP, URDF and LeRobot datasets. |
| MCAP conversion | Rerun's ROS 2 lenses (`crates/data_flow/re_lenses/src/semantic/ros2msg`) cover `CameraInfo`, `CompressedImage`, `Image`, `FluidPressure`, `Illuminance`, `MagneticField`, `NavSatFix`, `OccupancyGrid`, `PoseStamped`, `RelativeHumidity`, `String`, `Temperature`, `TFMessage`, `VoxelGrid`, `Log`. `re_mcap` parsers add `PointCloud2`, `Imu`, `JointState`, `Joy` and scalar arrays. Foxglove lenses cover `CameraCalibration`, `CompressedImage`, `CompressedVideo`, `RawImage`, `FrameTransform(s)`, `PoseInFrame(s)`, `LocationFix(es)`, `PointCloud`, `VoxelGrid`, `Log`. **Not converted:** `sensor_msgs/LaserScan`, `visualization_msgs/Marker` and `MarkerArray`. |
| Blueprint | The blueprint is its own store (`StoreKind::Blueprint`) on the same stream. Archetypes: `ViewportBlueprint`, `ContainerBlueprint`, `ViewBlueprint`, `ViewContents`, `VisibleTimeRanges`, `LineGrid3D`, `Background`, `TensorSliceSelection`, `TensorScalarMapping`, `MapBackground`, `MapZoom`, the graph forces, `DataframeQuery`, `TimeAxis`. `re_arrow_json::json_from_store(&ChunkStore, &LatestAtQuery, &Reflection)` produces the blueprint JSON. View membership uses `re_log_types::EntityPathFilter`. |
| Desktop viewer control | `ViewerControlService` (`viewer_control.proto`) offers `GetViewerState` (including each recording's `current_time`), `SetTimeCursor` and `GetBlueprint`. It is loopback-only and marked unstable. |
| CLI defaults | `rerun` binds `0.0.0.0:9876` with `--server-memory-limit 1GiB`. `rerun <file|url> --serve-grpc` loads files through the CLI importers into a gRPC proxy buffer (`serve_grpc` → `spawn_from_rx_set` in `crates/top/rerun/src/commands/entrypoint.rs`). |
| Proto compatibility 0.32 ↔ 0.39 | `sdk_comms.proto` and `log_msg.proto` match apart from a removed `SaveScreenshot` RPC. `StoreId` gained `dataset_kind`, and 0.39 still reads the deprecated `store_kind` "for old servers" (`crates/store/re_protos/src/v1alpha1/rerun.common.v1alpha1.ext.rs`). Compared against the 0.32 tree in `dimensionalOS/dimos-viewer`. |
| Video decoding on the host | `re_video` features: `av1` (native, `dav1d`) and `ffmpeg` (ffmpeg CLI via `ffmpeg-sidecar`) (`crates/utils/re_video/Cargo.toml`); RVL and TIFF depth decoders in `re_video/src/decode` |
| Graph layout | Rerun's graph view uses the `fjadra` force layout (`crates/views/re_view_graph/Cargo.toml`) |
| Map providers | `MapProvider`: `OpenStreetMap` (default), `MapboxStreets`, `MapboxDark`, `MapboxSatellite`, `MapboxLight` (`crates/store/re_sdk_types/src/blueprint/components/map_provider.rs`); the Mapbox token comes from `RERUN_MAPBOX_ACCESS_TOKEN` |
| UI design tokens | `crates/viewer_support/re_ui/data/{dark_theme.ron,color_table.ron}`, `src/design_tokens.rs`; icons in `re_ui/data/icons/*.svg`; Inter and JetBrains Mono fonts (OFL) |
| License | MIT / Apache-2.0 |

**Time model**
- A recording has any number of timelines: sequence, duration or timestamp. Any component can be logged on several timelines at once, or statically.
- **Latest-at:** each component independently takes its latest value at or before *t*. `InstancePoses3D` is the exception: logging it resets the whole pose.
- **Visible time ranges** (`VisibleTimeRanges`, per view or entity) show every row in a window around *t*. This is how trajectories and accumulated scans are shown.
- `send_columns` logs many time steps of one entity in a single call.
- `Clear` removes an entity, optionally recursively, from a time onward.
- `VideoStream` samples carry `is_keyframe`; `AssetVideo` is a whole mp4 referenced per frame by `VideoFrameReference`.

**Archetypes and their semantics** (`crates/store/re_sdk_types/src/archetypes/*.rs`). Types marked † are flagged "unstable and may change significantly".

| Archetype | Facts used by this plan |
|---|---|
| `Points3D` | positions, radii (negative = screen-space), colours, labels, `class_ids`, `keypoint_ids`; "If there are multiple instance poses, the entire point cloud will be repeated for each of the poses" |
| `DepthImage`, `EncodedDepthImage` † | `meter` ("how long a meter is in the native depth units"; default 1000 for integer formats), `colormap`, `depth_range`, `point_fill_ratio`. With a `Pinhole`, "the depth gets automatically back-projected to 3D". `EncodedDepthImage` is RVL, PNG or TIFF. |
| `Volume3D` † | "A dense 3D scalar field, rendered by ray marching … CT/MRI scans, signed distance fields, or occupancy probabilities". Values are an `[z, y, x]` tensor; "Currently only `f16` are supported". Other fields: `voxel_size` (anisotropic allowed), translation, quaternion, `value_range`, `gamma` (pinned component fallback default 1.0), `colormap` (default Turbo), `optical_density` (default 1.0). |
| `VoxelGridMap` † | Sparse `voxel_indices`, `voxel_size`, `values` or `colors`, pose, `opacity`, `value_range`, `colormap` |
| `GridMap` | 2D raster (`data`, `format`), `cell_size`, pose, `opacity`, `draw_order`, `colormap`; "occupancy maps or navigation costmaps" |
| `GaussianSplats3D` † | `centers`, `scales` (standard deviations, linear), `quaternions`, `colors` (RGBA), `sh_coefficients` (degrees 1–3, 15 RGB coefficients per splat at degree 3), `spherical_harmonics_degree` |
| `InstancePoses3D` | Not propagated in the hierarchy. "Many visualizers support only a single instance transform per entity"; the `Mesh3D` visualizer draws one object per pose. |
| `Mesh3D`, `Asset3D` | Vertex positions, normals, colours, UVs, albedo texture or factor, `class_ids`; `Asset3D` is a GLB/glTF/OBJ/STL/DAE/PLY blob, decoded through the bounded CPU importer |
| `LineStrips3D`, `Arrows3D`, `Boxes3D`, `Ellipsoids3D`, `Capsules3D`, `Cylinders3D` | Per-instance colours, radii, labels, `class_ids` |
| `Transform3D`, `CoordinateFrame`, `TransformAxes3D`, `Pinhole`, `ViewCoordinates`, `AnnotationContext` | Transform tree, cameras, class and keypoint metadata including skeleton connections |
| `Image`, `EncodedImage`, `SegmentationImage` | Raw pixel formats (including NV12, YUY2 and raw Bayer since 0.39), JPEG/PNG, class-id images coloured by `AnnotationContext` |
| `VideoStream` †, `AssetVideo`, `VideoFrameReference` | AV1, H.264, H.265, VP8, VP9 |
| `Points2D`, `Boxes2D`, `LineStrips2D`, `Arrows2D`, `Ellipses2D` | 2D primitives in image space |
| `Scalars`, `SeriesLines`, `SeriesPoints`, `Measurements` † | Time series; `Measurements` adds per-value variance drawn as a ±1σ band |
| `StateChange`, `StateConfiguration` | Discrete states drawn as lanes in the state timeline view; a `null` state leaves a gap |
| `AssetAudio` † | `.aac`, `.flac`, `.m4a`, `.mp3`, `.ogg`, `.wav`; "starts playing at the time it was logged … The viewer plays it while time is playing" |
| `Tensor` | N-dimensional array shown by the tensor view through slice selection and scalar mapping |
| `TextLog`, `TextDocument` | Log rows; plain text or Markdown. Since 0.39 the viewer renders "text in any language, and color emoji". |
| `BarChart`, `GraphNodes`, `GraphEdges`, `GeoPoints`, `GeoLineStrings` | Bar chart, graph view, map view |
| `McapChannel`, `McapMessage` †, `McapSchema`, `McapStatistics`, `RecordingInfo` | Raw MCAP metadata and payloads; recording metadata |

**Views** (`crates/views/`): spatial 3D and 2D, time series, text log, text document, tensor, bar chart, graph, map, dataframe, state timeline, audio.

### 2.2 DimOS

DimOS is the reference workload; its source is not modified.

| Fact | Source |
|---|---|
| DimOS pins `rerun-sdk==0.32.0` | `pyproject.toml` |
| Rerun gRPC on port 9877, web viewer on 9878 | `dimos/visualization/rerun/constants.py` |
| `RerunBridgeModule` serves gRPC with `server_memory_limit` = config `memory_limit` (default `"25%"`) | `dimos/visualization/rerun/bridge.py` (`Config`, `start()`) |
| If the gRPC port is already in use, DimOS connects to the existing server instead of serving its own | `dimos/visualization/rerun/init.py` (`rerun_init`) |
| The gRPC server binds `0.0.0.0` (Python SDK default) | `rerun_py/src/python_bridge.rs` (`serve_grpc`, `bind_ip="0.0.0.0"`) |
| The default blueprint is a `Spatial3DView(origin="world")` | `dimos/visualization/rerun/bridge.py` (`_default_blueprint`) |
| `vis_module` bundles `RerunBridgeModule` with `RerunWebSocketServer` ("remote viewer clicks and teleop work out of the box") | `dimos/visualization/vis_module.py` |
| `RerunWebSocketServer` listens on `rerun_host or listen_host` (default `127.0.0.1`), port 3030 (`rerun_websocket_server_port`) | `dimos/visualization/rerun/websocket_server.py` (`host`), `dimos/core/global_config.py` |
| `unitree_go2_basic` includes `vis_module`. `unitree_go2` (`dimos run unitree-go2`) adds `ReplanningAStarPlanner` and `MovementManager`, so clicks become navigation goals. `unitree-go2-basic` has no planner. | `dimos/robot/unitree/go2/blueprints/basic/unitree_go2_basic.py`, `dimos/robot/unitree/go2/blueprints/smart/unitree_go2.py`, `dimos/robot/all_blueprints.py` |
| It accepts `click{x,y,z,entity_path,timestamp_ms}` → `clicked_point`, `twist{linear_*,angular_*}` → `tele_cmd_vel`, `stop`, `heartbeat` | `dimos/visualization/rerun/websocket_server.py` |
| `clicked_point` is consumed by `MovementManager`, which rejects non-finite values or \|x\|,\|y\| > 500 m / \|z\| > 50 m, and by the Go2 `ReplanningAStar` module | `dimos/navigation/movement_manager/movement_manager.py` (lines 42–43, 84–94), `dimos/navigation/go2/replanning_a_star/module.py` |
| `dimos-viewer` (a Rerun 0.32 viewer fork) sends `click` with the selection's 3D position and entity path, debounced at 100 ms | `dimensionalOS/dimos-viewer`: `dimos/src/viewer.rs` |
| Colour images are logged as `EncodedImage` JPEG, depth as `DepthImage` | `dimos/msgs/sensor_msgs/Image.py` (`to_rerun`) |
| Point clouds are logged as `Points3D` (height via `class_ids` + `AnnotationContext`, or own colours; **negative radii = screen-space size** in `"points"` mode) or as `Boxes3D` voxels | `dimos/msgs/sensor_msgs/PointCloud2.py` (`to_rerun`) |
| Occupancy grids / costmaps are logged as a textured 4-vertex `Mesh3D` | `dimos/msgs/nav_msgs/OccupancyGrid.py` |

### 2.3 Unity and PICO

| Use | Fact | Source |
|---|---|---|
| Engine | Unity 6.3 LTS (6000.3) | Unity manual version index |
| PICO platform | "All-new PICO Unity SDK Built for PICO OS 6 — Create immersive spatial experiences with OpenXR"; "Project Swan and PICO OS 6 maintain full support for OpenXR" | developer.picoxr.com/pico-os-6 |
| PICO Unity Integration SDK (latest public notes: 3.4.0, 27 Feb 2026) | Unity 6 and XR Interaction Toolkit 3.x (3.1.0); Unity OpenXR Plugin (3.3.0); hand tracking 60 Hz high-frequency mode and Unity XR Hands live preview (3.0.0); video seethrough "works throughout the lifecycle of the app" once enabled (3.0.0); 64-bit only. The public notes do not name PICO OS 6 or Space Pro; spike S2 confirms the OS 6 package on device. | PICO-Unity-Integration-SDK releases |
| PICO known issues and validation rules | OpenGLES + MultiView with URP installed but unused "may crash during runtime" (3.1.0). Project Validation flags PICO Fixed Foveated Rendering with URP as an error (3.1.0), checks MSAA with URP/OpenGLES/Multipass on Unity 6 (3.1.0), checks Vulkan "Optimize Buffer Discards" (3.2.0), and limits composition layers to 4 recommended / 7 maximum (3.1.0). | same |
| GPU buffers | `GraphicsBuffer` created with `UsageFlag.LockBufferForWrite`; `LockBufferForWrite<T>(start, count)` returns a `NativeArray<T>` pointing "directly to GPU memory when possible", with fewer copies than `SetData`. Writes must be linear; the memory may be write-combined and must not be read. | Unity scripting reference |
| Indirect drawing | `Graphics.RenderPrimitivesIndexedIndirect(RenderParams, MeshTopology, GraphicsBuffer indexBuffer, GraphicsBuffer commandBuffer, int commandCount, int startCommand)` with `GraphicsBuffer.IndirectDrawIndexedArgs`; the shader reads the command index through `UnityIndirect.cginc` (`GetCommandID`) | Unity scripting reference |
| Compute | Compute shaders on Vulkan; URP render-graph compute passes (`AddComputePass`) | Unity manual |
| Mesh building off the main thread | `Mesh.AllocateWritableMeshData` → Burst jobs → `Mesh.ApplyAndDisposeWritableMeshData`; `Physics.BakeMesh` runs in jobs | Unity scripting reference |
| Foveation | `XRDisplaySubsystem.foveatedRenderingLevel` (0–1), URP only; OpenXR uses variable rate shading; `SystemInfo.foveatedRenderingCaps` reports device support | Unity manual, XR foveated rendering |
| Late pose | `Application.onBeforeRender` runs after the XR pose update, immediately before rendering | Unity scripting reference |
| Frame timing | `FrameTimingManager` reports CPU and GPU frame times | Unity scripting reference |
| Hands and interaction | `com.unity.xr.hands` (`XRHandSubsystem`, joint poses); XR Interaction Toolkit 3.x (`NearFarInteractor`, `XRPokeInteractor`, XR UI Input Module) | Unity package docs |
| Video on Vulkan | `Texture2D.CreateExternalTexture` takes a `VkImage` but expects RGBA8 and does not import YCbCr images. Unity's `VideoPlayer` plays clips and URLs, not a raw sample stream. Video therefore goes through an own `MediaCodec` plugin (6.7). | Unity discussions thread on `VK_KHR_sampler_ycbcr_conversion`; Unity manual |
| Gaussian splats in standalone VR | `ninjamode/Unity-VR-Gaussian-Splatting`: Unity 6000.3, URP, Vulkan; "Works on desktop as well as Quest 3"; single-pass instanced stereo with foveation; per-model sort; 4D playback. Spark's guidance for Quest 3: "1 million splats or less"; multisampling "adds significant overhead". | GitHub README; sparkjs.dev performance docs |
| Device | Space Pro is listed as an enterprise SKU with 16 GB RAM / 256 GB storage; PICO compares its SoC to XR2 Gen 2 | Knoxlabs; developer.picoxr.com/pico-os-6 |

### 2.4 Reference client pattern (`spectacles-dimensional-os`, branch `development`)

Carried over unchanged:

- **The contract** is a single `PROTOCOL.md`; the server code and every client's protocol module change in the same commit.
- **Wire format:** JSON control frames ending in `\n`, plus FourCC binary frames.
- **Handshake:** `hello_request{ts_client}` → `hello{client_id, time_sync, capabilities{…available, reason}}`.
- **Multiple clients:** shared data is broadcast; control is last-command-wins.
- **Coordinates:** the wire uses the source frame, and each client converts axes.
- **Client structure:**
  - portable logic (`DimOSARClient`) with a `tick()`-driven session state machine `disconnected → connecting → awaiting_hello → ready → failed` and transport/clock ports;
  - a composition root (`DimOSSpecsClient`) routing typed facts to presenters.
- **Pairing:** a six-digit PIN through an IP relay, or the host IP entered by hand.
- **Wrist menu gate:** `PalmGestureGate` in `WristMenuController.ts` (show at palm pitch 42°, hide at −15°; 0.28 s open and 0.08 s close debounce).

---

## 3. Architecture

```
                 ┌──────────────────────── HOST (same LAN) ─────────────────────────────┐
 SDKs / robot ──►│ Rerun gRPC proxy  (rerun --serve-grpc · native viewer · DimOS :9877)  │
 .rrd / .mcap ──►│        │ ReadMessages                  (or LazyStore for large .rrd)  │
                 │        ▼                                                              │
                 │ ┌──────────────────── RerunXRServer (Rust) ───────────────────────┐   │
                 │ │ Ingest → StoreHub{EntityDb} → TransformResolutionCache          │   │
                 │ │ BlueprintReader → ViewModel                                     │   │
                 │ │ ClientSession{cursor, subscriptions, caps}                      │   │
                 │ │   → SceneExtractor (RateGrid · density reducers) → BlobEncoder  │   │
                 │ │ GeoTileFetcher · GraphLayout · Transcoder                       │   │
                 │ │ Adapters: DimOSAdapter (ws :3030) · ViewerControlAdapter        │   │
                 │ └──────────────────────────────┬──────────────────────────────────┘   │
                 └────────────────────────────────┼──────────────────────────────────────┘
                     rerun-xr/1 · ws://host:9880/rerun-xr (JSON + binary)
                                                  ▼
                 ┌────────────────────── PICO Space Pro (PICO OS 6) ───────────────────┐
                 │ RerunXRClient (C#)  RerunXRSession · SceneState · BlobCache ·        │
                 │                     TimelineView · PanelLayout · BudgetGovernor      │
                 │ RerunXRUnityClient  composition root → GpuResidency →               │
                 │                     opaque: points · depth clouds · lines · meshes   │
                 │                     transparent: splats · volumes                    │
                 │                     panels · MotionSystem                            │
                 └──────────────────────────────────────────────────────────────────────┘
```

**Source modes (one binary):**

| Mode | Command | Use |
|---|---|---|
| Connect | `rerun-xr-server connect rerun+http://127.0.0.1:9876/proxy` | A proxy already runs: `rerun --serve-grpc`, a native viewer fed by SDKs, `rerun <file> --serve-grpc`, or DimOS (port 9877) |
| Serve | `rerun-xr-server serve --port 9876` (`re_grpc_server::spawn_with_recv`) | `RerunXRServer` is the proxy; SDKs and desktop viewers connect to it, so there is one buffer |
| Open | `rerun-xr-server open <path-or-url>` (`re_data_source` + `re_importer`; `LazyStore` for `.rrd` files with a footer manifest) | Replay: local `.rrd`/`.rbl`, `.mcap`, LeRobot datasets, URDF and every other format the Rerun CLI imports, or an HTTP URL such as a downloaded example recording |

**Supported setups:**

| Setup | Command(s) | Write-back |
|---|---|---|
| Stock Rerun, live logging | `rerun --serve-grpc` (or a native viewer) + `rerun-xr-server connect …:9876`, or `rerun-xr-server serve` and point `rr.connect_grpc()` at it | — |
| Stock Rerun, own recordings and downloaded samples | `rerun-xr-server open file.rrd` / `open https://…/example.rrd` | — |
| ROS 2 bags and other files | `rerun-xr-server open run.mcap` / `open ./lerobot_dataset` | — |
| DimOS live, Go2 | `dimos run unitree-go2` + `rerun-xr-server connect rerun+http://127.0.0.1:9877/proxy --dimos ws://127.0.0.1:3030/ws` on the same machine | Click-to-navigate and teleop |
| DimOS, single buffer for viewer and headset | `rerun-xr-server serve --port 9877 --dimos …` started first; DimOS finds the port taken and logs into it (`rerun_init`) | Click-to-navigate and teleop |
| DimOS replay | `dimos --replay run unitree-go2` + connect as above | Clicks reach the planner; no robot moves |
| `dimos-viewer` alongside the headset | Both read the same proxy (port 9877) and send to the same `RerunWebSocketServer` | Both; last command wins |

---

## 4. `RerunXRServer` (Rust)

### 4.1 Layout

```
server/
  Cargo.toml                        # workspace; Rerun crates pinned "=0.39.0"
  crates/
    rerun_xr_protocol/   # message types, JSON + binary codecs; no Rerun dependency
    rerun_xr_ingest/     # Source (connect/serve/open) → LogMsg; StoreHub; LazyStore paging; MCAP lenses
    rerun_xr_scene/      # BlueprintReader, ViewModel, SceneExtractor, RateGrid, transforms
    rerun_xr_encode/     # BlobEncoder: quantize, spatial tiling, shuffle, meshing, depth and volume
                         # resampling, splat packing, JPEG/PNG, GOP index, series downsampling, audio PCM
    rerun_xr_services/   # GeoTileFetcher, GraphLayout, Transcoder
    rerun_xr_net/        # WebSocket accept loop, ClientSession, scheduler, mDNS, pairing
    rerun_xr_adapters/   # DimOSAdapter, ViewerControlAdapter
    rerun-xr-server/     # binary: CLI, config, status page
  py/                    # maturin wheel → `pip install rerun-xr-server` (rerun_py uses maturin too)
  fixtures/              # recordings + golden protocol dumps
```

**Dependencies:**
- General: `tokio`, `tokio-tungstenite`, `serde`/`serde_json`, `mdns-sd`, `qrcode`, `image`, `zstd`, `glam`, `half`, `meshopt`, `symphonia` (audio decode), `reqwest` (map tiles), `fjadra` (graph layout).
- Rerun: `re_grpc_client`, `re_grpc_server`, `re_log_channel`, `re_log_encoding`, `re_data_source`, `re_importer`, `re_lenses`, `re_mcap`, `re_log_types`, `re_entity_db`, `re_query`, `re_dataframe`, `re_chunk`, `re_chunk_store`, `re_chunk_index`, `re_tf`, `re_sdk_types`, `re_types_core`, `re_arrow_json`, `re_video` (features `av1`, `ffmpeg`), `re_protos`, `re_uri`, `re_async`, `re_backoff`.

The WebSocket accept loop is a collaborator of `ClientSession`, not the owner of session state.

### 4.2 Ingest
- `Source::{Connect(ProxyUri), Serve(SocketAddr), Open(LogDataSource)}` produce a `LogReceiver`.
  - `Connect` uses `re_grpc_client::stream`.
  - `Serve` uses `spawn_with_recv`.
  - `Open` uses `re_data_source::LogDataSource` (local file or HTTP URL), so every format the Rerun CLI imports is supported.
- **Large `.rrd` files in Open mode:**
  - When the file has a footer manifest, `StoreHub` builds a `LazyStore` over `RrdChunkProvider`. Each tick asks it for the chunks relevant to the visible entities at the sampled times and loads only those into the `EntityDb`.
  - `gc_with_target` evicts chunks beyond `--memory-limit`, so recordings larger than RAM play.
  - Without a manifest the file loads fully (1.2). S1 checks whether `rerun rrd migrate` writes a manifest for older files.
- `StoreHub` keeps `HashMap<StoreId, EntityDb>`; blueprint stores are keyed by application id. `SetStoreInfo` creates a store and `ArrowMsg` goes to `EntityDb::add_log_msg`.
- The returned `ChunkStoreEvent`s feed `TransformResolutionCache::process_store_events` and a dirty set of `(store, entity_path)` used in live mode.
- **Memory limit** (`--memory-limit`): when exceeded, `gc_with_target` drops the oldest data and the recording reports `history_truncated`.
- **Reconnect** with `re_backoff`. Replayed chunks are deduplicated by `ChunkId`.
- **MCAP additions:** in Open mode, retain the pinned upstream MCAP importer and its ROS 2/Foxglove lenses, then append bounded custom ROS conversions into the same `StoreId`. **Pinned-API adaptation:** `McapImporter::emit_chunks` constructs its decoder registry internally; its lens builders are private and no public registry injection exists. `register_custom_importer` registers a separate importer, not additional lenses on the existing one. Therefore LaserScan/Marker/MarkerArray use the bounded CDR1 reader and an ordered supplemental pass; do not describe them as registered upstream `re_lenses`. Marker TF-at-stamp, replacement generations and future expiry clears require recording-wide ordering beyond chunk-local parallel lenses. See `server/crates/rerun_xr_ingest/src/ros/README.md` for the exact pinned source APIs. Preserve upstream conversions and visible raw/unconverted channel cards.
  - Preserve original message-log, message-publish and header timestamps. A checksum-bound original-author static calibration sidecar may supplement missing TF, never replace recorded edges, and must remain visibly identified as supplemental author calibration. The authentic localization scan corpus uses its producer's published `base_link`→`laser` pose `[0.085, 0, 0]` metres and yaw `3.14` radians; this is not recorded TF. Missing authentic finite-lifetime/DELETEALL events remain named recording-evidence gates.
  - **`sensor_msgs/LaserScan`** becomes `Points3D` in the message frame: ranges and angles → xy; intensities → `colormap`.
  - **`visualization_msgs/Marker`** and **`MarkerArray`**, per marker type:
    - `CUBE` / `SPHERE` / `CYLINDER` → boxes, ellipsoids, cylinders;
    - `ARROW` → `Arrows3D`;
    - `LINE_STRIP` / `LINE_LIST` → `LineStrips3D`;
    - `POINTS` / `SPHERE_LIST` / `CUBE_LIST` → `Points3D` / `Boxes3D`;
    - `TRIANGLE_LIST` → `Mesh3D`;
    - `TEXT_VIEW_FACING` → labels;
    - `MESH_RESOURCE` → `Asset3D` when the resource resolves to a local file;
    - `lifetime`, `DELETE` and `DELETEALL` → `Clear` at the right time.
  - These entities carry `source:"rerun-xr-lens"` in the entity tree, because the desktop viewer does not show them for the same file.

### 4.3 Views and blueprint
- `BlueprintReader` reads the blueprint store with `re_arrow_json::json_from_store`. It builds containers (`ContainerKind` Horizontal / Vertical / Grid / Tabs, shares, active tab) and views:
  - `class_identifier`, `display_name`, `space_origin`, `ViewContents`;
  - visible time ranges, 3D background and line grid;
  - tensor slice selection and scalar mapping;
  - map background and zoom;
  - graph forces;
  - dataframe query.
- **View membership:** evaluate `ViewContents` with `EntityPathFilter`, then keep entities whose archetypes match the view class (table in 4.6).
- **No blueprint:** auto layout with `blueprint.source = "auto"`:
  - one 3D view at the deepest common spatial root;
  - one panel per image, video or depth entity;
  - one time-series panel per scalar subtree;
  - one text-log panel;
  - one panel per tensor, audio, state, graph, geo or bar-chart subtree.
  If a desktop viewer runs on the host, `ViewerControlAdapter` can replace this with the viewer's `GetBlueprint` result.

### 4.4 Time and scheduling
- **Cursor:** `ClientSession` owns `{timeline, t, mode: paused | playing(speed) | follow_live}`. Link groups share one cursor across clients and, through `ViewerControlAdapter`, the desktop viewer (poll `GetViewerState` at 10 Hz, push `SetTimeCursor`).
- **Tick rate:** up to 30 Hz while playing or following live; only on change while paused.
- **Each tick:**
  1. Compute the visible entity set for the subscribed views.
  2. For each entity, compute its sample times with `RateGrid` (4.5): one time for latest-at; a sampled set of times inside the window for visible time ranges; range windows for series, logs and states.
  3. Resolve components at those times; in Open mode with `LazyStore`, load the relevant chunks first.
  4. Build a `TransformForest`.
  5. Express every entity in its view's `space_origin` frame (`transform_from_to`).
  6. Apply density reducers (4.5) and encode new content as blobs. Each sampled row is its own blob, so a sliding window only produces blobs for rows entering it.
  7. Send one `scene` snapshot.
- **The `scene` message is a full snapshot of the visible set** (entity → blob ids, params, transform, delivered rate and density). The client computes diffs against its own state, so the server keeps no copy of what the client shows.
- **Prefetch:** `scene.prefetch` lists blob ids in priority order. While playing, these are the samples of the next 2 s. While paused, they are the grid samples within ±1 s of the cursor, so short scrubs land on cached data. The client decides whether to request them; the server sends nothing unrequested.
- **Live mode:** `t` follows the latest time on the timeline; only dirty entities are re-resolved. A dirty entity is re-sent at most at its rate cap in wall-clock time.

### 4.5 Presence over rate: `RateGrid` and density reducers

**Rate.** Every data class has a rate cap *r* in Hz (defaults below, declared in `hello_request.rates`).

| Situation | Sample time |
|---|---|
| Entity's source rate ≤ *r* | Every row, as Rerun would show it |
| Temporal timeline | `t_s = ⌊t · r⌋ / r`; the row shown is latest-at(`t_s`). Rows between grid points are skipped. |
| Sequence timeline | The grid is a stride of `⌈p / r⌉` sequence steps, where *p* is the timeline's playback rate (default 30 steps/s, as in Rerun) |
| Visible time range | The window's rows are sampled on the same grid, so a 10 s window of 30 Hz depth at 5 Hz holds 50 clouds |
| Live (`follow_live`) | Newest row, at most *r* times per wall-clock second |
| Source rate | Estimated per entity from its row times over the last 2 s (live) or from the chunk index (recordings) |

The grid is fixed in recording time, so the same cursor always yields the same rows and blob ids. Replay, scrubbing, prefetch and other clients share cache entries.

**Default rate caps** (Hz; the client may lower them, `BudgetGovernor` lowers them further under load, `rate_request` sets a per-entity value):

| Class | Archetypes | Cap |
|---|---|---|
| `transforms` | `Transform3D`, `CoordinateFrame`, `InstancePoses3D`, `Pinhole` | 30 (tick rate) |
| `points` | updating `Points3D`, `LineStrips3D`, `Arrows3D`, boxes and other primitives, keypoints | 10 |
| `depth` | `DepthImage`, `EncodedDepthImage` | 5 |
| `images` | `Image`, `EncodedImage`, `SegmentationImage`, tensor slices, 2D overlays | 10 |
| `video` | `VideoStream`, `AssetVideo` (hardware-decoded on the headset) | source rate |
| `video_transcoded` | video the headset cannot decode, or beyond `max_video_streams` | 5 |
| `meshes` | updating `Mesh3D`, `Asset3D`, `GridMap`, `VoxelGridMap`, uniform `Boxes3D` voxels | 2 |
| `volumes` | `Volume3D` | 2 |
| `splats` | `GaussianSplats3D` | 5 |
| `graphs` | `GraphNodes`, `GraphEdges` (layout updates) | 5 |
| `series` | `Scalars`, `SeriesLines`, `SeriesPoints`, `Measurements`, `BarChart`, `TextLog`, `StateChange` | every row (series are downsampled per pixel instead) |
| `audio` | `AssetAudio` | continuous |

**Density caps** (declared in `hello_request.budgets`), applied after rate:

| Class | Cap (default) | Reducer |
|---|---|---|
| Resident points | `max_points` 8M; live `max_live_points` 100k per scan | Voxel downsample of the largest entities |
| Depth images | `max_depth_px` 76 800 (320 × 240) per stream | Block downsample keeping the median of valid depths per block, so edges do not produce flying pixels |
| Images | `max_image_px` 1 280 × 720 per image; `max_texture_px` 16.7M total | Area downscale, then JPEG |
| Volumes | Aggregate `max_volume_voxels` 16.7M and 128 MiB GPU storage, including 4 MiB staging and current/pending epochs | Fractional box-filter resample per axis with static precedence and shared-source accounting, preserving original physical extent and anisotropic spacing |
| Splats | `max_splats` 1M; `max_splat_sh_degree` 0 | Keep the splats with the largest opacity × projected volume; truncate SH coefficients |
| Triangles | `max_triangles` 2M | `meshopt` simplification of the largest meshes |
| Voxels | — | Greedy-meshed into bricks (4.6); triangles count against `max_triangles` |
| Instance poses | `max_instance_poses` 256 per entity | First *n* poses |
| Labels | `max_labels` 200 | The client draws the 200 nearest to the user (6.6) |

**Reporting:**
- Every `scene` entity carries `rate:{delivered_hz, source_hz}` and `density:{delivered, source, unit}`; `scene.decimated` lists the entities where either is reduced.
- The UI shows both badges (6.9.6).
- `BudgetGovernor` never lowers a cap below `min_rates` (default 1 Hz), so every stream keeps updating.

### 4.6 Archetype mapping

**3D**

| Archetype | `RerunXRServer` | Blob | Headset |
|---|---|---|---|
| `Points3D` | Resolve colours from `colors` or `class_ids` + `AnnotationContext`. Radii: positive = world size; negative = screen-space size (DimOS `"points"` mode), sent as a flag. Spatial tiling into octree leaves of ≤ 16 384 points; points within a tile in a deterministic random order, so every prefix is a uniform subsample. xyz quantized to 16 bits per tile. Multiple instance poses → `POSE`. | `PNTS` per tile (+ `POSE`) | GPU point renderer (6.5) |
| Keypoints (`Points3D` with `keypoint_ids` + `AnnotationContext` connections) | Skeleton edges from the annotation context's keypoint connections | `LINE` | Line renderer |
| `DepthImage`, `EncodedDepthImage` (3D, with `Pinhole`) | Decode RVL/PNG/TIFF; convert to `u16` at the stream's `meter`; downsample to `max_depth_px` | `DPTH` | GPU back-projection (6.6) |
| `Boxes3D` (uniform half-size, e.g. DimOS voxels), `VoxelGridMap` | Values → colours through `colormap` and `value_range`. Bricks of 32³ cells, each greedy-meshed separately, so an update re-sends only changed bricks. | `MESH` per brick | Mesh; `opacity` < 1 by alpha-to-coverage |
| `GridMap` | Raster through `colormap` to RGBA; quad from `cell_size`, pose, `opacity`, `draw_order` | `IMG ` + quad params in `scene` | Textured quad |
| `Volume3D` | Resample to aggregate `max_volume_voxels`; negotiated minor-1 raw `f16` retains scalar bits; legacy minor-0 normalized `r16` remains available with explicit reduction; send `gamma`, `colormap`, `optical_density` | `VOLM` | Ray marching (6.6) |
| `GaussianSplats3D` | Reduce to `max_splats` and `max_splat_sh_degree`; tile into ≤ 65 536 splats with AABBs; quantize centres per tile | `SPLT` per tile | Sorted splat renderer (6.6) |
| `Boxes3D` (general), `Ellipsoids3D`, `Capsules3D`, `Cylinders3D` | Instance list | `INST` | GPU instancing |
| `Mesh3D` (incl. DimOS costmap quad) | Pass through; albedo texture as PNG/JPEG; simplify above the triangle budget. Multiple instance poses → `POSE`. | `MESH` + `IMG ` (+ `POSE`) | Mesh, instanced per pose |
| `Asset3D` | Bounded CPU import of GLB/glTF, local OBJ+MTL, STL and the pinned DAE/PLY subset. Preserve immutable source-local material partitions and node affines; compose `W * pose * node`. | `MESH`, optional shared `IMG ` and `POSE` | Existing shared mesh/material/pose renderer; no glb passthrough or runtime glTF import |
| `InstancePoses3D` | Pose list per entity, first pose only for visualizers that support one (Rerun's semantics) | `POSE` | Applied by the owning renderer |
| `LineStrips3D` | Polylines with per-point radius, per-strip colour | `LINE` | GPU-expanded lines (6.6) |
| `Arrows3D` | Shaft as `LINE`, heads as cone instances | `LINE` + `INST` | same |
| Labels (`labels` on points, boxes, lines, etc.) | Label text and anchor per instance | in `scene` | `LabelPresenter` (6.6) |
| `Transform3D`, `CoordinateFrame`, `TransformAxes3D` | `re_tf` | in `scene` | Entity transforms, axis gizmos |
| `Pinhole` | Intrinsics, resolution, image plane distance | in `scene` | Frustum + image plane + linked panel; intrinsics for depth back-projection |

**2D views**

| Archetype / view | `RerunXRServer` | Blob / message | Headset |
|---|---|---|---|
| `EncodedImage` (DimOS colour) | Pass through JPEG/PNG; re-encode only above `max_image_px` | `IMG ` | Panel image / frustum texture |
| `Image` (all pixel formats incl. NV12, YUY2, raw Bayer) | Convert to RGB, downscale, JPEG | `IMG ` | same |
| `SegmentationImage` | Colour class ids through `AnnotationContext`; PNG so class edges stay exact | `IMG ` | Overlay with `opacity` and `draw_order` |
| `DepthImage`, `EncodedDepthImage` (2D) | Colormapped JPEG over `depth_range` | `IMG ` | Panel |
| `VideoStream` | Pass through Annex-B / OBU samples; GOP index from `is_keyframe`; on seek, send from the preceding keyframe. Codec not decodable on the headset or over `max_video_streams` → `Transcoder` decodes with `re_video` and sends JPEG frames at `video_transcoded`. | `VSMP` or `IMG ` | `MediaCodec` plugin (6.7) or image panel |
| `AssetVideo` + `VideoFrameReference` | Demux mp4 with `re_video::demux`, send as `VSMP` (same transcoding rule) | `VSMP` or `IMG ` | same |
| `Points2D`, `Boxes2D`, `LineStrips2D`, `Arrows2D`, `Ellipses2D` on images | Primitives in image space; ellipses tessellated into strips | in `scene` / `LINE` | Drawn over the image panel |
| `Scalars`, `SeriesLines`, `SeriesPoints`, `Measurements` | Range query over the visible window; min/max per pixel bucket; for `Measurements` also the ±1σ band | `SERS` | GPU line plot with bands |
| `StateChange`, `StateConfiguration` | Lanes of `[t0, t1, value]` segments over the visible window; labels, colours and visibility from the configuration | `states` (JSON) | State timeline panel |
| `TextLog` | Rows around the cursor | `textlog` (JSON) | Text list |
| `TextDocument` | Text and format (plain / Markdown) | in `scene` | Markdown subset as TextMeshPro rich text |
| `Tensor` | Slice with `TensorSliceSelection`; map with `TensorScalarMapping` (colormap, gamma); 2D image of the selected dimensions | `IMG ` | Tensor panel with one slider per non-displayed dimension (`tensor_slice_request`) |
| `BarChart` | Values; above 1 024 bars, min/max per pixel | `bars` (JSON) | Bar panel |
| `GraphNodes`, `GraphEdges` | `GraphLayout` runs `fjadra` with the blueprint's forces; positions re-sent at `graphs` rate until the layout settles | `graph` (JSON) | Graph panel |
| Dataframe view | `re_dataframe` query from `DataframeQuery`; one page of rows per request | `table` (JSON) | Table panel with recycled rows (`table_request`) |
| `GeoPoints`, `GeoLineStrings` (map view) | `GeoTileFetcher` downloads tiles for the panel's viewport from the `MapBackground` provider and caches them on disk; features as lat/lon | `geo` (JSON) + `IMG ` tiles | Map panel (Web Mercator on the client; `geo_view_request` for pan and zoom) |
| `AssetAudio` | `symphonia` decodes to 48 kHz PCM; 1 s chunks around the cursor; waveform as min/max per pixel | `PCM ` + `SERS` | Audio panel; plays while time plays at 1× |
| `McapChannel`, `McapMessage`, `McapSchema`, `McapStatistics` (unconverted channels) | Topic, schema, message count and rate | in `scene` | Card listing the channel (1.2) |
| `RecordingInfo` | Name, start time | `recording` | Recording picker and title |
| `GaussianSplats3D`, `Volume3D` in 2D views | — | `unsupported` | Card naming the archetype |

**Blob ids** are `hash(store_id, entity_path, row ids, encode params)`, so the same id always means the same bytes. `BlobEncoder` keeps an LRU of encoded blobs so it can answer `blob_request` without re-encoding.

### 4.7 Budgets and caps
- The client declares rate caps (`rates`) and density caps (`budgets`) in `hello_request` and updates them with `budget_request`.
- These are **resident and delivery** caps. The GPU chooses what to draw per frame (6.5).
- `SceneExtractor` applies them in a fixed order:
  1. rate (4.5);
  2. density per class (4.5);
  3. JPEG size, then point density of the largest entities, until the session fits `max_bitrate_mbps`, weighting entities by screen size (using `client_pose` when the client sends it).
- Live scans are kept within `max_live_points` independently of static data.

### 4.8 Network, pairing, security
- **Ports:** WebSocket `:9880`, path `/rerun-xr`. Status page on `127.0.0.1:9881`, showing sources, stores, memory, clients, per-entity rates and the QR code. Neither collides with Rerun (9876, web 9090), DimOS (9877, 9878, 3030) or ARModule (8787, launcher 8790).
- **Discovery and pairing:**
  - mDNS service `_rerun-xr._tcp`;
  - a QR code printed in the terminal, carrying `rerun-xr://host:port?token=…`;
  - a six-digit PIN through the same IP-relay worker the Spectacles project uses.
- **Security:**
  - every connection must present the per-run token;
  - binding is configurable with `--bind`;
  - TLS uses a self-signed certificate, with its fingerprint carried in the QR code.
- **Outbound traffic:**
  - `GeoTileFetcher` is the only component that contacts the internet.
  - It sends an identifying `User-Agent` and caches tiles on disk, as the OpenStreetMap tile usage policy requires.
  - `--no-map-tiles` disables it; the map panel then shows the reason (1.2).

### 4.9 Adapters
- **`DimOSAdapter`** is a WebSocket client to the URL given with `--dimos` (DimOS default `ws://127.0.0.1:3030/ws`). It sends DimOS's own message shapes (`click`, `twist`, `stop`, `heartbeat`), using the same frame and semantics as `dimos-viewer`.
  - `RerunWebSocketServer` binds `127.0.0.1` unless DimOS's `rerun_host` is set, so `RerunXRServer` runs on the DimOS machine. Running it elsewhere requires setting `rerun_host`; there is no silent fallback.
  - A click uses the server-validated hit in the 3D view's `space_origin` frame, with its original basis/units and selected entity path retained as provenance. An explicit host `planner_from_origin` calibration maps the position to the planner frame in metres. DimOS's JSON `entity_path` field becomes `PointStamped.frame_id`, so the adapter sends the calibrated planner frame there; it never substitutes the selected geometry path for a coordinate frame or infers calibration.
  - Whether a click moves the robot depends on the DimOS blueprint (`unitree-go2` yes, `unitree-go2-basic` no). The adapter cannot observe this, so a `writeback` result with `ok:true` only means the message was delivered.
  - Clicks are debounced at 100 ms and `twist` is rate-limited.
  - `stop` is sent when the teleoperating client disconnects or is silent for 500 ms.
  - `hello.capabilities.writeback` is available only while the adapter is connected.
- **`ViewerControlAdapter`** is a `ViewerControlService` client generated in `re_protos`. It handles time-cursor sync and blueprint reads, and works only when the desktop viewer runs on the same host.

### 4.10 Versioning and distribution
- **Releases track Rerun minors** (`rerun-xr-server 0.39.x` ↔ Rerun 0.39). The `rerun-xr/1` protocol is versioned separately, so the headset app does not change when Rerun does.
- **Unstable archetypes** (`Volume3D`, `VoxelGridMap`, `GaussianSplats3D`, `VideoStream`, `EncodedDepthImage`, `AssetAudio`, `Measurements`, `McapMessage`) each have a golden fixture. A Rerun upgrade is merged only when those fixtures still map to the same blobs or the mapping is updated in the same commit.
- **CI compatibility matrix:** producers 0.32 (DimOS), 0.36, 0.38 and 0.39 feed `rerun-xr-server 0.39`, over gRPC and via `.rrd`.
- **Distribution:**
  - `pip install rerun-xr-server` (maturin wheel);
  - `cargo install` / `cargo binstall`;
  - Homebrew tap;
  - binaries for macOS arm64 and Linux x86_64/arm64 (Jetson).
- ffmpeg is an optional runtime dependency, used only for transcoding H.264/H.265/VP8/VP9.

---

## 5. `PROTOCOL.md` — `rerun-xr/1`

The server code (`rerun_xr_protocol`), `PROTOCOL.md` and the client protocol module (`RerunXRClient/Protocol`) change in the same commit.

### 5.1 Conventions
- **Frames:** one WebSocket per client. JSON text frames are UTF-8, end in `\n`, and always have a `type` field. Binary frames are little-endian.
- **Naming:** client commands are `*_request`; server facts are bare nouns.
- **Coordinates:** the wire frame is the Rerun scene frame of each view's `space_origin`, in that view's `ViewCoordinates` (sent in `blueprint`). The client converts axes; the server never does.
- **Time:** `i64` values, nanoseconds for temporal timelines and an index for sequence timelines, together with the timeline's `time_type`.
- **GPU layout:** fields a client uploads to the GPU unchanged (`PNTS`, `SPLT` and `LINE` records, `INST` and `POSE` records, `DPTH` and `VOLM` texels) start at 4-byte-aligned offsets, and record sizes are multiples of 4 bytes.

### 5.2 Handshake
```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"…","ts_client":1234.567,
 "client":{"device":"pico_space_pro","app_version":"1.0.0","renderer":"unity"},
 "rates":{"transforms":30,"points":10,"depth":5,"images":10,"video":"source",
          "video_transcoded":5,"meshes":2,"volumes":2,"splats":5,"graphs":5},
 "min_rates":1,
 "budgets":{"max_points":8000000,"max_live_points":100000,"max_triangles":2000000,
            "max_depth_px":76800,"max_image_px":921600,"max_texture_px":16777216,
            "max_volume_voxels":16777216,"max_splats":1000000,"max_splat_sh_degree":0,
            "max_instance_poses":256,"max_labels":200,
            "max_video_streams":2,"max_bitrate_mbps":120},
 "decoders":["h264","h265"]}
```
```json
{"type":"hello","client_id":"c3f1a9","time_sync":{"ts_client":1234.567,"ts_server":5678.901},
 "server":{"version":"0.39.0","rerun_version":"0.39.0"},
 "capabilities":{
   "live":{"available":true,"reason":null},
   "video":{"available":true,"reason":null,"codecs":["h264","h265"],
            "transcode":{"available":true,"reason":null,"codecs":["av1","h264","h265","vp8","vp9"]}},
   "lazy_loading":{"available":true,"reason":null},
   "map_tiles":{"available":true,"reason":null},
   "writeback":{"available":true,"reason":null,"kinds":["click","twist","stop"],"target":"dimos"},
   "viewer_sync":{"available":false,"reason":"no viewer on this host"}}}
```
Then the server sends `recordings`. Once a recording is active it sends `recording`, `blueprint`, `time` and `scene`.

### 5.3 Server → client
| Type | Content |
|---|---|
| `recordings` | `[{store_id, application_id, recording_id, name, source, state, reason}]` |
| `recording` | timelines `[{name, time_type, range, playback_rate}]`, entity tree (path, archetypes, stable `entity_idx`, `source`), `history_truncated` |
| `blueprint` | `source: "recording" \| "viewer" \| "auto"`, containers (kind, shares, children), views (`view_id`, class, name, `space_origin`, `view_coordinates`, `entity_idx[]`, `background`, `line_grid`, `visible_time_ranges`, class-specific settings: tensor slice and mapping, map provider and zoom, graph forces, dataframe query, time axis) |
| `timeline_density` | per timeline: `{timeline, bins:[{t0, t1, count}]}` for the time-panel density graph, re-sent when the range grows |
| `time` | `{timeline, t, mode, speed, ts_server}`. The client derives the playhead as `t + (now_server − ts_server) · speed`. |
| `scene` | full snapshot of the visible set: `entities:[{entity_idx, view_id, kind, blob_ids[], params, pos[3], quat[4], scale[3], rate:{delivered_hz, source_hz}, density:{delivered, source, unit}, labels?}]`, `pinholes:[…]`, `decimated:[entity_idx]`, `prefetch:[blob_id]` |
| `selection` | component values of the selected entity at `t` (Arrow → JSON) |
| `textlog` | `{view_id, rows:[{t, level, text}]}` |
| `states` | `{view_id, lanes:[{entity_idx, segments:[{t0, t1, value}]}], config:{values, labels, colors, visible}}` |
| `bars` | `{view_id, entity_idx, values:[…] \| {min:[…], max:[…]}}` |
| `graph` | `{view_id, nodes:[{id, pos[2], label, color, radius}], edges:[{a, b, directed}], settled}` |
| `table` | `{view_id, columns:[…], rows:[[…]], offset, total}` |
| `geo` | `{view_id, center, zoom, tiles:[{z, x, y, blob_id}], features:[{entity_idx, kind, latlon:[…], color, radius}], attribution}` |
| `writeback` | adapter result `{kind, ok, reason}` |
| `stats` | server memory, ingest rate, session bitrate, loaded vs total chunks for lazy stores |
| `error` | `{code, message}`; fatal codes close the connection |
| binary | blob frames (5.5) answering `blob_request`, and `VSMP` video streamed for subscribed panels |

### 5.4 Client → server
| Type | Content |
|---|---|
| `recording_request` | `{store_id}` |
| `subscribe_request` | open views, plus visible / hidden per view |
| `time_request` | `{timeline?, t?, mode?, speed?}` |
| `budget_request` | updated `rates` and `budgets` |
| `rate_request` | `{entity_idx, hz \| null}`: a per-entity rate override; `null` returns to the class cap |
| `blob_request` | `{blob_ids:[…]}`: blobs referenced by `scene` or `scene.prefetch` and missing from `BlobCache` |
| `select_request` | `{entity_idx, instance?}` |
| `tensor_slice_request` | negotiated minor 1: `{view_id, entity_idx, controls:{selection, colormap, gamma, filter, value_range}}`; complete typed selection and nullable range override are specified in `PROTOCOL.md` |
| `table_request` | `{view_id, offset, limit, sort?}` |
| `geo_view_request` | `{view_id, center:[lat, lon], zoom}` |
| `writeback_request` | `{kind:"click", pos:[x,y,z], view_id, entity_path}` \| `{kind:"twist", linear:[3], angular:[3]}` \| `{kind:"stop"}` |
| `link_request` | join or leave a cursor link group (including the desktop viewer) |
| `client_pose` | headset pose in the view frame, ≤ 5 Hz |

### 5.5 Binary frames
Every binary frame starts with this 24-byte header:

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | FourCC |
| 4 | 2 | protocol minor |
| 6 | 2 | flags (bit 0: zstd payload; other bits per type) |
| 8 | 8 | `blob_id` (u64; for `VSMP`, the sample id) |
| 16 | 4 | `entity_idx` |
| 20 | 4 | payload length |

| FourCC | Payload (after zstd decompression when flag bit 0 is set) |
|---|---|
| `PNTS` | 48-byte tile header: `f32 aabb_min[3]`, `f32 aabb_max[3]`, `f32 quant_scale[3]`, `u32 n`, `u32 tile_flags` (bit 0 per-point colour, bit 1 per-point radius, bit 2 screen-space radius), `f32 uniform_radius`. Then `u8 uniform_rgba[4]` when bit 0 is clear. Then `u16 rec[4n]` per point: x, y, z quantized relative to `aabb_min`, plus radius as `f16` (0 when bit 1 is clear). Then `u8 rgba[4n]` when bit 0 is set. Points are in shuffled order (4.6). 12 bytes per point with colour, 8 without. |
| `DPTH` | `u16 w`, `u16 h`, `u8 format` (`u16` depth), 3 bytes padding, `f32 meter`, `u16 depth[w·h]`; 0 = invalid. Intrinsics, `colormap`, `depth_range` and `point_fill_ratio` are entity params in `scene`. |
| `SPLT` | 48-byte tile header as `PNTS` (`tile_flags` bit 3: SH present), `u32 sh_degree`, 4 bytes padding; then per splat 24 bytes: `u16 pos[3]` + padding, `f16 scale[3]` + padding, `u32 quat` (smallest-three, 10:10:10:2), `u8 rgba[4]`; then `f16 sh[3·((d+1)²−1)]` per splat when degree *d* > 0 |
| `LINE` | `u32 strips`, `u32 points`, `u32 tile_flags` (bit 2 screen-space radius), `f32 uniform_radius`; `u32 strip_start[strips+1]`; `f32 pos[3·points]`; `f16 radius[points]` padded to 4 bytes (when per-point); `u8 rgba[4·strips]` |
| `MESH` | `u32 v`, `u32 i`, `f32 pos[3v]`; optional `i8 oct_normal[2v]` padded to 4 bytes, `u8 rgba[4v]`, `f32 uv[2v]`; `u32 idx[i]` |
| `INST` | `u8 primitive` (box, ellipsoid, capsule, cylinder, cone), 3 bytes padding, `u32 n`, per instance `f32 pos[3]`, `f32 quat[4]`, `f32 scale[3]`, `u8 rgba[4]` (44 bytes) |
| `POSE` | `u32 n`, per pose `f32 pos[3]`, `f32 quat[4]`, `f32 scale[3]` (40 bytes) |
| `IMG ` | `u16 w`, `u16 h`, `u8 format` (jpeg / png / r8 / rgba8), `u8 colorspace`, 2 bytes padding, bytes |
| `VOLM` | `u16 w`, `u16 h`, `u16 d`, `u8 format` (1 = legacy normalized `r16`, 2 = minor-1 raw `f16`), `u8 colormap`, `f32 voxel_size[3]`, `f32 value_range[2]`, `f32 gamma`, `f32 optical_density`, `u16 voxels[w·h·d]` in `[z, y, x]` order |
| `VSMP` | `u32 stream_id`, `u8 codec`, `u8 keyframe`, 2 bytes padding, `i64 pts`, sample bytes |
| `PCM ` | `u32 sample_rate`, `u16 channels`, 2 bytes padding, `i64 t_start`, `i16 samples[…]` (interleaved, 1 s per chunk) |
| `SERS` | `u32 view_id`, `u32 n_series`; per series `u32 series_idx`, `u32 n`, `u32 flags` (bit 0: band present), `i64 t[n]`, `f32 min[n]`, `f32 max[n]`, and when bit 0 is set `f32 band_lo[n]`, `f32 band_hi[n]` |

#### Asset3D CPU format subset

Asset imports produce canonical `MESH` resources, optional albedo `IMG ` resources,
and per-draw node affines. Multiple entity poses use the negotiated affine `POSE`
resource; repeated nodes and views share immutable buffers. `ASST` was an obsolete
wire sketch and is not emitted. Preserve source Clear lifetimes, independent
geometry/transform sampling, material partitions and transactional triangle budgets.

DAE follows the pinned CPU importer: triangle primitives; positions, normals and UVs;
Blinn/Phong/Lambert diffuse or Constant emission factors; matrix/translation/rotation/
scale stacks; document, scene and nested-node up-axis corrections. Texture images,
other primitives, lookat/skew, controller/instance-node references and external
geometry are explicit nonfatal source warnings when other triangles can render.
The pinned importer does not apply authored unit scales. XML counts, identifiers,
depth and parser temporaries are admitted before parsing; malformed source tables
or indices produce an asset diagnostic. No external XML entities or network resource
loads are permitted.

PLY follows the pinned mesh importer for ASCII, little-endian and big-endian payloads:
required x/y, optional z (zero default), complete nx/ny/nz, RGB plus optional alpha,
and integer `vertex_indices` or `vertex_index` face lists. Polygons fan from the first
vertex, matching upstream; arbitrary concave polygons are not a general triangulation
promise. Unknown properties/elements remain warnings, missing topology is an error.
Scalar and list counts are checked before allocation; lists stream rather than
allocating from untrusted counts. Original pinned fixture provenance and adapted-code
licenses accompany these parsers. SDK-authored replay wrappers, clocks and placements
are identified separately from original asset bytes.

#### Negotiated affine geometry and image composition

The implementations and independent wire fixtures define the existing minor-0
layouts; never reinterpret a legacy record to add fields. For minor 1:

- `instance_poses` opts into affine `POSE`. Its first word is
  `count | 0x80000000`, followed by `u32 flags=1` and `count` column-major `f32[12]`
  affine records (48 bytes each). An untagged count retains the original 40-byte
  TRS records. Require finite renderable values and exact payload lengths. Admit
  the first `max_instance_poses` poses (default 256, ceiling 32,768) per entity,
  with at most 32,768 admitted poses across a scene. Cleared/absent pose overrides
  mean one identity placement; exhausted admission suppresses the geometry with
  a diagnostic and must not become an identity placement.
- PNTS params carry `root_from_geometry`, optional `pose_blob_id` and
  `pose_count`. MESH params carry per-draw `blob_id`, `root_from_mesh`, and, for
  posed draws, `root_from_geometry`, `pose_blob_id`, `pose_count` and
  `geometry_from_mesh`. Compose `presentation * W * pose * mesh_node` in that
  order. Preserve shear, reflection and singular transforms without an inverse
  or lossy TRS decomposition. POSE dependencies are declared in
  `resource_blob_ids` and routed to their own bounded GPU arena, separately from
  IMG dependencies. Immutable geometry and poses are shared across views.
- Points and meshes repeat the whole source geometry per pose. Primitive shape
  attributes and poses zip, clamping shorter arrays to their last item. Lines,
  arrows, GridMap, VoxelGridMap and 3D image planes use the first pose. Pinhole
  frustums, Depth3D rays and ordinary 2D image coordinates ignore instance poses.
  Posed Boxes3D therefore bypass the uniform-voxel optimization. Count rendered
  copies and asset nodes against point/triangle budgets even when their source
  bytes are shared. Preserve each part's owning `rate_class`, including solids
  sent as mesh fallbacks. `rates.transforms` defaults to 30 Hz, accepts integer
  rates through 30, and obeys the negotiated minimum. A client without negotiated
  instance poses receives a named unsupported card for posed geometry, rather
  than a silently incorrect identity placement; cleared poses restore compatible
  legacy geometry.
- `capsule_dimensions` separately negotiates INST minor-1 flag 2: primitive 2,
  flags 2, two zero bytes, count, then 48-byte records containing legacy TRS/RGBA
  plus `f32 length_ratio`. Radius remains independent from segment length. Match
  the pinned viewer's cleaned dimensions and nearest-1/16 normalized length;
  zero radius remains finite zero-area geometry. Clients without the extension
  receive the exact mesh fallback. Flag 1 retains the existing screen-space
  arrow layout; reject unsupported flag combinations.
- Images keep the IMG binary layout. One primary raster and up to two additional
  compatible archetypes compose atomically using `params.image_layers` and
  declared IMG resources. Every layer retains its source kind, pixel affine,
  dimensions, opacity, draw order, filter and sample facts. `overlay_layers`
  retain their own source IDs, native coordinates and inherited annotations.
  Bound overlays across visible sources to 60,000 generated vertices, 20,000
  primitives and 200 labels; allocate complete-source presence before extraction.
  Segmentation retains nearest class sampling. Filters 1–3 implement nearest,
  linear and bicubic display. A raster clear must leave surviving child overlays
  visible: `image_overlay_panel` has no IMG blobs, `overlay_only:true`, an explicit
  canvas resolution/affine and source-derived viewport bounds. It must never
  invent replacement sensor pixels. Hidden overlay sources stop drawing, and
  hidden image views suppress extraction of their associated families.

### 5.6 Multiple clients
- **Cursors** are per client unless the clients are linked. **Blobs** are shared, and the fixed rate grid means linked clients with the same caps reuse them.
- **Write-back** is last-command-wins; the server does not arbitrate.

---

## 6. Headset (`RerunXRClient` + `RerunXRUnityClient`)

### 6.1 Layout
```
clients/unity/
  Packages/
    com.rerunxr.client/        # RerunXRClient: C# assembly, asmdef noEngineReferences = true
  Assets/RerunXRUnityClient/   # composition root, presenters, shaders, panels
  Assets/Plugins/Android/
    rerunxr-video.aar          # Kotlin MediaCodec plugin (6.7)
    libturbojpeg.so            # JPEG decode off the main thread
  Assets/Fonts/                # Inter, JetBrains Mono, Noto Sans CJK fallback (TextMeshPro SDF assets),
                               # Noto Color Emoji (TextMeshPro sprite asset)
  Assets/Icons/                # re_ui SVG icons, imported as vector sprites
```

**Project settings:**
- Unity 6000.3 LTS; Android, IL2CPP, ARM64; Vulkan only; linear colour space.
- URP with: Single Pass Instanced (multiview on Android); MSAA 4×; HDR off; no post-processing; opaque texture off; depth texture requested only while a volume is visible (6.4).
- PICO Unity SDK for PICO OS 6 with the OpenXR loader; hand tracking; video seethrough.
- Every PICO Project Validation rule passes, including "Optimize Buffer Discards".
- No PICO Fixed Foveated Rendering component (Project Validation flags it with URP). Foveation goes through `XRDisplaySubsystem.foveatedRenderingLevel` when `SystemInfo.foveatedRenderingCaps` reports support (S2).
- Packages: `com.unity.xr.hands`, `com.unity.xr.interaction.toolkit` 3.x, `com.unity.burst`, `com.unity.collections`, TextMeshPro, Vector Graphics; zstd through `ZstdSharp`.

### 6.2 `RerunXRClient` (pure C#)
- **`RerunXRSession`:**
  - Phases `disconnected → connecting → awaiting_hello → ready → failed`, with hello timeout and reconnect delay. It is `Tick()`-driven.
  - It stores only facts received from the server: `hello`, `recordings`, `recording`, `blueprint`, the last `time`, the last `scene`, and the latest per-view panel facts (`states`, `bars`, `graph`, `table`, `geo`, `textlog`).
  - It works as a reducer: each input returns new facts plus effects (sends). The composition root executes those effects and handles presentation and teardown.
- **`SceneState`** derives renderer diffs (add / update / remove per `entity_idx`) from consecutive `scene` snapshots. It never touches Unity objects.
- **`BlobCache`:**
  - compressed blob payloads in an LRU sized by bytes (default 1.5 GB), plus an on-disk cache for immutable Asset3D-derived meshes/material resources and volumes;
  - issues `blob_request` for ids referenced by `scene` and missing;
  - issues `blob_request` for `scene.prefetch` ids in order while within its prefetch allowance.
- **`TimelineView`** derives the playhead from the last `time` fact and the clock offset in `time_sync`. Scrub input sends `time_request` at ≤ 30 Hz.
- **`PanelLayout`** maps the container tree to slots on a panel arc and persists user moves per `application_id`:
  - Horizontal → side by side;
  - Vertical → stacked;
  - Tabs → one panel with tabs;
  - Grid → grid.
- **`BudgetGovernor`:**
  - turns GPU and CPU frame-time samples into `max_visible_points`;
  - under sustained load, halves rate caps (never below `min_rates`) and density caps, largest classes first, and sends `budget_request`;
  - restores them step by step when headroom returns.
- **`CoordinateConversion`** is one tested function per `ViewCoordinates` → Unity frame (left-handed, Y up), used for positions, rotations and frustums. It is applied as one matrix on `SceneVolume`, never per point.
- **Ports:** `ITransport`, `IClock`, `IDiscovery`.
- **Tests:** `dotnet test` (NUnit) against golden protocol dumps, with no Unity install needed.

### 6.3 `RerunXRUnityClient`
```
RerunXRUnityClient.cs  composition root: builds RerunXRSession, routes facts to presenters
connect/               ConnectWizard: mDNS list, PIN, QR, manual IP
workspace/             WorkspaceRoot, SceneVolume, panel anchors
presentation/          RerunTheme, MotionSystem, WorkspacePresenter (appear/disappear),
                       WristToggleController, PalmGestureGate, PanelChrome, MapBase, StatusChip,
                       ReductionBadge
render/                GpuResidency, PointRenderer + PointLodPass (compute), DepthCloudRenderer,
                       LineRenderer, InstanceRenderer, MeshPresenter, SplatRenderer + SplatSortPass,
                       VolumeRenderer, LabelPresenter, FrustumPresenter, GizmoPresenter, PickPass,
                       RerunXRRendererFeature (URP)
apply/                 SceneApplySystem: per-frame upload and apply budget
panels/                TimeSeriesPanel, ImagePanel, VideoPanel, TextLogPanel, TextDocumentPanel,
                       TensorPanel, StateTimelinePanel, BarChartPanel, GraphPanel, TablePanel,
                       MapPanel, AudioPanel, EntityTreePanel, SelectionPanel, UnsupportedPanel
timeline/              TimelineBar (Rerun time-panel styling, density graph)
interaction/           WorkspaceManipulator, Picker, TeleopPad
platform/              ClientWebSocket transport, Android NSD discovery, clock, video plugin bridge,
                       audio output, FrameTimingManager sampler
```

**Threads:**
- **Network thread:** `ClientWebSocket` receive loop. It parses frame headers and pushes JSON facts and blob payloads into lock-free queues.
- **Worker jobs:**
  - zstd decompression into pooled `NativeArray`s;
  - JPEG decode (libjpeg-turbo);
  - mesh vertex conversion (Burst);
  - `Physics.BakeMesh` for pickable meshes.
- **Main thread, per frame:**
  1. Drain fact queue → `RerunXRSession` → `SceneState` diffs.
  2. `SceneApplySystem` applies diffs within a byte budget per frame: GPU uploads through `LockBufferForWrite`, texture and 3D-texture uploads, `ApplyAndDisposeWritableMeshData`. The default is 6 MB, lowered to 2 MB while a grab is active. Work over budget carries over to the next frame, oldest first. A large volume uploads slice-range by slice-range across frames.
  3. `Application.onBeforeRender`: `MotionSystem` evaluates springs against the latest hand and head poses and writes `WorkspaceRoot`. GPU draws read the root matrix from a constant, so moving the workspace touches no buffer.
- **Render thread:**
  1. `RerunXRRendererFeature` injects `PointLodPass` and `SplatSortPass` (compute) before opaques, using both eyes' view-projection matrices from the XR pass.
  2. URP renders the opaque draws.
  3. URP renders splats, then volumes, in the transparent queue.

### 6.4 Render pipeline
- **Opaque pass:** points, depth clouds, lines, instances, meshes and voxel bricks. All write depth and use no blending. Smooth edges, fades and `opacity` < 1 come from alpha-to-coverage under MSAA 4×, so draw order never matters and there is no sorting.
- **Transparent pass:**
  - Gaussian splats: depth-tested against the opaque depth buffer, sorted, premultiplied alpha.
  - Volumes: ray marched, ending at the opaque depth.
  - Splat and volume objects are ordered by distance per object; where a splat cloud and a volume interpenetrate, the nearer object composites over the farther one.
- **Depth texture:** requested from URP (`ConfigureInput(Depth)`) only while a volume is visible, because the copy costs a resolve on a tile-based GPU.
- **Shaders:** hand-written HLSL for URP using Unity's stereo macros. Multiview runs both eyes in one draw; S3 verifies indirect draws in both eyes.
- **Background:**
  - With passthrough, the camera clears to alpha 0 so the room shows through.
  - Without passthrough (1.2), the camera clears to Rerun's 3D view background.
- **Resolution and foveation:**
  - Eye-buffer resolution stays at the runtime's recommended size.
  - Foveation level is set from `BudgetGovernor` only when S2 shows the device supports it.

### 6.5 Point renderer

**GPU residency (`GpuResidency`):**
- **Point arena:** one large `GraphicsBuffer` (raw, `LockBufferForWrite`) split into fixed 16 384-point slots, holding `PNTS` records exactly as they arrive.
- **Colour arena:** a parallel slot buffer for per-point RGBA.
- **Tile table:** a structured buffer of tile descriptors: AABB, quantization scale, point count, flags, uniform colour and radius, entity index, slot index, pose index.
- **Live ring:** a separate region of N slots (default 32) for entities that update at ≥ 2 Hz (live scans), reused round-robin.
  - With a visible time range, each sampled scan in the window keeps its slot until it leaves the window.
  - This is what makes temporal accumulation, such as the last *k* scans, free on the CPU.
- **Eviction:** LRU under `max_gpu_bytes`. An evicted tile is rebuilt from `BlobCache`, or requested again, when it is referenced.

**Upload:** `LockBufferForWrite` on the slot range, then a linear `memcpy` of the decompressed payload. There is no CPU-side decoding of points: dequantization happens in the vertex shader.

**`PointLodPass` (compute, once per frame, one thread per tile × instance pose):**
1. Cull the tile's AABB, under its pose, against the union of both eye frusta, and drop hidden entities.
2. Compute the tile's projected area in pixels and the desired point count `k = min(n, area / target_px_per_point)`. The default target is 2 px² per point, which keeps far tiles from drawing sub-pixel points that cost binning without adding detail.
3. Scale `k` by a global factor that holds the frame's total under `max_visible_points`. The factor comes from the previous frame's total in a GPU buffer, with no CPU readback, and changes smoothly to avoid visible popping.
4. Write one `IndirectDrawIndexedArgs` per tile and pose: 6 indices × `k` instances.

Because points inside a tile are shuffled, drawing the first `k` gives a uniform subsample, and changing `k` adds or removes points evenly across the tile.

**Draw:** one `Graphics.RenderPrimitivesIndexedIndirect` call over all tile commands, with a shared quad index buffer. The vertex shader:
1. finds the tile and pose with `GetCommandID`;
2. reads and dequantizes the point;
3. applies the pose, `SceneVolume` and `WorkspaceRoot`;
4. expands a camera-facing quad: world radius, or a pixel radius for screen-space points (DimOS negative radii).

The fragment shader shades the point like Rerun's point renderer, as a sphere impostor with a normal from the quad UV. Coverage at the disc edge goes to alpha-to-coverage.

**Selection and hover:** the tile table carries a per-entity highlight index, drawn as a Blue.500 rim in the same pass.

### 6.6 Other geometry
- **Depth clouds (`DPTH`, `DepthCloudRenderer`):**
  - Each depth image is an R16 texture.
  - One `RenderPrimitivesIndexedIndirect` draw per image uses one quad instance per pixel (76 800 at the default cap).
  - The vertex shader reads the texel, collapses invalid pixels to a degenerate quad, and back-projects with the pinhole intrinsics scaled to the delivered resolution.
  - Radius comes from `point_fill_ratio` × the pixel footprint at that depth; colour from `colormap` over `depth_range`, as in Rerun.
  - Under a visible time range, each sampled image keeps its own texture, drawn together.
  - Depth clouds count toward `max_visible_points`. `BudgetGovernor` lowers the `depth` rate and `max_depth_px` before the point budget.
- **Meshes (`MESH`):**
  - Burst jobs convert to Unity vertex layouts in `Mesh.MeshData`, using 32-bit indices above 65 535 vertices.
  - Meshes are applied on the main thread within the `SceneApplySystem` budget.
  - Albedo textures come from `IMG `.
  - Pickable meshes get a `MeshCollider` from `Physics.BakeMesh` in a job.
  - Voxel bricks are meshes; an update replaces only the changed bricks.
  - With `POSE`, the mesh is drawn with `Graphics.RenderMeshIndirect` once per pose from a pose buffer.
- **Grid maps:** a textured quad from `IMG ` with `cell_size`, pose and `opacity`; `draw_order` becomes a small depth offset so stacked maps do not flicker.
- **Lines (`LINE`):** uploaded as-is into a line arena. The vertex shader expands each segment into a camera-facing quad with round caps from alpha-to-coverage, in world or screen-space width (Rerun's line renderer semantics). One indirect draw. Keypoint skeletons and tessellated ellipses use the same path.
- **Instances (`INST`):** one instanced draw per primitive type from a structured buffer of 44-byte records, using low-poly primitive meshes with smooth normals. Wireframe boxes use the line path.
- **Gaussian splats (`SPLT`, `SplatRenderer`):**
  - Splats are stored in a splat arena like the point arena.
  - `SplatSortPass` computes view depth from the centre-eye pose and sorts each visible splat entity with a GPU radix sort every frame.
  - Each splat is drawn as a screen-space ellipse from its projected 3D covariance, as in the 3DGS rasterizer, with premultiplied alpha blending.
  - SH evaluation runs in the vertex shader when degree > 0.
  - `ninjamode/Unity-VR-Gaussian-Splatting` is the reference implementation for sort and projection on this stack (open decision 8).
- **Volumes (`VOLM`, `VolumeRenderer`):**
  - Uploaded incrementally through bounded compute staging into an R16-float 3D render texture where typed random-write sampling is supported, otherwise an explicitly charged R32-float texture. Legacy normalized R16 uses R32 storage to preserve its precision. No full-texture `Apply` per upload chunk.
  - A box proxy runs a front-to-back ray march with Rerun's transfer: the value is normalized over `value_range`, raised to `gamma`, mapped through `colormap` and integrated with `optical_density`.
  - The march uses early exit, a fixed maximum of 128 steps, and termination at the scene depth from the depth texture, so points and meshes inside the volume occlude correctly.
  - During a grab, the step count halves.
  - A 4D volume (a `Volume3D` series) changes texture at the `volumes` rate; the next sample is uploaded in the background while the current one is shown.
- **Labels (`LabelPresenter`):** TextMeshPro labels billboarded at their anchors, for the `max_labels` instances nearest to the user, in Rerun's label style (`text_default` on a Gray.150 chip).
- **Transforms and gizmos:** axis gizmos in Rerun's axis colours (`#ff6981` / `#00b266` / `#7a95ff`), frustums in Gray.600 lines.
- **Images on frustums:** a textured quad on the image plane.

### 6.7 Images, video and audio
- **Images (`IMG `):**
  - Decoded off the main thread with libjpeg-turbo, or PNG through `ImageConversion` on a worker-side copy.
  - Uploaded with `Texture2D.SetPixelData` + `Apply(false)` within the `SceneApplySystem` budget.
  - Textures are reused per panel when the size is unchanged.
- **Video (`VSMP`):** `rerunxr-video.aar` wraps `MediaCodec` with the hardware decoder for each codec in `hello_request.decoders`.
  - **Decode:** the decoder writes into an `ImageReader` in `YUV_420_888`. The plugin copies the Y plane and interleaved UV plane into two pooled direct `ByteBuffer`s, which the Unity side uploads into an R8 and an RG8 texture.
  - **Display:** a shader converts YUV to RGB with the matrix from the decoder's output format (BT.601 / BT.709, full or limited range).
  - **Cost:** about 1.4 MB per 720p frame.
  - **Seeking:** decode from the preceding keyframe in source decode order. Select the last source presentation timestamp at or before the cursor; never show a future frame on a paused seek. Preserve original native PTS ticks, including B-frame reordering. Hold bounded future output during forward playback and flush EOF for delayed final frames.
  - **Zero-copy import:** when S4 measures the copy cost above budget, the plugin imports the decoder's `AHardwareBuffer` as a `VkImage` with a `VkSamplerYcbcrConversion` and converts to an RGBA render texture in one pass. That becomes the only video path.
  - **Transcoded video** arrives as `IMG ` frames and uses the image path.
- **Audio (`PCM `):**
  - An `AudioClip` created with a PCM reader callback streams the chunks.
  - Its position follows the playhead while `mode = playing` at speed 1×, and is re-seeked when the cursor jumps.
  - At other speeds or while paused it is silent (1.2).
  - The waveform comes from `SERS`.

### 6.8 Panels and plots
- **Panels:**
  - A world-space uGUI `Canvas` per panel, with TextMeshPro SDF text and XRI's XR UI Input Module for ray and poke input.
  - Backgrounds and wells are single quads with a rounded-rectangle SDF shader (anti-aliased corners and a 1 px hairline stroke), not sliced textures.
  - Text roles and sizes come from `RerunTheme` (6.9.1).
  - Font fallback order is Inter → Noto Sans CJK → Noto Color Emoji, so text in any language and colour emoji render.
- **Time series:**
  - Drawn with the line renderer in panel space: one strip per series, plus the min/max envelope and, for `Measurements`, the ±1σ band from `SERS`.
  - Axes and labels in TextMeshPro.
  - A redraw happens only when data or the cursor changes.
- **State timeline:** one lane per entity, with segments as rounded quads in the configured colours and labels inside when they fit, plus the shared time cursor.
- **Bar chart, graph:** bars and nodes as panel-space quads, edges through the line renderer.
- **Table:** recycled rows (only visible rows exist), Rerun's 24-unit list item height; scrolling sends `table_request` for the next page.
- **Map:** tiles as panel-space quads in Web Mercator, features through the point and line renderers, the provider's attribution in the corner; pinch-drag pans and two-hand pinch zooms (`geo_view_request`).
- **Tensor:** the slice image in a data well, with one slider per non-displayed dimension.
- **Text logs, text documents and entity tree:** recycled list rows; Markdown as TextMeshPro rich text (headings, emphasis, lists, code spans).
- **Image and video panels:** a `RawImage` in a data well; 2D overlays (`Points2D`, `Boxes2D`, `LineStrips2D`, `Arrows2D`, `Ellipses2D`) through the line and point renderers in panel space.
- **Audio:** waveform in a data well with the time cursor.

### 6.9 Presentation layer

The workspace is one 3D map with panels around it. A toggle on the user's wrist shows and hides it.

**Design reference: visionOS.**
- Calm, precise, physically plausible motion.
- No bounce, no pop, no game-style effects.

**Style:** desktop Rerun's dark UI, at room scale.

#### 6.9.1 Visual language: Rerun

| Element | Rerun token | Value |
|---|---|---|
| Panel surface | `panel_bg_color` Gray.100 | `#0d0d0d`, opaque |
| Cards, title rows, tab strips | Gray.150 | `#171717` |
| Hover fill | Gray.250 | `#272626` |
| Hairline stroke | Gray.250 | `#272626`, 1 px at panel resolution |
| Data wells (plots, images, video, logs) | `extreme_bg_color` Gray.0 | `#000000`, corner radius 6 |
| Text | `text_strong` / `text_default` / `text_subdued` | `#ffffff` / `#cccccc` / `#555555` |
| Selection, toggled state, playhead, goal marker | `selection_bg_fill` Blue.500; focus Blue.400 | `#186ADD`; `#004bc2` |
| Status | Green.700, `warn_fg_color`, `error_fg_color` | `#00da7e`, `#FF7A0C`, `#AB0116`, as small dots and chips only |
| 3D colours | `axis_color_*`, `frustum_color` Gray.600; recording colours (annotation contexts, `turbo`) | `#ff6981` / `#00b266` / `#7a95ff`; unchanged from Rerun |
| Type | Inter: Body 12.5, Small 10.5, H3 16, H4 13, Eyebrow 11 at weight 475; JetBrains Mono for numbers and times | Converted to metres with one factor `RerunTheme.xrScale` (start 1.6, set in S5 by a legibility check at 1.3 m) |
| Layout | `title_bar_height` 24, `list_item_height` 24, `view_padding` 12, `panel_margin` 16 | A title row with view icon and name in Eyebrow style, then the content well |
| Corner radius | 10 / 6 / 4 | Panels / wells / chips |
| Icons | `re_ui/data/icons/*.svg` | Tinted with the text roles |

`RerunTheme` is the only place these values live. Every panel, chip and shader reads from it.

**Brand use:** Rerun's code, fonts and icons are MIT/Apache-2.0 and OFL. The Rerun name and logo in the product title need Rerun's permission (open decision 7).

#### 6.9.2 Workspace composition

| Element | Placement | Built from |
|---|---|---|
| Map (hero 3D view) | Centre, 0.9 m in front of the user. Default footprint 0.6 m. Base at eye height − 0.45 m. Yaw-aligned to the user's gaze. | `WorkspaceRoot` → `SceneVolume` with all 3D renderers |
| Map base | A thin Gray.100 disc under the map at 85 % opacity, with Rerun's 3D line grid (Gray.250, from the view's `line_grid` setting) and a hairline edge | Mesh + line renderer |
| Panels | Arc of radius 1.1 m centred on the user, left and right of the map, ordered by `PanelLayout` from the blueprint. Top edges level with the top of the map. | Panel anchors under `WorkspaceRoot` |
| Timeline bar | Thin strip under the map, 0.15 m below the map base | Its own anchor |
| Wrist toggle | Back of the non-dominant wrist | `WristAnchor` |

**Timeline bar (Rerun time panel):**
- playback icons from `re_ui`;
- timeline name and time in JetBrains Mono;
- a per-timeline density graph (Blue.800 inside the loop range, Gray.700 outside), using `timeline_density` (5.3);
- a thin white time cursor.

**Selection:** a Blue.500 rim on the selected entity in 3D (6.5) and on the linked panel row.

#### 6.9.3 Motion

All motion runs on **critically damped springs** (damping ratio 1.0): no overshoot, no bounce. Springs are interruptible and keep their velocity when retargeted, so reversing a motion halfway never jumps.

| Animated thing | Engine |
|---|---|
| Position, rotation, scale of `WorkspaceRoot`, panel anchors, `SceneVolume` | `MotionSystem`: one critically damped spring per property, evaluated in `Application.onBeforeRender`. It is the only writer of these transforms. |
| Opacity | `MotionSystem` drives one fade value per element. Opaque 3D content reads it as alpha-to-coverage; splats and volumes multiply it into alpha; panels read it as `CanvasGroup.alpha`. |

Two spring settings are defined in `RerunTheme.motion`:
- **`settle`:** 0.45 s response, for appearing and moving into place.
- **`exit`:** 0.30 s response, for leaving.

Durations are the springs' natural settle times; nothing is keyframed.

**One concept: `WorkspaceVisibility`.**
- **Stored facts:** `workspaceRequested: bool`, flipped by the wrist toggle and set to true when the first scene arrives after connect.
- **Derived:** `Hidden`, `Opening`, `Shown`, `Closing`, computed by `DeriveWorkspaceVisibility(requested, motionAtRest)`.
- **Owner:** `WorkspacePresenter` sets spring targets; `MotionSystem` moves things. Nothing else changes visibility.

**Appear** (first scene after connect, or wrist toggle to "show"):
1. `WorkspaceRoot` is placed 0.9 m ahead of the head pose, yaw only, before anything is visible. The user's last scale is kept.
2. **Map:** fades in from 0 to 1 while scaling from 0.97 to 1 and settling 3 cm from below into place (`settle`). The base disc arrives with it. Point and line fades use alpha-to-coverage, so a fading dense cloud costs the same as an opaque one.
3. **Panels:** each fades in while moving 4 cm forward from slightly behind its final slot and scaling 0.96 → 1 (`settle`). The start is staggered by 30 ms, centre outward. They don't fly from the map.
4. **Timeline bar:** fades in last, starting 60 ms after the last panel.

The whole appearance settles in about 0.6 s.

**Disappear** (wrist toggle to "hide"): everything fades out while scaling to 0.98 and receding 2 cm (`exit`), panels and timeline together, the map 60 ms later.

When the motion is at rest and hidden:
- renderers and canvases are disabled, not destroyed;
- `subscribe_request` marks every view hidden, so the server stops sending data;
- `SceneState`, `BlobCache` and `GpuResidency` are kept, so the next appear is instant.

**Sampled data in motion:** entities shown below their source rate switch to the next sample in place, without cross-fading, as the desktop viewer does at a cursor step.

**While waiting for data:** the base disc appears alone with a slow, low-contrast shimmer along its edge (Rerun's loading indicator in spirit, no spinner). A failure shows as a small status chip on the base in the error colour.

**Reduced motion** (setting): fades only, 0.2 s.

#### 6.9.4 Wrist toggle

- **Appearance:** a 26 mm round button on the back of the non-dominant wrist (default left; a setting switches it). It has a Gray.150 fill, a hairline stroke and a Rerun viewport icon.
  - **Shown state:** the icon in Blue.500.
  - **Hidden state:** the icon in `text_default`.
- **Tracking:** `WristAnchor` follows the wrist joint from `XRHandSubsystem`, through a 1-euro filter, so it holds steady without lagging.
- **When it shows:** only while the palm faces the user. `PalmGestureGate`, ported to C# from `spectacles-dimensional-os` `WristMenuController.ts` (pitch thresholds; 0.28 s open and 0.08 s close debounce), decides. The button fades in with a 0.98 → 1 scale (`settle`) and fades out (`exit`).
- **Press:** poke with the other index fingertip (`XRPokeInteractor`) or a hand-ray pinch.
  - Feedback: the fill rises to Gray.250 on hover, the button depresses 1 mm on contact, and the icon colour cross-fades on release.
  - A press only flips `workspaceRequested`.
- **Controllers:** when hand tracking is lost or controllers are in use, the toggle attaches to the left controller. This is a documented replacement.
- **S5** checks the gesture against PICO OS 6 system hand gestures. If they conflict, the trigger moves to the inside of the wrist.

#### 6.9.5 Grab, move, scale, rotate

Goal: the workspace feels like a physical object held in the hand. It follows 1:1, never lags visibly, never jitters, and comes to rest exactly where it is released.

| Aspect | Behaviour |
|---|---|
| Grab targets | The map volume, the map base disc, and each panel's title row (panels move along the arc). Hover brightens the base edge slightly; an active grab tints it Blue.500 at low alpha. |
| Input | `WorkspaceManipulator` reads pinch state and joint poses from `XRHandSubsystem` (direct pinch inside the map bounds, hand-ray pinch at a distance). Raw hand poses go through a 1-euro filter. |
| Following | At grab start, the offset between the pinch point and `WorkspaceRoot` is locked. In `Application.onBeforeRender` the target pose is hand pose × offset, using the pose sampled for this frame. `MotionSystem` follows it with a very short critically damped spring (≈ 60 ms response), which removes tracking jitter without perceptible lag. |
| Orientation | Upright (yaw only); the map never tilts. While moving, panels turn smoothly to keep facing the user (`settle`), as visionOS windows do. |
| Scale | Two hands: scale about the midpoint between the hands, by the ratio of hand distances. Range 0.2× to 1:1 room scale. Past a limit, a soft resistance curve applies (`tanh`), and the scale settles back inside the range on release. |
| Rotate | Two-hand twist about the vertical axis through the map centre |
| Release | No throw and no inertia: the workspace settles where it was let go (precise placement). Panels keep their arc positions relative to the map. |
| Frame-time protection | During a manipulation only `WorkspaceRoot`'s transform changes; GPU draws read it as a constant, so no buffer is rewritten. `SceneApplySystem` lowers its per-frame upload budget and `VolumeRenderer` halves its steps while a grab is active, so data updates never cause a dropped frame mid-gesture. |
| Persistence | Map scale and panel offsets persist per `application_id`. Position does not, because every appear places the workspace in front of the user. |

**Also on the map:**
- **Camera views:** a frustum in 3D linked to its image or video panel, plus "look through camera".
- **Picking:** a tap (not a grab: pinch released within 200 ms and moved less than 1 cm) casts a ray in the view frame.
  - **Meshes and voxel bricks:** `Physics.Raycast` against baked colliders.
  - **Points, depth clouds and lines:** `PickPass`, a compute pass over the tiles and depth images the ray's AABB touches. It finds the nearest point within its radius and reads the result back with `AsyncGPUReadback`, one or two frames later.
  - The client sends `select_request`, and with write-back available also `writeback_request{kind:"click"}`.
  - The goal marker is a Blue.500 ring on the floor of the map. It stays until the `writeback` result arrives and the robot pose reaches it.
- **Teleop pad:** shown only when `capabilities.writeback.kinds` contains `twist`. It is a hand-relative joystick that sends `stop` on release, on panel close, on workspace hide and when hand tracking is lost.

#### 6.9.6 Reduction badges

- **What a badge shows:** a small JetBrains Mono chip in `text_subdued`, for any entity whose `rate` or `density` is reduced.
  - Panels show it in the title row: "5 Hz · 30 Hz source", "320×240 · 640×480 source", "transcoded · 5 Hz".
  - 3D entities show it in the entity tree and the selection panel.
- **What selecting it does:** the selection panel shows the class cap, the delivered and source values, and a stepper that sends `rate_request` for that entity.
- **Load-driven reductions:** when `BudgetGovernor` lowered a cap under load, the chip shows `warn_fg_color` until the cap is restored.

### 6.10 Connect flow
1. The start view lists servers found over mDNS and recent hosts.
2. Alternatively: PIN, QR scan, or manual IP.
3. On `hello`, the UI is gated by capabilities.
4. A recording picker appears when there are several recordings. The open sequence (6.9.3) runs as soon as the first `scene` arrives.

---

## 7. Performance and feasibility

**Verdict: feasible for every data type Rerun 0.39 can display.** Performance follows from three decisions:
- **GPU-driven rendering** keeps per-frame CPU cost flat.
- **The rate grid** caps how often heavy entities change.
- **Density caps** bound how big each change is.

Heavy temporal streams (RGB-D, 4D volumes, 4D splats, live scans) are always present at a reduced rate rather than absent. The remaining measured limits are:
- GPU vertex and binning throughput for points and depth clouds (S3);
- sort and blend cost for splats, and ray-march fill for volumes (S6);
- Wi-Fi for live data, which the caps bound.

### 7.1 Where the cost goes

| Part | Expected cost | Confidence | Why |
|---|---|---|---|
| `RerunXRServer` | A few % of one host core for DimOS-scale data; spatial tiling of a 10M-point map takes seconds, once; transcoding one 1080p stream to 5 Hz JPEG uses part of one core | High | Ingest and cached latest-at queries are what the Rerun viewer itself does |
| Network | 2–8 MB/s steady for DimOS (scan + JPEG camera + transforms); one-off map transfer of 5–10 MB per million points | High | Wi-Fi 6 has headroom; capped by `max_bitrate_mbps` |
| CPU per frame for 3D data | Constant: descriptor updates for changed tiles, two compute dispatches, one indirect draw per renderer | High | No per-point CPU work after upload |
| Point upload | One `memcpy` per tile into GPU memory (`LockBufferForWrite`); a 1M-point map (12 MB) spreads over 2–3 frames at the 6 MB budget | High | Unity writes directly to GPU memory where the platform allows |
| Point drawing | 4 vertices, 2 triangles per drawn point, both eyes in one multiview draw; small fragments | Medium | Vertex and binning bound on a tile-based GPU. S3 measures 1M / 2M / 4M drawn points. |
| Depth clouds | At 320 × 240 and 5 Hz: 77k points per stream, 150 KB upload per update | High | A texture upload and one draw; the cost is drawn points, which share the point budget |
| Live scans | 100k points × 10 Hz = 12 MB/s upload into the live ring | High (GPU) / Medium (Wi-Fi) | Upload is trivial; network carries ~5–7 MB/s after zstd |
| Temporal accumulation (visible time ranges) | Each sampled scan or depth image in the window stays resident; adding one sample uploads one sample | High | No re-upload of history; the grid bounds the window's sample count |
| Meshes, costmap, voxel bricks | Burst conversion off the main thread; only changed bricks re-mesh and re-upload at ≤ 2 Hz | High | |
| Gaussian splats | Per frame: one radix sort of up to 1M keys, then 1M blended ellipses | Medium | Spark's Quest 3 guidance is ≤ 1M splats; MSAA adds overhead to the blended pass. S6 measures and sets the default `max_splats`. |
| Volumes | Ray marching is fill-bound: up to 128 steps across the volume's screen footprint; depth-texture copy while visible | Medium | Step count halves during motion; S6 measures a 256³ volume at 1 m |
| 4D volumes | One 33 MB `r16` 256³ upload per sample at ≤ 2 Hz, spread over frames by slice range | Medium-high | Within the per-frame upload budget at 2 Hz |
| Panels (6–8) and plots | Opaque quads and SDF text; plots are GPU lines | High | Well under 1 ms of GPU time |
| Video (≤ 2 × 720p H.264/H.265) | Hardware decode; ~85 MB/s plane copies for two 30 fps streams | Medium-high | S4 measures; zero-copy import is the defined path if over budget (6.7) |
| Audio | 48 kHz stereo PCM: 192 KB/s | High | |
| Appear / disappear fades | Alpha-to-coverage: same cost as opaque | High-medium | S3 measures alpha-to-coverage against plain opaque quads |
| Workspace motion and grabbing | One matrix per frame | High | No buffer rewrites during motion |

### 7.2 What users should expect

| Content | Expected experience |
|---|---|
| Stock Rerun recordings and samples (meshes, images, plots, point clouds up to several million points) | Smooth at display refresh with all data resident. Up close, every point draws; at a distance, the GPU draws a uniform subset. |
| DimOS Go2, live or replay (voxel map, lidar scans, JPEG camera, odom and cmd_vel plots, costmap) | Smooth at display refresh; scans at 10 Hz, camera at 10 Hz, transforms at 30 Hz |
| RGB-D recordings (e.g. 30 Hz 640 × 480 depth + colour) | Depth cloud in 3D at 5 Hz and 320 × 240; colour panel at 10 Hz; both badged |
| CT/MRI (`Volume3D`, or `Tensor` in a tensor view) | Ray-marched volume at up to 256³ with Rerun's transfer function; tensor slices at full resolution up to `max_image_px`; 4D sequences step at 2 Hz |
| Gaussian splat scenes | Up to 1M splats at SH degree 0; larger scenes reduced and badged; 4D splats at 5 Hz |
| ROS 2 bags (MCAP) | Everything Rerun converts, plus `LaserScan` and `Marker`/`MarkerArray`; unconverted channels as cards |
| Scrubbing and playback of heavy temporal recordings | Cached samples switch within one frame; prefetch keeps playback ahead and covers ±1 s around a paused cursor |
| Very dense captures (tens of millions of points) and recordings larger than RAM | The server reduces to the resident budget and the UI badges it; `.rrd` files with a manifest page in on demand |
| Grabbing, scaling, appear/disappear | No dropped frames |

### 7.3 Targets (measured on Space Pro)

| Metric | Target |
|---|---|
| Frame rate with the DimOS Go2 recording | Display refresh rate held; no frame over 2× budget while scrubbing, grabbing or during appear/disappear |
| Drawn points per frame (points + depth clouds), static map | ≥ 2M at display refresh; S3 sets the default `max_visible_points` from measurement |
| Resident points | 8M (`max_points`) |
| Live scan | ≥ 100k points at 10 Hz without dropped frames |
| RGB-D | 2 depth streams at 5 Hz, 320 × 240, without dropped frames |
| Gaussian splats | ≥ 500k at display refresh; S6 sets the default `max_splats` (up to 1M) |
| Volume | 256³ at 1 m viewing distance at display refresh |
| Streaming in a 1M-point map | No frame over budget while it arrives |
| Scrub: pinch-drag → all views updated | ≤ 150 ms; one frame when cached |
| Live: log call → headset | ≤ 300 ms p95 |
| Grab latency: hand motion → workspace motion | Pose from the current frame (`onBeforeRender`) plus the 60 ms smoothing response |
| View synchronisation | All views within one rendered frame of the cursor |

### 7.4 Bandwidth and memory

| Payload | Source | Delivered | On the wire / on the device |
|---|---|---|---|
| Static map, 1M points | 16 MB (f32 xyz + rgba8) | all points | 12 MB as `PNTS`, ~5–7 MB with zstd; 12 MB GPU. Sent once, then cached by blob id. |
| Resident budget, 8M points | — | — | ~96 MB GPU memory |
| LiDAR scan, 100k points at 10 Hz | 16 MB/s | 10 Hz | 12 MB/s as `PNTS`, ~5–7 MB/s with zstd |
| LiDAR scan, 300k points at 20 Hz | 96 MB/s | 100k points at 10 Hz | as above |
| RGB-D depth, 640 × 480 `u16` at 30 Hz | 18 MB/s | 320 × 240 at 5 Hz | 0.77 MB/s raw, ~0.3–0.5 MB/s with zstd |
| Colour camera, 640 × 480 at 30 Hz | as logged | 10 Hz JPEG | ~0.5 MB/s |
| MRI 512³ `f16` | 268 MB | 256³ `r16` | 33 MB once, ~10–20 MB with zstd; 33 MB GPU |
| 4D cardiac MRI, 256 × 256 × 20 × 30 phases | 78 MB | 2 Hz | 2.6 MB per phase; cached after one cycle |
| Gaussian splats, 3M with SH degree 3 | ~750 MB | 1M, SH degree 0 | 24 MB, ~12–16 MB with zstd; 24 MB GPU |
| 20 scalar series | small | every row | ≤ 2 × panel-width points per series, re-sent only when the window changes |
| Audio | file | 48 kHz PCM | 192 KB/s while playing |

Each session is capped at `max_bitrate_mbps` (default 120).

---

## 8. Testing

- **Fixtures:**
  - the user's exact `go2-ar-nyboesgade-1.rrd` as the active Go2 acceptance source (checksum, source inventory, complete feature and replay gates in §9 M2); other DimOS replay data supplements it;
  - Rerun example recordings covering images, video, depth (RGB-D), meshes, plots, segmentation, tensors, graphs, geo, state timelines and audio;
  - an MRI volume (`Volume3D`) and a 4D volume series;
  - a 3DGS `.ply` loaded as `GaussianSplats3D`;
  - a ROS 2 MCAP with `PointCloud2`, `LaserScan`, `Marker`/`MarkerArray`, TF and images;
  - a LeRobot dataset;
  - a synthetic stress `.rrd` with a footer manifest, 10M static points, a 200k-point scan at 20 Hz, two 30 Hz RGB-D streams and 4 video streams, larger than the server's memory limit;
  - one golden fixture per unstable archetype (4.10).
- **`RerunXRServer`:**
  - unit tests per archetype mapping and per density reducer;
  - `RateGrid` properties: same cursor → same rows; every entity delivered at least at `min_rates`; time-range windows sampled on the grid;
  - golden-dump tests (fixture plus a script of `time_request`s → expected messages);
  - quantization error bounds;
  - tile shuffle: every prefix is spatially uniform (statistical test);
  - `LazyStore` paging stays under the memory limit while scrubbing the stress fixture end to end;
  - the version matrix from 4.10;
  - a 24 h live soak with flat memory.
- **`RerunXRClient`:** `dotnet test` against the same golden dumps, with no device needed.
- **`RerunXRUnityClient`:**
  - Unity Test Framework edit-mode tests for presenters and `SceneApplySystem` against golden dumps;
  - play-mode smoke test in the editor with a recorded session (connect, render the fixture, scrub);
  - on-device performance scenes (1M / 2M / 4M / 8M points, live scan, two RGB-D streams, 500k / 1M splats, 256³ volume, video), logging `FrameTimingManager` CPU and GPU times to CSV;
  - PICO Metrics HUD and RenderDoc captures for regressions.
- **Conformance kit:** fixture streams plus the expected client state, reused by any other client.
- **CI:**
  - `cargo test` and clippy;
  - maturin wheels;
  - `dotnet test`;
  - Unity batch-mode Android build (IL2CPP, ARM64) with PICO Project Validation run as a build step.

---

## 9. Milestones

### M0 — Spikes
| Spike | Exit criteria |
|---|---|
| S1 Server read path | Connects to DimOS `:9877` (`dimos run unitree-go2`, 0.32 producer) and to `rerun --serve-grpc` 0.39. Ingests into `EntityDb`. Prints the latest-at `Points3D` count and the `TransformForest` pose for 3 entities at 3 times. Opens a local `.rrd`, an `.mcap` and a downloaded example recording URL. Opens a manifest `.rrd` through `LazyStore` and loads only the chunks for one entity at one time. Registers one external lens (`LaserScan`). Sends one `click` to `RerunWebSocketServer` and sees the goal published. |
| S2 Platform | An empty Unity 6000.3 Full Space OpenXR app on Space Pro with the PICO Unity SDK for PICO OS 6. Confirmed on device: URP + Vulkan + multiview; MSAA 4×; passthrough; `XRHandSubsystem` joints at the advertised rate; supported display refresh rates; `SystemInfo.foveatedRenderingCaps`; `FrameTimingManager` GPU times; `LockBufferForWrite` mapping to GPU memory. All Project Validation rules pass. |
| S3 Point renderer | Synthetic tiles at 1M / 2M / 4M / 8M resident with `PointLodPass` and one indexed indirect draw, plus two 320 × 240 depth clouds. Measures: GPU time at 1M / 2M / 4M drawn points; multi-command indirect behaviour on the PICO Vulkan driver; both eyes correct under multiview; alpha-to-coverage cost against plain opaque quads; upload throughput; LOD stability while walking around (no visible popping). Sets the defaults for `max_visible_points` and `target_px_per_point`. |
| S4 Video | H.264 Annex-B through the `MediaCodec` plugin into R8/RG8 textures with the YUV shader. Measures latency, frame pacing and CPU cost for two 720p30 streams; decides whether zero-copy import (6.7) is required. |
| S5 Presentation | A Rerun-styled panel at 1.0 / 1.3 m in a bright and a dim room sets `xrScale`. The wrist toggle shows no collision with PICO OS 6 system hand gestures. `MotionSystem` springs on a 2M-point `SceneVolume`: appear, disappear, grab and two-hand scale with no dropped frame. |
| S6 Transparent 3D | 500k and 1M splats with GPU sort and blending under MSAA 4×, and a 256³ volume ray march with depth termination, both next to a 1M-point map. Sets the default `max_splats` and the volume step count. |

### M1 — Walking skeleton
- **Server:**
  - connect and file modes, `StoreHub`, `ClientSession` cursor, transforms;
  - `RateGrid` with class caps, `rate`/`density` in `scene`, prefetch;
  - `Points3D` with spatial tiling and shuffle, `Boxes3D`;
  - handshake, `time`, `scene`, `PNTS`, `blob_request`;
  - QR code and manual connect.
- **Headset:**
  - `RerunXRSession`, `SceneState`, `BlobCache`, `TimelineView`, `BudgetGovernor`;
  - `ConnectWizard` (manual IP, QR);
  - `GpuResidency`, `PointRenderer`, `PointLodPass`, `SceneApplySystem`;
  - `RerunTheme`, `MotionSystem`, `WorkspacePresenter` with appear/disappear, wrist toggle, reduction badges;
  - map grab/scale;
  - timeline bar.
- **Demo:** a DimOS Go2 replay scrubbed in the headset, with the scan sampled at 10 Hz and badged.

### M2 — Robotics data and layout: complete Go2 replay first

**Accepted replay baseline:** the user's `go2-ar-nyboesgade-1.rrd` now replays in the
Unity client with its camera, textured costmap, complete spatial scene, recorded
plots, workspace and playback. Preserve all six whole-feature contracts below
while completing the remaining catalogue and M4–M7. Each feature runs from recorded
data through server, protocol, client, Unity rendering and verification. Protocol
readers, decoders, refactors and individual regressions are tasks inside a feature.

The **Remaining M2 feature backlog** below retains the broader acceptance contract.
Go2's status is **“Go2 replay software complete; hardware gates pending”**. Reserve
**“M2 software complete”** for the full catalogue and its Go2, RGB-D and authentic
ROS acceptance gates, including the named finite-TTL/DELETEALL recording gap.
Do not restart accepted Go2 work or treat its completion as completing all M2.

#### Recording and source contract

- Original, read-only input:
  `/Users/johannestscharn/Desktop/rerun.io/go2-ar-nyboesgade-1.rrd`.
- Working input: `$RERUN_XR_DATASETS/m2/go2-ar-nyboesgade-1.rrd`, currently on the
  external SSD. Size: **195,454,016 bytes**. SHA-256:
  `af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864`.
- Recorded store: `Recording:dimos:4f8fe84a2b9f4af4a73c449977ab3511`.
  Timelines: `log_time` and `log_tick`. The observed `log_time` extent is
  `[1792330119422336000, 1792351402732557000]` ns, about 5 h 55 min. Treat this as
  recorded time with potentially sparse intervals, not a continuous short clip
  or an assumed 30 Hz frame sequence. Inspect per-entity temporal availability. The camera
  contains 2,078 recorded frames within the first approximately 149 seconds;
  later cursors hold its last image. Exercise sustained camera delivery inside
  those recorded activity ranges and expose the ranges on the timeline.
- The current inventory contains a recording store and no blueprint store.
  Deliver the Go2 auto layout first; arbitrary recorded blueprint support is in
  the remaining backlog. Reinspect if the source checksum changes.
- Open the original recording through the pinned upstream ingest/query path.
  Do not rewrite the file into a simpler schema, move the camera to a child
  entity, delete archetypes or replace recorded streams with generated data to
  make the implementation pass. Synthetic fixtures supplement the real file.
- Preserve both the source timestamps and stable source entity IDs. Runtime
  behavior must be driven by archetypes/components and view membership; the
  paths below bind acceptance checks to this recording, not hardcoded renderer
  special cases. Presentation instances use `(view_id, entity_idx)`; compatible
  representations on one source entity retain that identity and share resources.
- All recordings, reference dumps, caches, captures, logs and builds stay on the
  external SSD. Reuse [recordings/m2.json](recordings/m2.json) for provenance.
  The separate `go2_short.db` and TUM recording are supplementary inputs and do
  not replace this Go2 acceptance source. No additional dataset acquisition is
  needed before implementing the Go2 features.

| Recorded paths | Actual data/role | Required replay behavior |
| --- | --- | --- |
| `/world/color_image` | `EncodedImage` + `Pinhole` + transform/frame association on the same entity | Camera panel, calibrated image plane and frustum, all visible together |
| `/world/global_costmap` | `Mesh3D` positions, triangle indices, UVs, texture buffer/format, parent frame | Correctly placed textured surface with source transparency and orientation |
| `/world/global_map`, `/world/lidar` | `Points3D` positions, radii, class IDs, parent frame | Global map and updating scans with inherited annotation colors and correct world/screen radii |
| `/world/path` | Colored/radius-styled `LineStrips3D`, parent frame | Recorded trajectory in the correct frame and lifetime |
| `/world/robot_body` | `Boxes3D`, colors, parent frame | Robot geometry with the recorded or pinned-default fill and pose |
| `/world/clicked_point`, `/world/goal`, `/world/way_point` | `Points3D`, parent frame | Recorded markers, respecting presence/absence and inherited transforms |
| `/world/tf/world` and its `base_link`, `camera_link`, `camera_optical` descendants | `Arrows3D` + `CoordinateFrame` | Colored frame axes/arrows, including heads, with correct named-frame transforms |
| `/tf_links/base_link`, `/tf_links/camera_link`, `/tf_links/camera_optical`, `/world/odom`, `/world/goal_request` | Transform and named-frame state | Feed Rerun transform resolution; reproduce any intended visualizers rather than inventing fallback geometry |
| `/plots/odom/x`, `/plots/odom/y` | Recorded `Scalars` | Both odometry traces over the visible time window, linked to the shared cursor |
| `/plots/cmd_vel/linear_x`, `/plots/cmd_vel/angular_z` | Recorded `Scalars` | Actual recorded command traces with separate labels/scales for unlike units |
| `/` and `/__properties` | `AnnotationContext` and `RecordingInfo` | Inherited styling, recording metadata and source provenance; these are not unsupported geometry cards |

No `VideoStream`, `AssetVideo`, depth stream, `VoxelGridMap`, `GridMap` or MCAP
source appears in the current inventory. In particular, the costmap's path does
not make it a `GridMap`, and an encoded camera image is not a video stream.
Implement the archetypes actually present before expanding to other formats.

#### Delivery rules for agents

1. **Develop and commit on `main`.** Do not create or switch to another branch or
   worktree. Preserve unrelated/uncommitted work. Push validated changes to `main`.
2. **A checkpoint is a complete user-visible feature.** It includes source queries,
   transformations, encoding, delivery, resource ownership, visible Unity output,
   controls where applicable, and acceptance on this real recording. A new FourCC,
   parser, fixture, rate cap, shader, successful build or isolated test is not a
   feature checkpoint. Small implementation commits are allowed; they are work in
   progress until the entire feature passes.
3. Implement shared infrastructure only as needed to finish the current feature.
   Keep the source/query, view-membership, encoding and session-delivery owners
   clear, but do not create a separate infrastructure milestone or stop at a
   refactor. Do not stop to ask which remaining feature to tackle next.
4. Preserve minor-0 binary layouts and their goldens. Negotiate minor-1 extensions
   with explicit optional-field flags when changing a binary layout. Negotiate
   compositional scene capabilities where older clients cannot render the extra
   representation. Build every required Rust and C# reader and Unity consumer
   within the feature that uses it. A compatible archetype alongside another must
   not make the whole entity unsupported.
5. Reuse deterministic sampling, clear handling, static precedence, diagnostics,
   budgets and resource sharing. Every visual component reports its own source
   and delivered rate/density where caps differ. Budget changes are transactional;
   insufficient budgets do not silently drop an entity or corrupt the prior scene.
6. Run focused checks while editing, then the portable suite and the relevant
   real-recording Unity check/capture at feature completion. Fix relevant regressions
   in the same feature. Run a full Unity regression sweep after changes to shared
   rendering/layout. Build Android when platform/native changes need it and at the
   final integration gate; do not rebuild an APK or repeat every unrelated replay
   scenario after each helper edit. Keep verification necessary and evidence based.
7. Keep one feature status table in [M2_CHECKLIST.md](M2_CHECKLIST.md). Update it when
   a feature completes or a material blocker is discovered. The detailed coverage
   inventory and historical progress notes are supporting evidence, not a queue of
   tiny checkpoints. Report the completed feature, acceptance evidence and next
   feature; avoid repeated protocol-only progress summaries and completion percentages.
8. Continue through all six features and the integrated acceptance gate. Missing
   recordings for later ROS/video features do not block Go2 work. Hardware-only
   verification remains explicit and separate from unfinished software.

#### G1 — Recorded camera, panel and frustum, end to end

**Result:** the actual `/world/color_image` appears in a floating panel and on its
correctly posed pinhole image plane, with the frustum visible at the same time.

- Query the live `EncodedImage` payload/media type and `Pinhole` calibration at the
  relevant sample/cursor times. Support their coexistence with transform/frame
  components on this one entity. Select data from currently present components;
  historical archetype descriptors and partial updates must not cause stale reads
  or a “Missing encoded image” error after clear/restart.
- Resolve the camera's named parent frame and calibration through pinned Rerun
  semantics, including camera coordinates, resolution and image-plane distance.
  Keep real invalid-calibration diagnostics, with valid peers still visible.
- Deliver image and frustum as compatible representations of the same entity.
  Request, retain, upload and release every referenced blob; do not lose the
  frustum when image extraction succeeds. Keep rate grids for images and transforms
  independent, and apply the source opacity/filter semantics.
- Reuse the bounded background image decoder/upload path. Panel and plane share
  one decoded texture. Implement panel/frustum focus linking: focusing the camera
  panel identifies/focuses its frustum, and the frustum's focus affordance opens or
  focuses the camera panel through the existing pointer path. This is panel linking,
  not general scene picking or robot write-back.
- **Done when:** actual recorded images render with correct orientation, colors,
  pose and corners at early/middle/late available times; source image/pose changes,
  reverse/repeated seeks and hide/reopen work; synthetic raw/encoded same-entity
  clear/restart regressions pass; Unity captures prove the panel and frustum/plane
  render together and share a texture; no camera-combination unsupported card remains.

#### G2 — Recorded textured costmap, end to end

**Result:** `/world/global_costmap` renders as the recorded textured mesh surface in
its correct position relative to the global map and robot.

- Query indexed/non-indexed geometry, source UVs, albedo texture buffer/format,
  factor, vertex colors, normals and face settings when present, plus pinned defaults
  for absent fields. Inspect the actual texture format; do not assume its buffer is
  an encoded PNG or JPEG. Convert/upload with matching color, alpha and row semantics.
- Extend the mesh/material protocol and Rust/C# validation as necessary, preserving
  legacy MESH bytes. Carry an explicit texture reference, UV/normal presence flags,
  material factor and face mode. Retain all texture dependencies in client blob and
  GPU residency; use the shared decoded-resource path rather than a floating panel
  or a separate texture per source/view instance.
- Render UVs, material colors, alpha and face winding correctly after axis conversion.
  Transparent texels must not occlude unrelated scene content. Handle source geometry
  or texture updates and clears; content IDs allow unchanged geometry/texture sharing.
- Apply the mesh rate cap and triangle/texture budgets, with visible reduction
  metadata. This costmap must stay a complete surface; reject an insufficient budget
  transactionally rather than silently displaying half its quad. General large-mesh
  simplification may remain in the expansion backlog if unused by this recording.
- **Done when:** independent source texture/UV/corner checks and actual Unity captures
  agree on orientation, transparency and placement; temporal updates/reverse seeks
  restore the correct surface; clear removes old geometry and texture references;
  memory/upload limits and shared resources hold; the textured-costmap diagnostic is gone.

#### G3 — Complete recorded Go2 spatial scene, end to end

**Result:** the camera and costmap sit in a complete, correctly styled replay of the
recorded map, lidar, robot, trajectory, frame arrows and goal/waypoint markers.

- Resolve `class_ids` through the inherited, time-correct `AnnotationContext`, with
  explicit source colors taking Rerun's precedence. Consume annotation metadata as
  styling state. Match the source's palette; do not substitute a convenient colormap.
- Implement the point and line radius semantics actually used by this recording:
  per-instance/uniform values, supported cardinalities and world versus screen space.
  Extend PNTS/LINE through negotiated layouts as needed, with legacy support. Remove
  the existing fallback-radius/ignored-class-ID behavior for these valid fields.
- Use `re_tf` for entity hierarchy and named `parent_frame`/`child_frame` links, including
  `CoordinateFrame.frame` and the `/tf_links` graph. Distinguish already transformed
  coordinates from local coordinates; convert axes exactly once. Apply cursor/sample
  rules consistently to positions, rotations, scale, normals and transformed bounds.
- Render `Arrows3D` shafts and solid heads with recorded colors/radii, and preserve the
  accompanying `CoordinateFrame`. Implement any required instancing/POSE dependency
  inside this spatial feature. Match the recorded/default robot box appearance and
  the recorded path/point markers; transform-only state remains meaningful state.
- Preserve spatial tiling, deterministic rate/density reductions and every nonempty
  entity under budgets. Render source lifetimes and clears correctly in both seek
  directions; avoid duplicate frames or geometry after partial component updates.
- **Done when:** upstream reference transforms, point colors/radii, arrow endpoints,
  box corners, marker positions and scene bounds agree at selected real times; Unity
  captures show every recorded spatial visualizer; all valid spatial fields render
  without ignored-field or mixed-archetype diagnostics; budget and residency tests pass.

#### G4 — Recorded odometry and command plots, end to end

**Result:** visible, usable plots for all four recorded scalar channels follow the
same cursor as the spatial scene and camera.

- Use range queries over each plot's visible time window, not just latest-at values
  or a scan of all rows for every frame. Resolve repeated timestamps by upstream row
  semantics and preserve exact i64 times. Handle gaps and nonfinite values explicitly.
- Reduce samples into min/max pixel buckets without losing extrema, while preserving
  gaps and endpoint behavior. Use the existing SERS framing/typed readers, extending
  the protocol only where the feature requires it. Bounds, series identity, window
  limits and allocations are validated before publishing a replacement.
- Build actual Unity plots with traces/envelopes, readable axes, names, appropriate
  scales, rate/density information where relevant, and a shared cursor marker. Show
  odom x/y together where their units agree; present linear and angular cmd_vel with
  distinct labeled scales/subplots. Use source metadata or documented DimOS units;
  do not silently put unlike units on one unlabeled axis.
- Implement plot window pan/zoom or useful window controls through the existing
  pointer path. Scrubbing, playback, seeking backward and hiding a plot update range
  queries and cancel stale work. Recycle buffers/meshes and bound sample/cache counts.
- **Never derive cmd_vel from odometry.** These four paths already contain recorded
  scalar data. No generated sine waves or renamed velocity derivatives count as evidence.
- **Done when:** plotted values, extrema, gaps and cursor markers match independent
  source queries at early/middle/late times; plot controls work; actual Go2 Unity
  captures show all four traces alongside the scene/camera; hidden panels suppress
  their extraction; reverse seeks and repeated window changes do not leak resources.

#### G5 — Usable Go2 workspace and entity controls, end to end

**Result:** opening this RRD produces one coherent workspace with a spatial view,
camera panel, odometry plot, command plots, entity browser and shared timeline.

- Implement a deterministic, labeled auto layout for the source's spatial/camera/
  scalar subtrees. Give panels useful readable sizes; initialize them without overlap
  and allow basic show/hide/focus. Reuse functional uGUI/TextMeshPro and current pointer
  input. Leave M3's visual/motion polish and general picking to their own milestones.
- Implement real view membership/origins and per-view subscriptions. A source appearing
  in multiple views keeps its source ID; each view presentation has independent state,
  while immutable blobs and decoded resources are shared. A hidden view suppresses
  extraction/delivery and redraw without clearing another view or losing retained cache.
- Add a bounded, recycled entity tree with path filtering, source provenance, visibility
  controls and clear availability/diagnostic state. Include metadata/transform nodes as
  appropriate state, not error cards. New unsupported data still gets an explicit card.
- Keep camera panel/frustum linking working in the combined layout. Pointer capture on
  controls must prevent simultaneous workspace grabs. No robot command/write-back is
  emitted by replay controls or by displaying recorded goal/click markers.
- **Done when:** the actual recording opens into the complete layout without manually
  positioning every panel; panel/tree/filter/focus controls work through Editor pointer
  input; independently hiding/reopening each view preserves peers and shared resources;
  all panels use the same timeline and appear in one readable Unity capture.

#### G6 — Complete recording playback and navigation, end to end

**Result:** the user can play, pause, change speed, seek and scrub the full supplied
recording while all visible features stay synchronized.

- Implement server-owned `playing` alongside paused replay, at up to 30 Hz ticks.
  Base temporal playback on recorded timestamps and elapsed monotonic time; preserve
  i64 precision and do not equate `log_tick` sequence values with nanoseconds. Report
  authoritative time facts and apply all class caps independently while playing.
- Provide play/pause, 0.5×/1×/2× speeds, previous/next recorded-update steps, a draggable
  timeline and timeline selection. Clamp/pause at recording bounds and define seek
  behavior during playback. Show the selected timeline and current time clearly.
- Respect the source's long/sparse time extent. Derive useful navigation markers and
  test times from actual source indices. A gap-jump control may be offered explicitly;
  1× playback must retain the recorded timing rather than silently compressing gaps.
- Coalesce rapid pointer seeks, cancel/supersede stale work and deliver the most recent
  requested cursor. Repeated/reverse seeks reproduce the same sampled content IDs and
  lifetimes. All panels, plots, poses and textures use the authoritative cursor; a
  temporary missing blob must not display data from an unrelated newer sample.
- Keep queues, uploads, cache/residency and disposal bounded across sustained playback,
  scrubbing and repeated hide/reopen. This includes the playback dependency formerly
  grouped under M4; general follow-live, reconnect, large-recording paging and broad
  prefetch orchestration remain M4 work.
- **Done when:** recorded motion, image/costmap updates, frame arrows and all plots run
  together; play/pause/speed/steps/slider/timeline changes work; exact seek/reference
  checks cover the entire time extent and sparse intervals; a representative sustained
  run shows bounded resources, cancellation and no stale/duplicate presentations.

#### Integrated Go2 replay acceptance

Build one real-recording harness, preferably `scripts/verify-go2-replay.py` plus a
Unity `Go2ReplayVerification` entry point, around these feature gates. Extend the
existing transport probe where useful; its four late-time snapshots alone do not
establish full replay or rendering acceptance.

1. Verify the source checksum and inventory. Build a reference time matrix from actual
   per-entity data indices: before first temporal data, first availability of each
   required visualizer, times with movement/command changes, camera/costmap updates,
   representative middle/late times, gaps and the last available data. Verify static
   precedence and actual clears when present; synthetic regressions cover absent
   corner cases. Absence before an entity's first row is valid, not an excuse to
   replace it with generated data or to require it at every timestamp.
2. At those times, compare server/portable-client results with independent pinned
   upstream queries: entity availability, named-frame transforms, camera calibration,
   source image samples, costmap vertices/UV/texture samples, annotation colors/radii,
   scalar values and plot envelopes. Read every delivered payload with typed readers.
3. Render the real RRD in Unity. Assert the relevant GPU uploads, shared texture/mesh
   references, compositional scene parts, plot geometry and panel state. Capture a
   complete workspace and useful close-ups at matching reference times. Compare actual
   camera/costmap image regions and spatial anchors; a successful mono screenshot
   is software evidence, not headset stereo or performance evidence.
4. Exercise play/pause, each speed, both timelines, steps, rapid/reverse/repeated seeks,
   plot window changes and independent view hide/reopen. Traverse the full recorded
   extent through an accelerated deterministic test schedule, including every occupied
   delivery-grid interval for required streams, without waiting through hours of idle
   wall time. Also run a representative recorded interval at actual 1× timing. Report
   the covered times/streams; do not silently skip untested late data or gaps.
5. Assert bounded decode/work queues, staging bytes, cache/GPU residency and per-frame
   uploads under the configured budgets. Measure source/converted data, resource counts
   and allocations before/after repeated seek/hide cycles; visible resources remain
   valid and obsolete resources eventually retire. Reuse existing ownership machinery.
6. Run the portable suite, formatting, strict Clippy and the full Unity regression sweep
   after integration. Produce one fresh signed Android ARM64 IL2CPP build with decoder/
   plugin package, ABI, shader, permission and PICO validation checks. Record the source
   hash, tested commit, configuration, reference-time coverage, captures and APK path
   together on the SSD. Finish implementation and validation before a status handoff.

**Go2 software exit:** G1–G6 and this integrated gate pass on the exact supplied RRD;
all recorded visualizers and four plot channels are implemented, with no valid
source feature left as an unsupported card or ignored-field fallback. There is no
synthetic substitution, fixture-only acceptance or dependency on obtaining a
separate ROS/RGB-D/video recording.

**Hardware gates:** physical PICO execution, stereo/multiview, passthrough, hand/
controller ergonomics, actual refresh/upload/decoder throughput, thermal behavior
and sustained device performance. A signed build does not close these gates. A
missing headset must not be used to mark unfinished software complete.

#### Remaining M2 feature backlog — after Go2 replay acceptance

Keep these requirements for subsequent full-feature delivery; they are not the
active Go2 implementation queue. Each row is implemented from authentic source
through visible Unity output and verification, using the same checkpoint rule.

| Complete feature | Required implementation and acceptance |
| --- | --- |
| Calibrated RGB-D replay | Raw/encoded depth, pinned colormaps, depth panels, supported image-space transforms and registered 3D presentation; source units, 5 Hz delivery, seeking and real RGB-D Unity demo. Existing formats/median code are inputs to this feature. |
| Voxel data replay | `VoxelGridMap` and uniform voxel `Boxes3D`, colormap/ranges, 32³ greedy-meshed bricks, changed-brick reuse, clears/removal, transforms, bounds, triangle budgets and rendered update/seek evidence. |
| GridMap replay | Actual `GridMap` raster/components, textured calibrated quads, source pose/cell size, opacity/draw order, updates and resource disposal, from a representative recording. This is distinct from the Go2 Mesh3D costmap. |
| General instanced geometry and annotations | Remaining solid primitives, `InstancePoses3D`/POSE limits and instanced draws, transformed bounds, labels, keypoint skeletons and inherited annotation styles; demonstrate every added visualizer end to end. |
| Additional image formats and image overlays | Numeric channels, YUV and Bayer conversion/display semantics from the pinned SDK; segmentation via annotations, filtering, opacity/order, and points/boxes/strips/arrows/ellipses in image coordinates. Finish each supported format/overlay through actual pixels and seeks. |
| Video replay | Finish each negotiated codec end to end, including actual source ingest, GOP/keyframe index, source PTS, seek/cancellation/frame dropping, Editor decoder, Android MediaCodec AAR with bounded/stride-aware Y/UV pools and BT.601/709 range conversion, JPEG fallback at 5 Hz, packaging and recorded-color/seek evidence. Then complete AssetVideo/FrameReference demux/container delivery. A VSMP reader or AAR build alone is not a checkpoint. |
| Rich plots and logs | Remaining SeriesLines/SeriesPoints styles, Measurements uncertainty bands, axes/cursor/window behavior, bounded/recycled text logs with severity/filter/provenance and unconverted-channel cards. |
| ROS 2 scan and marker replay | Upstream plus custom LaserScan and Marker/MarkerArray lenses, named TF, namespaces/IDs, replacement, lifetimes, DELETE/DELETEALL and local mesh resources. Accept using an authentic ROS 2 recording; generated messages only supplement lifecycle tests. |
| Recorded blueprint layouts | BlueprintReader classes/filters/origins/shares/tabs/backgrounds/settings and Horizontal/Vertical/Grid/Tabs containers, independent subscriptions/membership, camera linking and explicit later-milestone view cards, through an actual recorded layout. A Spatial2D view with several image/video sources uses one composed canvas with independent source identities; native YUV and JPEG video share image-coordinate overlays and their transforms/clipping, bounded by visible canvas copies and aligned to the completed video presentation snapshot. |

Calibrated RGB-D, video, native grids/voxels, general geometry/poses and image
formats/composition software now pass their feature gates;
see M2_CHECKLIST.md and PROGRESS.md for recording-bound evidence. The full M2 exit
requires every remaining row and authentic ROS acceptance. Continue through M4–M7
after the remaining M2 features; M3 software is accepted and its hardware gates
remain explicit. The earlier Go2-first boundary does not limit the user's current
authorization to finish the full roadmap.

XR recording selection/switch/reopen/cancel, varying line/arrow radii and solid-arrow
picking, compatible image/point/document/scalar presentation, and linked point-pass
hover/selection rims now pass their integrated software gates and fresh signed package.
The original Go2 hover/selection/rate/playback regression also passes. Preserve this
baseline and minor-0 bytes. DAE/PLY CPU import and actual Unity replay now pass their feature gate, alongside
concatenated RRD paging and the local four-version SDK file/gRPC matrix. Transform-axis presentation, round line caps/joins and native primitive styling parity now pass source, ordinary eager/paged wire, actual Unity render/pick and fresh signed Android gates; see SPATIAL_PARITY.md. Remaining software work is final distribution qualification: local macOS ARM64 native/pip/Cargo/binstall/Homebrew routes now pass the complete worker/doctor/archive/original-Go2/public-source checks; actual three-platform CI remains pending. See HOST_DISTRIBUTION.md for pinned build/installation commands and evidence. Client transport recovery now passes actual original-Go2 interruption/cancel/retry, exact source/cursor/speed/view-state restoration, full replay and signed Android package gates. Preserve its original-identity and authoritative-acceptance fences; epoch-bound plot/log/table/audio/category windows explicitly reset as documented in TRANSPORT_RECOVERY.md. Negotiated zstd transport now passes authentic Go2/RGB-D wire comparisons, complete Go2 Unity replay and fresh signed ARM64 IL2CPP packaging; preserve canonical resource identities and unchanged legacy delivery. Persistent resource caching now passes real Go2 reconnect/GPU/control
verification and fresh signed packaging. The producer matrix also passes actual Linux x86_64 CI. Each remains a whole
feature through source, protocol, client presentation and acceptance. Hardware and
authentic ROS lifetime/DELETEALL evidence stay separate. See PROGRESS.md for status.

### M3 — Presentation quality

Deliver the complete presentation layer in §6.9 on top of the accepted Go2 replay.
Develop on main and parallelize independent owners. Helpers, fonts, shaders, wire
readers and individual captures are implementation tasks, not feature checkpoints.

| Complete feature | Required implementation and acceptance |
| --- | --- |
| Rerun panel workspace | Central theme tokens; packaged Inter and JetBrains Mono fonts, pinned upstream icons and notices; rounded surfaces, title rows, data wells, metadata/reduction chips, functional tabs, hover and linked source-selection states. Camera, plots, entity browser and timeline share the system. Panel placement follows the 1.1 m arc, faces the user upright and preserves independent visibility and pooled resources. Pointer routing chooses the nearest visible panel and retains drag capture. Verify with actual Go2 panels, layout/tab controls and linked 3D selection rim. General scene picking remains M6. |
| Recorded timeline density | Extract bounded histograms from actual nonstatic source row indices for every timeline; distinct RowIds at equal timestamps remain distinct, projected copies do not double-count. Preserve exact i64 boundaries and cache by recording/timeline/generation. Negotiate `timeline_density`, validate atomically in the portable client and render one recycled graph with blue selected-range/gray outside segments and a white authoritative cursor. Retain camera activity markers and all replay controls. Verify independent source counts, empty bins, malformed ranges, source changes and actual Go2 graph geometry. |
| Physical workspace and lifecycle | Thin translucent map disc, line grid, hairline edge, hover/grab states, loading-edge shimmer and small in-world error chip. Show the base alone until the initial visible scene is uploaded. Use one motion owner per animated anchor, interruptible critical springs, panel/timeline sequencing, fades-only reduced motion and deterministic hidden/open/closed states. Implement filtered near/ray grabs, midpoint scale/upright rotation, soft scale limits, retained scale, title-row movement along the arc, wrist button/gate and controller fallback. Reduced motion is a persistent visible setting. Verify loading, errors, interrupted transitions, hide/reopen/cache retention and source reopening. |

**Integrated software acceptance:** extend the authentic Go2 Unity runner with an
M3 entry point; keep all Go2 assertions, captures and sustained playback checks.
Add presentation captures for the complete workspace, selection, reduced motion,
loading and error states, plus deterministic motion/gate and pointer/tab tests.
Verify bounded geometry, queues, caches, UI object counts and resource disposal.
Run portable tests, formatting, strict Clippy, the relevant Unity regressions and a
fresh development-signed Android ARM64 IL2CPP package with shader/plugin/font/icon
and license inclusion checks. Keep source checksum, tested commit, captures,
reports and package on the SSD. Preserve unrelated work in the shared checkout.

**Hardware exit gates remain explicit:** tune springs and legibility on PICO;
appear, disappear and all manipulations must hold actual display refresh with Go2
loaded. Review stereo/passthrough, controller and hand ergonomics, OS gesture
conflicts, thermal behavior and sustained resource use. Review captures against
the pinned desktop Rerun viewer for type/color and device motion against the
intended window behavior. Editor captures and a signed APK establish software
behavior, not hardware refresh or comfort. Report software and hardware status
separately; do not claim the full M3 exit without physical-device evidence.

### M4 — Live, temporal, scale

Continue in complete user-visible features. Source adapters, scheduling policies,
readers and caches are implementation tasks inside these deliveries. Preserve all
accepted Go2/M2/M3 regressions and negotiate changes without breaking minor0.

| Complete feature | Implementation and acceptance boundary |
| --- | --- |
| Continuous live replay | Own the continuous upstream connection and loopback SDK serve endpoint for the server lifetime. Keep source identity, recording catalogs, bounds, transport/reconnect facts and history completeness separate from activation. Explicit follow-live uses newest exact source rows; pause freezes the last delivered cursor and manual scrubbing leaves follow mode. Maintain per-session/view/class dirty queues with transactional delivery, source/clear dependencies, wall-clock caps, current transforms and static precedence. Reconnect deduplicates ChunkIds; loss of history is explicit. Protect complete video GOPs during source GC. Use one bounded point arena with disjoint live ring/static LRU, full-visible-window admission, upload/draw pins and GPU completion fences. Verify actual SDK→gRPC→WebSocket→production Unity controls, growth, clears, multiple consumers, cancellation and retained replay after disconnect. |
| Recorded temporal workspace | Honor recorded visible-time windows independently per view, with deterministic exact source samples, current-cursor transforms/annotations, clear lifetimes and stable presentation identity. Bound full history admission before encoding. Prefetch genuine neighboring source samples during playback and around paused cursors; share immutable IDs/resources with normal extraction, prioritize current required data, cancel obsolete generations and account speculative residency. Verify repeated/reverse seeks, sparse six-hour Go2 gaps, identical timestamps/RowIds, view hiding and independently styled copies. |
| Large-recording replay | Integrate pinned LazyStore into real sessions. Keep complete manifest-backed schema/entity/timeline metadata and exact full-source time indices while loading only required dependency chunks. Persist checksum/version-bound indices on SSD with bounded construction/sorting, readiness/progress and source-change detection. Query snapshots hold charged leases; cancelled work cannot publish stale data or retain pages. Count source chunks, indices, decoded caches, pending/old snapshots and encoding staging against the shared server limit; paging eviction is not history truncation. Verify real Go2 against eager results plus a footer-indexed stress recording larger than the memory limit. |
| Residency, upload and load adaptation | Admit actual unique encoded resources, including PNTS slot count, rather than deriving GPU capacity only from point count. Preserve every visible entity while lowering update rates before density; retain minimum rates and static priority. Enforce joint current/pending/retired epochs for points, meshes, instances, images, depth, volumes and video; bound queues, uploads, cancellation and disposal. BudgetGovernor uses valid measured pressure, lowers caps with a visible reason and restores toward user-requested caps after sustained headroom. Do not invent timing data when telemetry is unavailable. Test server/client rollback and pressure/recovery against actual scene requests and GPU residency. |

Measured-load feedback is integrated: real XR refresh/CPU-work/GPU timings feed a
bounded hysteretic controller; authoritative budget acknowledgements drive the
visible timeline warning and recovery respects manual caps. Authentic Go2 replay
checks inject pressure explicitly and verify the real server/client transactions,
warning rendering and rejection recovery. This does not establish device performance
or complete the remaining residency admission and stress work in the last row.

**Integrated software gate:** source/wire/managed/Unity tests, portable regressions,
formatting/strict Clippy and a fresh signed ARM64 IL2CPP package must pass. Exercise
serve mode, multiple recordings, reconnects, hidden views and resource pressure.
The synthetic stress source in §8 contains 10M static points, 200k-point scans at 20 Hz,
two RGB-D streams at 30 Hz and four video streams; it is supplemental evidence.

**Hardware exit:** a real 30-minute live Go2 session and the stress recording meet
§7.3 on Space Pro. A recorded loop, synthetic producer, Editor capture or signed
APK does not satisfy the physical live/refresh/stereo/thermal gate. Keep named
software gaps distinct from hardware-only gates and continue independent roadmap
features while hardware is unavailable.

Current whole-feature integration: bounded ordinary-RRD paging/prefetch and
recorded dataframe tables are implemented on main. The merged source passes 422 Rust
checks, strict Clippy, managed/API checks, original Go2/TUM wire comparisons,
30-second over-budget playback and actual dataframe GPU/pointer/lifecycle checks.
All recorded renderer regressions, authentic picking, portable checks and a fresh
signed ARM64 IL2CPP package pass. Hardware and named recording gates remain open. Treat
conversion publication, query headroom and optional history as one shared-budget
contract: completed extraction waits for socket commit/discard, stale hints release
their leases, and automatic ticks retry transient pressure without discarding the
current scene. Initial subscriptions use public blueprint IDs before panels query.
Preserve exact sequence-tick RGB-D pairing with zero tolerance; temporal tolerances
must never be applied to sequence ticks.
The source decode cap is explicit (`--replay-chunk-mib`, default 256, maximum
512 MiB) and stays within the separately configured shared allowance. The
authentic single-chunk cactus needs the 512 MiB / 4096 MiB profile; oversized
sources must return a visible failure to legacy peers as well as progress-aware
peers. Never silently increase either cap.
Independent retained tree-W scheduling is software accepted through source, Unity
and signed-package checks. Each direct
transform/calibration owner has an independent deterministic grid, geometry keeps
its original immutable source row, and paging loads exact selected owner/history
dependencies without adding view membership. Inspection distinguishes the captured
scene cursor from the delivered component query time. The negotiated minor-1
extension preserves binary layouts and legacy behavior. See
[retained placement acceptance](RETAINED_PLACEMENTS.md). All 463 Rust checks,
strict Clippy, managed/Python checks, eleven M2 and seven M5 renderer cases and ten
portable loopbacks pass. Network bitrate/pose adaptation now passes combined
source/wire/managed/Unity and signed Android gates. Contiguous live GC/reconnect
qualification and physical live/headset gates remain open.

### M5 — Volumes, splats and remaining views

State timelines and bar charts pass source/wire, production uGUI color/pointer,
original Zachary observations, derived degree bars, 24 seeks, hide/restore,
playback and signed ARM64 package gates. Eleven native numeric formats and
million-bin temporal density use explicitly authored supplements. Recorded
StateTimeline/BarChart selectors/replacements now pass original-Go2 and synthetic
source/wire/managed/Unity checks plus a fresh signed Android package; preserve their
scoped negotiation, original RowIds/clocks and named pinned-engine limitations in
[component mappings](COMPONENT_MAPPINGS.md). Audio passes source/wire/managed/Unity
and signed Android gates; see [Audio semantics and corpus](AUDIO.md). Geographic maps now pass
original NOAA source/wire/GPU/pointer/viewport/reverse/hide/reopen checks, 502 Rust
tests (17 ignored), strict checks, compatibility replay and a signed ARM64 package.
Map UVs honor the shared image origin; normal/rapid reopen resends original
features, and queued limits/late tile growth retain transactional delivery.
Licensed offline Natural Earth tiles are explicitly derived; public-provider
account/network execution and physical headset gates remain open. See
[implementation details](STATE_TIMELINE_BAR_CHART.md).

Whole-feature delivery status: static/4D MRI volumes are software accepted.
Tensor slices and recorded layouts are software accepted through source/wire,
production GPU checks, authentic MRI replay, mixed native/JPEG canvases, all
renderer regressions and a fresh signed ARM64 package. Gaussian splats are also
software accepted: an authentic 1,935,120-splat cactus reduced to one million
distinct originals, production GPU sorting/projection/SH/depth, transactional
controls, synthetic temporal/clear regressions and a signed package all pass.
Physical-device rendering/performance remain open. Recording paging and remaining
views are being implemented independently. Continue through every
remaining view and M6–M7; do not turn individual readers or tests into checkpoints.
Keep original-source evidence distinct from SDK-authored regression layouts and
synthetic lifecycle tests.

- **3D:** `Volume3D` ray marching (static and 4D), `GaussianSplats3D` with `SplatSortPass`.
- **Panels:**
  - tensor (slice selection, scalar mapping);
  - state timeline, bar chart;
  - graph (`GraphLayout`), dataframe table;
  - map (`GeoTileFetcher`, `geo_view_request`);
  - audio (`PCM `, waveform);
  - text documents with Markdown;
  - CJK and emoji fallback fonts.
- **Exit:** an MRI volume, a 1M-splat scene and one recording per remaining view render in the headset within the §7.3 targets.

### M6 — Interaction and write-back

Selection, bounded original-source inspection and per-entity/class rates are software accepted through authentic Go2, calibrated RGB-D and ROS line-marker replay, production GPU/lifecycle checks, all renderer regressions and a signed ARM64 package. DimOS control and desktop synchronization now pass combined source/wire, actual Unity and unmodified native Viewer verification; their fresh combined development-signed Android ARM64 IL2CPP package also passes. Physical tap latency and the Go2 navigation/synchronized-headset demonstration remain hardware gates; the complete M6 exit has not passed. See [control semantics and limits](PROTOCOL_CONTROLS.md).

- **Selection:** complete `PickPass` (points, depth clouds, lines), affine mesh/voxel-brick picking and the bounded source selection panel, including negotiated per-entity/class `rate_request{entity_idx,rate_class,hz}`. Verify actual completed presentations, visible LOD, transparent surface rejection, recorded view-origin coordinates, cancellation, hidden membership, and resource disposal end to end. Delivered tile/LOD indices are not original source instance indices; show bounded Arrow source previews unless an original mapping exists. Preserve class caps, static precedence, minimum rates and transactional rollback. Label the current transform override “Instance poses”; general retained tree-W placement scheduling remains its separate M4 dependency. Desktop/Editor functional proofs supplement authentic Go2, RGB-D and ROS replay; headset tap latency and physical write-back remain hardware gates.
- **DimOS:** finish the whole selected-point/teleop delivery feature through `DimOSAdapter`, source-bound explicit navigation calibration, validated original hit credentials, exclusive motion ownership, bounded queues, input leases and priority Stop on release/silence/loss/navigation/disconnect. Delivery acknowledgements must never imply arrival. The actual unmodified DimOS dispatcher and original Go2 source now pass the loopback wire and Unity pointer/GPU gates, including hidden late-ack suppression; no physical robot is connected.
- **Sync:** finish shared XR clock groups and the pinned native `ViewerControlAdapter` together. Preserve exact original StoreID/timeline, explicit desktop namespace mapping, authoritative mode/speed anchors, repeated/reverse seeks, source revocation and no-echo imports. Issuer commit updates refresh metadata without another navigation. Matching join/leave acknowledgements synchronously free admission; an old async completion cannot erase a newer request. Native desktop import is cursor-only; non-1x/follow-live mirroring is explicitly sampled at most10Hz. Actual combined-host/native Viewer proofs pass; physical synchronized-headset execution remains open.
- **Demo:** tap the floor in the headset and the Go2 walks there, while the desktop viewer scrubs in sync.

### M7 — Release
- **Connectivity:** mDNS, PIN pairing, token, TLS, status page with per-entity rates.
- **Distribution:** pip / cargo / Homebrew packaging, optional ffmpeg.
- **Saved workspace:** deliver persisted layouts, scale and playback preference through real title grabs, reconnect and Preferences pointer controls. Key by application and authored/semantic view identity; retain bounded checksummed slots, backup recovery, strict schema/size/count checks, nonfatal storage diagnostics, reset tombstones and credential-free HTTPS origins. Reset/restore must preserve joined group clocks, source cursor and current room position. Combined managed and actual Unity PlayerPrefs/reset/reconnect gates pass; device storage/input remain hardware gates. See [saved settings](presentation-settings.md).
- **Performance:** complete local bounded live/replay stress and archive measured source/client/queue/residency data with exact profiles, provenance and unknown samples. A local producer or injected pressure is not a physical headset/Wi-Fi/thermal measurement. The contiguous 30-minute local replay-derived Go2 live soak passes its fixed 1 GiB profile, reconnects, source-value checks and slow-reader cancellation. The separate 24-hour software soak is running; sustained device profiling remains open. See docs/LIVE_MEMORY_QUALIFICATION.md for exact scope and unknown meter samples.
- **Docs:** README, `PROTOCOL.md`, setup guide including the rate and density defaults.
- **Store:** submission assets.

---

## 10. Risks

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| The PICO OS 6 Unity SDK is immature on Space Pro, or a feature (passthrough, hand tracking, foveation) is missing | Medium | High | S2 first; the app depends only on OpenXR core plus hand tracking and passthrough; missing passthrough is reported (1.2) |
| Multi-command indirect draws are slow or emulated on the PICO Vulkan driver | Medium | Medium | S3 measures; tile commands can be merged into fewer, larger commands by packing visible ranges in `PointLodPass` |
| Drawn-point throughput below 2M per frame | Medium | Medium | `target_px_per_point` and `max_visible_points` from S3; depth-cloud rate and resolution lowered first |
| Splat sort and blend cost too high under MSAA 4× | Medium | Medium | S6; lower `max_splats`; splats keep their place under the presence rule at a reduced count |
| Volume ray march fill cost too high for large on-screen footprints | Medium | Low | S6; step count and volume resolution caps; halved steps during motion |
| Unstable Rerun archetypes change encoding between minors | High | Medium | Pinned Rerun version; golden fixture per unstable archetype (4.10) |
| External lenses not accepted by `re_lenses` | Low | Low | S1; otherwise the conversion runs as a post-import pass over decoded MCAP messages in `rerun_xr_ingest` |
| `rerun rrd migrate` does not add a manifest to older files | Medium | Low | Such files load fully under the memory limit (1.2) |
| Video plane copies cost too much CPU | Medium | Low | Zero-copy `AHardwareBuffer` import (6.7), decided in S4 |
| A 0.32 producer (DimOS) and a 0.39 server disagree on chunk content | Low | High | Protos match (§2.1); `re_sorbet` migrates chunks; S1 verifies; CI matrix |
| Rerun crate APIs change every minor | High | Medium | Rerun calls confined to `rerun_xr_ingest` and `rerun_xr_scene`; stable `rerun-xr/1` protocol |
| A late-joining server misses history the proxy already dropped | Medium | Medium | Serve mode; `history_truncated` in the UI |
| Blueprint semantics are richer than the `BlueprintReader` subset | Medium | Low | Auto layout labelled as such; `ViewerControlAdapter`; user layout overrides |
| `ViewerControlService` is unstable and loopback-only | High | Low | Capability-gated, optional |
| Map tile provider terms or rate limits | Medium | Low | Disk cache, identifying `User-Agent`, `--no-map-tiles`; Mapbox with the user's own token |
| Thermal load from sustained rendering, decode and Wi-Fi | Medium | Medium | `BudgetGovernor` lowers rates and density first; video stream cap; idle throttling while paused |
| Store review (local network, cleartext) | Low | Medium | TLS; local-network permission copy |

---

## 11. Open decisions

1. **v1 distribution:** PICO store at Space Pro launch, or enterprise sideload first? Knoxlabs lists Space Pro as an enterprise SKU (16 GB / 256 GB).
2. **Release scope:** DimOS-first, shipping with `DimOSAdapter` and DimOS setup docs, or generic Rerun-first?
3. **Multiple headsets in one session:** shared cursor and visible pointers in v1?
4. **AR overlay:** align the Rerun world to the physical robot using the Spectacles project's fiducial or VPS localization?
5. **Host-less replay:** compile the Rerun store and query crates for `aarch64-linux-android` as a Unity native plugin and open `.rrd` files on the headset?
6. **Licensing:** open-source `RerunXRServer` and `PROTOCOL.md`, keep the headset app proprietary?
7. **Rerun branding:** ask Rerun for permission to use the Rerun name and logo in the app title and store listing, or ship under a neutral name with "for Rerun" in the description?
8. **Splat renderer source:** reuse code from `ninjamode/Unity-VR-Gaussian-Splatting` (its licence decides), or write `SplatRenderer` against it as a reference only?

---

## Sources

**Repositories (read at the stated revisions)**
- [rerun-io/rerun](https://github.com/rerun-io/rerun) (`main`, 0.40.0-alpha; release 0.39.0):
  - `crates/data_flow/re_grpc_client/src/read.rs`, `crates/data_flow/re_grpc_server/src/lib.rs`
  - `crates/store/re_protos/proto/rerun/v1alpha1/{sdk_comms,viewer_control}.proto`
  - `crates/store_app/re_entity_db/src/entity_db.rs`, `crates/store_app/re_query/src/{latest_at,range}.rs`, `crates/store_app/re_dataframe`
  - `crates/store_app/re_tf/src/{lib.rs,transform_forest.rs,transform_resolution_cache/cache.rs}`
  - `crates/store/re_chunk/src/latest_at.rs`, `crates/store/re_chunk_store/src/{writes.rs,lazy_store.rs}`, `crates/store/re_chunk_index/src/chunk_provider/mod.rs`
  - `crates/store/re_log_encoding/src/rrd/{frames.rs,rrd_chunk_provider.rs}`
  - `crates/store/re_sdk_types/src/archetypes/*.rs` (all archetypes listed in 2.1), `crates/store/re_sdk_types/src/blueprint/{archetypes,views,components/map_provider.rs}`
  - `crates/store/re_arrow_json/src/{lib.rs,to_json.rs}`
  - `crates/utils/re_video/{Cargo.toml,src/gop_detection.rs,src/demux,src/decode}`, `crates/top/rerun/src/commands/{entrypoint.rs,rrd}`
  - `crates/data_flow/re_data_source/src/data_source.rs`, `crates/data_flow/re_importer/src/{lib.rs,importer_mcap,importer_urdf,importer_lerobot.rs}`
  - `crates/data_flow/re_lenses/src/semantic/{ros2msg,foxglove}`, `crates/data_flow/re_mcap/src/parsers`
  - `crates/views/` (view crates), `crates/views/re_view_graph/Cargo.toml`
  - `crates/store/re_protos/src/v1alpha1/rerun.common.v1alpha1.ext.rs`, `rerun_py/src/python_bridge.rs`
  - `crates/viewer_support/re_ui/{data/dark_theme.ron,data/color_table.ron,data/icons,src/design_tokens.rs}`
  - `ARCHITECTURE.md`, `CHANGELOG.md`, `rerun_py/pyproject.toml`
- [dimensionalOS/dimos](https://github.com/dimensionalOS/dimos):
  - `pyproject.toml`, `dimos/core/global_config.py`
  - `dimos/visualization/rerun/{bridge.py,constants.py,init.py,websocket_server.py}`, `dimos/visualization/vis_module.py`
  - `dimos/robot/all_blueprints.py`, `dimos/robot/unitree/go2/blueprints/{basic/unitree_go2_basic.py,smart/unitree_go2.py}`
  - `dimos/navigation/movement_manager/movement_manager.py`, `dimos/navigation/go2/replanning_a_star/module.py`
  - `dimos/msgs/sensor_msgs/{Image.py,PointCloud2.py}`, `dimos/msgs/nav_msgs/OccupancyGrid.py`
- [dimensionalOS/dimos-viewer](https://github.com/dimensionalOS/dimos-viewer) (Rerun 0.32.0-alpha.1 tree): `dimos/src/viewer.rs`, `dimos/src/interaction/ws.rs`, `crates/store/re_protos/proto/rerun/v1alpha1/{sdk_comms,log_msg,common}.proto`
- [V4C38/spectacles-dimensional-os (development)](https://github.com/V4C38/spectacles-dimensional-os/tree/development):
  - `README.md`, `dimos-ar/PROTOCOL.md`, `dimos-ar/dimos/ar/websocket/ip_relay.py`
  - `clients/specs/Assets/Scripts/DimOSARClient/websocket/{arModuleSession,hostPorts}.ts`
  - `clients/specs/Assets/Scripts/DimOSSpecsClient/{DimOSSpecsClient,presentation/UIPresenter,presentation/WristMenuController,sensors/PointCloudRenderer}.ts`
- [ninjamode/Unity-VR-Gaussian-Splatting](https://github.com/ninjamode/Unity-VR-Gaussian-Splatting): README

**Documentation**
- Rerun: [application model](https://www.rerun.io/docs/concepts/app-model), [archetypes](https://docs.rerun.io/dev/reference/types/archetypes/)
- PICO: [PICO OS 6 developer resources](https://developer.picoxr.com/pico-os-6/), [PICO Unity Integration SDK releases](https://github.com/Pico-Developer/PICO-Unity-Integration-SDK/releases), [PICO Unity OpenXR SDK](https://github.com/Pico-Developer/PICO-Unity-OpenXR-SDK)
- Unity: [`GraphicsBuffer.LockBufferForWrite`](https://docs.unity3d.com/ScriptReference/GraphicsBuffer.LockBufferForWrite.html), [XR foveated rendering](https://docs.unity3d.com/6000.2/Documentation/Manual/xr-foveated-rendering.html), [Vulkan](https://docs.unity3d.com/Manual/vulkan.html), [`VK_KHR_sampler_ycbcr_conversion` for `CreateExternalTexture` (discussions)](https://discussions.unity.com/t/vk_khr_sampler_ycbcr_conversion-for-texture2d-createexternaltexture/951034)
- Splats: [Spark performance guidance](https://sparkjs.dev/docs/performance/)
- Device: [Knoxlabs: PICO Space Pro](https://www.knoxlabs.com/products/pico-space-pro)

Current M7 connectivity integration preserves the accepted paging/table source:
LAN TLS, committed PIN approval, source-bound QR, discovery, local status/rates,
Android connect intents and bounded connection shutdown are implemented. The exact
integrated Rust source passes 440 tests/16 ignored and strict Clippy; original
Go2/TUM TLS production-session proofs pass. Actual Unity wizard and fresh signed ARM64 IL2CPP package acceptance pass.
The Unity Mono transport uses a per-connection pinned SslStream, bounded HTTP
upgrade and standard WebSocket framing; it never changes process-wide trust.
Wrong leaf/token/source, malformed upgrade, cancellation and owned socket disposal
are checked alongside the original-recording demos.
See `docs/CONNECTIVITY.md` and `docs/PROTOCOL_CONNECTIVITY.md`. Physical camera,
Wi-Fi/mDNS, on-device certificate callbacks and public relay reachability remain
explicit external gates; local tests do not establish them.
