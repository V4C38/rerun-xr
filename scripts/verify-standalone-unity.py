#!/usr/bin/env python3
"""Verify actual local package presentation in Unity Editor, with no host started for the test."""
import argparse
import hashlib
import importlib.util
import json
import os
import secrets
import shutil
import socket
from pathlib import Path
import subprocess
import time
import urllib.request


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes=parser.add_mutually_exclusive_group()
    modes.add_argument("--responsiveness",action="store_true",help="Verify timeline pointer seeks and deferred playback intent")
    modes.add_argument("--tables", action="store_true", help="Verify production dataframe controls in offline or Rust-host mode")
    modes.add_argument("--bars",action="store_true",help="Verify offline bar viewport controls and source refresh")
    modes.add_argument("--text",action="store_true",help="Verify offline log paging/filter controls and document clears")
    modes.add_argument("--plots", action="store_true", help="Verify production interactive plot publication using the SDK plot corpus")
    parser.add_argument("--package", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--host-source", type=Path, help="Also verify local→host→local→host, stopping the owned host during local phases")
    args = parser.parse_args()
    if (args.plots or args.text) and args.host_source:
        parser.error("--plots/--text require an offline query test; omit --host-source")
    output = args.output.absolute()
    output.mkdir(parents=True, exist_ok=False)
    package = args.package.resolve()
    manifest = (package / "manifest.json").read_bytes()
    spec = importlib.util.spec_from_file_location("image_verification", "scripts/verify-image-owners.py")
    helpers = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helpers)
    project = Path.cwd() / "clients/unity"
    backup = output / "source-backup"
    inventory = helpers.snapshot(project, backup)
    source_digest = hashlib.sha256()
    for relative in sorted(inventory):
        name = relative.as_posix().encode("utf-8")
        data = (backup / relative).read_bytes()
        source_digest.update(len(name).to_bytes(8, "little"))
        source_digest.update(name)
        source_digest.update(len(data).to_bytes(8, "little"))
        source_digest.update(data)
    source_identity = {
        "git_head": subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
        "unity_source_sha256": source_digest.hexdigest(),
        "unity_source_files": len(inventory),
    }
    configuration = json.loads((Path.home() / ".config/rerun-xr/workspace.json").read_text())
    editor = Path(os.environ["RERUN_XR_DEVELOPMENT_ROOT"]) / "Applications/Unity" / configuration["unity_version"] / "Unity.app/Contents/MacOS/Unity"
    environment = dict(os.environ, RERUN_XR_BUILDS=str(output / "editor-evidence"), RERUN_XR_TEST_PACKAGE=str(package))
    environment["RERUN_XR_RESPONSIVENESS_OUTPUT"]=str(output / "editor-evidence/responsiveness")
    environment.pop("RERUN_XR_TOKEN", None)
    environment.pop("RERUN_XR_CONNECT_CODE", None)
    control = output / "control"
    control.mkdir()
    server_binary = None
    if args.host_source:
        assert args.host_source.is_file()
        pinned = output / "host-bin"
        pinned.mkdir()
        original = Path(os.environ["CARGO_TARGET_DIR"]) / "debug"
        for name in ("rerun-xr-server", "rerun-xr-audio-worker"):
            if (original / name).is_file():
                shutil.copy2(original / name, pinned / name)
        server_binary = pinned / "rerun-xr-server"
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        environment.update(RERUN_XR_TEST_SWITCH="1", RERUN_XR_TEST_CONTROL_DIR=str(control), RERUN_XR_TEST_HOST_URL=f"ws://127.0.0.1:{port}/ws", RERUN_XR_TEST_HOST_TOKEN=secrets.token_urlsafe(32))
    started = time.monotonic()
    editor_process = host = host_log = None
    host_starts = 0

    def stop_host():
        nonlocal host, host_log
        if host is not None:
            host.terminate()
            try:
                host.wait(timeout=10)
            except subprocess.TimeoutExpired:
                host.kill()
                host.wait()
            host = None
        if host_log is not None:
            host_log.close()
            host_log = None

    try:
        editor_process = subprocess.Popen([str(editor), "-projectPath", str(project), "-batchmode", "-buildTarget", "Android", "-burst-disable-compilation", "-giCustomCacheLocation", os.environ["RERUN_XR_GI_CACHE"], "-executeMethod", "RerunXR.Spikes.Editor.LocalTableVerification.Run" if args.tables else "RerunXR.Spikes.Editor.LocalBarVerification.Run" if args.bars else "RerunXR.Spikes.Editor.ReplayResponsivenessVerification.Run" if args.responsiveness else "RerunXR.Spikes.Editor.LocalPlotVerification.Run" if args.plots else "RerunXR.Spikes.Editor.LocalTextVerification.Run" if args.text else "RerunXR.Spikes.Editor.StandaloneReplayVerification.Run", "-logFile", str(output / "unity.log")], env=environment)
        while editor_process.poll() is None:
            if time.monotonic() - started > 900:
                raise TimeoutError("Unity local/source-switch verification deadline")
            if (control / "host-stop.request").exists():
                (control / "host-stop.request").unlink()
                stop_host()
                (control / "host-ready").unlink(missing_ok=True)
                (control / "host-stopped").touch()
            if (control / "host-start.request").exists():
                (control / "host-start.request").unlink()
                assert args.host_source and host is None
                (control / "host-stopped").unlink(missing_ok=True)
                host_environment = dict(os.environ, RERUN_XR_TOKEN=environment["RERUN_XR_TEST_HOST_TOKEN"])
                host_log = (output / "host.log").open("a")
                host = subprocess.Popen([str(server_binary), "--file", str(args.host_source.resolve()), "--bind", f"127.0.0.1:{port}", "--status-bind", "127.0.0.1:0", "--no-discovery", "--no-map-tiles", "--paging-cache", str(Path(os.environ["RERUN_XR_BUILDS"]) / "standalone/host-verification-cache")], env=host_environment, stdout=host_log, stderr=subprocess.STDOUT)
                host_starts += 1
            if host is not None:
                assert host.poll() is None, "Owned verification host exited"
                if not (control / "host-ready").exists():
                    try:
                        with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=.2):
                            (control / "host-ready").touch()
                    except OSError:
                        pass
            time.sleep(.1)
    finally:
        stop_host()
        if editor_process is not None and editor_process.poll() is None:
            editor_process.terminate()
            try:
                editor_process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                editor_process.kill()
                editor_process.wait()
        restoration = helpers.restore(project, backup, inventory)
        (output / "source-restoration.json").write_text(json.dumps(restoration, indent=2) + "\n")
    proof = output / ("editor-evidence/local-tables/verification.json" if args.tables else "editor-evidence/local-bars/verification.json" if args.bars else "editor-evidence/responsiveness/verification.json" if args.responsiveness else "editor-evidence/local-plots/verification.json" if args.plots else "editor-evidence/local-text/verification.json" if args.text else "editor-evidence/standalone-unity/verification.json")
    passed = editor_process.returncode == 0 and proof.is_file() and (json.loads(proof.read_text()).get("passed") is True if args.plots or args.text or args.bars or args.tables else json.loads(proof.read_text()).get("result") == "passed") and not restoration["concurrent_source_changes_preserved"]
    (output / "verification.json").write_text(json.dumps({**source_identity, "passed": passed, "hardware_verified": False, "owned_host_processes_started": host_starts, "offline_phases_without_owned_host": not (args.host_source and (args.bars or args.responsiveness or args.tables)), "package_sha256": hashlib.sha256(manifest).hexdigest(), "seconds": round(time.monotonic() - started, 3)}, indent=2) + "\n")
    if not passed:
        raise SystemExit("Local Unity package verification failed; inspect " + str(output))
    print("PASS: production Unity replay verification:", output)


if __name__ == "__main__":
    main()
