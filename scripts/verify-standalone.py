#!/usr/bin/env python3
"""Verify the implemented package foundation; this does not claim app/device offline acceptance."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time


def source_identity():
    digest = hashlib.sha256()
    paths = subprocess.check_output(["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"]).split(b"\0")
    count = 0
    for relative in sorted(set(paths)):
        path = Path(os.fsdecode(relative))
        if not relative or not path.is_file():
            continue
        content = hashlib.sha256()
        with path.open("rb") as stream:
            for block in iter(lambda: stream.read(65536), b""):
                content.update(block)
        digest.update(len(relative).to_bytes(8, "little"))
        digest.update(relative)
        digest.update(content.digest())
        count += 1
    return {"sha256": digest.hexdigest(), "files": count}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--go2-source", type=Path, help="Also verify socket-free extraction against the original private Go2 recording")
    parser.add_argument("--prepared-package", type=Path, help="Also validate a real CLI-prepared package through the portable local backend")
    args = parser.parse_args()
    builds = Path(os.environ["RERUN_XR_BUILDS"])
    os.environ.setdefault("RERUN_XR_PACKAGE_TEST_ROOT", str(builds / "standalone/package-tests"))
    report = args.report or builds / "standalone/foundation-verification.json"
    started = time.monotonic()
    commands = []

    def run(*command):
        subprocess.run(command, check=True)
        commands.append(list(command))

    run("cargo", "test", "--manifest-path", "server/Cargo.toml", "-p", "rerun_xr_package", "-p", "rerun_xr_replay", "-p", "rerun-xr-prepare", "-j", "2")
    reference = ["env", "RERUN_XR_PACKAGE_TEST_ROOT=" + str(builds / "standalone/preparation-tests")]
    if args.go2_source:
        reference.append("RERUN_XR_PREPARATION_SOURCE=" + str(args.go2_source.resolve()))
    reference += ["cargo", "test", "--manifest-path", "server/Cargo.toml", "-p", "rerun-xr-server", "--test", "preparation", "-j", "2"]
    if args.go2_source:
        reference += ["--", "--include-ignored"]
    run(*reference)
    parent = builds / "standalone"
    parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="contract-check-", dir=parent) as temporary:
        roots = [Path(temporary) / "first", Path(temporary) / "second"]
        manifests = []
        for root in roots:
            run("cargo", "run", "--manifest-path", "server/Cargo.toml", "-p", "rerun_xr_package", "--example", "contract_package", "--", str(root))
            manifests.append((root / "manifest.json").read_bytes())
        if manifests[0] != manifests[1]:
            raise RuntimeError("Identical inputs produced different package manifests")
        manifest = json.loads(manifests[0])
        for entry in manifest["files"]:
            first, second = [(root / entry["path"]).read_bytes() for root in roots]
            if first != second or len(first) != entry["length"] or hashlib.sha256(first).hexdigest() != entry["sha256"]:
                raise RuntimeError("Nondeterministic or invalid package file: " + entry["path"])
        run("dotnet", "run", "--project", "clients/dotnet/RerunXRClient.Tests", "--artifacts-path", str(builds / "dotnet"), "--", "package-generated", str(roots[0]))
        identity = hashlib.sha256(manifests[0]).hexdigest()
    if args.prepared_package:
        run("dotnet", "run", "--project", "clients/dotnet/RerunXRClient.Tests", "--artifacts-path", str(builds / "dotnet"), "--", "package-prepared", str(args.prepared_package.resolve()))
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(json.dumps({
        "scope": "package_contract_and_shared_primitives",
        "passed": True,
        "milestone_1_complete": False,
        "authentic_reference_extraction_verified": bool(args.go2_source),
        "prepared_package_candidates_verified": bool(args.prepared_package),
        "preparation_cli_fixture_verified": True,
        "hardware_verified": False,
        "head": subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
        "working_tree_dirty": bool(subprocess.check_output(["git", "status", "--porcelain"])),
        "source_tree": source_identity(),
        "synthetic_package_sha256": identity,
        "duration_seconds": round(time.monotonic() - started, 3),
        "commands": commands,
    }, indent=2) + "\n")
    print("PASS: deterministic packages and Rust-to-C# replay foundation; report:", report)


if __name__ == "__main__":
    main()
