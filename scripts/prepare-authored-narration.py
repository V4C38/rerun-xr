#!/usr/bin/env python3
"""Verify or publish authored OpenAI PCM; credentials never enter source assets."""
import argparse,hashlib,json,math,struct,uuid,wave,shutil,sys
from datetime import datetime,timezone
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
ASSETS=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration'
VOICE_PROFILE=ASSETS.parent/'OpenAIVoice.json'
NORMALIZATION_POLICY='rerun-xr-openai-text/1'
RUNTIME='openai-speech-api'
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
def normalized(text):return text
def normalize_terminal(text,language):return text
def voice_identity():return json.loads(VOICE_PROFILE.read_text())
def verify(catalogue,manifest):
    profile=voice_identity()
    if catalogue.get('format')!='rerun-xr-authored-catalogue/1' or manifest.get('format')!='rerun-xr-authored-audio/1':raise ValueError('Authored format differs')
    if manifest.get('synthesis_normalization_policy')!=NORMALIZATION_POLICY:raise ValueError('Authored speech policy differs')
    if manifest.get('catalogue_sha256')!=sha((ASSETS/'Catalogue.json').read_bytes()):raise ValueError('Catalogue changed')
    if manifest.get('voice_identity')!=profile or manifest.get('voice_profile_sha256')!=sha(VOICE_PROFILE.read_bytes()) or manifest.get('runtime_version')!=RUNTIME:raise ValueError('Voice profile differs')
    generator=manifest.get('generator',{})
    if any(generator.get(k)!=profile[k] for k in ('engine','model','voice','speed','instructions')):raise ValueError('Generator differs from live voice')
    expected={r['id']:r for r in catalogue['lines']};clips={r['id']:r for r in manifest['clips']}
    if len(expected)!=len(catalogue['lines']) or len(clips)!=len(manifest['clips']) or expected.keys()!=clips.keys():raise ValueError('Incomplete or duplicate narration')
    if {p.stem for p in (ASSETS/'Clips').glob('*.wav')}!=expected.keys():raise ValueError('PCM inventory differs')
    total=0
    for ident,row in expected.items():
        clip=clips[ident]
        if clip['language']!=row['language'] or clip['text_sha256']!=sha(row['text'].encode()):raise ValueError('Text binding differs: '+ident)
        for name in ('spoken_text','synthesis_text'):
            if clip.get(name)!=row['text'] or clip.get(name+'_sha256')!=sha(row['text'].encode()):raise ValueError('Actual API input differs: '+ident)
        if clip['resource']!='RerunXR/Narration/Clips/'+ident:raise ValueError('Resource differs')
        path=ASSETS/'Clips'/(ident+'.wav');actual=read_wave(path)
        if any(actual[k]!=clip[k] for k in ('sample_rate','channels','frames','pcm_sha256','wav_sha256')):raise ValueError('PCM differs: '+ident)
        meta=Path(str(path)+'.meta').read_text()
        if any(t not in meta for t in ('compressionFormat: 0','forceToMono: 0','sampleRateSetting: 0')):raise ValueError('Importer differs')
        total+=path.stat().st_size
    if total>16*1024*1024:raise ValueError('Authored audio exceeds budget')
    return dict(result='passed',lines=len(expected),wav_bytes=total,manifest_sha256=sha((ASSETS/'Manifest.json').read_bytes()),voice_profile_sha256=sha(VOICE_PROFILE.read_bytes()))
def publish(stage):
    catalogue=json.loads((ASSETS/'Catalogue.json').read_text());generated=json.loads((stage/'complete.json').read_text());profile=voice_identity()
    if json.loads((stage/'Catalogue.json').read_text())!=catalogue:raise ValueError('Staged catalogue differs')
    if any(generated['settings'].get(k)!=profile[k] for k in ('model','voice','speed','instructions')):raise ValueError('Staged voice differs')
    source={r['id']:r for r in catalogue['lines']};rows=generated['clips']
    if len(rows)!=len(source) or {r['id'] for r in rows}!=set(source):raise ValueError('Staged coverage differs')
    clips=[]
    for row in rows:
        ident=row['id'];text=source[ident]['text'];path=stage/(ident+'.wav');actual=read_wave(path)
        if row['text']!=text or any(row[k]!=actual[k] for k in ('pcm_sha256','wav_sha256','frames')):raise ValueError('Staged input/audio differs')
        clips.append(dict(id=ident,language=source[ident]['language'],text_sha256=sha(text.encode()),spoken_text=text,spoken_text_sha256=sha(text.encode()),synthesis_text=text,synthesis_text_sha256=sha(text.encode()),resource='RerunXR/Narration/Clips/'+ident,generation=row.get('generation',{}),**actual))
    for row in clips:
        target=ASSETS/'Clips'/(row['id']+'.wav');shutil.copyfile(stage/target.name,target);metadata(target)
    generator={k:profile[k] for k in ('engine','model','voice','speed','instructions')}
    manifest=dict(format='rerun-xr-authored-audio/1',synthesis_normalization_policy=NORMALIZATION_POLICY,catalogue_sha256=sha((ASSETS/'Catalogue.json').read_bytes()),voice_identity=profile,voice_profile_sha256=sha(VOICE_PROFILE.read_bytes()),runtime_version=RUNTIME,generator=generator,generation=dict(completed_at=generated.get('completed_at'),provider='OpenAI',endpoint='https://api.openai.com/v1/audio/speech',reference_audio_conditioning=False),clips=clips)
    (ASSETS/'Manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n')
    (ASSETS/'NOTICE.txt').write_text('AI-generated speech by OpenAI '+profile['model']+', voice '+profile['voice']+'. Authored and live speech share the exact voice instructions and speed. No local model weights are required.\n')
    return verify(catalogue,manifest)
def generate_stage(stage):
    import io,urllib.request,urllib.error,concurrent.futures
    sys.path.insert(0,str(ROOT))
    from assistant.credentials import load_api_key
    key=load_api_key()
    if not key:raise ValueError('OpenAI credential is not configured')
    profile=voice_identity();catalogue=json.loads((ASSETS/'Catalogue.json').read_text());stage.mkdir(parents=True,exist_ok=True)
    settings={k:profile[k] for k in ('model','voice','speed','instructions')};settings['response_format']='wav'
    def generate(row):
        # Reuse unchanged, hash-qualified PCM; adding a locale does not regenerate English.
        existing_manifest=json.loads((ASSETS/'Manifest.json').read_text())
        existing=next((entry for entry in existing_manifest['clips'] if entry['id']==row['id'] and entry['text_sha256']==sha(row['text'].encode())),None)
        previous=ASSETS/'Clips'/(row['id']+'.wav')
        if existing and existing_manifest.get('voice_identity')==profile and previous.is_file():
            actual=read_wave(previous)
            if all(actual[k]==existing[k] for k in ('pcm_sha256','wav_sha256','frames')):
                target=stage/previous.name;shutil.copyfile(previous,target)
                return dict(id=row['id'],text=row['text'],language=row['language'],generation=existing.get('generation',{}),**actual)
        request=urllib.request.Request('https://api.openai.com/v1/audio/speech',data=json.dumps(dict(settings,input=row['text'])).encode(),headers={'Authorization':'Bearer '+key,'Content-Type':'application/json'})
        try:
            with urllib.request.urlopen(request,timeout=90) as response:raw=response.read(4*1024*1024+1)
        except urllib.error.HTTPError as error:raise ValueError('OpenAI speech failed with HTTP '+str(error.code)) from None
        except Exception:raise ValueError('OpenAI speech request failed') from None
        if len(raw)>4*1024*1024:raise ValueError('OpenAI audio exceeds bounds')
        with wave.open(io.BytesIO(raw)) as source:
            if (source.getnchannels(),source.getsampwidth(),source.getframerate())!=(1,2,24000):raise ValueError('Unexpected OpenAI audio format')
            pcm=source.readframes(24000*30+1)
        if not 2400*2<=len(pcm)<=24000*30*2:raise ValueError('OpenAI audio duration exceeds bounds')
        path=stage/(row['id']+'.wav')
        with wave.open(str(path),'wb') as output:output.setnchannels(1);output.setsampwidth(2);output.setframerate(24000);output.writeframes(pcm)
        return dict(id=row['id'],text=row['text'],language=row['language'],generation=dict(created_at=datetime.now(timezone.utc).isoformat(),provider='OpenAI',endpoint='https://api.openai.com/v1/audio/speech',request_sha256=sha(json.dumps(dict(settings,input=row['text'])).encode()),reference_audio_conditioning=False),**read_wave(path))
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:clips=list(pool.map(generate,catalogue['lines']))
    (stage/'Catalogue.json').write_bytes((ASSETS/'Catalogue.json').read_bytes());(stage/'complete.json').write_text(json.dumps(dict(completed_at=datetime.now(timezone.utc).isoformat(),settings=settings,clips=clips),ensure_ascii=False,indent=2)+'\n')
    return publish(stage)
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--verify',action='store_true');p.add_argument('--import-staged',type=Path);p.add_argument('--output',type=Path);p.add_argument('--generate',type=Path,metavar='EXTERNAL_STAGE');args=p.parse_args()
    result=generate_stage(args.generate) if args.generate else publish(args.import_staged) if args.import_staged else verify(json.loads((ASSETS/'Catalogue.json').read_text()),json.loads((ASSETS/'Manifest.json').read_text()))
    if args.output:args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2))
if __name__=='__main__':main()
