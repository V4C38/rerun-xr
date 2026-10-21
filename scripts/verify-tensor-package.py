#!/usr/bin/env python3
"""Verify the signed tensor/layout package and actual packed rendering assets."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def main():
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', type=Path, default=builds / 'tensors/rerun-xr-replay.apk')
    parser.add_argument('--build-log', type=Path, default=builds / 'tensors-android-build.log')
    args = parser.parse_args()
    names = ['Volume.shader', 'VolumeUpload.compute', 'TensorPanel.shader',
             'RecordedViewBackground.shader', 'RecordedViewGrid.shader']
    command = [sys.executable, 'scripts/verify-presentation-package.py',
               '--apk', str(args.apk), '--build-log', str(args.build_log),
               '--require-labels', '--require-recorded-panels']
    for name in names:
        command.extend(['--require-shader', name])
    subprocess.run(command, check=True)
    log = args.build_log.read_text()
    assets = []
    for name in names:
        path = 'Assets/RerunXRUnityClient/Shaders/' + name
        assert 'RERUN_XR_TENSOR_PACKED ' + path in log, 'Missing actual packed asset: ' + path
        assets.append(dict(asset=path, source_sha256=hashlib.sha256(
            (Path('clients/unity') / path).read_bytes()).hexdigest()))
    result = dict(result='passed', apk=str(args.apk),
                  apk_sha256=hashlib.sha256(args.apk.read_bytes()).hexdigest(),
                  actual_packed_rendering_assets=assets, hardware_verified=False)
    (args.apk.parent / 'tensor-package-verification.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
