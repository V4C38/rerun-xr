#!/usr/bin/python3
"""Install the pinned official PICO Unity distribution on the guarded SSD."""
import hashlib
import json
from pathlib import Path
import runpy
import shutil
import urllib.request
import zipfile

repo = Path(__file__).resolve().parent.parent
dev = runpy.run_path(str(repo / 'scripts/dev'))
config = dev['load_config']()
mount, root, checkout, _ = dev['guard'](config)
pin = json.loads((repo / 'config/dependencies.json').read_text())['pico_unity_sdk']
archive = root / 'Downloads' / pin['archive']
destination = root / 'SDKs' / ('PICO-Unity-SDK-' + pin['version'])
for path in (archive, destination):
    dev['require_external'](path, mount)
if not archive.exists():
    url = ('https://developer.picoxr.com/api/v1/sdk/download?sdk_id=' + pin['sdk_id']
           + '&version_id=' + pin['version_id'])
    with urllib.request.urlopen(url, timeout=60) as response:
        metadata = json.load(response)
    download = metadata['data']['package_path']
    partial = archive.with_suffix('.partial')
    with urllib.request.urlopen(download, timeout=120) as response, partial.open('wb') as output:
        shutil.copyfileobj(response, output)
    partial.replace(archive)
digest = hashlib.sha256(archive.read_bytes()).hexdigest()
if digest != pin['sha256']:
    raise SystemExit('PICO distribution checksum mismatch: ' + str(archive))
if not (destination / 'XR/package.json').exists():
    destination.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive) as package:
        for member in package.infolist():
            (destination / member.filename).resolve().relative_to(destination.resolve())
        package.extractall(destination)
package = json.loads((destination / 'XR/package.json').read_text())
if package['version'] != pin['version']:
    raise SystemExit('Installed PICO SDK version does not match the pin')
# The 6.1.1 archive's OpenXR 1.16 feature names a custom loader with this suffix,
# while its AAR has the old filename. Preserve the bytes and GUID, correct the name.
android = destination / 'XR/Runtime/Android'
old_loader = android / 'LoaderForUnitySDK.aar'
new_loader = android / 'LoaderForUnitySDK_1_1_0.aar'
if old_loader.exists():
    if new_loader.exists():
        raise SystemExit('Both old and corrected PICO loaders exist; inspect ' + str(android))
    old_loader.rename(new_loader)
    old_loader.with_suffix('.aar.meta').rename(new_loader.with_suffix('.aar.meta'))
if not new_loader.exists():
    raise SystemExit('PICO OpenXR loader is missing')
link = repo / '.local/sdk' / ('pico-unity-' + pin['version'])
link.parent.mkdir(parents=True, exist_ok=True)
if link.is_symlink():
    if link.resolve() != destination.resolve():
        raise SystemExit('SDK link points somewhere else: ' + str(link))
elif link.exists():
    raise SystemExit('SDK link path is already occupied: ' + str(link))
else:
    link.symlink_to(destination, target_is_directory=True)
print('Verified PICO Unity SDK ' + pin['version'] + ': ' + str(destination))
