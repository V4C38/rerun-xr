# Video adapters

The Android AAR uses Android platform `MediaCodec` with an `ImageReader` surface.
There are no FFmpeg libraries in the Android package. Codec availability is queried
from hardware `MediaCodecList` entries and dimensions are checked before negotiation.
A codec configuration or output failure is reported to the server for JPEG fallback.
Absent source/output color metadata uses BT.601 limited, visibly marked inferred,
matching the pinned FFmpeg input default even for HD recordings. Explicit source
or decoder-output metadata takes precedence.
Physical-device codec, throughput, thermal behavior, and vendor crop/color metadata
remain hardware verification gates.

Each decoder has at most 32 encoded packets / 8 MiB and three packed Y/UV output
slots. The Android process reuses at most six direct-buffer slots across generation
changes (20,760,576 bytes at the 2,304,000-pixel ceiling). Queues stop consuming
encoded samples when output leases are full. Input credit is returned only after
MediaCodec or libavcodec consumes a sample. Driver/internal codec allocations are
separate platform allocations; measurements on the target device remain required.

The Editor adapter links the host's installed FFmpeg shared libraries. Its three
output slots per decoder use the negotiated pixel ceiling, capped at 2,304,000.
It is enabled only for macOS ARM64 Editor and is excluded from Android and desktop
players. The installed Homebrew libraries currently require macOS 15 or later.
FFmpeg is not vendored or redistributed by this adapter; the local installation's
license and build configuration are captured in generated provenance. See the
FFmpeg installation's own license terms when distributing a standalone Editor setup.

Run `scripts/dev run python3 scripts/build-video-decoder.py --install` to rebuild
both plugins. Outputs, toolchain versions, source hashes, linkage, and checksums are
written to the external SSD `Builds/video-decoder/provenance.json`; installed copies
are included in StreamingAssets for Android package verification.

Regression checks:

- `native/video_decoder/tests/YuvPlanesTest.java`: padded rows, pixel stride, crop
  origin, buffer position preservation, and invalid bounds on the standard JVM.
- `scripts/dev run python3 native/video_decoder/tests/editor_decode.py`: independent
  FFprobe B-frame ordering/source PTS, flush at EOF, and three-output lease pressure.
- Unity `VideoDecoderVerification.VerifyAndExit`: production C# worker, all original
  PTS values, sample acknowledgements, and decoded NV12 hashes from independent FFmpeg.
- Unity `VideoRenderingVerification.Verify`: production uGUI YUV shader and true
  integer uniforms against the original pinned Rerun WGSL's Metal float outputs.
- `scripts/dev run python3 scripts/build-yuv-oracle.py`: regenerate WGSL goldens.

Synthetic B-frame fixtures supplement authentic recording acceptance; they are not
claimed as real-recording evidence.
