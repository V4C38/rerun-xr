# M2 acceptance checklist

The active delivery is **complete replay of the user's
`go2-ar-nyboesgade-1.rrd`**. The authoritative implementation order, detailed work and
acceptance requirements are in [the brief, §9 M2](IMPLEMENTATION_BRIEF.md#m2--robotics-data-and-layout-complete-go2-replay-first).
Develop and commit on **main**. A checkpoint is an entire feature working from
recorded source through visible Unity output and verification. Protocol readers,
helper fixes, individual regressions and builds do not complete a feature.

## Active Go2 feature queue

Work G1 → G6, then the integrated Go2 acceptance gate. None is accepted yet. Do not
select tasks from the component inventory below instead of finishing these features.

| Feature checkpoint | Current state | Complete-feature acceptance |
| --- | --- | --- |
| G1 — Recorded camera, panel and frustum | in progress; same-entity composition is uncommitted and not yet accepted on Go2 | Actual `/world/color_image` displayed as panel plus calibrated plane/frustum together, linking controls, updates/seeks/clears and Unity capture |
| G2 — Recorded textured costmap | open; colored mesh path exists | Actual textured `/world/global_costmap`, correct UVs/pose/material/alpha, updates/clears, budgets, shared residency and rendered source comparison |
| G3 — Complete Go2 spatial scene | partial foundation; ignored radii/class IDs and frame-arrow combinations remain | Correct map/lidar colors/radii, named TF, robot/path/frame arrows/recorded goal markers, all lifetimes, bounds and real rendered evidence |
| G4 — Recorded odom and cmd_vel plots | open; SERS framing exists | All four recorded scalar paths, range queries, extrema-preserving buckets, usable axes/window controls and synchronized cursor in Unity |
| G5 — Usable Go2 workspace and entity controls | partial foundation; one auto spatial view and pointer timeline exist | Complete readable auto layout, camera/odom/cmd panels, entity tree/filter/visibility, independent subscriptions and shared resources |
| G6 — Recording playback and navigation | partial foundation; paused cursor/scrubbing exists | Play/pause/speed/steps/timeline selection, correct sparse recorded timing, synchronized updates, cancellation and bounded sustained replay |
| Integrated Go2 acceptance (delivery exit) | open | Exact source/reference-time matrix, real Unity workspace/captures, full-range replay checks, regression sweep and fresh signed ARM64 IL2CPP package |

**Current target status: Go2 replay incomplete.** Camera, costmap, plots and complete
spatial styling/frames still prevent parity. The source already contains the needed
Go2 streams. Remaining ROS/video/RGB-D expansion work does not block this queue.

After G1–G6 and the integrated gate pass, report **“Go2 replay software complete;
hardware gates pending”** if device checks remain. Full M2 completion additionally
requires the feature backlog in the brief and its RGB-D/ROS demos. Physical PICO
execution, stereo, ergonomics and sustained device performance remain explicit gates.

## Supporting requirement coverage and remaining M2 catalog

The following inventory records coverage across the original full M2 scope. Its
`verified` rows identify supporting engineering evidence, not completed feature
checkpoints. Use it to find dependencies and remaining expansion work after Go2;
do not turn each row into another delivery checkpoint.

State: **partial** means some implementation/evidence exists; **open** means required
work remains; **verified** applies only to the specific software item named.

| Requirement | Implementation | Automated evidence | Authentic recording / acceptance evidence | Hardware gate |
| --- | --- | --- | --- | --- |
| Go2 camera, odom, recorded cmd_vel, map, costmap, timeline | partial | existing image/point/timeline fixtures | supplied `go2-ar-nyboesgade-1.rrd` contains all named source paths; full demo open | headset demo open |
| RGB-D calibrated registration, depth delivered at 5 Hz | partial | depth-format and RGB-D fixtures, median reduction, independent grids | authentic TUM fr3 sitting_xyz acquired/converted; server 5 Hz, units, source median and reverse-seek checks pass; Unity demo open | stereo/performance open |
| ROS 2 scan and marker demo | open | custom lenses pending | missing authentic recording with scan/markers/TF and lifecycle events | headset demo open |
| Corpus checksums, provenance, licensing, stream inventories on SSD | partial | SQLite read-only inventory and replay export | [recordings manifest](recordings/m2.json); recording-specific Go2 redistribution license unverified | — |
| Shared extraction, membership, encoding, delivery | partial | points/depth/images share sampling | remaining classes pending | — |
| Compatible archetypes on one entity | open | diagnostic-only combinations today | same-entity camera/image and geometry combinations pending | — |
| All M2 rate caps and density reductions | partial | transactional point/image/depth/triangle budgets | mesh cap is 2 Hz; transforms, instances, labels and video pending | performance open |
| Deterministic grids, minimum rates, static precedence and clear lifetimes | partial | point/image/depth/line/mesh regressions | extend to every new class | — |
| Minor-0 preservation / negotiated minor-1 layouts and optional flags | partial | existing goldens retained; new payloads use unchanged brief layouts | changed layouts and negotiation pending | — |
| INST typed Rust/C# framing | verified | independent Python wire golden and malformed records | primitive extraction/rendering pending | rendering open |
| POSE typed Rust/C# framing | verified | independent Python wire golden and malformed records | pose extraction/rendering pending | rendering open |
| SERS typed Rust/C# framing | verified | envelope/band goldens, exact i64 times, malformed records | range queries and panels pending | — |
| VSMP typed Rust/C# framing | verified | signed source PTS golden; invalid flags/codecs/padding | delivery/demux/decoder pending | decode throughput open |
| Stable entity identity and per-view presentation identity | partial | `(view_id, entity_idx)` snapshot keys, duplicate rollback, shared blob IDs | image panels and depth draw instances keyed by view; delivery/layout pending | multi-view rendering open |
| Immutable blob and decoded-resource sharing | partial | blob cache and image decoder queue regressions | texture cache shared by blob; new classes pending | residency open |
| Mesh UV, textures, factors, normals, faces, annotation colors | partial | colored mesh fixture and factor multiplication | real Go2 costmap source present; textured rendering pending | rendering open |
| Topology-preserving triangle-budget simplification | open | deterministic triangle preview exists | meshopt integration pending | — |
| GridMap textured quads | open | pending | real source conversion pending | rendering open |
| VoxelGridMap and uniform voxel boxes, 32³ greedy bricks | open | updates/clear/brick identity tests pending | pending | rendering open |
| Solid primitives and INST rendering | open | wire framing verified | extraction, transformed bounds, opacity pending | rendering open |
| InstancePoses3D, limits, POSE rendering | open | wire framing verified | extraction and renderer ownership pending | rendering open |
| Arrows, keypoints, skeletons | open | LINE framing exists | cone heads and annotations pending | rendering open |
| Labels, inheritance, world/screen-space radii | partial | uniform line radii supported; unsupported point fields diagnosed | remaining fields pending | nearest-label selection open |
| Pinhole semantics, same-entity images/depth, 2D transforms | partial | ancestor camera/frustum fixture | same-entity and supported image-space transforms pending | stereo open |
| Depth formats, valid median reduction, units | verified | U8/U16/F32, PNG/TIFF/RVL, clears and reverse seeks | authentic RGB-D acquired; full demo still open | throughput open |
| Pinned colormaps, depth panels, frustum/panel linking | partial | one depth color path and RGB registration | remaining colormaps, panels and focus pending | interaction open |
| Local ROS mesh resources | open | pending | ROS recording missing | rendering open |
| All SDK image formats: numeric, YUV, Bayer | partial | raw U8 L/RGB/RGBA and JPEG/PNG | remaining formats pending | rendering open |
| Segmentation annotations, opacity/order/filtering | partial | ordinary image alpha/filter path | segmentation conversion and draw order pending | rendering open |
| Image-coordinate points/boxes/strips/arrows/ellipses | open | pending | pending | rendering open |
| Scalars/SeriesLines/SeriesPoints/Measurements range queries | open | SERS framing verified | real cmd_vel and odom scalar paths present | — |
| Min/max pixel buckets, bands, styles, axes, cursor markers | open | SERS framing verified | reducer and panel pending | rendering open |
| Recycled logs/entity tree, severity/filter/provenance | open | pending | Go2 paths inventoried | interaction open |
| Unconverted-channel cards | partial | unsupported archetype diagnostics exist | MCAP channel inventory/card path pending | — |
| Functional uGUI/TextMeshPro panels and pointer input | partial | timeline and image panels/pointer checks | plot/log/tree/layout panels pending | input/ergonomics open |
| VideoStream and AssetVideo/FrameReference ingest | open | wire framing only | authentic video sample required | — |
| Upstream demux/GOP index/codec negotiation/source PTS | open | wire source PTS only | seeks/delivery pending | decoding open |
| Video seek cancellation and drop-to-cursor | open | pending | repeated/reverse seeks pending | throughput open |
| Android MediaCodec AAR, bounded pools and stride/color conversion | open | pending | native implementation/package checks pending | device decode open |
| JPEG fallback at default 5 Hz and decoder limit | open | pending | pending | throughput open |
| Editor/software video decoder and playback plumbing | open | pending | pending | — |
| ROS LaserScan custom lens plus upstream lenses | open | pending | authentic ROS 2 recording missing | — |
| Marker/MarkerArray mapping, namespace/id/TF, lifetime/replacement/DELETE/DELETEALL | open | pending | authentic lifecycle recording missing | — |
| BlueprintReader containers/classes/filters/origins/shares/tabs/settings | open | source inventory can see blueprint stores | recorded blueprint parsing pending | — |
| Horizontal/Vertical/Grid/Tabs PanelLayout | open | pending | pending | ergonomics open |
| Per-view subscriptions, visibility and independent membership | partial | single-view hide suppression verified; multi-view identity tested | multi-view server extraction pending | — |
| M2 auto layout and later-view explicit cards | partial | one auto Spatial3D with floating image panels | full auto class/subtree layout pending | — |
| Unity captures/assertions for every M2 renderer and panel | partial | existing point/line/mesh/image/depth captures | new classes and real demo captures pending | stereo open |
| Bounded queues/residency/allocations/uploads/cancellation/disposal | partial | existing image decode queue/native lifecycle and geometry budgets | new classes and representative corpus stress pending | sustained performance open |
| Portable, formatting, strict Clippy, managed, Unity checks | partial | rerun at every checkpoint; see PROGRESS | full milestone suite pending | — |
| Fresh signed ARM64 IL2CPP build and plugin validation | partial | previous depth-format APK verified | repeat after new renderers/native video | physical execution open |

Only after every software row and all three authentic-recording demos pass may the
status become “M2 software complete; hardware gates pending”. Earlier M0/M1 gaps
remain recorded separately in [PROGRESS.md](PROGRESS.md). M3–M7 remain outside scope
except dependencies explicitly required by M2.
