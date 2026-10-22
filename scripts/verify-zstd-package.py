#!/usr/bin/env python3
"""Verify actual ARM64 IL2CPP codec retention after all existing package guards."""
import argparse,hashlib,json,subprocess,sys,zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',required=True,type=Path);p.add_argument('--build-log',required=True,type=Path);a=p.parse_args()
subprocess.run([sys.executable,'scripts/verify-resource-cache-package.py','--apk',str(a.apk),'--build-log',str(a.build_log)],check=True)
required=['BinaryFrameCompression','Decompressor','ZSTD_DCtx_s']
with zipfile.ZipFile(a.apk) as archive:
 metadata=archive.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
 for name in required:assert name.encode()+b'\0' in metadata,'Managed zstd IL2CPP code stripped: '+name
 for name in ['Unsafe-LICENSE-MIT.txt','ZstdSharp-LICENSE-MIT.txt','zstd-LICENSE-BSD.txt','PROVENANCE.json']:
  assert archive.read('assets/rerun-codec-notices/'+name)==(Path('clients/unity/Assets/Plugins/RerunXR/Zstd')/name).read_bytes(),'Codec notice missing or differs: '+name
 assert 'lib/arm64-v8a/libil2cpp.so' in archive.namelist(),'ARM64 IL2CPP missing'
report=dict(result='passed',apk_sha256=hashlib.sha256(a.apk.read_bytes()).hexdigest(),retained_zstd_metadata=required,codec='ZstdSharp.Port0.8.8 managed netstandard2.1',physical_headset=False)
a.apk.with_name('zstd-package-verification.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report,indent=2))
