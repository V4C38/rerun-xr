# Rerun XR wire protocol — rerun-xr/1

This is the implemented local replay subset of §5 of the [brief](docs/IMPLEMENTATION_BRIEF.md). The Rust and portable C# implementations and the shared binary golden fixture change with this document.

One WebSocket at `/ws` carries one UTF-8 JSON object per text frame, terminated by `\n`. Control requests are limited to 32 KiB. Binary integers and IEEE floats are little endian. JSON `u64` identities and `i64` times must use integer-aware parsers; JavaScript numbers cannot preserve them.

## Connect and control

Start `rerun-xr-server --fixture`, `--robotics-fixture`, `--mesh-fixture`, `--depth-fixture`, `--image-fixture`, `--encoded-image-fixture`, `--file PATH`, or `--connect URI --snapshot-seconds 3`. Connect mode captures a bounded source snapshot, then disconnects from upstream. The server binds loopback only. The startup token is required; `RERUN_XR_TOKEN` can provide a token of at least 24 characters. Use `adb reverse tcp:8787 tcp:8787` for a physically connected headset.

The first message is `hello_request`:

```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"session-token","ts_client":1234.5,"rates":{"points":10},"min_rates":1,"budgets":{"max_points":8000000}}
```

`hello` returns the echoed client clock and the server Unix clock (seconds), version and explicit capability availability/reasons. Unsupported video, live, writeback, map tiles and viewer sync are unavailable. Then `recordings` lists stores. With exactly one store, the server activates it; otherwise send `recording_request {store_id}`. Activation sends `recording` with timeline names, ranges and playback rates. The current subset accepts paused scrubbing only.

`min_rates` accepts 1–5 Hz, bounded by the depth class's 5 Hz maximum. Default point/depth/image caps are 10/5/10 Hz. The server rejects requests outside the supported ranges.

| Request | Fields |
| --- | --- |
| `time_request` | Optional `timeline`, `t` (i64 in timeline units), `mode:"paused"`, `speed:1` |
| `budget_request` | Optional `rates.points` (integer 1–10 Hz), `rates.depth` (integer 1–5 Hz), `rates.images` (integer 1–10 Hz), each at least `min_rates`; `budgets.max_points` (1–8,000,000), `budgets.max_triangles` (1–2,000,000; default 2,000,000), `budgets.max_depth_px` (1–76,800 per image; default 76,800), `budgets.max_image_px` (1–921,600 per panel; default 921,600), `budgets.max_texture_px` (1–16,777,216 visible image pixels; default 16,777,216) |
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

`PNTS` payload: float32 min[3], max[3], quantization_scale[3]; uint32 count; uint32 tile_flags (1); float32 uniform_radius. The 48-byte header is followed by count records of uint16 x,y,z,padding (8 bytes), then count RGBA8 colors. World coordinate = min + quantized * scale. Count is 1–16,384. Scale is zero for a degenerate axis. Radius is positive and expressed in world units. Per-point radii, screen-space radii and uniform-color variants are not yet accepted. Tiles are spatial octree leaves with deterministic shuffled point order.

The shared golden fixture is [tests/fixtures/points.json](tests/fixtures/points.json). Both implementations reject truncated frames, unsupported versions/flags/layouts and invalid bounds. The Unity renderer uploads the aligned PNTS payload into persistent raw slots and dequantizes in the vertex shader.

`LINE` payload: uint32 strip_count, point_count, tile_flags; float32 uniform_radius; uint32 strip_start[strip_count+1]; float32 positions[point_count*3]; RGBA8 colors[strip_count]. Flag 4 selects screen-space pixel radius; flag 0 selects world units. No other flags are accepted. Strip starts begin at zero, end at point_count, and each strip contains at least two points. Coordinates and radius must be finite, and radius must be positive. All record sections are aligned to four bytes. Shared fixture: [tests/fixtures/lines.json](tests/fixtures/lines.json).

Line strips and wireframe boxes use `kind:"lines"`. Box corners include per-box center/rotation and hierarchical transforms; edges become LINE strips. Axis-angle and quaternion rotations are accepted separately; ambiguous simultaneous rotations, unsupported fills and varying radii produce diagnostics. Solid/transparent boxes, labels and instance poses remain pending. Auxiliary geometry currently answers exact paused queries; its class rate estimation/caps are pending and `params.rate_reason` states this limitation. Its rate values of zero mean unavailable, not a measured zero-Hz source.

`MESH` payload: uint32 vertex_count, index_count; float32 positions[vertex_count*3]; RGBA8 colors[vertex_count]; uint32 indices[index_count]. This checkpoint requires colors and accepts no normal/UV sections; frame flags remain zero. Counts must be positive, index_count must be divisible by three, every index must be below vertex_count, and positions must be finite. Exact payload length is `8 + 16*vertex_count + 4*index_count`. All sections are four-byte aligned. Shared fixture: [tests/fixtures/meshes.json](tests/fixtures/meshes.json).

Mesh3D uses `kind:"mesh"` and `density.unit:"triangles"`. Indexed and non-indexed triangles are accepted; uniform/per-vertex colors and a uniform albedo factor are baked into RGBA8 (RGB multiplication occurs in linear color space). Hierarchical transforms are baked into positions. Rendering is explicitly unlit and double-sided (`params.rendering`); logged normals are unused. Texture/UV/class-color data and single-sided face modes produce diagnostics. Textured costmaps, mesh picking and instance poses remain pending.

Triangle allocation retains at least one triangle per nonempty mesh and rejects an insufficient budget transactionally. Preview reduction selects evenly spaced source triangles deterministically and compacts referenced vertices; `params.density_method`, density counts and `scene.decimated` identify the reduction. This can leave holes and is not the topology-preserving mesh simplification required by the full brief. Oversize source payloads produce diagnostics. Mesh rate caps remain pending alongside other auxiliary geometry.

Unity uploads MESH payloads unchanged into a separate 64 MiB GPU LRU, owned by GpuResidency; the shader reads uint32 indices and vertex attributes directly. This local renderer differs from the brief's planned MeshData path: colliders/picking and POSE draws are still open. Partial uploads stay hidden. Combined point/line/mesh uploads remain capped at 2 MiB per frame, or 256 KiB during manipulation. The GPU byte budget is independent of triangle count; an oversized visible set reports an error. These limits are provisional until device measurements.

`DPTH` payload: uint16 width, height; uint8 format (1 = raw U16), three zero bytes; float32 meter; row-major uint16 depth[width*height]; zero padding to a four-byte boundary. Pixel count is 1–76,800, each dimension is 1–4,096, and exact length is `align4(12 + 2*width*height)`. Zero depth is invalid. `meter` is finite and positive and means depth units per world unit, following Rerun: `z = raw_depth / meter`. Unknown formats, nonzero padding, invalid counts and unsafe meters are rejected. Shared fixture: [tests/fixtures/depth.json](tests/fixtures/depth.json).

Raw U16 `DepthImage` uses `kind:"depth"`, exactly one DPTH blob, and `density.unit:"pixels"` (including invalid zero pixels). Its params contain `intrinsics:[fx,fy,cx,cy]`, `resolution:[w,h]`, `root_from_rdf` (12 floats, column-major affine 3×4), `bounds_min/max`, `depth_range` in world units, `colormap` (1 Grayscale or 5 Turbo), `point_fill_ratio`, `camera_path`, and `sample_time`. Logged Rerun depth ranges in source units are divided by `meter`. RGB-D color registration, other colormaps, encoded depth and other numeric formats remain pending.

Pixel indices follow the pinned Rerun renderer without a half-pixel offset: `rdf = [(x-cx)*z/fx, (y-cy)*z/fy, z]`; root position is `root_from_rdf * [rdf,1]`. The matrix combines inherited transforms, the camera's local pose, and its camera axes before projection. Source depth dimensions must match a logged pinhole resolution. Unsupported skew, nested pinholes, explicit coordinate-frame archetypes, 2D transforms below the camera, additional archetypes on the same entity, and a missing camera produce diagnostics. Depth and Pinhole on one entity are currently unsupported; log depth below the camera.

Depth uses the shared deterministic rate grid, including first appearance, static precedence and Clear lifetime boundaries. Resolution reduction uses an integer stride, with focal lengths divided by that stride and the principal point adjusted for the sampling origin. If the regular grid misses every valid pixel, the origin shifts to retain a valid ray. Bounds are computed from the delivered valid samples. Reductions appear in `scene.decimated` and source/delivered rate and density counts. At most 32 depth images may be visible in this local checkpoint.

Pinholes produce LINE frustums with `params.role:"pinhole_frustum"`, respecting image-plane distance, color and uniform line radius. `scene.pinholes` retains `{entity_idx,entity_path,projection}` records for linking. Camera image planes and panel↔frustum links are pending; standalone raw image panels are supported. Frustum updates query the exact paused cursor; their own rate estimation/caps remain pending.

GpuResidency owns a separate 16 MiB packed-depth LRU and the per-entity indirect draw arguments. DPTH bytes upload incrementally and incomplete buffers stay hidden. The shader back-projects packed U16 samples directly and emits an indirect quad draw per cloud, skipping zeros. This initial packed-buffer path precedes the planned R16 texture path. Depth and PNTS share `maxVisiblePoints`; when point tiles are visible, depth reserves at most half of that budget. The remaining point LOD pass uses the balance. Combined PNTS/LINE/MESH/DPTH/IMG uploads stay within 2 MiB per frame, or 256 KiB while manipulating. Device throughput and stereo correctness remain unverified.

`IMG ` payload: uint16 width, height; uint8 format, uint8 colorspace (1 = sRGB), two zero reserved bytes, then the body. Dimensions are 1–4,096 and pixels are 1–921,600. Format 4 is straight-alpha RGBA8, row-major from the top left, with exact length `8 + 4*width*height`. Format 1 is a JPEG container and format 2 is a PNG container; the body is the container, length `8 + container`, at most 4 MiB, and the JPEG SOF or PNG IHDR dimensions must match the header. Format 3 (R8) and every other format stay rejected, as do other color spaces and nonzero reserved bytes. `blob_id` still hashes the FourCC plus this whole payload, prefix included. Shared fixtures: [tests/fixtures/images.json](tests/fixtures/images.json) and [tests/fixtures/encoded-images.json](tests/fixtures/encoded-images.json).

Raw U8 `Image` with L, RGB or RGBA color model uses `kind:"image"`, exactly one IMG blob and pixel density counts. Params include `resolution:[w,h]`, `source_resolution:[w,h]`, `sample_time`, `opacity` (0–1), `filter` (1 = nearest), and `entity_path`. Source buffers must have an exact length, each dimension at most 16,384 and at most 64 MiB. L expands to RGB; missing alpha is opaque. Unchanged RGBA dimensions preserve every source byte. Reduction partitions source pixels into integer boxes and averages alpha-weighted sRGB channels and alpha, retaining the full image extent. This is an initial box reducer, not a linear-light area filter. The shared sampling grid handles static images, first appearance, flat/recursive clears and reverse scrubs. Source/delivered counts and `scene.decimated` identify reductions.

At most 16 supported image panels may be visible. `max_image_px` controls each image's reduction. The sum of delivered image pixels must fit `max_texture_px`; the server rejects an insufficient total budget transactionally and asks for a lower per-image budget. It does not yet redistribute a total texture budget automatically. Pixel counts are conservative when multiple entities share a blob.

Unity's ImagePanelRenderer owns a 16,777,216-pixel GPU texture LRU, separate from GpuResidency's geometry buffers. It stages whole rows through a small sRGB RGBA32 Texture2D and copies them into an sRGB RenderTexture. Partial textures remain hidden; complete textures and scene facts survive hide/reopen. Each panel preserves aspect ratio, flips top-down wire rows for UI coordinates, applies logged opacity and follows the workspace's position/yaw/fade at a readable world size. Two columns above the geometry provide an initial auto layout. Panels currently share view 0's subscription and timeline; independent panel manipulation and subscriptions remain pending.

Uploads across all five classes total at most 2 MiB/frame (PNTS 1 MiB; LINE/MESH/DPTH/IMG 256 KiB each), or 256 KiB during manipulation (PNTS 192 KiB + 48 bytes; LINE/MESH 8 KiB each; DPTH 16 KiB − 48 bytes; IMG 32 KiB). The PNTS share still fits one maximum-sized tile. Texture allocation, staging overhead and native GPU copies require headset performance measurements; the limits account for pixel payload bytes, not measured CPU/GPU time.

`EncodedImage` with media type `image/jpeg` or `image/png` uses the same `kind:"image"` panels. A missing media type is accepted only when the container itself is JPEG (`FF D8` plus a SOF segment) or PNG (8-byte signature plus IHDR). Any other media type, or a type that disagrees with the container, is `kind:"unsupported"` with `params.reason`. Containers that fit the pixel budget and 4 MiB pass through unchanged (`params.density_method` is `encoded pass-through`). Larger images are decoded, reduced with the integer-box premultiplied average, and re-encoded: opaque results become baseline JPEG and results that still have non-opaque alpha become PNG. That re-encode sets `params.density_method` to `integer box average of premultiplied sRGB channels`, plus `jpeg` or `png`. A nonzero `draw_order` keeps the image and records that draw order is not applied. The headset decodes format 1/2 once per blob id on the main thread with `ImageConversion`, then uses the same chunked RGBA upload; off-thread libjpeg-turbo remains pending.

Other numeric/YUV/Bayer images, segmentation, non-nearest filters, image overlays, camera image planes and RGB-D registration remain pending. These panels are standalone views; logged 3D transforms do not place them on the camera plane. Unsupported raw formats produce explicit diagnostics.

Unsupported archetypes appear as `kind:"unsupported"`, with no blobs and `params.entity_path`, `params.archetypes`, and `params.reason`. If a point entity also contains an unsupported archetype, it keeps its point data and includes `params.reason` and `params.unsupported_archetypes`; its entity index remains unique. Metadata-only recording, transform and view-coordinate entities do not create cards. Visibility of diagnostics follows latest-at component availability. Unsupported custom components without archetype descriptors remain pending. Point visibility honors flat and recursive `Clear` operations at the actual cursor, independently of the rate grid. A newly appearing entity uses its first available row; after a clear, it uses its first post-clear row until the next grid boundary. Those choices are deterministic across repeated scrubs. Static points retain the pinned Rerun query engine's precedence over temporal rows and clears.
