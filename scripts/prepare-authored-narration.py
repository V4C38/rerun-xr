#!/usr/bin/env python3
"""Prepare or --verify small real authored voice clips; --verify requires no inference packages/models."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys
import uuid
import wave

ROOT=Path(__file__).resolve().parents[1]
ASSETS=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration'
PACK_SHA='7de4af0c38dc220b5ca1f551e9591f249f8369d7af9c9582e8439b39cb814bce'
RUNTIME='1.13.8'
NORMALIZATION_POLICY='rerun-xr-english-terminal-period/1'
NORMALIZATION_VECTORS=ROOT/'assistant/speech/synthesis-normalization-vectors.json'
PRONUNCIATIONS=ROOT/'assistant/speech/authored-pronunciations.txt'

def sha(data):return hashlib.sha256(data).hexdigest()
def read_wave(path):
    with wave.open(str(path),'rb') as f:
        if f.getnchannels()!=1 or f.getsampwidth()!=2 or f.getframerate()!=24000:raise ValueError('Authored clip must be mono PCM16/24kHz: '+str(path))
        frames=f.getnframes();pcm=f.readframes(frames)
    if frames<2400 or frames>24000*30:raise ValueError('Authored clip duration exceeds bounds')
    values=struct.unpack('<'+'h'*frames,pcm);rms=math.sqrt(sum((v/32768)**2 for v in values)/frames)
    if not .00001<rms<.8 or sum(abs(v)>=32440 for v in values)>frames*.02:raise ValueError('Authored audio quality check failed')
    return dict(sample_rate=24000,channels=1,frames=frames,seconds=frames/24000,pcm_sha256=sha(pcm),wav_sha256=sha(path.read_bytes()),rms=rms)
def metadata(path):
    target=Path(str(path)+'.meta')
    guid=uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:authored:'+path.name).hex
    if path.suffix=='.wav':
        content='''fileFormatVersion: 2
guid: GUID
AudioImporter:
  serializedVersion: 7
  defaultSettings:
    serializedVersion: 2
    loadType: 0
    sampleRateSetting: 0
    sampleRateOverride: 24000
    compressionFormat: 0
    quality: 1
    conversionMode: 0
  platformSettingOverrides: {}
  forceToMono: 0
  normalize: 0
  preloadAudioData: 1
  loadInBackground: 0
  ambisonic: 0
  3D: 1
  userData:
  assetBundleName:
  assetBundleVariant:
'''.replace('GUID',guid)
    else:content='fileFormatVersion: 2\nguid: '+guid+'\n'
    if not target.exists() or path.suffix=='.wav':target.write_text(content)
def normalized(text):
    digits=['zero','one','two','three','four','five','six','seven','eight','nine']
    return re.sub('[0-9]',lambda m:' '+digits[int(m[0])]+' ',text.replace('’',"'").replace('‘',"'")).strip()
def normalize_terminal(text,language):
    if text is None or language!='en':return text
    core=text.rstrip(' \t\r\n')
    while core.endswith(('.', '…')):core=core[:-1].rstrip(' \t\r\n')
    return core if not core or core.endswith(('?', '!')) else core+'.'
def verify(catalogue,manifest):
    if manifest.get('synthesis_normalization_policy')!=NORMALIZATION_POLICY or manifest.get('normalization_vectors_sha256')!=sha(NORMALIZATION_VECTORS.read_bytes()):raise ValueError('Synthesis normalization policy differs')
    if catalogue.get('format')!='rerun-xr-authored-catalogue/1' or manifest.get('format')!='rerun-xr-authored-audio/1':raise ValueError('Authored format differs')
    if manifest.get('speaker')!=17 or manifest.get('speed')!=1.0:raise ValueError('Authored voice settings differ')
    if manifest.get('catalogue_sha256')!=sha((ASSETS/'Catalogue.json').read_bytes()):raise ValueError('Authored catalogue changed; regenerate clips')
    if manifest.get('pronunciations_sha256')!=sha(PRONUNCIATIONS.read_bytes()):raise ValueError('Authored pronunciation source changed')
    if manifest.get('voice_pack_sha256')!=PACK_SHA or manifest.get('runtime_version')!=RUNTIME:raise ValueError('Authored voice identity differs')
    expected={r['id']:r for r in catalogue['lines']};clips={r['id']:r for r in manifest['clips']}
    if len(expected)!=len(catalogue['lines']) or len(clips)!=len(manifest['clips']) or expected.keys()!=clips.keys():raise ValueError('Authored narration coverage is incomplete or duplicated')
    if {p.stem for p in (ASSETS/'Clips').glob('*.wav')}!=expected.keys():raise ValueError('Authored PCM resource coverage differs')
    total=0
    for id,row in expected.items():
        clip=clips[id]
        if clip['text_sha256']!=sha(row['text'].encode()) or clip['language']!=row['language']:raise ValueError('Authored text identity differs: '+id)
        if clip['resource']!='RerunXR/Narration/Clips/'+id or clip['spoken_text']!=normalized(row['text']) or clip['spoken_text_sha256']!=sha(normalized(row['text']).encode()):raise ValueError('Authored spoken resource identity differs: '+id)
        synthesis=normalize_terminal(normalized(row['text']),row['language'])
        if clip.get('synthesis_text')!=synthesis or clip.get('synthesis_text_sha256')!=sha(synthesis.encode()):raise ValueError('Synthesis normalization provenance differs: '+id)
        path=ASSETS/'Clips'/(id+'.wav');actual=read_wave(path)
        if any(actual[k]!=clip[k] for k in ['sample_rate','channels','frames','pcm_sha256','wav_sha256']):raise ValueError('Authored audio identity differs: '+id)
        meta=Path(str(path)+'.meta').read_text()
        if any(x not in meta for x in ['compressionFormat: 0','forceToMono: 0','sampleRateSetting: 0']):raise ValueError('Authored PCM importer policy differs: '+id)
        total+=path.stat().st_size
    if total>16*1024*1024:raise ValueError('Authored voice assets exceed16MiB budget')
    return {'result':'passed','lines':len(expected),'wav_bytes':total,'catalogue_sha256':manifest['catalogue_sha256'],'manifest_sha256':sha((ASSETS/'Manifest.json').read_bytes()),'voice_pack_sha256':PACK_SHA}
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--verify',action='store_true');p.add_argument('--pack',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v4-onyx-g2p'));p.add_argument('--force',action='store_true');p.add_argument('--output',type=Path);a=p.parse_args()
    catalogue=json.loads((ASSETS/'Catalogue.json').read_text());manifest_path=ASSETS/'Manifest.json';existing=json.loads(manifest_path.read_text()) if manifest_path.is_file() else None
    if not a.force and existing:
        try:
            result=verify(catalogue,existing)
            if a.output:a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,indent=2)+'\n')
            print(json.dumps(result,indent=2));return 0
        except (ValueError,KeyError,FileNotFoundError):
            if a.verify:raise
    if a.verify:raise ValueError('Authored narration assets are missing or stale')
    # Import inference dependencies only when generation is actually necessary.
    import sherpa_onnx
    import numpy as np
    import soundfile as sf
    if sherpa_onnx.__version__!=RUNTIME:raise ValueError('Run generation with pinned sherpa-onnx1.13.8')
    pack_manifest=a.pack/'manifest.json'
    if sha(pack_manifest.read_bytes())!=PACK_SHA:raise ValueError('Pinned voice pack identity differs')
    pack=json.loads(pack_manifest.read_text());voice=pack['tts']
    for file in pack['files']:
        path=a.pack/file['path']
        with path.open('rb') as stream:actual=hashlib.file_digest(stream,'sha256').hexdigest()
        if path.stat().st_size!=file['bytes'] or actual!=file['sha256']:raise ValueError('Pinned model asset differs: '+file['path'])
    pronunciations=set()
    for file in [PRONUNCIATIONS]+[a.pack/file for file in voice['lexicons']]:
        for line in file.read_text().splitlines():
            if line.split():pronunciations.add(line.split()[0].lower())
    for row in catalogue['lines']:
        for word in re.findall(r"[^\W\d_]+(?:'[^\W\d_]+)*",normalized(row['text']).lower()):
            if word not in pronunciations:raise ValueError('Authored pronunciation is absent: '+word)
    path=lambda v:str(a.pack/v)
    config=sherpa_onnx.OfflineTtsConfig(model=sherpa_onnx.OfflineTtsModelConfig(kokoro=sherpa_onnx.OfflineTtsKokoroModelConfig(model=path(voice['model']),voices=path(voice['voices']),tokens=path(voice['tokens']),data_dir=path(voice['data_dir']),lexicon=','.join([str(PRONUNCIATIONS)]+[path(x) for x in voice['lexicons']]),lang=voice['lang']),num_threads=2,provider='cpu'),rule_fsts=','.join(path(x) for x in voice['rule_fsts']))
    tts=sherpa_onnx.OfflineTts(config);clips=[]
    for row in catalogue['lines']:
        text=normalized(row['text'])
        for word in re.findall(r"[^\W\d_]+(?:'[^\W\d_]+)*",text.lower()):
            if word not in pronunciations:raise ValueError('Authored pronunciation is absent: '+word)
        synthesis=normalize_terminal(text,row['language']);audio=tts.generate(synthesis,sid=voice['en_speaker'],speed=1.0);samples=np.asarray(audio.samples)
        if not np.isfinite(samples).all():raise ValueError('Generated audio contains nonfinite samples')
        file=ASSETS/'Clips'/(row['id']+'.wav');sf.write(file,samples,audio.sample_rate,subtype='PCM_16');metadata(file)
        clips.append(dict(id=row['id'],language=row['language'],text_sha256=sha(row['text'].encode()),spoken_text=text,spoken_text_sha256=sha(text.encode()),synthesis_text=synthesis,synthesis_text_sha256=sha(synthesis.encode()),resource='RerunXR/Narration/Clips/'+row['id'],**read_wave(file)));print(row['id'],flush=True)
    manifest={'format':'rerun-xr-authored-audio/1','synthesis_normalization_policy':NORMALIZATION_POLICY,'normalization_vectors_sha256':sha(NORMALIZATION_VECTORS.read_bytes()),'catalogue_sha256':sha((ASSETS/'Catalogue.json').read_bytes()),'voice_pack_sha256':PACK_SHA,'pronunciations_sha256':sha(PRONUNCIATIONS.read_bytes()),'runtime_version':RUNTIME,'speaker':voice['en_speaker'],'speed':1.0,'clips':clips}
    manifest_path.write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n');metadata(manifest_path)
    notice=ASSETS/'NOTICE.txt';notice.write_text('Authored narration generated locally with sherpa-onnx1.13.8, Kokoro v1.0 int8, English male am_onyx speaker17. Source model: https://huggingface.co/csukuangfj/kokoro-int8-multi-lang-v1_0/tree/57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2 . Model: Apache License2.0. Inference runtime includes GPLv3-or-later eSpeak and MIT piper-phonemize; see SpeechRuntimeNotice.txt. Voice pack SHA256 '+PACK_SHA+'. These are real app playback assets, not a post-produced voiceover.\n\n'+(a.pack/'kokoro-int8-multi-lang-v1_0/LICENSE').read_text());metadata(notice)
    result=verify(catalogue,manifest)
    if a.output:a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2));return 0
if __name__=='__main__':
    try:raise SystemExit(main())
    except (ValueError,KeyError,FileNotFoundError) as e:print(str(e),file=sys.stderr);raise SystemExit(1)
