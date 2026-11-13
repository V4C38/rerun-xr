# Host distribution

`rerun-xr-server 0.39.x` tracks the pinned Rerun 0.39 SDK. The headset wire protocol remains `rerun-xr/1`; internal Rust workspace libraries retain their own development versions. Current host packages are private prereleases (`0.39.0-dev.0`, Python `0.39.0.dev0`). No registry, GitHub release, Homebrew tap or store publication is performed by the build scripts. The project has no assigned open-source redistribution license; third-party components retain their original licenses and notices.

## Build and verify

Install Rust 1.96.0, Python 3.11+ for build tooling, and native C/C++ build tools. The pinned AV1 decoder requires NASM 2.14+ for x86_64 assembly builds; ARM builds use the C toolchain assembler. Build tooling uses `maturin==1.15.0`; the wheel installs the native host and its sibling audio decoder worker and has no Python runtime dependencies. Set cache, target, output and install directories to external storage. A Python 3.9+ interpreter is required for pip installation, not for the native archive.

```sh
python -m venv /external/builds/host/tools
/external/builds/host/tools/bin/python -m pip install maturin==1.15.0
SOURCE_DATE_EPOCH=$(git log -1 --format=%ct) python scripts/build-host-distribution.py \
  --source . --out /external/builds/host/dist --target-dir /external/builds/host/target \
  --profile release --jobs 1 --maturin /external/builds/host/tools/bin/maturin
```

The builder uses `--locked`, the exact SDK commit and Cargo.lock. It creates a platform-native archive, complete Rust source archive (including compiled runtime fixtures), maturin wheel, checksum-pinned Homebrew formula, `SHA256SUMS`, dependency/license inventory and `distribution-manifest.json`. A per-file `SOURCE_FILES.json` in both archives makes the server source hash independently checkable. Source/lock/native hashes and the actual Rust compiler/target/profile are recorded. Repeat archive and wheel builds must be byte-identical for the same native artifact and source timestamp; this does not claim compiler-level bit reproducibility across machines or toolchains. `--profile dev` creates explicitly identified development artifacts, never an implicitly optimized release.

The expected targets are macOS ARM64, Linux x86_64 and Linux ARM64. A target becomes available only after its native build and clean-prefix smoke checks pass. Linux libc compatibility must match the emitted wheel tag/native build; an ARM64 filename alone does not establish compatibility with an older Jetson OS. Windows and Intel Mac artifacts are not produced. macOS Developer ID signing/notarization and external publication are separate gates; locally tested ad-hoc-signed binaries are not represented as notarized downloads.

## Install locally

Verify `SHA256SUMS` against the chosen artifact before installing. Until an official registry release is published, use the exact local artifact rather than an unverified package with the same registry name.

```sh
# Native archive: no Python or Rust runtime required.
tar -xzf rerun-xr-server-0.39.0-dev.0-aarch64-apple-darwin.tar.gz -C /external/install/native
/external/install/native/bin/rerun-xr-server --doctor

# Python wheel: a clean virtual environment keeps the install local.
python -m venv /external/install/python
/external/install/python/bin/python -m pip install --no-index --no-deps ./rerun_xr_server-*.whl
/external/install/python/bin/rerun-xr-server --version

# Cargo: unpack the complete source archive, then install the binary package.
cargo +1.96.0 install --locked --path ./server/crates/rerun-xr-server \
  --root /external/install/cargo --target-dir /external/builds/host/target
```

`cargo binstall` can use the local manifest and generated archive URL (before publication use a trusted local artifact server):

```sh
cargo binstall --manifest-path ./server/crates/rerun-xr-server/Cargo.toml \
  --pkg-url http://127.0.0.1:PORT/ARCHIVE.tar.gz --pkg-fmt tgz \
  --bin-dir 'bin/{ bin }{ binary-ext }' --strategies crate-meta-data --allow-insecure-http \
  --root /external/install/binstall --no-confirm rerun-xr-server@0.39.0-dev.0
```

`--allow-insecure-http` is used only for this loopback test server; published artifact URLs use HTTPS and do not require it.

For repeatable local packaging tests, `prepare-isolated-homebrew.py --from /opt/homebrew --prefix /external/builds/host/test-brew` copies the existing Homebrew engine and its tap templates into a fresh APFS prefix. The verifier creates a local test tap there. It redirects Homebrew, Ruby and bundler caches to that prefix; no global install or tap is used.

The generated formula installs the same native bytes and notices. Its release URL is a build output, not evidence that a release/tap exists. A release owner regenerates the formula/checksum for the accepted binary, then publishes through a separately authorized release process. Local tests use an isolated Homebrew prefix and the exact generated formula with only its URL redirected to the checked local artifact; they do not modify the machine's normal Homebrew prefix.

`verify-host-install.py --binary /absolute/path/rerun-xr-server --output REPORT.json` tests the actual installed executable: correct host/SDK/protocol version, bounded optional-decoder diagnostics, ordinary fixture startup with FFmpeg absent, health, rejection of an incorrect token, authenticated scene extraction and binary-resource delivery. It owns and stops its test server. The packaging driver uses this same test for native, wheel, Cargo, binstall and Homebrew installs.

For an available original Go2 recording, `verify-host-recording.py --binary /absolute/installed/rerun-xr-server --recording /absolute/go2-ar-nyboesgade-1.rrd --paging-cache /external/builds/host/source-cache --output REPORT.json` checks the fixed source checksum, actual source store, repeat/reverse paused cursors and changing original PNTS payloads through the installed executable. Run it separately for each installed route. It records installed host/worker hashes and owns and stops its loopback server; it makes no headset or robot execution claim. The original recording is not redistributed in the host package. The separate `verify-host-public-source.py --binary native=/absolute/installed/rerun-xr-server --expect-routes native --cache /external/builds/host/public-source-cache --output /external/builds/host/public-source-proof` gate downloads only the checksum-pinned official DNA RRD in `packaging/host-public-source.json` (or verifies the same unchanged bytes supplied with `--source`). Repeat `--binary route=/absolute/installed/rerun-xr-server` for every route and list all expected names in `--expect-routes`; a missing route fails qualification. It checks original source paths/cardinalities, independent helix coordinates, changing data, reverse/repeated seeks and exact corresponding canonical PNTS/LINE bytes across installs. DNA is Rerun's educational synthetic example, not authentic robot or headset evidence.

## Optional FFmpeg

`rerun-xr-server --doctor` reports the selected FFmpeg path, probe result, host platform, host version, pinned SDK and protocol. FFmpeg is optional and is never fetched automatically. Ordinary spatial/image/plot replay and native AV1 decoding do not require it. Host H.264/H.265/VP8/VP9 decoding/JPEG fallback needs a separately installed executable. A missing decoder leaves the source diagnostic visible.

Use `brew install ffmpeg` on macOS or `apt install ffmpeg` on Debian/Ubuntu, or set `RERUN_XR_FFMPEG` to its absolute executable path. An invalid explicit override is diagnosed rather than silently replaced by a different PATH executable. The version probe has a two-second deadline and bounded output. This package does not redistribute FFmpeg or its shared libraries.

## Notices and provenance

The distribution preserves exact declared Cargo license expressions, locked source/checksum identity, original license texts and repository/source URLs. Missing published license files are supplemented from the precise upstream VCS commit, with URLs/checksums retained under `packaging/host-license-sources`. Two crates omit an upstream license file: their original Cargo declarations/source are retained alongside clearly labelled canonical SPDX terms, without inventing copyright owners/dates. The inventory is a dependency-graph notice set, not a new license grant or a legal conclusion. Optional external FFmpeg remains outside the bundle.

## Audio worker and package identity

Every install route includes both `rerun-xr-server` and `rerun-xr-audio-worker` in the same executable directory. Cargo builds use `--bins`; the source archive retains the real `src/bin/rerun-xr-audio-worker.rs` target. Native archives, pip wheels, cargo-binstall and the private Homebrew recipe retain exact admitted binary hashes for both commands. Cargo source installation compiles both from the locked source map. The worker uses pinned Symphonia 0.6.1 with a 32 MiB Rust heap bound; it does not require FFmpeg. Its bounded JSON stdin/stdout protocol is internal, and `--version` is its only public CLI option.

`--doctor` probes the sibling's exact host version and SDK revision with a bounded two-second/64 KiB version check. An optional `RERUN_XR_AUDIO_WORKER` override must name an absolute executable; discovery never searches PATH or the current directory. Missing, incompatible or stalled workers are explicit audio diagnostics and do not block ordinary non-audio replay. Package verification also supplies malformed bounded input to the real installed worker and checks its structured error response. It then decodes the provenance-labelled synthetic PCM WAV supplement through that same installed worker, checks output format/cardinality and every original integer sample position. This supplements genuine recording replay; it is not an authentic microphone recording.

The manually dispatched CI workflow exercises native/pip/Cargo/binstall on all three native build targets and the fifth Homebrew route on macOS ARM64. Its independent cargo-binstall tool is fetched from checksum-pinned official v1.26.0 assets. Homebrew runs in a cloned temporary engine/prefix, with analytics and automatic updates disabled; it never installs into the runner's normal prefix. The same CI job runs the public-source equivalence gate across all installed routes and retains only verification JSON, never a private Go2 recording or its upload. The source archive includes the installer/tool provenance, packaging regression tests, Audio WAV supplement and CI recipe so those checks can be repeated from the archive. Linux ARM64 and x86-64 routes pass the archived native CI checks described below. Nothing uploads a public release or publishes a registry/tap package.

Tool URL/checksum provenance is recorded in `packaging/host-install-tools.json`; current runner labels are documented by [GitHub](https://docs.github.com/en/actions/reference/runners/github-hosted-runners).

## Historical qualification

The expanded source/goal runtime at `f8c86e1` passes all five fresh-prefix macOS ARM64 routes (native archive, pip, Cargo, binstall and isolated Homebrew). Every route passes doctor/authentication and actual 48,000-frame Audio worker decoding. All five installed hosts pass fresh original-Go2 repeated/reverse probes and pinned public-DNA independent comparisons. Twelve tests pass from the extracted source archive. DNA is supplemental educational data; private Go2 data/captures are not redistributed.

Native host SHA-256: `768e87ca0614805ba258f53ecadd6be4a475788f489b02926cbc5e5ac0fed506`; worker: `ffc000d9881c19983829cb1caea3f6874c9298d4c1689827b5ce60fe950596f6`. These exactly match the binaries used for accepted source replay and goal feedback. Cargo reproduces both exact binaries locally. Native/source archives and wheels repeat byte-identically at fixed epoch `1792629084`; this does not claim cross-machine compiler reproducibility. The target inventory contains 564 dependency records, 358 license texts and zero missing texts.

External artifacts: `Builds/distribution-expanded-next/root-artifacts-v2`; artifact manifest SHA-256 `b667ca3361c713494e052513a39c1746e5fc06a78a6abdfc7421409cf2305a39`. `qualification-v2/receipt.json` and `ARTIFACT-COMMIT-BINDING.json` bind the final committed source (1,103 paths, with explicitly regenerated legal inventory) to its actual installed binaries. The frozen 71-file qualification manifest is `qualification-v2/FINAL-MANIFEST.json` (SHA-256 `75673b5e5b9fe72ff1490601ecf8eb658e1066be49b029ed82df9c1e23ba6f2b`). Earlier baseline receipts remain frozen separately.

Fresh native three-platform [CI run 39718366426](https://github.com/V4C38/pico-rerun-integration/actions/runs/39718366426) targets the same commit. All three native jobs passed. On 23 October, the archived artifacts were rechecked against all 455 committed server files, binary machine types and every install/public-source report. macOS passes five installation routes; each Linux target passes native/pip/Cargo/binstall. The independent receipt is `Builds/distribution-expanded-next/ci-artifacts/run-39718366426/independent-final-verification.json`, SHA-256 `d2cdae5bfb22f86d0073656c770fa3bde0d5be92be137399cf6f387bab7df33b`. This is archived CI evidence; current remote status could not be fetched without GitHub authentication. Developer ID/notarization, registry/tap/release publication and physical-device/store gates remain separate.

## Current release candidate

See [release qualification](RELEASE_QUALIFICATION.md) for current uncommitted-source qualification and artifact provenance. The receipts above remain historical and are not reused as current-build results.
