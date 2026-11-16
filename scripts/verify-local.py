#!/usr/bin/env python3
"""Reproduce portable replay verification; invoke through scripts/dev run."""
import argparse
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import time
import urllib.request


def run(*args):
    result = subprocess.run(args)
    if result.returncode:
        raise RuntimeError(f"{Path(args[0]).name} verification exited {result.returncode}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--existing-build", action="store_true", help="Run managed loopbacks against already verified server/plugins without rebuilding Unity assets")
    parser.add_argument("--dotnet-artifacts", type=Path, help="Isolated managed build directory on the external SSD")
    parser.add_argument("--cargo-target-dir", type=Path, help="Existing compiler cache on the external SSD")
    args = parser.parse_args()
    if not os.environ.get("RERUN_XR_BUILDS"):
        sys.exit("Run scripts/dev run -- python3 scripts/verify-local.py")
    os.environ.setdefault("RERUN_XR_PACKAGE_TEST_ROOT", str(
        Path(os.environ["RERUN_XR_BUILDS"]) / "portable-package-tests"))
    os.environ.setdefault("RERUN_XR_AUDIO_WORKER_SOURCE", str(
        Path("server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs").resolve()))
    target = args.cargo_target_dir or Path(os.environ["CARGO_TARGET_DIR"])
    if not args.existing_build:
        run("python3", "scripts/build-image-decoder.py", "macos")
        # Run every actual library, binary and integration test; strict all-target Clippy checks the
        # export examples without linking all of their SDK copies for each run.
        run("cargo", "test", "--target-dir", str(target), "--manifest-path", "server/Cargo.toml", "--workspace", "--lib", "--bins", "--tests", "-j", "2")
        run("python3", "-m", "unittest", "discover", "-s", "tests")
        run("cargo", "build", "--target-dir", str(target), "--manifest-path", "server/Cargo.toml", "-p", "rerun-xr-server", "-j", "2")
    for fixture in ("--fixture", "--robotics-fixture", "--mesh-fixture", "--depth-fixture", "--image-fixture", "--encoded-image-fixture", "--camera-image-fixture", "--rgbd-fixture", "--depth-formats-fixture", "--camera-same-entity-fixture"):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        token = secrets.token_urlsafe(24)
        env = dict(os.environ, RERUN_XR_TOKEN=token)
        binary = Path(os.environ.get("RERUN_XR_SERVER", str(target / "debug/rerun-xr-server")))
        with subprocess.Popen([str(binary), fixture, "--bind", f"127.0.0.1:{port}", "--status-bind", "127.0.0.1:0", "--no-discovery", "--no-pin-relay"], env=env, stdout=subprocess.DEVNULL) as server:
            try:
                for attempt in range(600):
                    if server.poll() is not None:
                        raise RuntimeError("Server failed to start")
                    try:
                        with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=1):
                            break
                    except OSError:
                        time.sleep(.1)
                else:
                    raise RuntimeError("Server readiness timed out")
                mode = {"--fixture": [], "--robotics-fixture": ["robotics"], "--mesh-fixture": ["meshes"], "--depth-fixture": ["depth"], "--image-fixture": ["images"], "--encoded-image-fixture": ["encoded"], "--camera-image-fixture": ["camera"], "--rgbd-fixture": ["rgbd"], "--depth-formats-fixture": ["depthformats"], "--camera-same-entity-fixture": ["samecamera"]}[fixture]
                artifacts = args.dotnet_artifacts or Path(os.environ["RERUN_XR_BUILDS"]) / "portable-dotnet"
                run("dotnet", "run", "--project", "clients/dotnet/RerunXRClient.Tests", "--artifacts-path", str(artifacts), "--", f"ws://127.0.0.1:{port}/rerun-xr", token, *mode)
            finally:
                server.terminate()
                try:
                    server.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait()
    print("PASS: local replay verification completed")


if __name__ == "__main__":
    main()
