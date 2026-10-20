#!/usr/bin/env python3
"""Verify native video/plugin/shader/notice inclusion in the signed ARM64 package."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import zipfile


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    builds = Path(os.environ['RERUN_XR_BUILDS']).resolve()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', type=Path, default=builds / 'video/rerun-xr-replay.apk')
    parser.add_argument('--build-log', type=Path, default=builds / 'video-android-build.log')
    args = parser.parse_args()
    assert args.apk.resolve().is_relative_to(builds)
    subprocess.run([sys.executable, 'scripts/verify-presentation-package.py', '--apk', str(args.apk),
                    '--build-log', str(args.build_log), '--require-shader', 'VideoYuv.shader',
                    '--require-shader', 'DepthPanel.shader'], check=True)
    provenance = Path('clients/unity/Assets/StreamingAssets/rerun-video/provenance.json').read_bytes()
    with zipfile.ZipFile(args.apk) as package:
        assert package.read('assets/rerun-video/provenance.json') == provenance
        assert package.read('assets/rerun-video/README.txt') == Path('clients/unity/Assets/StreamingAssets/rerun-video/README.txt').read_bytes()
        dex = b''.join(package.read(name) for name in package.namelist() if name.endswith('.dex'))
        for symbol in [b'Lcom/rerunxr/video/VideoDecoder;', b'Lcom/rerunxr/video/YuvPlanes;']:
            assert symbol in dex, ('Required Android decoder class missing', symbol)
        assert not any(name.endswith('.dylib') or ('/libav' in name and name.endswith('.so')) for name in package.namelist()), 'Editor FFmpeg leaked into Android package'
    result = dict(result='passed', apk=str(args.apk), apk_sha256=digest(args.apk),
                  android_mediacodec_classes=True, stride_crop_helper_packaged=True,
                  provenance_and_notices_match=True, editor_ffmpeg_excluded=True,
                  hardware_verified=False)
    (args.apk.parent / 'video-package-verification.json').write_text(json.dumps(result, indent=2)+'\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
