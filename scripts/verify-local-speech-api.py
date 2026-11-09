#!/usr/bin/env python3
"""Check actual pinned AAR API shapes and compile the production Android speech code; no device/emulator execution."""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
UNITY = Path('/Volumes/M2_EXT_1/Development/Applications/Unity/6000.3.26f1')


def run(args, destination):
    result = subprocess.run([str(a) for a in args], capture_output=True, text=True)
    destination.write_text(result.stdout + result.stderr)
    if result.returncode:
        raise RuntimeError(destination.read_text()[-6000:])
    return result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/ai-assistant/speech-api-g2p'))
    args = parser.parse_args();args.output.mkdir(parents=True, exist_ok=True)
    spec = importlib.util.spec_from_file_location('prepare_speech', ROOT / 'scripts/prepare-local-speech.py')
    prepare = importlib.util.module_from_spec(spec);spec.loader.exec_module(prepare)
    source = Path('/Volumes/M2_EXT_1/Development/Caches/speech/sherpa-onnx') / prepare.VERSION / ('sherpa-onnx-static-link-onnxruntime-' + prepare.VERSION + '.aar')
    assert hashlib.sha256(source.read_bytes()).hexdigest() == prepare.SHA256
    android = UNITY / 'PlaybackEngines/AndroidPlayer'
    sdk = sorted((android / 'SDK/platforms').glob('android-*/android.jar'))[-1]
    jdk = android / 'OpenJDK/bin'
    kotlin = next(Path('/Volumes/M2_EXT_1/Development/Caches/gradle/caches/modules-2/files-2.1/org.jetbrains.kotlin/kotlin-stdlib/2.2.10').glob('*/*.jar'))
    json_jar = Path('/Volumes/M2_EXT_1/Development/Caches/java/org-json/20250517/json-20250517.jar')
    json_jar.parent.mkdir(parents=True,exist_ok=True)
    if not json_jar.exists():
        with urllib.request.urlopen('https://repo.maven.apache.org/maven2/org/json/json/20250517/json-20250517.jar',timeout=30) as response:
            json_jar.write_bytes(response.read(512*1024))
    assert hashlib.sha256(json_jar.read_bytes()).hexdigest()=='3ea61b2a06e31edf1c91134fe9106b0ebb16628be169f3db75bc7a2b06b45796'
    harness = ROOT / 'assistant/speech/verification/SherpaApiCheck.java'
    production = sorted((ROOT / 'clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib/src').rglob('*.java'))
    with tempfile.TemporaryDirectory(prefix='speech-api-', dir=args.output) as folder:
        temporary = Path(folder);classes = temporary / 'classes';classes.mkdir();jar = temporary / 'classes.jar'
        with zipfile.ZipFile(source) as archive:
            jar.write_bytes(archive.read('classes.jar'))
            library = temporary / 'libsherpa-onnx-jni.so';library.write_bytes(archive.read('jni/arm64-v8a/libsherpa-onnx-jni.so'))
        run([jdk / 'javac', '-source', '8', '-target', '8', '-cp', sdk, '-d', classes, *production], args.output / 'production-java.log')
        run([jdk / 'javac', '-d', classes, harness], args.output / 'harness-java.log')
        report = run([jdk / 'java', '-cp', ':'.join(str(x) for x in [classes, jar, sdk, kotlin]), 'SherpaApiCheck'], args.output / 'api-report.tsv')
        assert 'PASS\t51\t' in report

        guard = ROOT / 'assistant/speech/verification/SpeechPackCheck.java'
        run([jdk / 'javac', '-cp', str(classes)+':'+str(json_jar), '-d', classes, guard], args.output / 'guard-java.log')
        source_pack=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v4-onyx-g2p')
        pack=json.loads((source_pack/'manifest.json').read_text());fixture=temporary/'pack';fixture.mkdir()
        selected=[row for row in pack['files'] if '/espeak-ng-data/' in row['path'] or row['path']=='lexicon-project.txt']
        for row in selected:
            destination=fixture/row['path'];destination.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(source_pack/row['path'],destination)
        pack['files']=selected;pack['tts']['lexicons']=['lexicon-project.txt'];(fixture/'manifest.json').write_text(json.dumps(pack))
        guard_report=run([jdk/'java','-cp',str(classes)+':'+str(json_jar),'io.rerun.xr.assistant.SpeechPackCheck',fixture],args.output/'pack-guard-report.tsv')
        assert 'PASS\t6\t' in guard_report

        normalizer=ROOT/'assistant/speech/verification/SpeechTextNormalizationCheck.java'
        run([jdk/'javac','-cp',str(classes)+':'+str(json_jar),'-d',classes,normalizer],args.output/'normalization-java.log')
        normalization_report=run([jdk/'java','-cp',str(classes)+':'+str(json_jar),'io.rerun.xr.assistant.SpeechTextNormalizationCheck',ROOT/'assistant/speech/synthesis-normalization-vectors.json'],args.output/'normalization-vectors.tsv')
        assert 'PASS\t21\t' in normalization_report

        readelf = next((android / 'NDK/toolchains/llvm/prebuilt').glob('*/bin/llvm-readelf'))
        dependencies = run([readelf, '-d', library], args.output / 'native-dependencies.txt')
        import re
        needed = re.findall(r'Shared library: \[(.*?)\]', dependencies)
        assert needed and set(needed) <= {'libandroid.so', 'liblog.so', 'libm.so', 'libdl.so', 'libc.so'}, needed
        result = {'result': 'passed', 'runtime_version': prepare.VERSION, 'checks': 51, 'pack_guard_checks':6, 'normalization_vectors':21, 'aar_sha256': prepare.SHA256,
                  'scope': 'actual AAR Kotlin reflection and production Java compilation; no native Android execution',
                  'class_jar_sha256': hashlib.sha256(jar.read_bytes()).hexdigest(), 'native_dependencies': needed,
                  'disposable_compiler_outputs_removed': True}
    (args.output / 'verification.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
