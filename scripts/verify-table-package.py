#!/usr/bin/env python3
"""Validate signed Table delivery with the existing platform/plugin/font checks."""
import argparse,hashlib,json,os,subprocess,sys,zipfile
from pathlib import Path
builds=Path(os.environ['RERUN_XR_BUILDS']);p=argparse.ArgumentParser();p.add_argument('--apk',type=Path,default=builds/'table/rerun-xr-replay.apk');p.add_argument('--build-log',type=Path,default=builds/'table-android-build.log');args=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-splat-package.py','--apk',str(args.apk),'--build-log',str(args.build_log)],check=True)
with zipfile.ZipFile(args.apk)as archive:
 metadata=archive.read('assets/bin/Data/Managed/Metadata/global-metadata.dat');names=['LocalTableQueryProvider','AndroidTableDiagnostics','TablePanelRenderer','TablePanel','TablePage','GraphPanelRenderer','RecordedCanvasRenderer','TensorPanelRenderer','SplatRenderer','PointPresentationEpochs`1','BoundedPrefetch','SourceReplayState']
 for name in names:assert name.encode()+b'\0'in metadata,'Required Table/baseline type stripped: '+name
result=dict(result='passed',apk=str(args.apk),apk_sha256=hashlib.file_digest(args.apk.open('rb'),'sha256').hexdigest(),retained_table_and_baseline_il2cpp_types=names,hardware_verified=False)
(args.apk.parent/'table-package-verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
