Independent original pinned GPU pixel oracle: all 14 YUV/Bayer formats, each with a nonneutral 4×4 input, odd columns/rows and all four clipped edges. Bayer outputs are linear; YUV outputs are sRGB. The Rust regression quantizes only at the final RGBA8 boundary.

The original WGSL functions and source hashes are recorded in PROVENANCE.json. The compute wrapper changes only the entry point and readback destination. It imports no production decoder.

Regenerate on the external SSD using `scripts/dev run python3 scripts/build-pixel-format-reference.py --sdk <pinned-rerun-checkout> --scratch /Volumes/M2_EXT_1/Development/Builds/m2/pixel-format-oracle`. Review `pixel-formats-golden.json`, then copy it to this fixture. Physical headset performance is not verified by this test.

Planar444 input has exactly three planes. The pinned renderer validates 3N bytes; the SDK's `PixelFormat::num_bytes` incorrectly reports 4N. No padding is fabricated in the recording or fixture.
