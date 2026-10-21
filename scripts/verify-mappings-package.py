#!/usr/bin/env python3
"""Retain typed component mappings and all previously accepted controls prerequisites."""
import argparse, hashlib, json, subprocess, sys, zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--apk', type=Path, required=True)
p.add_argument('--build-log', type=Path, required=True)
a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-controls-package.py','--apk',str(a.apk),'--build-log',str(a.build_log)],check=True)
names=['ComponentMappingSource','ComponentMappingDiagnostic','ComponentMappingJson']
with zipfile.ZipFile(a.apk) as package:
    metadata=package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in names:
        assert name.encode()+b'\0' in metadata,'Required mapping type stripped: '+name
report=dict(result='passed',apk=str(a.apk),apk_sha256=hashlib.file_digest(a.apk.open('rb'),'sha256').hexdigest(),retained_mapping_types=names,hardware_verified=False)
a.apk.with_name('mappings-package-verification.json').write_text(json.dumps(report,indent=2)+'\n')
print(json.dumps(report,indent=2))
