# Third-party source notices

Original Rerun XR application code and documentation are licensed under the
[MIT License](LICENSE), copyright 2026 Rerun XR contributors. Existing third-party
code, packages, datasets, models, media, fonts and platform SDKs retain their
own copyrights and licences. The MIT grant does not relicense those materials.
The noncommercial intent of this project does not remove their conditions.

## Example recording data

The six-recording selection contains assets governed separately from application
source code. Source/notice hashes and release decisions are recorded in
`preparation/selection-six/rights.json`; the integrated catalogue packages the
corresponding original terms and data notices. A successful build or playable
recording does not itself establish permission to publish its contents.

| Recording | Creator/source | Applicable data terms |
| --- | --- | --- |
| AIST large-towel folding | National Institute of Advanced Industrial Science and Technology (AIST), Motoda et al.; [dataset](https://aistairc.github.io/aist_bimanip_site/) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Retain creator, source and licence credit and describe episode selection, conversion, authored layout and derived nominal timing. |
| PandaSet | Scale AI and Hesai Technology; [publisher](https://github.com/scaleapi/pandaset-devkit) | CC BY 4.0 plus the publisher's original Dataset Terms, which remain separate from the Apache-2.0 devkit code licence. Retain terms and attribution and describe selected cameras/point subsets and conversion. |
| HO-Cap | Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang; [release](https://irvlutd.github.io/HOCap/) | Current publisher declaration: CC BY 4.0. Retain source, release-specific licence evidence and attribution; distinguish observations from publisher/model-derived hand/object annotations. |
| OpenNeuro ds000114 | Gorgolewski KJ, Storkey A, Bastin ME, Whittle IR, Wardlaw JM and Pernet CR; [dataset DOI](https://doi.org/10.18112/openneuro.ds000114.v1.0.2) | [CC0](https://creativecommons.org/publicdomain/zero/1.0/); provenance and scientific citation retained. Original defaced T1 is converted to f16 visualisation and orthogonal slices. |
| DimOS Go2 Hong Kong office | Dimensional; [recording introduction](https://github.com/dimensionalOS/dimos/pull/1991) | Repository code is Apache-2.0. Recording-specific imagery/data redistribution coverage remains unresolved; public distribution is gated until source-specific permission is established. |
| MASt3R-SLAM recording | [Rerun recording collection](https://huggingface.co/datasets/pablovela5620/rrd-examples); original clip provenance still required | Input-footage and reconstruction-recording redistribution rights remain unresolved. MASt3R-SLAM and MASt3R code licences do not by themselves establish the licence of this particular RRD or its source footage. Public distribution is gated. |

Dataset notices describe cropping, frame/point selection, numeric conversion,
derived timing and authored presentation where applicable. No creator endorsement
is claimed. Model weights used for offline preparation are not bundled merely
because an inferred result is visualised. Preserve separate model/asset terms if
such material is distributed. The application and platform SDK dependency notices
below continue to apply independently of these recording data terms.

## Rendering and decoding dependencies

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
