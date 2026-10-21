#!/usr/bin/env python3
"""Check XR recording browser retention and every accepted package prerequisite."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--apk', type=Path, required=True)
parser.add_argument('--build-log', type=Path, required=True)
args = parser.parse_args()
subprocess.run([sys.executable, 'scripts/verify-mappings-package.py', '--apk', str(args.apk), '--build-log', str(args.build_log)], check=True)
names = ['RecordingBrowser', 'RecordingChoice', 'ConnectWizard', 'WorkspacePresenter']
with zipfile.ZipFile(args.apk) as package:
    metadata = package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in names:
        assert name.encode() + b'\0' in metadata, 'Required browser type stripped: ' + name
with args.apk.open('rb') as stream:
    digest = hashlib.file_digest(stream, 'sha256').hexdigest()
report = dict(result='passed', apk=str(args.apk), apk_sha256=digest,
              retained_browser_types=names, hardware_verified=False)
args.apk.with_name('recording-browser-package-verification.json').write_text(json.dumps(report, indent=2) + '\n')
print(json.dumps(report, indent=2))
