#!/usr/bin/env python3
"""Engine-independent unit tests, shared by local development and GitHub Actions."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('suite', choices=['client', 'rust', 'all'], default='all', nargs='?')
args = parser.parse_args()
receipt_root = Path(os.environ['RERUN_XR_BUILDS']) if 'RERUN_XR_BUILDS' in os.environ else Path(tempfile.gettempdir()) / 'rerun-xr-unit-receipts' / hashlib.sha256(str(root).encode()).hexdigest()[:16]
python_receipt = receipt_root / 'python-unit-tests.json'
with tempfile.TemporaryDirectory(prefix='rerun-xr-unit-', dir=os.environ.get('RUNNER_TEMP')) as scratch:
    scratch=str(Path(scratch).resolve())
    environment = dict(os.environ, RERUN_XR_PACKAGE_TEST_ROOT=str(Path(scratch)/'packages'), RERUN_XR_AUDIO_WORKER_SOURCE=str(root/'server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs'), RERUN_ANALYTICS_ENABLED='false', RERUN_XR_BUILDS=str(Path(scratch)/'builds'))
    Path(environment['RERUN_XR_PACKAGE_TEST_ROOT']).mkdir()
    Path(environment['RERUN_XR_BUILDS']).mkdir()
    def run(command):
        print('+', ' '.join(map(str, command)), flush=True)
        subprocess.run(command, cwd=root, env=environment, check=True)
    if args.suite in ['client', 'all']:
        run([sys.executable, 'scripts/python-unit-receipt.py', '--receipt', str(python_receipt)])
        for project, extra in [('clients/dotnet/RerunXRClient.Tests', []), ('tests/preferences/PreferenceTests.csproj', []), ('tests/voice-interaction/VoiceInteractionTests.csproj', []), ('tests/network/NetworkTests.csproj', []), ('tests/audio/AudioVoiceTests.csproj', ['tests/fixtures/audio/pcm-goldens.json'])]:
            run(['dotnet', 'run', '--project', project, '--artifacts-path', str(Path(scratch)/'dotnet'), '--', *extra])
    if args.suite in ['rust', 'all']:
        run(['cargo', '+1.96.0', 'test', '--manifest-path', 'server/Cargo.toml', '--locked', '--workspace', '--lib', '--bins'])
