#!/usr/bin/env python3
"""Validate native state/bar panels and retain the accepted player baseline."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--apk', type=Path, required=True)
p.add_argument('--build-log', type=Path, required=True)
a = p.parse_args()
subprocess.run([sys.executable, 'scripts/verify-placement-package.py', '--apk',
                str(a.apk), '--build-log', str(a.build_log)], check=True)
names = ['CategoricalPanelRenderer', 'StateTimelinePanelRenderer',
         'BarChartPanelRenderer', 'StateTimelinePanel', 'BarChartPanel']
with zipfile.ZipFile(a.apk) as package:
    metadata = package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in names:
        assert name.encode() + b'\0' in metadata, 'Categorical type stripped: ' + name
result = dict(result='passed', apk=str(a.apk),
              apk_sha256=hashlib.file_digest(a.apk.open('rb'), 'sha256').hexdigest(),
              retained_categorical_types=names, hardware_verified=False)
(a.apk.parent / 'categorical-package-verification.json').write_text(json.dumps(result, indent=2) + '\n')
print(json.dumps(result, indent=2))
