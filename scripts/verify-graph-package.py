#!/usr/bin/env python3
"""Verify signed Graph delivery, retained rendering assets and IL2CPP graph types."""
import hashlib,json,os,subprocess,sys,zipfile
from pathlib import Path
builds=Path(os.environ['RERUN_XR_BUILDS']);apk=builds/'graph/rerun-xr-replay.apk';log=builds/'graph-android-build.log'
subprocess.run([sys.executable,'scripts/verify-splat-package.py','--apk',str(apk),'--build-log',str(log)],check=True)
with zipfile.ZipFile(apk) as archive:
 metadata=archive.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
 names=['GraphPanelRenderer','GraphGraphic','GraphPanel']
 for name in names:assert name.encode()+b'\0' in metadata,'Graph type stripped: '+name
result=dict(result='passed',apk=str(apk),apk_sha256=hashlib.file_digest(apk.open('rb'),'sha256').hexdigest(),retained_graph_il2cpp_types=names,baseline_package_report=str(apk.parent/'splat-package-verification.json'),hardware_verified=False)
(apk.parent/'graph-package-verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
