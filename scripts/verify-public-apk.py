#!/usr/bin/env python3
"""Reject private assistant resources in an APK without reading local credentials."""
import argparse
import zipfile
from pathlib import Path

MARKER = b'rerun-xr-private-openai/1'

def verify(apk):
    scanned = 0
    with zipfile.ZipFile(apk) as archive:
        for name in archive.namelist():
            if 'RerunXRPrivate' in name or name.endswith('/OpenAI.json'):
                raise ValueError('Private assistant resource is packaged')
            # IL2CPP metadata includes parser constants, not credential resources.
            if not name.startswith('assets/bin/Data/') or '/Managed/' in name or name.endswith('/'):
                continue
            scanned += 1
            with archive.open(name) as stream:
                tail = b''
                while chunk := stream.read(65536):
                    block = tail + chunk
                    if MARKER in block:
                        raise ValueError('Private assistant payload is packaged')
                    tail = block[-len(MARKER):]
    return scanned

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', required=True, type=Path)
    args = parser.parse_args()
    print('PASS: public APK; resource files scanned:', verify(args.apk))
