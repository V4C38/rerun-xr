#!/usr/bin/env python3
"""Retain line/arrow typed picking and every previously accepted package prerequisite."""
import argparse, hashlib, json, subprocess, sys, zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--apk',type=Path,required=True)
p.add_argument('--build-log',type=Path,required=True)
a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-recording-browser-package.py','--apk',str(a.apk),'--build-log',str(a.build_log)],check=True)
required=['LineTile','InstanceRenderer','PickPrimitiveKind','SourceSelection','get_VariableRadii','get_MaxWorldRadius','get_MaxScreenRadius','DeliveredInstance','SurfaceOpacity','EnablePicking','get_WorldArrow']
with zipfile.ZipFile(a.apk) as package:
    metadata=package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in required:
        assert name.encode()+b'\0' in metadata,'Line/arrow feature stripped: '+name
report=dict(result='passed',apk=str(a.apk),apk_sha256=hashlib.file_digest(a.apk.open('rb'),'sha256').hexdigest(),retained_line_arrow_metadata=required,physical_headset=False)
a.apk.with_name('line-radii-package-verification.json').write_text(json.dumps(report,indent=2)+'\n')
print(json.dumps(report,indent=2))
