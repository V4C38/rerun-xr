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
| UR5e Hanoi RGB-D manipulation | Texas A&M University; published by ChangChrisLiu; [pinned dataset card](https://huggingface.co/datasets/ChangChrisLiu/GNN_Disassembly_WorldModel/blob/25acbbffa280702cc321be51c965b847f0924b13/README.md) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Retain original source card, attribution, source/version and accurate selection, stride, compression, depth-mask and authored alignment changes. |
| nuScenes v1.0-mini, scene-0061 | Motional AD Inc. and affiliates; [publisher Dataset Terms](https://www.nuscenes.org/terms-of-use) | **CC BY-NC-SA 4.0 plus Dataset Terms**. Noncommercial use only; retain original terms and attribution. Project copyright in nuScenes Adapted Material, to the extent created, is CC BY-NC-SA 4.0; the separate app code remains MIT. Respect privacy, labelled third-party exceptions, no endorsement/association and downstream rights. |
| HO-Cap | Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang; [release](https://irvlutd.github.io/HOCap/) | Current publisher declaration: CC BY 4.0. Retain source, release-specific licence evidence and attribution; distinguish observations from publisher/model-derived hand/object annotations. |
| OpenNeuro ds000114 | Gorgolewski KJ, Storkey A, Bastin ME, Whittle IR, Wardlaw JM and Pernet CR; [dataset DOI](https://doi.org/10.18112/openneuro.ds000114.v1.0.2) | [CC0](https://creativecommons.org/publicdomain/zero/1.0/); provenance and scientific citation retained. Original defaced T1 is converted to f16 visualisation and orthogonal slices. |
| DimOS Go2 Hong Kong office | Dimensional Inc.; recording contributed by leshy; [exact versioned recording](https://github.com/dimensionalOS/dimos/blob/85935339895e254088ff359e19d9e6713c9a9d9f/data/.lfs/go2_hongkong_office.db.tar.gz) | [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0), Copyright 2025 Dimensional Inc. Normal repository/contributor licence coverage of the actual Git LFS recording; no selected-asset exception found. Retain copyright, licence and selected-data/crop/colour/pose/illustrative display changes. Full source/version/hash evidence is retained separately from runtime qualification. |
| MASt3R-SLAM recording | [Rerun recording collection](https://huggingface.co/datasets/pablovela5620/rrd-examples); original clip provenance still required | Input-footage and reconstruction-recording redistribution rights remain unresolved. MASt3R-SLAM and MASt3R code licences do not by themselves establish the licence of this particular RRD or its source footage. Public distribution is gated. |

Dataset notices describe cropping, frame/point selection, numeric conversion,
derived timing and authored presentation where applicable. No creator endorsement
is claimed. Model weights used for offline preparation are not bundled merely
because an inferred result is visualised. Preserve separate model/asset terms if
such material is distributed. The application and platform SDK dependency notices
below continue to apply independently of these recording data terms.

## Hero model and illustration notices

These materials keep their source grants. The Hanoi hero uses official UR5e
visual meshes under BSD-3-Clause and Robotiq 2F-85 meshes under BSD-2-Clause;
both publisher notices are retained. Its static illustrative pose and attachment
are authored. The live Hanoi RGB-D dataset remains separately CC BY 4.0. Full original notices, source versions,
archive/selected-file hashes, prepared-model hashes and changes are retained in
`preparation/selection-six/rights.json`, adjacent `Brand/*-provenance.json` and
`Brand/*-LICENSE.txt`, and the assembled application Data credits. The Artec
Hand uses the **archive-supplied BY3** grant, even though its current web page
states BY4. The nuScenes introduction uses a downloaded Kenney CC0 compact
hatchback as an explicitly illustrative substitute: the identified Renault Zoe
download requires authentication. No calibrated vehicle identity or sensor rig is
asserted. A permitted hero model does not
license unrelated recording footage. The nuScenes data are noncommercial and
ShareAlike, so an APK containing them is not wholly MIT-licensed or unrestricted
open-source content.

| Model | Creator / source | Licence and modifications | Selected source SHA-256 |
| --- | --- | --- | --- |
| Unitree Go2 standing-pose model | HangZhou YuShu TECHNOLOGY CO., LTD. (Unitree Robotics); [source](https://github.com/unitreerobotics/unitree_ros) | [BSD-3-Clause](https://opensource.org/license/bsd-3-clause). URDF standing pose; 3mm vertex clustering; baked diffuse material/light | `7d19fe48e2e689ee1a032ab99f2a4a8b671d87e73de48d3e65811682a5b48b9e` |
| UR5e with Robotiq 2F-85 | Universal Robots/ROS-Industrial; Robotiq/ROS-Industrial and MuJoCo Menagerie contributors; [source](https://github.com/UniversalRobots/Universal_Robots_ROS2_Description); [gripper source](https://github.com/google-deepmind/mujoco_menagerie/tree/71f066ad0be9cd271f7ed58c030243ef157af9f4/robotiq_2f85) | [BSD-3-Clause AND BSD-2-Clause](https://opensource.org/license/bsd-3-clause); [BSD-2-Clause](https://opensource.org/license/bsd-2-clause). Published visual mesh geometry and hierarchy, source URDF kinematic and visual offsets; authored illustrative six-joint pose and gripper attachment; published zero-joint open gripper pose; authored scale and silver/blue material palette, smooth source normals retained; no collision primitives | `f9fcf2983f27e9b673e5721378202c51d706049d7187e9b3196efe77b25652de` |
| Compact hatchback (illustrative substitute) | Kenney; [Car Kit](https://kenney.nl/assets/car-kit) | [CC0-1.0](https://creativecommons.org/publicdomain/zero/1.0/). Original hatchback-sports mesh and source material colours; authored display scale, smooth normals and TXR2 encoding. Not Renault Zoe geometry or sensor calibration. | `bd5c9d4c3b4bdd254a66b8426563a68b1487ae7a5076df3a2488e6ffed7be64f` |
| Hand | Artec Group inc. / Artec 3D; [source](https://www.artec3d.com/3d-models/hand) | [CC BY 3.0 (archive-supplied grant)](https://creativecommons.org/licenses/by/3.0/). Quadric decimation from 800000 to 50000 triangles; scale, coordinate reflection, smooth normals and illustrative warm material | `66d3291d5285a05fbaa9137972cc80c38cb42f640cb96fd59377beea23465109` |
| MRI scanner | Innerscene; [source](https://www.innerscene.com/api/library/mri-scanner-d575e68d/download) | [CC0-1.0](https://creativecommons.org/publicdomain/zero/1.0/). Original source geometry converted to bounded presentation mesh; authored illustrative scale. | `2ffdb2c45e4aa9d4b7d33619082116c45c438a4fc80e9d7b83e7784cea0bd4a0` |
| Compact camera | Innerscene; [source](https://www.innerscene.com/tools/library/3d-parts/compact-camera-f5cb8504) | [CC0-1.0](https://creativecommons.org/publicdomain/zero/1.0/). Coordinate reflection and illustrative scale; two indexed subdivision rounds; source UV base-colour sampled to vertices; optical glass given opaque dark-blue illustrative finish; source smooth normals retained | `4b804e4fe57632b1263c3017be2f330910bd586a70b4a60fa2dfec3a2a98e102` |

## Rendering and decoding dependencies

The tracked hand skin uses Ultraleap's [GenericHand model](https://github.com/ultraleap/UnityPlugin/blob/08ea531c78d70364ae13d3a02467bbcb6404d582/Packages/Tracking/Hands/Runtime/Models/GenericHand/GenericHand.fbx)
under Apache 2.0. The vendored FBX is unchanged (SHA-256
`47abe80be2bc2ff6ad8012749dec03620ced45d479592bc901bba0b679125853`).
The Unity client aligns and retargets the rig, reflects it for the right hand,
and applies the outline material. The package bundles `Ultraleap-LICENSE.txt`
and the MIT notice for the rim shading adapted from spectacles-dimensional-os
in `assets/rerun-ui-notices/`.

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

### Depth Anything V2 Small (offline banner authoring)

The original menu banner uses a shallow relative depth field authored with
Depth Anything V2 Small (Lihe Yang et al., https://github.com/DepthAnything/Depth-Anything-V2).
The Small model and implementation are licensed under Apache-2.0; see
`licenses/Apache-2.0.txt`. Model weights are not distributed. The source image
remains unchanged; the generated depth is illustrative relief rather than
measured robot geometry. `RerunXR/MenuDepth/banner.json` records source, model
and generated-depth hashes.
