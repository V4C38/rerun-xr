# Third-party source notices

`clients/unity/Assets/RerunXRUnityClient/Shaders/Depth.shader` adapts the Turbo colormap polynomial from the pinned Rerun renderer's `shader/colormap.wgsl` to HLSL.

Copyright 2019 Google LLC. Licensed under the [Apache License 2.0](licenses/Apache-2.0.txt).

Colormap design: Anton Mikhailov. GLSL approximation: Ruofei Du. Original approximation: <https://gist.github.com/mikhailov-work/0d177465a8151eb6ede1768d51d476c7>.

The adaptation changes shader syntax and clamps the output to the displayable range. Dependency and SDK licenses remain with their respective distributions.

The image decoder statically links libjpeg-turbo 3.1.3 (IJG, BSD and zlib terms),
libpng 1.6.50 (PNG Reference Library License v2) and zlib 1.3.1 (zlib license).
Complete upstream notices are preserved in `native/image_decoder/licenses/`.
Source URLs and SHA-256 archive pins are in `scripts/build-image-decoder.py`.

This software is based in part on the work of the Independent JPEG Group.
The decoder notices are also packaged in `StreamingAssets/image-decoder-notices.txt`.

Server depth decoding uses Rerun `re_rvl` at commit
`da3164fcb09437b5b32375460a8626cd3f960ddd` (MIT/Apache-2.0),
`image` 0.25.10 (MIT/Apache-2.0), `png` 0.18.1 (MIT/Apache-2.0),
and `tiff` 0.11.3 (MIT). Exact versions and transitive dependencies are in
`server/Cargo.lock`; upstream notices remain with their crate distributions.

GridMap/VoxelGridMap CPU color conversion uses unmodified pinned Rerun palette
sources at `da3164fcb09437b5b32375460a8626cd3f960ddd`, with original upstream
MIT/Apache notices and checksums in
`server/crates/rerun_xr_ingest/src/palettes/`. Mesh simplification uses meshopt
0.6.2 (MIT), with its exact dependency pin in `server/Cargo.lock`.

World labels use the existing licensed Inter font and TextMeshPro resources from
Unity's installed `com.unity.ugui` 2.0.0 package. The mobile SDF shader/includes,
style and line-breaking resources are retained with their original package GUIDs.
The original Unity Companion notice is included under
`Resources/RerunXR/Licenses/TextMeshPro-Unity-LICENSE.md` and packaged verbatim as
`assets/rerun-ui-notices/TextMeshPro-Unity-LICENSE.txt`. A single dynamic 2048²
Inter atlas is generated from the packaged source font; no bundled replacement
font or emoji atlas is imported.

## Managed Zstandard transport codec

The Unity client uses ZstdSharp.Port 0.8.8 (MIT), the Zstandard 1.5.7 algorithm
(BSD-3-Clause), and System.Runtime.CompilerServices.Unsafe 6.1.0 on Android (MIT).
Original terms and exact package/binary provenance are retained under
`clients/unity/Assets/Plugins/RerunXR/Zstd`. Android builds include the unchanged
terms and provenance in `assets/rerun-codec-notices`; the package guard verifies
those bytes. These components add no native decoder ABI.
