# Rerun XR host

This package installs the `rerun-xr-server` native command-line program. It is a private development build; its source and redistribution rights have not been assigned an open-source license. Dependency licenses and source provenance are bundled in the distribution.

Run `rerun-xr-server --doctor` to inspect the installed host and optional FFmpeg decoder. Run `rerun-xr-server --file recording.rrd` to open an existing recording, or `rerun-xr-server --serve 127.0.0.1:9876` for local Rerun SDK input. The host prints a local authentication token for the XR client. Protocol version1 is independent of host releases, whose0.39 series tracks the pinned Rerun0.39 SDK.

FFmpeg is optional and is never downloaded automatically. Ordinary spatial/image/plot replay and the built-in AV1 decoder do not require it. H.264/H.265/VP8/VP9 host JPEG fallback needs FFmpeg on PATH or `RERUN_XR_FFMPEG=/absolute/path/to/ffmpeg`. On macOS install it separately with `brew install ffmpeg`; on Debian/Ubuntu use `apt install ffmpeg`.

Only packages actually built and smoke-tested for their platform are made available. A macOS ARM64 package cannot run on Linux or an Intel Mac. Installing a prebuilt wheel needs no Rust compiler; building a source distribution needs the pinned Rust toolchain and native C/C++ build tools.
