#!/usr/bin/env python3
"""Remove incremental ZIP holes from a debug APK, preserving every application payload."""
import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def certificate(signer, apk):
    report = subprocess.check_output([str(signer), 'verify', '--print-certs', str(apk)], text=True)
    matches = re.findall(r'Signer #\d+ certificate SHA-256 digest: ([0-9a-f]+)', report)
    if len(matches) != 1 or 'CN=Android Debug' not in report:
        raise ValueError('Only a single Android development signer is supported')
    return matches[0]


def payloads(apk):
    signing = re.compile(r'META-INF/(MANIFEST\.MF|[^/]+\.(SF|RSA|DSA|EC))$', re.I)
    result = {}
    with zipfile.ZipFile(apk) as archive:
        if len(archive.namelist()) != len(set(archive.namelist())):
            raise ValueError('Duplicate APK entry')
        for info in archive.infolist():
            if signing.fullmatch(info.filename):
                continue
            with archive.open(info) as stream:
                result[info.filename] = (info.file_size, hashlib.file_digest(stream, 'sha256').hexdigest())
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', required=True, type=Path)
    parser.add_argument('--build-tools', required=True, type=Path)
    parser.add_argument('--keystore', type=Path, default=Path.home() / '.android/debug.keystore')
    args = parser.parse_args()
    apk = args.apk.resolve()
    signer = args.build_tools / 'apksigner'
    align = args.build_tools / 'zipalign'
    original_cert = certificate(signer, apk)
    original_payloads = payloads(apk)
    before = dict(bytes=apk.stat().st_size, sha256=digest(apk))
    with tempfile.TemporaryDirectory(prefix='.compact-apk-', dir=apk.parent) as folder:
        folder = Path(folder)
        unsigned, aligned, signed = (folder / name for name in ('unsigned.apk', 'aligned.apk', 'signed.apk'))
        with zipfile.ZipFile(apk) as source, zipfile.ZipFile(unsigned, 'w', compresslevel=6) as target:
            for info in source.infolist():
                with source.open(info) as reader, target.open(copy.copy(info), 'w') as writer:
                    shutil.copyfileobj(reader, writer, 64 * 1024)
        subprocess.run([str(align), '-P', '16', '-f', '4', str(unsigned), str(aligned)], check=True)
        subprocess.run([str(signer), 'sign', '--ks', str(args.keystore), '--ks-key-alias', 'androiddebugkey',
                        '--ks-pass', 'pass:android', '--key-pass', 'pass:android', '--v4-signing-enabled', 'false',
                        '--out', str(signed), str(aligned)], check=True)
        if certificate(signer, signed) != original_cert or payloads(signed) != original_payloads:
            raise ValueError('Signer or application payload changed during compaction')
        subprocess.run([str(align), '-c', '-P', '16', '4', str(signed)], check=True)
        after = dict(bytes=signed.stat().st_size, sha256=digest(signed))
        if after['bytes'] >= before['bytes']:
            raise ValueError('Compaction did not reduce APK size')
        os.replace(signed, apk)
    report = dict(result='passed', before=before, after=after, recovered_bytes=before['bytes']-after['bytes'],
                  application_payloads_unchanged=len(original_payloads), signer_sha256=original_cert,
                  signature_verified=True, alignment_verified=True)
    apk.with_suffix('.compaction.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
