# Rerun XR wire protocol — rerun-xr/1

This is the implemented local replay subset of §5 of the [brief](docs/IMPLEMENTATION_BRIEF.md). The Rust and portable C# implementations and the shared binary golden fixture change with this document.

One WebSocket at `/ws` carries one UTF-8 JSON object per text frame, terminated by `\n`. Control requests are limited to 32 KiB. Binary integers and IEEE floats are little endian. JSON `u64` identities and `i64` times must use integer-aware parsers; JavaScript numbers cannot preserve them.

## Connect and control

Start `rerun-xr-server --fixture`, `--robotics-fixture`, `--file PATH`, or `--connect URI --snapshot-seconds 3`. Connect mode captures a bounded source snapshot, then disconnects from upstream. The server binds loopback only. The startup token is required; `RERUN_XR_TOKEN` can provide a token of at least 24 characters. Use `adb reverse tcp:8787 tcp:8787` for a physically connected headset.

The first message is `hello_request`:

```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"session-token","ts_client":1234.5,"rates":{"points":10},"min_rates":1,"budgets":{"max_points":8000000}}
```

`hello` returns the echoed client clock and the server Unix clock (seconds), version and explicit capability availability/reasons. Unsupported video, live, writeback, map tiles and viewer sync are unavailable. Then `recordings` lists stores. With exactly one store, the server activates it; otherwise send `recording_request {store_id}`. Activation sends `recording` with timeline names, ranges and playback rates. The current subset accepts paused scrubbing only.

| Request | Fields |
| --- | --- |
| `time_request` | Optional `timeline`, `t` (i64 in timeline units), `mode:"paused"`, `speed:1` |
| `budget_request` | Optional `rates.points` (integer 1–10 Hz, at least negotiated `min_rates`), `budgets.max_points` (1–8,000,000) |
| `subscribe_request` | `views:[0]` to show, `views:[]` to hide |
| `blob_request` | `blob_ids:[u64,…]`, at most 256 per request |

Changes are transactional: an invalid cursor or budget emits `error` and retains the previous session state. Client cursors and subscriptions are independent. Authentication failures emit an error and close. No robot adapter is connected.

While view 0 is visible, `blueprint` describes auto view 0 and its `view_coordinates`, `time` states the authoritative cursor, and `scene` replaces the entire visible set. Entities have stable `entity_idx`, `view_id`, `kind`, `blob_ids`, `pos`, `quat`, `scale`, `params`, `rate` and `density`. `scene.decimated` lists reduced entities. `scene.prefetch` is currently empty.

`subscribe_request` returns `subscription {views:[0]}` or `subscription {views:[]}`. With all views hidden, the server skips scene extraction and sends only `time` facts for state changes. It retains the last scene blobs so in-flight requests still work. A hidden view must not be cleared by the client: its SceneState, BlobCache and GPU residency remain intact. Showing it returns the acknowledgement followed by a fresh blueprint/time/scene at the current server cursor. An invalid show request rolls back the visibility change. Duplicate or unknown view IDs are rejected.

Positions are in Rerun root coordinates, including resolved hierarchical transforms. The server never converts axes. `RFU`, for example, maps wire `[x,y,z]` to Unity `[x,z,y]`. Entity poses in the current point subset are identity because the host has already transformed positions. Rates sample a fixed recording-time grid before density reduction. Density allocation retains at least one point for each nonempty entity; an insufficient budget is rejected. Source and delivered quantities are always reported.

## Binary blobs

| Offset | Bytes | Field |
| --- | --- | --- |
| 0 | 4 | ASCII FourCC (`PNTS` or `LINE`) |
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

Unsupported archetypes appear as `kind:"unsupported"`, with no blobs and `params.entity_path`, `params.archetypes`, and `params.reason`. If a point entity also contains an unsupported archetype, it keeps its point data and includes `params.reason` and `params.unsupported_archetypes`; its entity index remains unique. Metadata-only recording, transform and view-coordinate entities do not create cards. Visibility of diagnostics follows latest-at component availability. Unsupported custom components without archetype descriptors remain pending. Point visibility honors flat and recursive `Clear` operations at the actual cursor, independently of the rate grid. A newly appearing entity uses its first available row; after a clear, it uses its first post-clear row until the next grid boundary. Those choices are deterministic across repeated scrubs. Static points retain the pinned Rerun query engine's precedence over temporal rows and clears.
