#!/usr/bin/env python3
"""Validate retained placement delivery and preserve accepted client features."""
import argparse
import hashlib
import json
import subprocess
import sys
import zipfile
from pathlib import Path

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--apk', type=Path, required=True)
p.add_argument('--build-log', type=Path, required=True)
a = p.parse_args()
for checker in ('verify-table-package.py', 'verify-connectivity-package.py'):
    subprocess.run([sys.executable, 'scripts/' + checker, '--apk', str(a.apk),
                    '--build-log', str(a.build_log)], check=True)
with zipfile.ZipFile(a.apk) as package:
    metadata = package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    names = ['PoseDrawParameters', 'RoboticsLineRenderer', 'RoboticsMeshRenderer',
             'InstanceRenderer', 'PointPresentationEpochs`1']
    for name in names:
        assert name.encode() + b'\0' in metadata, 'Placement type stripped: ' + name
result = dict(result='passed', apk=str(a.apk),
              apk_sha256=hashlib.file_digest(a.apk.open('rb'), 'sha256').hexdigest(),
              retained_placement_types=names, hardware_verified=False)
(a.apk.parent / 'placement-package-verification.json').write_text(json.dumps(result, indent=2) + '\n')
print(json.dumps(result, indent=2))
