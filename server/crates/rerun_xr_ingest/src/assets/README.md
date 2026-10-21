# CPU Asset3D extraction

Supported parsers are pinned to gltf 1.4.1, tobj 4.0.3, stl_io 0.11.0,
dae-parser 0.11.0 and ply-rs-bw 4.0.1. DAE/PLY CPU semantics are adapted
from Rerun da3164f; see UPSTREAM-DAE-PLY.json and licenses/.
GLB/glTF keeps primitive materials, linear albedo factors, UV0, vertex colors,
normals and scene-node affine transforms. OBJ additionally resolves local MTL
and diffuse textures. STL is streamed, retaining face normals. Geometry, indices,
node counts, external input bytes, decoded bytes and texture dimensions/pixels
are admitted before parser/decode allocations. Network resources are rejected.
Unsupported formats/compression and malformed assets become source diagnostics.
DAE supports the pinned triangle/material/UV/normal/node/up-axis subset. It ignores
texture images, unsupported primitives/transforms and external geometry with explicit
nonfatal source warnings; malformed input is an asset diagnostic. Unit scale remains
unapplied as upstream. XML parser temporaries/counts/depth are admitted first.
PLY streams ASCII and both binary endiannesses, preserving the pinned coordinate,
normal, color and face-index alias conversions. Missing z defaults to zero; polygon
faces use upstream first-vertex fans. Unknown fields are warned; missing topology,
invalid indices, malformed counts and excess allocations are diagnosed before growth.
No per-face list is allocated from an untrusted count.

The actual transport is MESH with optional shared IMG/POSE resources, never ASST or
runtime glTF import. Warnings use the existing source browser reason/hover display;
valid triangles remain visible. Original upstream fixtures and their license receipts
are separate from the derived replay clocks, placements and new SDK RowIds.

`assets_at` returns one stable source entity with canonical source-local material
meshes and `draws {mesh_index, root_from_mesh}`. Repeated nodes share the same mesh;
world and node transforms never alter its payload. Bounds conservatively enclose
the transformed local AABB corners of every draw. Named frames use current-cursor
TF; geometry uses the clear-aware capped sample. An empty visible set performs no
asset decoding. The recording-local CPU model cache holds at most four models and
256 MiB and invalidates local resources when their file metadata changes.

`Asset3D.albedo_factor` replaces the embedded factor as the pinned SDK specifies.
For ROS markers, `mesh_use_embedded_materials=false` instead replaces the material
with the marker color (including vertex colors and texture). When true, a supplied
marker color tints the embedded material; an unset all-zero color leaves it intact.

Triangle reduction uses scene's meshopt 0.6.2 attribute-aware simplifier. It retains
material partitions, locks open boundaries and duplicate-position attribute seams,
and compacts original vertex channels together. It does not delete arbitrary
triangles or prune disconnected components. `MeshBudgetError` propagates out of
asset extraction when a candidate cap cannot retain the topology; the session must
reject the candidate request transactionally. Other source failures remain entity
diagnostics. The legacy protocol preview reducer remains available for old fixtures
but is not the production source reduction path.
