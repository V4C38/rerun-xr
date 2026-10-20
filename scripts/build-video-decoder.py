#!/usr/bin/env python3
"""Build the pure-Java Android AAR and local Editor FFmpeg adapter on the SSD."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import zipfile

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--install', action='store_true', help='Install verified plugin outputs into Unity assets')
args = parser.parse_args()
build = Path(os.environ['RERUN_XR_BUILDS']) / 'video-decoder'
build.mkdir(parents=True, exist_ok=True)
java_home = Path(os.environ['JAVA_HOME'])
android = Path(os.environ['ANDROID_HOME'])
platforms = sorted((android / 'platforms').glob('android-*/android.jar'), key=lambda p: int(p.parent.name.split('-')[1].split('.')[0]))
classes = build / 'classes'
classes.mkdir(exist_ok=True)
java = root / 'native/video_decoder/android/com/rerunxr/video/VideoDecoder.java'
subprocess.run([str(java_home / 'bin/javac'), '--release', '8', '-classpath', str(platforms[-1]), '-d', str(classes), *map(str, java.parent.glob('*.java'))], check=True)
jar = build / 'classes.jar'
subprocess.run([str(java_home / 'bin/jar'), 'cf', str(jar), '-C', str(classes), '.'], check=True)
aar = build / 'rerunxr-video.aar'
with zipfile.ZipFile(aar, 'w', zipfile.ZIP_DEFLATED) as archive:
    archive.write(jar, 'classes.jar')
    archive.write(root / 'native/video_decoder/android/AndroidManifest.xml', 'AndroidManifest.xml')
    archive.writestr('R.txt', '')
    archive.writestr('consumer-rules.pro', '-keep class com.rerunxr.video.** { *; }\n')
    archive.writestr('proguard.txt', '-keep class com.rerunxr.video.** { *; }\n')
flags = subprocess.check_output(['pkg-config', '--cflags', '--libs', 'libavcodec', 'libavutil', 'libswscale'], text=True).split()
source = root / 'native/video_decoder/editor/decoder.c'
dylib = build / 'librerun_video_decoder.dylib'
subprocess.run(['clang', '-std=c11', '-O2', '-fvisibility=hidden', '-Wall', '-Wextra', '-Werror', '-dynamiclib', '-arch', 'arm64', '-mmacosx-version-min=15.0', str(source), '-o', str(dylib), *flags], check=True)
provenance = {'source_sha256': {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest() for p in [*java.parent.glob("*.java"), source]},
              'aar_sha256': hashlib.sha256(aar.read_bytes()).hexdigest(), 'editor_dylib_sha256': hashlib.sha256(dylib.read_bytes()).hexdigest(),
              'ffmpeg_version': subprocess.check_output(['ffmpeg', '-version'], text=True).splitlines(),
              'ffmpeg_license': subprocess.check_output(['ffmpeg', '-L'], text=True, stderr=subprocess.STDOUT).splitlines(),
              'ffmpeg_linkage': subprocess.check_output(['otool', '-L', str(dylib)], text=True).splitlines(),
              'android_runtime': 'Android platform MediaCodec/ImageReader only; no FFmpeg in Android AAR',
              'editor_runtime': 'Locally installed host FFmpeg shared libraries; not redistributed in Android package',
              'native_output_slots': 6, 'native_frame_pool_bytes_max': 6*(2304000+2304000//2+4096), 'per_decoder_input_bytes_max': 8*1024*1024}
(build / 'provenance.json').write_text(json.dumps(provenance, indent=2) + '\n')
if args.install:
    for output, destination in [(aar, root / 'clients/unity/Assets/Plugins/Android/rerunxr-video.aar'), (dylib, root / 'clients/unity/Assets/Plugins/macOS/librerun_video_decoder.dylib')]:
        destination.parent.mkdir(exist_ok=True, parents=True)
        shutil.copyfile(output, destination)
    notices = root / "clients/unity/Assets/StreamingAssets/rerun-video"
    notices.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(build / "provenance.json", notices / "provenance.json")
    shutil.copyfile(root / "native/video_decoder/README.md", notices / "README.txt")
print(json.dumps({'aar': str(aar), 'editor': str(dylib), 'provenance': str(build / 'provenance.json')}))
