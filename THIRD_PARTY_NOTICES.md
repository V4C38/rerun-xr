# Third-party source notices

`clients/unity/Assets/RerunXRUnityClient/Shaders/Depth.shader` adapts the Turbo colormap polynomial from the pinned Rerun renderer's `shader/colormap.wgsl` to HLSL.

Copyright 2019 Google LLC. Licensed under the [Apache License 2.0](licenses/Apache-2.0.txt).

Colormap design: Anton Mikhailov. GLSL approximation: Ruofei Du. Original approximation: <https://gist.github.com/mikhailov-work/0d177465a8151eb6ede1768d51d476c7>.

The adaptation changes shader syntax and clamps the output to the displayable range. Dependency and SDK licenses remain with their respective distributions.
