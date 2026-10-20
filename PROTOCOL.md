# Rerun XR wire protocol — rerun-xr/1

This is the implemented local replay subset of §5 of the [brief](docs/IMPLEMENTATION_BRIEF.md). The Rust and portable C# implementations and the shared binary golden fixture change with this document.

One WebSocket at `/ws` carries one UTF-8 JSON object per text frame, terminated by `\n`. Control requests are limited to 32 KiB. Binary integers and IEEE floats are little endian. JSON `u64` identities and `i64` times must use integer-aware parsers; JavaScript numbers cannot preserve them.

## Connect and control

Start `rerun-xr-server --fixture`, `--robotics-fixture`, `--mesh-fixture`, `--depth-fixture`, `--image-fixture`, `--encoded-image-fixture`, `--camera-image-fixture`, `--rgbd-fixture`, `--depth-formats-fixture`, `--file PATH`, or `--connect URI --snapshot-seconds 3`. Connect mode captures a bounded source snapshot, then disconnects from upstream. The server binds loopback only. The startup token is required; `RERUN_XR_TOKEN` can provide a token of at least 24 characters. Use `adb reverse tcp:8787 tcp:8787` for a physically connected headset.

The first message is `hello_request`:

```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"session-token","ts_client":1234.5,"rates":{"points":10},"min_rates":1,"budgets":{"max_points":8000000}}
```

`hello` returns the echoed client clock and the server Unix clock (seconds), version and explicit capability availability/reasons. Unsupported video, live, writeback, map tiles and viewer sync are unavailable. Then `recordings` lists stores. With exactly one store, the server activates it; otherwise send `recording_request {store_id}`. Activation sends `recording` with timeline names, ranges and playback rates. The current subset accepts paused scrubbing only.

`min_rates` accepts 1–2 Hz, bounded by the mesh class's 2 Hz maximum. Default point/depth/image/mesh caps are 10/5/10/2 Hz. The server rejects requests outside the supported ranges.

| Request | Fields |
| --- | --- |
| `time_request` | Optional `timeline`, `t` (i64 in timeline units), `mode:"paused"`, `speed:1` |
| `budget_request` | Optional `rates.meshes` (integer 1–2 Hz), `rates.points` (integer 1–10 Hz), `rates.depth` (integer 1–5 Hz), `rates.images` (integer 1–10 Hz), each at least `min_rates`; `budgets.max_points` (1–8,000,000), `budgets.max_triangles` (1–2,000,000; default 2,000,000), `budgets.max_depth_px` (1–76,800 per image; default 76,800), `budgets.max_image_px` (1–921,600 per panel; default 921,600), `budgets.max_texture_px` (1–16,777,216 visible image pixels; default 16,777,216) |
| `subscribe_request` | `views:[0]` to show, `views:[]` to hide |
| `blob_request` | `blob_ids:[u64,…]`, at most 256 per request |

Changes are transactional: an invalid cursor or budget emits `error` and retains the previous session state. Client cursors and subscriptions are independent. Authentication failures emit an error and close. No robot adapter is connected.

While view 0 is visible, `blueprint` describes auto view 0 and its `view_coordinates`, `time` states the authoritative cursor, and `scene` replaces the entire visible set. Entities have stable `entity_idx`, `view_id`, `kind`, `blob_ids`, `pos`, `quat`, `scale`, `params`, `rate` and `density`. `scene.decimated` lists reduced entities. `scene.prefetch` is currently empty.

`subscribe_request` returns `subscription {views:[0]}` or `subscription {views:[]}`. With all views hidden, the server skips scene extraction and sends only `time` facts for state changes. It retains the last scene blobs so in-flight requests still work. A hidden view must not be cleared by the client: its SceneState, BlobCache and GPU residency remain intact. Showing it returns the acknowledgement followed by a fresh blueprint/time/scene at the current server cursor. An invalid show request rolls back the visibility change. Duplicate or unknown view IDs are rejected.

Positions are in Rerun root coordinates, including resolved hierarchical transforms. The server never converts axes. `RFU`, for example, maps wire `[x,y,z]` to Unity `[x,z,y]`. Entity poses in the current point subset are identity because the host has already transformed positions. Rates sample a fixed recording-time grid before density reduction. Density allocation retains at least one point for each nonempty entity; an insufficient budget is rejected. Source and delivered quantities are always reported.

## Binary blobs

| Offset | Bytes | Field |
| --- | --- | --- |
| 0 | 4 | ASCII FourCC (`PNTS`, `LINE`, `MESH`, `DPTH`, or `IMG `) |
| 4 | 2 | minor version (0) |
| 6 | 2 | flags (0; compression unavailable) |
| 8 | 8 | blob ID |
| 16 | 4 | entity index (scene references remain authoritative for shared blobs) |
| 20 | 4 | payload byte length (maximum 64 MiB) |

ID is the low 64 bits, interpreted little endian, of BLAKE3(FourCC || payload). Equal IDs identify equal typed payloads. Headers can name the originating entity; consumers resolve ownership using scene references.

`PNTS` payload: float32 min[3], max[3], quantization_scale[3]; uint32 count; uint32 tile_flags (1); float32 uniform_radius. The 48-byte header is followed by count records of uint16 x,y,z,padding (8 bytes), then count RGBA8 colors. World coordinate = min + quantized * scale. Count is 1–16,384. Scale is zero for a degenerate axis. Radius is positive and expressed in world units. Per-point radii, screen-space radii and uniform-color variants are not yet accepted. Tiles are spatial octree leaves with deterministic shuffled point order. Point ingest retains valid positions/colors but reports logged radii, labels, class IDs, keypoint IDs and show-label fields through `params.reason` when ignored. The message identifies the fallback world-space radius 0.01 m, also exposed as `params.radius_fallback_m`; it does not claim those source fields are rendered.

The shared golden fixture is [tests/fixtures/points.json](tests/fixtures/points.json). Both implementations reject truncated frames, unsupported versions/flags/layouts and invalid bounds. The Unity renderer uploads the aligned PNTS payload into persistent raw slots and dequantizes in the vertex shader.

`LINE` payload: uint32 strip_count, point_count, tile_flags; float32 uniform_radius; uint32 strip_start[strip_count+1]; float32 positions[point_count*3]; RGBA8 colors[strip_count]. Flag 4 selects screen-space pixel radius; flag 0 selects world units. No other flags are accepted. Strip starts begin at zero, end at point_count, and each strip contains at least two points. Coordinates and radius must be finite, and radius must be positive. All record sections are aligned to four bytes. Shared fixture: [tests/fixtures/lines.json](tests/fixtures/lines.json).

Line strips and wireframe boxes use `kind:"lines"`. Box corners include per-box center/rotation and hierarchical transforms; edges become LINE strips. Axis-angle and quaternion rotations are accepted separately; ambiguous simultaneous rotations, unsupported fills and varying radii produce diagnostics. Solid/transparent boxes, labels and instance poses remain pending. Auxiliary geometry currently answers exact paused queries; its class rate estimation/caps are pending and `params.rate_reason` states this limitation. Its rate values of zero mean unavailable, not a measured zero-Hz source.

`MESH` payload: uint32 vertex_count, index_count; float32 positions[vertex_count*3]; RGBA8 colors[vertex_count]; uint32 indices[index_count]. This checkpoint requires colors and accepts no normal/UV sections; frame flags remain zero. Counts must be positive, index_count must be divisible by three, every index must be below vertex_count, and positions must be finite. Exact payload length is `8 + 16*vertex_count + 4*index_count`. All sections are four-byte aligned. Shared fixture: [tests/fixtures/meshes.json](tests/fixtures/meshes.json).

Mesh3D uses `kind:"mesh"` and `density.unit:"triangles"`. Indexed and non-indexed triangles are accepted; uniform/per-vertex colors and a uniform albedo factor are baked into RGBA8 (RGB multiplication occurs in linear color space). Hierarchical transforms are baked into positions. Rendering is explicitly unlit and double-sided (`params.rendering`); logged normals are unused. Texture/UV/class-color data and single-sided face modes produce diagnostics. Textured costmaps, mesh picking and instance poses remain pending.

Triangle allocation retains at least one triangle per nonempty mesh and rejects an insufficient budget transactionally. Preview reduction selects evenly spaced source triangles deterministically and compacts referenced vertices; `params.density_method`, density counts and `scene.decimated` identify the reduction. This can leave holes and is not the topology-preserving mesh simplification required by the full brief. Oversize source payloads produce diagnostics. Mesh rate caps remain pending alongside other auxiliary geometry.

Unity uploads MESH payloads unchanged into a separate 64 MiB GPU LRU, owned by GpuResidency; the shader reads uint32 indices and vertex attributes directly. This local renderer differs from the brief's planned MeshData path: colliders/picking and POSE draws are still open. Partial uploads stay hidden. Combined point/line/mesh uploads remain capped at 2 MiB per frame, or 256 KiB during manipulation. The GPU byte budget is independent of triangle count; an oversized visible set reports an error. These limits are provisional until device measurements.

`DPTH` payload: uint16 width, height; uint8 format (1 = raw U16), three zero bytes; float32 meter; row-major uint16 depth[width*height]; zero padding to a four-byte boundary. Pixel count is 1–76,800, each dimension is 1–4,096, and exact length is `align4(12 + 2*width*height)`. Zero depth is invalid. `meter` is finite and positive and means depth units per world unit, following Rerun: `z = raw_depth / meter`. Unknown formats, nonzero padding, invalid counts and unsafe meters are rejected. Shared fixture: [tests/fixtures/depth.json](tests/fixtures/depth.json).

Raw grayscale U8/U16/F32 `DepthImage` and PNG/TIFF/RVL `EncodedDepthImage` use `kind:"depth"`, exactly one DPTH blob, and `density.unit:"pixels"` (including invalid zero pixels). Its params contain `intrinsics:[fx,fy,cx,cy]`, `resolution:[w,h]` of the delivered grid, `source_resolution:[w,h]`, `sample_stride`, optional `sample_origin:[x,y]` (zero/omitted for block reduction), `root_from_rdf` (12 floats, column-major affine 3×4), `bounds_min/max`, `depth_range` in world units, `colormap` (1 Grayscale or 5 Turbo), `point_fill_ratio`, `camera_path`, and `sample_time`. Logged Rerun depth ranges in source units are divided by `source_meter`. A delivered pixel `(x,y)` is source pixel `sample_origin + (x,y) * sample_stride`. When a camera-child image shares `camera_path`, the depth params also contain `color_entity_idx`. The headset samples that image with nearest filtering at the source pixel. The depth sample and the image sample stay on their own rate grids. A cleared image leaves the cloud on its colormap. Other colormaps and numeric types remain pending. Source metadata includes `source_format`, `source_meter`, `output_quantization_step` (world units), `invalid_sample_count` (full source), and `reduction_method:"lower-median-valid-block"`.

Depth decodes on the server and retains DPTH format 1 and its existing byte layout and Unity upload path. Encoded depth accepts grayscale PNG U8/U16, one grayscale BlackIsZero TIFF image with U8/U16/F32 samples and top-left orientation, and ROS compressedDepth RVL. PNG/TIFF signatures are sniffed when media type is absent; RVL requires explicit `application/rvl`. Conflicting signatures/media types, raw plus encoded depth on one entity, malformed containers, multiple TIFF images and other layouts/types produce entity diagnostics. Encoded/raw buffers and decoded source/normalized buffers are bounded to 64 MiB, with codec allocation limits and dimensions checked before pixel allocation (each dimension at most 16384).

Integer samples preserve their values and logged meter (default 1000). F32 and inverse-depth RVL apply the source meter before conversion to U16 millimeters (`meter:1000`, 0.001 world-unit quantization). Nonfinite and nonpositive samples become invalid zero. Positive depths whose rounded millimeter value is outside 1–65535 are rejected with a diagnostic, without clamping. Logged color ranges use the source meter. Quantization error is at most half a millimeter for representable floating inputs. RVL uses the pinned Rerun decoder; PNG and TIFF codecs are pinned in Cargo.lock.

Pixel indices follow the pinned Rerun renderer without a half-pixel offset: `rdf = [(x-cx)*z/fx, (y-cy)*z/fy, z]`; root position is `root_from_rdf * [rdf,1]`. The matrix combines inherited transforms, the camera's local pose, and its camera axes before projection. Source depth dimensions must match a logged pinhole resolution. Unsupported skew, nested pinholes, explicit coordinate-frame archetypes, 2D transforms below the camera, additional archetypes on the same entity, and a missing camera produce diagnostics. Depth and Pinhole on one entity are currently unsupported; log depth below the camera.

Depth uses the shared deterministic rate grid, including first appearance, static precedence and Clear lifetime boundaries. Resolution reduction uses square blocks at the budget-derived integer stride. Each block selects the lower median of nonzero values; an empty block produces zero. Partial edge blocks participate, and stride 1 preserves the image. Every block anchors at its top-left source pixel, including RGB-D color lookup. All four intrinsics are divided by the stride; the origin stays zero. Bounds are computed from the delivered valid samples. Reductions appear in `scene.decimated` and source/delivered rate and density counts. At most 32 depth images may be visible in this local checkpoint.

Pinholes produce LINE frustums with `params.role:"pinhole_frustum"`, respecting image-plane distance, color and uniform line radius. `scene.pinholes` retains `{entity_idx,entity_path,projection}` records. `projection.image_plane_distance` is the logged distance used for that rectangle, or the 0.3 default when the component is absent. A child image attached to that camera adds `image_entity_idx`, an array of image entity indices. Frustum updates query the exact paused cursor; their own rate estimation/caps remain pending. Look-through cameras and same-entity `Pinhole` plus image remain unsupported.

GpuResidency owns a separate 16 MiB packed-depth LRU and the per-entity indirect draw arguments. DPTH bytes upload incrementally and incomplete buffers stay hidden. The shader back-projects packed U16 samples directly and emits an indirect quad draw per cloud, skipping zeros. This initial packed-buffer path precedes the planned R16 texture path. Depth and PNTS share `maxVisiblePoints`; when point tiles are visible, depth reserves at most half of that budget. The remaining point LOD pass uses the balance. Combined PNTS/LINE/MESH/DPTH/IMG uploads stay within 2 MiB per frame, or 256 KiB while manipulating. Device throughput and stereo correctness remain unverified.

`IMG ` payload: uint16 width, height; uint8 format, uint8 colorspace (1 = sRGB), two zero reserved bytes, then the body. Dimensions are 1–4,096 and pixels are 1–921,600. Format 4 is straight-alpha RGBA8, row-major from the top left, with exact length `8 + 4*width*height`. Format 1 is a JPEG container and format 2 is a PNG container; the body is the container, length `8 + container`, at most 4 MiB, and the JPEG SOF or PNG IHDR dimensions must match the header. Format 3 (R8) and every other format stay rejected, as do other color spaces and nonzero reserved bytes. `blob_id` still hashes the FourCC plus this whole payload, prefix included. Shared fixtures: [tests/fixtures/images.json](tests/fixtures/images.json) and [tests/fixtures/encoded-images.json](tests/fixtures/encoded-images.json).

Raw U8 `Image` with L, RGB or RGBA color model uses `kind:"image"`, exactly one IMG blob and pixel density counts. Params include `resolution:[w,h]`, `source_resolution:[w,h]`, `sample_time`, `opacity` (0–1), `filter` (1 = nearest), and `entity_path`. Source buffers must have an exact length, each dimension at most 16,384 and at most 64 MiB. L expands to RGB; missing alpha is opaque. Unchanged RGBA dimensions preserve every source byte. Reduction partitions source pixels into integer boxes and averages alpha-weighted sRGB channels and alpha, retaining the full image extent. This is an initial box reducer, not a linear-light area filter. The shared sampling grid handles static images, first appearance, flat/recursive clears and reverse scrubs. Source/delivered counts and `scene.decimated` identify reductions.

At most 16 supported image panels may be visible. `max_image_px` controls each image's reduction. The sum of delivered image pixels must fit `max_texture_px`; the server rejects an insufficient total budget transactionally and asks for a lower per-image budget. It does not yet redistribute a total texture budget automatically. Pixel counts are conservative when multiple entities share a blob.

Unity's ImagePanelRenderer owns a 16,777,216-pixel GPU texture LRU, separate from GpuResidency's geometry buffers. It stages whole rows through a small sRGB RGBA32 Texture2D and copies them into an sRGB RenderTexture. Partial textures remain hidden; complete textures and scene facts survive hide/reopen. Each panel preserves aspect ratio, flips top-down wire rows for UI coordinates, applies logged opacity and follows the workspace's position/yaw/fade at a readable world size. Two columns above the geometry provide an initial auto layout. Panels currently share view 0's subscription and timeline; independent panel manipulation and subscriptions remain pending.

Uploads across all five classes total at most 2 MiB/frame (PNTS 1 MiB; LINE/MESH/DPTH/IMG 256 KiB each), or 256 KiB during manipulation (PNTS 192 KiB + 48 bytes; LINE/MESH 8 KiB each; DPTH 16 KiB − 48 bytes; IMG 32 KiB). The PNTS share still fits one maximum-sized tile. Texture allocation, staging overhead and native GPU copies require headset performance measurements; the limits account for pixel payload bytes, not measured CPU/GPU time.

`EncodedImage` with media type `image/jpeg` or `image/png` uses the same `kind:"image"` panels. A missing media type is accepted only when the container itself is JPEG (`FF D8` plus a SOF segment) or PNG (8-byte signature plus IHDR). Any other media type, or a type that disagrees with the container, is `kind:"unsupported"` with `params.reason`. Containers that fit the pixel budget and 4 MiB pass through unchanged (`params.density_method` is `encoded pass-through`). Larger images are decoded, reduced with the integer-box premultiplied average, and re-encoded: opaque results become baseline JPEG and results that still have non-opaque alpha become PNG. That re-encode sets `params.density_method` to `integer box average of premultiplied sRGB channels`, plus `jpeg` or `png`. A nonzero `draw_order` keeps the image and records that draw order is not applied. The client decodes JPEG/PNG through a native libjpeg-turbo/libpng C ABI on one background worker. At most two jobs wait; reserved decoded output plus completed staging stays within 16 MiB. Compressed inputs retain bounded cache references. Obsolete results are discarded on scrub/reset. A failed unchanged blob is terminal for the session and counts as settled, with an entity-specific presenter diagnostic; it never becomes a ready texture. Missing native support is an explicit capability error. Valid entities continue rendering. Main-thread application keeps the existing 32/256 KiB allowances and checks a configurable 1 ms deadline before allocation and each row chunk (at most 16 KiB). Zero bytes allocate/upload nothing on the GPU. A driver call already in progress cannot be preempted by this deadline. Decode/apply times, reserved staging bytes, waiting jobs and uploaded bytes are exposed by the renderer. Output buffers and encoded resource references are released after complete upload.

An image logged under a usable ancestor pinhole keeps that panel and also gets `params.camera_path` plus `params.image_plane`, four xyz corners. The corners are the frustum rectangle: pixels `(0,0)`, `(w,0)`, `(w,h)`, `(0,h)` at the ancestor's logged resolution and image-plane distance, using the same integer-pixel `world()` pose as the frustum. They follow the pinhole at the paused cursor. The texture follows the image sample. A cleared image hides the plane with the panel. No ancestor leaves the standalone panel unchanged. Skew, nested pinholes and a 2D transform below the camera keep the panel, set `params.reason`, and do not invent a plane. `Pinhole` together with `Image` or `EncodedImage` on one entity stays the current diagnostic; log the image as a child, such as `camera/image`.

Unity draws one unlit double-sided quad from the panel's completed texture. The top image row lies on the `(0,0)–(w,0)` edge. Nearest filtering remains the only implemented filter. Quad coverage is texture alpha times logged image opacity times workspace opacity. Depth writes remain enabled, blending is disabled, and MSAA alpha-to-coverage matches the geometry path; zero coverage explicitly discards. An incomplete texture hides the quad. The four corners are included in the workspace fit. The floating panel still exists. A depth cloud that shares the camera samples this texture at its source pixel. Headset placement of the plane and of the registered cloud is unmeasured.

Other numeric/YUV/Bayer images, segmentation, non-nearest filters and image overlays remain pending. Logged 3D transforms do not replace this pinhole rectangle. Unsupported raw formats produce explicit diagnostics.

Unsupported archetypes appear as `kind:"unsupported"`, with no blobs and `params.entity_path`, `params.archetypes`, and `params.reason`. If a point entity also contains an unsupported archetype, it keeps its point data and includes `params.reason` and `params.unsupported_archetypes`; its entity index remains unique. Metadata-only recording, transform and view-coordinate entities do not create cards. Visibility of diagnostics follows latest-at component availability. Unsupported custom components without archetype descriptors remain pending. Point visibility honors flat and recursive `Clear` operations at the actual cursor, independently of the rate grid. A newly appearing entity uses its first available row; after a clear, it uses its first post-clear row until the next grid boundary. Those choices are deterministic across repeated scrubs. Static points retain the pinned Rerun query engine's precedence over temporal rows and clears.

## M2 payload readers

Rust and portable C# implement the following unchanged brief layouts with minor 0
and envelope flags 0. These reader/encoder APIs do not advertise rendering support:
server extraction/delivery and Unity rendering for these classes remain pending.
The session can cache validated INST, POSE and SERS frames; VSMP requires a future
active decoder session and is rejected explicitly rather than retained in the blob cache.
Existing PNTS, LINE, MESH, DPTH and IMG bytes and goldens are unchanged. Negotiation
for minor-1 layout extensions is still pending.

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
images, textures and immutable blobs retain shared content identities. Server
subscriptions still expose only view 0 until layout/membership delivery is implemented.

Updating Mesh3D now samples on the deterministic mesh grid (default 2 Hz,
`rates.meshes` may lower it to 1 Hz). LineStrips3D and wire Boxes3D use `rates.points`.
Each carries sampled time, estimated source/delivered rates and reduction reporting.
Current-cursor visibility and Rerun clears gate sampled geometry; the first row
following a clear appears before the next regular boundary. Static geometry keeps
precedence and source/delivered rate zero. Cursor transforms remain exact paused
queries pending the separate transform-class cap implementation.
