# Setup verification — 19 October 2026

External storage setup is complete. The original product milestones M0–M7 have not begun.

## Disk and repository

- Verified the physical device immediately before erasing by resolving the mounted volume: USB, external physical storage, model `MZVLB256HAHQEXD7`, 256,060,514,304 bytes. The disk identifier was resolved at execution time.
- Erased with GUID Partition Map and case-insensitive APFS, named `M2_EXT_1`.
- New volume UUID: `4B3F0CD6-F02A-4681-945E-50BBE5E09011`.
- Ownership enabled through macOS administrator authentication. Write, case-insensitivity, symbolic-link and executable-file probes passed.
- Canonical checkout: `/Volumes/M2_EXT_1/Development/Repositories/pico-rerun-integration`.
- `origin`: `https://github.com/V4C38/pico-rerun-integration.git`. Remote access, repository operations and filesystem checks passed. The remote is empty; these new files remain local and uncommitted.
- `/Users/johannestscharn/Repositories/pico-robot-lab` resolves to the canonical checkout.
- `docs/IMPLEMENTATION_BRIEF.md` is byte-for-byte identical to the supplied `Downloads/brief.md`, including all M0–M7 milestones. SHA-256: `660beaeb4fc1ba315693344ebed85fd4fc5d10658854a4cd0f2273bdb61e0edd`.

## Installed tools and launch paths

| Component | Verified result |
| --- | --- |
| Existing Unity Hub | Kept internally; Editor/download destinations configured externally before installation. Finder launcher starts this existing application with the project environment. |
| Unity Editor | ARM64 `6000.3.26f1`, externally installed through Hub; launch and batch build passed after user license activation. |
| Android modules | External sibling `PlaybackEngines/AndroidPlayer` contains SDK, NDK r27c (`27.2.12479018`), OpenJDK `17.0.18`, platforms 34/35/36/37.0, build tools, CMake and command-line tools. Android 35 sources were added for PICO diagnostics. |
| PICO Developer Center | Version 1.5.0 ARM64; application signature verified and executable launched from external `Applications/PICO`. Download, runtime and large-cache destinations inspected/configured. |
| PICO CLI | Version 0.6.0, externally installed under `Toolchains/npm`. |
| PICO emulator | Version 6.1.0.0; complete bundle checked against the official archive CRCs; native version command succeeds. Root: `Applications/PICO/tools/6.1/emulator`. System image: `system-images/system-images/system.img` (6,982,467,584 bytes). |
| PICO writable device data | CLI created and listed managed AVD `RerunXR`; its data resolves to external `Caches/PICO/avd/RerunXR.avd`. A write probe passed. Native emulator logs honor external `ANDROID_TMP`. |
| Rust | Toolchain 1.96.0 and rustup proxies installed externally. Existing internal Rust installation retained. |
| .NET | Existing SDK 9.0.203 retained; project NuGet caches and build intermediates/outputs configured externally. |
| Existing code editor | No separate Cursor installation/profile remains. Existing Cursor setup is untouched by the final integration. |

GUI process checks confirmed external `CARGO_HOME`, `RUSTUP_HOME`, `UPM_CACHE_ROOT` and `TMPDIR` in Unity Hub and PICO Developer Center. All project launches also set Java's `java.io.tmpdir`; Java otherwise bypasses `TMPDIR` on macOS. Shell startup files remain unchanged.

## Builds and safeguards

- Rust smoke: restored `serde_json` and dependencies into external Cargo caches, compiled and executed successfully. Output in `Builds/cargo`.
- .NET smoke: restored `Newtonsoft.Json` into external NuGet cache, compiled and executed successfully. Both intermediates and binaries in `Builds/dotnet`; no project-local `bin`/`obj` fallback.
- Unity smoke: created/imported an external disposable project and built a Vulkan, linear-color, IL2CPP/ARM64 Android APK. Output: `Builds/storage-smoke/unity/rerun-xr-storage-smoke.apk` (about 23 MiB). Bee/import/IL2CPP intermediates remained in external `Temporary/storage-smoke/unity`; Gradle and package caches remained external.
- Nine guard tests passed: valid volume, absent mount, wrong UUID, wrong mount, internal disk, wrong filesystem, missing required storage link, symlink escape and low-space warning.
- Real installed launcher tests with an unavailable mount and an incorrect UUID both refused to execute a marker command. No internal replacement mount/directory or marker was created.
- Required storage links are checked before launching. The installed internal launcher matches repository `scripts/dev`, remains available with the SSD disconnected, and warns below 30 GB SSD free.

## Disk usage

At the final audit (2026-10-19T22:15:10.091795+02:00):

- External SSD free: 219.18 GB (204.13 GiB), above the 30 GB warning threshold.
- Internal available space: 22.66 GiB before installation; 20.20 GiB after builds.
- Internal Data volume used-space increase: 0.46 GiB. Free space also reflects other volumes in the shared APFS container; macOS swap allocation reached 9 GiB during the GUI/build checks. This is a whole-machine comparison, not exclusive attribution to the project.
- Audit found and corrected PICO's internal JDK bootstrap, about 3 GB of Java temporary downloads, and Unity Hub updater downloads. They now reside externally with supported JVM/temp settings or guarded targeted links.
- Final scan found no newly modified internal cache/temporary files over 100 MB in the audited user cache and temporary directories. Existing unrelated caches were retained.

Detailed disk baseline, final JSON, path/environment records, preference backups and build logs are in external `Development/Setup`. Disposable smoke projects/downloads/caches can be removed later without affecting the repository or installed tools.

## Limits and next product work

- PICO's broad native Spatial SDK diagnostic still reports that its separate native Spatial SDK is not installed/configured. The emulator binary/image and AVD checks pass. Android Studio, native Spatial tooling, agent plugins and system streaming services were not added to this Unity setup.
- This MacBook Air M2 has 8 GB RAM, below PICO's documented 16 GB emulator requirement. A full emulator session/performance run was not performed. Device/emulator XR runtime validation belongs to M0/S2.
- The smoke APK is a storage/build verification artifact. Subsequent product implementation and SDK verification are recorded in [PROGRESS.md](PROGRESS.md).
- The repository was empty at setup completion. Product implementation is tracked separately in [PROGRESS.md](PROGRESS.md).

See [the workspace guide](EXTERNAL_WORKSPACE.md) for daily commands, exact storage mappings and repeatable verification commands. Official emulator requirements: [PICO documentation](https://developer.picoxr.com/document/spatial-toolkit/install-pico-emulator/).
