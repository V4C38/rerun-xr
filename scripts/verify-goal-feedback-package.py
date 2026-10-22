#!/usr/bin/env python3
"""Check goal feedback IL2CPP retention and preserve all accepted camera/prior package guards."""
import argparse,hashlib,json,subprocess,sys,zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',type=Path,required=True);p.add_argument('--build-log',type=Path,required=True);a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-camera-lookthrough-package.py','--apk',str(a.apk),'--build-log',str(a.build_log)],check=True)
required=['GoalFeedback','GoalFeedbackConfiguration','ObservePoseAsync','ReceivePose','UpdateGoalFeedback','ObserveGoalPose']
with zipfile.ZipFile(a.apk)as z:
    metadata=z.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
    for name in required:assert name.encode()+b'\0'in metadata,'Goal feedback stripped: '+name
with a.apk.open('rb')as f:digest=hashlib.file_digest(f,'sha256').hexdigest()
report={'result':'passed','apk_sha256':digest,'retained':required,'physical_arrival_verified':False,'hardware_verified':False}
a.apk.with_name('goal-feedback-package-verification.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
