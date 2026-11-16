# Development

The project contains a Unity/OpenXR headset client, a portable .NET client, a Rust host and a Python assistant companion.

## Prerequisites

Use the Rust version pinned in `rust-toolchain.toml`, Python 3.11+, the .NET SDK and the Unity version in `clients/unity/ProjectSettings/ProjectVersion.txt`. Android builds require Unity Android support, SDK/NDK and the PICO/OpenXR packages specified by the project.

## Build and test

```sh
cargo build --manifest-path server/Cargo.toml --locked -p rerun-xr-server --bins
python3 scripts/run-unit-tests.py all
cargo fmt --manifest-path server/Cargo.toml --all --check
cargo clippy --manifest-path server/Cargo.toml --locked --workspace --lib --bins -- -D warnings
```

Open `clients/unity` in Unity. See [Android builds](ANDROID_BUILD_CONFIGURATION.md), [host distribution](HOST_DISTRIBUTION.md), [connection setup](CONNECTIVITY.md), [bundled examples](BUNDLED_EXAMPLES.md) and the [assistant](../assistant/README.md).

The optional `scripts/dev` launcher uses a local workspace configuration; it is not required for ordinary Cargo/Python commands. See [workspace configuration](EXTERNAL_WORKSPACE.md).

## Verification

`python3 scripts/verify-local.py --existing-build` exercises native-host and portable-client integration. The configured workspace supports `scripts/dev run -- python3 scripts/verify-ui.py --android` for Unity render/input checks and Android packaging. Verification output is build evidence, not a physical-device measurement. Do not start an emulator without explicit authorization.

Keep compiler caches and generated artifacts outside source control. Preserve dataset provenance and third-party notices.

Ordinary Android builds do not embed provider credentials. Public packages are checked by `python3 scripts/verify-public-apk.py --apk PATH`. Explicit private builds require `RERUN_XR_PRIVATE_OPENAI=1` and must not be distributed publicly.

## Current content and documentation workflow

Use the [documentation index](README.md), [catalogue](BUNDLED_EXAMPLES.md),
[loading recipe](EXAMPLE_LOADING.md) and [qualified build](SIX_RECORDINGS_INTEGRATION.md).
The active materialized selection root is `Development/Builds/example-loading`.
Reuse the configured external `CARGO_TARGET_DIR`; install runnable preparation
tools in `Development/Toolchains/rerun-xr/bin`, outside disposable build outputs.

Complete implementation before one full relevant validation pass. Repair failures
with affected checks and actual dependents, retaining valid unchanged results.
Before Unity UI commits, run the required UI/Android gate and inspect screenshots;
create and inspect requested review media before committing, then bind hashes.
For documentation-only changes, inspect formatting, diffs, links and referenced
images; do not run application builds or tests. Documentation commits do not
change an existing APK or the runtime identity bound to review media.
