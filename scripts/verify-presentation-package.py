#!/usr/bin/env python3
"""Validate M3 package contents; physical rendering/loading remains a hardware gate."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import zipfile


def main():
    builds = Path(os.environ['RERUN_XR_BUILDS']).resolve()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apk', type=Path, default=builds / 'm3/rerun-xr-replay.apk')
    parser.add_argument('--build-log', type=Path, default=builds / 'm3-android-build.log')
    parser.add_argument('--require-shader', action='append', default=[])
    parser.add_argument('--require-labels', action='store_true', help='Verify the packaged TMP source notice, mobile SDF shader and bounded Inter atlas')
    args = parser.parse_args()
    apk = args.apk.resolve()
    if not apk.is_relative_to(builds):
        parser.error('APK must stay on the external builds volume')
    subprocess.run([sys.executable, 'scripts/verify-android-decoder.py', '--apk', str(apk)], check=True)
    project = Path('clients/unity')
    ui = project / 'Assets/RerunXRUnityClient/Resources/RerunXR'
    manifest_bytes = (ui / 'Provenance.json').read_bytes()
    manifest = json.loads(manifest_bytes)
    with zipfile.ZipFile(apk) as package:
        if args.require_labels:
            notice=ui / 'Licenses/TextMeshPro-Unity-LICENSE.md'
            assert package.read('assets/rerun-ui-notices/TextMeshPro-Unity-LICENSE.txt') == notice.read_bytes(), 'TMP source notice differs'

        assert package.read('assets/rerun-ui-notices/provenance.json') == manifest_bytes, 'Packaged provenance differs'
        for notice in manifest['notices']:
            name = notice['resource'].split('/')[-1] + '.txt'
            data = package.read('assets/rerun-ui-notices/' + name)
            assert hashlib.sha256(data).hexdigest() == notice['sha256'], 'Packaged license differs: ' + name
    tools = sorted((Path(os.environ['ANDROID_HOME']) / 'build-tools').glob('*/aapt2'))
    badging = subprocess.check_output([str(tools[-1]), 'dump', 'badging', str(apk)], text=True)
    assert "package: name='com.rerunxr.client'" in badging
    assert "uses-permission: name='android.permission.INTERNET'" in badging
    log = args.build_log.read_text()
    assert 'RERUN_XR_M0_VALIDATION errors=0' in log, 'PICO validation did not pass'
    for font in manifest['fonts']:
        path = font['file'] if 'file' in font else font.get('asset', '')
        assert path and Path(path).name in log, 'Font missing from build resource evidence: ' + str(font)
    if args.require_labels:
        for asset in ('Inter-Medium-SDF.asset','TMP_SDF-Mobile.shader'):
            assert asset in log, 'Label asset missing from build evidence: ' + asset
        font=(ui / 'Fonts/Inter-Medium-SDF.asset').read_text()
        assert 'm_AtlasWidth: 2048' in font and 'm_AtlasHeight: 2048' in font and 'm_IsMultiAtlasTexturesEnabled: 0' in font, 'Unbounded label atlas configuration'
    assert 'MapBase.shader' in log, 'Map-base shader missing from build evidence'
    for shader in args.require_shader:
        assert shader in log, 'Required shader missing from build evidence: ' + shader
    result = dict(result='passed', apk=str(apk), apk_sha256=hashlib.sha256(apk.read_bytes()).hexdigest(),
                  packaged_notices=len(manifest['notices']), provenance_matches=True,
                  fonts_in_build_report=True, map_base_shader_in_build_report=True,
                  additional_shaders=args.require_shader, labels_verified=args.require_labels,
                  application_id='com.rerunxr.client', internet_permission=True,
                  hardware_verified=False)
    (apk.parent / 'presentation-package-verification.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
