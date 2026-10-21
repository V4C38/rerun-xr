# Recorded line and arrow radii

`line_radii` negotiates an additive minor-1 LINE layout. Existing minor-0 LINE
bytes, flags0/4 and goldens are unchanged. All normal Unity connections offer the
extension; legacy peers receive an explicit source diagnostic for unrepresentable
varying/zero line radii, while compatible uniform lines remain unchanged.

The base payload remains u32 strip_count, u32 point_count, u32 flags, f32 radius,
u32[strip_count+1] offsets, float3[point_count] positions, RGBA8[strip_count].
Minor1 optionally appends f32 radii: flag8 selects exactly strip_count radii;
flag16 selects exactly point_count radii. Flags8/16 are exclusive and cannot combine
with flag4. Each optional value is signed: nonnegative scene units, negative UI
points, preserving negative zero. All values must be finite; zero is valid and
invisible. With optional radii, the unused base uniform radius must equal1 and its
screen_space bit must be false. Length/cardinality/flags/offsets are admitted before
allocation. Unknown flags, nonfinite values and optional data on minor0 reject.

Pinned Rerun Lines3D processes radii per STRIP (lines3d.rs + process_radius_slice):
scalar broadcast, last value repeated for short arrays, excess values truncated.
An SDK array whose length happens to equal the total point count is still per strip;
we never invent per-point native semantics. The optional per-point wire mode adds
explicit tapered endpoint support for consumers that have genuine endpoint data.
The source extractor currently emits the pinned native per-strip mode only.

Both production line rasterization and GPU picking expand the same two billboard
triangles using independently signed endpoint widths. No capsule over-picking is
introduced at hard ends. Mixed world/UI maxima drive conservative broadphase bounds;
world radii are scaled by the pinned geometric mean and included in root bounds.
Camera-dependent UI radii stay in pixel units. Current tree placement changes do not
mutate canonical immutable line bytes. Shared views reuse one blob/GPU resource.
Existing deterministic geometry grids, clear semantics, budgets and capped upload
queues remain in force; all optional tail bytes count against residency/network caps.

Native Arrows3D optional origins/colors/radii clamp to the last value independently.
Mixed spaces partition into world shaft/head and UI shaft/head INST batches under
one original source entity. `arrow_radii` separately negotiates minor1 INST flag4
(WorldArrow); flag1 remains ScreenArrow and flag0 remains the exact legacy layout.
The 44-byte instance record is unchanged. Both new arrow modes carry the full
origin/direction/length in each shaft/head record, with equal X/Y radius. Flag4
uses world radius; flag1 uses UI points. The production renderer recomputes the
head length `min(length*.75, radius*4)` from current transformed length, so moving
nonuniform transforms never retain an obsolete baked head split. Canonical bytes
remain immutable. Current root/POSE radius metadata uses the exact geometric-mean
ratio of the composed transform, without inverting a possibly singular matrix.
Retained POSE rebuilds preserve negotiated minor1 LINE/INST flags and source epochs.
Zero-width arrows are invisible;
nonfinite values diagnose that source. Explicit colors win inherited class colors.
Minor0 peers retain world batches and receive an explicit omitted-UI diagnostic.

`instance_picking` is a separate minor1 selection capability. Production solid arrow
picks reuse exactly the cylinder/cone meshes used by InstanceRenderer, including its
camera-dependent UI arrow matrices. There is no eager collider per source instance:
the existing bounded asynchronous MeshPickCache owns requested collider bakes. The
internal procedural unit mesh has no public source identity. Published hits carry
the original INST blob, source entity, original view/epoch/source clock, and a
DELIVERED resource instance index, explicitly not an original source index. Stale,
hidden, cancelled and out-of-range requests obey the existing selection barriers.
Generic unrelated instanced primitives are not newly advertised as pickable.

The source regression fixture is explicitly synthetic SDK data, with original row
inventory. Independent Python struct goldens cover per-strip, per-point, mixed units
and signed zero. Actual Unity verification is supplied by
RerunXR.Presentation.Editor.LineRadiiRenderingVerification.Run: production pixels,
analytic edge picks, exact arrow instance geometry, view membership and cancellation.
Run that helper only in the serialized root Unity queue, followed by a fresh signed
build and verify-line-radii-package.py (chains recording browser→mappings→controls→Audio→Geo→earlier
accepted package checks). Physical PICO execution/performance remain hardware gates.

Integrated production GPU verification passes 35 assertions with 12 pixel probes. Mixed world/UI endpoint quads align their projected billboard normals, including RenderTexture projection flips. The regression also validates actual solid-arrow picking, hidden views and cancellation. Ordinary inspection responses with explicit JSON-null hits remain valid; a real WebSocket regression rejects malformed hits and unnegotiated instance hits without changing the last selection. Fresh development-signed ARM64 IL2CPP APK `7b983d069422b6cb8d0af52d10cd23d1a4f892e5863f5c2a14d3cbfd0a40db04` passes the complete package guard chain, including browser, line/arrow and point-highlight retention.
