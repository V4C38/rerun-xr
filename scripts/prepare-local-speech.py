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

ASR_REPO='csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20'
ASR_REVISION='98590b7ed6443e77b714204da2757d75e1a642f4'
TTS_REPO='csukuangfj/kokoro-int8-multi-lang-v1_0'
TTS_REVISION='57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2'

def checksum(path):
    with path.open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()

def prepare_models(repository,cache):
    manifest_path=repository/'assistant/speech/manifest.en-zh-v4-onyx-g2p.json'
    manifest=json.loads(manifest_path.read_text())
    cache.mkdir(parents=True,exist_ok=True)
    for entry in manifest['files']:
        relative=entry['path']; source=cache/relative
        if relative=='lexicon-project.txt' or relative.startswith('licenses/'):
            source.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(repository/'assistant/speech'/relative,source)
        if not source.exists():
            prefix,name=relative.split('/',1)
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cache', type=Path, default=Path(os.environ.get('RERUN_XR_SPEECH_CACHE', '/Volumes/M2_EXT_1/Development/Caches/speech/sherpa-onnx')) / VERSION)
    parser.add_argument('--repository', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--models',action='store_true',help='Prepare the paired host English/Mandarin voice pack')
    parser.add_argument('--model-cache',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v4-onyx-g2p'))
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
    if args.models:prepare_models(args.repository,args.model_cache)


if __name__ == '__main__':
    main()
