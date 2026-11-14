# Rerun XR wire protocol — rerun-xr/1

This document specifies the implemented replay protocol. The Rust and portable C# implementations and the shared binary golden fixture change with this document.

One WebSocket at `/ws` carries one UTF-8 JSON object per text frame, terminated by `\n`. Control requests are limited to 32 KiB. Binary integers and IEEE floats are little endian. JSON `u64` identities and `i64` times must use integer-aware parsers; JavaScript numbers cannot preserve them.

## Connect and control

Start `rerun-xr-server --fixture`, `--robotics-fixture`, `--mesh-fixture`, `--depth-fixture`, `--image-fixture`, `--encoded-image-fixture`, `--camera-image-fixture`, `--rgbd-fixture`, `--depth-formats-fixture`, `--file PATH`, `--connect URI`, or `--serve 127.0.0.1:9876`. Connect mode owns the continuous upstream connection; serve mode accepts ongoing SDK gRPC ingestion. Live source history uses the shared `--live-memory-mib` limit (default 2,048 MiB). The server binds loopback only. The startup token is required; `RERUN_XR_TOKEN` can provide a token of at least 24 characters. Use `adb reverse tcp:8787 tcp:8787` for a physically connected headset.

The first message is `hello_request`:

```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"session-token","ts_client":1234.5,"max_minor":1,"extensions":["entity_attachments","multi_view"],"rates":{"points":10},"min_rates":1,"budgets":{"max_points":8000000}}
```

`hello` returns the echoed client clock and the server Unix clock (seconds), version and explicit capability availability/reasons. Live, writeback, map tiles and viewer sync availability are explicit. Video passthrough requires negotiated `video_streams`; JPEG fallback uses the ordinary image path. Then `recordings` lists stores. With exactly one store, the server activates it; otherwise send `recording_request {store_id}`. Activation sends `recording` with timeline names, ranges and playback rates. `hello.minor` selects 0 or 1, never above the requested `max_minor` (omitted means 0). Optional `entity_attachments` and `multi_view` extensions are acknowledged independently in `hello.extensions`. `multi_view` is enabled for file/connected sources; built-in fixtures and legacy clients retain the single-view contract. Playback supports paused/playing modes and 0.5×, 1×, 2×, 3×, 5× and 10× speed. The selector cycles in that order and wraps to 0.5×. Unsupported numeric rates fail explicitly; they never default to 1×.

Prepared local playback uses one visible front and at most two future states, including active preparation. All resource leases share the existing blob budget; decoding and GPU uploads keep their existing limits. Immutable geometry metadata, unchanged typed entity payloads and resource identities are reused. Every reconstructed transaction still checks contextual dependencies, clears, transforms and original source metadata. Rust partial deliveries share unchanged scene groups; this does not change any wire message or resource identity. Paged host payload allocations and their memory leases are shared across retained scenes and outbound writers. Conversion scratch borrows its already admitted arena, and a connection retains bounded delivery workspace rather than reserving it twice. Temporary writer pressure waits for actual lease retirement or a newer request; impossible admission still fails explicitly. Local reconstruction/materialization/validation run on the bounded background worker even when cached reads complete synchronously.

During playback, preparation and presentation may coalesce overdue intermediate states toward the monotonic clock. The previous complete front remains visible until its replacement is staged. Clock time and the presented timestamp are separate facts; a late renderer does not rewind playback time. Explicit seeks, paused inspection and recorded-sample steps remain exact. Pause cancels optional future work and retains a coherent front. Source/view changes invalidate obsolete work. Original recordings and prepared package files are not rewritten. Local diagnostics report `clock_cursor`, `presented_cursor`, `future_states`, `coalesced_presentations` and deferred resource admission. `buffering` includes an expired presentation interval even while the playback clock continues; report this lag separately from source-time throughput. Opt-in client traces separate reconstruction, validation, resource reads, decoding, GPU staging and presentation; `RERUN_XR_REPLAY_TRACE=1` adds host reconstruction/conversion/delivery elapsed times.

`min_rates` accepts 1–2 Hz, bounded by the mesh class's 2 Hz maximum. Default point/depth/image/mesh caps are 10/5/10/2 Hz. The server rejects requests outside the supported ranges.

| Request | Fields |
| --- | --- |
| `time_request` | Optional `timeline`, `t` (i64 in timeline units), `mode:"paused"` or `"playing"`, `speed:0.5`, `1`, `2`, `3`, `5` or `10` |
| `budget_request` | Optional `rates.meshes` (integer 1–2 Hz), `rates.points` (integer 1–10 Hz), `rates.depth` (integer 1–5 Hz), `rates.images` (integer 1–10 Hz), each at least `min_rates`; `budgets.max_points` (1–8,000,000), `budgets.max_triangles` (1–2,000,000; default 2,000,000), `budgets.max_depth_px` (1–76,800 per image; default 76,800), `budgets.max_image_px` (1–921,600 per panel; default 921,600), `budgets.max_texture_px` (1–16,777,216 visible image pixels; default 16,777,216), `budgets.max_instances` (1–32,768; default 32,768), `budgets.max_labels` (1–200; default 200) |
| `subscribe_request` | `views:[u32,…]`, distinct known view IDs; `[]` hides all. Without `multi_view`, only view 0 is known. |
| `step_request` | `direction:-1` or `1`; seek the preceding/following recorded timestamp on the active timeline and pause when a timestamp exists. At a boundary, retain the cursor. |
| `plot_window_request` | `view_id` must identify a known plot, `start` and `end` are i64 with `start < end`, `pixels` is 1–4096. Subsequent SERS queries use that visible window. |
| `blob_request` | `blob_ids:[u64,…]`, at most 256 per request |

Changes are transactional: an invalid cursor or budget emits `error` and retains the previous session state. Instance reductions retain every nonempty source and its primitive parts; insufficient totals reject the candidate budget. Client cursors and subscriptions are independent. Authentication failures emit an error and close. No robot adapter is connected.

While subscribed views are visible, `blueprint` describes their source-derived layout, `time` states the authoritative cursor, and `scene` replaces the subscribed visible set. Source `entity_idx` is stable across views; presentation keys are `(view_id, entity_idx)`. Entities have `kind`, `blob_ids`, `resource_blob_ids`, `pos`, `quat`, `scale`, `params`, `rate` and `density`. `resource_blob_ids` are immutable dependencies, including a mesh's IMG texture: request and retain them with the primary blobs, without creating an image panel. `scene.timeline` and exact signed-i64 `scene.t` identify the cursor used to extract that snapshot. Both fields are optional for legacy peers and must appear together. A paused client keeps its loading state until the scene identity matches the authoritative `time`; receiving a newer time alone must not make a previous seek appear ready. `scene.decimated` lists reduced source entities and `scene.prefetch` is currently empty.

With `entity_attachments`, an entity may have additional `attachments` containing ScenePart fields (`kind`, blob/dependency IDs, pose, params and rate/density) under the same source and view identity. A representation kind must be unique within that presentation. Cache content IDs once across views/attachments; key presentation state by the view/source pair. Clients lacking the extension receive supported primary representations and explicit diagnostics for additional unsupported combinations.

Negotiated `multi_view` on a real source creates spatial view 0, one image view per recorded image path, plot views grouped by recorded scalar parent path, then an entity-tree view. IDs are deterministic for the source inventory. Blueprint `containers` declare `container_id`, `kind` (Horizontal/Vertical/Grid/Tabs), child view/container references and `share`; `root_container` identifies the root. Views carry class, name, source origin, filters and membership. The generated workspace uses Horizontal spatial/panels and Vertical camera/plots/tree. Image views expose panels, while spatial image representations expose calibrated planes; they share IMG content.

`subscribe_request` returns `subscription {views:[…]}`. Extraction follows subscribed membership. With all views hidden, the server skips scene extraction, sends cursor facts, and retains the previous scene blobs for in-flight requests. Clients preserve hidden presentation/cache state until a fresh visible snapshot replaces it. Showing a view returns the acknowledgement followed by fresh blueprint/time/scene at the current cursor. Unknown/duplicate IDs or failed extraction roll back the candidate subscription and budgets.

The server owns playback time and emits snapshots on a bounded 33 ms tick while playing. Temporal timelines advance in nanoseconds; sequence timelines advance at 30 ticks/second, scaled by 0.5/1/2/3/5/10. Integer-relative arithmetic preserves absolute i64 timestamp precision. Seeks reanchor elapsed time and preserve play/pause unless explicitly changed. Reaching the recording end clamps and pauses. A changed timeline creates a clock for its range. `time` includes `timeline`, exact `t`, `mode`, `speed` and `ts_server`. General follow-live and prefetch remain outside this replay path. The recording metadata includes exact source image-activity ranges for sparse timeline navigation. The server retains at most 256 MiB of immutable blobs, admitting the current scene first and then preceding generations. Evicted IDs return `error` with `code:"blob_unavailable"` and `blob_id`.

Positions are in Rerun root coordinates, including resolved hierarchical transforms. The server never converts axes. `RFU`, for example, maps wire `[x,y,z]` to Unity `[x,z,y]`. Entity poses in the current point subset are identity because the host has already transformed positions. Rates sample a fixed recording-time grid before density reduction. Density allocation retains at least one point for each nonempty entity; an insufficient budget is rejected. Source and delivered quantities are always reported.

The managed client assembles WebSocket fragments off its owner context and applies completed messages on the owner. It deduplicates at most 256 outstanding blob pulls, prioritizing images and series. A stale unavailable image cancels its pending upload reservation without removing the last completed texture; current-scene misses remain errors. During playback, one selected image per source finishes before the newest available frame is selected, dropping intermediate frames. Pause/seek cancels obsolete work.

## Presentation metadata

Clients may opt into `timeline_density` in hello extensions. For every active
recording timeline the server sends `timeline_density {timeline,bins:[{t0,t1,count}]}`.
Bin endpoints are inclusive exact i64 values, ordered, contiguous and disjoint;
counts are unsigned row counts. Count distinct nonstatic source RowIds across all
entities, including multiple rows at equal timestamps; overlapping component
projections of one RowId count once. Source static rows do not contribute. Default
512 bins, maximum 2048; snapshots cache by store/timeline/source generation and
reemit on activation or generation change, including while views are hidden.
Legacy clients do not receive this message. The client replaces a histogram only
after validation and clears it when the active recording changes. The current
source-side deduplication guard admits at most two million unique rows; larger
histories need M4 density indexing. Go2 has 35,216 rows per source timeline.

Scenes add optional `class_rates` with effective `points`, `images`, `depth` and
`meshes` integer caps and `min_rate`. These are authoritative global class limits;
point caps also govern current line/instance extraction. Legacy scenes omit these
fields. Typed clients validate known caps and the 1–2 Hz minimum transactionally
with entity replacement. M3 selection details report source/delivered rate and
density; explicitly labeled CLASS steppers send existing `budget_request` messages
and show the confirmed scene cap. They do not claim per-entity overrides.

## Binary blobs

| Offset | Bytes | Field |
| --- | --- | --- |
| 0 | 4 | ASCII FourCC (`PNTS`, `LINE`, `MESH`, `DPTH`, `IMG `, `INST`, `POSE`, `SERS`, `VSMP`) |
| 4 | 2 | negotiated minor version (0 or 1) |
| 6 | 2 | flags (0; compression unavailable) |
| 8 | 8 | blob ID |
| 16 | 4 | entity index (scene references remain authoritative for shared blobs) |
| 20 | 4 | payload byte length (maximum 64 MiB) |

ID is the low 64 bits, interpreted little endian, of BLAKE3(FourCC || payload). Equal IDs identify equal typed payloads. Headers can name the originating entity; consumers resolve ownership using scene references.

`PNTS` minor-0 payload: float32 min[3], max[3], quantization_scale[3]; uint32 count; uint32 tile_flags (1); float32 uniform_radius. The 48-byte prefix is followed by count uint16 x,y,z,padding records (8 bytes), then count RGBA8 colors. World coordinate = min + quantized * scale. Count is 1–16,384; scale is zero on a degenerate axis. Radius is finite, positive world units. Minor 1 preserves this layout and adds only these explicit tile flags:

| tile_flags | Radius interpretation and exact payload length |
| --- | --- |
| 1 | Legacy uniform world radius; `48 + count*12` bytes. |
| 3 | Uniform radius magnitude is in UI points; `48 + count*12` bytes. |
| 5 | Append `f32 radii[count]` after colors; `48 + count*16` bytes. Each signed radius is finite/nonzero: positive world units, negative UI points. Prefix radius is the maximum magnitude. |

Other combinations, including both radius flags together, are rejected; minor 0 accepts only flag 1. Position/color ordering remains unchanged. Point source radii and inherited annotation colors/labels/keypoints use the sampled source query; valid positions remain visible when additional unsupported fields produce diagnostics. Tiles are deterministic spatial octree leaves.

The shared golden fixture is [tests/fixtures/points.json](tests/fixtures/points.json). Both implementations reject truncated frames, unsupported versions/flags/layouts and invalid bounds. The Unity renderer uploads the aligned PNTS payload into persistent raw slots and dequantizes in the vertex shader.

`LINE` payload: uint32 strip_count, point_count, tile_flags; float32 uniform_radius; uint32 strip_start[strip_count+1]; float32 positions[point_count*3]; RGBA8 colors[strip_count]. Flag 4 selects screen-space pixel radius; flag 0 selects world units. No other flags are accepted. Strip starts begin at zero, end at point_count, and each strip contains at least two points. Coordinates and radius must be finite, and radius must be positive. All record sections are aligned to four bytes. Shared fixture: [tests/fixtures/lines.json](tests/fixtures/lines.json).

Line strips and wireframe boxes use `kind:"lines"`; solid boxes/ellipsoids and arrow bodies/heads use INST representations. Geometry follows hierarchical transforms and the recording-time class grid, with actual-cursor clears and transforms. Unsupported combinations retain diagnostics rather than dropping the source. LINE's existing flags/layout remain minor-0 compatible.

`MESH` payload: uint32 vertex_count, index_count; float32 positions[vertex_count*3]; RGBA8 colors[vertex_count]; uint32 indices[index_count]. Minor 0 requires colors and has no normal/UV sections; envelope flags remain zero. Counts must be positive, index_count must be divisible by three, every index must be below vertex_count, and positions must be finite. Exact payload length is `8 + 16*vertex_count + 4*index_count`. All sections are four-byte aligned. Shared fixture: [tests/fixtures/meshes.json](tests/fixtures/meshes.json).

Mesh3D uses `kind:"mesh"` and `density.unit:"triangles"`. Indexed/non-indexed geometry, uniform/per-vertex colors, normals, source UVs, face mode, inherited annotation colors and albedo textures are extracted. Source factors are combined with vertex colors in linear RGB, retaining alpha; the effective explicit material factor is carried on the wire. Positions and inverse-transpose normals resolve into the root frame. The current mesh shader is unlit.

Minor-1 MESH begins with the **unchanged full legacy payload**, then appends:

| Field | Bytes |
| --- | --- |
| optional-field flags | u32; bit 0 UVs, bit 1 normals, bit 2 texture reference |
| texture_blob_id | u64; zero iff texture flag is absent |
| albedo_factor | RGBA8, straight-alpha sRGB |
| face_mode | u8: 1 double-sided, 2 front, 3 back; source CCW front convention |
| reserved | three zero bytes |
| texcoords, when flag bit 0 | vertex_count float2 UVs, Rerun top-left origin |
| normals, when flag bit 1 | vertex_count float3 normals |

Unknown flags, nonzero reserved bytes, nonfinite attributes, invalid face modes, texture references without UVs, and length/reference-flag mismatches are rejected. The dependency IMG ID is also listed in the mesh ScenePart's `resource_blob_ids`; unchanged textures share content IDs and one decoded/GPU resource across views. Minor-1 IMG preserves the existing prefix/body and permits up to 16,777,216 texture pixels (4096 per side), still subject to the envelope's 64 MiB limit including prefix. Ordinary minor-0 image panels retain the 921,600-pixel bound. Shared independent mesh goldens are [legacy](tests/fixtures/meshes.json) and [minor 1](tests/fixtures/meshes-minor1.json).

The recorded Go2 costmap is a Mesh3D with a 265×184 raw RGB source texture, expanded to opaque RGBA8; its source buffer is not treated as PNG/JPEG. Mesh rendering samples the shared image resource with source UVs, applies colors/factor and preserves alpha with transparent blending and no depth writes. Clears remove scene/dependency references; stale decoded resources remain evictable under the shared LRU. Partial geometry/texture uploads remain hidden.

Triangle allocation retains at least one triangle per nonempty untextured mesh. Textured costmaps retain every source triangle: an insufficient triangle budget is rejected transactionally, preserving the complete surface. Camera and mesh texture pixels together must fit `max_texture_px`; insufficient totals reject transactionally. Preview reduction selects evenly spaced source triangles deterministically and compacts referenced vertices; `params.density_method`, density counts and `scene.decimated` identify the reduction. This can leave holes and is not the topology-preserving mesh simplification required by the full brief. Oversize source payloads produce diagnostics. Updating meshes use the deterministic 2 Hz default mesh cap (1–2 Hz negotiated).

Unity uploads MESH payloads unchanged into a separate 64 MiB GPU LRU, owned by GpuResidency; the shader reads uint32 indices and vertex attributes directly. This local renderer differs from the brief's planned MeshData path: colliders/picking and POSE draws are still open. Partial uploads stay hidden. Geometry participates in the shared 6 MiB normal-frame allowance and below-2 MiB manipulation allowance described below. The GPU byte budget is independent of triangle count; an oversized visible set reports an error. These limits are provisional until device measurements.

Legacy `DPTH` format 1 (peers without `typed_depth`): uint16 width, height; uint8 format (1 = raw U16), three zero bytes; float32 meter; row-major uint16 depth[width*height]; zero padding to a four-byte boundary. Pixel count is 1–76,800, each dimension is 1–4,096, and exact length is `align4(12 + 2*width*height)`. Zero depth is invalid. `meter` is finite and positive and means depth units per world unit, following Rerun: `z = raw_depth / meter`. Unknown formats, nonzero padding, invalid counts and unsafe meters are rejected. Shared fixture: [tests/fixtures/depth.json](tests/fixtures/depth.json).

The legacy extraction path converts raw grayscale U8/U16/F32 `DepthImage` and PNG/TIFF/RVL `EncodedDepthImage` use `kind:"depth"`, exactly one DPTH blob, and `density.unit:"pixels"` (including invalid zero pixels). Its params contain `intrinsics:[fx,fy,cx,cy]`, `resolution:[w,h]` of the delivered grid, `source_resolution:[w,h]`, `sample_stride`, optional `sample_origin:[x,y]` (zero/omitted for block reduction), `root_from_rdf` (12 floats, column-major affine 3×4), `bounds_min/max`, `depth_range` in world units, `colormap` (1 Grayscale or 5 Turbo), `point_fill_ratio`, `camera_path`, and `sample_time`. Logged Rerun depth ranges in source units are divided by `source_meter`. A delivered pixel `(x,y)` is source pixel `sample_origin + (x,y) * sample_stride`. When a camera-child image shares `camera_path`, the depth params also contain `color_entity_idx`. The headset samples that image with nearest filtering at the source pixel. The depth sample and the image sample stay on their own rate grids. A cleared image leaves the cloud on its colormap. Other colormaps and numeric types remain pending. Source metadata includes `source_format`, `source_meter`, `output_quantization_step` (world units), `invalid_sample_count` (full source), and `reduction_method:"lower-median-valid-block"`.

Legacy depth decodes on the server and retains DPTH format 1 and its existing byte layout and Unity upload path. Encoded depth accepts grayscale PNG U8/U16, one grayscale BlackIsZero TIFF image with U8/U16/F32 samples and top-left orientation, and ROS compressedDepth RVL. PNG/TIFF signatures are sniffed when media type is absent; RVL requires explicit `application/rvl`. Conflicting signatures/media types, raw plus encoded depth on one entity, malformed containers, multiple TIFF images and other layouts/types produce entity diagnostics. Encoded/raw buffers and decoded source/normalized buffers are bounded to 64 MiB, with codec allocation limits and dimensions checked before pixel allocation (each dimension at most 16384).

Integer samples preserve their values and logged meter (default 1000). F32 and inverse-depth RVL apply the source meter before conversion to U16 millimeters (`meter:1000`, 0.001 world-unit quantization). Nonfinite and nonpositive samples become invalid zero. Positive depths whose rounded millimeter value is outside 1–65535 are rejected with a diagnostic, without clamping. Logged color ranges use the source meter. Quantization error is at most half a millimeter for representable floating inputs. RVL uses the pinned Rerun decoder; PNG and TIFF codecs are pinned in Cargo.lock.

Pixel indices follow the pinned Rerun renderer without a half-pixel offset: `rdf = [(x-cx)*z/fx, (y-cy)*z/fy, z]`; root position is `root_from_rdf * [rdf,1]`. The matrix combines inherited transforms, the camera's local pose, and its camera axes before projection. Source depth dimensions must match a logged pinhole resolution. Unsupported skew, nested pinholes, explicit coordinate-frame archetypes, 2D transforms below the camera, additional archetypes on the same entity, and a missing camera produce diagnostics. Depth and Pinhole on one entity are currently unsupported; log depth below the camera.

Depth uses the shared deterministic rate grid, including first appearance, static precedence and Clear lifetime boundaries. Resolution reduction uses square blocks at the budget-derived integer stride. Each block selects the lower median of nonzero values; an empty block produces zero. Partial edge blocks participate, and stride 1 preserves the image. Every block anchors at its top-left source pixel, including RGB-D color lookup. All four intrinsics are divided by the stride; the origin stays zero. Bounds are computed from the delivered valid samples. Reductions appear in `scene.decimated` and source/delivered rate and density counts. At most 32 depth images may be visible in this local checkpoint.

Pinholes produce LINE frustums with `params.role:"pinhole_frustum"`, respecting image-plane distance, color and uniform line radius. `scene.pinholes` retains `{entity_idx,entity_path,projection}` records. `projection.image_plane_distance` is the logged distance used for that rectangle, or the 0.3 default when the component is absent. A child image attached to that camera adds `image_entity_idx`, an array of image entity indices. Frustum updates query the exact paused cursor; their own rate estimation/caps remain pending. Same-entity `Pinhole` plus `Image`/`EncodedImage` is supported through composite representations. Camera panels, planes and frustum records retain linked source identities for focus. General look-through camera controls remain outside the current path.

GpuResidency owns a separate 16 MiB packed-depth LRU and the per-entity indirect draw arguments. DPTH bytes upload incrementally and incomplete buffers stay hidden. The shader back-projects packed U16 samples directly and emits an indirect quad draw per cloud, skipping zeros. This initial packed-buffer path precedes the planned R16 texture path. Depth and PNTS share `maxVisiblePoints`; when point tiles are visible, depth reserves at most half of that budget. The remaining point LOD pass uses the balance. Combined PNTS/INST/LINE/MESH/DPTH/IMG uploads stay within 6 MiB per frame and below 2 MiB while manipulating. Device throughput and stereo correctness remain unverified.

Negotiated `typed_depth` requires minor 1. Its `DPTH` format 2 preserves original
scalar bytes rather than quantizing them to U16. The payload prefix is uint16 width,
height; uint8 format=2; uint8 datatype; uint16 optional-field flags; float64 meter.
Then come `width*height` little-endian scalar values, zero padding to a four-byte
boundary, and optionally `width*height` uint32 original source-pixel indices (flag 1).
Unknown flags/types, bad padding/length/counts and nonpositive/nonfinite meters are
rejected. Each delivered dimension remains bounded to 4,096. Live/default budgets
remain 76,800 pixels at at most 5 Hz. Explicit offline preparation profiles with
`typed_depth` may admit up to 230,400 pixels and 10 Hz; format 2 readers enforce
that bounded pixel ceiling. Legacy format 1 retains its 76,800-pixel ceiling.
Datatype codes follow the pinned SDK: U8/I8/U16/I16/U32/I32/U64/I64=6–13 and
F16/F32/F64=33–35. Format 1 bytes and readers remain unchanged. Independent wire and
malformed-input goldens: [typed-depth fixtures](tests/fixtures/typed-depth/ABI.md).

The same typed blob serves `kind:"depth"` and `kind:"depth_panel"` presentations,
with stable source IDs and independent view IDs. Panels require `source_resolution`,
`source_range` (raw scalar units), `source_meter` (matching the wire meter), `colormap`,
`image_from_pixel` (six column-major 2D affine coefficients), `sample_origin`,
`sample_stride`, `filter` and optional `opacity`/`draw_order`. Finite equal and
descending ranges retain upstream normalization semantics. `finite_range` records
source statistics. Scalar panels remain available without valid cloud calibration;
`cloud_reason` explains the missing cloud and `reason` reports invalid presentation
transforms. Filters are nearest=1, bilinear=2 and pinned Catmull–Rom bicubic=3,
with bilinear minification. Numeric values are filtered before colormapping.

Clouds add the calibrated projection metadata above, with `depth_range` in world
units and optional positive `point_radius_scale` for camera/source resolution
mismatch. Cloud samples require finite positive world depth; panels retain signed,
zero and nonfinite source samples and use pinned normalization/colormap behavior.
All eleven raw SDK channel datatypes and supported grayscale PNG/TIFF/RVL depth
containers are decoded without introducing a millimeter quantization. Default meter
follows the pinned SDK: raw floating depth 1, raw integer depth 1000; quantized RVL
1 and other encoded depth 1000. GPU display narrows scalar values and range endpoints
to float32 as upstream does; exact 64-bit source precision remains in the wire and
portable CPU readers.

Reduction selects the lower median of positive finite source samples, resolving
identical medians to the smallest original source index. Empty blocks retain an
original sample rather than inventing a numeric value. Flag 1 identifies the actual
selected source coordinate for both backprojection and RGB lookup. An index must
fall within its own clipped reduction block, checked atomically with scene metadata
before publishing blobs. In delivered-grid intrinsics, the projected coordinate is
`(source_pixel - sample_origin) / sample_stride`; no half-pixel offset is added to
backprojection. RGB texture lookup samples the center of that original source pixel.

Typed calibration supports same-entity Pinhole/DepthImage composition, named frames,
and differing camera/source resolutions. Cloud rays deliberately ignore image-space
transforms below a pinhole, following pinned Rerun; 2D panels and image-plane corners
apply their own supported affine transforms. Invalid/nested calibration reports a
specific diagnostic rather than silently substituting an identity camera.
Calibration and inherited transforms follow the current cursor even within a depth
delivery interval. RGB registration instead resolves the camera and image affine at
the original depth sample, so moving calibration cannot pair unrelated source frames.
For converted recordings, the default timeline preference is `frame`, `recording`,
`message_log_time` (MCAP), `log_time`, then another temporal timeline; explicit timeline requests override it.

Registered color uses an immutable `IMG ` dependency in `resource_blob_ids`, with
`color_blob_id`, `color_sample_time`, `color_depth_sample_time`, `color_max_delta_ns`
and `color_entity_path`. It requires an unambiguous matching resolved pinhole,
source dimensions and image affine. The server selects the nearest original RGB row
to the chosen depth row within 34 ms (earlier wins ties); the independently sampled
camera panel is not the registration clock. Missing registration produces
`color_registration_reason` and the cloud uses its colormap. During playback Unity
keeps one completed depth/color/calibration snapshot plus one bounded pending pair
per presentation, promoting only when both GPU resources are complete. Explicit
seeks discard obsolete work. The 16 MiB depth arena reserves room for panel, requested, in-flight and completed resources;
source reductions remain visible. Registered clouds follow the lower of the depth and image class caps; scalar panels keep the depth cap. Color resources share the image texture cache.

All 12 pinned colormaps share one cloud/panel shader implementation: Grayscale,
Inferno, Magma, Plasma, Turbo, Viridis, CyanToYellow, Spectral, Twilight, RvizMap,
RvizCostmap and Costmap (IDs 1–12). Palette alpha and pinned sRGB-to-linear transfer
are preserved without artificial lighting. GPU goldens execute the original pinned
WGSL on Metal; fixtures and provenance are in `tests/fixtures/colormaps`.

`IMG ` payload: uint16 width, height; uint8 format, uint8 colorspace (1 = sRGB), two zero reserved bytes, then the body. Dimensions are 1–4,096 and pixels are 1–921,600. Format 4 is straight-alpha RGBA8, row-major from the top left, with exact length `8 + 4*width*height`. Format 1 is a JPEG container and format 2 is a PNG container; the body is the container, length `8 + container`, at most 4 MiB, and the JPEG SOF or PNG IHDR dimensions must match the header. Legacy readers reject format 3 (R8) and other formats, other color spaces and nonzero reserved bytes. Negotiated minor-1 tensor slices additionally permit scalar format 5 with colorspace 0, as specified below. `blob_id` still hashes the FourCC plus this whole payload, prefix included. Shared fixtures: [tests/fixtures/images.json](tests/fixtures/images.json) and [tests/fixtures/encoded-images.json](tests/fixtures/encoded-images.json).

Raw U8 `Image` with L, RGB or RGBA color model uses `kind:"image"`, exactly one IMG blob and pixel density counts. Params include `resolution:[w,h]`, `source_resolution:[w,h]`, `sample_time`, `opacity` (0–1), `filter` (1 = nearest), and `entity_path`. Source buffers must have an exact length, each dimension at most 16,384 and at most 64 MiB. L expands to RGB; missing alpha is opaque. Unchanged RGBA dimensions preserve every source byte. Reduction partitions source pixels into integer boxes and averages alpha-weighted sRGB channels and alpha, retaining the full image extent. This is an initial box reducer, not a linear-light area filter. The shared sampling grid handles static images, first appearance, flat/recursive clears and reverse scrubs. Source/delivered counts and `scene.decimated` identify reductions.

At most 16 supported image panels may be visible. `max_image_px` controls each image's reduction. The sum of delivered camera-image pixels and mesh-texture pixels must fit `max_texture_px`; the server rejects an insufficient total budget transactionally and asks for a lower per-image budget. It does not yet redistribute a total texture budget automatically. Pixel counts are conservative when multiple entities share a blob.

Unity's ImagePanelRenderer owns a 16,777,216-pixel GPU texture LRU, separate from GpuResidency's geometry buffers. It stages whole rows through a small sRGB RGBA32 Texture2D and copies them into an sRGB RenderTexture. Partial textures remain hidden; complete textures and scene facts survive hide/reopen. Each panel preserves aspect ratio, flips top-down wire rows for UI coordinates, applies logged opacity and follows the workspace's position/yaw/fade at a readable world size. Legacy sessions use two columns above geometry; negotiated auto-layout uses blueprint rectangles. With `multi_view`, camera panels have independent view subscriptions and source membership while sharing the replay cursor and immutable resources. Normalized blueprint rectangles place panels; local source controls can hide/focus them.

During replay, each image source retains at most one in-flight decode/upload instead of restarting it on every newer snapshot. Intermediate requests are dropped; after completion the renderer starts the latest available frame. The previous complete texture remains visible until replacement and is pinned with active work within the shared texture LRU. `Get(blob_id)` always means that exact completed blob; `PresentedBlobId(view/source key)` identifies what is actually displayed. Fallback geometry uses the retained frame's calibrated snapshot; an exact current blob follows current transforms. Captions identify the displayed sample while a newer frame uploads. Pause and explicit seek cancellation clear obsolete work so paused output resolves exact requested identities. Four reusable row-staging textures hold at most 4 MiB, included with decoded reservations in reported staging bytes. This prevents upload starvation while retaining the upload-byte and main-thread time limits; it does not establish headset throughput.

Uploads across the six classes total at most 6 MiB/frame (PNTS 1 MiB; INST/LINE/MESH/DPTH 256 KiB each; IMG 4 MiB). Manipulation uses 1,856 KiB/frame: PNTS 512 KiB, INST/LINE/MESH 64 KiB each, DPTH 128 KiB and IMG 1 MiB. The PNTS share still fits one maximum-sized tile. Texture allocation, staging overhead and native GPU copies require headset performance measurements; the limits account for pixel payload bytes, not measured CPU/GPU time.

`EncodedImage` with media type `image/jpeg` or `image/png` uses the same `kind:"image"` panels. A missing media type is accepted only when the container itself is JPEG (`FF D8` plus a SOF segment) or PNG (8-byte signature plus IHDR). Any other media type, or a type that disagrees with the container, is `kind:"unsupported"` with `params.reason`. Containers that fit the pixel budget and 4 MiB pass through unchanged (`params.density_method` is `encoded pass-through`). Larger images are decoded, reduced with the integer-box premultiplied average, and re-encoded: opaque results become baseline JPEG and results that still have non-opaque alpha become PNG. That re-encode sets `params.density_method` to `integer box average of premultiplied sRGB channels`, plus `jpeg` or `png`. A nonzero `draw_order` keeps the image and records that draw order is not applied. The client decodes JPEG/PNG through a native libjpeg-turbo/libpng C ABI on one background worker. At most two jobs wait; reserved decoded output plus completed staging stays within 16 MiB. Compressed inputs retain bounded cache references. Obsolete results are discarded on scrub/reset. A failed unchanged blob is terminal for the session and counts as settled, with an entity-specific presenter diagnostic; it never becomes a ready texture. Missing native support is an explicit capability error. Valid entities continue rendering. Main-thread image application uses the shared 4 MiB normal/1 MiB manipulation allowances and checks a configurable 1 ms deadline before allocation and each pooled row chunk (at most 1 MiB). Zero bytes allocate/upload nothing on the GPU. A driver call already in progress cannot be preempted by this deadline. Decode/apply times, reserved staging bytes, waiting jobs and uploaded bytes are exposed by the renderer. Output buffers and encoded resource references are released after complete upload.

An image logged on or under a usable pinhole keeps that panel and also gets `params.camera_path` plus `params.image_plane`, four xyz corners. The corners are the frustum rectangle: pixels `(0,0)`, `(w,0)`, `(w,h)`, `(0,h)` at the ancestor's logged resolution and image-plane distance, using the same integer-pixel `world()` pose as the frustum. They follow the pinhole at the paused cursor. The texture follows the image sample. A cleared image hides the plane with the panel. No ancestor leaves the standalone panel unchanged. Skew, nested pinholes and a 2D transform below the camera keep the panel, set `params.reason`, and do not invent a plane. `Pinhole` together with `Image` or `EncodedImage` on one entity shares calibration and source identity; negotiated attachments carry multiple representations without inventing source IDs.

Unity draws one unlit double-sided quad from the panel's completed texture. The top image row lies on the `(0,0)–(w,0)` edge. Nearest filtering remains the only implemented filter. Quad coverage is texture alpha times logged image opacity times workspace opacity. Depth writes remain enabled, blending is disabled, and MSAA alpha-to-coverage matches the geometry path; zero coverage explicitly discards. An incomplete texture hides the quad. The four corners are included in the workspace fit. The floating panel still exists. A depth cloud that shares the camera samples this texture at its source pixel. Headset placement of the plane and of the registered cloud is unmeasured.

Other numeric/YUV/Bayer images, segmentation, non-nearest filters and image overlays remain pending. Logged 3D transforms do not replace this pinhole rectangle. Unsupported raw formats produce explicit diagnostics.

Unsupported archetypes appear as `kind:"unsupported"`, with no blobs and `params.entity_path`, `params.archetypes`, and `params.reason`. If a point entity also contains an unsupported archetype, it keeps its point data and includes `params.reason` and `params.unsupported_archetypes`; its entity index remains unique. Metadata-only recording, transform and view-coordinate entities do not create cards. Visibility of diagnostics follows latest-at component availability. Unsupported custom components without archetype descriptors remain pending. Point visibility honors flat and recursive `Clear` operations at the actual cursor, independently of the rate grid. A newly appearing entity uses its first available row; after a clear, it uses its first post-clear row until the next grid boundary. Those choices are deterministic across repeated scrubs. Static points retain the pinned Rerun query engine's precedence over temporal rows and clears.

## M2 payload readers

Rust and portable C# implement the following unchanged brief layouts with minor 0
and envelope flags 0. INST and SERS now support source extraction, delivery and Unity presentation for the Go2 subset; POSE supplies shared source-local affine instances for points, meshes, assets and primitives.
The session caches validated INST, POSE and SERS frames. Negotiated VSMP samples
enter bounded decoder input queues and are never retained in the immutable blob cache.
Existing minor-0 PNTS, LINE, MESH, DPTH and IMG bytes/goldens are unchanged. Changed layouts require negotiated minor 1, with explicit optional-field flags described here.

| FourCC | Payload, little endian |
| --- | --- |
| INST | `u8 primitive`, three zero padding bytes, `u32 n`, then n records of `f32 pos[3], quat_xyzw[4], scale[3], u8 rgba[4]` (44 bytes) |
| POSE | `u32 n`, then n records of `f32 pos[3], quat_xyzw[4], scale[3]` (40 bytes) |
| SERS | `u32 view_id, n_series`; each series has `u32 series_idx, n, flags`, `i64 t[n]`, `f32 min[n], max[n]`, and when flag bit 0 is set `f32 band_lo[n], band_hi[n]` |
| VSMP | `u32 stream_id`, `u8 codec, keyframe`, two zero padding bytes, `i64 source_pts`, nonempty encoded sample bytes |

Primitive codes: 0 box, 1 ellipsoid, 2 capsule, 3 cylinder, 4 cone. Codec codes:
0 H.264 Annex-B, 1 H.265 Annex-B, 2 AV1 OBU. PTS uses source stream timebase;
the future stream descriptor must provide that timebase before decoding. Framing
validation does not validate codec bitstreams. Zero poses/instances/series counts
are valid empty payloads. All sizes are checked against the 64 MiB payload cap
before allocation. Poses require finite fields and unit quaternions (squared norm
tolerance 0.001); zero and negative scales are valid. SERS requires unique series
IDs within a payload, nondecreasing i64 times, finite ordered envelopes and bands,
known flags and exact array lengths. Payloads with trailing bytes are rejected
except VSMP, whose remainder is the sample by definition.

`SceneState.Entities` is keyed by `PresentationKey(view_id, entity_idx)`. Two views
may reference the same source entity and blob; duplicate keys within one view are
rejected atomically. Image panels and depth draw buffers use this key, while decoded
images, textures and immutable blobs retain shared content identities. Server subscriptions expose the negotiated source-derived views; legacy sessions retain view 0.

Updating Mesh3D now samples on the deterministic mesh grid (default 2 Hz,
`rates.meshes` may lower it to 1 Hz). LineStrips3D and wire Boxes3D use `rates.points`.
Each carries sampled time, estimated source/delivered rates and reduction reporting.
Current-cursor visibility and Rerun clears gate sampled geometry; the first row
following a clear appears before the next regular boundary. Static geometry keeps
precedence and source/delivered rate zero. Cursor transforms remain exact paused
queries pending the separate transform-class cap implementation.

Minor-1 `INST` uses byte 1 of its 8-byte prefix as a screen-space flag (0 or 1); bytes 2–3 remain zero. With flag 1, X/Y scales are UI-point radii and Z is the full arrow length. The server emits this extension only at minor 1. Primitive codes and 44-byte records stay unchanged; legacy byte 1 is always zero. GPU instance counts, residency and uploads are bounded, with source/delivered counts exposed in scene density.

Minor-1 `SERS` adds series flag bit 1 for gaps. After any band arrays, append `u8 break_before[n]`, each 0 or 1. A true value prevents connecting the previous sample to that bucket. Minor 0 rejects this bit; bit 0 remains the unchanged uncertainty-band layout. Min/max reduction queries the requested visible window using pixel buckets, retains actual recorded scalar values and exact timestamps, and reports source channel identity in scene params. Unavailable/cleared values create gaps rather than an invented zero or bridge. Recorded command-velocity channels stay distinct from odometry-derived quantities. The current portable plot displays the envelope, axes, series metadata and replay cursor; general later-milestone plot archetypes remain separate.

## Negotiated recorded video

Minor 1 plus `video_streams` enables native video delivery. `hello_request.decoders`
contains available `h264`, `h265`, `av1`, `vp8`, `vp9` decoders. The client probes
actual Editor/Android decoder availability. `max_video_streams` defaults to two
(0–8), and `max_video_px` defaults to 921,600 (at most 2,304,000 for the explicit
authentic HD verification configuration). Incompatible codecs, dimensions, excess
streams or a reported decoder failure use marked JPEG image panels at
`video_transcoded` (default 5 Hz, bounded by `min_rates`). Decoding happens outside
the source lock, with one host job at a time and bounded output/cache residency.

One source entity owns a decoder shared across its view instances. A fresh positive
stream ID starts each seek/source generation; IDs are never reused in a connection.
`video_stream` precedes its samples and includes `stream_id`, `entity_idx`, `view_id`,
`codec`, `width`, `height`, `timescale`, `pts_origin`, `target_pts`, `csd0`, `csd1`,
`color_matrix` and nullable `full_range`. Codec initialization is decoder-ready
Annex-B/OBU data. Native PTS ticks remain exact signed integers; timescale zero
explicitly means sequence ticks without an invented frame rate. MP4 samples retain
decode order and original distinct DTS/PTS. Source row timestamps are mapped from
the selected UI timeline to the recorded native timestamp clock when present.

`VSMP` retains its existing 16-byte payload prefix. Minor-0 codec IDs 0/1/2 remain
H264/H265/AV1; minor 1 adds VP8=3 and VP9=4. Envelope flags remain zero. The envelope
blob ID is `(stream_id << 32) | ordinal`, starting at ordinal one. Each generation
starts with the preceding keyframe. `video_target {stream_id,target_pts}` moves the
exact selected source frame during forward playback without resetting the decoder.
Select the last source PTS at or before the cursor; hold bounded future output and
never present future sensor data on a paused seek. `video_end` follows the last
encoded packet, and the client flushes the decoder only after queued input drains.
`video_stop` cancels the generation; late packets/acknowledgements cannot revive it.

Transport admits at most 32 unconsumed samples and 8 MiB per decoder. The decoder
acknowledges actual encoded-input consumption with
`video_ack {stream_id,sample_id}`; receipt alone never grants credit. The client
pumps acknowledgements while paused. `video_failed {stream_id,entity_idx,reason}`
can demote only the current owned generation to JPEG fallback. Malformed or stale
failure reports cannot demote another source or replacement generation.

Editor FFmpeg and Android MediaCodec use the same bounded decoder interface. Three
leased Y/UV output slots apply backpressure; crop/row/pixel strides are packed into
persistent R8/RG8 texture uploads. BT.601/709 full/limited metadata is authoritative.
Absent color metadata visibly infers BT.601 limited, matching the pinned host
decoder's input interpretation; source pixels and inference are independently
verified. Video uploads share the workspace byte allowance with other classes.

Independent wire fixtures, ABI details and malformed records:
[video-streams](tests/fixtures/video-streams/ABI.md). Authentic acceptance uses
`scripts/verify-video-replay.py` plus Unity captures and the native backend tests.
An AAR or APK establishes packaging; physical decoding, stereo and throughput remain
hardware gates.

## Grids, canonical meshes and source labels

Protocol minor 1 adds presentation metadata without changing legacy MESH/IMG/LINE
payloads. `grid_map` references IMG textures; params contain `tiles` with
`blob_id`, four root-space `quad` corners and `[u0,v0,u1,v1]` `uv_rect` for cropped
halo filtering. Opacity, draw order, min/mag filtering, source/delivered resolution
and allocated/reserved texture pixels remain explicit. Dynamic rasters reserve
both old/new epochs in the aggregate texture budget. Categorical data uses nearest
sampling; continuous reductions use premultiplied area filtering. Source pose and
cell calibration determine the quad; draw order does not translate source geometry.

`voxel_grid` references canonical MESH resources and params `root_from_grid`
(column-major 3×4 affine), positive `voxel_size[3]`, and `bricks` records with
`blob_id` and signed integer `coordinate[3]`. Each brick covers 32³ grid cells;
placement is applied per draw, allowing identical geometry to share one immutable
blob across coordinates and views. `bounds_min/max` declare root-space bounds.
Changed or removed cells invalidate affected neighboring brick halos; replacement
scenes remove absent draws. Whole-cell power-of-two coarsening shares the triangle
budget with ordinary meshes and raster quads. Admission preserves every source's
minimum presence, then favors static geometry. Impossible caps reject atomically.
Minor-0 sessions receive an explicit unavailable-presentation diagnostic.

A `mesh` part may provide `mesh_draws:[{blob_id,root_from_mesh}]`, using the same
column-major 3×4 affine convention. Every draw must reference a declared MESH;
canonical bytes remain unchanged when a node or recording frame moves. Missing
`mesh_draws` preserves legacy identity placement of world-space meshes. Optional
root-space bounds are paired, finite and validated against transformed resources.
Rank-two flattened surfaces remain meaningful; rank-zero/one draws have no visible
triangle area. Local GLB/glTF, OBJ/MTL and STL assets retain materials and node poses.
Mesh simplification preserves topology and attribute seams; a cap that cannot be
met without deleting a source boundary fails transactionally. Per-scene unique
mesh payload residency is capped at 64 MiB.

Each ScenePart may contain `labels` records with `anchor[3]` in root coordinates,
UTF-8 `text`, `rgba[4]`, nullable positive `height_world`, and `source_instance`.
The `labels` part keeps independent sample/rate metadata beside geometry, and
`skeleton` uses the existing LINE payload for inherited keypoint connections.
At most 4,096 candidates, 4 KiB per source string and 1 MiB of source text enter a
scene. `budgets.max_labels` is 1–200 (default 200); `scene.max_labels` confirms the
accepted value. The client selects nearest labels in displayed world space,
recycles at most 200 TMP objects, renders plain source text with at most 256 visible
characters/four explicit lines, and retains full bounded source text. Source
heights follow recording scale; ordinary annotation chips use a legible room-space
height. Inherited annotation colors and original source/view/instance identity
remain attached through seeking, hiding and clear operations.


## Live-source and recorded-panel extensions

Minor 1 clients request `live` explicitly. It is acknowledged only for a continuous
source (`--connect` or loopback `--serve`), and adds `follow_live` to the supported
time modes. `time_request {mode:"follow_live"}` selects the newest exact source time.
Manual time/timeline requests, stepping and ordinary playback leave follow-live;
only an explicit follow request enables it again. Paused clients receive source
metadata without replacing the displayed scene or decoder configuration.

`source_state` carries `source_id`, monotonic `revision`, `state`
(`connecting`, `streaming`, `reconnecting`, `closed`, `failed`, `resync_required`),
`transport_ready`, nullable `reason` and nullable `upstream_history_complete`.
Transport availability does not imply that upstream historical data is complete.
`recording_update` carries the active `store_id`, source revision, complete bounded
`timelines` and `entities` catalogs, sticky `history_truncated`, and history completeness.
It updates metadata without recording reactivation. Source entity indices are stable
across appended paths, sessions and views. Presentation identity remains `(view_id,entity_idx)`.
Dirty delivery is transactional and per presentation/class; failed admission retains
pending work and previous complete resources. Recorded-file grid sampling is unchanged.

Minor 1 clients may request `rich_series` together with `multi_view`. SERS flag bit 2
(value 4) adds `f32 values[n]` after optional uncertainty arrays and before optional
`break_before[n]`. These are source aggregation representatives, independent of the
min/max envelope. Minor 0 rejects this flag. Scene `channels` metadata identifies
source entity, column, units and recorded line/point styling. Measurement variance
is displayed as ±sigma after the recorded aggregation. Queries retain exact i64
timestamps and bound results by visible-window pixel buckets.

`textlog_request` identifies `store_id`, `timeline`, `view_id`, `request_id`, cursor
`t`, `limit` (1–256), optional `before`/`after` keyset cursor, severity and text filters.
Only subscribed recorded log views can be queried. `textlog` echoes source/view/request
identity and returns `rows`, `has_before`, `has_after`, `source_count`, `truncated_rows`.
Each row contains `t`, original `row_id`, `entity_idx`, `entity_path`, `text`, `level`,
nullable `rgba`, `truncated`. Keyset cursors contain only `t`, `row_id`, `entity_idx`.
Pinned Rerun row identifiers use `row_` followed by 32 hex digits; clients also accept
the raw 32-digit form. Pages are limited to 256 rows/1 MiB; stale request responses
cannot replace a newer page. Text documents use bounded source text/media type and
clear-aware latest queries; Markdown is a safe local presentation subset.

Canonical mesh draw metadata may additionally retain `source_root_from_geometry`
and `source_geometry_from_mesh` for placement-only refresh without inverting an
old transform. Ordinary unposed rendering still uses `root_from_mesh`. The existing
`root_from_geometry`/`geometry_from_mesh` draw pair remains coupled to an explicitly
declared POSE resource; source decomposition alone does not imply instancing.

## Client measured-load feedback

The Unity load governor reads fresh CPU work and GPU frame timings against the
active XR display refresh period while playing/following, visible and settled.
Present waits are excluded from CPU pressure. Missing, zero, stale or unsupported
GPU timings never imply headroom. It samples at most twice per second, smooths over
1.5 seconds, requires two seconds above 108% to lower active dynamic class caps by
20%, and ten seconds below 70% to restore one Hz toward the user's requested caps.
Minimum rates and static data retain precedence. Requests are separated by at least
three seconds, with one transport send outstanding; acknowledgements come only
from authoritative scene metadata. Rejection/timeout backs off. A reduction places
a warning on the first visible timeline-status line; recovery clears it.

Known transactional errors (`request_failed`, `textlog_request_failed`,
`application_memory_limit`, `live_delivery_pending`, `live_memory_pending`) raise
typed `ControlRequestException` in the portable client. The Unity receive loop
reports them and continues with its last accepted scene. Malformed payloads and
unknown protocol errors remain fatal. This does not change binary wire layouts.

The authentic Go2 load-feedback check injects pressure explicitly and verifies real
control transactions, acknowledgement, warning rendering, recovery, manual caps,
stable membership/cursor and successful requests following rejection. It establishes
software behavior; physical XR timing availability and throughput remain unverified.




## Volume3D and time-varying scalar volumes

The `volumes` hello extension enables a `volume` spatial presentation with one shared `VOLM` blob. `volume_f16` additionally requires negotiated minor1 and preserves original IEEE754 binary16 samples. Legacy minor0 format1 bytes/layout are unchanged; this normalizedU16 compatibility representation can discard signed/nonfinite/out-of-range scalar information and reports the reduction. The pinned component fallback gamma is1.0 (the upstream archetype prose differs).

VOLM prefix36bytes: u16 width,height,depth;u8 format,colormap;f32 voxel_size[3];f32 value_range[2];f32 gamma;f32 optical_density;then original row-major[z,y,x] u16 values and zero4-byte alignment padding. Values begin at payload36/frame60. Format1 means normalizedU16;format2 means original f16 bits. Width/height/depth are nonzero, count<=16,777,216; finite positive voxel spacing/gamma, finite range (legacy format1 requires increasing endpoints; raw format2 preserves equal/descending ranges and their pinned transparent result), finite nonnegative density and palette1..12 are validated.

`params.world_from_volume` is a full invertible column-major4x4 unit-volume-to-root affine, including original physical extent and the first InstancePoses3D transform. Reflection, shear and anisotropic calibration remain valid. `entity_from_volume` stores local f64 3x4 calibration without W/poses for transform-only updates; it is never reconstructed by inverting W. `source_dimensions`, `source_voxels`, rates, sampled time and nullable original values-row time distinguish static sources and actual temporal epochs. Bounds support linked focus.

Budgets: `max_volume_voxels`1..16,777,216;`max_volume_edge`1..16,384 (negotiated device limit);`max_volume_gpu_bytes`8..128MiB;`volume_storage_bytes_per_voxel`2 or4. Native rawF16 trilinear random-write storage costs2 only when supported; R32 fallback and legacy format1 cost4. The GPU volume budget includes shared4MiB bounded staging. Class rate `volumes` is1..2Hz, minimum-rate validation remains transactional. `scene.volume_gpu_bytes` acknowledges the current admitted ceiling.

Admission is aggregate and static-first. Shared immutable sources count once across views, dynamic epochs reserve overlap, and explicit old epochs including static budget-resize epochs remain charged before conversion. Impossible presence/budgets are rejected before publication. Fractional3D box reduction preserves original physical bounds; density/rate badges report reductions. Live transform-only updates reuse the presented scalar blob at the transforms cap, while scalar conversion remains capped2Hz. The bounded converted-volume cache participates in shared live memory accounting and is evicted before recorded history.

Client GPU uploads copy bounded regions via raw staging buffer+compute into a3D texture; Texture3D.Apply is not used. Actual transfers consume the shared6MiB normal/2MiB manipulation allowance. Partial volumes remain unpublished. Forward playback keeps the last completed scalar/affine snapshot while a pinned next epoch receives bytes/uploads. Explicit paused seeks cancel stale work. Rendering uses pinned palettes/gamma/Beer-Lambert transfer, premultiplied alpha, opaque-depth termination and at most128 steps (64 while manipulating). Physical headset stereo/throughput remain hardware gates.

## Recorded blueprint workspaces

Negotiate `recorded_blueprint` with minor 1, `multi_view` and
`entity_attachments` to replay the recording's active/default SDK blueprint.
Blueprint views preserve source IDs, filters, origins, authored settings,
Horizontal/Vertical/Grid/Tabs containers, shares, backgrounds and grid settings.
The source-derived automatic layout remains the fallback when no blueprint exists.
Unsupported view classes remain explicit cards. Original sampled history rows can
share immutable resources while retaining independent per-view placements and
per-sample depth calibration/RGB pairing.

`subscribe_request` retains its `views` array and accepts optional `active_tabs`
(container ID to child index) and `visibility` (view ID to boolean) JSON objects.
Their keys are decimal ID strings. Unknown/duplicate IDs, invalid tabs and budgets
reject the complete transaction. Limits are 64 active views, 8 Spatial3D, 32
Spatial2D, 32 Tensor, 32 TimeSeries and 32 combined text panels; each document view
has at most 64 source sections. Hidden views suppress extraction. Extra Spatial3D
views use bounded 512×384 targets while sharing source GPU resources.

Negotiated `metadata_chunks` transfers large `recording.entities` and
`blueprint.views` inventories without enlarging the 4 MiB control-frame bound:

- `metadata_begin {transfer_id,target,field,count,header}` begins one transfer.
- `metadata_rows {transfer_id,offset,rows}` supplies ordered pages of at most 512 rows.
- `metadata_end {transfer_id}` completes it; only then does the client validate and
  replace the previous complete model.

A transfer is bounded to 65,536 rows and 16 MiB. Mismatched IDs, offsets, totals,
unknown transfer messages and incomplete replacement are rejected. Runtime panel
pools and visible-view admission remain independent of retained catalog metadata.

## Tensor slices

`tensor_slices` requires minor 1 and `multi_view`. Each `tensor_panel` is keyed by
`(view_id, entity_idx)` and references one immutable scalar IMG. The new explicit
format 5 keeps IMG's eight-byte prefix: `u16 width,height; u8 format=5;
u8 colorspace=0; u16 reserved=0`, followed by exactly `width*height` little-endian
f32 samples in top-down row order. Dimensions are 1–4096 with at most 921,600
pixels. Existing minor-0 and other IMG formats remain unchanged; legacy image
readers reject format 5. Nonfinite samples and signed zero retain their bits.
The shader filters scalar values before range normalization, clamping, gamma and
one of the twelve pinned Rerun colormaps.

Tensor metadata includes `dimensions` (size/name), resolved `selection`
(width/height dimension and inversion, dimension-keyed indices, slider dimensions,
source width/height), delivered width/height, `source_dtype`, source row/time,
`static_data`, `value_range`, nullable `value_range_override`, `gamma`, `colormap`
and `filter` (`Nearest`, `Linear`, `Bicubic`). The override remains nullable so a
style-only change does not freeze an automatically changing source range.
Recorded TensorSliceSelection/TensorScalarMapping and per-source Tensor value-range
overrides seed each independent view. More than one present tensor in a recorded
Tensor view yields the pinned viewer's explicit query diagnostic.

`tensor_slice_request {view_id,entity_idx,controls}` sets the complete view-local
controls object: `selection`, `colormap`, `gamma`, `filter`, and nullable
`value_range`. Selection uses optional width/height objects
`{dimension,invert}`, `indices` with decimal dimension-string keys, and optional
`sliders`. Display axes must differ; dimensions/indices must fit the current shape.
A supplied range needs distinct finite f32 endpoints; gamma is 0.01–100.
Invalid requests return `request_failed` and preserve the accepted scene/settings.

All eleven SDK numeric families are supported. In-budget slices narrow directly to
GPU f32; reductions use finite fractional-area scalar means. Aggregate admission
precedes conversion, gives static sources precedence, shares identical slices and
reserves old/pending epochs. Scalar GPU buffers are separately bounded to 16 MiB;
per-frame uploads are at most 1 MiB within the workspace's shared upload allowance.
A playing view retains its last complete slice while a pinned replacement uploads;
exact seeks cancel obsolete input. Four recycled dimension-slider controls page
through all non-displayed dimensions. Axes/inversion, palette, filter, gamma and
range controls use the existing nearest-panel pointer path.


### Negotiated GaussianSplats3D (`splats`)

The optional `splats` extension enables `kind:"splats"` and the minor-0 `SPLT`
layout below. Existing minor-0 payloads and all other minor-1 extensions are
unchanged. Without negotiation, sources remain explicit diagnostic cards.

All offsets below exclude the 24-byte common header. The 56-byte prefix is
`min:f32[3], max:f32[3], quantization:f32[3], count:u32, flags:u32,
radius:f32=0, degree:u32, reserved:u32=0`. Quantization is
`(max-min)/65535`; `count` is1..65536, degree0..3. Flags are8 when degree>0,
otherwise0. Records are24 bytes: `position:u16[3], zero:u16, sigma:f16[3],
zero:u16, rotation:u32, rgba:u8[4]`. Sigma is nonnegative source standard
 deviation. Rotation uses smallest-three10-bit components plus a two-bit omitted
largest-component index; the omitted component is nonnegative. The compact SH
array follows all records: per splat3/8/15 RGB f16 triples for degree1/2/3,
respectively, excluding DC. Degree0 has no SH. Only final payload padding to4
bytes is allowed, and all padding must be zero. Nonfinite bounds, sigma or SH,
impossible rotation encodings, unknown flags, inconsistent sizes and truncation
are rejected before publication.

Ordered `blob_ids` form one source directory (at most16 tiles/1M retained
splats), shared immutably across views. `world_from_splats` is an array of
column-major affine4x4 matrices. Metadata includes source/delivered/rendered
counts, source/delivered degree, raw local/exact transformed bounds, robust
source-interest fit bounds, source sample time, rates and density method.
`rendered_splats=delivered_splats*pose_count` for each presentation. Degree0
supports rank-deficient affine covariance; nonzero SH needs an invertible
object-space camera direction. Valid pose peers survive an invalid SH pose.

Hello/budget controls accept `max_splats`1..1000000 (default1M),
`max_splat_sh_degree`0..3 (default0), `max_splat_gpu_bytes`8..256MiB
(default256MiB ceiling; buffers allocated lazily), and class rate `splats`1..5Hz.
Admission counts every visible pose/view copy, immutable geometry once, sort
arenas and double-buffered affines, directory overhead and old/new epoch overlap.
Static sources take precedence; every admitted dynamic source retains a
representative density or the transaction fails with the prior scene intact.
The density/SH UI displays acknowledged class caps, never an unconfirmed value.

`splat_view_request` supplies a finite column-major `view_from_root:f64[16]`,
positive `focal:f64[2]` and `tan_half_fov:f64[2]`. Selection ranks peak opacity
by projected ellipse area through all source affine copies, then spatially tiles
stable retained source indices. Without a published camera, the explicitly
badged fallback is opacity times source covariance volume. Original source
coordinates/SH are preserved for retained records; position/f16/quaternion wire
quantization is explicit. Server density selection is separate from per-frame
GPU far-to-near stable radix sorting across every tile and pose of each source
presentation. Independent source clouds follow the pinned viewer object-order
composition. Alpha and EWA/SH math match the pinned WGSL oracle.

Uploads use a fixed1MiB CPU staging pool and actual bounded buffer-region
transfers, sharing the normal6MiB/manipulation2MiB aggregate allowance with
other renderers. Playback retains the last completed source and its affine
snapshot while a pinned pending source arrives/uploads; paused seeks cancel
obsolete work. Source failures release prearrival pins; clears remove draws and
sort arenas; immutable completed geometry remains bounded by LRU residency.
Sorting/throughput/stereo execution on the headset remain physical hardware gates.

## Graph panels (`graph_panels`, minor 1)

Negotiate `graph_panels` with `multi_view` and minor 1. Graphs use an atomic scene
part (`kind:"graph"`, empty binary-resource arrays), with the complete graph in
`params.graph`. They do not send a separate asynchronous `graph` message: source
queries, layout progress, seeks and clears commit with the same scene transaction.
Legacy clients retain explicit unsupported cards. `rates.graphs` is an integer
between the negotiated minimum and 5 Hz. Source updates and derived layout progress
share this clock. Paused, unsettled graphs can progress; hidden or settled graphs
stop. A derived tick advances cached topology, preserving its original source times.

`params.graph` contains:

- `version:1`, unsigned `revision`, Boolean `settled`;
- `nodes`: `{entity_idx,instance,id,label,position:[x,y],rgba:[r,g,b,a],radius,
  fixed,implicit,interactive}`. IDs are scoped by original source entity; label may
  be null. Implicit endpoints retain their source identity. Positions are finite
  layout coordinates, with original fixed positions preserved;
- `edges`: `{entity_idx,instance,source,target,directed}`. Endpoints are zero-based
  indices into this snapshot's node array and belong to the same source entity.
  Parallel, self and directed edges remain distinct original instances;
- `sample_times`: canonical source-entity integer keys mapped to exact signed-i64
  source times, or null for static data;
- optional `background:[r,g,b,a]` and `visual_bounds:[min_x,max_x,min_y,max_y]`.

Per panel admission is 2,048 nodes, 1,536 edges and 256 KiB of UTF-8 IDs/labels.
IDs have 1–1,024 bytes; labels have at most 4,096 bytes. A session admits at most
16 active graph views and 2 MiB of complete graph JSON. The entire candidate is
validated before scene replacement. Invalid IDs, missing/cross-source endpoints,
nonfinite numbers and exhausted budgets preserve the previous scene. Over-budget
sources report a bound diagnostic rather than truncating source identities silently.
Immutable source IDs are shared across
views; layout, styling and presentation remain per view. The client recycles at
most 64 labels and a bounded mesh per panel. Source selection retains original
entity/instance provenance.

## Negotiated source selection and entity rate controls

The optional `selection` extension adds JSON controls; minor-0 and minor-1 binary
payload layouts remain unchanged. Geometry hits identify the completed delivered
resource, not an original source array index.

```json
{"type":"select_request","request_id":1,"offer_id":123,"view_id":0,"entity_idx":7,"entity_path":"/world/lidar","space_origin":"/world","sample_time":123,"hit":{"kind":"point","primitive_index":17,"pose_index":0,"blob_id":42,"pos":[1,2,3]}}
{"type":"rate_request","request_id":2,"entity_idx":7,"rate_class":"points","hz":2}
```

`request_id` and `blob_id` preserve full unsigned 64-bit precision; source time is
signed 64-bit. `pos` contains three finite coordinates in **the recorded
`view.space_origin` local frame, in its recorded basis and units**. Unity placement,
workspace scale and display handedness have been removed. This is distinct from
the hit entity's local frame. A spatial hit requires subscribed visible Spatial3D
membership, an interactive valid view origin, an authenticated offered blob, and
bounded primitive/pose indices. Kinds are `point`, `depth`, `line`, `mesh`, `voxel`.
The source validates identity/membership and delivered resource bounds; it does
not claim to reproduce the GPU intersection on the server.

A source-only inspector request uses `hit:null`, with optional `rate_class`; no
spatial position is invented. Graph nodes/edges resolve their actual source
identity within the rendered graph membership. `selection` responses echo the
request and source identity, `space_origin`, `timeline`, `t`, nullable `hit`,
`components`, `truncated`, nullable `rate`, and available `rate_classes`.
Spatial responses also include validated `resolved_space_origin`,
`view_from_root` and optional recorded coordinates metadata. A depth hit can
include authoritative `hit.source_pixel` derived from DPTH source indices or
its recorded stride/origin. Other delivered primitive indices have no implied
original source index. Component inspection therefore returns bounded source
previews (`preview:true`, `instance_index:null`) for multi-instance arrays.
At most 64 components, 8 KiB per row and 64 KiB aggregate are delivered; oversized
or unrepresentable Arrow values become explicit reason cards.

`rate_class` is required for mixed archetypes: `points`, `meshes`, `images`,
`depth`, `transforms`, `video_transcoded`, `volumes`, `splats`, or `graphs`.
`hz` is null (inherit), or an integer from the negotiated minimum through 30.
The desired override is stored separately from the class/adaptive/manual cap.
The effective cap is their minimum, preserving source static precedence and
existing deterministic sample grids. Overrides affect only their source/class,
including graph styles and transcoded video; native compressed video is not
silently relabeled as rate-reduced samples. Without `retained_placements`,
`transforms` controls InstancePoses3D and is visibly labeled **Instance poses**.
With that separately negotiated extension, the same class also schedules each
actual recorded tree transform/calibration source independently, as described below.

The `rate` acknowledgement includes `request_id`, `entity_idx`, `entity_path`,
`rate_class`, desired `hz`, `effective_hz`, and `class_cap`. The client publishes
it after the following scene validates atomically. Budgets and presence checks
apply to the whole candidate scene; rejected requests retain the previous scene
and override state. Recoverable `selection_request_failed` and
`rate_request_failed` errors echo the request ID. Overrides are recording scoped
and limited to 4096 source/class entries.

Picking owns two bounded asynchronous GPU result arenas; cancelled readbacks
retain their resource loans until completion. PNTS queries snapshot the actual
visible indirect counts, and depth queries use the presented LOD and paired
calibration. The mesh collider cache uses a private physics scene, at most 256
entries/2M triangles/256 MiB estimated native+managed storage, and full affine
placements. Transparent mesh texture hits are checked on the GPU, with an
explicit diagnostic if a query crosses more than 32 surfaces. GPU work is
partitioned between frames; timeout/cancellation never publishes a stale hit.
Physical device latency and the brief's one-to-two-frame target remain hardware
acceptance gates until measured.

Spatial selection additionally carries `offer_id`, copied from the exact
presented entity's `selection_offer` scene credential. Completed render snapshots
retain that credential and source cursor while newer frames are staged. Normal
playing/follow-live scene advancement does not cancel an asynchronous pick.
Explicit seek/timeline/recording changes, actual subscription membership or recorded-tab/visibility changes, and local source/view hide,
workspace manipulation, or tracking loss invalidate pending selection publication.

The server retains at most 64 offered epochs and 8 MiB estimated membership
metadata for three seconds; the latest paused epoch remains available until a
replacement or explicit invalidation. Metadata includes the original source/view,
origin transform, resource identities and authenticated primitive/pose counts.
It does not retain a second unbounded copy of binary resources. Even if ordinary
wire history has evicted a blob, its offered identity and captured count validate
a completed GPU hit; original DPTH source-pixel details are included when that
wire remains available. Expired or evicted credentials produce an explicit retry
error. A response echoes `offer_id` and inspects source components at the captured
cursor, while playback continues at its current cursor.

Successful hits are separately retained in a bounded 16-entry table for at most
three seconds, including while paused. A write-back adapter calls
`validated_selection_hit(selection_request_id, offer_id)` and receives a copied
validated source/view/origin/sample/position. It must derive robot coordinates
from that hit rather than trust separately supplied client coordinates. Explicit
invalidation clears both offered epochs and validated hits. The click request
helper therefore supplies `{type:"writeback_request",kind:"click",
selection_request_id,offer_id}`; actuator capability/permission handling remains
owned by the adapter and is not implied by source selection negotiation.


## Independent retained placements (`retained_placements`)

The server enables this extension only when minor 1, `instance_poses`, and
`retained_placements` are all negotiated. Minor 0 and clients that omit this
extension retain their original LINE/INST placement contracts and current-cursor
tree-transform behavior. Binary payload layouts are unchanged.

Each direct Transform3D, Pinhole calibration, or CoordinateFrame source owns its
own deterministic sample grid. Its effective cap is the minimum of the transforms
class cap and that source entity's desired transforms override. It does not inherit
a descendant geometry entity's override. Static source precedence, source-first
presence, minimum rates, and immediate Clear lifetime barriers remain in force.
Styling fields do not drive the tree-transform grid. Matrix multiplication,
reference-frame topology, singular affines, and pinhole traversal follow the
pinned Rerun transform forest; placement is never reconstructed by inverting an
old world matrix.

Spatial source parts expose bounded `params.transform_sources` entries containing
`entity_idx`, `path`, `sample_time` (the selected source query cursor), `source_hz`,
`delivered_hz`, `cap_hz`, desired `hz`, and `static_data`. IDs are original recording
entity IDs. A transform-only ancestor can be inspected and rate-controlled through
its membership in a visible part's source list, even when it has no renderable
representation. Only its actual transforms class is offered. The selection panel
labels that source **Tree transforms**, separately from **Instance poses**; when
both exist their delivery facts are shown separately. Source membership, view,
and offered-scene validation remain mandatory.

A faster placement delivery updates `root_from_geometry`, canonical mesh draw
placement, camera calibration/frusta, depth projection, image planes, image-space
affines, and label anchors while preserving the slower geometry's selected source
row and immutable blobs. Generated primitives whose local poses are baked are
rebuilt from that exact original shape row using the newly selected local poses;
representation may legitimately change between INST and MESH. Pure tree-W changes
preserve their source geometry bytes. Depth reprojection uses the original DPTH
samples/source indices and original paired RGB identity. Label text and anchors
come from their original source rows. An invalid placement hides the presentation
with an explicit diagnostic while retaining bounded immutable ownership; a later
valid placement can restore the same source epoch. Current Clear barriers prevent
restoring an ended lifetime.

Pose cardinality increases can require renewed aggregate admission. Logical
primitive families retain whole first-N source primitives; PNTS reductions query
the original source row; mesh reductions preserve the retained topology and
attributes. Static priority and at least one representable unit per visible
source remain required. Fixed voxel/grid reservations and all view/pose copies
are charged before admission. Truly impossible presence rejects the complete
candidate transaction, preserving the last valid scene and rate state. Density
and reduction diagnostics report the new delivered amount; this is not a new
geometry sample. Resource budgets, upload limits, async picking loans, and
last-complete presentation ownership remain shared with ordinary delivery.

Paging integrations must materialize each direct owner's selected query row and
current Clear ancestry independently of the child geometry page. The exposed
`TransformClockPlan.sources()` is the exact dependency map; source index scopes
and source lifetime tickets must remain alive while the plan runs. Resident-page
timestamps must never be substituted for full-source rate indices.

For explicit no-hit inspection of a tree-transform owner, `component_query_time`
identifies the delivered owner's selected query grid. The response `t` and offered
credentials still identify the captured scene cursor; the two values must not be
conflated. For example, a scene captured at19 with an owner selected at10 previews
that owner's Transform3D components queried at10, even if a newer row exists at19.
The query cursor is not asserted to be an original row timestamp. Static sources
retain their normal static-component semantics. Legacy responses that omit the
field use `t`. An inspection pager calls `selection_query_time(request)` after
membership validation, reserves/loads that exact row under its independent source
loan, then revalidates before publishing. This does not seek or replace playback.

Canonical LINE parts may additionally carry finite nonnegative `radius_scale`,
which is the remaining source-to-root world-radius scale after the first local
POSE has already been baked into LINE data. It uses the pinned geometric mean of
full composed affine-axis lengths: scale(W·P)/scale(P), rather than assuming
scale(W·P)=scale(W)·scale(P) under rotated anisotropic transforms. Workspace scale
is applied separately; screen-space radii ignore this world-radius factor.
Pinhole frusta retain root-space radius semantics. Legacy parts omit the field.

Identical `subscribe_request` membership and recorded layout state are idempotent: they retain offered selection credentials. An actual membership, tab or visibility change invalidates them transactionally.

## Finite-file replay readiness and speculative resources (optional minor1)

Hello extensions `paged_replay` and `replay_prefetch` are additive. No minor0 binary layout changes. A negotiated paged session can authenticate before finite-file indexing completes; no source scene is published until its dependency snapshot is ready.

`replay_state` carries `state` (`loading`, `ready`, `failed`), `mode` (`discovering`, `paged`, `eager`), and `progress`: `phase`, exact unsigned64 `indexed_chunks`, `total_chunks`, `resident_bytes`, `peak_bytes`, boolean `cache_reused`, and optional bounded `reason`. Counts must be ordered (`indexed<=total`, `resident<=peak`). A failed state includes a reason. UI shows preparation independently from cursor playback and keeps the last complete visible epoch while normal playing advances.

Optional `prefetch` carries `store_id`, `timeline`, exact signed64 anchor `t`, and up to16 `resources` of `{blob_id:u64,bytes:u64}`, at most8MiB total. Resources are immutable existing wire frames and are fetched through ordinary `blob_request`; they do not update scene/cursor/subscriptions. Publication is current-first, anchor/source checked, and superseded hints cannot publish. The client bounds speculative CPU cache separately and promotes a matching resource when an authoritative scene references it. Current data always takes priority; source clear/hide/manual seek invalidates obsolete speculative/presentation dependencies.

A multi-view session announces its initial `subscription` after the blueprint and before its first scene, using the same public view IDs as that blueprint. Source switches announce their new initial membership; ordinary cursor updates do not reset it. Internal extraction aliases never appear in subscription controls.

Ordinary paused/repeated/reverse queries retain exact recorded source IDs, native timestamps and payload bytes. Source-generated IDs remain stable across views. Source indexing, page caches, metadata mappings, conversion arenas, retained session models and native/JPEG video job loans share one process memory bound. Page-cache eviction only removes unloaned history; it cannot uncharge an active snapshot or submitted GPU resource. Invalid budget/control/page admission leaves the published model unchanged and sends the existing correlated control error. Automatic playback ticks defer on temporary memory pressure and retry the latest cursor. Conversion admission evicts unloaned history with bounded query headroom; stale prefetch is withdrawn before the next query. Every completed extraction waits for socket commit/discard acknowledgement before another conversion, avoiding three overlapping working sets. The acknowledgement holds only a weak lease reference. Optional wire history is capped independently of the current scene.

## Recorded dataframe tables (optional minor1)

`table_panels` requires `multi_view`. Scene descriptors, strict keyset page controls, original RowId/time provenance, derived-clear labels, static navigation and bounded server/client queues are specified in [TABLE_REPLAY.md](docs/TABLE_REPLAY.md). Table replies remain JSON; existing minor0 binary layouts are unchanged. Static navigation is explicit read-only query context and never inserts source data.

Video continuation dependency pages resolve latest-at dependencies at every
admitted packet's source cursor, including overlapping virtual chunk ranges.
The packet's original indexed RowId remains mandatory. Planner scratch remains
charged through page preparation; ACK queries do not replace the active scene.

Connectivity transport, pairing, source/certificate binding and discovery are
defined in [the connectivity protocol](docs/PROTOCOL_CONNECTIVITY.md). Explicit
loopback WS token connections remain available for local development.

Optional robot delivery, validated goal credentials, XR link groups and explicit
native desktop StoreID mapping are specified in [the controls protocol](docs/PROTOCOL_CONTROLS.md).
The optional advertised `writeback.goal_feedback` policy and read-only correlated
`navigation_pose_request` / `navigation_pose` controls are specified in
[source-bound goal feedback](docs/GOAL_FEEDBACK.md). They do not change binary
layouts or turn a delivery acknowledgement into observed arrival.

### State timelines and bar charts (minor 1 extensions)

`state_timelines` and `bar_charts` are independently negotiated with `multi_view`.
They add scene kinds `states` (class 14) and `bars` (class 15), without changing
any binary payload. Each scene part contains `params.categorical.version = 1`.
Unnegotiated recorded views retain their explicit unsupported cards.

A states panel carries an exact signed-i64 `window`, optional `source_extent`,
`lane_offset`, `total_lanes`, and source `groups`. Groups preserve original
`entity_idx`, `entity_path`, component binding, static status, and original lane
indices. Phases have clipped display `start`/`end`, independent original
`source_start`/`source_end`, and optional content `{value,label,rgba}`. Null content
is a gap, not a fabricated state. Static observations have a null source start
and do not acquire an invented timestamp. Exact time differences are calculated
before float conversion in the renderer. A page delivers up to eight lanes from
at most 16 sources, with 128 source lanes per entity, 32,768 total queried events,
4,096-byte labels and a 2 MiB state-text bound. Duplicate timestamps follow pinned
RowId ordering. Recursive clears, null/empty states, bootstrap rows, the first
following boundary, and first-match StateConfiguration semantics are preserved.
`VisibleTimeRanges` clips source visibility independently of the TimeAxis viewport.

A bars panel carries typed source provenance and reduced chart geometry.
`source_dtype` names the original native tensor type; `source_value_count`,
`source_count`, and `abscissa_truncated` distinguish original values from the
pinned short-abscissa zip behavior. Original source indices are retained for
all delivered bars and pixel-bucket extrema. Display geometry uses f64 after
native scalar conversion; this is not an arbitrary-precision U64/I64 display.
Abscissa is a left edge, signed width broadcasts its final value, and absent
width/abscissa default to one/original indices. Nonfinite bars are counted and
omitted. Arbitrarily ordered/overlapping bars use bounded pixel min/max buckets,
not uniform index decimation. Sources are capped at one million values; the
joint visible-panel allocator shares 32,768 bar vertices across all copies.
`pixel_budget` and `density_method` report reductions. The minimum/maximum bucket
indices always identify delivered original-source extrema. Plot bounds, zero
axes, optional legend and its recorded corner are preserved.

`categorical_view_request` is `{view_id,epoch,controls}`. Controls may contain an
ascending exact-i64 `window` and `lane_offset` for states, or finite ascending
`x_range`/`y_range`, `legend`, and `fit` for bars. A successful request emits
`categorical_view_ack` and the new scene. The epoch identifies the recording,
view, sources and recorded settings; it is not a security credential. Hidden,
unsubscribed, wrong-class, stale-epoch, malformed, and over-budget requests fail
transactionally and leave the previous valid presentation intact. Client
controls coalesce at 10 Hz and retain the prior valid canvas while waiting.
All categorical scene metadata shares a 4 MiB limit and at most eight visible
state/bar panels. Hidden views do not query their source windows.

Active recorded StateVisualizer mappings to raw scalar, Boolean and string
components preserve original entity/lane identities and pinned label conversion.
Without the minor-1 `component_mappings` extension, unsupported selectors,
replacement kinds or multiple instructions produce explicit diagnostics. With
`component_mappings` plus the appropriate state/bar provider and `multi_view`,
original active instruction UUIDs scope independent source lanes/charts. Pinned
Arrow selectors, simultaneous original-source replacements, recorded defaults,
instruction overrides, clear lifetimes and original RowIds/clocks are preserved.
Invalid instructions diagnose their original UUID while valid siblings render.
This capability is scoped to StateTimeline/BarChart; it does not advertise arbitrary
spatial remapping. Pinned unsupported FixedSizeList indexing and annotation targets
remain explicit diagnostics. Binary layouts are unchanged. Typed field contracts,
query/shape limits and source provenance are specified in
[recorded component mappings](docs/COMPONENT_MAPPINGS.md).

The acceptance corpus keeps authentic static Zachary club observations and the
degrees derived from the original adjacency separate from authored transition,
clear, numeric-type and million-bin stress cases. It does not claim empirical
state transitions or authentic million-bin observations. Unity rendering and
signed-package acceptance remain required after portable/source checks.

For a locally issued clock intent, the server echoes the committed group fact as
`link_update` with `local_commit:true`. Its update/revision matches peers. This
updates issuer link metadata only; it does not import navigation, reset command
leases, prepare source pages again, or emit another intent. Remote updates omit
the flag. If present the flag must be boolean; stale revisions remain ignored.

Prepared bar query dependencies: bar chart descriptors may additionally include `source_components`, keyed by component identifier. Each entry carries the resolved native `source_time` (null for static data) and `source_row_id`. These indices preserve dependencies for prepared query invalidation, including changes outside the currently reduced X window. The existing original values provenance and bar geometry fields retain their meanings; binary framing is unchanged. Consumers that do not use prepared queries can ignore the additional metadata.


### Compact headset QR bootstrap

The host status page and terminal now encode `rerun-xr://HOST:PORT/q?c=CAPABILITY&fp=SHA256`.
`CAPABILITY` is a random 128-bit capability scoped to this server run, encoded as
22 unpadded base64url characters. `SHA256` is the existing 256-bit TLS leaf
fingerprint encoded as 43 unpadded base64url characters. The parser also accepts
the equivalent 32/64-character hexadecimal forms. This compact
format omits the long source identity and session token from the optical payload.
It uses the same advertised authority and TLS listener as the WebSocket endpoint.

The scanner validates the fingerprint before sending `POST /pair/qr` over HTTPS,
with JSON `{"code":"HEX_CAPABILITY"}` (the same 128 bits in 32 hexadecimal characters). A valid capability returns `{"uri":"LEGACY_URI"}`;
the client validates the returned endpoint/fingerprint, then uses the existing
source/server identity and bearer-token handshake. Redirects are disabled. Requests
and responses retain the 8192-byte pairing bound, no-store policy, and a shared
30-attempt/minute limit. Capability rotation occurs on server restart; an old or
incorrect capability never releases credentials. The capability is excluded from
credential serialization and must not be logged. No external URL shortener is used.

Legacy full credential QR URIs remain accepted. Computer/PIN pairing is unchanged.
A newer compact QR requires a supporting client; older clients can still pair by PIN.

## Optional assistant HTTP service

The paired TLS listener also accepts `POST /v1/assistant/responses` and
`POST /v1/assistant/query`. Both require `Authorization: Bearer <paired-token>`;
legacy loopback hosts accept their existing run token. The server validates the
paired credential before substituting its private loopback-worker credential.
Provider API keys and worker credentials never enter the client. These routes do
not change the WebSocket replay protocol or grant physical robot control.

Without host `RERUN_XR_ASSISTANT_TOKEN` configuration, authenticated requests return
503 `assistant_not_configured`. The optional worker runs on fixed loopback with
port `RERUN_XR_ASSISTANT_PORT` (9890 default). Redirects/proxies are disabled. Two
active forwards and 2 MiB request/response limits bound admission; worker calls
have a 65-second timeout. Invalid credentials return401, full admission429, and
unavailable/malformed workers502. Missing OpenAI configuration is an explicit503;
registered recording queries do not require an OpenAI key.

The model route accepts only `model,input,tools,context`. Context includes exact
nonnegative integer `source_generation,intent_revision,turn_id,focus_revision`.
The application injects these fields and validates them after every asynchronous
operation. The reply preserves context and full provider output, including tool
call IDs and opaque reasoning items. Model requests cannot override the host
instructions, change the provider URL, or enable hosted execution tools.

The query route accepts `context,recording_id,operation,arguments`. Hosts register
source-bound semantic/playback package pairs explicitly. Closed operations are
`recordings,catalog,coverage,search,inspect,measurement_streams,query_measurements,
analyze`. Source results include `binding:{source_sha256,replay_manifest_sha256,
store_id}` and `semantic_revision`; clients compare these against their active
recording before using evidence. A matching name or source hash does not by
itself authorize an unregistered recording. Unsupported data/operations are
explicit failures, not empty observations. Exact source timestamps are decimal
strings. Command delivery remains distinct from renderer presentation and actual
narrator audio playback.

`POST /v1/assistant/speech` provisions the local speech pack over the same paired
TLS gateway. It does not accept model tools or recording paths. The fixed worker
pack is explicitly configured by `--speech-pack`; its manifest and all inventoried
files are hash-verified before serving. The manifest operation returns its exact
base64 bytes and SHA-256. The chunk operation accepts an exact inventoried `path`,
integer `offset`, and integer `limit` of 1–262144; it returns exact bytes as base64
with the path, offset and total length. The headset validates the pinned manifest,
exact lengths and complete file hashes before atomic installation. Speech inference
remains local, and installed packs work offline. Existing 2 MiB admission and paired
credential substitution apply; this route requires no OpenAI key.
