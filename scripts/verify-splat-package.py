#!/usr/bin/env python3
"""Actual packed splat shader/compute + signed Android/notices proof; no device performance claim."""
import argparse,hashlib,json,os,subprocess,sys,zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);builds=Path(os.environ['RERUN_XR_BUILDS']);p.add_argument('--apk',type=Path,default=builds/'splats/rerun-xr-replay.apk');p.add_argument('--build-log',type=Path,default=builds/'splats-android-build.log');a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-presentation-package.py','--apk',str(a.apk),'--build-log',str(a.build_log),'--require-shader','Splats.shader','--require-shader','SplatSort.compute','--require-shader','TensorPanel.shader','--require-shader','Volume.shader','--require-shader','VolumeUpload.compute','--require-shader','RecordedViewBackground.shader','--require-shader','RecordedViewGrid.shader','--require-labels','--require-recorded-panels'],check=True)
assets=[];log=a.build_log.read_text()
for name in ['Splats.shader','SplatSort.compute']:
 path='Assets/RerunXRUnityClient/Shaders/'+name;assert 'RERUN_XR_SPLAT_PACKED '+path in log,'Missing actual packed splat asset: '+path;assets.append(dict(asset=path,source_sha256=hashlib.sha256((Path('clients/unity')/path).read_bytes()).hexdigest()))
for name in ['Volume.shader','VolumeUpload.compute','TensorPanel.shader','RecordedViewBackground.shader','RecordedViewGrid.shader']:
 path='Assets/RerunXRUnityClient/Shaders/'+name;assert 'RERUN_XR_TENSOR_PACKED '+path in log,'Missing retained baseline rendering asset: '+path;assets.append(dict(asset=path,source_sha256=hashlib.sha256((Path('clients/unity')/path).read_bytes()).hexdigest()))
notices=[]
with zipfile.ZipFile(a.apk)as archive:
 for name in ['LICENSE-MIT.txt','LICENSE-APACHE.txt','provenance.json']:
  source=Path('clients/unity/Assets/StreamingAssets/rerun-splats')/name;packed=archive.read('assets/rerun-splats/'+name);assert packed==source.read_bytes();notices.append(dict(file=name,sha256=hashlib.sha256(packed).hexdigest()))
result=dict(result='passed',apk=str(a.apk),apk_sha256=hashlib.sha256(a.apk.read_bytes()).hexdigest(),actual_packed_splat_assets=assets,notices=notices,hardware_verified=False);(a.apk.parent/'splat-package-verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
