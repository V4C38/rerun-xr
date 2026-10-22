# Negotiated binary transport compression

A connection may offer `zstd` with protocol minor 1. The host echoes it only when negotiated. Both eager/live and ordinary paged recordings use the same bounded writer. Legacy connections receive unchanged flag-zero binary frames.

Header flag bit 0 means the binary payload is exactly one standard Zstandard frame. The original FourCC, resource layout minor, source entity index and canonical blob ID stay unchanged; compressed payload length describes the wire payload. Resource minor 0 is preserved even on a minor-1 connection. Normalization restores the original flag-zero bytes before typed readers, content validation, caches and GPU uploads. Network segmentation, when negotiated, wraps the compressed frame; a NSEG frame itself is never compressed.

Frames require declared content size and checksum, no dictionary/reserved flags, window and decoded payload at most 64 MiB, no concatenation/skippable/trailing frames, and at most 65,536 bounded blocks. Malformed/checksum/bomb input is rejected before publication. Typed validation still runs on decoded bytes. A valid compressed frame containing an invalid typed payload cannot replace an existing resource.

The host compresses payloads at least 256 bytes at level 1 with a 1 MiB window only when saving at least 16 bytes. One process-wide CPU worker preserves priority control writes. Canonical input/output queue permits remain held until running work actually exits, including cancelled detached jobs. The queued resource already charges twice its canonical size; extra codec workspace of 2 MiB + 64 KiB is reserved before work. Refusing optional codec workspace sends the already-admitted raw frame. No compressed resource cache is retained.

The managed client uses two CPU workers, at most eight pending frames and 256 MiB aggregate temporary staging for compressed inputs, output and conservative decoder-window/workspace. Larger-window decoder contexts are disposed after each job; only two contexts with at most 1 MiB windows may be pooled. Immutable canonical byte arrays are owned by the existing resource cache and are never recycled while a consumer can retain them. This does not claim pooled NativeArray GPU-upload performance.

ZstdSharp.Port 0.8.8 uses netstandard2.1 with its original MIT and upstream Zstandard BSD licenses. Unity Android carries the exact strong-name Unsafe 6 dependency; Editor uses Unity's supplied matching framework assembly. This is a managed IL2CPP path, with no new native ABI plugin. Package provenance, DLL/archive hashes and original licenses live beside the plugins.

Independent original libzstd C-ABI vectors cover both resource minors, malformed inputs, checksums and typed rejection. Production writer tests cover control preemption, legacy delivery, NSEG, cancelled-worker loans and optional-workspace rejection. Managed real fragmented WebSocket tests verify owner-context publication and atomic cache rejection. Fresh Editor replay and signed ARM64 IL2CPP package verification pass as recorded below. Physical headset/WiFi throughput is a hardware gate.

Network forecasts remain conservative canonical-resource costs. The egress meter counts actual compressed bytes and segment overhead; compression does not raise source rate caps or weaken minimum-rate admission. A fresh Editor cache directory is used during transport qualification so persisted canonical resources cannot accidentally bypass the network test.

## Integrated recording verification

The original private Go2 recording and authentic TUM RGB-D recording pass five independent public-wire profiles: legacy minor 0, raw minor 1, zstd, and segmented delivery variants. Forward, reverse and repeated seeks retain byte-identical canonical resources, source IDs and original resource layout minors. Go2 compressed 968,856 canonical bytes into 240,708 wire bytes across 24 frames; RGB-D compressed 346,620 into 196,748 across six frames. Evidence is external `Builds/zstd-next/FINAL-EVIDENCE.json`.

Actual Unity replay passes the original Go2 source/plots/costmap/camera, hide/reopen, reverse identity and 30-second bounded playback checks alongside the real compressed transport predicate. Its camera-focus oracle independently transforms retained local LINE AABB corners into root coordinates and includes declared stroke radii; the calibrated center tolerance remains 1e-4. The preceding failed oracle is preserved rather than overwritten. Evidence: `Builds/zstd-next/root-unity-world-bounds/`.

Signed Android ARM64 IL2CPP packaging and the full retained package guard chain pass. APK SHA-256: `e5f38d1dc252b6581068e4b28e998728a4ff9138816b48a69657fb80e8c0c21c`. Codec metadata and all three licenses plus provenance are present in the APK. Reproduce package checks through `scripts/dev run -- python3 scripts/verify-zstd-package.py --apk <apk> --build-log <log>`. Physical headset decoding/throughput remain unverified.
