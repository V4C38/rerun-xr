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
ORT_VERSION = '1.24.3'
ORT_AAR_SHA256 = '67397e4a970e75617f765d2015ceaf911917e1d822276cfb5792744e8085cbce'
ORT_HOST_JAR_SHA256 = 'ca7664d1bec1527606629cdae0803beb124ef47cadd90e2f0201b092141ec107'


def run(args, destination):
    result = subprocess.run([str(a) for a in args], capture_output=True, text=True)
    destination.write_text(result.stdout + result.stderr)
    if result.returncode:
        raise RuntimeError(destination.read_text()[-6000:])
    return result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/ai-assistant/speech-api-g2p'))
    parser.add_argument('--native-pack', type=Path, help='Optional actual host JNI inference with an already prepared, pinned Chatterbox pack; never Android execution')
    parser.add_argument('--native-manifest-sha256')
    parser.add_argument('--native-text', default='Shoulder. Gripper. Scanner bore. Press play.')
    parser.add_argument('--native-threads', type=int, choices=range(1,9), default=2)
    parser.add_argument('--native-reference', type=Path, help='Independent official Python inference report; compare actual speech token IDs')
    args = parser.parse_args();args.output.mkdir(parents=True, exist_ok=True)
    if args.native_pack and not args.native_manifest_sha256:
        parser.error('--native-pack requires --native-manifest-sha256')
    spec = importlib.util.spec_from_file_location('prepare_speech', ROOT / 'scripts/prepare-local-speech.py')
    prepare = importlib.util.module_from_spec(spec);spec.loader.exec_module(prepare)
    source = Path('/Volumes/M2_EXT_1/Development/Caches/speech/sherpa-onnx') / prepare.VERSION / ('sherpa-onnx-static-link-onnxruntime-' + prepare.VERSION + '.aar')
    assert hashlib.sha256(source.read_bytes()).hexdigest() == prepare.SHA256
    ort_source = Path('/Volumes/M2_EXT_1/Development/Caches/java/onnxruntime') / ORT_VERSION / ('onnxruntime-android-' + ORT_VERSION + '.aar')
    if not ort_source.exists():
        ort_source.parent.mkdir(parents=True, exist_ok=True)
        url = 'https://repo.maven.apache.org/maven2/com/microsoft/onnxruntime/onnxruntime-android/' + ORT_VERSION + '/' + ort_source.name
        with urllib.request.urlopen(url, timeout=60) as response:
            data = response.read(64 * 1024 * 1024 + 1)
        assert len(data) <= 64 * 1024 * 1024 and hashlib.sha256(data).hexdigest() == ORT_AAR_SHA256
        ort_source.write_bytes(data)
    assert hashlib.sha256(ort_source.read_bytes()).hexdigest() == ORT_AAR_SHA256
    gradle = (ROOT / 'clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib/build.gradle').read_text()
    assert "compileOnly files('libs/onnxruntime-api.jar')" in gradle
    assert 'implementation \'com.microsoft.onnxruntime:' not in gradle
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
        ort_jar = temporary / 'onnxruntime-classes.jar'
        with zipfile.ZipFile(ort_source) as archive:
            ort_jar.write_bytes(archive.read('classes.jar'))
            ort_libraries = []
            for name in ['libonnxruntime.so', 'libonnxruntime4j_jni.so']:
                destination = temporary / name; destination.write_bytes(archive.read('jni/arm64-v8a/' + name)); ort_libraries.append(destination)
        run([jdk / 'javac', '-source', '8', '-target', '8', '-cp', str(sdk)+':'+str(ort_jar), '-d', classes, *production], args.output / 'production-java.log')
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

        chatterbox = ROOT / 'assistant/speech/verification/ChatterboxCheck.java'
        run([jdk/'javac','-cp',':'.join(str(p) for p in [classes,json_jar,ort_jar]),'-d',classes,chatterbox],args.output/'chatterbox-java.log')
        chatterbox_report=run([jdk/'java','-cp',':'.join(str(p) for p in [classes,json_jar,ort_jar]),'io.rerun.xr.assistant.ChatterboxCheck',
            '/Volumes/M2_EXT_1/Development/Caches/speech/chatterbox-turbo-onnx-q8/tokenizer.json',ROOT/'assistant/speech/verification/chatterbox-tokenizer-vectors.json'],args.output/'chatterbox-vectors.tsv')
        chatterbox_checks = len(json.loads((ROOT/'assistant/speech/verification/chatterbox-tokenizer-vectors.json').read_text())['vectors']) + 8
        assert 'PASS\t' + str(chatterbox_checks) + '\t' in chatterbox_report

        readelf = next((android / 'NDK/toolchains/llvm/prebuilt').glob('*/bin/llvm-readelf'))
        dependencies = run([readelf, '-d', library], args.output / 'native-dependencies.txt')
        import re
        needed = re.findall(r'Shared library: \[(.*?)\]', dependencies)
        assert needed and set(needed) <= {'libandroid.so', 'liblog.so', 'libm.so', 'libdl.so', 'libc.so'}, needed
        symbols = run([readelf, '--dyn-syms', library], args.output / 'sherpa-native-symbols.txt')
        assert 'OrtGetApiBase' not in symbols, 'Recheck ORT ABI isolation if sherpa exports the public runtime'
        ort_dependencies = {}
        for ort_library in ort_libraries:
            dynamic = run([readelf, '-d', ort_library], args.output / (ort_library.name + '-dependencies.txt'))
            names = re.findall(r'Shared library: \[(.*?)\]', dynamic)
            assert set(names) <= {'libandroid.so','liblog.so','libm.so','libdl.so','libc.so','libonnxruntime.so'}
            ort_dependencies[ort_library.name] = names
        native_report = None
        if args.native_pack:
            host_jar = ort_source.parent / ('onnxruntime-' + ORT_VERSION + '.jar')
            if not host_jar.exists():
                url = 'https://repo.maven.apache.org/maven2/com/microsoft/onnxruntime/onnxruntime/' + ORT_VERSION + '/' + host_jar.name
                with urllib.request.urlopen(url, timeout=60) as response:
                    data = response.read(64 * 1024 * 1024 + 1)
                assert len(data) <= 64 * 1024 * 1024 and hashlib.sha256(data).hexdigest() == ORT_HOST_JAR_SHA256
                host_jar.write_bytes(data)
            assert hashlib.sha256(host_jar.read_bytes()).hexdigest() == ORT_HOST_JAR_SHA256
            native_classpath = ':'.join(str(p) for p in [classes,json_jar,host_jar])
            run([jdk/'javac','-cp',native_classpath,'-d',classes,ROOT/'assistant/speech/verification/ChatterboxNativeCheck.java'], args.output/'native-harness-java.log')
            native_stdout = run([jdk/'java','-cp',native_classpath,'io.rerun.xr.assistant.ChatterboxNativeCheck',args.native_pack,args.native_manifest_sha256,args.native_text,args.output/'chatterbox-native.wav',args.native_threads],args.output/'native-inference.log')
            assert 'PASS\tcanceled_before_load' in native_stdout and 'PASS\tterminated_native_run' in native_stdout
            native_report = json.loads(native_stdout[native_stdout.index('{'):native_stdout.rindex('}')+1])
            import resource
            import sys
            peak = resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss
            native_report['host_peak_child_rss_bytes'] = peak if sys.platform == 'darwin' else peak * 1024
            if args.native_reference:
                matches = [row for row in json.loads(args.native_reference.read_text())['rows'] if row['text'] == args.native_text and 'token_ids' in row]
                assert matches and native_report['token_ids'] == matches[0]['token_ids'], 'Actual Java speech token IDs differ from the independent official Python decoder'
                native_report['official_python_token_parity'] = True
            (args.output/'native-inference.json').write_text(json.dumps(native_report,indent=2)+'\n')
        result = {'result': 'passed', 'runtime_version': prepare.VERSION, 'checks': 51, 'pack_guard_checks':6, 'normalization_vectors':21, 'aar_sha256': prepare.SHA256,
                  'chatterbox_vectors':chatterbox_checks, 'onnxruntime_android_version':ORT_VERSION, 'onnxruntime_android_aar_sha256':ORT_AAR_SHA256,'onnxruntime_native_dependencies':ort_dependencies,
                  'scope': 'actual AAR Kotlin reflection and production Java compilation; no native Android execution',
                  'class_jar_sha256': hashlib.sha256(jar.read_bytes()).hexdigest(), 'native_dependencies': needed,
                  'disposable_compiler_outputs_removed': True}
        if native_report is not None:
            result['host_native_inference'] = native_report
    (args.output / 'verification.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
