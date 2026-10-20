#!/usr/bin/env python3
"""Check packaged ARM64 decoder ABI and IL2CPP call-site evidence; no runtime-load claim."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import zipfile

builds = Path(os.environ['RERUN_XR_BUILDS'])
apk = builds / 'rgbd/rerun-xr-replay.apk'
with zipfile.ZipFile(apk) as archive:
    assert 'assets/image-decoder-notices.txt' in archive.namelist(), 'Decoder notices missing from APK'
    libraries = [name for name in archive.namelist() if name.startswith('lib/')]
    assert {name.split('/')[1] for name in libraries} == {'arm64-v8a'}
    plugin = archive.read('lib/arm64-v8a/librerun_image_decoder.so')
    assert 'lib/arm64-v8a/libil2cpp.so' in libraries
output = builds / 'rgbd/packaged-image-decoder.so'
output.write_bytes(plugin)
reader = Path(os.environ['ANDROID_NDK_HOME']) / 'toolchains/llvm/prebuilt/darwin-x86_64/bin/llvm-readelf'
def read(flag):
    return subprocess.check_output([str(reader), flag, str(output)], text=True)
assert 'AArch64' in read('-h')
assert 'rx_decode' in read('--dyn-syms')
deps = [line.strip() for line in read('-d').splitlines() if '(NEEDED)' in line]
assert all(any(system in line for system in ['[libm.so]', '[libdl.so]', '[libc.so]']) for line in deps)
generated = Path('clients/unity/Library/Bee/Android/Prj/IL2CPP/Il2CppBackup/il2cppOutput')
sites = [str(path.name) for path in generated.glob('*.cpp') if 'rx_decode' in path.read_text()]
assert sites, 'No generated IL2CPP native decoder call site'
result = dict(apk_bytes=apk.stat().st_size, decoder_bytes=len(plugin), decoder_sha256=hashlib.sha256(plugin).hexdigest(), dependencies=deps, il2cpp_call_sites=sites, abi='ARM64 rx_decode', runtime_load_verified=False)
(builds / 'corrective-android-decoder.json').write_text(json.dumps(result, indent=2)+'\n')
print(json.dumps(result, indent=2))
