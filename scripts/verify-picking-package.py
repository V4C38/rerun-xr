#!/usr/bin/env python3
"""Verify signed picking delivery, actual packed compute and retained IL2CPP types."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import zipfile

builds = Path(os.environ['RERUN_XR_BUILDS'])
apk = builds / 'picking/rerun-xr-replay.apk'
log = builds / 'picking-android-build.log'
subprocess.run([sys.executable, 'scripts/verify-splat-package.py', '--apk', str(apk), '--build-log', str(log)], check=True)
asset = 'Assets/RerunXRUnityClient/Shaders/Pick.compute'
assert 'RERUN_XR_PICK_PACKED ' + asset in log.read_text(), 'Pick compute absent from actual packed assets'
with zipfile.ZipFile(apk) as archive:
    metadata = archive.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    names = ['PickPass', 'MeshPickCache', 'MeshBakeRetirement', 'BakeJob', 'SelectionPanelRenderer', 'SourceSelection', 'GraphPanelRenderer', 'GraphGraphic', 'GraphPanel']
    for name in names:
        assert name.encode() + b'\0' in metadata, 'Picking/baseline type stripped: ' + name
result = dict(result='passed', apk=str(apk), apk_sha256=hashlib.file_digest(apk.open('rb'), 'sha256').hexdigest(),
              actual_packed_compute=asset, compute_source_sha256=hashlib.sha256((Path('clients/unity') / asset).read_bytes()).hexdigest(),
              retained_il2cpp_types=names, baseline_package_report=str(apk.parent / 'splat-package-verification.json'), hardware_verified=False)
(apk.parent / 'picking-package-verification.json').write_text(json.dumps(result, indent=2) + '\n')
print(json.dumps(result, indent=2))
