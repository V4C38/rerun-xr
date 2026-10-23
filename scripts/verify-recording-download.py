#!/usr/bin/env python3
"""Exercise production Unity file downloads against a loopback immutable package server."""
import argparse
import hashlib
import http.server
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import threading


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    output = args.output.absolute()
    output.mkdir(parents=True, exist_ok=False)
    fixture = json.loads(Path("tests/fixtures/package-v1.json").read_text())
    manifest = fixture["manifest_json"].encode()
    identity = hashlib.sha256(manifest).hexdigest()
    objects = {item["path"]: bytes.fromhex(item["hex"]) for item in fixture["files"]}
    objects["manifest.json"] = manifest
    # Catalogue sizes include the exact manifest bytes and every declared payload.
    catalogue_entry = {"manifest_sha256": identity, "title": "Independent contract recording", "description": "Small verified offline fixture", "license": "CC0-1.0", "source_url": "https://example.org/fixture", "package_url": "", "download_bytes": str(sum(map(len, objects.values()))), "payload_minor": json.loads(manifest)["payload_minor"], "required_features": json.loads(manifest)["required_features"]}
    requests = []

    class Handler(http.server.BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            requests.append(self.path)
            path = self.path.lstrip("/")
            corrupt = path.startswith("corrupt/")
            if corrupt:
                path = path[len("corrupt/"):]
            body = objects.get(path)
            if body is None:
                self.send_error(404)
                return
            if corrupt and path != "manifest.json":
                body = bytes([body[0] ^ 1]) + body[1:]
            self.send_response(200)
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    spec = importlib.util.spec_from_file_location("verification_helpers", "scripts/verify-image-owners.py")
    helpers = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helpers)
    project = Path.cwd() / "clients/unity"
    backup = output / "source-backup"
    inventory = helpers.snapshot(project, backup)
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    catalogue_entry["package_url"] = f"http://127.0.0.1:{server.server_port}/"
    future_entry = dict(catalogue_entry, manifest_sha256="b" * 64, title="Unsupported example", required_features=["future_provider"])
    objects["catalogue.json"] = json.dumps({"schema": 1, "recordings": [catalogue_entry, future_entry]}).encode()
    wrong_entry = dict(catalogue_entry, download_bytes=str(int(catalogue_entry["download_bytes"]) + 1))
    objects["wrong-catalogue.json"] = json.dumps({"schema": 1, "recordings": [wrong_entry]}).encode()
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    configuration = json.loads((Path.home() / ".config/rerun-xr/workspace.json").read_text())
    editor = Path(os.environ["RERUN_XR_DEVELOPMENT_ROOT"]) / "Applications/Unity" / configuration["unity_version"] / "Unity.app/Contents/MacOS/Unity"
    evidence = output / "editor-evidence"
    environment = dict(os.environ, RERUN_XR_TEST_DOWNLOAD_OUTPUT=str(evidence), RERUN_XR_TEST_DOWNLOAD_IDENTITY=identity,
                       RERUN_XR_TEST_DOWNLOAD_URL=f"http://127.0.0.1:{server.server_port}/")
    result = None
    try:
        result = subprocess.run([str(editor), "-projectPath", str(project), "-batchmode", "-buildTarget", "Android", "-burst-disable-compilation",
                                 "-giCustomCacheLocation", os.environ["RERUN_XR_GI_CACHE"], "-executeMethod", "RerunXR.Spikes.Editor.RecordingDownloadVerification.Run",
                                 "-logFile", str(output / "unity.log")], env=environment, timeout=300)
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)
        restoration = helpers.restore(project, backup, inventory)
        (output / "source-restoration.json").write_text(json.dumps(restoration, indent=2) + "\n")
    proof = evidence / "verification.json"
    passed = result.returncode == 0 and proof.is_file() and json.loads(proof.read_text())["passed"] and not restoration["concurrent_source_changes_preserved"]
    passed = passed and requests.count("/manifest.json") == 3
    passed = passed and all(requests.count("/" + path) == 1 for path in objects if path not in ("manifest.json", "catalogue.json", "wrong-catalogue.json"))
    (output / "verification.json").write_text(json.dumps({"passed": passed, "requests": requests, "package_identity": identity, "hardware_verified": False}, indent=2) + "\n")
    shutil.rmtree(evidence / "library", ignore_errors=True)
    if not passed:
        raise SystemExit("Recording download verification failed: " + str(output))
    print("PASS: Unity HTTP -> file-backed verified offline installation, reuse and corruption rejection:", output)


if __name__ == "__main__":
    main()
