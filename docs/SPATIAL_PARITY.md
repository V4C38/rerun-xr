# Native spatial presentation parity

Build hashes and acceptance counts on this page record the original feature
milestone. See [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for
the latest inspected runtime, catalogue and APK.


This feature implements TransformAxes3D and round line caps/joins, and closes native primitive broadcasting/style differences. Source semantics are pinned to Rerun `da3164fcb09437b5b32375460a8626cd3f960ddd` (`crates/views/re_view_spatial/src/visualizers/transform_axes_3d.rs`, `utilities/proc_mesh_vis.rs`, `shared_fallbacks.rs`, and `crates/viewer_support/re_renderer/shader/lines.wgsl`). The synthetic SDK corpus is regression evidence, not an authentic robotic recording.

## Source, wire, and presentation

- Axes preserve existing minor-0 LINE payloads and colors. A negotiated minor-1 `transform_axes` extension adds bounded per-blob `params.axes_draws`: `{blob_id,presentation:{axis_frames:[{root_from_axes:[12 column-major numbers],frame,source_instance}],source_frames,axis_length,axis_length_fallback,axis_scene_fallback,axis_fallback_scale,show_frame,diagnostics}}`. Ordinary LINE resources on the same source entity retain their own placement and style. Legacy peers receive an explicit unavailable-axes diagnostic while compatible ordinary geometry remains usable. When another presentation exists on the same source, its visible reason carries the diagnostic; otherwise an unsupported card does.
- Axes share immutable local XYZ geometry across frames and views. Current frame/instance placement refreshes independently from geometry sampling; clears and reverse seeks preserve source epochs. Own coordinate frames precede named child frames, and entities declaring multiple child frames also show the tree root. Pinhole image-space transforms do not displace 3D axes. Native nonzero negative lengths are retained; zero suppresses both drawing and bounds. Frame labels retain original names and source instance provenance.
- Explicit axis lengths contribute transformed tip bounds. Fallback axes contribute origins only, avoiding recursive fit growth. Unspecified lengths use the pinned ROI formulas (5% scene diagonal; camera image-plane distance/2, including the 1% camera ROI fallback) and source defaults 0.3/0.15. Client ROI admission uses current visible source bounds, not fabricated sensor samples. Axes use native triangular heads with 10-radius length, 3-radius half-width, and a 75%-of-segment head-length cap.
- Primitive positions, rotations, dimensions, class IDs, colors, and outline radii use native clamped-last broadcasting. Inherited AnnotationContext colors apply unless explicit source colors override them; unknown classes retain native deterministic class colors. Both axis-angle and quaternion rotations compose in native order. World outline radii remain root-space strokes under transformed primitives; UI radii remain pixel-space. Zero strokes remain invisible with their signed-zero representation.
- LINE bodies, round endpoint discs, and joins share exact render/pick geometry. Mixed world/UI endpoint radii retain orientation; zero-width and zero-alpha surfaces do not render or pick. Bounds conservatively include world strokes; camera-dependent pick envelopes include UI strokes and axis heads. Delivered primitive indices remain distinct from original source-instance attribution.
- No existing binary layout changes. Existing legacy and minor-1 LINE readers/goldens remain intact. Axis frame/name counts, immutable LINE residency, instance quotas, aggregate presentation limits, queues, and malformed metadata are bounded before publication; failed candidate admission retains the last valid scene.

## Portable and ordinary-source verification

These commands reuse the configured external Cargo target directory; do not create or copy a compiler cache for each verification run.

```sh
scripts/dev run env CARGO_INCREMENTAL=0 cargo test --manifest-path server/Cargo.toml -p rerun_xr_ingest --all-features axes::tests -j1
scripts/dev run env CARGO_INCREMENTAL=0 cargo test --manifest-path server/Cargo.toml -p rerun-xr-server spatial_parity_tests -j1
scripts/dev run env CARGO_INCREMENTAL=0 cargo run --manifest-path server/Cargo.toml -p rerun_xr_ingest --all-features --example export-spatial-parity -- "$RERUN_XR_BUILDS/spatial-parity/source.rrd"
```

`python3 scripts/generate-spatial-parity-goldens.py` independently emits little-endian wire fixtures and analytic cap/head probes. `scripts/verify-spatial-parity.py --server HOST --recording SOURCE.rrd --reference tests/fixtures/spatial-parity.json --output OUTPUT.json` owns and reaps an ordinary paged host (add `--eager` for eager replay). It verifies current placement, exact native payloads, inherited colors, zero radii, stable per-view IDs/shared blobs, repeated/reverse seeks, clears, hidden-view suppression, and legacy diagnostics. `OUTPUT.render.json` contains the exact public-wire primitive frames for the production GPU helper.

For the serialized Unity check, set `RERUN_XR_SPATIAL_PARITY_WIRE` to that render JSON and run `RerunXR.Presentation.Editor.SpatialParityRenderingVerification.Run`. It asserts round cap/join inside/outside pixels and actual compute picks, mixed endpoint widths, transparent/zero strokes, native axis triangles, shared-frame/current-placement resources, fallback ROI/bounds, and original source-extracted annotation-colored box outlines. Results live under `Builds/spatial-parity`. `scripts/verify-spatial-parity-package.py` chains the accepted package guards and verifies new typed/runtime members survive IL2CPP stripping.

Actual Unity/GPU replay and fresh signed ARM64 IL2CPP packaging pass as recorded below. Physical headset stereo, ergonomics, throughput, and picking feel remain hardware gates. This feature does not replace any missing authentic recording evidence.

## Accepted integration evidence

The fully merged release host (`8e3fdb0d6b859b229ee683fa546b20cde555b1cbbd2d20e33a0b77211842b33d`) passes 120 eager and 120 paged ordinary-recording checks. Both exported source-frame documents are byte-identical to the production GPU input (SHA-256 `ef093f993cf282a2468f3ab241b2ab8ebda620db2e288e88bfeecddfbd05d12e`). Actual Unity passes 36 rendering/picking/resource/bounds checks and 11 independent pixel probes. The original Go2 compressed replay regression also passes, with 116 scene revisions and 29 completed camera images over 30 seconds and bounded residency.

The merged workspace passes 643 Rust tests (19 explicitly ignored), formatting and strict all-target/all-feature Clippy; the complete managed suite passes. Fresh signed Android ARM64 IL2CPP packaging and the full spatial → recovery → zstd package guard chain pass. APK SHA-256: `eec9da4948f623015b0757a243a0d235f5120c2da098d602ca945bc2711dc6cb`.

External evidence: `Builds/spatial-parity-next/{root-merged-wire-eager.json,root-merged-wire-paged.json,root-gpu-v1/,root-go2-v1/,root-native.log,android-package-verification.log}`. Physical execution remains unverified.
