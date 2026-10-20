#!/usr/bin/env python3
"""Pinned, static-dependency native plugins. Run through scripts/dev run."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
DEPS = {
    'jpeg': ('libjpeg-turbo/libjpeg-turbo', '3.1.3', '3a13a5ba767dc8264bc40b185e41368a80d5d5f945944d1dbaa4b2fb0099f4e5', 'LICENSE.md'),
    'png': ('pnggroup/libpng', 'v1.6.50', '71158e53cfdf2877bc99bcab33641d78df3f48e6e0daad030afe9cb8c031aa46', 'LICENSE'),
    'zlib': ('madler/zlib', 'v1.3.1', '17e88863f3600672ab49182f217281b6fc4d3c762bde361935e436a95214d05c', 'LICENSE'),
}

def main():
    base = Path(os.environ['RERUN_XR_BUILDS']) / 'image-decoder'
    deps = base / 'sources'
    deps.mkdir(parents=True, exist_ok=True)
    for name, (repo, tag, digest, license_name) in DEPS.items():
        archive = base / (name + '.tar.gz')
        if not archive.exists():
            urllib.request.urlretrieve(f'https://github.com/{repo}/archive/refs/tags/{tag}.tar.gz', archive)
        if hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
            raise RuntimeError(f'{name} source checksum mismatch')
        if not (deps / name).exists():
            with tarfile.open(archive) as tar:
                # Verified upstream archives contain a single versioned root.
                tar.extractall(deps, filter='data')
                (deps / tar.getmembers()[0].name.split('/')[0]).rename(deps / name)
        shutil.copyfile(deps / name / license_name, ROOT / 'native/image_decoder/licenses' / (name + '.txt'))
    licenses = ROOT / 'native/image_decoder/licenses'
    shutil.copyfile(deps / 'jpeg/README.ijg', licenses / 'README.ijg')
    notices = ROOT / 'clients/unity/Assets/StreamingAssets/image-decoder-notices.txt'
    notices.parent.mkdir(parents=True, exist_ok=True)
    notices.write_text('This software is based in part on the work of the Independent JPEG Group.\n\n' +
                      '\n\n'.join((licenses / name).read_text() for name in ['jpeg.txt', 'README.ijg', 'png.txt', 'zlib.txt']))
    for platform in (sys.argv[1:] or ['macos', 'android']):
        build = base / platform
        args = ['-DCMAKE_BUILD_TYPE=Release', f'-DDEPS={deps}']
        if platform == 'android':
            args += [f'-DCMAKE_TOOLCHAIN_FILE={os.environ["ANDROID_NDK_HOME"]}/build/cmake/android.toolchain.cmake', '-DANDROID_ABI=arm64-v8a', '-DANDROID_PLATFORM=android-29']
            dest = ROOT / 'clients/unity/Assets/Plugins/Android/arm64-v8a/librerun_image_decoder.so'
        elif platform == 'macos':
            args += ['-DCMAKE_OSX_ARCHITECTURES=arm64', '-DCMAKE_OSX_DEPLOYMENT_TARGET=11.0', '-DWITH_SIMD=OFF']
            dest = ROOT / 'clients/unity/Assets/Plugins/macOS/librerun_image_decoder.dylib'
        else:
            raise ValueError(platform)
        jpeg_build = base / (platform + '-jpeg')
        jpeg_install = base / (platform + '-jpeg-install')
        subprocess.run(['cmake', '-S', str(deps / 'jpeg'), '-B', str(jpeg_build), *args, '-DENABLE_SHARED=OFF', '-DENABLE_STATIC=ON', '-DWITH_TOOLS=OFF', '-DWITH_TESTS=OFF', f'-DCMAKE_INSTALL_PREFIX={jpeg_install}', '-DCMAKE_POSITION_INDEPENDENT_CODE=ON'], check=True)
        subprocess.run(['cmake', '--build', str(jpeg_build), '--target', 'install', '-j', '4'], check=True)
        args += [f'-DJPEG_ROOT={jpeg_install}']
        subprocess.run(['cmake', '-S', str(ROOT / 'native/image_decoder'), '-B', str(build), *args], check=True)
        subprocess.run(['cmake', '--build', str(build), '--target', 'rerun_image_decoder', '-j', '4'], check=True)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(build / dest.name, dest)
        print(dest)

if __name__ == '__main__':
    main()
