These are independent GPU reference outputs from Rerun revision `da3164fcb09437b5b32375460a8626cd3f960ddd` executed through wgpu on Apple M2 Metal. The WGSL palette functions and sRGB conversion are read directly from that SDK checkout, without translating their arithmetic. Only import directives are removed; their source dependencies and a compute entry point are concatenated. Source hashes, adapter and sample order are recorded in the manifests.

`pinned-wgsl-f32.bin` contains 12 palettes × 1,030 inputs × two float4 outputs (sRGBA and linear RGBA), with no RGBA8 conversion or output clamping. Inputs cover all 256 normalized cell values, every half-cell rounding boundary and its neighbors, sRGB thresholds, and input saturation. `pinned-normalization.json` additionally records float bit patterns for equal and descending ranges, signed values, NaN and infinities through the pinned rectangle normalization and default gamma.

Reproduce outside the checkout:

```sh
python3 scripts/build-colormap-oracle.py \
  --sdk /path/to/pinned/rerun \
  --scratch /external/ssd/Builds/m2/palettes \
  --cargo-home /external/ssd/Caches/cargo
```

Use `--update-fixtures` only to deliberately replace checked-in references. The standalone Rust oracle source and dependency lockfile live under `tests/oracles/colormap-wgsl`.

Unity's `DepthPaletteVerification.Verify()` compares the shared production HLSL output against these original-WGSL floats. Continuous polynomial rounding has a small explicit tolerance; semantic branches and alpha use a tighter tolerance. The normalization checks preserve nonfinite values, rather than replacing a valid equal or descending range with a fabricated range.

Raw scalar values remain exact in typed DPTH and CPU readers. Like pinned Rerun's `image_to_gpu.rs`, GPU display narrows U64/I64/F64 and range endpoints to float32. Those GPU values may lose precision, underflow, or overflow; the source recording and wire bytes are retained.
