#!/usr/bin/env python3
"""Install the pinned, real sherpa Android runtime as an ignored Unity build input.

With --models, provision checksum-pinned English/Mandarin weights for the paired host.
Generated binaries are ignored; manifests and pronunciation additions are source-controlled.
"""
import argparse
import hashlib
import os
from pathlib import Path
import urllib.request
import zipfile
import json
import shutil
import uuid

ASR_REPO='csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20'
ASR_REVISION='98590b7ed6443e77b714204da2757d75e1a642f4'
TTS_REPO='csukuangfj/kokoro-int8-multi-lang-v1_0'
TTS_REVISION='57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2'
PROFILE='en-zh-v5-chatterbox-alba'
CHATTERBOX_REPO='ResembleAI/chatterbox-turbo-ONNX'
CHATTERBOX_REVISION='d21799bd0354adb85e348b8a0442a8405110a2cf'
ORT_VERSION='1.24.3'
ORT_SHA256='67397e4a970e75617f765d2015ceaf911917e1d822276cfb5792744e8085cbce'
ORT_BYTES=40948335
ORT_URL=f'https://repo.maven.apache.org/maven2/com/microsoft/onnxruntime/onnxruntime-android/{ORT_VERSION}/onnxruntime-android-{ORT_VERSION}.aar'

def checksum(path):
    with path.open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()

def prepare_models(repository,cache):
    manifest_path=repository/'assistant/speech'/('manifest.'+PROFILE+'.json')
    manifest=json.loads(manifest_path.read_text())
    cache.mkdir(parents=True,exist_ok=True)
    if (cache/'manifest.json').exists() and checksum(cache/'manifest.json')!=checksum(manifest_path):raise ValueError('Refusing to overwrite an immutable speech pack')
    for entry in manifest['files']:
        relative=entry['path']; source=cache/relative
        if not source.exists() and (relative=='lexicon-project.txt' or relative.startswith('licenses/') or relative.startswith('chatterbox-alba/') and relative!='chatterbox-alba/reference.wav'):
            source.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(repository/'assistant/speech'/relative,source)
        if not source.exists():
            reusable=cache.parent/'en-zh-v4-onyx-g2p'/relative
            if relative.startswith('chatterbox/'):
                name=relative.split('/',1)[1];reusable=cache.parent.parent/'chatterbox-turbo-onnx-q8'/('onnx/'+name if name.endswith(('.onnx','.onnx_data')) else name)
            elif relative=='chatterbox-alba/reference.wav':reusable=cache.parent.parent/'chatterbox-turbo-onnx-q8/AlbaMoment-reference.wav'
            if reusable.is_file() and reusable.stat().st_size==entry['bytes'] and checksum(reusable)==entry['sha256']:
                source.parent.mkdir(parents=True,exist_ok=True)
                try:os.link(reusable,source)
                except OSError:shutil.copyfile(reusable,source)
        if not source.exists():
            prefix,name=relative.split('/',1)
            if prefix=='chatterbox':
                name=('onnx/'+name) if name.endswith(('.onnx','.onnx_data')) else name
                url=f'https://huggingface.co/{CHATTERBOX_REPO}/resolve/{CHATTERBOX_REVISION}/{name}'
            elif relative=='chatterbox-alba/reference.wav':url='https://huggingface.co/kyutai/tts-voices/resolve/323332d33f997de8394f24a193e1a76df720e01a/alba-mackenna/a-moment-by.wav'
            else:
                repo,revision=(ASR_REPO,ASR_REVISION) if prefix=='asr' else (TTS_REPO,TTS_REVISION)
                url=f'https://huggingface.co/{repo}/resolve/{revision}/{name}'
            source.parent.mkdir(parents=True,exist_ok=True);temporary=source.with_suffix('.part')
            try:
                with urllib.request.urlopen(url,timeout=120) as response,temporary.open('wb') as output:
                    total=0
                    while block:=response.read(1024*1024):
                        total+=len(block)
                        if total>entry['bytes']:raise ValueError('Speech model exceeds pinned length')
                        output.write(block)
                if total!=entry['bytes'] or checksum(temporary)!=entry['sha256']:raise ValueError('Speech asset checksum mismatch: '+relative)
                temporary.replace(source)
            finally:temporary.unlink(missing_ok=True)
        if source.stat().st_size!=entry['bytes'] or checksum(source)!=entry['sha256']:raise ValueError('Cached speech asset checksum mismatch: '+relative)
    shutil.copyfile(manifest_path,cache/'manifest.json')
    print(f'Prepared {len(manifest["files"])} pinned speech assets; manifest SHA256 {checksum(manifest_path)}')

VERSION = '1.13.8'
SHA256 = 'b22c3fc1b6a45666d28892bb2f7694beeb77a8362d7ebd77c1a5431ec9435471'
URL = f'https://github.com/k2-fsa/sherpa-onnx/releases/download/v{VERSION}/sherpa-onnx-static-link-onnxruntime-{VERSION}.aar'

def prepare_ort(repository,cache):
    cache.mkdir(parents=True,exist_ok=True);source=cache/f'onnxruntime-android-{ORT_VERSION}.aar'
    if not source.exists():
        temporary=source.with_suffix('.part')
        try:
            with urllib.request.urlopen(ORT_URL,timeout=60) as response,temporary.open('wb') as output:
                total=0
                while block:=response.read(1024*1024):
                    total+=len(block)
                    if total>ORT_BYTES:raise ValueError('ORT runtime exceeds pinned length')
                    output.write(block)
            if total!=ORT_BYTES or checksum(temporary)!=ORT_SHA256:raise ValueError('ORT runtime identity differs')
            temporary.replace(source)
        finally:temporary.unlink(missing_ok=True)
    if source.stat().st_size!=ORT_BYTES or checksum(source)!=ORT_SHA256:raise ValueError('Cached ORT runtime identity differs')
    directory=repository/'clients/unity/Assets/Plugins/Android';destination=directory/'rerunxr-onnxruntime.aar';temporary=destination.with_suffix('.part')
    try:
        with zipfile.ZipFile(source) as archive,zipfile.ZipFile(temporary,'w',zipfile.ZIP_DEFLATED) as output:
            for name in sorted(archive.namelist()):
                if name.endswith('/') or name.startswith('jni/') and not name.startswith(('jni/arm64-v8a/','jni/x86_64/')):continue
                entry=zipfile.ZipInfo(name,(2026,1,1,0,0,0));entry.compress_type=zipfile.ZIP_DEFLATED;output.writestr(entry,archive.read(name))
            api=directory/'RerunXRSpeech.androidlib/libs/onnxruntime-api.jar';api.parent.mkdir(parents=True,exist_ok=True);api.write_bytes(archive.read('classes.jar'))
        temporary.replace(destination)
    finally:temporary.unlink(missing_ok=True)
    for path in [destination,api,api.parent]:
        meta=Path(str(path)+'.meta')
        if not meta.exists():meta.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:ort:'+path.name).hex+'\n')
    print(f'Prepared ONNX Runtime Android {ORT_VERSION}; upstream SHA256 {ORT_SHA256}; compile-only API SHA256 {checksum(api)}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cache', type=Path, default=Path(os.environ.get('RERUN_XR_SPEECH_CACHE', '/Volumes/M2_EXT_1/Development/Caches/speech/sherpa-onnx')) / VERSION)
    parser.add_argument('--repository', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--ort-cache',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/java/onnxruntime')/ORT_VERSION)
    parser.add_argument('--models',action='store_true',help='Prepare the paired host English/Mandarin voice pack')
    parser.add_argument('--model-cache',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs')/PROFILE)
    args = parser.parse_args()
    args.cache.mkdir(parents=True, exist_ok=True)
    source = args.cache / f'sherpa-onnx-static-link-onnxruntime-{VERSION}.aar'
    if not source.exists():
        temporary = source.with_suffix('.part')
        try:
            with urllib.request.urlopen(URL, timeout=60) as response, temporary.open('wb') as output:
                total = 0
                while data := response.read(1024 * 1024):
                    total += len(data)
                    if total > 64 * 1024 * 1024:
                        raise ValueError('Speech runtime download exceeds bound')
                    output.write(data)
            if hashlib.sha256(temporary.read_bytes()).hexdigest() != SHA256:
                raise ValueError('Pinned speech runtime checksum mismatch')
            temporary.replace(source)
        finally:
            temporary.unlink(missing_ok=True)
    if hashlib.sha256(source.read_bytes()).hexdigest() != SHA256:
        raise ValueError('Cached speech runtime checksum mismatch')
    destination = args.repository / 'clients/unity/Assets/Plugins/Android/rerunxr-sherpa.aar'
    temporary = destination.with_suffix('.part')
    try:
        with zipfile.ZipFile(source) as original, zipfile.ZipFile(temporary, 'w', zipfile.ZIP_DEFLATED) as output:
            for name in sorted(original.namelist()):
                if name.endswith('/') or name.startswith('jni/') and not name.startswith(('jni/arm64-v8a/', 'jni/x86_64/')):
                    continue
                entry = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
                entry.compress_type = zipfile.ZIP_DEFLATED
                output.writestr(entry, original.read(name))
        temporary.replace(destination)
    finally:
        temporary.unlink(missing_ok=True)
    print(f'Prepared sherpa-onnx {VERSION}; upstream SHA256 {SHA256}; {destination.stat().st_size} bytes')
    prepare_ort(args.repository,args.ort_cache)
    if args.models:prepare_models(args.repository,args.model_cache)


if __name__ == '__main__':
    main()
