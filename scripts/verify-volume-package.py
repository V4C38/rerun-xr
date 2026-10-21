#!/usr/bin/env python3
"""Validate signed volume package and actual packed shader/compute report; device execution remains pending."""
import argparse,hashlib,json,os,subprocess,sys
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);builds=Path(os.environ['RERUN_XR_BUILDS']);p.add_argument('--apk',type=Path,default=builds/'volumes/rerun-xr-replay.apk');p.add_argument('--build-log',type=Path,default=builds/'volumes-android-build.log');a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-presentation-package.py','--apk',str(a.apk),'--build-log',str(a.build_log),'--require-shader','Volume.shader','--require-shader','VolumeUpload.compute','--require-labels','--require-recorded-panels'],check=True)
log=a.build_log.read_text();assets=[]
for name in ['Volume.shader','VolumeUpload.compute']:
 path='Assets/RerunXRUnityClient/Shaders/'+name;assert 'RERUN_XR_VOLUME_PACKED '+path in log,'Asset absent from actual packed build report: '+path;assets.append(dict(asset=path,source_sha256=hashlib.sha256((Path('clients/unity')/path).read_bytes()).hexdigest()))
result=dict(result='passed',apk=str(a.apk),apk_sha256=hashlib.sha256(a.apk.read_bytes()).hexdigest(),actual_packed_volume_assets=assets,hardware_verified=False);(a.apk.parent/'volume-package-verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
