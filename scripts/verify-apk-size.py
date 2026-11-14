#!/usr/bin/env python3
"""Reject oversized deliverables before installation; report bundled replay payload separately."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

def inspect(apk: Path, maximum_mib: int | None = None, *, maximum_bytes: int = 599_000_000) -> dict:
    if maximum_mib is not None:
        maximum_bytes = maximum_mib * 1024 * 1024
    if maximum_bytes < 1:
        raise ValueError("APK cap must be positive")
    size = apk.stat().st_size
    with zipfile.ZipFile(apk) as archive:
        bundles = [dict(path=item.filename, bytes=item.file_size, apk_bytes=item.compress_size)
                   for item in archive.infolist()
                   if ('/BundledRecordings/' in item.filename or '/RerunXRExamples/' in item.filename) and item.filename.endswith(('.zip', '.rxba.zst'))]
    return dict(result='passed' if size <= maximum_bytes else 'failed',
                apk=str(apk), apk_bytes=size, apk_mib=round(size / (1024 * 1024), 3),
                maximum_bytes=maximum_bytes, maximum_mib=maximum_bytes / (1024 * 1024),
                apk_sha256=hashlib.file_digest(apk.open('rb'), 'sha256').hexdigest(),
                bundled_recordings=bundles)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', required=True, type=Path)
    caps = parser.add_mutually_exclusive_group()
    caps.add_argument('--maximum-mib', type=int, help='Explicit legacy MiB override')
    caps.add_argument('--maximum-bytes', type=int, default=599_000_000)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    result = inspect(args.apk, args.maximum_mib, maximum_bytes=args.maximum_bytes)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))
    if result['result'] != 'passed':
        raise SystemExit('APK exceeds the agreed size cap; do not install or publish it')

if __name__ == '__main__':
    main()
