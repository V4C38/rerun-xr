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
import shutil

ROOT=Path(__file__).resolve().parents[1]
ASSETS=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration'
PACK_MANIFEST=ROOT/'assistant/speech/manifest.en-zh-v5-chatterbox-alba.json'
VOICE_PROFILE=ROOT/'assistant/speech/chatterbox-alba/voice.json'
PACK_SHA=hashlib.sha256(PACK_MANIFEST.read_bytes()).hexdigest()
RUNTIME='onnxruntime/1.24.4'
NORMALIZATION_POLICY='rerun-xr-english-terminal-period/1'
NORMALIZATION_VECTORS=ROOT/'assistant/speech/synthesis-normalization-vectors.json'
DEFAULT_PACK=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v5-chatterbox-alba')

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
def voice_identity():
    profile=json.loads(VOICE_PROFILE.read_text())
    return {key:profile[key] for key in ['id','engine','voice','speaker','language','sample_rate','speed','sampling','repetition_penalty','max_new_tokens','generator_runtime','conditioning_metadata_sha256']}
def verify(catalogue,manifest):
    if manifest.get('synthesis_normalization_policy')!=NORMALIZATION_POLICY or manifest.get('normalization_vectors_sha256')!=sha(NORMALIZATION_VECTORS.read_bytes()):raise ValueError('Synthesis normalization policy differs')
    if catalogue.get('format')!='rerun-xr-authored-catalogue/1' or manifest.get('format')!='rerun-xr-authored-audio/1':raise ValueError('Authored format differs')
    identity=voice_identity()
    if manifest.get('voice_identity')!=identity or manifest.get('speaker')!=identity['speaker'] or manifest.get('speed')!=identity['speed']:raise ValueError('Authored voice settings differ')
    if manifest.get('catalogue_sha256')!=sha((ASSETS/'Catalogue.json').read_bytes()):raise ValueError('Authored catalogue changed; regenerate clips')
    if manifest.get('voice_pack_sha256')!=PACK_SHA or manifest.get('runtime_version')!=RUNTIME:raise ValueError('Authored voice identity differs')
    if manifest.get('voice_profile_sha256')!=sha(VOICE_PROFILE.read_bytes()):raise ValueError('Authored voice profile changed')
    generator=manifest.get('generator',{})
    if generator.get('engine')!=identity['engine'] or generator.get('onnxruntime')!='1.24.4' or generator.get('tokenizers')!='0.22.2' or generator.get('threads') not in (2,4) or generator.get('sampling')!='greedy' or generator.get('repetition_penalty')!=1.2 or generator.get('max_new_tokens')!=512:raise ValueError('Authored generation provenance differs')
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
def make_manifest(catalogue,clips,generator):
    return {'format':'rerun-xr-authored-audio/1','synthesis_normalization_policy':NORMALIZATION_POLICY,
        'normalization_vectors_sha256':sha(NORMALIZATION_VECTORS.read_bytes()),
        'catalogue_sha256':sha((ASSETS/'Catalogue.json').read_bytes()),'voice_pack_sha256':PACK_SHA,
        'voice_profile_sha256':sha(VOICE_PROFILE.read_bytes()),'voice_identity':voice_identity(),
        'runtime_version':RUNTIME,'speaker':voice_identity()['speaker'],'speed':voice_identity()['speed'],
        'generator':generator,'clips':clips}

def publish(catalogue,clips,generator):
    manifest=make_manifest(catalogue,clips,generator)
    manifest_path=ASSETS/'Manifest.json';manifest_path.write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n');metadata(manifest_path)
    notice=ASSETS/'NOTICE.txt';notice.write_text('Real application narration generated locally by Chatterbox Turbo350M, officialONNXq8, selected AlbaMoment conditioning. Generator ONNXRuntime1.24.4; Android live engine ONNXRuntime1.24.3. No pitch transform. Voice pack SHA256 '+PACK_SHA+'.\nAttribution: Alba MacKenna, A Moment By, via Kyutai TTS voices, CC-BY4.0. Reference trimmed to9.984s and resampled48kHz to24kHz. Source: https://huggingface.co/kyutai/tts-voices/blob/323332d33f997de8394f24a193e1a76df720e01a/alba-mackenna/a-moment-by.wav . License: https://creativecommons.org/licenses/by/4.0/ . Fixed conditioning and speech were derived locally; these clips are app playback assets, not an added video voiceover. See SpeechRuntimeNotice.txt for model/runtime licenses.\n\n'+(ROOT/'assistant/speech/licenses/LICENSE.chatterbox').read_text());metadata(notice)
    resource=ASSETS.parent/'SpeechPack.json';resource.write_text(json.dumps({'manifest_sha256':PACK_SHA,'voice_profile_sha256':sha(VOICE_PROFILE.read_bytes()),'authored_runtime_version':RUNTIME,'authored_voice':voice_identity()},indent=2)+'\n')
    (ASSETS.parent/'SpeechRuntimeNotice.txt').write_bytes((ROOT/'assistant/speech/licenses/SpeechRuntimeNotice.v5-chatterbox.txt').read_bytes())
    return verify(catalogue,manifest)

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--verify',action='store_true');p.add_argument('--pack',type=Path,default=DEFAULT_PACK)
    p.add_argument('--force',action='store_true');p.add_argument('--output',type=Path)
    p.add_argument('--threads',type=int,choices=[2,4],default=4)
    p.add_argument('--import-staged',type=Path,help='Publish a complete, hash-verified real generation without running models again')
    a=p.parse_args();catalogue=json.loads((ASSETS/'Catalogue.json').read_text());manifest_path=ASSETS/'Manifest.json'
    if a.import_staged:
        staged=json.loads((a.import_staged/'Generation.complete.json').read_text())
        if staged.get('completed')!=len(catalogue['lines']) or staged.get('total')!=len(catalogue['lines']) or staged.get('voice_pack_sha256')!=PACK_SHA or staged.get('voice_profile_sha256')!=sha(VOICE_PROFILE.read_bytes()):raise ValueError('Staged voice identity or coverage differs')
        if (a.import_staged/'Catalogue.json').read_bytes()!=(ASSETS/'Catalogue.json').read_bytes():raise ValueError('Staged source copy differs')
        expected={row['id'] for row in catalogue['lines']}
        if {row['id'] for row in staged['clips']}!=expected:raise ValueError('Staged clip coverage differs')
        for row in staged['clips']:
            source=a.import_staged/'Clips'/(row['id']+'.wav');actual=read_wave(source)
            if any(actual[key]!=row[key] for key in ['sample_rate','channels','frames','pcm_sha256','wav_sha256']):raise ValueError('Staged audio identity differs: '+row['id'])
        for row in staged['clips']:
            source=a.import_staged/'Clips'/(row['id']+'.wav');destination=ASSETS/'Clips'/source.name;shutil.copyfile(source,destination);metadata(destination)
        result=publish(catalogue,staged['clips'],staged['generator'])
    else:
        existing=json.loads(manifest_path.read_text()) if manifest_path.is_file() else None
        result=None
        if not a.force and existing:
            try:result=verify(catalogue,existing)
            except (ValueError,KeyError,FileNotFoundError):
                if a.verify:raise
        if result is None:
            if a.verify:raise ValueError('Authored narration assets are missing or stale')
            sys.path.insert(0,str(ROOT))
            from assistant.chatterbox_tts import ChatterboxTts
            import soundfile as sf
            if sha((a.pack/'manifest.json').read_bytes())!=PACK_SHA:raise ValueError('Pinned voice pack identity differs')
            pack=json.loads((a.pack/'manifest.json').read_text())
            for row in pack['files']:
                path=a.pack/row['path']
                with path.open('rb') as stream:actual=hashlib.file_digest(stream,'sha256').hexdigest()
                if path.stat().st_size!=row['bytes'] or actual!=row['sha256']:raise ValueError('Pinned model asset differs: '+row['path'])
            engine=ChatterboxTts(a.pack,pack['tts']['chatterbox'],a.threads);clips=[]
            for row in catalogue['lines']:
                if row['language']!='en':raise ValueError('Authored source needs a verified language-specific voice profile')
                text=normalized(row['text']);synthesis=normalize_terminal(text,row['language']);audio=engine.generate(synthesis)
                file=ASSETS/'Clips'/(row['id']+'.wav');sf.write(file,audio.samples,audio.sample_rate,subtype='PCM_16');metadata(file)
                clips.append(dict(id=row['id'],language=row['language'],text_sha256=sha(row['text'].encode()),spoken_text=text,spoken_text_sha256=sha(text.encode()),synthesis_text=synthesis,synthesis_text_sha256=sha(synthesis.encode()),resource='RerunXR/Narration/Clips/'+row['id'],**read_wave(file)));print(row['id'],flush=True)
            generator={'engine':'chatterbox_turbo_onnx','onnxruntime':'1.24.4','tokenizers':'0.22.2','threads':a.threads,'sampling':'greedy','repetition_penalty':1.2,'max_new_tokens':512,'decoder_noise':'upstream unseeded RandomNormalLike; savedPCMhashauthoritative'}
            result=publish(catalogue,clips,generator)
    if a.output:a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2));return 0
if __name__=='__main__':
    try:raise SystemExit(main())
    except (ValueError,KeyError,FileNotFoundError) as e:print(str(e),file=sys.stderr);raise SystemExit(1)
