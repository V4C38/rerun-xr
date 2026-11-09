#!/usr/bin/env python3
"""Run production Unity image replay with zeroed IMG header owners through an owned loopback proxy.

Invoke through scripts/dev run with the existing websocket-enabled verification Python.
Editor configuration temporarily regenerates scenes; exact source snapshots are restored afterward.
"""
import argparse
import asyncio
import contextlib
import filecmp
import errno
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import time
import urllib.request

from websockets.asyncio.client import connect
from websockets.asyncio.server import serve
from websockets.exceptions import ConnectionClosed


class CanonicalOwners:
    def __init__(self, upstream, original_owners=False):
        self.upstream = upstream
        self.original_owners = original_owners
        self.images = self.rewritten = 0

    def canonicalize(self, value):
        if not isinstance(value, bytes):
            return value
        start = 0
        if value[:4] == b"NSEG":
            if len(value) < 56 or struct.unpack_from("<I", value, 16)[0] != 0 or struct.unpack_from("<I", value, 28)[0] != 0:
                return value
            start = 32
        if value[start:start + 4] != b"IMG ":
            return value
        assert len(value) >= start + 24 and struct.unpack_from("<H", value, start + 6)[0] in (0, 1), "Unexpected IMG transport flags"
        self.images += 1
        if self.original_owners:
            return value
        if value[start + 16:start + 20] != b"\0" * 4:
            self.rewritten += 1
        return value[:start + 16] + b"\0" * 4 + value[start + 20:]

    async def relay(self, downstream):
        async with connect(self.upstream, max_size=64 * 1024 * 1024 + 24, max_queue=2, write_limit=65536, close_timeout=1) as upstream:
            async def commands():
                async for value in downstream:
                    # Ownership is outside the compressed payload. Preserve normal negotiation,
                    # including compression and network admission, while changing only header bytes.
                    await upstream.send(value)

            async def frames():
                async for value in upstream:
                    await downstream.send(self.canonicalize(value))

            tasks = [asyncio.create_task(commands()), asyncio.create_task(frames())]
            try:
                done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
                for task in done:
                    with contextlib.suppress(ConnectionClosed):
                        task.result()
            finally:
                for task in tasks:
                    task.cancel()
                await asyncio.gather(*tasks, return_exceptions=True)


def cleanup_private_review_credentials(project):
    """Reserved build-only asset: never back it up or retain it after a build."""
    folder = project / 'Assets/Resources/RerunXRPrivate'
    if folder.is_symlink():
        raise RuntimeError('Private review resource directory must not be a symlink')
    for name in ('OpenAI.json', 'OpenAI.json.meta'):
        (folder / name).unlink(missing_ok=True)
    if folder.is_dir() and not any(folder.iterdir()):
        folder.rmdir()
    if not folder.exists():
        folder.with_name(folder.name + '.meta').unlink(missing_ok=True)


def snapshot(project, backup):
    cleanup_private_review_credentials(project)
    inventory = set()
    for name in ("Assets", "Packages", "ProjectSettings"):
        source = project / name
        assert not any(p.is_symlink() for p in source.rglob("*")), "Verification source snapshot requires ordinary files"
        shutil.copytree(source, backup / name, ignore=shutil.ignore_patterns(".DS_Store"))
        inventory.update(p.relative_to(project) for p in source.rglob("*") if p.is_file() and p.name != ".DS_Store")
    return inventory


def restore(project, backup, inventory):
    cleanup_private_review_credentials(project)
    restored, removed, concurrent = [], [], []
    source_extensions = {".cs", ".asmdef", ".shader", ".compute", ".hlsl", ".cginc"}

    def source_file(path):
        return path.suffix in source_extensions or path.suffix == ".meta" and Path(str(path)[:-5]).suffix in source_extensions

    for name in ("Assets", "Packages", "ProjectSettings"):
        for path in (project / name).rglob("*"):
            if path.name == ".DS_Store":
                continue
            if path.is_file() and path.relative_to(project) not in inventory:
                if source_file(path):
                    concurrent.append(str(path.relative_to(project)))
                    continue
                removed.append(str(path.relative_to(project)))
                path.unlink()
    for relative in inventory:
        target, original = project / relative, backup / relative
        if not target.is_file() or not filecmp.cmp(target, original, shallow=False):
            if source_file(target):
                concurrent.append(str(relative))
                retained = backup.parent / "concurrent-source" / relative
                retained.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(original, Path(str(retained) + ".before"))
                if target.is_file():
                    shutil.copy2(target, Path(str(retained) + ".after"))
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(original, target)
            restored.append(str(relative))
    assert all(str(path) in concurrent or filecmp.cmp(project / path, backup / path, shallow=False) for path in inventory)
    # Finder may recreate .DS_Store after rmtree has visited a directory.
    # All source comparisons above have completed before this disposable copy is removed.
    for attempt in range(5):
        try:
            shutil.rmtree(backup)
            break
        except OSError as error:
            if not backup.exists():break
            if error.errno != errno.ENOTEMPTY or attempt == 4:raise
            for metadata in backup.rglob(".DS_Store"):metadata.unlink(missing_ok=True)
            time.sleep(.1)
    return {"restored": sorted(restored), "removed_generated_files": sorted(removed), "concurrent_source_changes_preserved": sorted(concurrent), "original_files_preserved": not concurrent}


async def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--case", choices=["images", "go2", "rgbd"], default="images")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--original-owners", action="store_true", help="Control run: forward original headers unchanged")
    args = parser.parse_args()
    builds = Path(os.environ["RERUN_XR_BUILDS"])
    repository = Path.cwd()
    project = repository / "clients/unity"
    output = args.output.absolute()
    output.mkdir(parents=True, exist_ok=False)
    datasets = Path(os.environ["RERUN_XR_DATASETS"])
    source = {"images": builds / "image-formats/source/images.rrd", "go2": datasets / "m2/go2-ar-nyboesgade-1.rrd", "rgbd": datasets / "m2/tum-fr3-sitting-xyz-rdf.rrd"}[args.case]
    server = Path(os.environ.get("RERUN_XR_SERVER", str(builds / "cargo/debug/rerun-xr-server")))
    assert source.is_file() and server.is_file()
    # Cargo may replace its output while Editor verification runs. Execute and hash an
    # immutable owned binary, with the audio worker retained as its installed sibling.
    pinned = output / "host-bin"
    pinned.mkdir()
    for name in ("rerun-xr-server", "rerun-xr-audio-worker"):
        original = server.parent / name
        if original.is_file():
            shutil.copy2(original, pinned / name)
    server = pinned / "rerun-xr-server"
    configuration = json.loads((Path.home() / ".config/rerun-xr/workspace.json").read_text())
    editor = Path(os.environ["RERUN_XR_DEVELOPMENT_ROOT"]) / "Applications/Unity" / configuration["unity_version"] / "Unity.app/Contents/MacOS/Unity"
    assert editor.is_file()
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    environment = dict(os.environ, RERUN_XR_TOKEN=secrets.token_urlsafe(32))
    started = time.monotonic()
    backup = output / "source-backup"
    inventory = snapshot(project, backup)
    source_hashes = {}
    for path in [backup / "Assets/RerunXRUnityClient/Runtime/ImagePanelRenderer.cs", backup / "Assets/RerunXRUnityClient/Runtime/WorkspacePresenter.cs", backup / "Packages/com.rerunxr.client/Runtime/ImageSourceDemands.cs"]:
        source_hashes[str(path.relative_to(backup))] = hashlib.sha256(path.read_bytes()).hexdigest()
    process = None
    try:
        with (output / "server.log").open("w") as log:
            process = subprocess.Popen([str(server), "--file", str(source), "--bind", f"127.0.0.1:{port}", "--status-bind", "127.0.0.1:0", "--no-discovery", "--no-map-tiles", "--paging-cache", str(output / "page-cache")], env=environment, stdout=log, stderr=subprocess.STDOUT)
            deadline = time.monotonic() + 180
            while True:
                assert process.poll() is None, "Owned host exited; see server.log"
                try:
                    with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=1):
                        break
                except OSError:
                    assert time.monotonic() < deadline, "Host readiness deadline"
                    await asyncio.sleep(.1)
            proxy = CanonicalOwners(f"ws://127.0.0.1:{port}/ws", args.original_owners)
            # /health only admits sockets; cold indexed-source discovery can still be running.
            # Wait for recording metadata before a legacy transport verifier connects.
            async with connect(proxy.upstream, max_size=64 * 1024 * 1024 + 24) as readiness:
                await readiness.send(json.dumps({"type": "hello_request", "protocol": "rerun-xr/1", "token": environment["RERUN_XR_TOKEN"], "max_minor": 1, "extensions": ["paged_replay"], "ts_client": time.time()}) + "\n")
                async with asyncio.timeout(300):
                    async for value in readiness:
                        if isinstance(value, str):
                            message = json.loads(value)
                            if message.get("type") == "replay_state" and message.get("state") == "failed":
                                raise RuntimeError(f"Source discovery failed: {message}")
                            if message.get("type") == "error":
                                raise RuntimeError(f"Source readiness failed: {message}")
                            if message.get("type") == "recording":
                                (output / "source-readiness.json").write_text(json.dumps(message, indent=2) + "\n")
                                break
                    else:
                        raise RuntimeError("Source closed before recording metadata")
            async with serve(proxy.relay, "127.0.0.1", 0, max_size=64 * 1024 * 1024 + 24, max_queue=2, write_limit=65536, close_timeout=1) as listener:
                endpoint = f"ws://127.0.0.1:{listener.sockets[0].getsockname()[1]}/ws"
                environment["RERUN_XR_BUILDS"] = str(output / "editor-evidence")
                method = {"images": "ImageReplayVerification", "go2": "Go2ReplayVerification", "rgbd": "RgbdReplayVerification"}[args.case]
                if args.case == "rgbd":
                    await asyncio.to_thread(subprocess.run, [sys.executable, "scripts/verify-rgbd-replay.py", "--endpoint", endpoint, "--recording", str(source), "--output", str(output / "editor-evidence/rgbd/transport-verification.json")], env=environment, check=True, timeout=300)
                command = [str(editor), "-projectPath", str(project), "-batchmode", "-buildTarget", "Android", "-burst-disable-compilation", "-giCustomCacheLocation", os.environ["RERUN_XR_GI_CACHE"], "-executeMethod", f"RerunXR.Spikes.Editor.{method}.Run", "-logFile", str(output / "unity.log"), "--rerun-xr-url", endpoint]
                result = await asyncio.to_thread(subprocess.run, command, env=environment, timeout=900)
            proof = output / "editor-evidence" / args.case / "verification.json"
            passed = result.returncode == 0 and proof.is_file() and json.loads(proof.read_text()).get("result") == "passed" and proxy.images > 0 and (args.original_owners or proxy.rewritten > 0)
            receipt = {"passed": passed, "synthetic": args.case == "images", "hardware_verified": False, "exit_code": result.returncode, "image_headers": proxy.images, "nonzero_owners_rewritten": proxy.rewritten, "seconds": round(time.monotonic() - started, 3)}
            receipt["runtime_sources"] = source_hashes
            receipt["canonical_owners"] = not args.original_owners
            for name, path in [("server", server), ("source", source)]:
                with path.open("rb") as stream:
                    receipt[name + "_sha256"] = hashlib.file_digest(stream, "sha256").hexdigest()
            (output / "verification.json").write_text(json.dumps(receipt, indent=2) + "\n")
            if not passed:
                raise SystemExit("Canonical-owner Unity verification failed; inspect " + str(output))
    finally:
        if process is not None:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
        restoration = restore(project, backup, inventory)
        (output / "source-restoration.json").write_text(json.dumps(restoration, indent=2) + "\n")
        if restoration["concurrent_source_changes_preserved"]:
            receipt_path = output / "verification.json"
            if receipt_path.is_file():
                receipt = json.loads(receipt_path.read_text())
                receipt["passed"] = False
                receipt["reason"] = "Source changed during Editor verification; concurrent changes were preserved"
                receipt_path.write_text(json.dumps(receipt, indent=2) + "\n")
            raise SystemExit("Concurrent source changes preserved; rerun against a stable source snapshot")
    print("PASS: production Unity replay with canonical IMG owners:", output)


if __name__ == "__main__":
    asyncio.run(main())
