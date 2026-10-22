#!/usr/bin/env python3
"""Verify calibrated camera retention and every previously accepted package guard."""
import argparse,hashlib,json,subprocess,sys,zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',type=Path,required=True);p.add_argument('--build-log',type=Path,required=True);a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-spatial-parity-package.py','--apk',str(a.apk),'--build-log',str(a.build_log)],check=True)
required=['CameraProjection','LookThroughCamera','CameraMatrix','OpenLookThrough','CloseLookThrough','CameraActionHit','LookRaycastDistance']
with zipfile.ZipFile(a.apk)as z:
 metadata=z.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
 for name in required:assert name.encode()+b'\0'in metadata,'Camera presentation code stripped: '+name
with a.apk.open('rb')as f:digest=hashlib.file_digest(f,'sha256').hexdigest()
report=dict(result='passed',apk_sha256=digest,retained=required,hardware_verified=False)
a.apk.with_name('camera-lookthrough-package-verification.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
