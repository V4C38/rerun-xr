# M2 acceptance checklist

The accepted Go2 software target is **complete replay of the user's
`go2-ar-nyboesgade-1.rrd`**. The authoritative implementation order, detailed work and
acceptance requirements are in [the brief, §9 M2](IMPLEMENTATION_BRIEF.md#m2--robotics-data-and-layout-complete-go2-replay-first).
M3 presentation software is accepted; the user directed the full roadmap. This file
retains the complete M2 expansion inventory. Develop and commit on **main**. A checkpoint is an entire feature working from
recorded source through visible Unity output and verification. Protocol readers,
helper fixes, individual regressions and builds do not complete a feature.

## Active Go2 feature queue

G1–G6 and integrated software acceptance pass authentic-source transport, Unity
feature checks and signed Android package validation. Future delivery follows the
brief’s complete-feature boundaries; the component inventory is a dependency map.

| Feature checkpoint | Current state | Complete-feature acceptance |
| --- | --- | --- |
| G1 — Recorded camera, panel and frustum | verified: shared source camera panel/plane/frustum, GPU texture, seeks and pointer focus | Actual `/world/color_image` displayed as panel plus calibrated plane/frustum together, linking controls, updates/seeks/clears and Unity capture |
| G2 — Recorded textured costmap | verified: actual UV texture/material/pose, source/GPU pixel comparison and alpha probe | Actual textured `/world/global_costmap`, correct UVs/pose/material/alpha, updates/clears, budgets, shared residency and rendered source comparison |
| G3 — Complete Go2 spatial scene | verified: source palettes/radii, named frames, robot fill/wires, instanced frame arrows and markers | Correct map/lidar colors/radii, named TF, robot/path/frame arrows/recorded goal markers, all lifetimes, bounds and real rendered evidence |
| G4 — Recorded odom and cmd_vel plots | verified: four actual scalar channels, exact windows, extrema buckets, independent command units and visible traces | All four recorded scalar paths, range queries, extrema-preserving buckets, usable axes/window controls and synchronized cursor in Unity |
| G5 — Usable Go2 workspace and entity controls | verified: readable auto workspace, bounded browser/filter/visibility, independent views and shared resources | Complete readable auto layout, camera/odom/cmd panels, entity tree/filter/visibility, independent subscriptions and shared resources |
| G6 — Recording playback and navigation | verified: playback/speeds, actual-update steps, activity bands, 26-time sparse matrix and bounded active-camera run | Play/pause/speed/steps/timeline selection, correct sparse recorded timing, synchronized updates, cancellation and bounded sustained replay |
| Integrated Go2 acceptance (delivery exit) | verified: portable suite, authentic Unity replay and fresh signed ARM64 IL2CPP package | Exact source/reference-time matrix, real Unity workspace/captures, full-range replay checks, regression sweep and fresh signed ARM64 IL2CPP package |

**Current target status: Go2 replay software complete; hardware gates pending.**
The source already contains every required Go2 stream. Its camera has 2,078 recorded
frames within the first approximately 149 seconds of a sparse six-hour timeline;
later cursors correctly hold its last image. Active playback checks use that actual
camera interval, with source activity shown on the timeline.

Evidence stays on the SSD under `Development/Builds`: `go2/verification.json`,
`go2/recorded-replay-{1,3,5}.png`, `go2/spatial-closeup.png`,
`go2/active-camera-playback.png`, `go2-feature-transport-full-range-final.json`,
`go2-portable-final.log`, `go2-unity-replay-final.log`, `go2-unity-replay-cold.log`,
`go2/rerun-xr-replay.apk` and `go2/package-verification.json`.
The final sustained Editor run observed 166 scene revisions and 13 completed camera images
in 30 seconds, within blob, texture, decoded-staging and instance limits. This is
functional replay/resource evidence, not a headset throughput claim.

G1–G6 and the integrated software gate pass. Full M2 completion additionally
requires the feature backlog in the brief and its RGB-D/ROS demos. Physical PICO
execution, stereo, ergonomics and sustained device performance remain explicit gates.

## Calibrated RGB-D complete-feature acceptance

Software verification passes the authentic TUM RGB-D conversion, public wire and
Unity source/GPU/color checks, independent affine depth panels, all 11 scalar types
and 12 pinned colormaps, 5 Hz caps, clears, repeated/reverse seeks, hide/reopen and
bounded playback. The signed ARM64 package and dependency checks accompany the
feature. See [PROGRESS](PROGRESS.md#calibrated-rgb-d-replay-software-20-october) and
external `Builds/rgbd/delivery-manifest.json` for source hashes and evidence.
Physical stereo, decoder/upload throughput and device ergonomics remain open.
Video replay software is accepted as a complete feature: authentic four-camera
source/transport/Unity replay, eight exact-frame seeks, five decoder backends,
5 Hz fallback, bounded playback and a signed ARM64 package pass. Source provenance
and commit-bound evidence are in external `Builds/video/delivery-manifest.json`.
Physical MediaCodec performance remains open. Native grid/voxel replay is accepted
through the authentic derived-source demo and signed package. ROS source/wire/Unity
replay and packaging pass; authentic finite lifetime/DELETEALL evidence remains a
named acceptance gate. General geometry/poses and image-format/overlay software now pass source, wire,
Unity and signed-package checks. Rich recorded panels pass source/wire/managed/Unity, all renderer regressions and signed-package checks. Recorded blueprints pass source/wire/Unity, mixed native/JPEG canvas, integrated regression and signed-package checks. M4 live/scale work remains active. Do not interpret a helper, codec reader or build as a feature exit.

XR recording selection, varying line/arrow radii with solid-arrow picking,
compatible image/points/document/scalar presentation, and linked point hover/selection
now pass integrated software and signed-package checks. Original Go2 replay remains
accepted. Transform-axis presentation, round caps/joins and native primitive style parity now pass the complete source/wire/Unity/package feature gate; see [SPATIAL_PARITY.md](SPATIAL_PARITY.md). DAE/PLY, persistent resource caching, negotiated zstd and automatic client recovery also pass their complete feature gates. SDK compatibility passes eight file/gRPC cases on macOS ARM64 and Linux x86_64. Final distribution passes archived native three-platform CI and all local installation routes; the contiguous 24-hour soak remains open. Hardware and authentic ROS lifetime/DELETEALL gates are unchanged.

## Supporting requirement coverage and remaining M2 catalog

The following inventory records coverage across the original full M2 scope. Its
`verified` rows identify supporting engineering evidence, not completed feature
checkpoints. Use it to find dependencies and remaining expansion work after Go2;
do not turn each row into another delivery checkpoint.

State: **partial** means some implementation/evidence exists; **open** means required
work remains; **verified** applies only to the specific software item named.

| Requirement | Implementation | Automated evidence | Authentic recording / acceptance evidence | Hardware gate |
| --- | --- | --- | --- | --- |
| Go2 camera, odom, recorded cmd_vel, map, costmap, timeline | verified in Editor | full-range transport matrix and authentic Unity assertions/captures | all named streams replay from the supplied unchanged recording | headset demo open |
| RGB-D calibrated registration, depth delivered at 5 Hz | verified software | all 11 scalar types, independent GPU colormaps, source medians, affine panels, caps and reverse seeks | authentic TUM source/transport/Unity registration and bounded playback pass; signed ARM64 package verified | stereo/performance open |
| ROS 2 scan and marker demo | software verified; authentic lifecycle evidence partial | bounded CDR, scan/TF and marker lifecycle lenses pass | authentic real-robot scan and EgoViz marker Unity demos pass; authentic finite lifetime/DELETEALL still missing | headset demo open |
| Corpus checksums, provenance, licensing, stream inventories on SSD | partial | SQLite read-only inventory and replay export | [recordings manifest](recordings/m2.json); recording-specific Go2 redistribution license unverified | — |
| Shared extraction, membership, encoding, delivery | verified software | bounded scoped extraction; transactional retained-part/resource admission; shared clear/rate contracts | recorded layouts, mixed providers and all accepted M2 source-to-Unity features; final Go2 retained | — |
| Compatible archetypes on one entity | verified software | compositional snapshots, source IDs, per-view keys and atomic rollback | one original image/points/document/scalar entity across four views; Unity 6,942 assertions/16,726 differential-pixel checks; camera/depth and robot fill/wires retained | — |
| All M2 rate caps and density reductions | verified software | class-specific caps, point/depth/image/triangle/instance/label/video admission and transactional rejection | accepted geometry, RGB-D, image, grid and video replays; original Go2 rate controls retained | performance open |
| Deterministic grids, minimum rates, static precedence and clear lifetimes | verified software | clear-aware source sampling, static precedence, per-entity overrides and reverse queries across accepted classes | authentic Go2/RGB-D/ROS regressions plus SDK source fixtures; authentic ROS positive-TTL/DELETEALL input still missing | — |
| Minor-0 preservation / negotiated minor-1 layouts and optional flags | verified for Go2 | independent legacy/extended goldens, malformed fields, actual WS legacy fallback | UV/material, signed radii, screen-arrow and series-gap extensions negotiated | — |
| INST typed Rust/C# framing | verified | independent goldens, malformed records, bounded reader and renderer | actual Go2 frame shafts/heads rendered; Go2 frame shafts/heads and SDK affine/native primitive GPU proofs pass | device rendering open |
| POSE typed Rust/C# framing | verified software | independent affine/TRS goldens, full-u64 references and malformed admission | whole-cloud/mesh/asset poses, source clears, atomic resets and reverse seeks verified in Unity | physical rendering open |
| SERS typed Rust/C# framing | verified | envelope/band/gap goldens, exact i64 times, malformed records | four Go2 Scalar channels queried and visibly rendered | — |
| VSMP delivery and five-codec replay | verified software | independent legacy/minor-1 goldens, malformed fields, source clocks, credits, GOP/EOF/B-frame and stale-generation tests | authentic four-stream original bytes/PTS, eight Unity exact-frame seeks, GPU color, two-native/two-JPEG fallback and bounded playback pass | physical MediaCodec/throughput open |
| Stable entity identity and per-view presentation identity | verified software | original source IDs, (view_id, entity_idx), per-view scopes, duplicate rollback and shared blob IDs | authored independent origins, four-view mixed source, native/JPEG canvases and Go2 visibility/reopen | multi-view device rendering open |
| Immutable blob and decoded-resource sharing | verified software | canonical blobs, shared image/video/mesh/pose resources, bounded caches/loans and disposal | accepted mixed-provider, image/video, asset and retained-placement replays | device residency/performance open |
| Mesh UV, textures, factors, normals, faces, annotation colors | verified for Go2 | UV/material goldens, transformed normals, annotation inheritance, clears/reverse | actual costmap source/GPU pixels and UVs; independent rendered factor/alpha checks | device rendering open |
| Topology-preserving triangle-budget simplification | source/managed checks pass | meshopt preserves topology and attribute seams; impossible caps roll back | source mesh reductions and public-wire rollback verified | — |
| GridMap textured quads | verified software; hardware pending | numeric/RGB/YUV/Bayer conversion, calibrated tiled quads, filters, opacity/order and epoch budgets | authentic DimOS sensor-derived replay; exact GPU RGBA and 30 source pixels pass | physical rendering open |
| VoxelGridMap and uniform voxel boxes, 32³ greedy bricks | verified software; hardware pending | greedy bricks, halo updates, shared placements, whole-cell reductions, clears/reverse and joint budgets | 23 authentic sensor-derived snapshots, 1,778 genuine removed cells, source/GPU colors and bounded replay pass | physical rendering open |
| Solid primitives and INST rendering | verified software | zip/last-repeat cardinality, all four primitives, default/major/dense fill modes, alpha, transformed bounds and bounded wire/instance delivery | production capsule dimensions/culling and affine primitive draws verified; Go2 robot regression retained | device rendering open |
| InstancePoses3D, limits, POSE rendering | verified software | negotiated affine layouts, global/per-entity caps, singular/sheared/reflected transforms and transactional budgets | SDK recording through ordinary file server and Unity: 12 seeks, 600 source-position checks and exact GPU pose resources | physical rendering open |
| Arrows, keypoints, skeletons | verified software | inherited connections/colors, source instance identity, global connection limits and first-pose semantics | recorded Go2 arrows and SDK posed keypoints use shared line/instance renderers | device rendering open |
| Labels, inheritance, world/screen-space radii | verified software | bounded Unicode, inherited annotations, source/pose attachment identity, singular-height diagnostics and pinned radius semantics | recycled nearest-label presentation and signed font/shader package; Go2 named frames and SDK pose labels verified | physical rendering open |
| Pinhole semantics, same-entity images/depth, 2D transforms | verified | same-entity/named frames, differing resolutions, current-cursor calibration, source-sample registration, supported affine image transforms | actual Go2 camera and authentic TUM registered cloud/panel verified | stereo open |
| Depth formats, valid median reduction, units | verified | all 11 scalar types, PNG/TIFF/RVL, exact median source pixels, clears/reverse, unchanged legacy layout | authentic TUM source/transport/Unity demo passes | throughput open |
| Pinned colormaps, depth panels, frustum/panel linking | verified | all 12 pinned GPU palettes, normalization/alpha and production uGUI/indirect pixels; affine panels and source-linked focus | authentic registered TUM RGB-D cloud/panel, reverse seeks and independent views pass | interaction/stereo open |
| Local ROS mesh resources | source and shared mesh pipeline implemented | bounded local GLB/glTF/OBJ/MTL/STL, materials and canonical affine placements | source fixtures + independent canonical-mesh GPU proof; authentic mesh-resource recording unavailable | physical rendering open |
| All SDK image formats: numeric, YUV, Bayer | verified software | 55 numeric/color models, all 14 packed formats, original GPU pixel/color oracles and I420 edge cases | ordinary SDK RRD through Unity: 69 formats, exact uploaded pixels and reverse seeks; authentic Go2/RGB-D retained as regressions | physical rendering open |
| Segmentation annotations, opacity/order/filtering | verified software | inherited contexts, transparent unknown classes, per-layer opacity/order/affine and source identity | three cohosted raster layers; actual uGUI alpha/nearest/linear/bicubic pixels verified | physical rendering open |
| Image-coordinate points/boxes/strips/arrows/ellipses | verified software | all five families, keypoints, clipped geometry, Unicode bounds and weighted multi-canvas admission | actual Unity overlays, independent descendant clears, raster-free canvas, repeated/reverse seeks and hide/reopen | physical rendering open |
| Scalars/SeriesLines/SeriesPoints/Measurements range queries | verified software | multi-column/variance queries, exact i64 windows, pinned aggregation policies and clears | ordinary source through Unity; authentic Go2 regression retained | physical rendering open |
| Min/max pixel buckets, bands, styles, axes, cursor markers | verified software | independent optional-field goldens and aggregate/band/extrema checks | actual GPU band/trace pixels, dynamic styles, per-unit axes, ten marker shapes and Go2 plots | device rendering open |
| Recycled logs/entity tree, severity/filter/provenance | verified software | bounded keyset pages, severity/text filters, source RowIds and malformed input | 14 recycled text rows and 18 entity rows; actual Unity paging/filter/source checks | headset input open |
| Unconverted-channel cards | verified software | MCAP topic/schema/rate inventory and provenance-tagged regular source diagnostics | authentic ROS source/wire/Unity browser cards retained | — |
| Functional uGUI/TextMeshPro panels and pointer input | verified software | timeline/image/plot/tree/log/document pointer and control checks | Go2 workspace and ordinary recorded panels verified; signed package includes CJK/emoji fallbacks | input/ergonomics open |
| VideoStream and AssetVideo/FrameReference ingest | verified software | upstream source extraction, demuxing and keyframe indexing | authentic four-stream EgoViz replay passes | device decoding open |
| Upstream demux/GOP index/codec negotiation/source PTS | verified software | exact native integer PTS, GOP credits, codec negotiation and EOF/B-frame tests | authentic source bytes and eight exact-frame seeks pass | decoding open |
| Video seek cancellation and drop-to-cursor | verified software | epoch cancellation, bounded credits and frame dropping | repeated/reverse seeks and playback pass | throughput open |
| Android MediaCodec AAR, bounded pools and stride/color conversion | verified software | packaged AAR, pooled Y/UV, stride and four color-standard checks | signed ARM64 package validation passes | device decode open |
| JPEG fallback at default 5 Hz and decoder limit | verified software | limit/rate/texture admission and stale-job tests | two-native/two-JPEG authentic four-panel replay passes | throughput open |
| Editor/software video decoder and playback plumbing | verified software | five decoder backends and bounded playback checks | authentic Unity video replay passes | — |
| ROS LaserScan custom lens plus upstream lenses | verified software | bounded CDR, source-ray oracle, TF and upstream lens tests | authentic scans rendered; published extrinsic retained with explicit provenance | physical demo open |
| Marker/MarkerArray mapping, namespace/id/TF, lifetime/replacement/DELETE/DELETEALL | software verified; authentic lifecycle evidence partial | source lifecycle, malformed sibling, replacement and deletion tests | authentic ADD/DELETE Unity replay passes; positive finite TTL and DELETEALL recording still missing | physical demo open |
| BlueprintReader containers/classes/filters/origins/shares/tabs/settings | verified software | pinned SDK reflection/activation, strict bounded metadata, independent source/wire tests | recorded layout and mixed native/JPEG canvas Unity replay pass | device layout open |
| Horizontal/Vertical/Grid/Tabs PanelLayout | verified software | authored shares, tabs, visibility, maximization and independent origins | actual recorded H/V/Grid/Tabs Unity replay passes | ergonomics open |
| Per-view subscriptions, visibility and independent membership | verified software | stable source IDs, per-view presentations, hidden extraction suppression, typed tab/visibility maps | recorded shared resources, multiple origins and hide/reopen pass | — |
| M2 auto layout and later-view explicit cards | verified software | source-derived workspace, bounded active panels, unsupported recorded classes retain cards | Go2 auto layout and recorded later-map card pass Unity | — |
| Unity captures/assertions for every M2 renderer and panel | verified software | accepted renderer-specific production GPU/pointer/lifecycle helpers and recorded replay suite | Go2, TUM, real scans/markers and explicit SDK supplementary fixtures; positive-TTL/DELETEALL authentic input missing | stereo open |
| Bounded queues/residency/allocations/uploads/cancellation/disposal | verified software under documented profiles | geometry/image/video queues, shared admission, native lifecycle, live ring/GC and partial-transfer cancellation | recorded replay stress and contiguous 30-minute fixed-profile local live qualification pass; separate 24-hour soak running | sustained device performance open |
| Portable, formatting, strict Clippy, managed, Unity checks | verified at accepted feature/integration boundaries | native/managed/source-wire and production Unity receipts in PROGRESS | final merged source/goal targeted checks and Go2 regression retained; final distribution CI separate | — |
| Fresh signed ARM64 IL2CPP build and plugin validation | verified software | fresh accepted APK and complete retained package/plugin/shader/font/license guard chain | Builds/source-goal-final-next/android-build/audio/rerun-xr-replay.apk; SHA f17c7be8fde67abdf816aefdb869b83b7238a730757b8877ac049efe08549897; earlier accepted renderer packages retained | physical execution open |

Only after every software row and all three authentic-recording demos pass may the
status become “M2 software complete; hardware gates pending”. Earlier M0/M1 gaps
remain recorded separately in [PROGRESS.md](PROGRESS.md). The full roadmap remains authorized; finish the remaining M2 software before
continuing through M4–M7. M3 software is already accepted and its hardware gates
remain open.

Negotiated zstd transport passes independent authentic Go2/RGB-D wire comparisons, original Go2 Unity replay and fresh signed ARM64 IL2CPP package/license checks. See [transport evidence and bounds](ZSTD_TRANSPORT.md). Physical throughput remains a hardware gate.
