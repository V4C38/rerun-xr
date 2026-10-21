#!/usr/bin/env python3
"""Check retained controls/settings and all accepted Audio player prerequisites."""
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
subprocess.run([sys.executable, 'scripts/verify-audio-package.py', '--apk',
                str(args.apk), '--build-log', str(args.build_log)], check=True)
types = ['TeleopPad', 'PlaybackLinkPanel', 'NavigationGoalMarker',
         'TeleopCommands', 'WritebackCommands', 'LinkCommands',
         'LinkedPlayback', 'WorkspacePreferences', 'PanelPreferenceIdentity',
         'NetworkSegments', 'NetworkTelemetry', 'NetworkRateWindow']
with zipfile.ZipFile(args.apk) as package:
    metadata = package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in types:
        assert name.encode() + b'\0' in metadata, 'Required type stripped: ' + name
result = dict(result='passed', apk=str(args.apk),
              apk_sha256=hashlib.file_digest(args.apk.open('rb'), 'sha256').hexdigest(),
              retained_controls_settings_types=types, hardware_verified=False)
(args.apk.parent / 'controls-package-verification.json').write_text(
    json.dumps(result, indent=2) + '\n')
print(json.dumps(result, indent=2))
