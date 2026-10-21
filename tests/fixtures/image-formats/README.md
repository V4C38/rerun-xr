Independent original pinned GPU pixel oracle: all 14 YUV/Bayer formats, each with a nonneutral 4×4 input, odd columns/rows and all four clipped edges. Bayer outputs are linear; YUV outputs are sRGB. The Rust regression quantizes only at the final RGBA8 boundary.

The original WGSL functions and source hashes are recorded in PROVENANCE.json. The compute wrapper changes only the entry point and readback destination. It imports no production decoder.

Regenerate on the external SSD using `scripts/dev run python3 scripts/build-pixel-format-reference.py --sdk <pinned-rerun-checkout> --scratch /Volumes/M2_EXT_1/Development/Builds/m2/pixel-format-oracle`. Review `pixel-formats-golden.json`, then copy it to this fixture. Physical headset performance is not verified by this test.

Planar444 input has exactly three planes. The pinned renderer validates 3N bytes; the SDK's `PixelFormat::num_bytes` incorrectly reports 4N. No padding is fabricated in the recording or fixture.

The additional `pinned-pixel-edges.json` captures 56 original GPU pixels at planar I420 2×2 and4×6. These preserve the pinned viewer's packed-texture V-plane row offset (`height + height/4`), including the observable layout quirk at heights congruent to2 modulo4. Input remains exactly3N/2 bytes; no padding or source modification is fabricated. Regenerate with the same command plus `--edge-dimensions`.

`pinned-color-decode.json` contains168 original GPU normalization/BGR/alpha/nonfinite outputs as IEEE754 bits; `color-decode-inputs.json` is the independent input bitstream. Regenerate with `scripts/build-image-color-reference.py --sdk <pinned-checkout> --scratch <external-SSD-directory>`. Source scalar-image nonfinite tests account for the later OffGrayscale stage: invalid sRGB becomes ERROR_RGBA, whose red channel repeats to white.

`fixture-cases.json` records each of the69 synthetic source image cursors and expected pixels. It supplements authentic recording demonstrations. `scripts/build-image-fixture-reference.py` regenerates this case manifest without loading production converters.
