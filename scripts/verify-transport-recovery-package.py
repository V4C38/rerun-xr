#!/usr/bin/env python3
"""Check ARM64 IL2CPP recovery retention after the complete accepted zstd/package guard chain."""
import argparse
import hashlib
import json
import subprocess
import sys
import zipfile
from pathlib import Path

REQUIRED_TYPES = ('TransportRecovery','RecoveryAttempt','RecoveryPhase','ReplayResumePoint','SourceResume','RecoveryQueryIntents','RecoveryViewVisibility','RecoveryPanelState')
REQUIRED_METHODS = ('StartTransportRecovery','CancelTransportRecovery','ShowRecovery','RequireInputRelease')

def verify_metadata(metadata):
    for name in REQUIRED_TYPES+REQUIRED_METHODS:
        if b'\0'+name.encode()+b'\0' not in metadata:
            raise ValueError('Production recovery IL2CPP metadata missing: '+name)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk',type=Path,required=True)
    parser.add_argument('--build-log',type=Path,required=True)
    args=parser.parse_args()
    subprocess.run([sys.executable,'scripts/verify-zstd-package.py','--apk',str(args.apk),'--build-log',str(args.build_log)],check=True)
    with zipfile.ZipFile(args.apk) as archive:
        if 'lib/arm64-v8a/libil2cpp.so' not in archive.namelist():raise ValueError('ARM64 IL2CPP library missing')
        verify_metadata(archive.read('assets/bin/Data/Managed/Metadata/global-metadata.dat'))
    report=dict(result='passed',apk_sha256=hashlib.sha256(args.apk.read_bytes()).hexdigest(),retained_recovery_types=REQUIRED_TYPES,retained_recovery_methods=REQUIRED_METHODS,guard_chain='verify-zstd-package.py -> complete existing source/cache/codec/plugin/package guards',scope='Actual package metadata/ARM64 retention; transport behavior requires the separate real-source Unity proof',physical_headset=False)
    args.apk.with_name('transport-recovery-package-verification.json').write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(report,indent=2))

if __name__=='__main__':main()
