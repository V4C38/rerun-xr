# SDK producer compatibility

The public host paths are verified using the actual Rerun 0.32.0, 0.36.0,
0.38.0 and pinned 0.39.0 SDK encoders. Each version produces both an indexed
RRD file and a live gRPC recording. These are explicitly synthetic regression
fixtures; they do not replace the authentic Go2, RGB-D or ROS demos.

`scripts/verify-sdk-compatibility.py` runs all eight cases against one host binary.
Supply isolated Python environments for the three released Python SDKs and the
`produce-sdk-compat` Rust example built against the pinned upstream SDK for 0.39.
The driver interpreter needs `websockets` and Pillow. For example:

```sh
python scripts/verify-sdk-compatibility.py \
  --server /build/debug/rerun-xr-server \
  --native-producer /build/debug/examples/produce-sdk-compat \
  --sdk-python 0.32.0=/env/sdk-032/bin/python \
  --sdk-python 0.36.0=/env/sdk-036/bin/python \
  --sdk-python 0.38.0=/env/sdk-038/bin/python \
  --output /evidence/new-sdk-matrix
```

The output directory must be new. Each case retains its source reference,
original StoreID, host/producer/verifier logs, protocol assertions and owned host
shutdown receipt. File cases additionally retain the original SDK RRD and its
checksum. A top-level receipt hashes both executable binaries. No token is
written into the receipts. All eight cases must pass for `matrix.json` to say
`passed`; failure leaves the completed subset and original failure logs.

The independent public-wire verifier checks original recording identity and
source entity IDs, exact integer clocks beyond 2^53, parent transforms, point
positions/colors, original image texels and document strings. Seven seeks per
case cover recursive Clear, restore, reverse and repeated cursors while retaining
an unrelated static source. The producers also log scalars; this matrix does not
claim to validate their plot styling. Dedicated plot acceptance covers that.

Local macOS ARM64 acceptance: all eight cases passed against host SHA256
`4c4e911f81553fde3969440e18d082e7b905176275a12f9d714bad665d29e49a`,
27 checks and seven seeks each. Evidence is on the external SSD at
`Builds/sdk-matrix-next/portable-final`. The manual GitHub workflow
`.github/workflows/sdk-compatibility.yml` repeats this matrix on Ubuntu using
locked host dependencies and isolated SDK environments. The actual [Linux x86_64 run](https://github.com/V4C38/pico-rerun-integration/actions/runs/39691128976) passed all eight cases at commit `ec35d34`. Its downloaded logs,
original SDK recordings and verification receipts are retained at
`Builds/sdk-matrix-next/linux-39691128976`. This confirms the producer matrix;
optimized distribution installation and Linux ARM64 qualification remain separate.
