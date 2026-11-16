# Optional workspace launcher

The optional launcher checks the configured volume UUID, mount, checkout, Unity version and PICO executable. Settings are stored locally in `~/.config/rerun-xr/workspace.json`. This machine-specific file is outside Git; [the example](../config/workspace.example.json) describes its fields. The UUID intentionally changes after formatting: update the configuration only after verifying the replacement disk.

## Launching

```sh
~/.local/bin/rerun-xr check
~/.local/bin/rerun-xr shell
~/.local/bin/rerun-xr hub
~/.local/bin/rerun-xr unity
~/.local/bin/rerun-xr pico
~/.local/bin/rerun-xr usage
```

Finder can launch `~/Applications/Rerun XR Workspace.app`. It starts the existing Unity Hub with the environment used by terminal commands. Start Unity through `unity`, or start Hub through `hub` before opening an Editor from it. Close an already-running Hub before switching into this environment, because a singleton process retains its original environment. Launching other installed applications directly bypasses project guards and environment settings. Use your existing code editor normally; launch builds through `scripts/dev` or the guarded project shell.

`scripts/dev` in the repository is the source of the installed `~/.local/bin/rerun-xr` copy. After editing it, synchronize the installed copy with `cp scripts/dev ~/.local/bin/rerun-xr`. The internal copy remains callable when the SSD is absent and reports the missing or incorrect volume before accessing the external workspace. No global shell files or launchd environment variables are changed.

## Storage

All paths below are relative to the local configuration's `development_root`.

| Component | Destination / configuration |
| --- | --- |
| Unity 6000.3.26f1 | `Applications/Unity/6000.3.26f1/Unity.app` |
| Bundled Android SDK/NDK/OpenJDK | `Applications/Unity/6000.3.26f1/PlaybackEngines/AndroidPlayer` (observed Hub installation layout) |
| Unity Hub Editor destination | `Applications/Unity`, configured by Hub CLI |
| Unity Hub downloads | `Downloads/Unity`, Hub's `secondaryDownloadLocation.json` preference |
| Unity global package cache | `Caches/Unity`, `UPM_CACHE_ROOT` |
| Unity Asset Store downloads | `Caches/UnityAssetStore`, `UNITY_ASSET_STORE_CACHE_PATH` |
| Rust toolchains | `Toolchains/rustup`, `RUSTUP_HOME`; repository pins `rust-toolchain.toml` |
| Cargo registry, Git dependencies and rustup proxies | `Caches/cargo`, `CARGO_HOME` |
| Cargo compilation | `Caches/cargo-target`, `CARGO_TARGET_DIR` |
| Installed preparation/host tools | `Toolchains/rerun-xr/bin`; retained outside disposable builds |
| .NET CLI, NuGet packages / HTTP / plugins | `Caches/dotnet`, `Caches/NuGet`, `DOTNET_CLI_HOME` and `NUGET_*` |
| .NET intermediates and binaries | `Builds/dotnet`, `UseArtifactsOutput=true`, `ArtifactsPath`, and build wrapper `--artifacts-path` |
| Gradle | `Caches/gradle`, `GRADLE_USER_HOME` |
| Unity GI cache | `Caches/UnityGI`; the wrapper passes `-giCustomCacheLocation` before Editor startup |
| Python downloads and bytecode | `Caches/pip`, `Caches/uv`, `Caches/python`, `PIP_CACHE_DIR`, `UV_CACHE_DIR`, `PYTHONPYCACHEPREFIX` |
| Python environments | `.venv` in the external checkout; create via the wrapper |
| Standalone Android SDK | `SDKs/Android`, `ANDROID_HOME` and `ANDROID_SDK_ROOT` |
| Android virtual devices | `Caches/Android/avd`, `ANDROID_AVD_HOME` |
| Android emulator temporary files | `Temporary/pico-rerun-integration/android`, `ANDROID_TMP` |
| PICO tools and CLI | `Applications/PICO`, `Toolchains/npm`; see verification record for inspected storage |
| npm packages and cache | `Toolchains/npm`, `Caches/npm`, project-scoped npm prefix/cache |
| Recordings, fixtures, medical volumes and splats | `Datasets`, exposed as `RERUN_XR_DATASETS` |
| APKs, native binaries and releases | `Builds`, exposed as `RERUN_XR_BUILDS` |
| Temporary data | `Temporary/pico-rerun-integration`, `TMPDIR`, `TMP`, `TEMP`, plus JVM `JAVA_TOOL_OPTIONS=-Djava.io.tmpdir=...` |

Unity's bundled Android tools stay alongside the Editor, on the SSD. When installed, the wrapper exposes their SDK, NDK and Java paths through `ANDROID_HOME`, `ANDROID_SDK_ROOT`, `ANDROID_NDK_HOME`, `ANDROID_NDK_ROOT` and `JAVA_HOME`. `SDKs/Android` is reserved for a separately installed SDK and is not populated automatically. Existing system Git, Node, .NET, Python, Homebrew and credentials remain in their original locations. Android's existing ADB keys remain under the real home directory. Licenses, authentication and small application preferences remain internal.

PICO Developer Center 1.5.0 is in `Applications/PICO`. The CLI is installed under `Toolchains/npm`; its OS 6.1 emulator binary and system image are in `Applications/PICO/tools/6.1/emulator`. Virtual device `RerunXR` stores writable data in `Caches/PICO/avd`. PICO's JDK bootstrap lives in `SDKs/PICO-JDK`; the normal project environment uses Unity's bundled JDK 17.

The following application storage locations have no usable location setting in the installed versions. They are targeted symlinks, created while the affected applications were stopped. Their exact source/target mapping is recorded and checked in the local workspace configuration:

| Internal entry point | External destination |
| --- | --- |
| `~/.pico/avd` | `Caches/PICO/avd` |
| `~/.pico/cli/cache` | `Caches/PICO/cli-cache` |
| `~/.pico/cli/logs` | `Builds/PICO/logs` |
| `~/.pico-cli/cache` | `Caches/PICO/agent-cache` |
| `~/.pico/primer-cli/jdk` | `SDKs/PICO-JDK` |
| `~/Library/Application Support/PICO_Developer_Center_Downloads` | `Downloads/PICO-Developer-Center` |
| PICO Developer Center `stream_service_darwin_runtime` | `Applications/PICO/streaming-runtime` |
| PICO Developer Center `Code Cache` | `Caches/PICO/DeveloperCenter-code` |
| PICO Developer Center `logs` | `Builds/PICO/DeveloperCenter-logs` |
| `~/Library/Caches/unityhub-updater` | `Caches/UnityHub-updater` |

PICO Developer Center also receives Chromium's supported `--disk-cache-dir` setting. Its small preferences, cookies and credentials stay internal. System-level PICO streaming services have not been installed; those installers may require a fixed system location and should be evaluated separately if live preview is needed.

## Builds and data

```sh
scripts/dev build rust
scripts/dev build dotnet path/to/project.csproj
scripts/dev run -- python3 scripts/verify-ui.py --android
scripts/dev run -- python3 -m venv .venv
scripts/dev run -- cargo test --manifest-path server/Cargo.toml
scripts/dev run -- dotnet test path/to/tests.csproj
```

The Rust host and Unity application are implemented. Use [development](DEVELOPMENT.md) and [UI qualification](UI_REGRESSIONS.md) for current product build/test commands. Android output stays under `RERUN_XR_BUILDS` with the configured IL2CPP/ARM64/Vulkan settings. Output arguments explicitly supplied to tools can override environment defaults; use external destinations. Keep portable manifests and project settings free of machine-specific absolute paths.

Historical storage-setup probes (not product qualification):

```sh
scripts/dev run -- python3 scripts/smoke-builds.py rust
scripts/dev run -- python3 scripts/smoke-builds.py dotnet
scripts/dev run -- python3 scripts/smoke-builds.py unity
scripts/dev run -- python3 -m unittest discover -s tests -v
```

The probes create disposable projects under external `Temporary/storage-smoke`. They restore real dependencies for Rust/.NET and build a Vulkan, IL2CPP/ARM64 Android APK in Unity. They do not qualify the implemented application; current product checks are documented in [development](DEVELOPMENT.md).

Large datasets and disposable outputs are ignored by Git. Keep textual golden protocol fixtures in source control; put binary source recordings in `Datasets`, referenced by documented fixture manifests/checksums. Disk usage is available through `usage`; guarded commands report low space. Before large builds, check for at least 30 GiB free and remove only confirmed obsolete, unused reproducible outputs.

## Maintenance

Logs, installation manifests, preference backups, and the pre-installation internal disk baseline are in external `Setup`. Do not unmount or disconnect the SSD while a build, Editor or emulator is running. Close those processes, then eject through macOS. Reconnect at the configured mount before launching again.

To remove compatibility integration later, remove only the internal symlink, `~/.local/bin/rerun-xr`, the Finder application, and the local configuration. The checkout remains on the SSD. Do not replace an unavailable mount with a local directory.

Official configuration references: [Unity Hub CLI](https://docs.unity.com/en-us/hub/use-hub-cli), [Unity package cache](https://docs.unity3d.com/6000.0/Documentation/Manual/upm-config-cache.html), [PICO resource downloads](https://developer.picoxr.com/resources/), [PICO CLI storage layout](https://developer.picoxr.com/document/pico-cli/config/), and [PICO emulator requirements](https://developer.picoxr.com/document/spatial-toolkit/install-pico-emulator/).

Reuse the shared Cargo target for compatible sequential builds. Preserve installed
tools, active processes, evidence, and the latest validated build plus one rollback
build per platform. Remove task-specific intermediate outputs after qualification;
never blanket-clean the shared cache. Inspect processes/open files before deletion
and measure actual filesystem free space before and after cleanup. Review videos
live directly in `Review Data`, with images under `screenshots`, provenance under
`metadata`, and voice auditions under `voice`; preserve `soundscape`.
