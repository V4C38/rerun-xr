#!/usr/bin/env python3
"""Reject oversized deliverables before installation; report bundled replay payload separately."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

def inspect(apk: Path, maximum_mib: int = 500) -> dict:
    if maximum_mib < 1:
        raise ValueError("APK cap must be positive")
    size = apk.stat().st_size
    with zipfile.ZipFile(apk) as archive:
        bundles = [dict(path=item.filename, bytes=item.file_size, apk_bytes=item.compress_size)
                   for item in archive.infolist()
                   if ('/BundledRecordings/' in item.filename or '/RerunXRExamples/' in item.filename) and item.filename.endswith(('.zip', '.rxba.zst'))]
    return dict(result='passed' if size <= maximum_mib * 1024 * 1024 else 'failed',
                apk=str(apk), apk_bytes=size, apk_mib=round(size / (1024 * 1024), 3),
                maximum_bytes=maximum_mib * 1024 * 1024, maximum_mib=maximum_mib,
                apk_sha256=hashlib.file_digest(apk.open('rb'), 'sha256').hexdigest(),
                bundled_recordings=bundles)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', required=True, type=Path)
    parser.add_argument('--maximum-mib', type=int, default=500)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    result = inspect(args.apk, args.maximum_mib)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))
    if result['result'] != 'passed':
        raise SystemExit('APK exceeds the agreed size cap; do not install or publish it')

if __name__ == '__main__':
    main()
