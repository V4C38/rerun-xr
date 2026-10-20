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
