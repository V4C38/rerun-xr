# Native image decoder

Build both supported plugins with `scripts/dev run -- python3 scripts/build-image-decoder.py`.
This workstation uses macOS ARM64 Editor and Android ARM64 (API 29+, IL2CPP).
Other Editor architectures produce an explicit capability diagnostic until built for that architecture.
CMake and the Unity-bundled NDK are required. Sources, intermediate files and caches go under
external `RERUN_XR_BUILDS/image-decoder`; dependencies are downloaded from pinned GitHub release
archives and verified by SHA-256. Complete licenses are in `licenses/`.

`rx_decode(input, length, format, width, height, output, capacity)` is C ABI version 1.
Dimensions are checked against the encoded header before decompression. The caller owns both
buffers; output is top-first straight RGBA8. Return 0 means success; 1 invalid arguments/limits,
2 malformed/decode failure, 3 dimension mismatch. Output is undefined on failure.
The function never allocates GPU resources, calls Unity or retains caller pointers.
The IMG format and existing 921,600 pixel / 4 MiB encoded limits are unchanged.

The managed queue reserves output before calling native code, uses one worker and at most two
waiting jobs, and holds at most 16 MiB including completed upload buffers and 16 KiB row staging
headroom. Internal codec scratch memory and the compressed BlobCache have separate bounds;
the output limit is not a total process memory limit. JPEG internal memory is capped at 16 MiB.
Queued jobs retain references to existing compressed cache arrays rather than copying them.
An obsolete active decode finishes within codec limits, then its result is discarded. Reset
increments the session generation; scrub cancellation also checks job identity. Dispose joins
the worker. Workers contain no Unity references, and the portable tests exercise them independently.

`WalkingSkeletonBuild.Configure` imports/configures the plugins and stores the image-plane
material in the generated scene. Missing artifacts fail build preparation explicitly.
Committed plugins allow replay without an implicit network build. Rebuild after changing native
sources; the verifier rebuilds the host plugin before running ABI checks.

Checks: `scripts/dev run -- python3 scripts/verify-local.py`,
`CorrectiveVerification.Run` in Unity, then `scripts/dev run -- python3 scripts/verify-image-replays.py`.
Android packaging confirms ARM64 ELF dependencies and the exported ABI; executing that ABI through
IL2CPP still requires an Android/PICO device or emulator. Packaging alone cannot establish a runtime load.
