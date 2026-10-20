# Rerun XR

Rerun XR is a Unity Full Space OpenXR client for PICO Space Pro with a Rust host, `RerunXRServer`. The original [implementation brief](docs/IMPLEMENTATION_BRIEF.md) defines the architecture and M0–M7 milestones.

External SSD setup precedes M0. See the [accepted setup plan](docs/EXTERNAL_SSD_PLAN.md), [workspace guide](docs/EXTERNAL_WORKSPACE.md), and [verification record](docs/SETUP_VERIFICATION.md).

On this Mac, use the canonical checkout at `/Volumes/M2_EXT_1/Development/Repositories/pico-rerun-integration`.

```sh
scripts/dev check
scripts/dev shell
scripts/dev hub
scripts/dev usage
scripts/dev run -- cargo --version
```

Finder: open `~/Applications/Rerun XR Workspace.app` to start the existing Unity Hub with project storage on the SSD. `~/.local/bin/rerun-xr` provides the same commands from anywhere, including a clear failure when the SSD is disconnected. Each launch checks the configured mount and volume UUID before creating storage or starting tools.

See [development progress](docs/PROGRESS.md) for implemented local checkpoints, reproduction commands and the remaining device gates. Setup smoke builds are separate from product milestone verification.
