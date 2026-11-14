# DPTH format 2 — original typed scalar depth

This is an independent pre-implementation contract/golden corpus. It does not import or derive bytes from project encoders.

Negotiation requires wire minor 1 AND the `typed_depth` extension. Declining either preserves historical minor-0 DPTH format 1; format 2 must never reach legacy peers. Binary outer header is the unchanged 24-byte `<4sHHQII` header (fourcc DPTH, minor, flags=0, u64 blob ID, u32 source entity index, u32 payload length).

Payload prefix is 16 bytes: offset 0 u16 width, 2 u16 height, 4 u8 format=2, 5 u8 datatype, 6 u16 optional-field flags, 8 f64 meter (native scalar units per metre). All multibyte fields and samples are little-endian. Width/height are 1..4096 and total samples <=230,400. The larger scalar ceiling supports full 640×360 offline rasters; live/default budgets and the legacy format-1 ceiling remain 76,800. Meter must be finite and positive. Known datatype codes are U8=6,I8=7,U16=8,I16=9,U32=10,I32=11,U64=12,I64=13,F16=33,F32=34,F64=35.

Original scalar sample bytes follow at offset16 in row-major order. NaN, infinities, negative values and signed zero are legal samples: 2D retains scalar semantics, while 3D uses only finite positive depth. The raw wire preserves U64/I64/F64 values exactly; do not validate these by a lossy float conversion.

After sample bytes, zero-pad to a 4-byte boundary. Optional flag bit0 (`flags & 1`) appends exactly width*height u32 source-pixel indices; no other flags are legal. No bytes may follow the specified payload. When the flag is absent, historical origin/stride coordinate mapping applies. Format2's f64 meter is not read by the format1 reader. Format1's f32 meter, prefix, U16 values, padding and limits remain unchanged.

Source indices are row-major original pixels `index = y*source_width + x`; dimensions are the atomic JSON `source_resolution` metadata. A binary-only reader validates format/count/flags/padding, while a presentation validator checks every source index < source_width*source_height, valid positive stride and nonnegative in-bounds sample origin. Each selected index must also lie in its output pixel’s clipped source reduction block, preventing physically unrelated coordinates from being attached to a reduced scalar. A reduced median must carry the representative source index, including deterministic tie selection.

`intrinsics` remain in the delivered-grid coordinate convention: `delivered_pixel = (source_pixel - sample_origin)/sample_stride`; `fx,fy` divide by stride and `cx,cy` subtract origin before division. For indexed medians, backproject that fractional delivered coordinate. Registered RGB uses `(source_pixel + 0.5)/source_resolution`. This makes the cloud ray and RGB texel refer to the same selected physical source pixel. The explicit nonzero-origin/stride fixture provides independently calculated points and UVs.

Wire-valid scalar samples may have metric values or calibration that cannot be rendered in finite GPU coordinates. Preserve the 2D scalar data and diagnose the 3D projection separately; do not silently replace or clamp original values.
